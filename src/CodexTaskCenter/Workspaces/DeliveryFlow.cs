using System;
using System.Linq;
using System.IO;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class ChatView
    {
#if TEST
        internal static Func<string,string> ReviewFixture;
#endif
        bool reviewingDelivery;
        Action stopReview;
        internal void StopReview()
        {
            var stop=stopReview;
            if(reviewingDelivery && stop!=null)stop();
        }
        internal async Task<DeliveryReview> ReviewDelivery(DeliveryGit git,string title,string requirement,Action<string> progress)
        {
            if(ArchiveBlocked || Archived || ExternalReadOnly)throw new IOException("请在空闲的原任务会话中交付。");
            var id=thread;
            var key="delivery-"+Guid.NewGuid().ToString("N");
            var done=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            string answer=null;
            bool stopped=false;
            var agent=new Conversation(Root.Dispatcher,dir,false,null,
                (kind,item,text)=>{if(stopped)return;if(kind=="步骤")Add(kind,key+item,text);else if(kind=="Codex")answer=text;},
                (busy,status)=>{if(busy){Say("交付审查 · "+status);progress(status);}else done.TrySetResult(status);},
                (method,args)=>null){Ephemeral=true};
            WatchConversation(agent);
            maintenance=agent;reviewingDelivery=true;
            // 先撤销本轮交付资格，再尝试停止独立的只读审查，防止迟到的通过回执触发提交。
            stopReview=()=>{
                if(stopped)return;
                stopped=true;
                done.TrySetCanceled();
                try{agent.Interrupt();}catch(Exception){Say("已取消交付，未收到停止回执。");}
            };
            try
            {
                WatchSteps(agent,key);UpdateComposer();
                Add("步骤",key,"检查代码 · 执行中");
                string historyText=await Task.Run(()=>{
                    if(!Store.HistoryAvailable)return "";
                    return String.Join("\n",FlowItem.History(id,null,64).Where(r=>r.Kind=="你" || r.Kind=="Codex")
                        .Select(r=>r.Kind+" "+r.Text).Reverse().Take(12).Reverse());
                });
                string context=requirement+"\n"+historyText;
                if(context.Length>48000)context=context.Substring(0,24000)+"\n…\n"+context.Substring(context.Length-24000);
                if(stopped || closed)throw new OperationCanceledException("已停止审查");
                var prompt=await Task.Run(()=>git.Prompt(title,context));
                // 远程核对和读取历史都可能耗时，交给 AI 前再确认一次工作区版本。
                await Task.Run(()=>git.CheckReviewVersion());
                if(stopped || closed || git.Stopping!=null && git.Stopping())throw new OperationCanceledException("已停止审查");
#if TEST
                if(ReviewFixture==null)throw new IOException("未设置交付测试数据。");
                answer=ReviewFixture(prompt);
#else
                if(closed || agent.Interrupted)throw new OperationCanceledException("已停止审查");
                await agent.Send(new object[]{new{type="text",text=prompt,text_elements=new object[0]}},model,effort,serviceTier);
                string result=await done.Task;
                if(agent.Interrupted)throw new OperationCanceledException("已停止审查");
                if(result!="本轮已完成")throw new IOException(result);
#endif
                if(stopped || closed)throw new OperationCanceledException("已停止审查");
                var decision=DeliveryReview.Parse(answer);
                Add("步骤",key,"检查代码 · 完成");
                return decision;
            }
            catch
            {
                FinishSteps(key,"已停止");Add("步骤",key,"交付审查 · 已停止");
                if(stopped)throw new OperationCanceledException("已停止审查");
                throw;
            }
            finally{stopReview=null;reviewingDelivery=false;EndMaintenance(agent);}
        }
        internal void DeliveryMessage(string text)
        {
            if(!closed)Add("Codex","report-"+Guid.NewGuid().ToString("N"),text);
        }
    }

    sealed partial class JiraBoard
    {
        void CompleteReview(string key,IssueReview review)
        {
            if(Deploying(review))throw new IOException("Jenkins 正在处理此任务。");
            if(review.Deployed){ConfirmOnline(review);return;}
            if(review.Verified){SetVerified(key,review,false);return;}
            if(current==null || current.ThreadId!=review.Thread)throw new IOException("请先进入对应的工单会话。");
            var waiting=LocalCheckWork(review);
            var job=waiting!=null && waiting.LocalCheckTurn==review.Turn?waiting.LocalCheckJob:null;
            if(job!=null)
            {
                try{CheckDeploymentTarget(review,job);}
                catch(IOException)
                {
                    // 原任务失效时撤销自动部署授权。再次手动验证仍可交付代码。
                    waiting.LocalCheckJob=null;
                    book.Save();
                    throw new IOException("原 Jenkins 任务已变化，已取消自动部署。请重新确认本地验证，交付后手动部署。");
                }
            }
            BeginDelivery(review,current,job,waiting==null?null:waiting.LocalCheckTarget,true);
        }
        void BeginDelivery(IssueReview review,ChatView view,DeploymentRecord resumeJob,string expectedTarget=null,bool manual=false,string report=null,WorkflowCheckpoint resumed=null)
        {
            if(DeliveryStopping())return;
            if(!review.Pending || Deploying(review))throw new IOException("交付状态已变化，请核对原工单。");
            string key=review.Issue;
            var parts=key.LastIndexOf('|');
            var scope=key.Substring(0,parts);
            var preset=DeliveryProject(scope,key.Substring(parts+1));
            var rule=DeliveryRule(scope,preset);

            var work=book.All.SingleOrDefault(w=>!w.Removed && w.Match==key && review.Matches(w.ThreadId,w.TurnId));
            if(work==null)throw new IOException("本轮没有可交付的独立工作区，请核对当前会话。");
            if(view==null || !chats.Values.Contains(view) || view.ThreadId!=review.Thread || !work.Contains(view.Folder))
                throw new IOException("未能定位原工作区的工单会话。");
            if(resumeJob!=null)CheckDeploymentTarget(review,resumeJob);
            if(preset!=null && (!String.Equals(preset.Repository,work.Repository,StringComparison.OrdinalIgnoreCase) || preset.BaseRef!=work.BaseRef))
                throw new IOException("当前工作区与项目预设不一致，请核对仓库和基准分支。");
            if(work.Checking)return;
            if(work.NeedsLocalCheck && !manual){ShowLocalCheck(work,review);return;}
            var previous=FindRecovery(RecoveryId(review));
            if(resumed==null && previous!=null && previous.Restored && previous.Kind!="local" && RecoveryCurrent(previous))
            {
                if(!manual)throw new IOException("上次交付尚未核对，请先从工作流继续。");
                OpenRecoveryFromReview(previous);
                return;
            }
            var ticket=selected!=null && selected.Key==work.Key && client!=null && client.Scope==scope?selected:KnownTicket(key);
            Deliver(work,review,view,rule,ticket==null?work.Summary:ticket.Summary,ticket==null?"":ticket.ChatDetails,resumeJob,
                expectedTarget??PlannedTarget(work,rule),manual,report,resumed);
        }
        async void OpenRecoveryFromReview(WorkflowCheckpoint item){await RunAction(()=>ResumeRecovery(item),"Workflow");}
        void CheckOwner(Workspace w,IssueReview review,bool cleanup)
        {
            if(DeliveryStopping() || w.Removed || !book.All.Contains(w) || !review.Matches(w.ThreadId,w.TurnId) ||
                prefs.Archived(review.Thread) || prefs.Transferred(w.Match) || (!cleanup && DevelopmentComplete(w.Match)) || review!=ReviewFor(w.Match,w.ThreadId) ||
                latest.Any(e=>e.Id==review.Thread && (e.Turn!=review.Turn || e.Status!="completed" || e.Request!=null)))
                throw new IOException("会话或工作区已变化，已停止交付。");
            var reason=Occupied(w,cleanup);
            if(reason!=null)throw new IOException(reason);
            if(OtherWorkspaceUsers(w))
                throw new IOException("其他会话正在使用此目录。");
        }
        async void Deliver(Workspace w,IssueReview review,ChatView view,DeliveryOptions rule,string title,string requirement,DeploymentRecord resumeJob,
            string expectedTarget,bool manual,string report,WorkflowCheckpoint resumed)
        {
            var notice=new TaskNotice{Kind="delivery",Scope=w.Scope,Target=w.Tag,Title=w.Key+" · 交付暂停",ResumeJob=resumeJob}.ForReview(review);
            notice.DeliveryTarget=expectedTarget;
            DeliveryGit git=null;
            bool confirmed=false;
            w.Checking=true;
            Action<string> stage=text=>{
                w.DeliveryStage=text;
                review.ProgressAt=Store.Now;
                if(workspace==w)UpdateActions();
                if(!closed && FlowVisible)RefreshFlowRows();
            };
            using(var progress=new DeliveryProgress(this,w.Key,review,w.Summary))
            try
            {
                Exception failure=null;
                try
                {
                    ResolveNotice(notice);
                    CheckOwner(w,review,false);
                    stage("正在检查工作区 · "+progress.Position);
                    if(String.IsNullOrEmpty(expectedTarget))
                    {
                        // 旧工作区可能没有登记远端名称，先从本地 Git 跟踪配置解析，确保交付目标明确。
                        var remote=await Task.Run(()=>Worktrees.RemoteFor(w));
                        notice.DeliveryTarget=expectedTarget=remote.Name+"/"+(rule.Target==1?w.Branch:remote.Reference.Substring(11));
                    }
                    bool wasWaiting=w.NeedsLocalCheck;
                    if(wasWaiting && manual)ResolveNotice(LocalCheckNotice(w,review));
                    if(!wasWaiting && resumed==null)SaveDeliveryStep(w,review,title,expectedTarget,"review");
                    if(!await VerifyDeliveryVersion(w,review,view,expectedTarget,resumeJob,manual,report))return;
                    if(wasWaiting)SaveDeliveryStep(w,review,title,expectedTarget,"review");
                    string repositoryKey=resumed==null?null:resumed.RemoteKey,previousTip=null;
                    bool pushed,synchronized=false,recoveryAccepted=false;
                    DeliveryReview decision;
                    for(int attempt=0;;attempt++)
                    {
                        if(attempt>=7)throw new IOException("目标分支持续更新，暂缓推送以避免反复审查。本地提交已保留。");
                        var verified=w.LocalSnapshot;
                        git=await Task.Run(()=>new DeliveryGit(w,rule,verified,repositoryKey,previousTip));
                        git.Stopping=DeliveryStopping;
                        progress.Target=git.Remote+"/"+git.Branch;
                        if(!String.IsNullOrEmpty(expectedTarget) && progress.Target!=expectedTarget)
                            throw new IOException("交付分支与上次操作不一致，已暂停续跑。请在工单中核对目标分支。");
                        notice.DeliveryTarget=progress.Target;
                        w.LocalCheckTarget=progress.Target;
                        repositoryKey=git.RemoteKey;
                        previousTip=git.TargetHead;
                        if(git.NeedsSync)
                        {
                            CheckOwner(w,review,false);
                            if(w.LocalSnapshot!=verified)throw new DeliveryChangedException();
                            progress.Advance(0,"正在同步 "+progress.Target+"，保留本地提交和改动…");
                            stage("正在同步远程分支 · "+progress.Position);
                            SaveDeliveryStep(w,review,title,progress.Target,"review",git);
                            var synced=await Task.Run(()=>git.Synchronize());
                            if(synced!=null)
                            {
                                if(w.LocalSnapshot!=verified || w.NeedsLocalCheck)throw new DeliveryChangedException();
                                w.LocalSnapshot=synced;
                                book.Save();
                                CheckOwner(w,review,false);
                                SaveDeliveryStep(w,review,title,progress.Target,"review");
                                synchronized=true;
                                continue;
                            }
                        }
                        bool existing=git.Files.Length==0;
                        if(existing)
                        {
                            progress.Steps[2]="复核提交";
                            progress.Revision=git.Head.Substring(0,9);
                        }
                        CheckOwner(w,review,false);
                        SaveDeliveryStep(w,review,title,progress.Target,"review",git);
                        string scope=git.AlreadyPublished?"远程已包含当前版本":existing?"复核已有提交":"审查 "+git.Files.Length+" 个改动文件";
                        if(!git.AlreadyPublished)progress.StopReview=view.StopReview;
                        progress.Advance(1,scope+" · 正在准备工单和对话记录…");
                        stage("AI 正在审查 · "+progress.Position);
                        decision=git.AlreadyPublished?
                            new DeliveryReview{approved=true,files=new string[0],checks="目标远程分支已包含当前版本，无新增代码需要审查，已跳过提交和推送。"}:
                            await view.ReviewDelivery(git,title,requirement,status=>{if(progress.Index==1)progress.DetailChanged(scope+" · "+status);});
                        progress.StopReview=null;
                        report=decision.checks;
                        CheckOwner(w,review,false);
                        if(w.NeedsLocalCheck || w.LocalSnapshot!=verified)throw new DeliveryChangedException();
                        if(resumed!=null && !recoveryAccepted && !git.AlreadyPublished)
                        {
                            if(current!=view || !InlinePrompt.Ask("审查通过，继续交付？",w.Key+" · "+title+"\n目标分支　"+progress.Target+
                                "\n\n"+(existing?"将推送现有提交。":"将提交并推送已审查的代码。")+"部署需另行发起。",null,existing?"确认推送":"确认提交并推送","稍后"))
                            {
                                var later=FindRecovery(RecoveryId(review));
                                if(later!=null && !DeliveryStopping()){later.Restored=true;SaveRecovery(later);}
                                return;
                            }
                            recoveryAccepted=true;
                            CheckOwner(w,review,false);
                        }
                        progress.Advance(2,git.AlreadyPublished?"已确认远程版本，跳过本地提交。":existing?"正在核对已有提交和工作区状态，不重复提交。":"正在核对文件范围并创建本地提交…");
                        stage((existing?"正在复核提交":"正在提交")+" · "+progress.Position);
                        if(git.AlreadyPublished)git.Subject="已复用远程版本";
                        else
                        {
                            if(!existing)SaveDeliveryStep(w,review,title,progress.Target,"commit",git);
                            var intent=await Task.Run(()=>git.PrepareCommit(decision));
                            CheckOwner(w,review,false);
                            if(intent!=null)SaveDeliveryStep(w,review,title,progress.Target,"commit",git,intent);
                            await Task.Run(()=>git.CommitPrepared(intent));
                        }
                        progress.Revision=git.DeliveryHead.Substring(0,9);
                        CheckOwner(w,review,false);
                        if(!existing)
                        {
                            // 仅接纳本次已核对树和父提交的客户端提交，不能将此时工作区的任意新内容当成已验证版本。
                            w.LocalSnapshot=DeliverySnapshot.Clean(git.Head);
                            book.Save();
                        }
                        if(w.NeedsLocalCheck)throw new DeliveryChangedException();
                        SaveDeliveryStep(w,review,title,progress.Target,"push",git);
                        progress.Advance(3,git.AlreadyPublished?"目标分支已包含当前版本，跳过推送。":"正在检查远程分支并推送本地提交…");
                        stage((git.AlreadyPublished?"已跳过推送":"正在推送")+" · "+progress.Position);
                        try{pushed=!git.AlreadyPublished && await Task.Run(()=>git.Push());}
                        catch(DeliveryGit.RemoteAdvanced ex)
                        {
                            previousTip=ex.Tip;
                            CheckOwner(w,review,false);
                            continue;
                        }
                        break;
                    }
                    progress.Advance(4,pushed?"推送已返回，正在核对远程分支是否包含本次提交…":"远程已包含该提交，跳过推送并再次核对…");
                    stage("核对远程 · "+progress.Position);
                    await Task.Run(()=>git.Confirm());
                    confirmed=true;
                    progress.DetailChanged("已确认远程提交，正在保存交付记录…");
                    CheckOwner(w,review,false);
                    if(w.LastReview!=null){w.LastReview=null;book.Save();}
                    review.DeliveryHead=git.DeliveryHead;review.DeliveryError=null;review.DeliveryFailureStage=null;
                    review.DeploymentError=null;review.ProgressAt=Store.Now;
                    review.DeliveryTarget=git.Remote+"/"+git.Branch;
                    review.CleanOnFinish=rule.Clean;
                    string summary=w.Key+" · "+title+"\n\n"+(synchronized?"已自动同步最新远程代码并完成复核。\n":"")+decision.checks+"\n\n"+git.Subject+"\n"+git.DeliveryHead+
                        "\n已核对远程 "+review.DeliveryTarget+
                        (review.CleanOnFinish?"\n保留工作区，线上验证通过后再检查并清理。":"\n已保留工作区。");
                    review.DeliveryReport=summary;w.ReviewedTurn=review.Turn;
                    review.RetryFrom=resumeJob;
                    SetVerified(w.Match,review,true,false);
                    ForgetRecovery(RecoveryId(review));
                    view.DeliveryMessage(summary+(resumeJob==null?"\n\n待部署，请手动启动 Jenkins。":"\n\n正在继续部署 "+resumeJob.Job+"。"));
                    if(resumeJob==null)ReportResult(progress.Location+"\n请手动启动 Jenkins 部署。",title:w.Key+" · 已交付，待部署",review:review);
                }
                catch(Exception ex){failure=ex;}
                if(failure!=null)
                {
                    if(DeliveryStopping())return;
                    // 审查拒绝、异常或取消时也要核对实际版本，避免失败通知的“重试”绕过本地验证。
                    if(!confirmed && LocalReviewCurrent(w,review) && !w.NeedsLocalCheck && w.LocalSnapshot!=null)
                    {
                        var result=await CompareLocal(w,w.LocalSnapshot);
                        if(DeliveryStopping())return;
                        if(!result.Unchanged || failure is DeliveryChangedException)
                        {
                            var details=progress.Index==1?ErrorReason(failure):report;
                            RequireLocalCheck(w,review,result,notice.DeliveryTarget,resumeJob,details);
                            return;
                        }
                    }
                    var ex=failure;
                    var interrupted=FindRecovery(RecoveryId(review));
                    if(interrupted!=null && interrupted.Turn==review.Turn && !w.NeedsLocalCheck)
                    {
                        if(interrupted.Kind=="push" || interrupted.Kind=="commit")
                        {
                            interrupted.Restored=true;
                            SaveRecovery(interrupted);
                        }
                        else ForgetRecovery(interrupted.Id);
                    }
                    if(ex is OperationCanceledException && progress.Index==1 && LocalReviewCurrent(w,review))
                    {
                        review.DeliveryError=review.DeliveryFailureStage=null;
                        review.ProgressAt=Store.Now;
                        prefs.Save(prefsFile);
                        ReportResult("本次未提交或推送。可在原对话补充需求，调整后重新验证。",true,title:w.Key+" · 已停止审查",review:review);
                        if(current!=view || !ChatVisible)ShowReviewTask(review);
                        else view.FocusPrompt();
                        return;
                    }
                    var blocked=ex as ReviewBlocked;
                    if(blocked!=null)
                    {
                        notice.Findings=blocked.Items;
                        w.LastReview=new ReviewRecord{Thread=review.Thread,Turn=review.Turn,Target=progress.Target,
                            Base=git.ReviewBase,Branch=w.Branch,Items=blocked.Items};
                    }
                    string phase=confirmed?"保存交付记录":progress.Steps[progress.Index];
                    if(ex is OperationCanceledException)notice.ContinueAfterFix=false;
                    if(!confirmed && progress.Index==1)notice.RetryLabel="重新审查";
                    if(!confirmed && progress.Index==3)notice.RetryLabel="重试推送";
                    notice.Title=w.Key+" · "+phase+(ex is OperationCanceledException?"已停止":"失败")+"  "+progress.Position;
                    string reason=ErrorReason(ex)+(progress.Target==null?"":"\n目标分支 "+progress.Target)+
                        (git!=null && (git.Subject!=null || git.Head!=w.Revision)?"\n本地提交 "+git.Head:"")+
                        (confirmed?"\n已确认远程包含提交，请核对交付记录。":progress.Index<3?"\n本次尚未推送。":"\n尚未确认远程包含本次提交，请核对后再部署。");
                    review.DeliveryError=TaskNotice.Clean(phase+" · "+reason);
                    review.DeliveryFailureStage=phase+(ex is OperationCanceledException?"已停止":"失败")+" "+progress.Position;
                    review.ProgressAt=Store.Now;
                    try{prefs.Save(prefsFile);if(blocked!=null)book.Save();}catch(Exception save){reason+="\n交付记录保存失败，"+ErrorReason(save);}
                    RecordFailure(notice,reason);
                    return;
                }
            }
            catch(Exception ex)
            {
                if(!closed)Fail(ex);
                return;
            }
            finally
            {
                w.Checking=false;w.DeliveryStage=null;
                if(!closed)
                {
                    Rebuild();UpdateActions();
                    if(w.NeedsLocalCheck && LocalReviewCurrent(w,review))ShowLocalCheck(w,review);
                }
            }
            if(resumeJob!=null && !DeliveryStopping())
            {
                try
                {
                    CheckOwner(w,review,false);
                    CheckDeploymentTarget(review,resumeJob);
                    await StartDeployment(review);
                }
                catch(Exception ex){if(!closed)BuildProblem(review,"继续部署失败",ex);}
            }
        }
    }
}
