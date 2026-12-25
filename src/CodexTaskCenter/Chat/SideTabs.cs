using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        enum PageType { Start, File, Terminal, Web, Chat, Picture }
        sealed class SideTab
        {
            public PageType Kind;
            public string Path,Query;
            public double Offset,Horizontal;
            public Border Header;
            public TextBlock Title;
            public FrameworkElement Page;
            public TerminalTab Terminal;
            public ChatView Chat;
            public WebView2CompositionControl Browser;
        }
        readonly List<SideTab> sideTabs=new List<SideTab>();
        readonly List<string> recentFiles=new List<string>();
        SideTab selectedTab;
        bool isSideChat;
        CancellationTokenSource fileSearch;
        void SetupTabs()
        {
            Btn("IssueTab").Click+=(s,e)=>HideSide();
            Btn("PaneToggle").Click+=(s,e)=>{
                if(selectedTab==null)NewTab();else SelectPage(selectedTab);
            };
            Btn("SourceClose").Click+=(s,e)=>{if(ticket!=null && CollapseIssue!=null)CollapseIssue();else HideSide();};
            Btn("AddTab").Click+=(s,e)=>NewTab();
            Btn("BrowseSource").Click+=(s,e)=>BrowseFile();
            Btn("NewSideChat").Click+=(s,e)=>StartSideChat();
            var query=Get<TextBox>("SideQuery");
            query.TextChanged+=(s,e)=>SearchFiles();
            query.PreviewKeyDown+=async(s,e)=>{
                if(e.Key!=Key.Enter && e.Key!=Key.Down)return;
                e.Handled=true;
                string term=query.Text.Trim();
                Uri url;
                if(e.Key==Key.Enter && WebAddress(term,out url)){OpenAddress();return;}
                string file=LocalFile(term,dir);
                if(e.Key==Key.Enter && file!=null && File.Exists(file)){await OpenFile(file,Path.GetFileName(file));return;}
                var first=Get<StackPanel>("SideResults").Children.OfType<Button>().FirstOrDefault();
                if(first!=null)
                {
                    if(e.Key==Key.Down)first.Focus();
                    else first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            };
            Get<ScrollViewer>("Launcher").SizeChanged+=(s,e)=>FitLauncher();
            var strip=Get<ScrollViewer>("TabScroll");
            strip.PreviewMouseWheel+=(s,e)=>{strip.ScrollToHorizontalOffset(strip.HorizontalOffset-e.Delta);e.Handled=true;};
        }
        SideTab AddSideTab(PageType kind,string title,string path=null)
        {
            int index=sideTabs.Count;
            if(kind!=PageType.Start && fileOpen && selectedTab!=null && selectedTab.Kind==PageType.Start)
            {
                index=sideTabs.IndexOf(selectedTab);
                RemoveHeader(selectedTab);selectedTab=null;
            }
            var item=new SideTab{Kind=kind,Path=path};
            var head=new Border{CornerRadius=new CornerRadius(8),Background=Brushes.Transparent,Margin=new Thickness(1,0,1,0),
                Height=29,MaxWidth=174,ToolTip=path};
            item.Header=head;
            var line=new DockPanel();
            var close=new Button{Content="\uE711",Style=(Style)Root.FindResource("circle"),Height=22,Width=22,
                FontSize=10,Margin=new Thickness(0,0,4,0),Foreground=Shade(100)};
            System.Windows.Automation.AutomationProperties.SetName(close,"关闭 "+title);
            close.Click+=(s,e)=>CloseTab(item);
            DockPanel.SetDock(close,Dock.Right);line.Children.Add(close);
            var label=new DockPanel{Margin=new Thickness(8,0,3,0)};
            string icon=new[]{"\uE710","\uE8A5","\uE756","\uE774","\uE8F2","\uEB9F"}[(int)kind];
            if(kind==PageType.File)label.Children.Add(FileGlyph.For(path,14));
            else label.Children.Add(new TextBlock{FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=13,Text=icon,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center});
            item.Title=new TextBlock{Text=title,FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=112,VerticalAlignment=VerticalAlignment.Center};
            label.Children.Add(item.Title);
            var pick=new Button{Content=label,Margin=new Thickness(0),Padding=new Thickness(0),MinWidth=92,HorizontalContentAlignment=HorizontalAlignment.Left};
            System.Windows.Automation.AutomationProperties.SetName(pick,title);
            pick.Click+=(s,e)=>SelectPage(item);
            line.Children.Add(pick);head.Child=line;
            head.PreviewMouseDown+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle){e.Handled=true;CloseTab(item);}};
            Action paint=()=>{
                bool active=fileOpen && selectedTab==item;
                head.Background=active?Shade(240):head.IsMouseOver?Shade(247):Brushes.Transparent;
                pick.Foreground=active?Shade(35):Shade(116);
                close.Opacity=active || head.IsMouseOver || head.IsKeyboardFocusWithin?1:0;
                close.IsHitTestVisible=close.Opacity>0;
            };
            head.MouseEnter+=(s,e)=>paint();head.MouseLeave+=(s,e)=>paint();
            head.IsKeyboardFocusWithinChanged+=(s,e)=>paint();
            head.Tag=paint;
            sideTabs.Insert(index,item);Get<StackPanel>("SideTabs").Children.Insert(index,head);
            return item;
        }
        void NewTab()
        {
            ShowSideTab(AddSideTab(PageType.Start,"新标签页"));
        }
        async void SelectPage(SideTab tab)
        {
            if(!sideTabs.Contains(tab))return;
            if(tab.Kind==PageType.Terminal){SelectTerminal(tab.Terminal);return;}
            ShowSideTab(tab);
            if(tab.Kind==PageType.File)await LoadFile(tab);
        }
        internal void HideSide()
        {
            fileOpen=false;fileWide=false;
            LayoutFiles();
            foreach(var tab in sideTabs)((Action)tab.Header.Tag)();
            if(!closed && Root.IsVisible)input.Focus();
        }
        void ShowSideTab(SideTab tab)
        {
            if(closed || !sideTabs.Contains(tab))return;
            if(selectedTab!=null && selectedTab.Kind==PageType.File)
            {
                selectedTab.Offset=Get<TextBox>("SourceText").VerticalOffset;
                selectedTab.Horizontal=Get<TextBox>("SourceText").HorizontalOffset;
            }
            if(fileSearch!=null)fileSearch.Cancel();
            fileSequence++;
            selectedTab=tab;
            fileOpen=true;LayoutFiles();
            foreach(var item in sideTabs)((Action)item.Header.Tag)();
            Get<Border>("Terminal").Visibility=tab.Kind==PageType.Terminal?Visibility.Visible:Visibility.Collapsed;
            Get<DockPanel>("CodePage").Visibility=tab.Kind==PageType.File?Visibility.Visible:Visibility.Collapsed;
            Get<ScrollViewer>("Launcher").Visibility=tab.Kind==PageType.Start?Visibility.Visible:Visibility.Collapsed;
            var host=Get<ContentControl>("PageHost");
            host.Content=tab.Page;
            host.Visibility=tab.Page==null?Visibility.Collapsed:Visibility.Visible;
            if(tab.Kind==PageType.Start)
            {
                if(ShowIssueTools!=null)ShowIssueTools(this);
                Get<TextBox>("SideQuery").Text=tab.Query??"";
                SearchFiles();
            }
            if(tab.Kind==PageType.File && tab.Path!=null)
            {
                recentFiles.Remove(tab.Path);recentFiles.Insert(0,tab.Path);
                if(recentFiles.Count>8)recentFiles.RemoveAt(8);
            }
            Root.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                if(closed || !fileOpen || selectedTab!=tab)return;
                tab.Header.BringIntoView();
                if(tab.Kind==PageType.Start)Get<TextBox>("SideQuery").Focus();
            }));
        }
        internal void FitLauncher()
        {
            bool jira=Btn("NewIssueChat").Visibility==Visibility.Visible;
            var width=Get<ScrollViewer>("Launcher").ActualWidth;
            Get<System.Windows.Controls.Primitives.UniformGrid>("SideTools").Columns=jira?(width<496?2:4):(width<300?1:3);
        }
        void RemoveHeader(SideTab tab)
        {
            sideTabs.Remove(tab);
            Get<StackPanel>("SideTabs").Children.Remove(tab.Header);
        }
        void DropTab(SideTab tab)
        {
            if(tab==null || !sideTabs.Contains(tab))return;
            int index=sideTabs.IndexOf(tab);
            RemoveHeader(tab);
            if(selectedTab==tab)
            {
                fileSequence++;
                if(fileSearch!=null)fileSearch.Cancel();
                selectedTab=null;
                Get<ContentControl>("PageHost").Content=null;
                if(sideTabs.Count==0)HideSide();
                else
                {
                    var next=sideTabs[Math.Min(index,sideTabs.Count-1)];
                    if(fileOpen)SelectPage(next);else selectedTab=next;
                }
            }
            if(tab.Browser!=null)tab.Browser.Dispose();
            if(tab.Chat!=null)tab.Chat.Dispose();
        }
        void CloseTab(SideTab tab)
        {
            if(tab.Chat!=null && (tab.Chat.IsBusy || tab.Chat.sending || tab.Chat.queuedTurn!=null))
            {tab.Chat.ChatResult("请先停止当前任务或撤回排队消息。",true);return;}
            if(tab.Terminal!=null){CloseTerminal(tab.Terminal);return;}
            DropTab(tab);
        }
        void DisposePages()
        {
            if(fileSearch!=null)fileSearch.Cancel();
            foreach(var tab in sideTabs)
            {
                if(tab.Browser!=null)tab.Browser.Dispose();
                if(tab.Chat!=null)tab.Chat.Dispose();
            }
            sideTabs.Clear();
        }
        void StartSideChat()
        {
            // 侧边聊天独立于工单，不继承原会话的工程目录、工单资料或授权。
            var chat=new ChatView{ErrorHandler=ErrorHandler,ResultHandler=ResultHandler};
            chat.isSideChat=true;chat.ArchiveRequest=ArchiveRequest;chat.RefreshArchiveButton();chat.Btn("PaneToggle").Visibility=Visibility.Collapsed;
            var tab=AddSideTab(PageType.Chat,"侧边聊天");
            tab.Chat=chat;tab.Page=chat.Root;
            ShowSideTab(tab);
            chat.input.Focus();
        }
        async void BrowseFile()
        {
            var dialog=new Microsoft.Win32.OpenFileDialog{Title="打开文件",CheckFileExists=true,Multiselect=false};
            if(Directory.Exists(dir))dialog.InitialDirectory=dir;
            if(dialog.ShowDialog(Window.GetWindow(Root))!=true)return;
            var file=LocalFile(dialog.FileName,dir);
            if(file==null){SideHint("请选择本地文件。");return;}
            await OpenFile(file,Path.GetFileName(file));
        }
        void SideHint(string text)
        {
            var hint=Get<TextBlock>("SideHint");
            hint.Text=text;hint.Visibility=String.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
        }
        static List<string> FindFiles(string root,string query,CancellationToken token)
        {
            var hits=new List<string>();
            var todo=new Queue<string>();
            todo.Enqueue(root);
            var skip=new HashSet<string>(new[]{".git","node_modules",".vs","bin","obj","dist"},StringComparer.OrdinalIgnoreCase);
            while(todo.Count>0 && hits.Count<16 && !token.IsCancellationRequested)
            {
                try
                {
                    foreach(var file in Directory.EnumerateFileSystemEntries(todo.Dequeue()))
                    {
                        if(token.IsCancellationRequested || hits.Count>=16)break;
                        var flags=File.GetAttributes(file);
                        if((flags&FileAttributes.ReparsePoint)!=0)continue;
                        if((flags&FileAttributes.Directory)!=0)
                        {
                            if(!skip.Contains(Path.GetFileName(file)))todo.Enqueue(file);
                        }
                        else if(file.Substring(root.Length).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)hits.Add(file);
                    }
                }
                catch(UnauthorizedAccessException){}
                catch(IOException){}
            }
            return hits;
        }
        async void SearchFiles()
        {
            var tab=selectedTab;
            if(tab==null || tab.Kind!=PageType.Start || closed)return;
            if(fileSearch!=null)fileSearch.Cancel();
            var request=fileSearch=new CancellationTokenSource();
            var text=tab.Query=Get<TextBox>("SideQuery").Text;
            var term=text.Trim();
            Get<TextBlock>("QueryHint").Visibility=text==""?Visibility.Visible:Visibility.Collapsed;
            SideHint("");
            var list=Get<StackPanel>("SideResults");list.Children.Clear();
            var title=Get<TextBlock>("ResultTitle");title.Visibility=Visibility.Collapsed;
            var folder=dir;
            try
            {
                Uri url;
                if(WebAddress(term,out url)){SideHint("按 Enter 打开网页");return;}
                if(term!="")await Task.Delay(170,request.Token);
                var files=term==""?recentFiles.ToList():await Task.Run(()=>FindFiles(folder,term.Replace('/','\\'),request.Token));
                if(request.IsCancellationRequested || closed || tab!=selectedTab)return;
                if(files.Count==0){if(term!="")SideHint("当前目录没有匹配的文件");return;}
                title.Text=term==""?"最近打开":"文件";title.Visibility=Visibility.Visible;
                foreach(var file in files)
                {
                    var row=new StackPanel{HorizontalAlignment=HorizontalAlignment.Left};
                    row.Children.Add(new TextBlock{Text=Path.GetFileName(file),FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis});
                    row.Children.Add(new TextBlock{Text=Path.GetFileName(Path.GetDirectoryName(file)),Foreground=Shade(130),FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis});
                    var suggestion=new DockPanel();suggestion.Children.Add(FileGlyph.For(file));suggestion.Children.Add(row);
                    var pick=new Button{Content=suggestion,ToolTip=file,Padding=new Thickness(10,6,10,6),HorizontalAlignment=HorizontalAlignment.Left};
                    pick.Click+=async(s,e)=>await OpenFile(file,Path.GetFileName(file));
                    list.Children.Add(pick);
                }
            }
            catch(OperationCanceledException){}
            catch(Exception ex){if(tab==selectedTab && !request.IsCancellationRequested)ChatError(ex,"查找文件失败");}
            finally{if(fileSearch==request)fileSearch=null;request.Dispose();}
        }
        static bool WebAddress(string input,out Uri target)
        {
            if(input.StartsWith("localhost:",StringComparison.OrdinalIgnoreCase) || input.StartsWith("127.0.0.1:"))input="http://"+input;
            return Uri.TryCreate(input,UriKind.Absolute,out target) && (target.Scheme=="http" || target.Scheme=="https") &&
                target.Host!="" && target.UserInfo=="";
        }
        async void OpenAddress()
        {
            var query=Get<TextBox>("SideQuery");
            Uri target;
            if(!WebAddress(query.Text.Trim(),out target))
            {
                if(fileSearch!=null)fileSearch.Cancel();
                query.Focus();query.SelectAll();SideHint("输入 http:// 或 https:// 开头的网址，按 Enter 打开。");return;
            }
            var tab=AddSideTab(PageType.Web,target.Host,target.AbsoluteUri);
            var page=new DockPanel();
            var toolbar=new DockPanel{Margin=new Thickness(5)};
            var address=new TextBox{Text=target.AbsoluteUri,Padding=new Thickness(7,4,7,4),BorderBrush=Shade(223),FontSize=12};
            var back=new Button{Content="←",IsEnabled=false};
            System.Windows.Automation.AutomationProperties.SetName(back,"后退");
            var refresh=new Button{Content="↻",IsEnabled=false};
            System.Windows.Automation.AutomationProperties.SetName(refresh,"刷新");
            toolbar.Children.Add(back);toolbar.Children.Add(refresh);toolbar.Children.Add(address);
            DockPanel.SetDock(toolbar,Dock.Top);page.Children.Add(toolbar);
            var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(10,4,10,4),Visibility=Visibility.Collapsed,Foreground=Brushes.Firebrick};
            DockPanel.SetDock(status,Dock.Top);page.Children.Add(status);
            tab.Page=page;ShowSideTab(tab);
            try
            {
                var web=tab.Browser=new WebView2CompositionControl();
                page.Children.Add(web);
                var env=await TerminalSurface.BrowserEnvironment();
                if(closed || !sideTabs.Contains(tab))return;
                await web.EnsureCoreWebView2Async(env);
                if(closed || !sideTabs.Contains(tab))return;
                var core=web.CoreWebView2;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.IsWebMessageEnabled=false;
                core.Settings.AreDevToolsEnabled=false;
                core.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
                core.DownloadStarting+=(s,e)=>e.Cancel=true;
                core.NewWindowRequested+=(s,e)=>e.Handled=true;
                core.NavigationStarting+=(s,e)=>{
                    Uri safe;
                    e.Cancel=!WebAddress(e.Uri,out safe);
                    status.Visibility=Visibility.Collapsed;
                };
                core.NavigationCompleted+=(s,e)=>{
                    if(closed || !sideTabs.Contains(tab))return;
                    back.IsEnabled=core.CanGoBack;
                    address.Text=core.Source;
                    tab.Header.ToolTip=core.Source;
                    if(!e.IsSuccess){status.Visibility=Visibility.Collapsed;ChatError(new InvalidOperationException(e.WebErrorStatus.ToString()),"页面加载失败");}
                };
                core.DocumentTitleChanged+=(s,e)=>{if(!closed && sideTabs.Contains(tab))tab.Title.Text=core.DocumentTitle;};
                back.Click+=(s,e)=>{if(core.CanGoBack)core.GoBack();};
                refresh.IsEnabled=true;refresh.Click+=(s,e)=>core.Reload();
                address.KeyDown+=(s,e)=>{
                    if(e.Key!=Key.Enter)return;
                    Uri to;
                    if(WebAddress(address.Text.Trim(),out to))core.Navigate(to.AbsoluteUri);
                    else{status.Text="仅支持 HTTP 和 HTTPS 网页。";status.Visibility=Visibility.Visible;}
                    e.Handled=true;
                };
                core.Navigate(target.AbsoluteUri);
            }
            catch(Exception ex)
            {
                if(closed || !sideTabs.Contains(tab))return;
                status.Visibility=Visibility.Collapsed;ChatError(ex,"无法打开页面");
            }
        }
    }
}
