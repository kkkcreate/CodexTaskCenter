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
        internal string CheckedOutBranch;
        internal async Task VerifyWorkspaceForUse(Workspace work)
        {
            var actual=await Task.Run(()=>Worktrees.VerifyForUse(work));
            if(closed || work!=workspace || work.Removed || work.Checking ||
                !String.Equals(dir,work.Folder,StringComparison.OrdinalIgnoreCase))
                throw new IOException("会话关联的工作区已变化，请重新打开后再试。");
            CheckedOutBranch=actual;
            if(actual!=work.Branch)RefreshBranchFiles();
        }

        internal void UseDirectory(string path)
        {
            if(workspace!=null || HasSession || Maintaining || PreparingTree)return;
            ChangeTreeRoot(path);UpdatePath();
        }
        // 已完成的工单仍保有原会话和工作区登记。只有用户再次操作时才需要恢复目录。
        internal Workspace MissingIssueTree
        {
            get
            {
                var work=workspace;
                if(work==null || work.Scope=="local" || !work.AutoManaged || Archived)return null;
                return work.Removed || !File.Exists(Path.Combine(work.Folder,".git"))?work:null;
            }
        }
        internal async Task EnsureWorkspace(string request=null)
        {
            if(Archived)throw new IOException("此对话已归档，请新建对话。");
            if(workspace!=null && workspace.Scope!="local" && thread!=null && !String.IsNullOrEmpty(workspace.ThreadId) && workspace.ThreadId!=thread)
                throw new IOException("此工作区属于另一条工单对话，请重新打开当前对话。");
            if(workspace!=null && workspace.Checking)throw new IOException("正在检查工作区，请稍后再发送。");
            if(PrepareWorkspace==null || Busy || ExternalRunning || (workspace==null && HasSession && ticket==null))return;
            if(workspace!=null && !workspace.Removed && MissingIssueTree==null)return;
            WorkRequest=request??Draft;
            var active=await PrepareWorkspace(this,workspace);
            if(active==null)return;
            UseWorkspace(active);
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
        bool CanBrowseTasks {get{return !closed;}}
        async Task<Workspace> PrepareForSend(ChatView view,Workspace released)
        {
            if(closed || current!=view || view.PreparingTree)throw new InvalidOperationException("当前任务已切换，请重新发送。");
            var notice=CreationNotice(view,released);
            try
            {
                var result=await PrepareTree(view,released);
                if(result!=null && notice!=null)ResolveNotice(notice);
                return result;
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex)
            {
                if(!closed && notice!=null)
                {
                    RecordFailure(notice,ErrorReason(ex));
                    ex.Data["Notified"]=true;ex.Data["TreeNotified"]=true;
                }
                throw;
            }
        }
        async Task<Workspace> PrepareTree(ChatView view,Workspace released)
        {
            if(released==null && selected==null && String.IsNullOrEmpty(Repo))return null;
            if(released!=null)
            {
                if(released.Removed && !released.AutoReleased)throw new IOException("工作区已手动移除，请从归档创建聊天分支。");
                if(!book.All.Contains(released) || released.Checking || released.Scope!="local" &&
                    (selected!=null && (client==null || released.Match!=client.Scope+"|"+selected.Key) ||
                     !String.IsNullOrEmpty(released.ThreadId) && released.ThreadId!=view.ThreadId ||
                     book.All.Any(x=>x!=released && !x.Removed && !String.IsNullOrEmpty(view.ThreadId) && x.ThreadId==view.ThreadId)))
                    throw new IOException("工作区与原工单会话不一致，请重新打开工单。");
            }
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
            var issue=selected;
            var treeRoot=prefs.WorktreeRoot;
            var w=released;
            string title=scope=="local"?TaskCaption(null,view.WorkRequest):TaskCaption(key,selected==null?released.Summary:selected.Summary);
            if(String.IsNullOrWhiteSpace(title))title=Path.GetFileName(root);
            var task=BeginTree(view,issue,scope,root,reference,title,released==null?"正在准备独立工作区":"正在恢复独立工作区");
            Workspace completed=null;
            using(Track(task.Stage,title,()=>OpenEntry(task.Entry)))
            try
            {
                if(w==null)
                {
                    // 配好仓库的 Jira 会话始终隔离。普通会话按任务意图判断。
                    var isolate=issue!=null || await view.NeedsIsolation(root);
                    if(closed)throw new OperationCanceledException();
                    if(!isolate)return null;
                    w=await Task.Run(()=>Worktrees.Plan(root,reference,scope,key,treeRoot));
                    task.Work=w;
                    view.ReportPreparation();
                    w.Summary=issue==null?null:issue.Summary;w.AutoManaged=true;
                    await Task.Run(()=>Worktrees.PlanSafety(w,false));
                    if(closed)throw new OperationCanceledException();
                    await view.GitTask(w,"create");
                    if(issue!=null)w.ThreadId=view.ThreadId;
                    book.All.Add(w);
                }
                else
                {
                    // 恢复与自动清理互斥。保留原记录，直到 Git 确认续聊目录可以使用。
                    task.Work=released;
                    released.Checking=true;
                    try
                    {
                        w=await view.GitTask(released,"restore");
                        if(w!=released)
                        {
                            released.Removed=released.AutoReleased=true;
                            book.All.Add(w);
                        }
                        w.Removed=w.AutoReleased=false;
                        w.Retained=null;
                        ResolveRemoval(released);
                    }
                    finally{released.Checking=false;}
                }
                book.Save();
                completed=w;
                return w;
            }
            finally{FinishTree(task,completed);}
        }

        // 线上验收路径必须有本轮确认记录。按 Jira 完成状态清理时另行回读工单。
        void CheckOnlineRelease(Workspace w,IssueReview review)
        {
            CheckReleaseScope(w,review);
            if(!review.Matches(w.ThreadId,w.TurnId))
            {
                if(!CompletedSibling(w) || !book.All.Contains(w))throw new IOException("关联会话仍有独立任务或归属已变化。");
                return;
            }
            if(w.LastState!="待验收" || !w.Accepted || w.AwaitDeployment || w.AwaitOnline)
                throw new IOException("尚未确认本轮线上验证通过，已保留工作区。");
            CheckOwner(w,review,true);
        }
    }
}
