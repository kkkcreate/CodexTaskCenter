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
using System.Windows.Threading;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        readonly List<Tuple<Uri,string>> recentPages=new List<Tuple<Uri,string>>();
        bool SuggestionsVisible {get{return Get<Popup>("QueryPopup").IsOpen;}}

        // 只保留当前会话中成功打开的网页，输入时不向网站发起请求。
        void RememberPage(string address,string title)
        {
            Uri uri;
            if(!HttpAddress(address,out uri))return;
            recentPages.RemoveAll(x=>x.Item1==uri);
            recentPages.Insert(0,Tuple.Create(uri,String.IsNullOrWhiteSpace(title)?uri.Host:title));
            if(recentPages.Count>12)recentPages.RemoveAt(12);
        }

        void CloseSuggestions()
        {
            if(fileSearch!=null)fileSearch.Cancel();
            Get<Popup>("QueryPopup").IsOpen=false;
            Btn("WebSuggestion").Visibility=Visibility.Collapsed;
        }

        void SetupQueryPopup()
        {
            var query=Get<TextBox>("SideQuery");
            var anchor=Get<Grid>("QueryAnchor");
            var popup=Get<Popup>("QueryPopup");
            var panel=Get<Border>("QueryPanel");
            var website=Btn("WebSuggestion");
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
                int index=items.FindIndex(x=>x.IsKeyboardFocusWithin)+(e.Key==Key.Up?-1:1);
                e.Handled=true;
                if(index<0)query.Focus();
                else if(index<items.Count)items[index].Focus();
            };
            query.PreviewKeyDown+=async(s,e)=>{
                if(e.Key!=Key.Enter && e.Key!=Key.Down)return;
                e.Handled=true;
                string term=query.Text.Trim();
                if(!popup.IsOpen && e.Key==Key.Down)SearchFiles(true);
                if(website.Content!=null)
                {
                    if(e.Key==Key.Enter)OpenAddress();
                    else website.Focus();
                    return;
                }
                string file=term==""?null:LocalFile(term,dir);
                if(e.Key==Key.Enter && file!=null && File.Exists(file)){await OpenFile(file,Path.GetFileName(file));return;}
                var first=Get<StackPanel>("SideResults").Children.OfType<Button>().FirstOrDefault();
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

        async void SearchFiles(bool interactive=false)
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
                bool web=WebAddress(term,out url);
                website.Content=web?term:null;
                website.ToolTip=web?url.AbsoluteUri:null;
                System.Windows.Automation.AutomationProperties.SetName(website,web?"打开网址 "+term:"打开网址");
                website.Visibility=web?Visibility.Visible:Visibility.Collapsed;
                if(term=="" && !interactive){popup.IsOpen=false;return;}
                foreach(var page in recentPages.Where(x=>x.Item1!=url &&
                    (x.Item2.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0 ||
                     x.Item1.AbsoluteUri.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0)).Take(6))
                {
                    var uri=page.Item1;
                    string address=uri.GetLeftPart(UriPartial.Path).Substring(uri.Scheme.Length+3).TrimEnd('/');
                    list.Children.Add(Suggestion(Glyph("\uE774",14),page.Item2,address,address,()=>OpenUserWebLink(uri)));
                }
                if(web){popup.IsOpen=true;return;}
                if(list.Children.Count>0)popup.IsOpen=true;
                else if(term!="")SideHint("正在查找文件…");
                if(term!="")await Task.Delay(170,request.Token);
                if(term!="" && String.IsNullOrWhiteSpace(folder))
                {
                    if(list.Children.Count==0)SideHint("请先选择本地项目或工作区。");
                    return;
                }
                var files=term==""?recentFiles.ToList():await Task.Run(()=>FindFiles(folder,term.Replace('/','\\'),request.Token));
                if(request.IsCancellationRequested || closed || tab!=selectedTab)return;
                SideHint("");
                foreach(var file in files)
                {
                    string path=Path.GetDirectoryName(file)??"";
                    if(!String.IsNullOrEmpty(folder) && path.StartsWith(folder.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                        path=path.Substring(folder.TrimEnd('\\').Length+1);
                    else if(path==folder)path=Path.GetFileName(path);
                    list.Children.Add(Suggestion(FileGlyph.For(file),Path.GetFileName(file),path,file,async()=>await OpenFile(file,Path.GetFileName(file))));
                }
                if(term!="" && list.Children.Count==0)SideHint("当前目录没有匹配的文件");
                else popup.IsOpen=list.Children.Count>0;
            }
            catch(OperationCanceledException){}
            catch(Exception ex){if(tab==selectedTab && !request.IsCancellationRequested)SideHint("查找文件失败，"+ex.Message);}
            finally{if(fileSearch==request)fileSearch=null;request.Dispose();}
        }
    }
}
