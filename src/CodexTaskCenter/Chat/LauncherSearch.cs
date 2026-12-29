using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        sealed class RecentPage
        {
            public Uri Address;
            public string Title;
            public BitmapImage Icon;
        }
        readonly List<RecentPage> recentPages=new List<RecentPage>();
        Task currentLookup;
        bool SuggestionsVisible {get{return Get<Popup>("QueryPopup").IsOpen;}}

        // 只保留当前会话中成功打开的网页，输入时不向网站发起请求。
        void RememberPage(string address,string title,BitmapImage icon=null)
        {
            Uri uri;
            if(!HttpAddress(address,out uri))return;
            recentPages.RemoveAll(x=>x.Address.AbsoluteUri==uri.AbsoluteUri);
            recentPages.Insert(0,new RecentPage{Address=uri,Title=String.IsNullOrWhiteSpace(title)?uri.Host:title,Icon=icon});
            if(recentPages.Count>12)recentPages.RemoveAt(12);
        }

        void CloseSuggestions()
        {
            if(fileSearch!=null)fileSearch.Cancel();
            currentLookup=null;
            Get<Popup>("QueryPopup").IsOpen=false;
            Btn("WebSuggestion").Visibility=Visibility.Collapsed;
            Btn("SearchWeb").Visibility=Visibility.Collapsed;
        }

        static Uri SearchAddress(string term)
        {
            // 不把本地路径、带凭据的地址或其他协议误当作外部搜索词。
            if(String.IsNullOrWhiteSpace(term) || term.Length>2048 || term.Contains(@"\") ||
                term.StartsWith("/") || Uri.IsWellFormedUriString(term,UriKind.Absolute) || term.Contains("://"))return null;
            return new Uri("https://www.baidu.com/s?wd="+Uri.EscapeDataString(term));
        }

        void SetupQueryPopup()
        {
            var query=Get<TextBox>("SideQuery");
            var anchor=Get<Grid>("QueryAnchor");
            var popup=Get<Popup>("QueryPopup");
            var panel=Get<Border>("QueryPanel");
            var website=Btn("WebSuggestion");
            var search=Btn("SearchWeb");
            Window host=null;
            MouseButtonEventHandler outside=(s,e)=>{
                if(!anchor.IsMouseOver && !panel.IsMouseOver)CloseSuggestions();
            };
            EventHandler hide=(s,e)=>CloseSuggestions();
            popup.Opened+=(s,e)=>{
                host=Window.GetWindow(Root);
                if(host==null)return;
                host.PreviewMouseDown+=outside;host.Deactivated+=hide;host.LocationChanged+=hide;
            };
            popup.Closed+=(s,e)=>{
                if(host==null)return;
                host.PreviewMouseDown-=outside;host.Deactivated-=hide;host.LocationChanged-=hide;
                host=null;
            };
            anchor.IsVisibleChanged+=(s,e)=>{if(!anchor.IsVisible)CloseSuggestions();};
            Get<ScrollViewer>("Launcher").ScrollChanged+=(s,e)=>{
                if(e.VerticalChange!=0 && e.OriginalSource==s)CloseSuggestions();
            };
            anchor.SizeChanged+=(s,e)=>{if(popup.IsOpen && e.PreviousSize.Width>0)CloseSuggestions();};
            website.Click+=(s,e)=>OpenAddress();
            search.Click+=(s,e)=>{
                var term=query.Text.Trim();
                if(!popup.IsOpen || !search.IsVisible || !Equals(search.Content,term))return;
                var address=SearchAddress(term);
                if(address!=null)OpenUserWebLink(address);
            };
            query.TextChanged+=(s,e)=>SearchFiles(true);
            query.PreviewMouseLeftButtonDown+=(s,e)=>{if(!popup.IsOpen)SearchFiles(true);};
            query.LostKeyboardFocus+=(s,e)=>Root.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                if(!closed && !panel.IsKeyboardFocusWithin && !query.IsKeyboardFocused)CloseSuggestions();
            }));
            panel.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;query.Focus();CloseSuggestions();return;}
                if(e.Key!=Key.Up && e.Key!=Key.Down)return;
                var items=Get<StackPanel>("SideResults").Children.OfType<Button>().ToList();
                if(website.IsVisible)items.Insert(0,website);
                if(search.IsVisible)items.Insert(0,search);
                int index=items.FindIndex(x=>x.IsKeyboardFocusWithin)+(e.Key==Key.Up?-1:1);
                e.Handled=true;
                if(index<0)query.Focus();
                else if(index<items.Count)items[index].Focus();
            };
            query.PreviewKeyDown+=async(s,e)=>{
                if(e.Key!=Key.Enter && e.Key!=Key.Down)return;
                e.Handled=true;
                string term=query.Text.Trim();
                if(!popup.IsOpen)SearchFiles(true);
                if(website.Visibility==Visibility.Visible)
                {
                    if(e.Key==Key.Enter)OpenAddress();
                    else website.Focus();
                    return;
                }
                string file=term==""?null:LocalFile(term,dir);
                if(e.Key==Key.Enter && file!=null && File.Exists(file)){await OpenFile(file,Path.GetFileName(file));return;}
                // 回车时本地搜索可能仍在防抖或枚举文件，等待该次结果，切换输入或关闭弹层即取消。
                var lookup=currentLookup;
                if(lookup!=null)await lookup;
                if(closed || currentLookup!=lookup || !popup.IsOpen || query.Text.Trim()!=term)return;
                var first=search.Visibility==Visibility.Visible?search:Get<StackPanel>("SideResults").Children.OfType<Button>().FirstOrDefault();
                if(first!=null && popup.IsOpen)
                {
                    if(e.Key==Key.Down)first.Focus();
                    else first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            };
        }

        void SideHint(string text)
        {
            var hint=Get<TextBlock>("SideHint");
            hint.Text=text;hint.Visibility=String.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
            if(hint.Visibility==Visibility.Visible)Get<Popup>("QueryPopup").IsOpen=true;
        }

        Button Suggestion(FrameworkElement icon,string title,string detail,string tip,Action open)
        {
            var line=new DockPanel{VerticalAlignment=VerticalAlignment.Center};
            // 图标按原尺寸排版，文字间距另计，避免文件图标的默认外边距挤占绘制空间。
            icon.Margin=new Thickness(0,0,10,0);
            icon.Width=16;
            icon.VerticalAlignment=VerticalAlignment.Center;
            line.Children.Add(icon);
            var label=Caption(title,13);label.Foreground=Shade(37);
            if(!String.IsNullOrEmpty(detail))label.Inlines.Add(new System.Windows.Documents.Run(" — "+detail){Foreground=Shade(136)});
            line.Children.Add(label);
            var item=SummaryAction(line,title+" "+detail,open);
            item.Height=36;item.ToolTip=tip;item.Padding=new Thickness(10,0,10,0);
            return item;
        }

        void SearchFiles(bool interactive=false)
        {
            currentLookup=FindSuggestions(interactive);
        }
        async Task FindSuggestions(bool interactive)
        {
            var tab=selectedTab;
            if(tab==null || tab.Kind!=PageType.Start || closed || !fileOpen)return;
            if(fileSearch!=null)fileSearch.Cancel();
            var request=fileSearch=new CancellationTokenSource();
            var text=tab.Query=Get<TextBox>("SideQuery").Text;
            var term=text.Trim();
            Get<TextBlock>("QueryHint").Visibility=text==""?Visibility.Visible:Visibility.Collapsed;
            SideHint("");
            var popup=Get<Popup>("QueryPopup");
            var list=Get<StackPanel>("SideResults");list.Children.Clear();
            Get<ScrollViewer>("QueryScroll").ScrollToHome();
            var folder=dir;
            try
            {
                Uri url;
                var website=Btn("WebSuggestion");
                var search=Btn("SearchWeb");
                search.Visibility=Visibility.Collapsed;search.Content=null;
                bool web=WebAddress(term,out url);
                website.Content=web?term:null;
                website.ToolTip=web?url.AbsoluteUri:null;
                System.Windows.Automation.AutomationProperties.SetName(website,web?"打开网址 "+term:"打开网址");
                website.Visibility=web?Visibility.Visible:Visibility.Collapsed;
                if(term=="" && !interactive){popup.IsOpen=false;return;}
                foreach(var page in recentPages.Where(x=>(!web || x.Address.AbsoluteUri!=url.AbsoluteUri) &&
                    (x.Title.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0 ||
                     x.Address.AbsoluteUri.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0)).Take(6))
                {
                    var uri=page.Address;
                    string address=uri.GetLeftPart(UriPartial.Path).Substring(uri.Scheme.Length+3).TrimEnd('/');
                    var mark=WebMark();mark.Content=page.Icon;mark.Height=16;
                    list.Children.Add(Suggestion(mark,page.Title,address,address,()=>OpenUserWebLink(uri)));
                }
                if(web){popup.IsOpen=true;return;}
                if(list.Children.Count>0)popup.IsOpen=true;
                else if(term!="")SideHint("正在查找文件…");
                if(term!="")await Task.Delay(170,request.Token);
                var files=term==""?recentFiles.ToList():String.IsNullOrWhiteSpace(folder)?new List<string>():
                    await Task.Run(()=>FindFiles(folder,term.Replace('/','\\'),request.Token),request.Token);
                if(request.IsCancellationRequested || closed || tab!=selectedTab)return;
                SideHint("");
                foreach(var file in files)
                {
                    string path=Path.GetDirectoryName(file)??"";
                    if(!String.IsNullOrEmpty(folder) && path.StartsWith(folder.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                        path=path.Substring(folder.TrimEnd('\\').Length+1);
                    else if(path==folder)path=Path.GetFileName(path);
                    list.Children.Add(Suggestion(FileGlyph.For(file),Path.GetFileName(file),path,file,async()=>{
                        if(!closed && dir==folder && tab==selectedTab)await OpenFile(file,Path.GetFileName(file));
                    }));
                }
                if(files.Count==0 && SearchAddress(term)!=null)
                {
                    search.Content=term;
                    search.ToolTip="使用百度搜索「"+term+"」";
                    System.Windows.Automation.AutomationProperties.SetName(search,"搜索网页 "+term);
                    search.Visibility=Visibility.Visible;popup.IsOpen=true;
                }
                else if(term!="" && list.Children.Count==0)SideHint("当前目录没有匹配的文件");
                else popup.IsOpen=list.Children.Count>0;
            }
            catch(OperationCanceledException){}
            catch(Exception ex){if(tab==selectedTab && !request.IsCancellationRequested)SideHint("查找文件失败，"+ex.Message);}
            finally{if(fileSearch==request)fileSearch=null;request.Dispose();}
        }
    }
}
