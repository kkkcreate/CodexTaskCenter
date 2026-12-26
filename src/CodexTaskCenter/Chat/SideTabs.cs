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
        enum PageType { Start, File, Terminal, Web, Chat, Picture, Log }
        sealed class SideTab
        {
            public PageType Kind;
            public string Path,Query;
            public double Offset,Horizontal;
            public bool Changes,Tree;
            public string SourceOnly;
            public string TreeRoot;
            public readonly HashSet<string> ExpandedFolders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public Border Header;
            public TextBlock Title;
            public FrameworkElement UnsavedDot;
            public Action<string> Rename;
            public FrameworkElement Page;
            public TerminalTab Terminal;
            public ChatView Chat;
            public WebView2CompositionControl Browser;
        }
        readonly List<SideTab> sideTabs=new List<SideTab>();
        static readonly Brush TabActive=new SolidColorBrush(Color.FromRgb(240,241,242));
        static readonly Brush TabMuted=new SolidColorBrush(Color.FromRgb(132,137,142));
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
            Root.Resources["FolderShape"]=Geometry.Parse(FileGlyph.FolderShape);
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
            Get<Border>("TabBar").SizeChanged+=(s,e)=>SizeTabs();
            strip.PreviewMouseWheel+=(s,e)=>{strip.ScrollToHorizontalOffset(strip.HorizontalOffset-e.Delta);e.Handled=true;};
        }
        void SizeTabs()
        {
            bool jira=ticket!=null;
            double available=Get<Border>("TabBar").ActualWidth-(Btn("SourceExpand").Visibility==Visibility.Visible?108:78);
            double width=Math.Floor(available/Math.Max(1,sideTabs.Count+(jira?1:0)));
            if(jira)Btn("IssueTab").Width=Math.Min(159,Math.Max(92,width))-2;
            foreach(var item in sideTabs)
            {
                double max=159;
                if(item.Kind==PageType.File && item.Path!=null)
                {
                    item.Title.Measure(new Size(double.PositiveInfinity,28));
                    max=Math.Min(236,Math.Max(max,item.Title.DesiredSize.Width+68));
                }
                item.Header.Width=Math.Min(max,Math.Max(104,width))-2;
            }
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
                Height=28,ToolTip=path};
            item.Header=head;
            var frame=new Grid();
            var line=new DockPanel();
            frame.Children.Add(line);
            var divider=new Border{Width=1,Height=12,Background=Shade(231),IsHitTestVisible=false,HorizontalAlignment=HorizontalAlignment.Left};
            frame.Children.Add(divider);
            var close=new Button{Content="\uE711",Style=(Style)Root.FindResource("circle"),Height=22,Width=22,
                FontSize=9,Margin=new Thickness(0,0,5,0),Foreground=Shade(128)};
            close.Click+=(s,e)=>CloseTab(item);
            DockPanel.SetDock(close,Dock.Right);line.Children.Add(close);
            var label=new DockPanel{Margin=new Thickness(11,0,2,0)};
            string icon=new[]{"\uE710","\uE8A5","\uE756","\uE774","\uE8F2","\uEB9F","\uE9F9"}[(int)kind];
            if(kind==PageType.Picture)
            {
                var glyph=new System.Windows.Shapes.Path{Width=14,Height=14,Margin=new Thickness(0,0,6,0),Stretch=Stretch.Uniform,
                    StrokeThickness=1.25,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                    Data=Geometry.Parse("M13 8 A6 6 0 1 1 8 3 M6 8 L12.7 1.3 Q14 0 15 1 Q16 2 14.7 3.3 L8 10 L5 11 Z M10.5 3.5 L12.5 5.5")};
                glyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding("Foreground"){
                    RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(Button),1)});
                label.Children.Add(glyph);
            }
            else if(kind==PageType.File)label.Children.Add(new ContentPresenter());
            else label.Children.Add(new TextBlock{FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=13,Text=icon,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center});
            if(kind==PageType.File)
            {
                item.UnsavedDot=new System.Windows.Shapes.Ellipse{Width=6,Height=6,Fill=Shade(145),VerticalAlignment=VerticalAlignment.Center,
                    Margin=new Thickness(5,0,2,0),Visibility=Visibility.Collapsed};
                System.Windows.Automation.AutomationProperties.SetName(item.UnsavedDot,"未保存");
                DockPanel.SetDock(item.UnsavedDot,Dock.Right);
                label.Children.Add(item.UnsavedDot);
            }
            item.Title=new TextBlock{Text=title,FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=kind==PageType.File?170:112,VerticalAlignment=VerticalAlignment.Center};
            label.Children.Add(item.Title);
            var pick=new Button{Content=label,Style=(Style)Root.FindResource("tabButton")};
            item.Rename=name=>{
                if(kind==PageType.File)
                {
                    label.Children.RemoveAt(0);
                    if(item.Path!=null)label.Children.Insert(0,FileGlyph.For(item.Path,14));
                    else label.Children.Insert(0,FileGlyph.Folder(14,"#505761",6));
                    head.ToolTip=item.Path;
                    UpdateTabDot(item);
                }
                item.Title.Text=name;
                if(kind==PageType.File && sideTabs.Contains(item))SizeTabs();
                System.Windows.Automation.AutomationProperties.SetName(pick,name);
                System.Windows.Automation.AutomationProperties.SetName(close,"关闭 "+name);
            };
            item.Rename(title);
            pick.Click+=(s,e)=>SelectPage(item);
            line.Children.Add(pick);head.Child=frame;
            head.PreviewMouseDown+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle){e.Handled=true;CloseTab(item);}};
            Action paint=()=>{
                bool active=fileOpen && selectedTab==item;
                bool over=head.IsMouseOver || head.IsKeyboardFocusWithin;
                head.Background=active || over?TabActive:Brushes.Transparent;
                pick.Foreground=active?Shade(35):TabMuted;
                int before=sideTabs.IndexOf(item)-1;
                bool adjacent=before<0?ticket!=null && fileOpen:
                    !(fileOpen && selectedTab==sideTabs[before]) && !sideTabs[before].Header.IsMouseOver;
                divider.Visibility=!active && !over && adjacent?Visibility.Visible:Visibility.Hidden;
                close.Opacity=active || over?1:0;
                close.IsHitTestVisible=close.Opacity>0;
            };
            MouseEventHandler hover=(s,e)=>{
                paint();
                int next=sideTabs.IndexOf(item)+1;
                if(next>0 && next<sideTabs.Count)((Action)sideTabs[next].Header.Tag)();
            };
            head.MouseEnter+=hover;head.MouseLeave+=hover;
            head.IsKeyboardFocusWithinChanged+=(s,e)=>paint();
            head.Tag=paint;
            sideTabs.Insert(index,item);Get<StackPanel>("SideTabs").Children.Insert(index,head);
            SizeTabs();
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
            if(tab==editedTab)
            {
                if(!PreviewVisible)SourceText.Focus();return;
            }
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
            if(selectedTab!=null && selectedTab==editedTab)
            {
                selectedTab.Offset=SourceText.VerticalOffset;
                selectedTab.Horizontal=SourceText.HorizontalOffset;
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
            SizeTabs();
            foreach(var item in sideTabs)((Action)item.Header.Tag)();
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
        async void CloseTab(SideTab tab)
        {
            if(tab.Chat!=null && (tab.Chat.IsBusy || tab.Chat.sending || tab.Chat.queuedTurn!=null))
            {tab.Chat.ChatResult("请先停止当前任务或撤回排队消息。",true);return;}
            if(tab.Chat!=null && !await tab.Chat.ConfirmFileClose(null))return;
            if(tab.Kind==PageType.File && !await ConfirmFileClose(tab))return;
            if(tab==editedTab){editedTab=null;activeSource=null;}
            if(tab.Terminal!=null){CloseTerminal(tab.Terminal);return;}
            DropTab(tab);
        }
        void DisposePages()
        {
            CloseDocumentPreview();
            if(fileSearch!=null)fileSearch.Cancel();
            if(treeScan!=null)treeScan.Cancel();
            foreach(var tab in sideTabs)
            {
                if(tab.Browser!=null)tab.Browser.Dispose();
                if(tab.Chat!=null)tab.Chat.Dispose();
            }
            sideTabs.Clear();
        }
        void StartSideChat()
        {
            // 侧边聊天使用新对话默认权限，不继承原会话的目录和工单资料。
            var chat=new ChatView(defaults:permissionDefaults,saveDefaults:savePermissionDefaults){ErrorHandler=ErrorHandler,ResultHandler=ResultHandler};
            chat.isSideChat=true;chat.ArchiveRequest=ArchiveRequest;chat.RefreshArchiveButton();chat.Btn("PaneToggle").Visibility=Visibility.Collapsed;
            var tab=AddSideTab(PageType.Chat,"侧边聊天");
            tab.Chat=chat;tab.Page=chat.Root;
            ShowSideTab(tab);
            chat.input.Focus();
        }
        void BrowseFile()
        {
            if(!Directory.Exists(dir)){SideHint("请先选择本地项目或工作区。");return;}
            var tab=sideTabs.FirstOrDefault(t=>t.TreeRoot==dir && t.Tree);
            if(tab==null)tab=AddSideTab(PageType.File,"打开文件");
            tab.TreeRoot=dir;tab.Tree=true;
            SelectPage(tab);
        }
        void SideHint(string text)
        {
            var hint=Get<TextBlock>("SideHint");
            hint.Text=text;hint.Visibility=String.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
        }
        static bool VisibleEntry(string name,FileAttributes attributes)
        {
            return !name.StartsWith(".",StringComparison.Ordinal) &&
                (attributes&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))==0;
        }
        static List<string> FindFiles(string root,string query,CancellationToken token,int limit=16,bool visibleOnly=false)
        {
            var hits=new List<string>();
            var todo=new Queue<string>();
            todo.Enqueue(root);
            var skip=new HashSet<string>(new[]{".git","node_modules",".vs","bin","obj","dist"},StringComparer.OrdinalIgnoreCase);
            while(todo.Count>0 && hits.Count<limit && !token.IsCancellationRequested)
            {
                try
                {
                    foreach(var file in Directory.EnumerateFileSystemEntries(todo.Dequeue()))
                    {
                        if(token.IsCancellationRequested || hits.Count>=limit)break;
                        var flags=File.GetAttributes(file);
                        if((flags&FileAttributes.ReparsePoint)!=0 || visibleOnly && !VisibleEntry(Path.GetFileName(file),flags))continue;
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
                core.DocumentTitleChanged+=(s,e)=>{if(!closed && sideTabs.Contains(tab))tab.Rename(core.DocumentTitle);};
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
