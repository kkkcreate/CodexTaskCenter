using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        sealed class FlowRow : System.ComponentModel.INotifyPropertyChanged
        {
            public string Id {get;set;}
            public string Key {get;set;}
            public string Title {get;set;}
            public string Project {get;set;}
            public string Workspace {get;set;}
            public string Status {get;set;}
            public string StatusGroup {get{return Status=="执行中"?"进行中":Status;}}
            public bool External {get;set;}
            internal bool HistoricalInterruption;
            public string Updated {get;set;}
            public string Action {get;set;}
            public string Detail {get;set;}
            public string Turn {get;set;}
            public string Stage {get;set;}
            public bool Failed {get;set;}
            bool selected,expanded;
            public bool Expanded
            {
                get{return expanded;}
                set{if(External || expanded==value)return;expanded=value;Notify("Expanded");Notify("ReplyBody");}
            }
            public int Phase {get;set;}
            public long Since {get;set;}
            public string Branch {get;set;}
            public string Hint {get;set;}
            internal WorkflowCheckpoint Checkpoint;
            internal TaskNotice Failure;
            internal Func<FrameworkElement> MakeReply;
            FrameworkElement reply;
            public bool CanFollowFailure {get{return Failure!=null;}}
            public FrameworkElement ReplyBody
            {
                get
                {
                    if(!Expanded || MakeReply==null)return null;
                    return reply??(reply=MakeReply());
                }
            }
            public string FailureRetryTitle
            {
                get
                {
                    if(Failure==null)return null;
                    if(Failure.Kind=="build")return "重新部署";
                    if(Failure.Kind=="delivery")return Failure.RetryLabel=="重试"?"重新交付":Failure.RetryLabel;
                    if(Failure.Kind=="create" || Failure.Kind=="remove" || Failure.Retry!=null)return Failure.RetryLabel;
                    return null;
                }
            }
            internal string RecoveryKey;
            public bool Restored {get{return Checkpoint!=null;}}
            public bool ResumeReview {get{return Restored && Checkpoint.Kind=="review";}}
            public string ShortProgress {get{return !Restored || String.IsNullOrWhiteSpace(Hint)?Stage:Stage+"  ·  "+Hint;}}
            public bool LinkAction {get{return External || Action=="查看进度" || Action=="查看日志";}}
            public string StepInfo
            {
                get
                {
                    if(Since<=0)return Hint;
                    var span=TimeSpan.FromSeconds(Math.Max(0,Store.Now-Since));
                    return (String.IsNullOrEmpty(Hint)?"":Hint+" · ")+"已用 "+(span.TotalHours>=1?(int)span.TotalHours+":":"")+span.ToString(@"mm\:ss");
                }
            }
            public string Location {get{return "工作区   "+Workspace;}}
            public string BranchInfo {get{return String.IsNullOrEmpty(Branch)?null:"任务分支   "+Branch;}}
            public IEnumerable<PhaseItem> Steps
            {
                get
                {
                    if(External)yield break;
                    var names=Issue==null?new[]{"准备工作区","AI 处理"}:new[]{"准备工作区","AI 处理","本地验证","代码交付","部署","线上验证"};
                    for(int i=0;i<names.Length;i++)yield return new PhaseItem{Number=i+1,Name=names[i],Active=i==Phase,Past=i<Phase,Error=i==Phase && Failed,Last=i==names.Length-1};
                }
            }
            internal void Notify(string name)
            {
                if(PropertyChanged!=null)PropertyChanged(this,new System.ComponentModel.PropertyChangedEventArgs(name));
            }
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
            public bool Selected
            {
                get{return selected;}
                set
                {
                    if(value==selected)return;
                    selected=value;
                    if(PropertyChanged!=null)PropertyChanged(this,new System.ComponentModel.PropertyChangedEventArgs("Selected"));
                }
            }
            public bool CanArchive {get{return !External && !CanFollowFailure && Status=="异常";}}
            public string Subtitle {get{return !External?Key:Entry.FromChatGPT?"ChatGPT":Entry.Originator=="codex_vscode"?"VS Code":"";}}
            public string CardSummary {get{return String.Join("   ·   ",new[]{Subtitle,Project,Workspace}.Where(v=>!String.IsNullOrWhiteSpace(v)).Distinct());}}
            public bool Mine {get;set;}
            public bool Enabled {get;set;}
            public long Time {get;set;}
            internal Entry Entry;
            internal WorkflowStep Step;
            internal string Issue;
        }

        sealed class PhaseItem
        {
            public int Number {get;set;}
            public string Name {get;set;}
            public bool Active {get;set;}
            public bool Past {get;set;}
            public bool Error {get;set;}
            public bool Last {get;set;}
        }
        readonly Dictionary<string,Ticket> flowTickets=new Dictionary<string,Ticket>();
        DateTime nextFlowRefresh;
        bool flowRefreshing;
        bool FlowVisible {get{return UI<ContentControl>("FlowHome").Visibility==Visibility.Visible;}}

        void OpenWorkflow()
        {
            if(!CanBrowseTasks)return;
            var host=UI<ContentControl>("FlowHome");
            if(host.Content==null)SetupWorkflowView(host);
            Settings(false);Show("Work",false);Show("FlowHome",true);
            SelectRail("Workflow");
            RefreshProgress();
            RefreshRecoveryView();
            if(shell!=null)LoadWorkspaceHistory();
            if(DateTime.UtcNow>=nextFlowRefresh)ReloadFlow(false);
        }

        // 只读查询当前需要跟进的工单。批量读状态时不切换用户正在使用的 Jira 账号和筛选器。
        void ReloadFlow(){ReloadFlow(true);}
        async void ReloadFlow(bool manual)
        {
            if(closed || !FlowVisible || flowRefreshing)return;
            flowRefreshing=true;
            nextFlowRefresh=DateTime.UtcNow.AddMinutes(1);
            try
            {
                if(manual && shell!=null){shell.Refresh();LoadWorkspaceHistory();}
                var tracked=new HashSet<string>(flowSource.Where(r=>!r.External && r.Issue!=null).Select(r=>r.Issue));
                var links=prefs.IssueReviews.Where(p=>p.Value!=null && !p.Value.OnlineVerified && p.Key.Contains("|"))
                    .Select(p=>p.Key).Concat(liveIssues.Keys).Where(tracked.Contains).Distinct().ToArray();
                foreach(var session in sessions.Values.ToArray())
                {
                    var api=session.Client;
                    if(api==null)continue;
                    string scope=api.Scope+"|";
                    var keys=links.Where(s=>s.StartsWith(scope,StringComparison.Ordinal)).Select(s=>s.Substring(scope.Length)).Where(JiraClient.ValidKey).ToArray();
                    var fresh=new List<Ticket>();
                    try
                    {
                        for(int i=0;i<keys.Length;i+=40)
                        {
                            var batch=keys.Skip(i).Take(40).ToArray();
                            string query="key in ("+String.Join(",",batch)+")";
                            var before=batch.ToDictionary(k=>k,k=>KnownTicket(scope+k));
                            int offset=0;
                            while(true)
                            {
                                var page=await Task.Run(()=>api.Search(query,offset,40));
                                Session active;
                                if(closed || !FlowVisible || !sessions.TryGetValue(api.Scope,out active) || active.Client!=api)return;
                                foreach(var t in page.Rows)
                                    if(before.ContainsKey(t.Key) && before[t.Key]==KnownTicket(scope+t.Key))fresh.Add(t);
                                offset+=page.Rows.Count;
                                if(offset>=page.Total || page.Rows.Count==0)break;
                            }
                        }
                        if(fresh.Count>0)UpdatePlanAssignees(api,fresh);
                    }
                    catch(Exception ex){if(manual && !closed)ReportError("刷新 "+ProfileName(api.Scope)+" 工作流失败",ex);}
                }
                if(!closed && FlowVisible){RefreshProgress();RefreshFlowRows();if(shell!=null)shell.RefreshCards();}
            }
            catch(Exception ex){if(!closed)Fail(ex);}
            finally{flowRefreshing=false;}
        }

        static string FlowTime(long seconds,long now)
        {
            if(seconds<=0)return "—";
            long age=Math.Max(0,now-seconds);
            if(age<60)return "刚刚";
            if(age<3600)return (age/60)+" 分钟前";
            if(age<86400)return (age/3600)+" 小时前";
            return DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.ToString(age<31536000?"MM-dd HH:mm":"yyyy-MM-dd");
        }
        // 工作目录和工单标题都可能被其他客户端复用。旧版本缺少来源时只认显式登记的线程。
        bool OwnsFlowEntry(Entry entry)
        {
            if(entry.Owned || entry.Originator=="codex_task_center" || TreeFor(entry)!=null)return true;
            if(String.IsNullOrEmpty(entry.Id))return false;
            IssueReview review;
            if(prefs.ThreadReviews.TryGetValue(entry.Id,out review) && review!=null &&
                review.Matches(entry.Id,entry.Turn) && (review.Verified || review.RemoteConfirmed))return true;
            return String.IsNullOrWhiteSpace(entry.Originator) &&
                (prefs.IssueChats.ContainsKey(entry.Id) || book.All.Any(w=>w.ThreadId==entry.Id));
        }
        IEnumerable<Entry> FlowEntries()
        {
            var seen=new HashSet<string>();
            var currentIds=new HashSet<string>(latest.Select(e=>e.Id));
            foreach(var e in WithTreeTasks(WorkspaceEntries(latest.Where(x=>x.Status=="inProgress" || x.Request!=null || !prefs.HistoryOnly(x.Id,x.Turn)))))
            {
                if(String.IsNullOrEmpty(e.Id) || e.Status=="ready" && TreeFor(e)==null || !seen.Add(e.Id))continue;
                // 工作区会补入各客户端的全部历史。只有当前任务中心会话或明确关联的个人任务才属于异常。
                if(e.Request==null && (e.Status=="failed" || e.Status=="interrupted") && OwnsFlowEntry(e))
                {
                    bool local=currentIds.Contains(e.Id) && (e.Status=="failed" || e.Unread);
                    if(!local && LinkedIssue(e)==null && !prefs.Plans.Any(p=>!p.Done && p.Thread==e.Id))continue;
                }
                yield return e;
            }
            // 对话归档或离开最近列表后，已交付的工单仍要能完成部署和验证。
            foreach(var pair in prefs.IssueReviews)
            {
                var review=pair.Value;
                if(review==null || String.IsNullOrEmpty(review.Thread) || !pair.Key.Contains("|") || seen.Contains(review.Thread) ||
                    prefs.HistoryOnly(review.Thread,review.Turn) || prefs.Archived(review.Thread) && !review.Verified)continue;
                ArchivedChat archived;
                var e=prefs.Archives.TryGetValue(review.Thread,out archived)?archived.History():
                    new Entry{Id=review.Thread,Title=TicketOf(review),End=review.Started};
                e.Issue=e.Issue??new IssueLink{Scope=ScopeOf(review),Key=TicketOf(review)};
                e.Status=review.Status;e.Turn=review.Turn;
                if(!OwnsFlowEntry(e))continue;
                seen.Add(e.Id);yield return e;
            }
        }
        void RefreshFlowRows()
        {
            long now=Store.Now;
            var rows=FlowEntries().Select(e=>FlowTask(e,now)).Where(r=>r!=null).ToDictionary(r=>r.Id);
            // 同一线程只保留一个入口。会话尚未加载时，检查点本身也能展示进度。
            foreach(var item in restoredFlowItems)
            {
                var id=RecoveryRowId(item);
                FlowRow original;
                rows.TryGetValue(id,out original);
                rows[id]=RecoveredFlowTask(item,original,now);
            }
            AddWorkflowFailures(rows,now);
            UpdateWorkflowView(rows.Values.OrderByDescending(r=>r.Time).ToList());
        }

        FlowRow ExternalFlowTask(Entry e,long now)
        {
            string state=e.Status=="inProgress"?"执行中":e.Status=="completed"?"已完成":e.Status=="interrupted"?"已中断":null;
            if(state==null)return null;
            long time=LastActivity(e);
            var row=new FlowRow{Id=e.Id,Turn=e.Turn,Entry=e,External=true,Title=String.IsNullOrWhiteSpace(e.Title)?"未命名会话":e.Title,
                Project=e.Project,Workspace=ProjectCaption(e),Time=time,Updated=FlowTime(time,now),Status=state,
                Stage=state,Detail="外部会话 · "+state,Action="查看会话",Enabled=true,Since=e.Status=="inProgress"?e.Start:0,
                HistoricalInterruption=e.Status=="interrupted" && !latest.Contains(e)};
            if(row.Since<=0)row.Hint="—";
            return row;
        }
        FlowRow FlowTask(Entry e,long now)
        {
            if(!OwnsFlowEntry(e))return ExternalFlowTask(e,now);
            var link=LinkedIssue(e);
            string id=link!=null && !String.IsNullOrEmpty(link.Scope) && JiraClient.ValidKey(link.Key)?link.Scope+"|"+link.Key:null;
            if(prefs.Transferred(id))return null;
            var review=id==null?null:ReviewFor(id,e.Id);
            if(review!=null && review.Turn!=e.Turn)review=null;
            var t=KnownTicket(id);
            string workspaceName=ProjectCaption(e);
            var row=new FlowRow{Id=e.Id,Entry=e,Issue=id,Key=link==null?"":link.Key,Workspace=workspaceName,
                Time=LastActivity(e),Title=link==null?e.Title:IssueSummary(link),Turn=e.Turn,
                Project=id==null?"本地会话":!String.IsNullOrWhiteSpace(t==null?null:t.ProjectName)?t.ProjectName:link.Key.Split('-')[0]};
            if(t!=null && !String.IsNullOrWhiteSpace(t.Summary))row.Title=t.Summary;
            if(String.IsNullOrWhiteSpace(row.Title) || row.Title=="工单会话")row.Title=e.Title??row.Key;
            if(review!=null)row.Time=Math.Max(row.Time,Math.Max(review.ProgressAt,review.Started));
            if(review!=null && review.Deployment!=null && review.Deployment.Finished!=default(DateTime))
                row.Time=Math.Max(row.Time,new DateTimeOffset(review.Deployment.Finished).ToUnixTimeSeconds());
            row.Updated=FlowTime(row.Time,now);
            row.Enabled=true;
            var tree=TreeFor(e);
            var job=book.All.LastOrDefault(w=>!w.Removed && w.ThreadId==e.Id && w.Match==id);
            if(tree!=null)
            {
                row.Stage=tree.Stage;row.Since=tree.Running?e.Start:0;
                row.Status=tree.Running?"进行中":"已完成";row.Action=tree.Running?"查看进度":null;
                row.Branch=tree.Work==null?null:tree.Work.Branch;
                row.Detail=tree.Running?"正在核对基准分支 "+Pretty(tree.Reference)+"、任务分支和独立工作目录。":"工作区已就绪，可以发送第一条消息。";
                row.Phase=0;row.Mine=tree.Running;
                return row;
            }
            row.Branch=job==null?null:job.Branch;
            if(e.Request!=null)
            {
                row.Status="待回复";row.Action=e.Request=="待批准权限"?"去批准":"去回复";row.Detail=e.Request;
            }
            else if(e.Status=="inProgress")
            {
                row.Status="进行中";row.Action="查看进度";row.Detail=e.Label(now);
            }
            else if(review!=null && (Deploying(review) || book.All.Any(w=>w.Checking && review.Matches(w.ThreadId,w.TurnId))))
            {
                ApplyFlowStage(row,review);
            }
            else if(id!=null && DevelopmentComplete(id))
            {
                row.Status="已完成";row.Detail="Jira 状态已满足开发完成规则。";
            }
            else if(e.Status=="failed" || e.Status=="interrupted")
            {
                row.Status="异常";row.Action="继续处理";row.Stage=e.Status=="failed"?"执行失败":"本轮已中断";row.Detail=e.Status=="failed"?"执行失败，打开会话查看错误。":"本轮执行已中断。";
            }
            else if(review!=null && (review.Pending || review.AwaitDeployment || review.AwaitOnline))
            {
                ApplyFlowStage(row,review);
            }
            else if(e.AwaitingVerification || e.PendingDeployment)
            {
                row.Status=e.PendingDeployment?"待部署":"待验证";row.Action=e.PendingDeployment?"去部署":"去验证";row.Detail=e.Label(now);
            }
            else
            {
                row.Status="已完成";row.Detail=e.Unread?"处理已结束，结果尚未查看。":"处理已结束。";
            }
            row.Phase=1;
            if(row.Status=="待回复")row.Stage=e.Request;
            else if(row.Status=="已完成"){row.Stage="处理已结束";row.Phase=6;}
            else if(row.Status=="异常")row.Failed=true;
            else if(e.Status=="inProgress"){row.Stage="AI 正在处理";row.Since=e.Start;}
            else if(job!=null && job.Checking)
            {
                row.Phase=job.DeliveryStage==null?5:3;
                row.Stage=job.DeliveryStage??"正在移除工作区";
            }
            else if(review!=null && review.AwaitOnline){row.Phase=5;row.Hint="等待线上验证";}
            else if(row.Status=="待部署" || review!=null && review.AwaitDeployment)
            {
                row.Phase=4;
                if(row.Stage==null)row.Stage="等待部署";
                if(row.Status=="进行中")row.Since=review.ProgressAt;
                if(review!=null && review.Deployment!=null)row.Hint=review.Deployment.Job;
            }
            else
            {
                row.Phase=row.Failed?3:2;
                if(row.Stage==null)row.Stage=e.PendingOnline?"等待线上验证":"等待本地验证";
                if(e.PendingOnline)row.Phase=5;
            }
            if(String.IsNullOrWhiteSpace(row.Detail))row.Detail=row.Stage;
            row.Mine=row.Status!="已完成" && (row.Status!="进行中" || review!=null && row.Stage!=null);
            return row;
        }
        // 已交付会话可能已被归档，工单进度仍由匹配的审查轮次和 Jenkins 记录决定。
        void ApplyFlowStage(FlowRow row,IssueReview review)
        {
            string id=review.Issue;
            var work=book.All.LastOrDefault(w=>!w.Removed && w.Match==id && review.Matches(w.ThreadId,w.TurnId));
            var build=review.Deployment;
            var primary=review==ReviewFor(id,null) && !liveIssues.ContainsKey(id);
            var step=primary?CurrentStep(id,ProgressLabel(id)):null;
            row.Status=review.AwaitDeployment?"待部署":"待验证";
            row.Action=null;
            if(step!=null && step.Visible)
            {
                row.Step=step;row.Action=step.Title;row.Enabled=step.Enabled;
            }
            if(work!=null && work.Checking)
            {
                row.Status="进行中";row.Stage=work.DeliveryStage??"正在核对推送";
                row.Step=null;row.Enabled=true;row.Action="查看进度";
            }
            else if(review.Pending && work!=null && work.NeedsLocalCheck)
            {
                row.Stage="待本地验证";
                row.Detail=LocalCheckReason(work)+"\n目标分支  "+work.LocalCheckTarget;
            }
            else if(review.Pending)
            {
                row.Failed=!String.IsNullOrWhiteSpace(review.DeliveryError);
                row.Stage=row.Failed?review.DeliveryFailureStage??"交付失败":"等待本地验证";
                row.Detail=review.DeliveryError;
            }
            else if(review.AwaitOnline)
            {
                row.Stage="构建成功"+BuildNumber(build)+" · 等待线上验证";
            }
            else if(starting.Contains(review) || build!=null && build.Pending && watching.Contains(build))
            {
                row.Status="进行中";row.Enabled=true;row.Step=null;
                bool submitting=starting.Contains(review);
                row.Stage=submitting?"正在提交部署":build.Locating?"正在核对 Jenkins 队列":build.Number>0?"正在构建"+BuildNumber(build):"正在排队 · 队列 #"+build.Queue;
                if(!submitting)row.Detail=BuildDetail(build);
                row.Action=!submitting && build.Number>0?"查看日志":"查看进度";
            }
            else if(!String.IsNullOrWhiteSpace(review.DeploymentError) || build!=null && build.Pending)
            {
                row.Failed=true;
                row.Stage=(build!=null && build.Pending?"同步暂停":"提交部署失败")+BuildNumber(build);
                row.Detail=review.DeploymentError;
            }
            else if(build!=null && !String.IsNullOrEmpty(build.Result))
            {
                row.Failed=true;row.Stage=(build.Result=="ABORTED"?"构建取消":"部署失败")+BuildNumber(build);
                row.Detail=build.Job+" · "+build.Result;
            }
            else if(!review.RemoteConfirmed)
            {
                row.Stage="缺少远程推送确认";
                if(primary){row.Action="核对推送";row.Enabled=true;row.Step=null;}
                row.Detail="需在原工单核对远程推送后才能部署。已归档的会话可创建聊天分支重新交付。";
            }
            else row.Stage="已核对推送 · "+review.DeliveryTarget;
            if(!primary && row.Action==null)
            {
                row.Stage+=" · "+(liveIssues.ContainsKey(id)?"同一工单正在处理":"请核对当前轮次");
                row.Action="核对轮次";
            }
            if(String.IsNullOrWhiteSpace(row.Detail))row.Detail=row.Stage;
        }
        static string BuildNumber(DeploymentRecord build)
        {
            return build!=null && build.Number>0?" #"+build.Number:"";
        }
        void OpenFlow(FlowRow row)
        {
            if(row==null || closed)return;
            var entry=latest.FirstOrDefault(e=>e.Id==row.Id)??row.Entry;
            if(entry==null || row.External==OwnsFlowEntry(entry))return;
            if(!row.External){OpenEntry(entry);return;}
            // 外部会话直接按线程打开，不能因目录匹配走到工单或独立工作区的入口。
            Reset();Module("Chats");ShowThread(entry);
        }
        async void DoFlow(FlowRow row)
        {
            if(row==null || !row.Enabled || closed || Busy)return;
            if(row.Restored)
            {
                var item=row.Checkpoint;
                if(!runningFlowActions.Add(item.Id))return;
                try
                {
                    RefreshFlowRows();
                    await RunAction(()=>ResumeRecovery(item),"Workflow");
                }
                finally
                {
                    runningFlowActions.Remove(item.Id);
                    RefreshRecoveryView();
                }
                return;
            }
            if(row.Step==null || row.Step.Action==WorkflowStep.Kind.Open)
            {
                if(row.Action=="查看日志" && row.Issue!=null)
                {
                    var review=ReviewFor(row.Issue,row.Id);
                    if(review!=null && review.Turn==row.Turn)await RunAction(()=>ShowBuildLog(review),"DeployLog");
                    return;
                }
                OpenFlow(row);
                if(row.Action=="核对推送")ReportResult(row.Detail,true);
                return;
            }
            try
            {
                var step=row.Step;
                string scope=ScopeOf(step.Review);
                if(client==null || client.Scope!=scope)await Activate(scope,openList:false);
                if(closed || client==null || client.Scope!=scope)return;
                var ticket=KnownTicket(step.Id)??new Ticket{Key=row.Key,Summary=row.Title,Project=row.Key.Split('-')[0]};
                await RunAction(()=>ExecuteStep(step,ticket),"Workflow");
                if(!closed && FlowVisible)RefreshFlowRows();
            }
            catch(Exception ex){if(!closed)Fail(ex);}
        }
    }
}
