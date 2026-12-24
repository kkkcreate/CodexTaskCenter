using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        // 每个标签保留独立的终端缓冲区和进程。收起、切换会话均不销毁。
        sealed class TerminalTab
        {
            public int Id;
            public string Directory;
            public Button Button;
            public LocalPty Shell;
            public bool Waiting;
            public readonly BlockingCollection<string> Output=new BlockingCollection<string>(48);
            public readonly CancellationTokenSource Cancel=new CancellationTokenSource();
            public void Receive(string data)
            {
                try{Output.Add(data,Cancel.Token);}
                catch(OperationCanceledException){}
            }
            public Task Stop()
            {
                Cancel.Cancel();
                if(Shell==null)return Task.CompletedTask;
                Shell.Dispose();return Shell.Completion;
            }
        }
        readonly List<TerminalTab> terminals=new List<TerminalTab>();
        readonly DispatcherTimer outputTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(24)};
        TerminalTab activeTerminal;
        TerminalSurface surface;
        int nextTerminal;
        double terminalHeight=double.NaN;
        Task closingTerminals=Task.CompletedTask;
        internal string LastCompleted;
        string closedTurn;

        internal static bool TerminalFocused {get{return views.Any(v=>v.Get<Border>("TerminalBody").IsKeyboardFocusWithin);}}
        void ResizeTerminal()
        {
            double height=Root.ActualHeight;
            double desired=double.IsNaN(terminalHeight)?height*.34:terminalHeight;
            Get<Border>("TerminalBody").Height=Math.Max(66,Math.Min(desired,height-306));
        }
        void SetupTerminal()
        {
            Btn("TerminalToggle").Click+=(s,e)=>ShowTerminal(Get<Border>("Terminal").Visibility!=Visibility.Visible);
            Btn("CloseTerminal").Click+=(s,e)=>ShowTerminal(false);
            Btn("NewTerminal").Click+=(s,e)=>NewTerminal();
            Btn("EndTerminal").Click+=(s,e)=>{if(activeTerminal!=null)CloseTerminal(activeTerminal);};
            Get<Thumb>("TerminalGrip").DragDelta+=(s,e)=>{
                terminalHeight=Math.Max(66,Math.Min(Get<Border>("TerminalBody").ActualHeight-e.VerticalChange,Root.ActualHeight-306));
                ResizeTerminal();
            };
            Root.SizeChanged+=(s,e)=>{if(e.HeightChanged && Get<Border>("Terminal").IsVisible)ResizeTerminal();};
            var strip=Get<ScrollViewer>("TabScroll");
            strip.PreviewMouseWheel+=(s,e)=>{strip.ScrollToHorizontalOffset(strip.HorizontalOffset-e.Delta);e.Handled=true;};
            outputTimer.Tick+=(s,e)=>FlushTerminalOutput();
        }
        internal void ShowTerminal(bool open)
        {
            Get<Border>("Terminal").Visibility=open?Visibility.Visible:Visibility.Collapsed;
            if(!open)return;
            ResizeTerminal();
            if(terminals.Count==0)NewTerminal();else SelectTerminal(activeTerminal);
        }
        void TerminalError(string reason)
        {
            CloseTerminals();
            if(closed)return;
            Get<Border>("Terminal").Visibility=Visibility.Visible;
            Get<Border>("TerminalBody").Child=new TextBlock{Text=reason,TextWrapping=TextWrapping.Wrap,
                VerticalAlignment=VerticalAlignment.Top,Foreground=Brushes.Firebrick,Margin=new Thickness(4)};
        }
        async void NewTerminal()
        {
            if(closed)return;
            if(workspace!=null && (workspace.Checking || workspace.Removed))
            {Say("工作区正在检查或已移除，请在可用工作区中打开终端。");return;}
            if(!Directory.Exists(dir))
            {
                if(dir==Path.Combine(Store.SettingsDir,"Chats"))Directory.CreateDirectory(dir);
                else {TerminalError("工作目录不存在，请重新选择项目。");return;}
            }
            var tab=new TerminalTab{Id=++nextTerminal,Directory=dir};
            var button=new Button{Content="PowerShell "+tab.Id,FontSize=12,Padding=new Thickness(10,4,10,4),ToolTip=dir};
            tab.Button=button;
            button.Click+=(s,e)=>SelectTerminal(tab);
            button.MouseDown+=(s,e)=>{if(e.ChangedButton==System.Windows.Input.MouseButton.Middle){e.Handled=true;CloseTerminal(tab);}};
            terminals.Add(tab);
            Get<StackPanel>("TerminalTabs").Children.Add(button);
            Btn("EndTerminal").IsEnabled=true;
            var existing=surface;
            SelectTerminal(tab);
            if(existing!=null)
            {
                existing.Post(tab.Id,"open");
                return;
            }
            TerminalSurface page=null;
            try
            {
                page=surface=new TerminalSurface();
                page.Message=data=>{if(page==surface && !closed)TerminalMessage(data);};
                page.Failed=reason=>Root.Dispatcher.BeginInvoke(new Action(()=>{if(page==surface)TerminalError(reason);}));
                Get<Border>("TerminalBody").Child=page.Control;
                await page.Start();
                if(surface!=page)return;
                await Task.Delay(8500);
                if(surface==page && !page.Ready)TerminalError("本地终端未能加载，请检查 WebView2 运行时。");
            }
            catch(Exception ex){if(surface==page)TerminalError("无法打开本地终端，请检查 WebView2 运行时。"+ex.GetBaseException().Message);}
        }
        void SelectTerminal(TerminalTab tab)
        {
            if(tab==null || !terminals.Contains(tab))return;
            if(activeTerminal!=null)activeTerminal.Button.Background=Brushes.Transparent;
            activeTerminal=tab;tab.Button.Background=Shade(239);
            Root.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                if(activeTerminal!=tab || closed)return;
                tab.Button.BringIntoView();
                if(surface!=null && surface.Ready && surface.Control.IsVisible)
                {surface.Control.Focus();surface.Post(tab.Id,"select");}
            }));
        }
        void TerminalMessage(string message)
        {
            var fields=message.Split(new[]{':'},3);
            int id;
            if(fields.Length!=3 || !int.TryParse(fields[0],out id))return;
            if(id==0 && fields[1]=="ready")
            {
                foreach(var item in terminals)surface.Post(item.Id,"open");
                SelectTerminal(activeTerminal);
                outputTimer.Start();return;
            }
            var tab=terminals.FirstOrDefault(t=>t.Id==id);
            if(tab==null)return;
            string value=fields[2];
            switch(fields[1])
            {
                case "drain":tab.Waiting=false;return;
                case "input":if(tab.Shell!=null)tab.Shell.Send(value);return;
                case "start":
                case "resize":
                    var size=value.Split(',');int cols,rows;
                    if(size.Length!=2 || !int.TryParse(size[0],out cols) || !int.TryParse(size[1],out rows))return;
                    if(tab.Shell!=null){tab.Shell.Resize(cols,rows);return;}
                    if(fields[1]!="start")return;
                    try
                    {
                        if(workspace!=null && (workspace.Removed || workspace.Checking))throw new IOException("工作区已不可用。");
                        tab.Shell=new LocalPty(tab.Directory,cols,rows,tab.Receive,()=>{
                            if(!Root.Dispatcher.HasShutdownStarted)Root.Dispatcher.BeginInvoke(new Action(()=>CloseTerminal(tab)));
                        });
                    }
                    catch(Exception ex)
                    {
                        string reason=ex is EntryPointNotFoundException?"此 Windows 版本不支持 ConPTY。":ex.Message;
                        surface.Post(id,"data","无法启动 PowerShell。"+reason+"\r\n");
                    }
                    return;
            }
        }
        void FlushTerminalOutput()
        {
            if(surface==null || !surface.Ready)return;
            foreach(var tab in terminals)
            {
                string part;
                if(tab.Waiting || !tab.Output.TryTake(out part))continue;
                var chunk=new StringBuilder(part);
                while(chunk.Length<32768 && tab.Output.TryTake(out part))chunk.Append(part);
                tab.Waiting=true;
                surface.Post(tab.Id,"data",chunk.ToString());
            }
        }
        void CloseTerminal(TerminalTab tab)
        {
            int index=terminals.IndexOf(tab);
            if(index<0)return;
            if(terminals.Count==1){CloseTerminals();return;}
            terminals.RemoveAt(index);
            TrackClose(tab.Stop());
            if(surface!=null)surface.Post(tab.Id,"close");
            Get<StackPanel>("TerminalTabs").Children.Remove(tab.Button);
            if(activeTerminal==tab)SelectTerminal(terminals[Math.Min(index,terminals.Count-1)]);
        }
        void TrackClose(Task task)
        {
            closingTerminals=closingTerminals.IsCompleted?task:Task.WhenAll(closingTerminals,task);
        }
        internal Task CloseTerminals()
        {
            outputTimer.Stop();
            foreach(var tab in terminals)TrackClose(tab.Stop());
            terminals.Clear();activeTerminal=null;
            var page=surface;surface=null;
            Get<StackPanel>("TerminalTabs").Children.Clear();
            Btn("EndTerminal").IsEnabled=false;
            Get<Border>("TerminalBody").Child=null;
            ShowTerminal(false);
            if(page!=null)page.Dispose();
            return closingTerminals;
        }
        static void CloseTaskTerminals(ChatView view,string turn)
        {
            if(!String.IsNullOrEmpty(turn) && view.closedTurn==turn)return;
            view.closedTurn=turn;
            if(view.workspace==null)view.CloseTerminals();
            else CloseWorkspaceTerminals(view.workspace);
        }
        internal static Task CloseWorkspaceTerminals(Workspace work)
        {
            return Task.WhenAll(views.Where(v=>work.Contains(v.dir)).Select(v=>v.CloseTerminals()).ToArray());
        }
        void CloseProcesses()
        {
            CloseTerminals();
            if(maintenance!=null)maintenance.Dispose();
        }
    }
}
