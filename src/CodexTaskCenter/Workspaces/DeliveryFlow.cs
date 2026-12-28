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
        internal async Task<DeliveryReview> ReviewDelivery(DeliveryGit git,string title,string requirement,Action<string> progress)
        {
            if(ArchiveBlocked || Archived || ExternalReadOnly)throw new IOException("请在空闲的原任务会话中交付。");
            var id=thread;
            var key="delivery-"+Guid.NewGuid().ToString("N");
            var done=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            string answer=null;
            var agent=new Conversation(Root.Dispatcher,dir,false,null,
                (kind,item,text)=>{if(kind=="步骤")Add(kind,key+item,text);else if(kind=="Codex")answer=text;},
                (busy,status)=>{if(busy){Say("交付审查 · "+status);progress(status);}else done.TrySetResult(status);},
                (method,args)=>null){Ephemeral=true};
            maintenance=agent;WatchSteps(agent,key);UpdateComposer();
            Add("步骤",key,"检查代码 · 执行中");
            try
            {
                string historyText=await Task.Run(()=>{
                    if(!Store.HistoryAvailable)return "";
                    return String.Join("\n",FlowItem.History(id,null,64).Where(r=>r.Kind=="你" || r.Kind=="Codex")
                        .Select(r=>r.Kind+" "+r.Text).Reverse().Take(12).Reverse());
                });
                string context=requirement+"\n"+historyText;
                if(context.Length>48000)context=context.Substring(0,24000)+"\n…\n"+context.Substring(context.Length-24000);
                var prompt=git.Prompt(title,context);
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
                var decision=DeliveryReview.Parse(answer);
                Add("步骤",key,"检查代码 · 完成");
                return decision;
            }
            catch{FinishSteps(key,"已停止");Add("步骤",key,"交付审查 · 已停止");throw;}
            finally{EndMaintenance(agent);}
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
            var parts=key.LastIndexOf('|');
            var scope=key.Substring(0,parts);
            var preset=DeliveryProject(scope,key.Substring(parts+1));
            var rule=DeliveryRule(scope,preset);

            var work=book.All.SingleOrDefault(w=>!w.Removed && w.Match==key && review.Matches(w.ThreadId,w.TurnId));
            if(work==null)throw new IOException("本轮没有可交付的独立工作区，请核对当前会话。");
            var view=chats.Values.FirstOrDefault(v=>v.ThreadId==review.Thread && work.Contains(v.Folder));
            if(view==null || view!=current)throw new IOException("请先进入对应的工单会话。");
            if(preset!=null && (!String.Equals(preset.Repository,work.Repository,StringComparison.OrdinalIgnoreCase) || preset.BaseRef!=work.BaseRef))
                throw new IOException("当前工作区与项目预设不一致，请核对仓库和基准分支。");
            if(work.Checking)return;
            var ticket=selected!=null && selected.Key==work.Key && client!=null && client.Scope==scope?selected:null;
            Deliver(work,review,view,rule,ticket==null?work.Summary:ticket.Summary,ticket==null?"":ticket.ChatDetails);
        }
        void CheckOwner(Workspace w,IssueReview review,bool cleanup)
        {
            if(closed || w.Removed || !book.All.Contains(w) || !review.Matches(w.ThreadId,w.TurnId) ||
                prefs.Archived(review.Thread) || prefs.Transferred(w.Match) || DevelopmentComplete(w.Match) || review!=ReviewFor(w.Match,w.ThreadId) ||
                latest.Any(e=>e.Id==review.Thread && (e.Turn!=review.Turn || e.Status!="completed" || e.Request!=null)))
                throw new IOException("会话或工作区已变化，已停止交付。");
            var reason=Occupied(w,cleanup);
            if(reason!=null)throw new IOException(reason);
            if(latest.Any(x=>x.Id!=w.ThreadId && w.Contains(x.DirectoryPath)) ||
                chats.Values.Any(v=>v.ThreadId!=w.ThreadId && !v.Archived && w.Contains(v.Folder)))
                throw new IOException("其他会话正在使用此目录。");
        }
        async void Deliver(Workspace w,IssueReview review,ChatView view,DeliveryOptions rule,string title,string requirement)
        {
            var notice=new TaskNotice{Kind="delivery",Scope=w.Scope,Target=w.Tag,Title=w.Key+" · 交付暂停"}.ForReview(review);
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
                ResolveNotice(notice);
                CheckOwner(w,review,false);
                stage("正在检查工作区 · "+progress.Position);
                git=await Task.Run(()=>new DeliveryGit(w,rule));
                progress.Target=git.Remote+"/"+git.Branch;
                bool existing=git.Files.Length==0;
                if(existing)
                {
                    progress.Steps[2]="复核提交";
                    progress.Revision=git.Head.Substring(0,9);
                }
                CheckOwner(w,review,false);
                string scope=existing?"复核已有提交":"审查 "+git.Files.Length+" 个改动文件";
                progress.Advance(1,scope+" · 正在准备工单和对话记录…");
                stage("AI 正在审查 · "+progress.Position);
                var decision=git.AlreadyPublished?
                    new DeliveryReview{approved=true,files=new string[0],checks="目标远程分支已包含当前提交，无新增代码需要审查。"}:
                    await view.ReviewDelivery(git,title,requirement,status=>{if(progress.Index==1)progress.DetailChanged(scope+" · "+status);});
                CheckOwner(w,review,false);
                progress.Advance(2,existing?"正在核对已有提交和工作区状态，不重复提交。":"正在核对文件范围并创建本地提交…");
                stage((existing?"正在复核提交":"正在提交")+" · "+progress.Position);
                await Task.Run(()=>git.Commit(decision));
                progress.Revision=git.Head.Substring(0,9);
                CheckOwner(w,review,false);
                progress.Advance(3,"正在检查远程分支并推送本地提交…");
                stage("正在推送 · "+progress.Position);
                bool pushed=await Task.Run(()=>git.Push());
                progress.Advance(4,pushed?"推送已返回，正在核对远程分支是否包含本次提交…":"远程已包含该提交，跳过推送并再次核对…");
                stage("核对远程 · "+progress.Position);
                await Task.Run(()=>git.Confirm());
                confirmed=true;
                progress.DetailChanged("已确认远程提交，正在保存交付记录…");
                CheckOwner(w,review,false);
                review.DeliveryHead=git.Head;review.DeliveryError=null;review.DeliveryFailureStage=null;
                review.DeploymentError=null;review.ProgressAt=Store.Now;
                review.DeliveryTarget=git.Remote+"/"+git.Branch;
                review.CleanOnFinish=rule.Clean;
                string summary=w.Key+" · "+title+"\n\n"+decision.checks+"\n\n"+git.Subject+"\n"+git.Head+
                    "\n已核对远程 "+review.DeliveryTarget+
                    (review.CleanOnFinish?"\n保留工作区，线上验证通过后再检查并清理。":"\n已保留工作区。");
                review.DeliveryReport=summary;w.ReviewedTurn=review.Turn;
                SetVerified(w.Match,review,true,false);
                view.DeliveryMessage(summary+"\n\n待部署，请手动启动 Jenkins。");
                ReportResult(progress.Location+"\n请手动启动 Jenkins 部署。",title:w.Key+" · 已交付，待部署",review:review);
            }
            catch(Exception ex)
            {
                string phase=confirmed?"保存交付记录":progress.Steps[progress.Index];
                if(!confirmed && progress.Index==1)notice.RetryLabel="重新审查";
                if(!confirmed && progress.Index==3)notice.RetryLabel="重试推送";
                notice.Title=w.Key+" · "+phase+(ex is OperationCanceledException?"已停止":"失败")+"  "+progress.Position;
                string reason=ErrorReason(ex)+(progress.Target==null?"":"\n目标分支 "+progress.Target)+
                    (git!=null && (git.Subject!=null || git.Head!=w.Revision)?"\n本地提交 "+git.Head:"")+
                    (confirmed?"\n已确认远程包含提交，请核对交付记录。":progress.Index<3?"\n本次尚未推送。":"\n尚未确认远程包含本次提交，请核对后再部署。");
                review.DeliveryError=TaskNotice.Clean(phase+" · "+reason);
                review.DeliveryFailureStage=phase+(ex is OperationCanceledException?"已停止":"失败")+" "+progress.Position;
                review.ProgressAt=Store.Now;
                try{prefs.Save(prefsFile);}catch(Exception save){reason+="\n交付记录保存失败，"+ErrorReason(save);}
                RecordFailure(notice,reason);
            }
            finally
            {
                w.Checking=false;w.DeliveryStage=null;
                if(!closed){Rebuild();UpdateActions();}
            }
        }
    }
}
