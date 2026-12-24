using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Web.Script.Serialization;

namespace TaskCenter
{
    // 钩子进程只转发本机会话编号，无输出，不提供权限决定。
    static class PermissionBridge
    {
        static readonly SecurityIdentifier User=WindowsIdentity.GetCurrent().User;
        static readonly string Name="CodexTaskCenter."+User.Value+"."+System.Diagnostics.Process.GetCurrentProcess().SessionId;
        internal static Guid Parse(string json)
        {
            var data=new JavaScriptSerializer { MaxJsonLength=8388608 }.Deserialize<Dictionary<string,object>>(json);
            object type,id;
            Guid session;
            if(data!=null && data.TryGetValue("hook_event_name",out type) && type as string=="PermissionRequest" &&
               data.TryGetValue("session_id",out id) && Guid.TryParseExact(id as string,"D",out session)) return session;
            return Guid.Empty;
        }
        public static int Forward()
        {
            try
            {
                Guid id=Parse(Console.In.ReadToEnd());
                if(id==Guid.Empty) return 0;
                using(var pipe=new NamedPipeClientStream(".",Name,PipeDirection.Out,PipeOptions.None,TokenImpersonationLevel.Anonymous))
                {
                    pipe.Connect(120);
                    pipe.Write(id.ToByteArray(),0,16);
                }
            }
            catch(Exception) { }
            return 0;
        }
        public static void Listen(Action<string> onRequest)
        {
            var security=new PipeSecurity();
            security.SetAccessRuleProtection(true,false);
            security.AddAccessRule(new PipeAccessRule(User,PipeAccessRights.FullControl,System.Security.AccessControl.AccessControlType.Allow));
            var worker=new Thread(()=>{
                while(true)
                {
                    try
                    {
                        using(var pipe=new NamedPipeServerStream(Name,PipeDirection.In,1,PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous,512,512,security))
                        {
                            pipe.WaitForConnection();
                            var bytes=new byte[16];
                            var read=pipe.ReadAsync(bytes,0,bytes.Length);
                            if(read.Wait(1000) && read.Result==16) onRequest(new Guid(bytes).ToString("D"));
                        }
                    }
                    catch(IOException) { Thread.Sleep(200); }
                    catch(AggregateException) { }
                    catch(UnauthorizedAccessException) { return; }
                    catch(InvalidOperationException) { return; }
                }
            });
            worker.IsBackground=true;
            worker.Start();
        }
    }
}
