using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal const string DefaultCommand="pnpm run dev";
        Process session;
        Process shellProcess;
        StreamWriter shellInput;
        string shellPath,sessionRoot;
        bool shellRunning;
        double terminalHeight=double.NaN;
        readonly System.Collections.Generic.List<string> commandHistory=new System.Collections.Generic.List<string>();
        int commandIndex;
        string unsent="";
        void ResizeTerminal()
        {
            double available=Root.ActualHeight;
            double desired=double.IsNaN(terminalHeight)?available*.22:terminalHeight;
            Get<TextBox>("Output").Height=Math.Max(38,Math.Min(desired,available-410));
            Get<TextBlock>("ShellPrompt").MaxWidth=Math.Max(55,Root.ActualWidth*.50);
        }
        void RefreshPrompt()
        {
            var prompt=Get<TextBlock>("ShellPrompt");
            prompt.Text=shellRunning?">":"PS "+(shellPath??dir)+">";
            prompt.ToolTip=shellPath??dir;
            Btn("ShellSend").Content=shellRunning?"\uE71A":"\uE72A";
            Btn("ShellSend").ToolTip=shellRunning?"停止命令并重启终端":"执行命令";
        }
        void WireShell()
        {
            var entry=Get<TextBox>("ShellInput");
            Get<System.Windows.Controls.Primitives.Thumb>("TerminalGrip").DragDelta+=(s,e)=>{
                var output=Get<TextBox>("Output");
                terminalHeight=Math.Max(38,Math.Min(output.ActualHeight-e.VerticalChange,Root.ActualHeight-410));
                ResizeTerminal();
            };
            Root.SizeChanged+=(s,e)=>ResizeTerminal();
            Btn("ShellSend").Click+=(s,e)=>{if(shellRunning)CloseShell();else EnterShell();entry.Focus();};
            entry.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Enter){e.Handled=true;if(!e.IsRepeat)EnterShell();return;}
                if(e.Key==Key.C && Keyboard.Modifiers==ModifierKeys.Control && entry.SelectionLength==0 && shellRunning)
                {e.Handled=true;CloseShell();return;}
                if(shellRunning || (e.Key!=Key.Up && e.Key!=Key.Down))return;
                e.Handled=true;
                if(commandIndex==commandHistory.Count)unsent=entry.Text;
                commandIndex=Math.Max(0,Math.Min(commandHistory.Count,commandIndex+(e.Key==Key.Up?-1:1)));
                entry.Text=commandIndex==commandHistory.Count?unsent:commandHistory[commandIndex];
                entry.CaretIndex=entry.Text.Length;
            };
            RefreshPrompt();
        }
        void CloseShell()
        {
            var child=shellProcess;
            if(child==null)return;
            bool stopped=shellRunning;
            shellProcess=null;shellRunning=false;shellPath=null;
            try{shellInput.Close();}catch(Exception){}
            try{if(stopped || !child.WaitForExit(180))StopTree(child);}catch(Exception ex){if(!closed)Print(ex.Message);}
            if(!closed){RefreshPrompt();if(stopped)Print("已停止");}
        }
        void StartShell()
        {
            if(!Directory.Exists(dir))throw new DirectoryNotFoundException("工作目录不存在，请检查项目或工作区。");
            sessionRoot=dir;shellPath=dir;
            string token="__TASKCENTER_"+Guid.NewGuid().ToString("N")+"__";
            // 用单独的输入流保持 PowerShell 会话，命令只来自用户在终端中提交的一行文本。
            string script=@"[Console]::InputEncoding=[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$OutputEncoding=[Console]::OutputEncoding
while($null -ne ($__tcLine=[Console]::ReadLine())){
  try { . ([ScriptBlock]::Create($__tcLine)) | Out-Default }
  catch { [Console]::WriteLine($_.Exception.Message) }
  finally { [Console]::WriteLine([Environment]::NewLine+'"+token+@"'+$ExecutionContext.SessionState.Path.CurrentLocation.Path) }
}";
            var child=new Process{StartInfo=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoLogo -NoProfile -Command \""+script+"\""){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8}};
            child.OutputDataReceived+=(s,e)=>{
                if(e.Data==null || closed)return;
                Root.Dispatcher.BeginInvoke(new Action(()=>{
                    if(closed || child!=shellProcess)return;
                    if(e.Data.StartsWith(token,StringComparison.Ordinal))
                    {
                        shellPath=e.Data.Substring(token.Length);shellRunning=false;RefreshPrompt();
                    }
                    else Print(e.Data);
                }));
            };
            child.ErrorDataReceived+=(s,e)=>{if(e.Data!=null && !closed)Root.Dispatcher.BeginInvoke(new Action(()=>{if(child==shellProcess)Print(e.Data);}));};
            child.Start();shellProcess=child;
            shellInput=new StreamWriter(child.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true};
            child.BeginOutputReadLine();child.BeginErrorReadLine();ShellExit(child);
        }
        async void ShellExit(Process child)
        {
            try{await Task.Run(()=>child.WaitForExit());}
            catch(Exception ex){if(!closed && child==shellProcess)Print(ex.Message);}
            if(child==shellProcess)
            {
                shellProcess=null;shellPath=null;shellRunning=false;
                if(!closed){RefreshPrompt();Print("PowerShell 已退出");}
            }
            child.Dispose();
        }
        void EnterShell()
        {
            var entry=Get<TextBox>("ShellInput");
            string line=entry.Text;
            if(!shellRunning && String.IsNullOrWhiteSpace(line))return;
            if(line.IndexOfAny(new[]{'\r','\n'})>=0){Print("请逐行输入命令。");return;}
            try
            {
                if(shellProcess!=null && sessionRoot!=dir)
                {
                    if(shellRunning)throw new IOException("工作目录已更改，请先停止上一个命令。");
                    CloseShell();
                }
                if(shellProcess==null)StartShell();
                if(!shellRunning)
                {
                    if(commandHistory.Count==0 || commandHistory.Last()!=line)commandHistory.Add(line);
                    commandIndex=commandHistory.Count;unsent="";
                    Print("PS "+shellPath+"> "+line);
                }
                shellInput.WriteLine(line);
                shellRunning=true;entry.Clear();RefreshPrompt();
            }
            catch(Exception ex){Print(ex.Message);CloseShell();}
        }
        bool customCommand,settingCommand,preparing,stopping;
        internal bool RunFailed;
        internal bool TerminalBusy {get{return preparing || session!=null || shellRunning;}}
        internal bool AutoRun {get{return Get<CheckBox>("RunOnDone").IsChecked==true;}}
        internal string RunCommand {get{return Get<TextBox>("RunCommand").Text.Trim();}}
        internal string LastCompleted;
        internal void SetCommand(string command,bool force)
        {
            if(TerminalBusy || (customCommand && !force))return;
            settingCommand=true;
            Get<TextBox>("RunCommand").Text=String.IsNullOrWhiteSpace(command)?DefaultCommand:command.Trim();
            settingCommand=customCommand=false;
        }
        internal void ShowTerminal(bool open)
        {
            Get<Border>("Terminal").Visibility=open?Visibility.Visible:Visibility.Collapsed;
            if(open){ResizeTerminal();RefreshPrompt();Get<TextBox>("ShellInput").Focus();}
        }
        void SetupTerminal()
        {
            Btn("TerminalToggle").Click+=(s,e)=>ShowTerminal(Get<Border>("Terminal").Visibility!=Visibility.Visible);
            Btn("CloseTerminal").Click+=(s,e)=>ShowTerminal(false);
            Btn("CleanTerminal").Click+=(s,e)=>Get<TextBox>("Output").Clear();
            Btn("Run").Click+=async(s,e)=>{
                if(preparing || stopping)return;
                if(session==null){await RunProject(false);return;}
                try{stopping=true;var child=session;await Task.Run(()=>StopTree(child));}
                catch(Exception ex){stopping=false;Print(ex.Message);}
            };
            var box=Get<TextBox>("RunCommand");
            box.TextChanged+=(s,e)=>{if(!settingCommand)customCommand=true;};
            box.PreviewKeyDown+=async(s,e)=>{
                if(e.Key!=Key.Enter)return;
                e.Handled=true;
                if(!TerminalBusy && !e.IsRepeat)await RunProject(false);
            };
            WireShell();
        }
        void Print(string text)
        {
            if(closed || text==null)return;
            var output=Get<TextBox>("Output");
            bool follow=output.ExtentHeight-output.VerticalOffset-output.ViewportHeight<30;
            output.AppendText(Regex.Replace(text,@"\x1B\[[0-9;?]*[ -/]*[@-~]","")+Environment.NewLine);
            if(output.Text.Length>1500000)output.Text=output.Text.Substring(300000);
            if(follow)output.ScrollToEnd();
        }
        static void StopTree(Process child)
        {
            if(child==null || child.HasExited)return;
            using(var stop=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"taskkill.exe"),"/T /F /PID "+child.Id){
                UseShellExecute=false,CreateNoWindow=true}))
            {
                if(!stop.WaitForExit(5000) || (stop.ExitCode!=0 && !child.HasExited))throw new IOException("无法停止当前终端。");
            }
        }
        void CloseProcesses()
        {
            CloseShell();
            if(maintenance!=null)maintenance.Dispose();
            try{StopTree(session);}catch(Exception){}
        }
        async void ReadExit(Process child)
        {
            int code=-1;
            try{await Task.Run(()=>child.WaitForExit());code=child.ExitCode;}catch(Exception ex){Print(ex.Message);}
            child.Dispose();
            session=null;RunFailed=!stopping && code!=0;
            if(closed)return;
            string state=stopping?"已停止":"已退出 · "+code;
            Get<TextBlock>("TerminalState").Text=state;Print(state);
            stopping=false;
            Get<TextBox>("RunCommand").IsReadOnly=false;Btn("Run").Content="运行";
        }
        internal async Task<bool> RunProject(bool auto)
        {
            if(TerminalBusy || closed)return false;
            if(Busy || Maintaining || sending || (ExternalRunning && !auto)){Print("任务正在执行，请稍后启动项目。");return false;}
            ShowTerminal(true);
            var w=workspace;
            var folder=dir;
            var command=RunCommand;
            preparing=true;RunFailed=false;
            var status=Get<TextBlock>("TerminalState");
            Get<TextBox>("RunCommand").IsReadOnly=true;Btn("Run").IsEnabled=false;
            try
            {
                if(command=="")throw new IOException("请填写启动命令。");
                status.Text=auto || w!=null?"核对远端分支…":"启动中…";
                Print("PS "+folder+"> "+command);
                if(w!=null)
                {
                    await Task.Run(()=>Worktrees.Verify(w));
                    await GitTask(w,"sync");
                    await Task.Run(()=>{Worktrees.Verify(w);Worktrees.Latest(folder,w.BaseRef);});
                }
                else if(auto && Worktrees.HasRepository(folder))
                    await Task.Run(()=>Worktrees.Latest(folder,"refs/heads/"+Worktrees.Git(folder,"branch","--show-current")));
                if(closed || dir!=folder || Busy || sending || (auto && !AutoRun))throw new IOException("任务已变化，取消启动。");
                string script="[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false);$ErrorActionPreference='Stop';"+command+"\nif($null -ne $LASTEXITCODE){exit $LASTEXITCODE}";
                var child=new Process{StartInfo=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoLogo -NoProfile -NonInteractive -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(script))){
                    WorkingDirectory=folder,CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,
                    StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8}};
                DataReceivedEventHandler line=(s,e)=>{if(e.Data!=null && !closed)Root.Dispatcher.BeginInvoke(new Action(()=>Print(e.Data)));};
                child.OutputDataReceived+=line;child.ErrorDataReceived+=line;
                child.Start();session=child;
                child.BeginOutputReadLine();child.BeginErrorReadLine();ReadExit(child);
                Btn("Run").Content="停止";status.Text="PowerShell  ·  运行中";
                return true;
            }
            catch(Exception ex){RunFailed=true;status.Text="未启动";Print(Regex.Replace(ex.Message,@"(https?://)[^\s/]+@","$1…@"));return false;}
            finally{preparing=false;Btn("Run").IsEnabled=true;Get<TextBox>("RunCommand").IsReadOnly=session!=null;}
        }
    }
}
