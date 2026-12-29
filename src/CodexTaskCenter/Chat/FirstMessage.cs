using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal Action<ChatView,string> RestartRequested;
        internal Action<string> RestartAccepted;
        internal Action CheckRestart;
        internal string AcceptedTurn {get{return conversation==null?null:conversation.CurrentTurn??conversation.CompletedTurn;}}
        internal bool OtherWriter(Workspace work)
        {
            lock(views)return views.Any(v=>v!=this && work.Contains(v.dir) && (v.RunningTab || v.Maintaining));
        }
        Button firstEdit;

        // 历史按线程第一条用户输入定位。实时消息只在收到发送回执后提供编辑。
        void OfferFirstEdit(string id)
        {
            MessageBlock first;
            if(firstEdit!=null || RestartRequested==null || Archived || ExternalReadOnly ||
                !messages.TryGetValue(id,out first) || first.UserRow==null || first.UserRow.Visibility!=Visibility.Visible ||
                String.IsNullOrWhiteSpace(first.UserText))return;
            var tools=(StackPanel)first.UserRow.Children[0];
            firstEdit=new Button{Content=ActionIcons.Icon(ActionIcons.Edit,Shade(112)),Style=(Style)Root.FindResource("circle"),
                Width=26,Height=26,Margin=new Thickness(0),ToolTip="编辑首条消息，发送后开启新会话"};
            System.Windows.Automation.AutomationProperties.SetName(firstEdit,"编辑首条消息并新开会话");
            firstEdit.Click+=(s,e)=>{
                if(closed || Archived || ExternalReadOnly || firstEdit!=s || String.IsNullOrWhiteSpace(first.UserText))return;
                try{RestartRequested(this,first.UserText);}catch(Exception ex){ChatError(ex,"无法新建会话");}
            };
            tools.Children.Add(firstEdit);
        }

        internal void StartEditedDraft(string text)
        {
            if(HasSession || Archived || HasManualFiles || UnsentContent.Length!=0)throw new InvalidOperationException("新会话中已有内容，已保留原草稿。");
            Draft=text;
            Get<TextBlock>("Welcome").Text="编辑首条消息";
            Get<TextBlock>("Intro").Text="已带入首条文字。请核对附件，发送后开启新会话，原对话保留在历史中。";
            FocusPrompt();
            input.CaretPosition=input.Document.ContentEnd;
        }
    }

    sealed partial class JiraBoard
    {
        // 只排除已由本工作树的新会话接替、且没有新进度的历史轮次。并行会话和其他目录不适用。
        bool ReplacedTurn(Workspace w,string id,Entry entry)
        {
            if(String.IsNullOrEmpty(w.Tag) || String.IsNullOrEmpty(id) || id==w.ThreadId ||
                entry!=null && (entry.Status=="inProgress" || entry.Request!=null))return false;
            var child=w.ThreadId;
            for(int i=0;i<prefs.Forks.Count && !String.IsNullOrEmpty(child);i++)
            {
                ChatFork fork;
                if(!prefs.Forks.TryGetValue(child,out fork) || fork==null || fork.Parallel || !fork.Started ||
                    fork.Original==null || fork.Original.Thread!=fork.Parent || fork.WorkspaceTag!=w.Tag ||
                    !String.Equals(w.Folder,fork.Folder,StringComparison.OrdinalIgnoreCase))return false;
                if(fork.Parent==id)return (entry==null || entry.Turn==fork.ParentTurn) && !prefs.Paused(id,fork.ParentTurn) &&
                    !prefs.ThreadReviews.Values.Any(r=>r!=null && r.Thread==id && Deploying(r));
                child=fork.Parent;
            }
            return false;
        }

        bool OtherWorkspaceUsers(Workspace w,bool ignoreArchived=false,bool skipUnsent=false)
        {
            if(latest.Any(e=>e.Id!=w.ThreadId && w.Contains(e.DirectoryPath) && (!ignoreArchived || !prefs.Archived(e.Id)) &&
                !ReplacedTurn(w,e.Id,e)))return true;
            return chats.Values.Any(v=>!v.Archived && v.ThreadId!=w.ThreadId && w.Contains(v.Folder) &&
                (!skipUnsent || !String.IsNullOrEmpty(v.ThreadId)) &&
                (v.RunningTab || v.Maintaining || v.HasManualFiles || !String.IsNullOrWhiteSpace(v.Draft) ||
                    (v.CheckRestart==null || v.HasSession) && !ReplacedTurn(w,v.ThreadId,latest.FirstOrDefault(e=>e.Id==v.ThreadId))));
        }

        void RestartFromFirst(ChatView original,string text)
        {
            if(closed || original!=current || original.Archived || original.ExternalReadOnly || String.IsNullOrWhiteSpace(original.ThreadId))return;
            if(Busy || original.PreparingTree)throw new IOException("正在加载工作区，请稍后再试。");
            var parent=latest.FirstOrDefault(e=>e.Id==original.ThreadId)??original.ArchiveEntry();
            var work=original.IssueWorkspace;
            var group=ForkRoot(parent.Id)??parent.Id;
            bool issue=CurrentIssue(original);
            if(original.DraftTicket!=null && !issue)throw new IOException("请在原工单中编辑首条消息。");
            var root=work!=null?work.Repository:original.Folder;
            var basisName=work!=null?work.BaseRef:original.ConversationBranch;
            if(String.IsNullOrEmpty(original.Folder) || !Directory.Exists(original.Folder))throw new IOException("原工作目录不可用，请先检查项目设置。");
            string folder=original.Folder,tag=work==null?null:work.Tag;
            if(work!=null && (!book.All.Contains(work) || !work.Contains(folder) || work.Checking ||
                work.Scope!="local" && work.ThreadId!=parent.Id))throw new IOException("原工作区正在使用或已变化，请核对后再试。");
            if(issue)StartIssueDraft();
            else NewChat();
            var fresh=current;
            if(fresh==null || fresh==original || fresh.HasSession)throw new IOException("未能创建独立会话。");
            if(work!=null)
            {
                workspace=work;
                fresh.UseWorkspace(work);
                fresh.CheckedOutBranch=original.CheckedOutBranch;
                freshIssueChat=false;
                UpdateActions();AttachProjectStrip(fresh);
                RestoreChatBranch(fresh);
                fresh.CheckRestart=()=>{
                    if(closed || !book.All.Contains(work) || work!=fresh.IssueWorkspace || work.Tag!=tag ||
                        !String.Equals(work.Folder,folder,StringComparison.OrdinalIgnoreCase) ||
                        !String.Equals(fresh.Folder,folder,StringComparison.OrdinalIgnoreCase) ||
                        work.Scope!="local" && work.ThreadId!=parent.Id ||
                        work.Checking || work.DeliveryStage!=null || original.Archived)
                        throw new IOException("原工作区已变化或正在交付，已保留新草稿。");
                    if(fresh.OtherWriter(work) || latest.Any(e=>e.Id!=fresh.ThreadId && (e.Id==parent.Id || work.Contains(e.DirectoryPath)) &&
                        (e.Status=="inProgress" || e.Request!=null)) ||
                        prefs.ThreadReviews.Values.Any(r=>r!=null && r.Thread==parent.Id && Deploying(r)))
                        throw new IOException("原工作区仍有会话在执行、等待回复或部署。请处理后再发送，新草稿已保留。");
                };
            }
            else
            {
                fresh.UseDirectory(folder);
                fresh.RememberBranch(basisName,false);
                SelectDraftProject(fresh);
                if(!issue)fresh.PrepareWorkspace=null;
            }
            // 使用正常的新会话发送流程。仅在新线程接收消息后建立历史关联，取消、断网或发送失败不触碰原记录。
            fresh.RestartAccepted=id=>{
                if(closed || parent.Id==id || String.IsNullOrEmpty(id))return;
                var previous=latest.FirstOrDefault(e=>e.Id==parent.Id)??parent;
                bool parallel=original.RunningTab || previous.Status=="inProgress" || previous.Request!=null;
                var history=ArchiveIndex(previous);
                if(issue)history.Issue=new IssueLink{Scope=original.DraftScope,Key=original.DraftTicket.Key,Summary=original.DraftTicket.Summary};
                prefs.Forks[id]=new ChatFork{Group=group,Parent=parent.Id,ParentTurn=previous.Turn,Created=Store.Now,
                    WorkspaceTag=tag,Original=history,Parallel=parallel,Started=true,ProjectRoot=root,Folder=fresh.Folder,Project=parent.Project,Title=parent.Title};
                if(!issue)original.ForkGroup=fresh.ForkGroup=group;
                if(!parallel && !original.HasManualFiles && String.IsNullOrWhiteSpace(original.Draft))original.IssueTabClosed=true;
                chats["thread:"+parent.Id]=original;
                if(work!=null && !work.Removed && book.All.Contains(work) && work.Tag==tag && work.Folder==folder &&
                    (work.Scope=="local" || work.ThreadId==parent.Id || work.ThreadId==id))
                {
                    // 沿用同一物理工作树，验证结果属于旧轮次，不能用于新会话交付。
                    work.ThreadId=id;work.TurnId=fresh.AcceptedTurn;work.LastState="AI 执行中";
                    work.Accepted=work.AwaitOnline=work.AwaitDeployment=work.NeedsLocalCheck=false;
                    work.ReviewedTurn=work.Retained=work.LocalCheckTurn=work.LocalCheckTarget=work.LocalCheckReport=null;
                    work.LocalSnapshot=null;work.LocalCheckJob=null;work.LocalCheckFiles=null;
                    BindWorkspaceChat(work,fresh);
                    book.Save();
                }
                signature=null;Rebuild();
                if(current==fresh)RefreshIssueTabs();
                prefs.Save(prefsFile);
            };
            fresh.StartEditedDraft(text);
        }
    }
}
