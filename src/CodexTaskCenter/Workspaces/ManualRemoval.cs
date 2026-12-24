using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal Action UsageChanged;
        internal static bool HasTerminal(Workspace w)
        {
            return views.Any(v=>v.terminals.Any(t=>w.Contains(t.Directory)));
        }
        internal static Task CloseArchiveTerminals(Workspace w)
        {
            return Task.WhenAll(views.Where(v=>v.ThreadId==w.ThreadId && w.Contains(v.dir)).Select(v=>v.CloseTerminals()).ToArray());
        }
        internal static bool Removing(string path)
        {
            return removing.Any(w=>w.Contains(path));
        }
        internal static readonly System.Collections.Generic.HashSet<Workspace> removing=new System.Collections.Generic.HashSet<Workspace>();
    }

    sealed partial class JiraBoard
    {
        string RemovalBlock(Workspace w)
        {
            if(w==null || w.Removed || !book.All.Contains(w))return "工作区已移除或不在登记列表中。";
            if(w.Checking)return "正在处理此工作区。";
            return Occupied(w);
        }
        string Occupied(Workspace w)
        {
            if(IsRunning(w))return "有对话正在执行、排队或等待回复。";
            if(prefs.Archived(w.ThreadId) && (latest.Any(e=>e.Id!=w.ThreadId && w.Contains(e.DirectoryPath)) ||
                chats.Values.Any(v=>!v.Archived && !String.IsNullOrEmpty(v.ThreadId) && v.ThreadId!=w.ThreadId && w.Contains(v.Folder))))
                return "其他会话仍关联此目录，已保留工作区。";
            if(ChatView.HasTerminal(w))return "请先关闭此工作区的终端。";
            if(book.All.Any(other=>other!=w && !other.Removed && (other.Contains(w.Folder) || w.Contains(other.Folder))))
                return "其他工作区正在使用此目录。";
            return null;
        }
        void RefreshRemoval()
        {
            if(closed)return;
            if(removalRetry!=null && ViewingNotices && expandedNotice!=null && expandedNotice.Kind=="remove")
            {
                string block=RetryBlock(expandedNotice);
                removalRetry.IsEnabled=block==null;
                removalRetry.ToolTip=block;
            }
            if(!Active)return;
            var reason=RemovalBlock(workspace);
            var button=Btn("Delete");
            button.IsEnabled=reason==null;
            button.ToolTip=reason??"检查本地改动和远端提交，移除工作区并保留分支";
            Show("Removing",workspace.Checking);
            Label("RemoveCaption").Text=workspace.Checking?"移除中…":"移除工作区";
        }
        async Task RemoveLocal(Workspace w,bool archiving=false)
        {
            if(closed || w==null || w.Removed || w.Checking || !book.All.Contains(w))return;
            if(!archiving && RemovalBlock(w)!=null){RefreshRemoval();return;}
            var turn=w.TurnId;
            var owner=w.ThreadId;
            w.Checking=true;
            ChatView.removing.Add(w);
            try
            {
                if(workspace==w)UpdateActions();
                // 捕获用户点击时的工作区，异步返回后不使用当前选中的工单决定删除目标。
                if(archiving)
                {
                    // 归档只关闭本对话的终端。其他会话即使位于同一目录也不能被中断。
                    if(!prefs.Archived(owner))throw new IOException("归档未保存，已停止清理。");
                    await ChatView.CloseArchiveTerminals(w);
                    var reason=Occupied(w);
                    if(reason!=null || closed || owner!=w.ThreadId || turn!=w.TurnId)
                        throw new IOException(reason??"工作区关联已变化，已停止清理。");
                }
                else await ChatView.CloseWorkspaceTerminals(w);
                foreach(var chat in chats.Values.Distinct())chat.ReleaseConnection(w);
                var baseline=await Task.Run(()=>Worktrees.ValidateRelease(w));
                var block=Occupied(w);
                if(block!=null || closed || w.Removed || w.TurnId!=turn || w.ThreadId!=owner)
                    throw new IOException(block??"检查期间任务已变化，已停止移除。");
                await Task.Run(()=>{
                    Worktrees.Remove(w,baseline);
                    Worktrees.ConfirmRelease(w);
                });
                w.Removed=true;
                w.AutoReleased=false;
                w.Retained=null;
                book.Save();
                ResolveRemoval(w);
                ArchiveRemoved(w);
            }
            catch(Exception ex)
            {
                var reason=ex.GetBaseException().Message;
                if(!w.Removed)
                {
                    w.Retained=reason.Split('\n')[0].Trim();
                    w.ReviewedTurn=turn;
                    try{book.Save();}catch(Exception save){reason+="\n"+save.Message;}
                    RemovalFailed(w,reason);
                }
                else Fail(ex);
            }
            finally
            {
                ChatView.removing.Remove(w);
                w.Checking=false;
                if(!closed){Rebuild();if(workspace==w || workspace==null)UpdateActions();else RefreshRemoval();}
            }
        }
    }
}
