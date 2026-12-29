using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal bool PreparingTree;
        internal bool CanRebindWorkspace {get{return !closed && !IsBusy && !sending && !PreparingTree && queuedTurn==null && !ExternalRunning;}}
        internal void SetPreparing(bool value){PreparingTree=value;UpdateComposer();}
        internal void UseWorkspace(Workspace item)
        {
            ResetConnection();
            workspace=item;CheckedOutBranch=null;ChangeTreeRoot(item.Folder);
            if(!writeChosen)writable=true;
            UpdatePath();UpdateComposer();
        }
    }

    sealed partial class JiraBoard
    {
        // 创建工作区时正式对话可能还没有线程号。临时记录只参与展示，不能写进归档或审查记录。
        sealed class TreeTask
        {
            internal ChatView View;
            internal Entry Entry;
            internal Ticket Ticket;
            internal string Reference,Stage;
            internal Workspace Work;
            internal bool Running {get{return Entry.Status=="inProgress";}}
            internal string Issue {get{return Entry.Issue==null?null:Entry.Issue.Scope+"|"+Entry.Issue.Key;}}
        }
        readonly Dictionary<ChatView,TreeTask> treeTasks=new Dictionary<ChatView,TreeTask>();
        readonly HashSet<Workspace> pendingWorkspaceExpansion=new HashSet<Workspace>();
        TreeTask TreeFor(Entry entry)
        {
            return entry==null?null:treeTasks.Values.FirstOrDefault(t=>t.Entry==entry);
        }
        bool PreparingIssue(string issue)
        {
            return issue!=null && treeTasks.Values.Any(t=>t.Running && t.Issue==issue);
        }
        TreeTask BeginTree(ChatView view,Ticket ticket,string scope,string root,string reference,string title,string stage)
        {
            TreeTask previous;
            if(treeTasks.TryGetValue(view,out previous) && previous.Running)
                throw new IOException("当前会话正在准备工作区，请勿重复创建。");
            var item=new TreeTask{View=view,Ticket=ticket,Reference=reference,Stage=stage,
                Entry=new Entry{Id="preparing:"+Guid.NewGuid().ToString("N"),Start=Store.Now,Updated=Store.Now,
                    Issue=ticket==null?null:new IssueLink{Scope=scope,Key=ticket.Key,Summary=ticket.Summary},
                    Project=Path.GetFileName(root),DirectoryPath=root,ProjectRoot=root,Owned=true,
                    Title=ticket==null?title:ticket.Summary,Status="inProgress"}};
            treeTasks[view]=item;view.SetPreparing(true);
            view.ReportPreparation();
            if(current==view)chosen=item.Entry.Id;
            Rebuild();UpdateActions();
            return item;
        }
        void FinishTree(TreeTask item,Workspace work)
        {
            var view=item.View;
            view.SetPreparing(false);
            item.Work=work;
            view.EndPreparation(work);
            if(work==null || item.Ticket==null || view.ThreadId!=null)treeTasks.Remove(view);
            else
            {
                item.Stage="工作区已就绪";item.Entry.Status="ready";item.Entry.Updated=Store.Now;
                item.Entry.DirectoryPath=work.Folder;
            }
            if(work!=null)
            {
                foreach(var k in chats.Where(p=>p.Value==view && p.Key.EndsWith(":question")).Select(p=>p.Key).ToList())chats.Remove(k);
                BindWorkspaceChat(work,view);
                // 手动创建、首次发送和一键运行在此汇合。后台完成时只标记对应工单的这一个工作区。
                if(item.Issue==work.Match)pendingWorkspaceExpansion.Add(work);
                if(current==view)workspace=work;
            }
            if(closed)return;
            if(current==view && !treeTasks.ContainsKey(view))chosen=view.ThreadId??chats.Where(x=>x.Value==view).Select(x=>x.Key).FirstOrDefault()??"";
            Rebuild();UpdateActions();
        }
        IEnumerable<Entry> WithTreeTasks(IEnumerable<Entry> entries)
        {
            if(treeTasks.Count==0)return entries;
            var active=treeTasks.Values.Where(x=>x.Running || x.View.ThreadId==null && x.Work!=null && !x.Work.Removed).ToList();
            var hidden=new HashSet<string>(active.Select(x=>x.View.ThreadId).Where(x=>x!=null));
            return active.Select(t=>t.Entry).Concat(entries.Where(e=>!hidden.Contains(e.Id)));
        }
        void OpenTree(TreeTask activity,bool keepTab)
        {
            var view=activity.View;
            if(current==view && ChatVisible)return;
            if(activity.Ticket!=null)
            {
                if(client==null || client.Scope!=activity.Entry.Issue.Scope)throw new IOException("请先连接这张工单的 Jira 账号。");
                OpenTicket(activity.Ticket,activity.Entry,activity.Work,keepTab);
            }
            else
            {
                Reset();Module(keepTab?module:"Chats");chosen=activity.Entry.Id;Mount(view);Rebuild();
            }
        }
    }
}
