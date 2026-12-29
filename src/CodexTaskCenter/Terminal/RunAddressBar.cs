using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        void RefreshWorkspaceRun()
        {
            var host=UI<ContentControl>("WorkspaceRun");
            if(Active && selected!=null && client!=null && current!=null && current.OnIssue(selected.Key,client) &&
                workspace.Match==client.Scope+"|"+selected.Key && current.IssueWorkspace==workspace)
                current.ShowWorkspaceRun(host);
            else ChatView.HideRunBar(host);
        }
    }

    sealed partial class ChatView
    {
        internal Action RunAddressChanged;
        bool CurrentRun(TerminalTab tab)
        {
            return !closed && tab!=null && tab.Run!=null && tab.Run.Matches(workspace,dir,thread) &&
                String.Equals(tab.Directory,dir,StringComparison.OrdinalIgnoreCase) &&
                (ticket==null || workspace!=null && ticket.Key==workspace.Key && (ticketApi==null || ticketApi.Scope==workspace.Scope));
        }
        void UpdateRunAddress()
        {
            var tab=fileOpen && selectedTab!=null?selectedTab.Terminal:null;
            RenderRunBar(Get<ContentControl>("TerminalRun"),tab,false);
            if(RunAddressChanged!=null)RunAddressChanged();
        }
        internal void ShowWorkspaceRun(ContentControl host)
        {
            // 切到项目其他页签后只展示本会话最近一次启动的服务，不回退到较早的终端。
            RenderRunBar(host,fileOpen && selectedTab!=null && selectedTab.Terminal!=null?null:lastRun,true);
        }
        internal static void HideRunBar(ContentControl host)
        {
            if(host.Content==null)return;
            host.Visibility=Visibility.Collapsed;
            host.Content=null;host.Tag=null;
        }
        void BindRunCopy(Button button,string address)
        {
            button.Content=ActionIcons.Copy(button.Foreground);
            button.Click+=(s,e)=>{
                try{Clipboard.SetText(address);ActionIcons.Copied(button);}
                catch(Exception ex){ChatError(ex,"无法复制运行地址");}
            };
        }
        void RenderRunBar(ContentControl host,TerminalTab tab,bool compact)
        {
            if(!CurrentRun(tab) || tab.Run.Selected==null)
            {HideRunBar(host);return;}
            var run=tab.Run;
            var link=run.Selected;
            if(host.Tag==link)return;
            string url=link.Url.AbsoluteUri;
            Border bar;
            using(var stream=typeof(ChatView).Assembly.GetManifestResourceStream("RunAddress.xaml"))
                bar=(Border)XamlReader.Load(stream);
            host.Content=bar;host.Tag=link;host.Visibility=Visibility.Visible;
            var address=(TextBlock)bar.FindName("Address");
            var open=(Button)bar.FindName("Open");
            var more=(Button)bar.FindName("More");
            var external=(Button)bar.FindName("External");
            address.Text=url;
            open.ToolTip="在任务中心打开 "+url;
            AutomationProperties.SetName(open,(string)open.ToolTip);
            Action activate=()=>{
                if(host.Tag==link && CurrentRun(tab))OpenWeb(link.Url,true);
            };
            open.Click+=(s,e)=>activate();
            BindRunCopy((Button)bar.FindName("Copy"),url);
            if(compact)
            {
                more.Visibility=external.Visibility=Visibility.Collapsed;
                bar.Background=Brushes.Transparent;bar.BorderThickness=bar.Padding=new Thickness(0);
                bar.Height=28;address.FontSize=12.5;
                return;
            }
            ActionIcons.ExternalAction(external);
            external.Click+=async(s,e)=>{
                external.IsEnabled=false;
                try
                {
                    if(!await ExternalRunBrowser.TryActivateAsync(url) && bar.IsLoaded)activate();
                }
                catch(Exception ex){ChatError(ex,"无法切换浏览器窗口");}
                finally{external.IsEnabled=true;}
            };
            var popup=(Popup)bar.FindName("Options");
            popup.PlacementTarget=bar;
            var menu=(Border)bar.FindName("Menu");
            var pill=(Border)bar.FindName("Pill");
            var green=pill.Background;
            Action fit=()=>{
                bool narrow=bar.ActualWidth<=435;
                bool tiny=bar.ActualWidth<=331;
                ((TextBlock)bar.FindName("Running")).Visibility=tiny?Visibility.Collapsed:Visibility.Visible;
                pill.Background=tiny?Brushes.Transparent:green;
                pill.Padding=new Thickness(tiny?0:7,0,tiny?0:7,0);
                more.Width=external.Width=((Button)bar.FindName("Copy")).Width=tiny?24:28;
                address.FontSize=narrow?12.5:13.5;
                bar.Padding=new Thickness(narrow?9:13,0,narrow?9:13,0);
                menu.Width=Math.Max(120,Math.Min(324,bar.ActualWidth-16));
                popup.HorizontalOffset=narrow?8:Math.Min(81,bar.ActualWidth-menu.Width-10);
            };
            bar.SizeChanged+=(s,e)=>fit();
            bar.Unloaded+=(s,e)=>popup.IsOpen=false;
            menu.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){popup.IsOpen=false;e.Handled=true;more.Focus();}};
            popup.Closed+=(s,e)=>{more.IsHitTestVisible=true;more.ClearValue(Button.BackgroundProperty);};
            more.Click+=(s,e)=>{
                if(popup.IsOpen){popup.IsOpen=false;return;}
                var choices=(StackPanel)bar.FindName("Choices");
                choices.Children.Clear();
                var template=(DataTemplate)bar.Resources["Option"];
                foreach(var option in run.Links.OrderByDescending(a=>a.Local))
                {
                    var row=(Border)template.LoadContent();
                    var pick=(Button)row.FindName("Pick");
                    var kind=(TextBlock)row.FindName("Kind");
                    var text=(TextBlock)row.FindName("Address");
                    kind.Text=option.Local?"本机地址":"局域网地址";
                    text.Text=option.Url.AbsoluteUri;pick.ToolTip=text.Text;
                    AutomationProperties.SetName(pick,kind.Text+" "+text.Text);
                    if(option==link)
                    {
                        row.Background=new SolidColorBrush(Color.FromRgb(240,246,254));
                        text.Foreground=open.Foreground;
                        ((ContentControl)row.FindName("Mark")).Content=ActionIcons.Icon(ActionIcons.Check,open.Foreground);
                    }
                    pick.Click+=(sender,args)=>{popup.IsOpen=false;run.Select(option);UpdateRunAddress();};
                    BindRunCopy((Button)row.FindName("CopyOption"),text.Text);
                    choices.Children.Add(row);
                }
                more.Background=new SolidColorBrush(Color.FromRgb(226,238,252));
                more.IsHitTestVisible=false;
                popup.IsOpen=true;
            };
            ((Button)bar.FindName("Locate")).Click+=(s,e)=>{
                popup.IsOpen=false;
                if(surface!=null && tab.Run==run)surface.Post(tab.Id,"locate",link.Printed);
            };
        }
    }
}
