using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal Ticket DraftTicket {get{return ticket;}}
        internal void DiscardDraft()
        {
            if(UnsentContent.Length==0)return;
            Draft="";
            editedTicketText=null;
            foreach(var file in attachments.Where(a=>a.Edited || (a!=ticketText && a.Remote==null)).ToArray())
                RemoveFile(file,false);
            RefreshTicketText();
            UpdateComposer();
        }
        internal string DraftScope {get{return ticketApi==null?null:ticketApi.Scope;}}
        internal string UnsentContent
        {
            get
            {
                if(closed || Archived || HasSession || sending || queuedTurn!=null)return "";
                if(!String.IsNullOrWhiteSpace(Draft))return Draft;
                // 工单自动附带的说明和远程图片不代表用户已开始编辑。
                if(!HasManualFiles)return "";
                var files=attachments.Where(a=>a.Edited || (a!=ticketText && a.Remote==null));
                return "附件 · "+String.Join("、",files.Select(a=>a.Name));
            }
        }
    }

    sealed partial class JiraBoard
    {
        readonly List<ChatView> draftViews=new List<ChatView>();
        readonly DispatcherTimer draftTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(220)};

        void WatchDraft(ChatView view)
        {
            string previous="";
            view.UsageChanged=()=>{
                if(closed)return;
                RefreshRemoval();
                var content=view.UnsentContent;
                if(content==previous)return;
                previous=content;
                draftViews.Remove(view);
                if(content.Length!=0)draftViews.Insert(0,view);
                // 连续输入只刷新一次列表，切换页面时直接使用最新的输入框内容。
                draftTimer.Stop();draftTimer.Start();
            };
        }
        HashSet<string> DraftRows(StackPanel box,bool jira)
        {
            var rows=new StackPanel();
            var ids=new HashSet<string>();
            bool searching=Box("Search").Text.Trim().Length!=0;
            foreach(var view in draftViews)
            {
                var ticket=view.DraftTicket;
                if(jira && (ticket==null || !view.OnIssue(ticket.Key,client)))continue;
                string content=view.UnsentContent.Trim();
                if(content.Length==0)continue;
                TreeTask task;
                var entry=treeTasks.TryGetValue(view,out task)?task.Entry:null;
                string line=ticket!=null?ticket.Key+" · "+ticket.Summary:
                    String.Equals(view.Folder,Path.Combine(Store.SettingsDir,"Chats"),StringComparison.OrdinalIgnoreCase)?NoWorkspace:Path.GetFileName(view.Folder);
                if(searching && !Matches(content+" "+line+" "+view.Folder))continue;
                int end=content.IndexOfAny(new[]{'\r','\n'});
                string title=end>0?content.Substring(0,end):content;
                if(title.Length>120)title=title.Substring(0,120)+"…";
                Link(rows,null,title,line,()=>OpenDraft(view),ticket!=null,entry,title+"\n"+line,view);
                if(entry!=null)ids.Add(entry.Id);
            }
            AddSessionGroup(box,rows,"草稿",searching);
            return ids;
        }
        Grid DraftRow(Button open,ChatView view)
        {
            var row=new Grid{Background=Brushes.Transparent};
            open.Padding=new Thickness(7,8,33,8);
            row.Children.Add(open);
            var remove=new Button{Style=(Style)Root.FindResource("PlanIconAction"),Foreground=Ink("#59708B"),
                HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,3,0),
                ToolTip=new ToolTip{Content="删除草稿",Style=(Style)Root.FindResource("PlanActionTip")}};
            System.Windows.Automation.AutomationProperties.SetName(remove,"删除草稿");
            remove.Resources.Add("ActionHover",Ink("#FDECEE"));
            var icon=ActionIcons.Icon(ActionIcons.Delete,remove.Foreground);
            remove.Content=icon;
            remove.MouseEnter+=(s,e)=>icon.Fill=Ink("#B52A36");
            remove.MouseLeave+=(s,e)=>icon.Fill=remove.Foreground;
            remove.Click+=(s,e)=>{
                string before=view.UnsentContent;
                if(closed || before.Length==0 || !InlinePrompt.ConfirmRemoval("删除这条草稿？",
                    "将清空这条对话中未发送的文字和手动添加的附件。已发送的消息和原始文件会保留。","删除草稿"))return;
                if(!closed && view.UnsentContent==before){view.DiscardDraft();RefreshSessions();}
            };
            ActionIcons.OnHover(remove,row);
            row.Children.Add(remove);
            return row;
        }
        void SelectDraftProject(ChatView view)
        {
            string folder=view.Folder;
            if(!String.IsNullOrEmpty(folder) && !String.Equals(folder,Path.Combine(Store.SettingsDir,"Chats"),StringComparison.OrdinalIgnoreCase))
            {
                AddProject(folder,null);
                SelectProject(folder,view.ConversationBranch);
                return;
            }
            withoutProject=true;
            repo.SelectedIndex=-1;
        }
        void MountDraft(ChatView view)
        {
            chosen=chats.First(p=>p.Value==view).Key;
            view.ReopenIssue();
            Mount(view);
            view.FocusPrompt();
        }
        async void OpenDraft(ChatView view)
        {
            try
            {
                if(view.UnsentContent.Length==0){RefreshSessions();return;}
                if(current==view && ChatVisible){view.ReopenIssue();view.FocusPrompt();return;}
                var ticket=view.DraftTicket;
                if(ticket!=null)
                {
                    if(!view.OnIssue(ticket.Key,client))
                    {
                        await Activate(view.DraftScope);
                        if(closed || !view.OnIssue(ticket.Key,client))return;
                    }
                    // 同一工单可能打开多个尚无线程编号的页签，必须恢复原输入框。
                    await SelectTicket(ticket,null,view.IssueWorkspace,keepTab:true,draft:view);
                    return;
                }
                if(view.IssueWorkspace!=null){OpenWorkspace(view.IssueWorkspace,null,true,view);return;}
                Reset();Module("Chats");
                SelectDraftProject(view);
                MountDraft(view);Rebuild();
            }
            catch(Exception ex){Fail(ex);}
        }
    }
}
