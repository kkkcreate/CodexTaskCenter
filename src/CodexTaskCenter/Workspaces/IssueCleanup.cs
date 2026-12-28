using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        void RegisterCreatedTree(Workspace parent,ExtraTree extra)
        {
            if(closed || !book.All.Contains(parent) || parent.Removed || parent.Match!=extra.Issue ||
                !parent.AutoManaged || parent.Scope=="local" || parent.ThreadId!=extra.Thread ||
                book.All.Any(w=>!w.Removed && w.Contains(extra.Folder)) ||
                book.All.SelectMany(w=>w.AddedTrees).Any(t=>!t.Removed && String.Equals(t.Folder,extra.Folder,StringComparison.OrdinalIgnoreCase)))return;
            parent.AddedTrees.Add(extra);
            try{book.Save();}catch{parent.AddedTrees.Remove(extra);throw;}
        }

        bool CompletedSibling(Workspace parent)
        {
            if(parent.Removed || parent.Scope=="local" || !parent.AutoManaged || String.IsNullOrEmpty(parent.ThreadId) ||
                String.IsNullOrEmpty(parent.TurnId) || parent.AwaitDeployment || parent.AwaitOnline)return false;
            var record=ReviewFor(parent.Match,parent.ThreadId);
            if(record==null || !record.Matches(parent.ThreadId,parent.TurnId) || record.Status!="completed" || record.Transferred)return false;
            // 另一条还在验收、交付或部署的独立对话有自己的完成节点。
            return record.OnlineVerified || !record.Verified && (prefs.Archived(parent.ThreadId) || prefs.HistoryOnly(parent.ThreadId,parent.TurnId));
        }
        void CheckReleaseScope(Workspace w,IssueReview final)
        {
            if(closed || w.Scope=="local" || !w.AutoManaged || w.Match!=final.Issue || !final.CleanOnFinish || !final.OnlineVerified ||
                !final.Verified || !final.Deployed || final.Deployment==null || final.Deployment.Result!="SUCCESS" || final.Deployment.Number<=0 ||
                final.Status!="completed" || String.IsNullOrEmpty(final.Thread) || String.IsNullOrEmpty(final.Turn) ||
                final!=ReviewFor(final.Issue,final.Thread) || prefs.Transferred(final.Issue) ||
                latest.Any(e=>e.Id==final.Thread && (e.Turn!=final.Turn || e.Status!="completed" || e.Request!=null)))
                throw new IOException("工单完成状态已变化，已保留工作区。");
            IssueLink owner;
            if(String.IsNullOrEmpty(w.ThreadId) || prefs.IssueChats.TryGetValue(w.ThreadId,out owner) &&
                (owner==null || owner.Scope!=w.Scope || owner.Key!=w.Key) ||
                latest.Any(e=>e.Id!=w.ThreadId && w.Contains(e.DirectoryPath)) ||
                chats.Values.Any(v=>!v.Archived && v.ThreadId!=w.ThreadId && w.Contains(v.Folder)))
                throw new IOException("其他会话仍关联此目录，已保留工作区。");
        }

        readonly HashSet<string> releasingIssues=new HashSet<string>();
        async void StartRelease(IssueReview final)
        {
            if(!releasingIssues.Add(final.Issue))return;
            try
            {
                // 按站点、账号及完整工单号限定范围，串行执行，避免同仓库并发改写 Git 登记。
                var owners=book.All.Where(w=>w.Match==final.Issue && w.AutoManaged && w.Scope!="local" &&
                    (final.Matches(w.ThreadId,w.TurnId) || CompletedSibling(w))).OrderByDescending(w=>final.Matches(w.ThreadId,w.TurnId)).ToArray();
                foreach(var parent in owners)
                {
                    if(closed || !final.OnlineVerified)break;
                    if(parent.Checking || IsRunning(parent) || DeferRemoval(parent))continue;
                    foreach(var extra in parent.AddedTrees.Where(x=>!x.Removed).ToArray())
                        await RemoveExtra(parent,extra,final);
                    if(!parent.Removed && !closed)await RemoveLocal(parent,final);
                }
            }
            catch(Exception ex){if(!closed)Fail(ex);}
            finally{releasingIssues.Remove(final.Issue);if(!closed)Rebuild();}
        }

        async Task RemoveExtra(Workspace parent,ExtraTree extra,IssueReview final,Func<Workspace,Task> jiraCheck=null)
        {
            if(DeferRemoval(parent))return;
            var item=Worktrees.ExtraWorkspace(parent,extra);
            var turn=parent.TurnId;
            Action guard=()=>{
                if(jiraCheck==null)CheckReleaseScope(item,final);
                if(!book.All.Contains(parent) || parent.ThreadId!=item.ThreadId || parent.TurnId!=turn || !parent.AddedTrees.Contains(extra) ||
                    jiraCheck==null && !final.Matches(parent.ThreadId,turn) && !CompletedSibling(parent) || IsRunning(parent) || extra.Removed ||
                    book.All.SelectMany(x=>x.AddedTrees).Any(other=>other!=extra && !other.Removed &&
                        String.Equals(other.Folder,item.Folder,StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("附加工作区的会话或登记已变化。");
                var block=Occupied(item);
                if(block!=null)throw new IOException(block);
            };
            ChatView.removing.Add(item);
            parent.Checking=true;
            using(Track("正在清理附加工作区",TaskCaption(item.Key,item.Summary),()=>{if(final!=null)ShowReviewTask(final);else OpenWorkspace(parent,WorkspaceEntry(parent));}))
            try
            {
                if(!closed){UpdateActions();if(FlowVisible)RefreshFlowRows();}
                guard();
                var check=await Task.Run(()=>Worktrees.CheckRelease(item));
                if(DeferRemoval(parent))return;
                if(!String.IsNullOrEmpty(check.Warning))throw new IOException("未确认推送，"+check.Warning);
                if(check.HasIgnoredFiles)
                {
                    extra.Retained=Worktrees.ReleaseCheck.IgnoredReason;
                    book.Save();return;
                }
                if(jiraCheck!=null)await jiraCheck(item);
                if(DeferRemoval(parent))return;
                guard();
                await Task.Run(()=>Worktrees.Remove(item,check.Snapshot));
                extra.Removed=true;extra.Retained=null;
                book.Save();
                ResolveRemoval(parent,item.Folder);
            }
            catch(Exception ex)
            {
                if(!extra.Removed && DeferRemoval(parent))return;
                extra.Retained=ex.GetBaseException().Message;
                try{book.Save();}catch(Exception save){extra.Retained+="\n"+save.Message;}
                if(!closed)RecordFailure(new TaskNotice{Kind="cleanup",Target=item.Folder,Title=item.Key+" · 附加工作区清理未完成"}.ForWorkspace(parent),
                    item.Folder+"\n"+extra.Retained,true);
            }
            finally
            {
                ChatView.removing.Remove(item);parent.Checking=false;
                if(!closed)UpdateActions();
            }
        }
    }
}
