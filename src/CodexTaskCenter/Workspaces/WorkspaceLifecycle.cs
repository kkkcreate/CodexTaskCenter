using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal Func<ChatView,Workspace,Task<Workspace>> PrepareWorkspace;
        bool writeChosen;
        internal string WorkRequest;

        internal void UseDirectory(string path)
        {
            if(workspace!=null || HasSession || Maintaining)return;
            dir=path;UpdatePath();
        }
        internal async Task EnsureWorkspace(string request=null)
        {
            if(Archived)throw new IOException("此对话已归档，请新建对话。");
            if(workspace!=null && workspace.Scope!="local" && thread!=null && !String.IsNullOrEmpty(workspace.ThreadId) && workspace.ThreadId!=thread)
                throw new IOException("此工作区属于另一条工单对话，请重新打开当前对话。");
            if(workspace!=null && workspace.Checking)throw new IOException("正在检查工作区，请稍后再发送。");
            if(PrepareWorkspace==null || Busy || ExternalRunning || (workspace==null && HasSession && ticket==null))return;
            if(workspace!=null && !workspace.Removed)return;
            WorkRequest=request??Draft;
            var active=await PrepareWorkspace(this,workspace);
            if(active==null)return;
            ResetConnection();
            workspace=active;dir=active.Folder;
            if(!writeChosen)writable=true;
            UpdatePath();
            if(thread==null && ticket==null)Get<TextBlock>("Heading").Text="新对话 · "+active.Branch;
            UpdateComposer();
        }

        internal void ReleaseConnection(Workspace item)
        {
            if(!item.Contains(dir) || Busy || sending || queuedTurn!=null)return;
            ResetConnection();
            if(!Archived && Root.IsVisible && source!=null)timer.Start();
        }
    }

    sealed partial class JiraBoard
    {
        internal bool CheckingWorktrees {get{return book.All.Any(w=>w.Checking);}}
        async Task<Workspace> PrepareForSend(ChatView view,Workspace released)
        {
            if(closed || current!=view || Busy)throw new InvalidOperationException("当前任务已切换，请重新发送。");
            if(released==null && selected==null && String.IsNullOrEmpty(Repo))return null;
            if(released!=null && !released.AutoReleased)throw new IOException("工作区已手动移除，请新建对话。");
            var root=released==null?Repo:released.Repository;
            if(released==null)
            {
                if(String.IsNullOrEmpty(root))return null;
                if(!Directory.Exists(root))throw new IOException("项目文件夹不可用。");
                view.UseDirectory(root);
                if(!Worktrees.HasRepository(root))return null;
                if(!basis.IsEnabled)
                {
                    if(selected!=null)throw new IOException("无法读取 Jira 项目的基准分支，请检查仓库和分支后重试。");
                    return null;
                }
            }
            var reference=released==null?Basis():released.BaseRef;
            var key=released!=null?released.Key:selected!=null?selected.Key:"LOCAL-"+DateTime.Now.ToString("yyyyMMddHHmmss");
            var scope=released!=null?released.Scope:selected!=null?client.Scope:"local";
            int seq=version;
            var w=released;
            Busy=true;
            using(Track("正在准备独立工作区"))
            try
            {
                if(w==null)
                {
                    // 配好仓库的 Jira 会话始终隔离，由 AI 负责创建。普通会话继续按任务意图判断。
                    var isolate=selected!=null || await view.NeedsIsolation(root);
                    if(seq!=version || closed || current!=view || Repo!=root)throw new IOException("项目已切换，已保留草稿。");
                    if(!isolate)return null;
                    w=await Task.Run(()=>Worktrees.Plan(root,reference,scope,key,prefs.WorktreeRoot));
                    if(seq!=version || closed || current!=view)throw new IOException("当前任务有变化，已暂停发送。");
                    w.Summary=selected==null?null:selected.Summary;w.AutoManaged=true;
                    await Task.Run(()=>Worktrees.PlanSafety(w,false));
                    if(seq!=version || closed || current!=view || Repo!=root || Basis()!=reference)throw new IOException("项目或分支已更改，请重新发送。");
                    await view.GitTask(w,"create");
                    if(selected!=null)w.ThreadId=view.ThreadId;
                    book.All.Add(w);
                }
                else
                {
                    await Task.Run(()=>Worktrees.PlanSafety(w,true));
                    await view.GitTask(w,"restore");
                    w.Removed=false;
                    try{await Task.Run(()=>{Worktrees.Verify(w);Worktrees.Latest(w);});}catch{w.Removed=true;throw;}
                    w.AutoReleased=false;
                }
                book.Save();
                foreach(var draft in chats.Where(pair=>pair.Value==view && pair.Key.EndsWith(":question")).Select(pair=>pair.Key).ToArray())chats.Remove(draft);
                chats[Identity(w)]=view;
                if(seq!=version || closed || current!=view)throw new IOException("已保留工作区，请在该任务中继续。");
                if(selected!=null){workspace=w;UpdateActions();}
                Rebuild();
                return w;
            }
            finally{Busy=false;}
        }

        // 验证触发的清理独立运行，保持其他会话和当前审批入口可操作。
        async void StartRelease(Workspace w)
        {
            try{await ReviewCompleted(w,true);}catch(Exception ex){Fail(ex);}
        }
        // 普通项目由完成事件触发，Jira 则保留现场直到用户验证。
        internal async Task ReviewCompleted(Workspace w,bool verified=false)
        {
            if(closed || w.Removed || w.Checking || w.LastState!="待验收" || String.IsNullOrEmpty(w.ThreadId) ||
                String.IsNullOrEmpty(w.TurnId) || IsRunning(w))return;
            if(verified ? !w.Accepted || w.Scope=="local" : w.Scope!="local" || !w.AutoManaged || w.ReviewedTurn==w.TurnId)return;
            var task=latest.FirstOrDefault(e=>e.Id==w.ThreadId);
            if(task!=null && (task.Turn!=w.TurnId || task.Status!="completed" || task.Request!=null))return;
            if(!verified && (task==null || !w.Contains(task.DirectoryPath)))return;
            if(task==null)task=new Entry{Id=w.ThreadId,Turn=w.TurnId,Project=w.Key,DirectoryPath=w.Folder};
            var view=chats.Values.FirstOrDefault(x=>w.Contains(x.Folder) && (x.ThreadId==null || x.ThreadId==w.ThreadId));
#if !TEST
            if(!verified && (view==null || view.LastCompleted!=w.TurnId))return;
#endif
            var turn=w.TurnId;
            var owner=w.ThreadId;
            w.Checking=true;
            if(workspace==w)UpdateActions();
            using(Track("正在检查并清理工作区 "+w.Key))
            try
            {

                try
                {
                    if(book.All.Any(x=>x!=w && !x.Removed && (x.Contains(w.Folder) || w.Contains(x.Folder))) ||
                        latest.Any(x=>x.Id!=owner && w.Contains(x.DirectoryPath)))
                        throw new IOException("有其他会话关联此目录，已暂停清理");
                    if(ChatView.UnsavedIn(w))throw new IOException("工作区有未保存的文件，已保留工作区。");
                    await ChatView.CloseWorkspaceTerminals(w);
                    if(view==null || view.Maintaining)throw new IOException("请在原会话中重试清理");
                    foreach(var chat in chats.Values.Distinct())chat.ReleaseConnection(w);
                    await view.GitTask(w,"inspect");
                    await Task.Run(()=>Worktrees.ValidateRelease(w));
                    if(closed || IsRunning(w) || w.ThreadId!=owner || w.TurnId!=turn || verified && !w.Accepted ||
                        latest.Any(e=>e.Id==owner ? e.Turn!=turn || e.Status!="completed" || e.Request!=null : w.Contains(e.DirectoryPath)))
                        throw new IOException("任务发生变化，暂不清理");
                    if(ChatView.UnsavedIn(w))throw new IOException("工作区有未保存的文件，已保留工作区。");
                    await view.GitTask(w,"remove");
                    await Task.Run(()=>Worktrees.ConfirmRelease(w));
                    w.Removed=w.AutoReleased=true;
                    w.Retained=null;
                    ResolveRemoval(w);
                    ArchiveRemoved(w);
                }
                catch(OperationCanceledException){w.Retained="已停止清理，工作区已保留。";}
                catch(Exception ex)
                {
                    w.Retained=ex.Message.Split('\n')[0];
                    RemovalFailed(w,ex.Message);
                    if(workspace==w || (current!=null && w.Contains(current.Folder)))ReportResult(w.Key+" 已保留工作区 · "+w.Retained,true);
                }
                w.ReviewedTurn=turn;
                book.Save();
            }
            catch(Exception ex){Fail(ex);}
            finally
            {
                w.Checking=false;
                if(!closed){Rebuild();UpdateActions();}
            }
        }
    }
}
