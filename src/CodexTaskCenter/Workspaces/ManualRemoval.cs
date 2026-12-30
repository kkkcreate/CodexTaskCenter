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
        bool HasWorkspaceDraft(Workspace w)
        {
            return chats.Values.Any(v=>!v.Archived && w.Contains(v.Folder) &&
                (v.HasManualFiles || !String.IsNullOrWhiteSpace(v.Draft)));
        }
        // 旧版本可能已完成 Git 操作，保存本地登记之前却因目录占用报错。此处只校正登记，不删除或归档。
        async Task<bool> ReconcileMissing(Workspace w)
        {
            if(closed || w.Removed || w.Checking || !w.AutoManaged)return false;
            var folder=w.Folder;
            var branch=w.Branch;
            try
            {
                if(!await Task.Run(()=>Worktrees.AlreadyReleased(w)))return false;
            }
            catch(Exception){return false;}
            if(closed || w.Removed || w.Checking || !book.All.Contains(w) || w.Folder!=folder ||
                w.Branch!=branch || File.Exists(folder) || Directory.Exists(folder))return false;
            RecordRemoval(w,true);
            Rebuild();
            if(workspace==w)UpdateActions();
            return true;
        }
        async void CheckMissingWorkspaces()
        {
            try
            {
                foreach(var w in book.All.Where(x=>x.AutoManaged && !x.Removed).ToArray())
                {
                    if(closed)return;
                    await ReconcileMissing(w);
                }
            }
            catch(Exception ex){if(!closed)Fail(ex);}
        }
        bool CanRecreateForChat(Workspace w)
        {
            return w.AutoManaged && w.Scope!="local" && !String.IsNullOrEmpty(w.ThreadId) && !prefs.Archived(w.ThreadId);
        }
        void RecordRemoval(Workspace w,bool automatic)
        {
            w.Removed=true;
            // Jira 会话与目录分开保留，下一次主动发送时才恢复工作树。
            w.AutoReleased=automatic || CanRecreateForChat(w);
            w.Retained=null;
            book.Save();
            ResolveRemoval(w);
        }
        string RemovalBlock(Workspace w)
        {
            if(w==null || w.Removed || !book.All.Contains(w))return "工作区已移除或不在登记列表中。";
            if(w.Checking)return "正在处理此工作区。";
            return Occupied(w,false);
        }
        string Occupied(Workspace w,bool checkTerminal=true)
        {
            if(ChatView.UnsavedIn(w))return "工作区有未保存的文件，请先保存或放弃修改。";
            if(IsRunning(w))return "有对话正在执行、排队或等待回复。";
            if(chats.Values.Any(v=>v.CheckRestart!=null && w.Contains(v.Folder) && v.UnsentContent.Length!=0))
                return "还有继承此工作区的新草稿，请先发送或移除草稿。";
            if(prefs.Archived(w.ThreadId) && OtherWorkspaceUsers(w,skipUnsent:true))
                return "其他会话仍关联此目录，已保留工作区。";
            if(checkTerminal && ChatView.HasTerminal(w))return "此工作区仍有终端在使用。";
            if(book.All.Any(other=>other!=w && !other.Removed && (other.Contains(w.Folder) || w.Contains(other.Folder))))
                return "其他工作区正在使用此目录。";
            return null;
        }
        void RefreshRemoval()
        {
            if(closed)return;
            if(lastFailure!=null && lastFailure.Kind=="remove")RefreshRetry();
            if(!Active)return;
            var button=Btn("Delete");
            button.IsEnabled=!workspace.Checking;
            button.ToolTip=null;
            bool clearing=workspace.Checking && workspace.DeliveryStage==null;
            var icon=UI<System.Windows.Controls.ContentControl>("RemoveIcon");
            if(icon.Content==null || !Equals(icon.Tag,clearing))
            {
                icon.Tag=clearing;
                icon.Content=clearing?ChatView.Spinner(button.Foreground):ActionIcons.Icon(ActionIcons.Delete,button.Foreground);
            }
            Btn("WorkspaceMore").ToolTip=clearing?"正在移除工作区":"更多工作区操作";
            Label("RemoveCaption").Text=clearing?"移除中…":"移除工作区";
        }
        async Task RemoveLocal(Workspace w,IssueReview online=null,Func<Workspace,Task> jiraCheck=null)
        {
            if(closed || w==null || w.Removed || w.Checking || !book.All.Contains(w))return;
            bool automatic=online!=null || jiraCheck!=null;
            var turn=w.TurnId;
            var owner=w.ThreadId;
            if(!automatic)
            {
                if(InlinePrompt.Active || releasingIssues.Contains(w.Match))return;
                if(!Directory.Exists(w.Folder) && await ReconcileMissing(w))return;
                if(closed || w.Removed || w.Checking || owner!=w.ThreadId || turn!=w.TurnId)return;
                var blocked=RemovalBlock(w);
                if(blocked!=null)
                {
                    InlinePrompt.Ask("暂时无法移除 "+w.Key,blocked+"\n\n强行移除可能中断任务或丢失修改。请等任务结束或解除占用后再试。",null,"知道了","取消");
                    return;
                }
                bool terminal=ChatView.HasTerminal(w);
                string warning=terminal?"此工作区的终端将被关闭，运行中的命令和开发服务会中断，未保存的终端内容会丢失。\n\n":"";
                warning+="将移除本地工作区目录，保留 Git 分支和提交。"+(CanRecreateForChat(w)?"原工单对话继续保留，再次发送时自动重建工作区。":"关联会话将归档。")+
                    "请先保存编辑器中的修改。若未确认推送，将再次询问。存在未提交或被忽略的文件时会保留工作区。\n\n"+w.Folder;
                if(!InlinePrompt.Ask("移除 "+w.Key+" 的工作区？",warning,null,terminal?"关闭终端并移除":"移除工作区","取消",danger:true))return;
                if(closed || w.Checking || w.Removed)return;
                if(RemovalBlock(w)!=null || turn!=w.TurnId || owner!=w.ThreadId || !terminal && ChatView.HasTerminal(w))
                {Fail(new IOException("工作区状态已变化，请重新确认移除。"));return;}
            }
            if(automatic && DeferRemoval(w))return;
            w.Checking=true;
            ChatView.removing.Add(w);
            using(Track("正在移除工作区",TaskCaption(w.Key,w.Summary),()=>OpenWorkspace(w,WorkspaceEntry(w))))
            try
            {
                if(workspace==w)UpdateActions();
                // 捕获用户点击时的工作区，异步返回后不使用当前选中的工单决定删除目标。
                if(online!=null)CheckOnlineRelease(w,online);
                var check=await Task.Run(()=>Worktrees.CheckRelease(w));
                if(closed || w.Removed || w.TurnId!=turn || w.ThreadId!=owner)throw new IOException("工作区状态已变化，已取消移除。");
                if(automatic && DeferRemoval(w))return;
                if(check.HasIgnoredFiles && (!automatic || String.IsNullOrEmpty(check.Warning)))
                {
                    w.Retained=Worktrees.ReleaseCheck.IgnoredReason;
                    w.ReviewedTurn=turn;
                    book.Save();
                    if(!automatic)ReportResult(w.Retained);
                    return;
                }
                if(!String.IsNullOrEmpty(check.Warning))
                {
                    var head=check.Snapshot.Substring(0,10);
                    if(automatic)throw new IOException("未确认推送 "+head+"，已保留工作区。"+check.Warning);
                    var risk=check.Warning+"\n\n本地分支  "+w.Branch+"\n当前提交  "+head+"\n目录  "+w.Folder+
                        "\n\n移除后会保留本地分支和提交，但远端可能没有备份。如果本地分支丢失，代码可能无法找回。";
                    if(!InlinePrompt.Ask("尚未确认推送，仍要移除工作区？",risk,null,"仍然移除","取消",danger:true))return;
                }
                if(!automatic)
                {
                    if(closed || Occupied(w,false)!=null || turn!=w.TurnId || owner!=w.ThreadId)
                        throw new IOException("工作区状态已变化，已取消移除。");
                    await ChatView.CloseWorkspaceTerminals(w);
                }
                else if(jiraCheck!=null)await jiraCheck(w);
                else CheckOnlineRelease(w,online);
                if(automatic && DeferRemoval(w))return;
                foreach(var chat in chats.Values.Distinct())chat.ReleaseConnection(w);
                var block=Occupied(w);
                if(block!=null || closed || w.Removed || w.TurnId!=turn || w.ThreadId!=owner)
                    throw new IOException(block??"检查期间任务已变化，已停止移除。");
                await Task.Run(()=>Worktrees.Remove(w,check.Snapshot));
                RecordRemoval(w,automatic);
                if(!automatic && !w.AutoReleased)ArchiveRemoved(w);
            }
            catch(Exception ex)
            {
                if(automatic && !w.Removed && DeferRemoval(w))return;
                var reason=ex.GetBaseException().Message;
                if(!w.Removed)
                {
                    w.Retained=reason.Split('\n')[0].Trim();
                    w.ReviewedTurn=turn;
                    try{book.Save();}catch(Exception save){reason+="\n"+save.Message;}
                    RemovalFailed(w,reason,automatic);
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
