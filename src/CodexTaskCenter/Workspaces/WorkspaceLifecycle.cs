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
                if(emptyRepository)
                {
                    if(selected==null)return null;
                    throw new IOException("仓库尚无提交。请创建首个提交并刷新分支后再创建独立工作区。");
                }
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

        async void StartRelease(Workspace work,IssueReview review)
        {
            try{await RemoveLocal(work,review);}catch(Exception ex){Fail(ex);}
        }
        // 自动清理必须有本轮线上确认的正向记录，不能根据工作区标志缺失推断。
        void CheckOnlineRelease(Workspace w,IssueReview review)
        {
            if(w.Scope=="local" || w.LastState!="待验收" || !w.Accepted || w.AwaitDeployment || w.AwaitOnline ||
                !review.CleanOnFinish || !review.OnlineVerified || !review.Verified || !review.Deployed ||
                review.Deployment==null || review.Deployment.Result!="SUCCESS" || review.Deployment.Number<=0 ||
                review.Status!="completed" || String.IsNullOrEmpty(w.ThreadId) || String.IsNullOrEmpty(w.TurnId))
                throw new IOException("尚未确认本轮线上验证通过，已保留工作区。");
            CheckOwner(w,review,true);
        }
    }
}
