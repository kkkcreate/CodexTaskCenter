using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal Action<ChatView> RecoveryChanged;
        internal readonly string RecoveryKey="chat:"+Guid.NewGuid().ToString("N");
        internal string RecoverText,RecoverTurn;
        internal bool RecoverActive;
        internal Workspace RecoverWork;
        internal bool RequiresAttentionOnExit {get{return queuedTurn!=null && HasManualFiles || sending && HasManualFiles;}}
        internal bool NeedsExitCheckpoint {get{return !closed && !Archived && !ExternalReadOnly && !Maintaining &&
            (sending || Busy || queuedTurn!=null) && !String.IsNullOrEmpty(thread);}}
        internal static bool UnsavedEditors {get{return views.Any(v=>v.unsaved.Count>0);}}
        internal static bool HasUntrackedWork {get{return views.Any(v=>v.RequiresAttentionOnExit ||
            (v.sending || v.Busy || v.queuedTurn!=null) && (!v.RecoverActive || v.RecoveryChanged==null));}}
        // 侧边聊天不在工作台的主会话表中，退出保存和恢复冲突检查都要包含它。
        internal IEnumerable<ChatView> RecoveryViews()
        {
            if(closed)yield break;
            yield return this;
            foreach(var tab in sideTabs)
                if(tab.Chat!=null)
                    foreach(var child in tab.Chat.RecoveryViews())yield return child;
        }
        void RememberPendingInput(string text)
        {
            RecoverText=text;RecoverTurn=null;RecoverActive=true;
            if(RecoveryChanged!=null)RecoveryChanged(this);
        }
        internal void ReportPreparation()
        {
            if(!RecoverActive)RememberPendingInput(Draft);
            else if(RecoveryChanged!=null)RecoveryChanged(this);
        }
        internal void EndPreparation(Workspace work)
        {
            RecoverWork=work;
            ReportTurnState(sending);
        }
        void ReportTurnState(bool running)
        {
            if(closed || RecoveryChanged==null)return;
            if(!running)
            {
                if(!RecoverActive)return;
                RecoverActive=false;RecoverText=RecoverTurn=null;RecoverWork=null;
            }
            else
            {
                var active=conversation==null?null:conversation.CurrentTurn;
                if(RecoverActive && !String.IsNullOrEmpty(active) && RecoverTurn==active)return;
                RecoverTurn=active;RecoverActive=true;
                if(!String.IsNullOrEmpty(active))RecoverText=null;
            }
            RecoveryChanged(this);
        }
    }

    sealed partial class JiraBoard
    {
        internal volatile bool ExitingForRecovery;
        bool recoveryErrorReported;
        static string EncodeDraft(string text)
        {
            if(String.IsNullOrWhiteSpace(text))return null;
            return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text),null,DataProtectionScope.CurrentUser));
        }
        static string DecodeDraft(string text)
        {
            if(String.IsNullOrEmpty(text))return null;
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text),null,DataProtectionScope.CurrentUser));
        }
        void RecordChatState(ChatView view)
        {
            if(closed || ExitingForRecovery)return;
            try
            {
                if(view.RecoverActive)SaveChatProgress(view);
                else ForgetRecovery(view.RecoveryKey);
            }
            catch(Exception ex)
            {
                if(!recoveryErrorReported)
                {
                    recoveryErrorReported=true;
                    ReportError("未保存对话进度",ex);
                }
            }
        }
        void SaveChatProgress(ChatView view)
        {
            TreeTask task;
            bool preparing=treeTasks.TryGetValue(view,out task) && task.Running && view.PreparingTree;
            Workspace work=preparing?task.Work:view.RecoverWork??view.IssueWorkspace;
            var entry=view.ArchiveEntry();
            string issue=preparing?task.Issue:work!=null && work.Scope!="local"?work.Match:
                view.DraftTicket!=null && !String.IsNullOrEmpty(view.DraftScope)?view.DraftScope+"|"+view.DraftTicket.Key:null;
            var record=FindRecovery(view.RecoveryKey);
            string stage=preparing?"正在准备工作区":String.IsNullOrEmpty(view.RecoverTurn)?"等待会话回执":"AI 正在处理";
            string folder=work==null?view.Folder:work.Folder;
            string repository=work!=null?work.Repository:preparing?task.Entry.DirectoryPath:view.Folder;
            string reference=work!=null?work.BaseRef:preparing?task.Reference:view.ConversationBranch;
            if(record!=null && !record.Restored && record.Thread==view.ThreadId && record.Turn==view.RecoverTurn &&
               record.Issue==issue && record.WorkspaceTag==(work==null?null:work.Tag) && record.Repository==repository &&
               record.Reference==reference && record.Folder==folder && record.Stage==stage && DecodeDraft(record.ProtectedInput)==view.RecoverText)return;
            string title=view.DraftTicket!=null?view.DraftTicket.Summary:entry.Title;
            var item=new WorkflowCheckpoint{
                Id=view.RecoveryKey,Kind=preparing?"create":"chat",Issue=issue,Thread=view.ThreadId,Turn=view.RecoverTurn,
                Title=String.IsNullOrWhiteSpace(title)?"本地会话":title,Stage=stage,Saved=Store.Now,
                Action=preparing?"核对工作区":"返回对话",Folder=folder,
                Repository=repository,Reference=reference,
                WorkspaceTag=work==null?null:work.Tag,Branch=work==null?null:work.Branch,
                ProtectedInput=EncodeDraft(view.RecoverText),
                Hint=preparing?"重开后先核对目录和分支，保留未发送的文字。":"重新打开原对话，核对本轮进度，不重复发送。"
            };
            SaveRecovery(item);
        }
        internal bool SaveBeforeExit()
        {
            if(closed)return true;
            try
            {
                foreach(var view in chats.Values.Distinct().SelectMany(c=>c.RecoveryViews()))
                {
                    view.FlushPausedDraft();
                    if(view.RecoverActive || view.NeedsExitCheckpoint)SaveChatProgress(view);
                }
                if(!FlushRecovery())return false;
                recoveryErrorReported=false;
                return true;
            }
            catch(Exception){return false;}
        }
        internal WorkflowCheckpoint[] CurrentJobs()
        {
            return RecoveryItems().Where(item=>!item.Restored || item.Kind=="jenkins").ToArray();
        }
        Entry RecoveryEntry(WorkflowCheckpoint item)
        {
            if(String.IsNullOrEmpty(item.Thread))return null;
            return latest.FirstOrDefault(e=>e.Id==item.Thread)??workspaceHistory.FirstOrDefault(e=>e.Id==item.Thread);
        }
        bool ConversationCurrent(WorkflowCheckpoint item,Entry entry)
        {
            if(!String.IsNullOrEmpty(item.Issue) && (prefs.Transferred(item.Issue) || DevelopmentComplete(item.Issue)))return false;
            if(String.IsNullOrEmpty(item.Thread))return true;
            if(prefs.Archived(item.Thread) || chats.Values.Distinct().SelectMany(c=>c.RecoveryViews())
                .Any(v=>v.RecoverActive && v.ThreadId==item.Thread && v.RecoveryKey!=item.Id))return false;
            if(entry==null)return true;
            if(entry.Id!=item.Thread || !String.IsNullOrEmpty(item.Turn) && !String.IsNullOrEmpty(entry.Turn) &&
                (entry.Turn!=item.Turn || entry.Status=="completed" && entry.Request==null))return false;
            if(item.Kind!="create" && !String.IsNullOrEmpty(item.Folder) && !String.IsNullOrEmpty(entry.DirectoryPath) &&
                !String.Equals(item.Folder.TrimEnd('\\','/'),entry.DirectoryPath.TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase) &&
                !book.All.Any(w=>!w.Removed && w.Tag==item.WorkspaceTag && w.Contains(entry.DirectoryPath)))return false;
            var linked=LinkedIssue(entry);
            return linked==null || String.IsNullOrEmpty(linked.Scope) || linked.Scope+"|"+linked.Key==item.Issue;
        }
        void ReconcileSavedConversations()
        {
            if(closed || ExitingForRecovery || !recoveryInitialized || !recovery.Values.Any(item=>item.Restored))return;
            bool removed=false,changed=false;
            foreach(var item in recovery.Values.Where(r=>r.Restored && ConversationRecovery(r)).ToArray())
            {
                var live=String.IsNullOrEmpty(item.Thread)?null:latest.FirstOrDefault(e=>e.Id==item.Thread);
                // 较旧的缓存轮次不能覆盖正在运行的新对话。只有明确的终态或后续轮次才可移除原记录。
                if(!String.IsNullOrEmpty(item.Thread) && prefs.Archived(item.Thread) ||
                   !String.IsNullOrEmpty(item.Issue) && (prefs.Transferred(item.Issue) || DevelopmentComplete(item.Issue)) ||
                   live!=null && !String.IsNullOrEmpty(item.Turn) && (live.Turn==item.Turn && live.Status=="completed" && live.Request==null ||
                     !String.IsNullOrEmpty(live.Turn) && live.Turn!=item.Turn && live.Start>item.Saved && String.IsNullOrEmpty(item.ProtectedInput)))
                {
                    recovery.Remove(item.Id);removed=true;
                    continue;
                }
                var stage=item.Kind=="create"?"工作区准备中断":live!=null && live.Request!=null?"等待你的回复":
                    live!=null && live.Status=="inProgress"?"核对会话进度":"对话待继续";
                if(item.Stage!=stage){item.Stage=stage;changed=true;}
            }
            if(removed)try{PersistRecovery();}catch(IOException ex){Fail(ex);}
            if(removed || changed || !RecoveryItems().Where(item=>item.Restored).GroupBy(RecoveryRowId).Select(group=>group.First()).SequenceEqual(restoredFlowItems))
                RefreshRecoveryView();
        }

        async Task ResumeConversation(WorkflowCheckpoint item)
        {
            var draft=DecodeDraft(item.ProtectedInput);
            var entry=RecoveryEntry(item);
            if(!String.IsNullOrEmpty(item.Thread) && entry==null)
            {
                entry=await Task.Run(()=>Store.WorkspaceHistory().FirstOrDefault(e=>e.Id==item.Thread));
                if(entry==null)throw new IOException("原对话暂未同步。请刷新后重试，已保留进度。");
            }
            if(closed || ExitingForRecovery || item!=FindRecovery(item.Id))return;
            if(!ConversationCurrent(item,entry))throw new IOException("原对话的轮次、工单或目录已变化，请先核对当前会话。");
            var w=String.IsNullOrEmpty(item.WorkspaceTag)?null:book.All.FirstOrDefault(a=>!a.Removed && a.Tag==item.WorkspaceTag &&
                String.Equals(a.Folder,item.Folder,StringComparison.OrdinalIgnoreCase) && a.Branch==item.Branch &&
                (a.Scope=="local"?item.Issue==null:a.Match==item.Issue) && (String.IsNullOrEmpty(a.ThreadId) || a.ThreadId==item.Thread));
            if(w!=null)await Task.Run(()=>Worktrees.VerifyForUse(w));
            if(closed || ExitingForRecovery || item!=FindRecovery(item.Id) || !ConversationCurrent(item,RecoveryEntry(item)??entry))return;
            if(w==null && !String.IsNullOrEmpty(item.WorkspaceTag) && item.Kind!="create")
                throw new IOException("原工作区已移除或登记发生变化，请先在工单中核对。");
            // 未拿到线程编号的消息单独恢复到原工作区的新输入框，不能借用其他未发送的对话。
            ChatView pending=null;
            if(item.Issue!=null)
            {
                int at=item.Issue.LastIndexOf('|');
                if(at<=0 || !JiraClient.ValidKey(item.Issue.Substring(at+1)))throw new IOException("工单关联无效，请核对会话。");
                var scope=item.Issue.Substring(0,at);
                var key=item.Issue.Substring(at+1);
                if(client==null || client.Scope!=scope)await Activate(scope,openList:false);
                if(closed || ExitingForRecovery || client==null || client.Scope!=scope)throw new IOException("请先登录原工单所属的 Jira 账号。");
                if(item!=FindRecovery(item.Id) || !ConversationCurrent(item,RecoveryEntry(item)??entry))return;
                var t=KnownTicket(item.Issue)??new Ticket{Key=key,Project=key.Split('-')[0],Summary=item.Title};
                if(entry==null)
                {
                    var view=pending=FindChat("resume:"+item.Id,null,w,item.Repository);
                    if(view.HasSession)return;
                    view.ConversationBranch=BranchName(item.Reference);
                    view.SetTicket(t,client);
                    view.LinkIssue=id=>{prefs.IssueChats[id]=new IssueLink{Scope=scope,Key=key,Summary=t.Summary};prefs.Save(prefsFile);};
                    await SelectTicket(t,null,w,false,false,view);
                    if(current!=view)return;
                }
                else await SelectTicket(t,entry,w);
                if(selected==null || selected.Key!=key || client==null || client.Scope!=scope)return;
            }
            else
            {
                if(entry==null)
                {
                    pending=FindChat("resume:"+item.Id,null,w,item.Repository);
                    if(pending.HasSession)return;
                    pending.ConversationBranch=BranchName(item.Reference);
                }
                if(w!=null)OpenWorkspace(w,entry,false,pending);
                else
                {
                    Reset();Module("Chats");
                    if(entry!=null)ShowThread(entry);
                    else {SelectDraftProject(pending);MountDraft(pending);}
                }
            }
            if(closed || ExitingForRecovery || item!=FindRecovery(item.Id) || current==null ||
                !ConversationCurrent(item,RecoveryEntry(item)??entry) || pending!=null && current!=pending ||
                (current.ThreadId??"")!=(item.Thread??"") || current.Archived || !ChatVisible)return;
            if(!String.IsNullOrWhiteSpace(draft))
            {
                if(!String.IsNullOrWhiteSpace(current.Draft) && current.Draft!=draft)
                    throw new IOException("原对话已有其他草稿。请先处理现有草稿，已保留待继续内容。");
                current.Draft=draft;
            }
            current.FocusPrompt();
            if(item.Kind=="create" && w==null)
                ReportResult("请核对基准分支，再点「手动创建工作区」检查已有目录。未自动创建或发送消息。",true);
            else if(!String.IsNullOrWhiteSpace(draft))
                ReportResult("已恢复待发送的文字，请先检查消息是否已送达。",true);
            ForgetRecovery(item.Id);
        }
        static string BranchName(string reference)
        {
            if(String.IsNullOrWhiteSpace(reference))return null;
            return reference.StartsWith("refs/",StringComparison.Ordinal)?Pretty(reference):reference;
        }
    }
}
