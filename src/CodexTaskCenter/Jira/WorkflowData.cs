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
        sealed class FlowRow
        {
            public string Id {get;set;}
            public string Key {get;set;}
            public string Title {get;set;}
            public string Project {get;set;}
            public string Workspace {get;set;}
            public string Status {get;set;}
            public string Updated {get;set;}
            public string Action {get;set;}
            public string Detail {get;set;}
            public string Person {get;set;}
            public bool Mine {get;set;}
            public bool Enabled {get;set;}
            public long Time {get;set;}
            internal Entry Entry;
            internal WorkflowStep Step;
            internal string Issue;
        }

        readonly Dictionary<string,Ticket> flowTickets=new Dictionary<string,Ticket>();
        DateTime nextFlowRefresh;
        bool flowRefreshing;
        bool FlowVisible {get{return UI<ContentControl>("FlowHome").Visibility==Visibility.Visible;}}

        void OpenWorkflow()
        {
            if(closed || Busy && !Listing)return;
            var host=UI<ContentControl>("FlowHome");
            if(host.Content==null)SetupWorkflowView(host);
            Settings(false);Show("Work",false);Show("FlowHome",true);
            SelectRail("Workflow");
            RefreshProgress();
            RefreshFlowRows();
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
                var links=prefs.IssueReviews.Where(p=>p.Value!=null && !p.Value.OnlineVerified && p.Key.Contains("|"))
                    .Select(p=>p.Key).Concat(liveIssues.Keys).Distinct().ToArray();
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
        IEnumerable<Entry> FlowEntries()
        {
            var seen=new HashSet<string>();
            foreach(var e in WorkspaceEntries(latest.Where(x=>x.Status=="inProgress" || x.Request!=null || !prefs.HistoryOnly(x.Id,x.Turn))))
                if(!String.IsNullOrEmpty(e.Id) && e.Status!="ready" && seen.Add(e.Id))yield return e;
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
                seen.Add(e.Id);yield return e;
            }
        }
        void RefreshFlowRows()
        {
            long now=Store.Now;
            var rows=FlowEntries().Select(e=>FlowTask(e,now)).OrderByDescending(r=>r.Time).ToList();
            UpdateWorkflowView(rows);
        }

        FlowRow FlowTask(Entry e,long now)
        {
            var link=LinkedIssue(e);
            string id=link!=null && !String.IsNullOrEmpty(link.Scope) && JiraClient.ValidKey(link.Key)?link.Scope+"|"+link.Key:null;
            var review=id==null?null:ReviewFor(id,e.Id);
            if(review!=null && review.Turn!=e.Turn)review=null;
            var t=KnownTicket(id);
            string workspaceName=ProjectCaption(e);
            var row=new FlowRow{Id=e.Id,Entry=e,Issue=id,Key=link==null?"":link.Key,Workspace=workspaceName,
                Time=LastActivity(e),Title=link==null?e.Title:IssueSummary(link),Person=t==null?null:t.Assignee,
                Project=id==null?"本地会话":!String.IsNullOrWhiteSpace(t==null?null:t.ProjectName)?t.ProjectName:link.Key.Split('-')[0]};
            if(t!=null && !String.IsNullOrWhiteSpace(t.Summary))row.Title=t.Summary;
            if(String.IsNullOrWhiteSpace(row.Title) || row.Title=="工单会话")row.Title=e.Title??row.Key;
            if(review!=null && review.Deployment!=null && review.Deployment.Finished!=default(DateTime))
                row.Time=Math.Max(row.Time,new DateTimeOffset(review.Deployment.Finished).ToUnixTimeSeconds());
            row.Updated=FlowTime(row.Time,now);
            row.Enabled=true;
            if(e.Request!=null)
            {
                row.Status="待回复";row.Action=e.Request=="待批准权限"?"去批准":"去回复";row.Detail=e.Request;
            }
            else if(e.Status=="inProgress")
            {
                row.Status="进行中";row.Action="查看进度";row.Detail=e.Label(now);
            }
            else if(id!=null && DevelopmentComplete(id))
            {
                row.Status="已完成";row.Detail="Jira 状态已满足开发完成规则。";
            }
            else if(e.Status=="failed" || e.Status=="interrupted")
            {
                row.Status="异常";row.Action="继续处理";row.Detail=e.Status=="failed"?"执行失败，打开会话查看错误。":"本轮执行已中断。";
            }
            else if(review!=null && (review.Pending || review.AwaitDeployment || review.AwaitOnline))
            {
                row.Status=review.AwaitDeployment?"待部署":"待验证";
                row.Detail=review.AwaitDeployment?"已完成本地验证，等待部署。":review.AwaitOnline?"构建成功，请在开发环境验证后再确认。":"请在本地验证本轮修改，再提交并推送。";
                if(review.Pending && !String.IsNullOrWhiteSpace(review.DeliveryError))row.Detail=review.DeliveryError;
                if(review.AwaitDeployment && review.Deployment!=null)
                    row.Detail=review.Deployment.Pending?(review.Deployment.Number==0?"正在等待构建。":"正在构建。"):"上次构建结果为 "+review.Deployment.Result+"。";
                // 并行分支各占一行。跨轮次或同一工单还有活动会话时只打开对应会话。
                var step=review==ReviewFor(id,null) && !liveIssues.ContainsKey(id)?CurrentStep(id,ProgressLabel(id)):null;
                if(step!=null && step.Visible)
                {
                    row.Step=step;row.Action=step.Title;row.Enabled=step.Enabled;
                }
                else row.Action="打开会话";
            }
            else if(e.AwaitingVerification || e.PendingDeployment)
            {
                row.Status=e.PendingDeployment?"待部署":"待验证";row.Action=e.PendingDeployment?"去部署":"去验证";row.Detail=e.Label(now);
            }
            else
            {
                row.Status="已完成";row.Detail=e.Unread?"处理已结束，结果尚未查看。":"处理已结束。";
            }
            row.Mine=row.Enabled && row.Status!="进行中" && row.Status!="已完成";
            return row;
        }
        void OpenFlow(FlowRow row)
        {
            if(row==null || closed)return;
            var entry=latest.FirstOrDefault(e=>e.Id==row.Id)??row.Entry;
            if(entry!=null)OpenEntry(entry);
        }
        async void DoFlow(FlowRow row)
        {
            if(row==null || !row.Enabled || closed || Busy)return;
            if(row.Step==null || row.Step.Action==WorkflowStep.Kind.Open){OpenFlow(row);return;}
            try
            {
                var step=row.Step;
                string scope=ScopeOf(step.Review);
                if(client==null || client.Scope!=scope)await Activate(scope);
                if(closed || client==null || client.Scope!=scope)return;
                var ticket=KnownTicket(step.Id)??new Ticket{Key=row.Key,Summary=row.Title,Project=row.Key.Split('-')[0]};
                await RunAction(()=>ExecuteStep(step,ticket));
                if(!closed && FlowVisible)RefreshFlowRows();
            }
            catch(Exception ex){if(!closed)Fail(ex);}
        }
    }
}
