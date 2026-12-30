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
        async Task<string> ReadScreen(bool lines=false)
        {
            var error=Get<Border>("TerminalBody").Child as TextBlock;
            if(error!=null)throw new Exception(error.Text);
            if(activeTerminal==null || surface==null || !surface.Ready)return "";
            var result=await surface.Control.CoreWebView2.ExecuteScriptAsync(
                "current && Array.from({length:current.term.buffer.active.length},(_,i)=>current.term.buffer.active.getLine(i).translateToString(true)).join('"+(lines?"\\n":"")+"')");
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
        async Task VerifyRunAddress(Window win,string folder,SideTab web)
        {
            var captured=new Workspace{Scope="fixture",Key="APP-123",Folder=folder,ThreadId="first"};
            var run=new RunAddresses(captured);
            VerifyTerminal(run.Matches(captured,folder,"first") && !run.Matches(captured,folder,"other") &&
                !run.Matches(new Workspace{Scope="fixture",Key="APP-124",Folder=folder},folder,"first"),
                "同目录的其他工单和线程不沿用运行地址");
            captured.Scope="other";
            VerifyTerminal(!run.Matches(captured,folder,"first"),"工单账号变化后原工作区入口失效");
            var sample=new RunAddresses(workspace);
            VerifyTerminal(!sample.Read("More info: https://sass-lang.com/d/mixed-decls") &&
                !sample.Read("[vite] proxy error http://localhost:9001/") && !sample.Read("Local: https://docs.example.invalid/") &&
                !sample.Read("Local: http://localhost:80@example.invalid/") && !sample.Read("Network: http://8.8.8.8:8080/") &&
                !sample.Read("Local: http://127.0.0.1:70000/"),"忽略文档、代理错误、非内网和无效地址");
            VerifyTerminal(sample.Read("  - Network: http://10.20.2.4:3010/") &&
                sample.Read("<i> [webpack-dev-server] Loopback: http://localhost:3010/") &&
                sample.Selected.Url.Host=="localhost" && !sample.Read("Local: http://localhost:3010/") &&
                sample.Read("Server running at https://[::1]:4173/app/") &&
                sample.Read("Listening on http://0.0.0.0:4000/") && sample.Links.Last().Url.Host=="localhost",
                "前端启动格式、去重、本机优先和通配监听地址");
            string url=web.Path;
            await web.Browser.CoreWebView2.ExecuteScriptAsync("history.replaceState(null,'','/app/#/items?id=42')");
            for(int i=0;i<40 && !web.Path.Contains("#/items");i++)await Task.Delay(50);
            VerifyTerminal(web.Path.Contains("#/items"),"回环网页已经切换到内部路由");
            var command=Path.Combine(folder,"run-test.cjs");
            File.WriteAllText(command,@"console.log('  ➜  Network: http://192.168.10.4:3010/');
console.log('  ➜  \x1b[32mLocal:\x1b[0m   \x1b[36m"+url+@"\x1b[0m');
console.log('More info: https://sass-lang.com/d/mixed-decls');
console.log('RUN-BAR-READY');
process.stdin.once('data',()=>process.exit(0));setTimeout(()=>process.exit(1),30000)");
            var host=Get<ContentControl>("TerminalRun");
            var side=new ContentControl{Visibility=Visibility.Collapsed};
            RunAddressChanged=()=>ShowWorkspaceRun(side);
            double width=win.Width;
            RunDevelopmentCommand("node ./run-test.cjs");
            var service=activeTerminal;
            try
            {
                await WaitForScreen("RUN-BAR-READY");
                for(int i=0;i<30 && service.Run!=null && service.Run.Links.Count<2;i++)await Task.Delay(100);
                VerifyTerminal(service.Run!=null && service.Run.Links.Count==2 && service.Run.Selected.Url.AbsoluteUri==url &&
                    host.Visibility==Visibility.Visible && side.Visibility==Visibility.Collapsed,"真实终端解析 ANSI 地址，固定栏默认本机且左侧不重复");
                Action<Button> click=b=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Func<Border> bar=()=>(Border)host.Content;
                Func<string,Button> tool=key=>(Button)bar().FindName(key);
                Func<int,Button> option=index=>(Button)((Border)((StackPanel)bar().FindName("Choices")).Children[index]).FindName("Pick");
                win.Width=372;await Task.Delay(320);win.UpdateLayout();
                Check.CaptureElement(bar(),"RunServiceBar");
                click(tool("More"));await Task.Delay(150);
                var menu=(Border)bar().FindName("Menu");
                VerifyTerminal(menu.ActualWidth>240 && menu.ActualWidth<bar().ActualWidth && tool("External").ActualWidth>=26,
                    "窄屏下运行地址菜单和操作均保留");
                Check.CaptureElement(menu,"RunServiceOptions");
                click(option(1));
                VerifyTerminal(service.Run.Selected.Url.Host=="192.168.10.4","菜单切换到局域网地址");
                win.UpdateLayout();click(tool("More"));click(option(0));
                win.UpdateLayout();click(tool("More"));click(tool("Locate"));await Task.Delay(240);
                var located=await surface.Control.CoreWebView2.ExecuteScriptAsync("current.term.getSelection()");
                VerifyTerminal(located.Contains("Local"),"定位并选中启动日志");
                int count=sideTabs.Count;
                click(tool("Open"));
                VerifyTerminal(selectedTab==web && side.Visibility==Visibility.Visible && host.Visibility==Visibility.Collapsed,
                    "主链接复用原网页，切换到左侧工作区入口");
                click((Button)((Border)side.Content).FindName("Open"));
                VerifyTerminal(selectedTab==web && web.Path.Contains("#/items?id=42") && sideTabs.Count==count,
                    "工作区重复打开保留同服务的路由和网页位置");
                SelectTerminal(service);await Task.Delay(150);await TypeLine("");
                for(int i=0;i<50 && service.Run!=null;i++)await Task.Delay(100);
                HideSide();
                VerifyTerminal(service.Run==null && host.Visibility==Visibility.Collapsed && side.Visibility==Visibility.Collapsed,
                    "预设命令退出后两个入口同步清除，保留交互终端");
            }
            finally
            {
                RunAddressChanged=null;win.Width=width;
                CloseTerminal(service);
                SelectPage(web);
            }
            if(service.Shell!=null)await service.Shell.Completion;
        }
        internal static async Task VerifyTerminals()
        {
            var folder=Path.Combine(Path.GetTempPath(),"TaskCenter-"+Guid.NewGuid().ToString("N").Substring(0,6),"模拟工作区 test");
            Directory.CreateDirectory(folder);
            var work=new Workspace{Folder=folder,Key="APP-123"};
            var view=new ChatView(work:work);
            var win=new Window{Content=view.Root,Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false,
                WindowStyle=WindowStyle.None,AllowsTransparency=true,Width=900,Height=740};
            // 离屏终端仅接收测试代码发送的输入，避免与桌面上正在使用的编辑器抢焦点。
            win.PreviewGotKeyboardFocus+=(s,e)=>e.Handled=true;
            try
            {
                win.Show();view.RunDevelopmentCommand("Write-Output ('AUTO-' + 'READY')");
                await view.WaitForScreen("AUTO-READY");
                VerifyTerminal(view.activeTerminal.Prepared==null,"新终端就绪后执行预设命令并清除待执行项");
                await view.WaitForScreen("test>");
                var first=view.activeTerminal;
                view.fileWide=true;view.LayoutFiles();
                await view.surface.Control.CoreWebView2.ExecuteScriptAsync("current.term.input('Get-Location',true)");
                await Task.Delay(480);
                var captures=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots");
                Directory.CreateDirectory(captures);
                using(var stream=File.Create(Path.Combine(captures,"PowerShell.png")))
                    await view.surface.Control.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,stream);
                var ink=await view.surface.Control.CoreWebView2.ExecuteScriptAsync("(()=>{const b=current.term.buffer.active;return b.getLine(b.baseY+b.cursorY).getCell(b.cursorX-5).getFgColorMode()})()");
                var screen=await view.ReadScreen();
                VerifyTerminal(screen.Contains("PS "+folder+"> Get-Location"),"拉宽终端后输入不覆盖长路径提示符");
                VerifyTerminal(ink!="0" && ink!="null","PowerShell 输入命令使用独立前景色");
                await view.TypeLine("");await view.WaitForScreen("----");
                await view.TypeLine("function Show-SampleProgress {1..28|ForEach-Object {Write-Progress -Activity ('已删除 '+ '64742/449811 的文件') -Status '461.7 MB/3.330 GB (8.4 MB/秒)' -PercentComplete $_;Start-Sleep -Milliseconds 90};Write-Progress -Activity '结束' -Completed;Write-Host ('DONE-'+42)};Clear-Host;Write-Host $versionLabel");
                for(int i=0;i<120;i++){await Task.Delay(60);var state=await view.ReadScreen();if(!state.Contains("----") && state.TrimEnd().EndsWith("test>"))break;}
                await view.surface.Control.CoreWebView2.ExecuteScriptAsync(
                    "window.progressSamples=[];current.term.parser.registerOscHandler(9,d=>{if(d.startsWith('4;1;'))progressSamples.push(Number(d.split(';')[2]));return false})");
                await view.TypeLine("Show-SampleProgress");
                await view.WaitForScreen("已删除 64742/449811");await Task.Delay(250);
                using(var stream=File.Create(Path.Combine(captures,"TerminalProgress.png")))
                    await view.surface.Control.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,stream);
                win.Width=788;await Task.Delay(50);win.Width=560;await Task.Delay(450);
                using(var stream=File.Create(Path.Combine(captures,"TerminalNarrow.png")))
                    await view.surface.Control.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,stream);
                var narrow=await view.ReadScreen(true);
                if(first.Version.Text.StartsWith("PowerShell 7."))
                    VerifyTerminal(narrow.Split('\n').Count(line=>line.StartsWith("已删除 64742/449811 的文件") && line.Contains("461.7 MB/3.330 GB"))==1,
                        "连续缩放后 PowerShell 进度仍单行左对齐");
                await view.WaitForScreen("DONE-42");
                await Task.Delay(200);
                VerifyTerminal(!(await view.ReadScreen(true)).Contains("已删除 64742/449811"),"进度结束后清空旧显示");
                var progress=await view.surface.Control.CoreWebView2.ExecuteScriptAsync(
                    "(!progressSamples.length || Math.max(...progressSamples)>=24) && !current.progress && !current.deferred");
                VerifyTerminal(progress=="true","持续接收后半段进度，完成后恢复终端尺寸同步");
                win.Width=900;await Task.Delay(320);
                await view.TypeLine("$tcValue='中文';Write-Output ('FIRST-'+$tcValue);Set-Location ..");
                await view.WaitForScreen("FIRST-中文");
                VerifyTerminal(first.Shell!=null,"中文路径启动与输入、非 Git 目录、持久交互");
                string demo=Path.Combine(folder,"output.cjs");
                File.WriteAllText(demo,@"const {styleText}=require('node:util');
console.log('tty='+process.stdout.isTTY+' TERM='+process.env.TERM+' NO_COLOR='+process.env.NO_COLOR+' COLORTERM='+process.env.COLORTERM);
console.log(styleText(['green','bold'],'VITE 5.4.19')+'  '+styleText('gray','ready in')+'  1685 ms');
console.log('  ➜  Local:   '+styleText(['blue','underline'],'http://localhost:8062/'));
console.error(styleText('red','[vite] ws proxy socket error'));
console.log('\x1b[38;2;22;117;194mRGB-test\x1b[0m reset-test');
process.stdout.write('\n> sample-vue-app-client@0.0.0 dev D:\\code\\CodexWorktrees\\DEMOBOARD-101-0123456789\n> vite --open --host\n\n');
let i=0;const t=setInterval(()=>{process.stdout.write('\r\x1b[2KInstalling '+(++i));if(i===12){clearInterval(t);process.stdout.write('\nVITE-READY\n')}},15)");
                await view.TypeLine("node '模拟工作区 test/output.cjs'");
                await view.WaitForScreen("VITE-READY");
                var rendered=await view.ReadScreen(true);
                Console.WriteLine(rendered.Split('\n').FirstOrDefault(l=>l.Contains("tty=")));
                var style=await view.surface.Control.CoreWebView2.ExecuteScriptAsync(@"(()=>{
                    const b=current.term.buffer.active;
                    function cell(text){
                        for(let i=b.length-1;i>=0;i--){
                            const line=b.getLine(i),pos=line.translateToString(true).indexOf(text);
                            if(pos>=0)return line.getCell(pos)
                        }
                    }
                    const v=cell('VITE 5'),u=cell('http://localhost'),err=cell('[vite] ws'),rgb=cell('RGB-test'),plain=cell('reset-test');
                    return !!(v&&u&&err&&rgb&&plain&&v.isBold()&&!v.isFgDefault()&&u.isUnderline()&&!u.isFgDefault()&&
                        !err.isFgDefault()&&err.getFgColor()!==v.getFgColor()&&rgb.isFgRGB()&&rgb.getFgColor()===0x1675c2&&plain.isFgDefault())
                })()");
                using(var stream=File.Create(Path.Combine(captures,"TerminalNodeStyles.png")))
                    await view.surface.Control.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,stream);
                VerifyTerminal(style=="true" && rendered.Contains("tty=true TERM=xterm-256color"),"Node.js 自动着色、加粗、链接下划线、错误色、真彩色与重置");
                Console.WriteLine(first.Version.Text+" "+first.Location.Text);
                if(!rendered.Contains("\n> vite --open --host\n"))Console.WriteLine(rendered.Trim());
                VerifyTerminal(rendered.Contains("\n> vite --open --host\n") && rendered.Contains("\nVITE-READY") && Regex.Matches(rendered,"vite --open").Count==1,"多行脚本换行与覆盖式进度输出");
                VerifyTerminal(first.Version.Text.StartsWith("PowerShell ") && first.Location.Text=="PS "+Directory.GetParent(folder).FullName+">" && first.Page.Header.ToolTip is ToolTip,"启动版本、非活动终端悬浮卡片和切换后的路径");
                view.Btn("AddTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                VerifyTerminal(view.selectedTab.Kind==PageType.Start && view.terminals.Count==1,"新标签页不自动启动终端");
                view.Btn("NewTerminal").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await view.WaitForScreen("test>");
                var second=view.activeTerminal;
                await view.TypeLine("if(!$tcValue){Write-Output ('SECOND'+'-OK')}");
                await view.WaitForScreen("SECOND-OK");
                var card=(ToolTip)first.Page.Header.ToolTip;
                card.PlacementTarget=first.Page.Header;card.IsOpen=true;
                await Task.Delay(210);
                Check.CaptureElement(card,"TerminalCard");card.IsOpen=false;
                Check.CaptureElement(view.Get<Border>("TabBar"),"TerminalTabs");
                VerifyTerminal(view.terminals.Count==2 && first.Shell.ProcessId!=second.Shell.ProcessId,"独立终端变量与目录");
                view.NewTerminal();
                await view.WaitForScreen("test>");
                var extraTab=view.activeTerminal;
                VerifyTerminal(extraTab.Page.Title.Text=="PowerShell 3","三个终端连续编号");
                view.CloseTab(extraTab.Page);
                await extraTab.Shell.Completion;
                VerifyTerminal(Ended(extraTab.Shell.ProcessId) && second.Page.Title.Text=="PowerShell 2","关闭终端后核实进程退出");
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
                    await view.VerifyRunAddress(win,folder,web);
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
                VerifyTerminal(second.Page.Title.Text=="PowerShell","仅余一个终端时隐藏序号并保留进程");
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
