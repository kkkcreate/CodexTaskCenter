using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        // 只有用户显式勾选的完成状态能触发清理。普通状态分类和本地缓存只能用于展示。
        readonly Dictionary<string,string> completedJira=new Dictionary<string,string>();
        readonly Dictionary<string,string> retainedJira=new Dictionary<string,string>();
        // 用户正在处理清理失败时，由该次回复决定是否续跑。后台同步仍记录状态，但不重复发起清理。
        readonly Dictionary<string,TaskNotice> cleanupReplies=new Dictionary<string,TaskNotice>();
        void PauseCleanupForReply(TaskNotice notice)
        {
            if(notice.Kind!="cleanup" && notice.Kind!="remove" || notice.Issue==null || !completedJira.ContainsKey(notice.Issue))return;
            cleanupReplies[notice.Issue]=notice;
        }
        void EndCleanupReply(TaskNotice notice)
        {
            TaskNotice active;
            if(notice.Issue!=null && cleanupReplies.TryGetValue(notice.Issue,out active) && active==notice)
                cleanupReplies.Remove(notice.Issue);
        }
        static bool CompletionCandidate(Workspace w)
        {
            return w.AutoManaged && w.Scope!="local" && JiraClient.ValidKey(w.Key) &&
                (!w.Removed || w.AddedTrees.Any(x=>!x.Removed));
        }
        string[] CompletionKeys(JiraClient api)
        {
            Dictionary<string,string> rules;
            if(!prefs.DevelopmentStatuses.TryGetValue(api.Scope,out rules) || rules==null || rules.Count==0)return new string[0];
            return book.All.Where(w=>w.Scope==api.Scope && CompletionCandidate(w)).Select(w=>w.Key).Distinct().ToArray();
        }
        bool MatchesCompletion(JiraClient api,Ticket ticket)
        {
            Dictionary<string,string> rules;
            return !closed && ticket!=null && JiraClient.ValidKey(ticket.Key) &&
                prefs.DevelopmentStatuses.TryGetValue(api.Scope,out rules) && rules!=null && rules.Count>0 &&
                prefs.DevelopmentComplete(api.Scope,ticket.StatusId,ticket.Status,ticket.Done) &&
                !PlannedTask.AssignedElsewhere(api,ticket) && !prefs.Transferred(api.Scope+"|"+ticket.Key);
        }
        void ObserveCompletion(JiraClient api,Ticket ticket)
        {
            if(String.IsNullOrWhiteSpace(ticket.Status))return;
            string id=api.Scope+"|"+ticket.Key;
            if(!MatchesCompletion(api,ticket))
            {
                completedJira.Remove(id);retainedJira.Remove(id);cleanupReplies.Remove(id);return;
            }
            var owners=book.All.Where(w=>w.Match==id && CompletionCandidate(w)).ToArray();
            if(owners.Length==0){cleanupReplies.Remove(id);return;}
            string status=ticket.StatusId??ticket.Status,previous;
            TaskNotice reply;
            if(cleanupReplies.TryGetValue(id,out reply))
            {
                if(completedJira.TryGetValue(id,out previous) && previous==status &&
                    owners.Any(w=>w==reply.Work && w.ThreadId==reply.Thread))return;
                cleanupReplies.Remove(id);
            }
            completedJira[id]=status;
            if(!releasingIssues.Contains(id) && !owners.Any(w=>w.Checking || DeferRemoval(w)))
                ReleaseCompletedIssue(api,ticket,id,owners);
        }

        // 输入、确认和跟进中的状态只是暂时占用，等下一次同步再检查，不能把草稿当作清理失败。
        bool DeferRemoval(Workspace w)
        {
            return closed || InlinePrompt.Active || cleanupReplies.ContainsKey(w.Match) || HasWorkspaceDraft(w) ||
                w.AddedTrees.Any(t=>!t.Removed && HasWorkspaceDraft(Worktrees.ExtraWorkspace(w,t)));
        }

        void CheckJiraOwner(Workspace w,string id)
        {
            IssueLink link;
            if(w.Match!=id || !w.AutoManaged || w.Scope=="local" ||
                !String.IsNullOrEmpty(w.ThreadId) && prefs.IssueChats.TryGetValue(w.ThreadId,out link) &&
                (link==null || link.Scope!=w.Scope || link.Key!=w.Key))
                throw new IOException("工作区所属会话已变化。");
            if(PreparingIssue(id) || liveIssues.ContainsKey(id) || IsRunning(w) ||
                prefs.ThreadReviews.Values.Any(r=>r!=null && r.Issue==id && Deploying(r)))
                throw new IOException("还有会话在执行、等待回复或部署。");
            if(latest.Any(e=>e.Id!=w.ThreadId && w.Contains(e.DirectoryPath)) ||
                chats.Values.Any(v=>!v.Archived && w.Contains(v.Folder) && v.ThreadId!=w.ThreadId))
                throw new IOException("目录仍有关联的其他会话。");
            if(!String.IsNullOrEmpty(w.ThreadId))
            {
                var entry=latest.FirstOrDefault(e=>e.Id==w.ThreadId);
                var review=ReviewFor(id,w.ThreadId);
                if(entry!=null ? entry.Status!="completed" || entry.Request!=null || w.TurnId!=null && w.TurnId!=entry.Turn :
                    review!=null ? review.Status!="completed" || w.TurnId!=null && w.TurnId!=review.Turn :
                    !w.Accepted && w.LastState!="待验收" && w.LastState!="已完成")
                    throw new IOException("对话未正常结束或无法核实最后一轮状态。");
            }
            var block=Occupied(w);
            if(block!=null)throw new IOException(block);
        }

        async void ReleaseCompletedIssue(JiraClient api,Ticket ticket,string id,Workspace[] owners)
        {
            if(!releasingIssues.Add(id))return;
            string status=completedJira[id];
            try
            {
                Action check=()=>{
                    Session session;
                    string active;
                    if(closed || !sessions.TryGetValue(api.Scope,out session) || session.Client!=api ||
                        !completedJira.TryGetValue(id,out active) || active!=status || !MatchesCompletion(api,ticket))
                        throw new IOException("Jira 账号或工单状态发生变化。");
                    foreach(var w in book.All.Where(x=>x.Match==id && CompletionCandidate(x)))
                    {
                        if(!owners.Contains(w) || w.Checking && !ChatView.removing.Any(x=>x.Match==id && x.ThreadId==w.ThreadId))
                            throw new IOException("工作区正在使用或登记已变化。");
                        CheckJiraOwner(w,id);
                    }
                };
                // 重新读取工单，避免离线缓存、较早的查询或刚被重新打开的工单触发移除。
                Func<Workspace,Task> confirm=async item=>{
                    check();
                    var page=await Task.Run(()=>api.Search("key = "+ticket.Key,0,1,true));
                    var fresh=page.Rows.SingleOrDefault(t=>t.Key==ticket.Key);
                    if(!MatchesCompletion(api,fresh) || (fresh.StatusId??fresh.Status)!=status)
                        throw new IOException("未能确认 Jira 仍处于已配置的完成状态。");
                    check();CheckJiraOwner(item,id);
                };
                foreach(var w in owners.Where(x=>!x.Removed && !Directory.Exists(x.Folder)))await ReconcileMissing(w);
                if(!owners.Any(CompletionCandidate)){completedJira.Remove(id);retainedJira.Remove(id);return;}
                if(owners.Any(DeferRemoval))return;
                string fingerprint=status+"|"+String.Join("|",owners.Select(w=>w.Tag+":"+w.ThreadId+":"+w.TurnId+":"+w.AddedTrees.Count));
                string blocked;
                if(retainedJira.TryGetValue(id,out blocked) && blocked==fingerprint)return;
                check();
                retainedJira.Remove(id);
                foreach(var w in owners)
                {
                    check();
                    foreach(var extra in w.AddedTrees.Where(t=>!t.Removed).ToArray())
                        await RemoveExtra(w,extra,null,confirm);
                    if(!w.Removed)await RemoveLocal(w,null,confirm);
                }
                if(owners.Any(DeferRemoval))return;
                if(owners.Any(CompletionCandidate))retainedJira[id]=fingerprint;
                else completedJira.Remove(id);
            }
            catch(Exception ex)
            {
                string reason=ex.GetBaseException().Message,previous;
                string active;
                if(!closed && completedJira.TryGetValue(id,out active) && active==status && !owners.Any(DeferRemoval) &&
                    (!retainedJira.TryGetValue(id,out previous) || previous!=reason))
                {
                    retainedJira[id]=reason;
                    foreach(var owner in owners.Where(CompletionCandidate))
                        RecordFailure(new TaskNotice{Kind="cleanup",Target=owner.Tag,Title=ticket.Key+" · Jira 已完成，工作区已保留"}.ForWorkspace(owner),
                            reason+" 请确认后再清理。",true);
                }
            }
            finally{releasingIssues.Remove(id);}
        }
    }
}
