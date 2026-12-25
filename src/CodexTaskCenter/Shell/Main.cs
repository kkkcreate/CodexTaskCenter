using System;
using System.Threading;
using System.Windows;

[assembly: System.Reflection.AssemblyVersion("3.12.0.0")]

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
                if(!first) { wake.Set(); return 0; }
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
