using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace TaskCenter
{
    static class ConfigFile
    {
        const string ProgId="CodexTaskCenter.Config.1";
        static readonly SecurityIdentifier User=WindowsIdentity.GetCurrent().User;
        static readonly string Pipe="CodexTaskCenter.Config."+User.Value+"."+Process.GetCurrentProcess().SessionId;
        internal static bool Accepts(string path)
        {
            return !String.IsNullOrEmpty(path) && path.Length<=4096 && System.Text.RegularExpressions.Regex.IsMatch(path,@"\A[A-Za-z]:[\\/][^:\r\n]*\.ctconfig\z",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
        internal static void Register(RegistryKey classes,string exe)
        {
            // 只声明可打开本软件的配置文件，保留系统已有默认应用。
            string command="\""+exe+"\" \"%1\"";
            using(var key=classes.CreateSubKey(ProgId))
            {
                key.SetValue("","任务中心配置");
                using(var icon=key.CreateSubKey("DefaultIcon"))icon.SetValue("","\""+exe+"\",0");
                using(var open=key.CreateSubKey(@"shell\open\command"))open.SetValue("",command);
            }
            using(var types=classes.CreateSubKey(@".ctconfig\OpenWithProgids"))types.SetValue(ProgId,"");
            using(var app=classes.CreateSubKey(@"Applications\"+Path.GetFileName(exe)))
            {
                app.SetValue("FriendlyAppName","Codex 任务中心");
                using(var types=app.CreateSubKey("SupportedTypes"))types.SetValue(".ctconfig","");
                using(var open=app.CreateSubKey(@"shell\open\command"))open.SetValue("",command);
            }
        }
        internal static void Start(Action<string> open)
        {
            try
            {
                using(var classes=Registry.CurrentUser.CreateSubKey(@"Software\Classes"))
                    Register(classes,System.Reflection.Assembly.GetExecutingAssembly().Location);
            }
            catch(Exception ex){Trace.WriteLine(ex.Message);}
            var security=new PipeSecurity();
            security.SetAccessRuleProtection(true,false);
            security.AddAccessRule(new PipeAccessRule(User,PipeAccessRights.FullControl,System.Security.AccessControl.AccessControlType.Allow));
            var worker=new Thread(()=>{
                while(true)
                {
                    try{
                        using(var pipe=new NamedPipeServerStream(Pipe,PipeDirection.In,1,PipeTransmissionMode.Message,PipeOptions.Asynchronous,16384,0,security))
                        {
                            pipe.WaitForConnection();
                            var bytes=new byte[16384];var read=pipe.ReadAsync(bytes,0,bytes.Length);
                            if(read.Wait(1500) && pipe.IsMessageComplete)
                            {
                                var path=Encoding.UTF8.GetString(bytes,0,read.Result);
                                if(Accepts(path))open(path);
                            }
                        }
                    }catch(UnauthorizedAccessException){return;}
                    catch(Exception){Thread.Sleep(250);}
                }
            });
            worker.IsBackground=true;worker.Start();
        }
        internal static void Forward(string path)
        {
            using(var pipe=new NamedPipeClientStream(".",Pipe,PipeDirection.Out,PipeOptions.None,TokenImpersonationLevel.Anonymous))
            {
                pipe.Connect(4000);
                var bytes=Encoding.UTF8.GetBytes(path);
                pipe.Write(bytes,0,bytes.Length);
            }
        }
    }
}
