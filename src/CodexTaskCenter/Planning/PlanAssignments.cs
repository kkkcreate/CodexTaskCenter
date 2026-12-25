using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class PlannedTask
    {
        // 空字符串表示 Jira 明确返回未分配，null 表示由本人处理或还没有可用的账号信息。
        public string OtherAssignee;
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
            if(!ticket.AssignmentKnown || Scope!=api.Scope || Key!=ticket.Key || Key==null)return false;
            AssignmentRevision++;
            var account=api.Self==null || String.IsNullOrEmpty(api.Self.Account)?api.User:api.Self.Account;
            string assignee=String.IsNullOrEmpty(ticket.AssigneeId)?"":
                String.Equals(ticket.AssigneeId,account,StringComparison.OrdinalIgnoreCase)?null:
                String.IsNullOrWhiteSpace(ticket.Assignee)?ticket.AssigneeId:ticket.Assignee;
            if(OtherAssignee==assignee)return false;
            OtherAssignee=assignee;
            return true;
        }
    }

    sealed partial class JiraBoard
    {
        void UpdatePlanAssignees(JiraClient api,IEnumerable<Ticket> rows,Dictionary<PlannedTask,int> revisions=null)
        {
            if(closed || prefs.Plans.Count==0)return;
            var ticketsByKey=rows.ToLookup(t=>t.Key);
            bool changed=false;
            foreach(var plan in prefs.Plans.Where(p=>p.Scope==api.Scope && p.Key!=null))
            {
                int expected;
                // 轮询发出后可能已经在详情页完成转交，此时保留详情页回读的新值。
                if(revisions!=null && (!revisions.TryGetValue(plan,out expected) || expected!=plan.AssignmentRevision))continue;
                var ticket=ticketsByKey[plan.Key].FirstOrDefault();
                if(ticket!=null)changed|=plan.ApplyAssignment(api,ticket);
            }
            if(!changed)return;
            try{prefs.Save(prefsFile);}
            catch(Exception ex){Fail(ex);}
            if(Planning)RefreshPlans();
        }
        void SyncPlanAssignees(bool force=false)
        {
            if(closed || prefs.Plans.Count==0)return;
            foreach(var session in sessions.Values.ToList())
            {
                if(session.Client==null || session.CheckingAssignments || (!force && session.NextAssignments>DateTime.UtcNow))continue;
                var revisions=prefs.Plans.Where(p=>p.Scope==session.Client.Scope && JiraClient.ValidKey(p.Key))
                    .ToDictionary(p=>p,p=>p.AssignmentRevision);
                if(revisions.Count>0)CheckPlanAssignments(session,revisions);
            }
        }
        async void CheckPlanAssignments(Session session,Dictionary<PlannedTask,int> revisions)
        {
            var api=session.Client;
            session.CheckingAssignments=true;
            try
            {
                var keys=revisions.Keys.Select(p=>p.Key).Distinct().ToArray();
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
