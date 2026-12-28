using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace TaskCenter
{
    enum JiraStage { Open,Verify,Paused,Closed }

    sealed partial class PlannedTask
    {
        public string JiraStatus,JiraStatusId;
        public bool JiraDone;
        internal static JiraStage Stage(string status,bool done)
        {
            var text=(status??"").Trim().ToLowerInvariant();
            if(text.Contains("待验证") || text.Contains("待验收") || text.Contains("待测试") ||
                text=="in verification" || text=="ready for testing" || text=="pending verification")return JiraStage.Verify;
            if(text.Contains("暂缓") || text.Contains("搁置") || text.Contains("挂起") || text.Contains("暂停") ||
                text=="on hold" || text=="deferred" || text=="paused")return JiraStage.Paused;
            if(done || text=="关闭" || text=="已关闭" || text=="已解决" || text=="完成" || text=="已完成" ||
                text=="closed" || text=="resolved" || text=="done")return JiraStage.Closed;
            return JiraStage.Open;
        }
        internal JiraStage Phase {get{return Key==null?JiraStage.Open:Stage(JiraStatus,JiraDone);}}
        // 空字符串表示 Jira 明确返回未分配，null 表示由本人处理或还没有可用的账号信息。
        public string OtherAssignee;
        internal bool Transferred {get{return Key!=null && !String.IsNullOrEmpty(OtherAssignee);}}
        internal static bool AssignedElsewhere(JiraClient api,Ticket ticket)
        {
            if(api==null || ticket==null || !ticket.AssignmentKnown || String.IsNullOrEmpty(ticket.AssigneeId))return false;
            var account=api.Self==null || String.IsNullOrEmpty(api.Self.Account)?api.User:api.Self.Account;
            return !String.IsNullOrWhiteSpace(account) && !String.Equals(ticket.AssigneeId,account,StringComparison.OrdinalIgnoreCase);
        }
        internal int AssignmentRevision;
        internal string AssignmentLabel
        {
            get{return Key==null || OtherAssignee==null?null:OtherAssignee==""?"未分配":"已转交 · "+OtherAssignee;}
        }
        internal static PlannedTask ForTicket(JiraClient api,Ticket ticket,DateTime date)
        {
            var plan=new PlannedTask{Title=ticket.Summary,Scope=api.Scope,Key=ticket.Key,Date=date};
            plan.ApplyAssignment(api,ticket);
            return plan;
        }
        internal bool ApplyAssignment(JiraClient api,Ticket ticket)
        {
            if(Scope!=api.Scope || Key!=ticket.Key || Key==null)return false;
            bool hasStatus=!String.IsNullOrWhiteSpace(ticket.Status);
            if(!ticket.AssignmentKnown && !hasStatus)return false;
            AssignmentRevision++;
            bool changed=hasStatus && (JiraStatus!=ticket.Status || JiraStatusId!=ticket.StatusId || JiraDone!=ticket.Done);
            if(changed){JiraStatus=ticket.Status;JiraStatusId=ticket.StatusId;JiraDone=ticket.Done;}
            if(!ticket.AssignmentKnown)return changed;
            string assignee=String.IsNullOrEmpty(ticket.AssigneeId)?"":
                !AssignedElsewhere(api,ticket)?null:
                String.IsNullOrWhiteSpace(ticket.Assignee)?ticket.AssigneeId:ticket.Assignee;
            if(OtherAssignee==assignee)return changed;
            OtherAssignee=assignee;
            return true;
        }
    }

    sealed partial class JiraBoard
    {
        void UpdatePlanAssignees(JiraClient api,IEnumerable<Ticket> rows,Dictionary<PlannedTask,int> revisions=null)
        {
            if(closed)return;
            var ticketsByKey=rows.Where(t=>!String.IsNullOrEmpty(t.Key)).GroupBy(t=>t.Key).ToDictionary(g=>g.Key,g=>g.First());
            var accepted=new HashSet<string>();
            bool changed=false;
            foreach(var plan in prefs.Plans.Where(p=>p.Scope==api.Scope && p.Key!=null))
            {
                int expected;
                // 轮询发出后可能已经在详情页完成转交，此时保留详情页回读的新值。
                if(revisions!=null && (!revisions.TryGetValue(plan,out expected) || expected!=plan.AssignmentRevision))continue;
                Ticket ticket;
                if(!ticketsByKey.TryGetValue(plan.Key,out ticket))continue;
                accepted.Add(plan.Key);
                changed|=plan.ApplyAssignment(api,ticket);
            }
            var fresh=new Dictionary<string,Ticket>();
            foreach(var ticket in ticketsByKey.Values)
            {
                if(revisions!=null && !accepted.Contains(ticket.Key))continue;
                string id=api.Scope+"|"+ticket.Key;
                fresh[id]=ticket;
                if(String.IsNullOrWhiteSpace(ticket.Status))continue;
                if(FlowVisible && revisions==null)flowTickets[id]=ticket;
                IssueProgress row;
                if(progressRows.TryGetValue(id,out row))
                {
                    if(revisions==null)row.Ticket=ticket;
                    else if(row.Ticket!=null)
                    {
                        row.Ticket.Status=ticket.Status;row.Ticket.StatusId=ticket.StatusId;row.Ticket.Done=ticket.Done;
                    }
                }
            }
            bool reviewsChanged=false;
            foreach(var review in prefs.ThreadReviews.Values)
            {
                Ticket ticket;
                if(review!=null && review.Issue!=null && fresh.TryGetValue(review.Issue,out ticket))reviewsChanged|=review.ReadJira(ticket,api);
            }
            if(reviewsChanged || changed)foreach(var entry in latest)prefs.ApplyReview(entry);
            foreach(var ticket in fresh.Values)ObserveCompletion(api,ticket);
            if(fresh.Count>0)RefreshRowSteps();
            changed|=reviewsChanged;
            if(!changed)return;
            try{prefs.Save(prefsFile);}
            catch(Exception ex){Fail(ex);}
            RefreshPlans();
            if(FlowVisible)RefreshFlowRows();
            if(reviewsChanged){UpdateActions();if(shell!=null)shell.RefreshCards();}
        }
        void SyncPlanAssignees(bool force=false)
        {
            if(closed)return;
            foreach(var session in sessions.Values.ToList())
            {
                if(session.Client==null || session.CheckingAssignments || (!force && session.NextAssignments>DateTime.UtcNow))continue;
                var revisions=prefs.Plans.Where(p=>p.Scope==session.Client.Scope && JiraClient.ValidKey(p.Key))
                    .ToDictionary(p=>p,p=>p.AssignmentRevision);
                var monitored=CompletionKeys(session.Client);
                if(revisions.Count>0 || monitored.Length>0)CheckPlanAssignments(session,revisions,monitored);
            }
        }
        async void CheckPlanAssignments(Session session,Dictionary<PlannedTask,int> revisions,string[] monitored)
        {
            var api=session.Client;
            session.CheckingAssignments=true;
            try
            {
                var planned=new HashSet<string>(revisions.Keys.Select(p=>p.Key));
                var keys=planned.Union(monitored).ToArray();
                for(int i=0;i<keys.Length;i+=40)
                {
                    string query="key in ("+String.Join(",",keys.Skip(i).Take(40))+")";
                    int offset=0;
                    while(true)
                    {
                        var page=await Task.Run(()=>api.Search(query,offset,40,true));
                        Session active;
                        if(closed || !sessions.TryGetValue(api.Scope,out active) || active.Client!=api)return;
                        UpdatePlanAssignees(api,page.Rows,revisions);
                        var other=page.Rows.Where(t=>!planned.Contains(t.Key) && monitored.Contains(t.Key)).ToArray();
                        if(other.Length>0)UpdatePlanAssignees(api,other);
                        offset+=page.Rows.Count;
                        if(offset>=page.Total || page.Rows.Count==0)break;
                    }
                }
            }
            // 断网、无权访问或返回数据不完整时保留原标记，下一轮重新核对。
            catch(System.IO.IOException){}
            catch(System.IO.InvalidDataException){}
            catch(FormatException){}
            catch(System.Net.WebException){}
            catch(ArgumentException){}
            catch(InvalidOperationException){}
            finally
            {
                session.CheckingAssignments=false;
                session.NextAssignments=DateTime.UtcNow.AddMinutes(1);
            }
        }
    }
}
