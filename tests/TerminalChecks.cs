using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Text.RegularExpressions;

namespace TaskCenter
{
    static class TerminalChecks
    {
        internal static int Run()
        {
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var frame=new DispatcherFrame();
            int code=1;
            app.Dispatcher.BeginInvoke(new Action(async()=>{
                try{await ChatView.VerifyTerminals();code=0;}
                catch(Exception ex){Console.WriteLine(ex);}
                finally{frame.Continue=false;}
            }));
            Dispatcher.PushFrame(frame);
            return code;
        }
    }
    sealed partial class ChatView
    {
        static void VerifyTerminal(bool success,string label)
        {
            if(!success)throw new Exception(label);
            Console.WriteLine("通过 "+label);
        }
        static bool Ended(int pid)
        {
            try{using(var process=Process.GetProcessById(pid))return process.HasExited;}
            catch(ArgumentException){return true;}
        }
        async Task<string> ReadScreen()
        {
            var error=Get<Border>("TerminalBody").Child as TextBlock;
            if(error!=null)throw new Exception(error.Text);
            if(activeTerminal==null || surface==null || !surface.Ready)return "";
            var result=await surface.Control.CoreWebView2.ExecuteScriptAsync(
                "current && Array.from({length:current.term.buffer.active.length},(_,i)=>current.term.buffer.active.getLine(i).translateToString(true)).join('')");
            return new JavaScriptSerializer().Deserialize<string>(result)??"";
        }
        async Task<string> WaitForScreen(string marker)
        {
            var watch=Stopwatch.StartNew();string output="";
            while(watch.ElapsedMilliseconds<15500)
            {
                await Task.Delay(90);
                output=await ReadScreen();
                if(output.Contains(marker))return output;
            }
            throw new Exception("未收到终端输出 "+marker+" "+output);
        }
        Task TypeLine(string line)
        {
            return surface.Control.CoreWebView2.ExecuteScriptAsync("current.term.input("+new JavaScriptSerializer().Serialize(line+"\r")+",true)");
        }
        internal static async Task VerifyTerminals()
        {
            var folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"模拟工作区 test");
            Directory.CreateDirectory(folder);
            var work=new Workspace{Folder=folder,Key="APP-123"};
            var view=new ChatView(work:work);
            var win=new Window{Content=view.Root,Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false,
                WindowStyle=WindowStyle.None,AllowsTransparency=true,Width=900,Height=740};
            try
            {
                win.Show();view.ShowTerminal(true);
                await view.WaitForScreen("test>");
                var first=view.activeTerminal;
                await view.TypeLine("$tcValue='中文';Write-Output ('FIRST-'+$tcValue);Set-Location ..");
                await view.WaitForScreen("FIRST-中文");
                VerifyTerminal(first.Shell!=null,"中文路径启动与输入、非 Git 目录、持久交互");
                view.Btn("AddTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                VerifyTerminal(view.selectedTab.Kind==PageType.Start && view.terminals.Count==1,"新标签页不自动启动终端");
                view.Btn("NewTerminal").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await view.WaitForScreen("test>");
                var second=view.activeTerminal;
                await view.TypeLine("if(!$tcValue){Write-Output ('SECOND'+'-OK')}");
                await view.WaitForScreen("SECOND-OK");
                VerifyTerminal(view.terminals.Count==2 && first.Shell.ProcessId!=second.Shell.ProcessId,"独立终端变量与目录");
                view.NewTab();
                var local=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
                local.Start();
                try
                {
                    var response=Task.Run(async()=>{
                        using(var client=await local.AcceptTcpClientAsync())
                        using(var stream=client.GetStream())
                        {
                            var bytes=new byte[4096];await stream.ReadAsync(bytes,0,bytes.Length);
                            var page=System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nConnection: close\r\n\r\n<title>TaskCenterDemo</title>");
                            await stream.WriteAsync(page,0,page.Length);
                        }
                    });
                    view.Get<TextBox>("SideQuery").Text="http://127.0.0.1:"+((System.Net.IPEndPoint)local.LocalEndpoint).Port+"/";
                    view.OpenAddress();
                    var web=view.selectedTab;
                    for(int i=0;i<120 && web.Title.Text!="TaskCenterDemo";i++)await Task.Delay(100);
                    VerifyTerminal(web.Title.Text=="TaskCenterDemo" && !web.Browser.CoreWebView2.Settings.IsWebMessageEnabled && !Ended(first.Shell.ProcessId),"网页与终端相互隔离，切换页面保留进程");
                    await response;
                    view.CloseTab(web);
                }
                finally{local.Stop();}
                view.ShowTerminal(false);view.ShowTerminal(true);
                view.SelectTerminal(first);
                await view.WaitForScreen("FIRST-中文");
                await view.TypeLine("Write-Output ('RESTORE-'+$tcValue)");
                await view.WaitForScreen("RESTORE-中文");
                view.CloseTab(first.Page);
                await first.Shell.Completion;
                VerifyTerminal(Ended(first.Shell.ProcessId) && !Ended(second.Shell.ProcessId) && view.activeTerminal==second,"收起保留会话与单独关闭标签");
                await view.WaitForScreen("SECOND-OK");
                await view.TypeLine("powershell.exe -NoProfile -Command 'Write-Output (''CHILD='' + $PID);Start-Sleep 60'");
                var output=await view.WaitForScreen("CHILD=");
                for(int i=0;i<45 && !Regex.IsMatch(output,@"CHILD=\d+");i++){await Task.Delay(100);output=await view.ReadScreen();}
                int child=int.Parse(Regex.Match(output,@"CHILD=(\d+)").Groups[1].Value);
                await CloseWorkspaceTerminals(new Workspace{Folder=folder+"2"});
                VerifyTerminal(!Ended(child),"其他工作区关闭不影响当前终端");
                CloseTaskTerminals(view,"turn1");await view.closingTerminals;
                VerifyTerminal(Ended(second.Shell.ProcessId) && Ended(child) && view.terminals.Count==0,"任务完成回收终端及子进程");
                view.ShowTerminal(true);
                await view.WaitForScreen("test>");
                var third=view.activeTerminal;
                CloseTaskTerminals(view,"turn1");
                VerifyTerminal(view.activeTerminal==third,"重复完成事件不影响重新开启的终端");
                work.Scope="demo";
                CloseTaskTerminals(view,"turn2");
                VerifyTerminal(view.activeTerminal==third && !Ended(third.Shell.ProcessId),"工单待验证时保留会话终端");
                await CloseWorkspaceTerminals(work);
                VerifyTerminal(Ended(third.Shell.ProcessId),"删除工作区前清理对应终端");
                view.ShowTerminal(true);
                await view.WaitForScreen("test>");
                var archived=view.activeTerminal;
                view.thread=Guid.NewGuid().ToString();
                work.ThreadId=Guid.NewGuid().ToString();
                await CloseArchiveTerminals(work);
                VerifyTerminal(view.activeTerminal==archived && !Ended(archived.Shell.ProcessId),"归档不关闭其他会话终端");
                work.ThreadId=view.thread;
                await CloseArchiveTerminals(work);
                VerifyTerminal(Ended(archived.Shell.ProcessId) && view.terminals.Count==0,"归档回收对应终端");
                view.ShowTerminal(true);
                await view.WaitForScreen("test>");
                var last=view.activeTerminal;
                CloseAll();await view.closingTerminals;
                VerifyTerminal(Ended(last.Shell.ProcessId),"退出软件回收终端");
            }
            finally{view.Dispose();win.Close();}
        }
    }
}
