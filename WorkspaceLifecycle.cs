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
            if(workspace!=null && workspace.Checking)throw new IOException("正在检查工作区，请稍后再发送。");
            if(PrepareWorkspace==null || Busy || ExternalRunning || (workspace==null && HasSession && ticket==null))return;
            if(workspace!=null && !workspace.Removed)return;
            if(TerminalBusy && ticket!=null)throw new IOException("请先停止当前目录的终端命令，再创建工作区。");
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
            if(!item.Contains(dir) || Busy || sending || queuedTurn!=null || TerminalBusy)return;
            CloseShell();
            ResetConnection();
            if(Root.IsVisible && source!=null)timer.Start();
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
            try
            {
                if(w!=null)Say("正在恢复任务分支…");
                if(w==null)
                {
                    // 配好仓库的 Jira 会话始终隔离，由 AI 负责创建。普通会话继续按任务意图判断。
                    var isolate=selected!=null || await view.NeedsIsolation(root);
                    if(seq!=version || closed || current!=view || Repo!=root)throw new IOException("项目已切换，已保留草稿。");
                    if(!isolate)return null;
                    w=await Task.Run(()=>Worktrees.Plan(root,reference,scope,key));
                    if(seq!=version || closed || current!=view)throw new IOException("当前任务有变化，已暂停发送。");
                    w.Summary=selected==null?null:selected.Summary;w.AutoManaged=true;
                    await Task.Run(()=>Worktrees.PlanSafety(w,false));
                    if(seq!=version || closed || current!=view || Repo!=root || Basis()!=reference)throw new IOException("项目或分支已更改，请重新发送。");
                    await view.GitTask(w,"create");
                    await Task.Run(()=>Worktrees.Verify(w));
                    book.All.Add(w);
                }
                else
                {
                    await Task.Run(()=>Worktrees.PlanSafety(w,true));
                    await view.GitTask(w,"restore");
                    w.Removed=false;
                    try{await Task.Run(()=>Worktrees.Verify(w));}catch{w.Removed=true;throw;}
                    w.AutoReleased=false;
                }
                book.Save();
                chats[Identity(w)]=view;
                if(seq!=version || closed || current!=view)throw new IOException("已保留工作区，请在该任务中继续。");
                if(selected!=null){workspace=w;UpdateActions();}
                Say("");Rebuild();
                return w;
            }
            finally{Busy=false;}
        }

        // 只响应新建的自动工作区。终态来自客户端记录，回复、审批和失败均要保留现场。
        internal async Task ReviewCompleted(Workspace w)
        {
            if(closed || !w.AutoManaged || w.Removed || w.Checking || w.LastState!="待验收" ||
               String.IsNullOrEmpty(w.TurnId) || w.ReviewedTurn==w.TurnId || IsRunning(w))return;
            var task=latest.FirstOrDefault(e=>e.Id==w.ThreadId && e.Turn==w.TurnId && e.Status=="completed" &&
                e.Request==null && w.Contains(e.DirectoryPath));
            if(task==null)return;
            var view=chats.Values.FirstOrDefault(x=>w.Contains(x.Folder));
            if(view==null || view.TerminalBusy || view.Maintaining)return;
#if !TEST
            if(view.LastCompleted!=w.TurnId)return;
#endif
            var turn=w.TurnId;
            w.Checking=true;
            try
            {

                try
                {
                    if(w.RunTurn!=turn && view.AutoRun)
                    {
                        w.RunTurn=turn;book.Save();
                        if(await view.RunProject(true))return;
                        throw new IOException("启动未完成，请查看终端并核对推送状态");
                    }
                    if(view.RunFailed)throw new IOException("命令执行失败，请检查终端和推送状态");
                    foreach(var chat in chats.Values.Distinct())chat.ReleaseConnection(w);
                    await view.GitTask(w,"inspect");
                    await Task.Run(()=>Worktrees.ValidateRelease(w));
                    if(closed || IsRunning(w) || w.TurnId!=turn)throw new IOException("任务发生变化，暂不清理");
                    await view.GitTask(w,"remove");
                    await Task.Run(()=>Worktrees.ConfirmRelease(w));
                    w.Removed=w.AutoReleased=true;
                    w.Retained=null;
                    if(workspace==w)workspace=null;
                }
                catch(Exception ex)
                {
                    w.Retained=ex.Message.Split('\n')[0];
                    if(shell!=null)shell.WorktreeWarning(task,w);
                    if(workspace==w || (current!=null && w.Contains(current.Folder)))Say(w.Key+" 已保留工作区 · "+w.Retained);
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
