using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal Action IssueHistoryMenu,IssueTabsChanged;
        internal bool IssueTabClosed;
        internal bool HasIssueTabs {get{return !IssueTabClosed || sideTabs.Count>0;}}
        static long nextIssueOrder;
        internal readonly long IssueOrder=++nextIssueOrder;

        internal void ReopenIssue()
        {
            IssueTabClosed=false;
            HideSide();
        }
        void CloseConversationTab()
        {
            if(IssueTabClosed)return;
            IssueTabClosed=true;
            if(sideTabs.Count>0 && !fileOpen)SelectPage(selectedTab??sideTabs[0]);
            LayoutFiles();
            if(IssueTabsChanged!=null)IssueTabsChanged();
        }
        internal void ClearIssueTabs()
        {
            linkedTabs.Clear();
            if(tabMenu!=null)tabMenu.IsOpen=false;
            SizeTabs();
        }
        internal void DrawIssueTabs(List<ChatView> group,Func<ChatView,bool> activate)
        {
            linkedTabs.Clear();
            string prefix=ticket==null?"对话":"Jira 对话";
            int index=0;
            foreach(var owner in group)
            {
                string title=group.Count==1?prefix:prefix+" "+(++index);
                if(owner==this)
                {
                    Get<TextBlock>("IssueTabName").Text=title;
                    AutomationProperties.SetName(Btn("IssueTab"),title);
                    continue;
                }
                // 只共享入口，编辑器、终端进程和未保存内容始终由原会话持有。
                if(!owner.IssueTabClosed)
                    IssueLinkTab(owner,title,null,()=>{if(activate(owner))owner.ReopenIssue();},owner.CloseConversationTab);
                foreach(var tab in owner.sideTabs.Where(t=>t.Kind!=PageType.Start))
                {
                    var link=IssueLinkTab(owner,tab.Title.Text,tab,()=>{if(activate(owner))owner.SelectPage(tab);},()=>owner.CloseTab(tab));
                    link.ToolTip=title+" · "+(tab.Path??tab.Title.Text);
                }
            }
            SizeTabs();
        }
        Grid IssueLinkTab(ChatView owner,string text,SideTab tab,Action open,Action close)
        {
            var label=new DockPanel();
            var chat=tab==null?owner:tab.Chat;
            if(chat!=null)
            {
                var signal=chat.TabSignal();
                DockPanel.SetDock(signal,Dock.Right);label.Children.Add(signal);
            }
            if(tab!=null && tab.Kind==PageType.File && tab.Path!=null)label.Children.Add(FileGlyph.For(tab.Path,14));
            else if(tab!=null && tab.Kind==PageType.Web)label.Children.Add(WebMark(tab));
            else if(chat!=null)label.Children.Add(ChatGlyph());
            else label.Children.Add(new TextBlock{Text=tab.Icon,FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Margin=new Thickness(0,0,6,0),FontSize=13,VerticalAlignment=VerticalAlignment.Center});
            if(tab!=null && tab.UnsavedDot!=null && tab.UnsavedDot.Visibility==Visibility.Visible)
            {
                var dot=new Border{Width=6,Height=6,CornerRadius=new CornerRadius(3),Background=Shade(145)};
                DockPanel.SetDock(dot,Dock.Right);label.Children.Add(dot);
            }
            label.Children.Add(new TextBlock{Text=text,FontSize=12,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis});
            var grid=new Grid{Margin=new Thickness(1,0,1,0)};
            var button=new Button{Content=label,Foreground=TabMuted,Padding=new Thickness(10,0,22,0),Style=(Style)Root.FindResource("tabButton")};
            AutomationProperties.SetName(button,text);
            button.Click+=(s,e)=>open();
            grid.Children.Add(button);
            var dismiss=new Button{Content="\uE711",Style=(Style)Root.FindResource("circle"),FontSize=9,Foreground=Shade(128),
                HorizontalAlignment=HorizontalAlignment.Right,Width=22,Height=22,Margin=new Thickness(0,0,4,0)};
            AutomationProperties.SetName(dismiss,"关闭 "+text);
            ActionIcons.OnHover(dismiss,grid);
            dismiss.Click+=(s,e)=>close();
            grid.Children.Add(dismiss);
            grid.PreviewMouseDown+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle){e.Handled=true;close();}};
            linkedTabs.Add(new StripItem{Owner=owner,Page=tab,Name=text,Open=open,Close=close,Header=grid});
            return grid;
        }
    }

    sealed partial class JiraBoard
    {
        static long LastActivity(Entry e){return Math.Max(e.Start,Math.Max(e.Updated,e.End));}
        IEnumerable<Entry> IssueHistoryEntries(string key)
        {
            var scope=client.Scope;
            // 以账号、工单和线程共同定位，避免归档记录和实时索引重复展示。
            return latest.Where(e=>{
                if(String.IsNullOrEmpty(e.Id))return false;
                var link=LinkedIssue(e);
                return link!=null && link.Scope==scope && link.Key==key;
            }).Concat(ArchivedFor(scope,key).Select(a=>a.History()))
              .Concat(prefs.Forks.Values.Where(f=>f.Original!=null && f.Original.Matches(scope,key)).Select(f=>f.Original.History()))
              .OrderByDescending(e=>Math.Max(LastActivity(e),ForkTime(e))).ThenByDescending(ForkTime)
              .GroupBy(e=>e.Id).Select(g=>g.First());
        }
        bool SwitchIssueChat(ChatView view,ChatView other)
        {
            if(Busy || current!=view || !SameTabs(view) || !SameTabs(other))return false;
            if(view==other)return true;
            view.FinishLauncher();
            if(selected==null)
            {
                chosen=other.ThreadId;Mount(other);Rebuild();return true;
            }
            version++;workspace=other.Archived?null:other.IssueWorkspace;
            freshIssueChat=!other.HasSession && workspace==null;
            chosen=other.ThreadId??chats.First(p=>p.Value==other).Key;
            other.SetTicket(details[selected.Key],client);
            Mount(other);UpdateActions();Rebuild();
            return true;
        }
        void RefreshIssueTabs()
        {
            var view=current;
            if(!SameTabs(view))return;
            var group=chats.Values.Distinct().Where(c=>SameTabs(c) && c.HasIssueTabs).OrderBy(c=>c.IssueOrder).ToList();
            if(!view.HasIssueTabs)
            {
                var next=group.LastOrDefault();
                if(next!=null && SwitchIssueChat(view,next))return;
                // 最后一个页签关闭时只折叠面板，下次展开继续当前对话。
                if(selected!=null)Layout(true,true);
                else {view.ForkGroup=null;view.ClearIssueTabs();view.ReopenIssue();return;}
                view.ReopenIssue();
                group.Add(view);
            }
            view.DrawIssueTabs(group,other=>SwitchIssueChat(view,other));
        }
        void OpenIssueHistory(ChatView view)
        {
            if(current!=view || !SameTabs(view))return;
            var anchor=(Button)view.Root.FindName("IssueHistory");
            var list=new StackPanel();
            var popup=new Popup{PlacementTarget=anchor,Placement=PlacementMode.Bottom,AllowsTransparency=true,StaysOpen=false,
                HorizontalOffset=-284,VerticalOffset=-6};
            list.Children.Add(new TextBlock{Text=(selected==null?"":selected.Key+"   ·   ")+"历史对话",Foreground=Ink("#70757C"),Margin=new Thickness(10,6,6,8),FontSize=12});
            Action<string,string,bool,Action> row=(title,summary,active,open)=>{
                var label=new StackPanel();
                label.Children.Add(new TextBlock{Text=title,FontWeight=FontWeights.SemiBold,FontSize=13,Foreground=Ink("#20252A"),TextTrimming=TextTrimming.CharacterEllipsis});
                label.Children.Add(new TextBlock{Text=summary,FontSize=11,Margin=new Thickness(0,3,0,0),Foreground=Ink("#70757C"),TextTrimming=TextTrimming.CharacterEllipsis});
                var button=new Button{Content=label,Style=(Style)view.Root.FindResource("tabButton"),Margin=new Thickness(0,1,0,1),
                Padding=new Thickness(10,6,10,6),Height=50,Background=active?Ink("#EAF3FF"):Brushes.Transparent};
                button.Click+=(s,e)=>{popup.IsOpen=false;if(current==view && SameTabs(view) && !Busy)open();};
                list.Children.Add(button);
            };
            var cached=chats.Values.Distinct().Where(SameTabs).ToArray();
            string fallback=selected==null?"对话":selected.Summary;
            var seen=new HashSet<string>();
            foreach(var entry in TabHistory(view))
            {
                seen.Add(entry.Id);
                var other=cached.FirstOrDefault(c=>c.ThreadId==entry.Id);
                long at=LastActivity(entry);
                var state=prefs.Archived(entry.Id)?"已归档":prefs.HistoryOnly(entry.Id,entry.Turn)?"历史会话":selected==null?entry.Label(Store.Now):JiraConversationLabel(entry);
                string time=at>0?DateTimeOffset.FromUnixTimeSeconds(at).LocalDateTime.ToString("yyyy-MM-dd HH:mm"):"";
                row(String.IsNullOrWhiteSpace(entry.Title)?fallback:entry.Title,state+"   ·   "+time+(other==view?"   ·   当前":""),other==view,()=>{
                    if(other!=null){OpenSavedTab(view,other);return;}
                    if(selected==null){ShowThread(entry);return;}
                    version++;freshIssueChat=false;workspace=For(selected,entry);
                    MountWork(workspace,details[selected.Key],entry);
                    UpdateActions();Rebuild();
                });
            }
            foreach(var other in cached.Where(c=>c.ThreadId==null || !seen.Contains(c.ThreadId)).OrderByDescending(c=>c.IssueOrder))
            {
                string title=String.IsNullOrWhiteSpace(other.Draft)?fallback:other.Draft.Trim().Split('\n')[0];
                row(title,(other.HasSession?"工单对话":"草稿")+(view==other?"   ·   当前":""),view==other,()=>OpenSavedTab(view,other));
            }
            var card=new Border{Child=new ScrollViewer{Content=list,MaxHeight=Math.Max(110,Math.Min(360,view.Root.ActualHeight-90)),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled},
                Background=Brushes.White,Width=308,CornerRadius=new CornerRadius(13),Padding=new Thickness(6),Margin=new Thickness(12),
                BorderBrush=Ink("#E4E6E9"),BorderThickness=new Thickness(1),
                Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=13,ShadowDepth=3,Opacity=.16}};
            System.Windows.Documents.TextElement.SetFontFamily(card,view.Root.FontFamily);
            popup.Child=card;
            anchor.Tag=popup;
            popup.Closed+=(s,e)=>anchor.Tag=null;
            popup.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape)popup.IsOpen=false;};
            DropMenu.Open(popup);
        }
        void OpenSavedTab(ChatView view,ChatView other)
        {
            if(Busy || current!=view || !SameTabs(other))return;
            other.ReopenIssue();
            if(SwitchIssueChat(view,other)){RefreshIssueTabs();other.FocusPrompt();}
        }
    }
}
