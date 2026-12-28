using System;
using System.Threading;
using System.Windows;

[assembly: System.Reflection.AssemblyVersion("3.18.1.0")]
[assembly: System.Reflection.AssemblyTitle("Codex 任务中心")]

namespace TaskCenter
{
    static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if(args.Length==1 && args[0]=="--permission") return PermissionBridge.Forward();
            EmbeddedLibraries.Register();
            bool first;
            using(var wake=new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CodexTaskCenter.Show.v1",out first))
            {
                string path=args.Length==1 && ConfigFile.Accepts(args[0])?args[0]:null;
                if(!first)
                {
                    wake.Set();
                    if(path!=null)try{ConfigFile.Forward(path);}catch(Exception){MessageBox.Show("请在任务中心的 Jira 设置中手动导入配置。","打开配置文件");}
                    return 0;
                }
                try
                {
                    var app=new Application();
                    SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(app.Dispatcher));
                    System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.SystemDefault;
                    Store.InitializeCutoff();
                    var panel=new Panel();
                    app.MainWindow=panel.Window;
                    app.ShutdownMode=ShutdownMode.OnMainWindowClose;
                    var registration=ThreadPool.RegisterWaitForSingleObject(wake,(s,t)=>app.Dispatcher.BeginInvoke(new Action(panel.Reveal)),null,-1,false);
                    try
                    {
                        panel.Start();
                        Action<string> import=file=>app.Dispatcher.BeginInvoke(new Action(()=>{
                            panel.Expand();
                            if(panel.Board!=null)panel.Board.ImportSettings(file);
                        }));
                        ConfigFile.Start(import);
                        if(path!=null)import(path);
                        return app.Run();
                    }
                    finally { registration.Unregister(null); }
                }
                catch(Exception ex)
                {
                    MessageBox.Show(ex.GetBaseException().Message,"Codex 任务中心启动失败");
                    return 1;
                }
            }
        }
    }
}
