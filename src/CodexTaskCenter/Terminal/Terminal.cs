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
            public string Directory,Prepared;
            public TextBlock Name,Version,Location;
            public SideTab Page;
            public LocalPty Shell;
            public RunAddresses Run;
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
        TerminalTab activeTerminal,lastRun;
        TerminalSurface surface;
        int nextTerminal;
        Task closingTerminals=Task.CompletedTask;
        internal string LastCompleted;
        string closedTurn;

        internal static bool TerminalFocused {get{return views.Any(v=>v.Get<Border>("TerminalBody").IsKeyboardFocusWithin);}}
        void SetupTerminal()
        {
            Btn("NewTerminal").Click+=(s,e)=>NewTerminal();
            outputTimer.Tick+=(s,e)=>FlushTerminalOutput();
        }
        internal void ShowTerminal(bool open)
        {
            if(!open){HideSide();return;}
            if(terminals.Count==0)NewTerminal();else SelectTerminal(activeTerminal);
        }
        void TerminalError(string reason)
        {
            CloseTerminals();
            if(closed)return;
            NewTab();SideHint(reason);
        }
        internal void RunDevelopmentCommand(string command)
        {
            if(String.IsNullOrWhiteSpace(command) || command.Any(Char.IsControl))throw new IOException("请配置单行启动命令。");
            NewTerminal(command);
        }
        async void NewTerminal(string prepared=null)
        {
            if(closed)return;
            if(Removing(dir) || workspace!=null && (workspace.Checking || workspace.Removed))
            {SideHint("工作区正在检查或已移除，请在可用工作区中打开终端。");return;}
            if(!Directory.Exists(dir))
            {
                if(dir==Path.Combine(Store.SettingsDir,"Chats"))Directory.CreateDirectory(dir);
                else {TerminalError("工作目录不存在，请重新选择项目。");return;}
            }
            var tab=new TerminalTab{Id=++nextTerminal,Directory=dir,Prepared=prepared};
            if(prepared!=null){tab.Run=new RunAddresses(workspace);lastRun=tab;}
            tab.Page=AddSideTab(PageType.Terminal,"PowerShell",dir);
            tab.Page.Terminal=tab;
            var preview=new StackPanel{Width=298};
            tab.Name=new TextBlock{FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=Shade(35),Margin=new Thickness(0,1,0,12)};
            var mono=new FontFamily("Consolas, Microsoft YaHei UI");
            tab.Version=new TextBlock{FontFamily=mono,FontSize=12,Foreground=Shade(40),Text="正在启动 PowerShell…"};
            tab.Location=new TextBlock{FontFamily=mono,FontSize=12,Foreground=Shade(40),TextWrapping=TextWrapping.Wrap,Text="PS "+tab.Directory+">",Margin=new Thickness(0,2,0,2)};
            preview.Children.Add(tab.Name);preview.Children.Add(tab.Version);preview.Children.Add(tab.Location);
            TabCard(tab.Page,preview);
            terminals.Add(tab);
            NameTerminals();
            if(UsageChanged!=null)UsageChanged();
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
            activeTerminal=tab;
            ShowSideTab(tab.Page);
            FocusTerminal(tab);
        }
        void FocusTerminal(TerminalTab tab)
        {
            Root.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                if(tab==null || activeTerminal!=tab || selectedTab!=tab.Page || closed || !fileOpen)return;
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
                FocusTerminal(activeTerminal);
                outputTimer.Start();return;
            }
            var tab=terminals.FirstOrDefault(t=>t.Id==id);
            if(tab==null)return;
            string value=fields[2];
            switch(fields[1])
            {
                case "drain":tab.Waiting=false;return;
                case "run":
                    if(tab.Run!=null && tab.Prepared==null && tab.Run.Read(value))UpdateRunAddress();
                    return;
                case "missing":
                    if(tab==activeTerminal && tab.Run!=null)ChatResult("启动日志已不在当前终端的滚动记录中。",true);
                    return;
                case "version":
                    if(System.Text.RegularExpressions.Regex.IsMatch(value,@"^PowerShell [0-9.]{3,30}$"))tab.Version.Text=value;
                    return;
                case "directory":
                    if(tab.Prepared!=null && tab.Shell!=null)
                    {
                        string command=tab.Prepared;tab.Prepared=null;
                        // 只响应新终端的首次提示符。配置文件若切到了别的目录，避免在错误的项目运行命令。
                        if(!CurrentRun(tab) || !String.Equals(value.TrimEnd('\\','/'),tab.Directory.TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase))
                        {
                            tab.Run=null;
                            ChatResult("终端启动目录与当前项目不一致，未执行运行命令。",true);
                            return;
                        }
                        surface.Post(id,"watch");
                        tab.Shell.Send(command+"\r");
                    }
                    else if(tab.Run!=null)
                    {
                        // 下一次 PowerShell 提示符表示本次预设命令已结束，终端本身仍可继续使用。
                        tab.Run=null;
                        UpdateRunAddress();
                    }
                    // 提示符报告的路径仅用于显示，工作区生命周期仍绑定到启动目录。
                    if(value.Length>0 && value.Length<=1024 && !value.Any(Char.IsControl))tab.Location.Text="PS "+value+">";
                    return;
                case "input":if(tab.Shell!=null)tab.Shell.Send(value);return;
                case "start":
                case "resize":
                    var size=value.Split(',');int cols,rows;
                    if(size.Length!=2 || !int.TryParse(size[0],out cols) || !int.TryParse(size[1],out rows))return;
                    if(tab.Shell!=null){tab.Shell.Resize(cols,rows);return;}
                    if(fields[1]!="start")return;
                    try
                    {
                        if(Removing(dir) || workspace!=null && (workspace.Removed || workspace.Checking))throw new IOException("工作区已不可用。");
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
        void NameTerminals()
        {
            // 只重排可见序号，进程和终端消息仍按原来的唯一编号寻址。
            for(int i=0;i<terminals.Count;i++)
                terminals[i].Page.Rename(terminals[i].Name.Text=terminals.Count==1?"PowerShell":"PowerShell "+(i+1));
        }
        void CloseTerminal(TerminalTab tab)
        {
            int index=terminals.IndexOf(tab);
            if(index<0)return;
            if(terminals.Count==1){CloseTerminals();return;}
            terminals.RemoveAt(index);
            if(lastRun==tab)lastRun=null;
            NameTerminals();
            TrackClose(tab.Stop());
            if(surface!=null)surface.Post(tab.Id,"close");
            if(activeTerminal==tab)activeTerminal=terminals[Math.Min(index,terminals.Count-1)];
            DropTab(tab.Page);
            UpdateRunAddress();
        }
        void TrackClose(Task task)
        {
            closingTerminals=closingTerminals.IsCompleted?task:Task.WhenAll(closingTerminals,task);
        }
        internal Task CloseTerminals()
        {
            outputTimer.Stop();
            var tabs=terminals.ToArray();
            foreach(var tab in tabs)TrackClose(tab.Stop());
            terminals.Clear();activeTerminal=lastRun=null;
            UpdateRunAddress();
            if(tabs.Length!=0 && UsageChanged!=null)UsageChanged();
            var page=surface;surface=null;
            Get<Border>("TerminalBody").Child=null;
            foreach(var tab in tabs.Where(t=>t.Page!=selectedTab))DropTab(tab.Page);
            foreach(var tab in tabs.Where(t=>t.Page==selectedTab))DropTab(tab.Page);
            if(page!=null)page.Dispose();
            return closingTerminals;
        }
        static void CloseTaskTerminals(ChatView view,string turn)
        {
            if(!String.IsNullOrEmpty(turn) && view.closedTurn==turn)return;
            view.closedTurn=turn;
            // Jira 的人工验证期间还需要使用终端，验证通过时再收起。
            if(view.ticket!=null || view.workspace!=null && !String.IsNullOrEmpty(view.workspace.Scope) && view.workspace.Scope!="local")return;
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
            if(treeStop!=null)treeStop.Cancel();
            if(maintenance!=null)maintenance.Dispose();
        }
    }
}
