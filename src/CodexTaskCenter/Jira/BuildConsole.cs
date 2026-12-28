using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        static void StyleBuildOutput(System.Windows.Controls.Primitives.TextBoxBase box)
        {
            box.Background=Brushes.White;box.Foreground=Brushes.Black;
            box.VerticalContentAlignment=VerticalAlignment.Top;
            box.BorderBrush=new SolidColorBrush(Color.FromRgb(223,229,236));
            box.BorderThickness=new Thickness(1);box.Padding=new Thickness(10);
            box.FontFamily=new FontFamily("Consolas, Microsoft YaHei UI");box.FontSize=13;
            box.IsReadOnly=true;box.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        }
        internal void OpenConsole(DeploymentRecord build,string link,JenkinsClient api,Func<bool> valid)
        {
            var tab=sideTabs.FirstOrDefault(t=>t.Kind==PageType.Log && t.Path==link);
            if(tab!=null){ShowSideTab(tab);return;}
            string title="构建日志 #"+build.Number;
            tab=AddSideTab(PageType.Log,title,link);
            var page=new DockPanel{Margin=new Thickness(10)};
            var top=new DockPanel{Margin=new Thickness(0,0,0,6)};
            var open=new Button{Content="打开 Jenkins",Foreground=Brushes.SteelBlue};
            ActionIcons.ExternalAction(open);
            open.Click+=(s,e)=>{try{JiraBoard.OpenHttp(link);}catch(Exception ex){ChatError(ex);}};
            DockPanel.SetDock(open,Dock.Right);top.Children.Add(open);
            top.Children.Add(new TextBlock{Text=title,FontSize=15,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
            DockPanel.SetDock(top,Dock.Top);page.Children.Add(top);
            var meta=new DockPanel{Margin=new Thickness(0,0,0,8)};
            var reload=new Button{Content="刷新",Foreground=Brushes.SteelBlue,Padding=new Thickness(8,3,8,3)};
            DockPanel.SetDock(reload,Dock.Right);meta.Children.Add(reload);
            var state=new TextBlock{Text="正在读取控制台…",Foreground=Brushes.SteelBlue,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
            meta.Children.Add(state);DockPanel.SetDock(meta,Dock.Top);page.Children.Add(meta);
            var log=new TextBox{IsReadOnlyCaretVisible=true,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                TextWrapping=TextWrapping.NoWrap,IsUndoEnabled=false,AcceptsReturn=true};
            StyleBuildOutput(log);
            page.Children.Add(log);tab.Page=page;ShowSideTab(tab);
            var buffer=new JenkinsClient.LogBuffer();
            Func<bool> attached=()=>!closed && sideTabs.Contains(tab) && tab.Page==page && valid();
            bool reading=false,finished=false;
            Func<Task> refresh=async()=>{
                if(reading || !attached())return;
                reading=true;reload.IsEnabled=false;
                bool last=!build.Pending;
                try
                {
                    string text=await Task.Run(()=>api.ReadConsole(build.Number,buffer));
                    if(!attached())return;
                    if(text!=log.Text)
                    {
                        bool follow=log.SelectionLength==0 && log.VerticalOffset+log.ViewportHeight>=log.ExtentHeight-2;
                        var offset=log.VerticalOffset;var horizontal=log.HorizontalOffset;
                        int start=log.SelectionStart,count=log.SelectionLength;
                        if(text.StartsWith(log.Text,StringComparison.Ordinal))log.AppendText(text.Substring(log.Text.Length));
                        else log.Text=text;
                        if(follow)log.ScrollToEnd();
                        else
                        {
                            log.Select(Math.Min(start,log.Text.Length),Math.Min(count,Math.Max(0,log.Text.Length-start)));
                            log.ScrollToVerticalOffset(offset);log.ScrollToHorizontalOffset(horizontal);
                        }
                    }
                    state.Text=String.Join(" · ",new[]{build.Pending?"构建中":build.Result,JiraBoard.BuildDetail(build),
                        build.Pending?"自动刷新":null}.Where(x=>!String.IsNullOrEmpty(x)));
                    finished=last;
                }
                catch(Exception ex)
                {
                    if(attached())state.Text="日志同步暂停 · "+ex.GetBaseException().Message;
                    finished=true;
                }
                finally{reading=false;reload.IsEnabled=true;}
            };
            // 切走、关闭页签或读完最后一段时停止计时，切回后从原来的字节偏移继续。
            bool polling=false;
            Func<Task> poll=async()=>{
                if(polling)return;
                polling=true;
                try
                {
                    while(attached() && !finished && page.IsVisible && selectedTab==tab && fileOpen)
                    {
                        await refresh();
                        if(!finished)await Task.Delay(2500);
                    }
                }
                finally{polling=false;}
            };
            reload.Click+=async(s,e)=>{finished=false;await refresh();await poll();};
            page.IsVisibleChanged+=async(s,e)=>{if(page.IsVisible)await poll();};
            page.Dispatcher.BeginInvoke(new Action(async()=>await poll()));
        }
    }
}
