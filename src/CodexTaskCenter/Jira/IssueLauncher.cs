using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal Action<ChatView> ShowIssueTools;
        internal bool OnIssue(string key,JiraClient api)
        {
            return ticket!=null && ticket.Key==key && ticketApi!=null && api!=null && ticketApi.Scope==api.Scope;
        }
        internal bool HasDraftOrTools
        {
            get{return HasSession || workspace!=null || !String.IsNullOrWhiteSpace(Draft) || attachments.Any(a=>a.Remote==null) || sideTabs.Count>0;}
        }
        internal Workspace IssueWorkspace {get{return workspace!=null && !workspace.Removed?workspace:null;}}
        internal void FinishLauncher()
        {
            if(selectedTab!=null && selectedTab.Kind==PageType.Start)
            {
                if(fileSearch!=null)fileSearch.Cancel();
                RemoveHeader(selectedTab);
                selectedTab=null;
            }
            HideSide();
        }
        internal void FocusPrompt(){if(!Archived)input.Focus();}
    }

    sealed partial class JiraBoard
    {
        bool CurrentIssue(ChatView view)
        {
            return !closed && selected!=null && view.OnIssue(selected.Key,client) && details.ContainsKey(selected.Key);
        }
        void BindIssueLauncher(ChatView view)
        {
            view.ShowIssueTools=DrawIssueLauncher;
            ((Button)view.Root.FindName("NewIssueChat")).Click+=(s,e)=>{
                if(current!=view || Busy || !CurrentIssue(view))return;
                view.FinishLauncher();
                version++;workspace=null;freshIssueChat=true;
                Layout(true);
                MountWork(null,details[selected.Key],null);
                UpdateActions();Rebuild();current.FocusPrompt();
            };
            ((Button)view.Root.FindName("IssueArchives")).Click+=(s,e)=>{
                if(current==view && !Busy && CurrentIssue(view))OpenArchives(client.Scope,selected.Key);
            };
        }
        void DrawIssueLauncher(ChatView view)
        {
            var tools=(DockPanel)view.Root.FindName("IssueTools");
            var others=(StackPanel)view.Root.FindName("OtherIssueChats");
            others.Children.Clear();
            others.Visibility=Visibility.Collapsed;
            bool active=CurrentIssue(view);
            tools.Visibility=((Button)view.Root.FindName("NewIssueChat")).Visibility=active?Visibility.Visible:Visibility.Collapsed;
            view.FitLauncher();
            if(!active)return;
            ((TextBlock)view.Root.FindName("NewIssueKey")).Text=selected.Key;
            var archives=(Button)view.Root.FindName("IssueArchives");
            int count=ArchivedFor(client.Scope,selected.Key).Count();
            archives.Content="已归档  "+count;
            archives.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
            // 切换时保留原对话的草稿和终端，每条对话继续使用自己的工作区。
            foreach(var other in chats.Values.Distinct().Where(c=>c!=view && !c.Archived && CurrentIssue(c) && c.HasDraftOrTools))
            {
                if(others.Children.Count==0)
                    others.Children.Add(new TextBlock{Text="本工单的其他对话",Foreground=Ink("#656A70"),Margin=new Thickness(0,0,0,6)});
                var entry=latest.FirstOrDefault(e=>e.Id==other.ThreadId);
                var work=other.IssueWorkspace;
                string text=String.IsNullOrWhiteSpace(other.Draft)?(entry==null?selected.Key:entry.Title):other.Draft.Trim().Split('\n')[0];
                string state=entry!=null?JiraConversationLabel(entry):other.HasSession?"工单对话":"草稿";
                var row=new TextBlock{Text=state+"    "+text,TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap};
                var button=new Button{Style=(Style)view.Root.FindResource("fileRow"),Content=row,Padding=new Thickness(9,7,9,7),
                    ToolTip=text+(work==null?"":"\n"+Path.GetFileName(work.Folder))};
                button.MouseEnter+=(s,e)=>button.Background=Ink("#F2F4F7");
                button.MouseLeave+=(s,e)=>button.ClearValue(Control.BackgroundProperty);
                button.Click+=(s,e)=>{
                    if(Busy || current!=view || other.Archived || !CurrentIssue(view) || !CurrentIssue(other))return;
                    view.FinishLauncher();
                    version++;workspace=other.IssueWorkspace;
                    freshIssueChat=!other.HasSession && workspace==null;
                    chosen=other.ThreadId??chats.First(p=>p.Value==other).Key;
                    other.SetTicket(details[selected.Key],client);
                    Mount(other);UpdateActions();Rebuild();other.FocusPrompt();
                };
                others.Children.Add(button);
            }
            if(others.Children.Count>0)others.Visibility=Visibility.Visible;
        }
    }
}
