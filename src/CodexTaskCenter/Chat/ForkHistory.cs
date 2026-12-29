using System;
using System.Collections.Generic;
using System.Linq;

namespace TaskCenter
{
    // 未发送首条消息的分支可能暂时没有独立轮次。仅记录定位信息，不复制消息或修改原会话。
    sealed class ChatFork
    {
        public string Group,Parent,ParentTurn,Title,Folder,Project,ProjectRoot;
        public bool Parallel,Started;
        public string WorkspaceTag;
        public ArchivedChat Original;
        public long Created;
    }

    sealed partial class JiraBoard
    {
        string ForkRoot(string id)
        {
            ChatFork fork;
            if(String.IsNullOrEmpty(id))return null;
            if(prefs.Forks.TryGetValue(id,out fork))return fork.Group;
            return prefs.Forks.Values.Any(f=>f.Group==id)?id:null;
        }
        long ForkTime(Entry e)
        {
            ChatFork fork;
            return e.Id!=null && prefs.Forks.TryGetValue(e.Id,out fork)?fork.Created:0;
        }
        Entry LatestFork(Entry entry)
        {
            var group=ForkRoot(entry.Id);
            return group==null?null:latest.Where(e=>ForkRoot(e.Id)==group && !prefs.HistoryOnly(e.Id,e.Turn))
                .OrderByDescending(e=>Math.Max(ForkTime(e),LastActivity(e))).ThenByDescending(ForkTime).FirstOrDefault();
        }
        void RestoreForks()
        {
            if(prefs.Forks.Count==0)return;
            var indexed=latest.ToLookup(e=>e.Id);
            bool changed=false;
            foreach(var pair in prefs.Forks)
            {
                var fork=pair.Value;
                if(fork.Started || prefs.Archived(pair.Key))continue;
                var entry=indexed[pair.Key].FirstOrDefault();
                if(entry!=null && entry.Status!="ready" && (entry.Turn!=fork.ParentTurn || entry.Request!=null) &&
                    (entry.Start==0 || entry.Start>=fork.Created))
                {
                    fork.Started=true;changed=true;continue;
                }
                if(entry!=null)latest.Remove(entry);
                IssueLink issue;
                prefs.IssueChats.TryGetValue(pair.Key,out issue);
                latest.Add(new Entry{Id=pair.Key,Title=fork.Title,DirectoryPath=fork.Folder,Project=fork.Project,ProjectRoot=fork.ProjectRoot,
                    Updated=fork.Created,Status="ready",Owned=true,Issue=issue});
            }
            if(changed)try{prefs.Save(prefsFile);}catch(Exception ex){Fail(ex);}
        }
        void PrepareForkTabs(ChatView view,Entry entry,Ticket ticket)
        {
            var group=ForkRoot(entry.Id);
            if(group==null)return;
            view.ForkGroup=ticket==null?group:null;
            view.ReopenIssue();
            // 重新启动后也恢复并行的对话，用户在本次运行中主动关闭的页签保持关闭。
            foreach(var peer in latest.Where(e=>e.Id!=entry.Id && ForkRoot(e.Id)==group))
            {
                if(chats.Values.Any(c=>c.ThreadId==peer.Id) || prefs.HistoryOnly(peer.Id,peer.Turn) && peer.Status!="inProgress" && peer.Request==null)continue;
                if(ticket!=null)
                {
                    var link=LinkedIssue(peer);
                    if(link==null || link.Scope!=client.Scope || link.Key!=ticket.Key)continue;
                }
                var other=FindChat("thread:"+peer.Id,peer,ticket==null?null:For(ticket,peer),null);
                if(ticket==null)other.ForkGroup=group;
                else
                {
                    other.SetTicket(ticket,client);
                    if(!other.Archived)other.PrepareWorkspace=PrepareForSend;
                }
            }
        }
        bool SameTabs(ChatView view)
        {
            if(view==null || closed)return false;
            return selected!=null?CurrentIssue(view):current!=null && current.ForkGroup!=null && view.ForkGroup==current.ForkGroup;
        }
        IEnumerable<Entry> TabHistory(ChatView view)
        {
            if(selected!=null)return IssueHistoryEntries(selected.Key);
            return latest.Concat(prefs.Archives.Values.Select(a=>a.History()))
                .Concat(prefs.Forks.Values.Where(f=>f.Original!=null).Select(f=>f.Original.History())).Where(e=>ForkRoot(e.Id)==view.ForkGroup)
                .OrderByDescending(e=>Math.Max(ForkTime(e),LastActivity(e))).ThenByDescending(ForkTime)
                .GroupBy(e=>e.Id).Select(g=>g.First());
        }
    }
}
