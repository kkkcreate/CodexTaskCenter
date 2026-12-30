using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    // 代理将本机控制套接字转发到标准输入输出。只连接现有服务，不启动或重启守护进程。
    sealed class SharedServer : IDisposable
    {
        internal sealed class RpcException : IOException
        {
            internal readonly int Code;
            internal RpcException(Map error):base(Conversation.Str(error,"message"))
            {
                int.TryParse(Conversation.Str(error,"code"),out Code);
                Data["code"]=Code;
            }
        }
        sealed class Channel : Stream
        {
            readonly Stream read,write;
            public Channel(Process p){read=p.StandardOutput.BaseStream;write=p.StandardInput.BaseStream;}
            public override bool CanRead{get{return true;}}
            public override bool CanWrite{get{return true;}}
            public override bool CanSeek{get{return false;}}
            public override long Length{get{throw new NotSupportedException();}}
            public override long Position{get{throw new NotSupportedException();}set{throw new NotSupportedException();}}
            public override long Seek(long n,SeekOrigin from){throw new NotSupportedException();}
            public override void SetLength(long n){throw new NotSupportedException();}
            public override void Flush(){write.Flush();}
            public override int Read(byte[] b,int offset,int count){return read.Read(b,offset,count);}
            // 同一时刻允许等待服务事件并发送审批答复。
            public override System.Threading.Tasks.Task<int> ReadAsync(byte[] b,int offset,int count,CancellationToken token){return read.ReadAsync(b,offset,count,token);}
            public override System.Threading.Tasks.Task WriteAsync(byte[] b,int offset,int count,CancellationToken token){return write.WriteAsync(b,offset,count,token);}
            public override void Write(byte[] b,int offset,int count){write.Write(b,offset,count);write.Flush();}
        }
        readonly Process process;
        readonly Timer timeout;
        readonly WebSocket socket;
        internal bool Standalone {get{return socket==null;}}
        readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=16777216};
        int sequence;
        public SharedServer(bool persistent=false):this(persistent,false){}
        internal SharedServer(bool persistent,bool standalone,bool experimental=false,ApiProfile profile=null)
        {
            var info=new ProcessStartInfo(Conversation.Executable(),standalone?"app-server --listen stdio://":"app-server proxy"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8
            };
            if(profile!=null)profile.Configure(info);
            process=Process.Start(info);
            timeout=new Timer(o=>{try{if(!process.HasExited)process.Kill();}catch(Exception){}},null,9000,Timeout.Infinite);
            try
            {
                process.BeginErrorReadLine();
                if(!standalone)socket=Connect(new Channel(process));
                var clientInfo=new{name="codex_task_center",title="Codex Task Center",version="3.27.0"};
                // 仅账号管理连接需要实验性的多账号协议，聊天和其他操作沿用原有能力。
                if(experimental)Call("initialize",new{clientInfo,capabilities=new{experimentalApi=true}});
                else Call("initialize",new{clientInfo});
                Send(new{method="initialized",@params=new{}});
                if(persistent)timeout.Change(Timeout.Infinite,Timeout.Infinite);
            }
            catch{Dispose();throw;}
        }
        static WebSocket Connect(Channel pipe)
        {
            var nonce=new byte[16];
            using(var rng=RandomNumberGenerator.Create())rng.GetBytes(nonce);
            string key=Convert.ToBase64String(nonce);
            var bytes=Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: localhost\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: "+key+"\r\nSec-WebSocket-Version: 13\r\n\r\n");
            pipe.Write(bytes,0,bytes.Length);
            var header=new StringBuilder();
            while(header.Length<8192)
            {
                int value=pipe.ReadByte();
                if(value<0)throw new IOException("共享服务未运行。");
                header.Append((char)value);
                if(value==10 && header.ToString().EndsWith("\r\n\r\n"))break;
            }
            string expected;
            using(var sha=SHA1.Create())expected=Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key+"258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            if(!header.ToString().StartsWith("HTTP/1.1 101 ") || !header.ToString().Split('\n').Any(x=>x.StartsWith("Sec-WebSocket-Accept:",StringComparison.OrdinalIgnoreCase) && x.Substring(21).Trim()==expected))
                throw new IOException("无法验证本地共享会话连接。");
            return WebSocket.CreateClientWebSocket(pipe,null,8192,8192,TimeSpan.Zero,false,WebSocket.CreateClientBuffer(8192,8192));
        }
        internal void Send(object message)
        {
            var bytes=Encoding.UTF8.GetBytes(json.Serialize(message));
            if(socket==null)
            {
                var input=process.StandardInput.BaseStream;
                input.Write(bytes,0,bytes.Length);input.WriteByte(10);input.Flush();return;
            }
            socket.SendAsync(new ArraySegment<byte>(bytes),WebSocketMessageType.Text,true,CancellationToken.None).GetAwaiter().GetResult();
        }
        internal void SetTimeout(int milliseconds){timeout.Change(milliseconds,Timeout.Infinite);}
        internal Map Call(string method,object parameters,Action<Map> notification=null)
        {
            int id=++sequence;
            Send(new{id=id,method=method,@params=parameters});
            while(true)
            {
                var msg=Receive();
                if(msg.ContainsKey("method"))
                {
                    if(notification!=null && !msg.ContainsKey("id"))notification(msg);
                    continue;
                }
                if(Conversation.Str(msg,"id")!=id.ToString())continue;
                if(msg.ContainsKey("error"))throw new RpcException(Conversation.Obj(msg,"error"));
                return Conversation.Obj(msg,"result");
            }
        }
        readonly byte[] receiveBytes=new byte[16384];
        readonly JavaScriptSerializer decoder=new JavaScriptSerializer{MaxJsonLength=16777216};
        internal Map Receive()
        {
            if(socket!=null)return ReceiveAsync().GetAwaiter().GetResult();
            string line=process.StandardOutput.ReadLine();
            if(line==null)throw new IOException("本机 Codex 模型服务未响应。");
            return decoder.Deserialize<Map>(line);
        }
        internal async Task<Map> ReceiveAsync()
        {
            if(socket==null)
            {
                string line=await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                if(line==null)throw new IOException("本机 Codex 服务已断开。");
                return decoder.Deserialize<Map>(line);
            }
            var bytes=receiveBytes;
            using(var buffer=new MemoryStream())
            {
                WebSocketReceiveResult part;
                do
                {
                    part=await socket.ReceiveAsync(new ArraySegment<byte>(bytes),CancellationToken.None).ConfigureAwait(false);
                    if(part.MessageType!=WebSocketMessageType.Text || buffer.Length+part.Count>16777216)throw new IOException("本机会话返回异常。");
                    buffer.Write(bytes,0,part.Count);
                }while(!part.EndOfMessage);
                return decoder.Deserialize<Map>(Encoding.UTF8.GetString(buffer.GetBuffer(),0,(int)buffer.Length));
            }
        }
        public static IEnumerable<Map> Rows(Map m,string name)
        {
            object a;
            return m!=null && m.TryGetValue(name,out a)?(a as System.Collections.IEnumerable??new object[0]).OfType<Map>():Enumerable.Empty<Map>();
        }
#if TEST
        internal static void ProbeSandbox()
        {
            using(var api=new SharedServer())
            {
                var wait=System.Threading.Tasks.Task.Run(()=>api.Receive());
                System.Threading.Thread.Sleep(100);
                api.Send(new{id=2,method="command/exec",@params=new{command=new[]{Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),"-NoLogo","-NoProfile","-Command","Get-Location"},cwd=Directory.GetCurrentDirectory(),sandboxPolicy=new{type="readOnly",networkAccess=false},timeoutMs=5500}});
                var response=wait.GetAwaiter().GetResult();
                while(Conversation.Str(response,"id")!="2")response=api.Receive();
                if(response.ContainsKey("error"))throw new IOException(Conversation.Str(Conversation.Obj(response,"error"),"message"));
                var result=Conversation.Obj(response,"result");
                Console.WriteLine("共享服务沙箱退出码 "+Conversation.Str(result,"exitCode")+" "+Conversation.Str(result,"stdout")+" "+Conversation.Str(result,"stderr"));
            }
        }
#endif
        public static List<Map> Models()
        {
            // 共享代理不可用时，使用同一本机程序的标准接口，只读取模型，不创建会话。
            try{return ReadModels(false);}
            catch(Exception){return ReadModels(true);}
        }
        static List<Map> ReadModels(bool standalone)
        {
            using(var api=new SharedServer(false,standalone))
            {
                var result=new List<Map>();
                var pages=new HashSet<string>();
                string cursor=null;
                do
                {
                    var page=api.Call("model/list",new{limit=100,cursor=cursor});
                    result.AddRange(Rows(page,"data").Where(m=>Conversation.Str(m,"hidden")!="True"));
                    cursor=Conversation.Str(page,"nextCursor");
                }while(cursor!="" && pages.Add(cursor));
                if(result.Count==0)throw new IOException("本机 Codex 未返回可用模型。");
                return result;
            }
        }
        Map Status(string thread)
        {
            var t=Conversation.Obj(Call("thread/read",new{threadId=thread,includeTurns=false}),"thread");
            if(Conversation.Str(t,"id")!=thread)throw new IOException("会话不匹配。");
            return Conversation.Obj(t,"status");
        }
        internal static string ForkId(string parent,Map result)
        {
            Guid id;
            if(!Guid.TryParse(Conversation.Str(Conversation.Obj(result,"thread"),"id"),out id) || id==Guid.Empty || id==Guid.Parse(parent))
                throw new IOException("未收到独立的聊天分支编号。");
            return id.ToString("D");
        }
        internal static string Fork(string parent,string folder)
        {
            // 只有连接阶段可以改用独立服务。请求发出后不能自动再建一个分支。
            SharedServer api;
            try{api=new SharedServer();}
            catch(IOException){api=new SharedServer(false,true);}
            using(api)
            {
                var args=Conversation.Options(folder,false,0);
                args["threadId"]=Guid.Parse(parent).ToString("D");
                args["excludeTurns"]=true;
                string id=ForkId(parent,api.Call("thread/fork",args));
                Store.Remember(id);
                return id;
            }
        }
        public static string Inspect(string thread)
        {
            using(var api=new SharedServer())
            {
                var status=api.Status(thread);
                if(Conversation.Str(status,"type")!="active")return Conversation.Str(status,"type");
                object flags;
                if(status.TryGetValue("activeFlags",out flags) && (flags as System.Collections.IEnumerable??new object[0]).OfType<string>().Contains("waitingOnApproval"))return "waitingOnApproval";
                return "active";
            }
        }
        public static void Interrupt(string thread,string turn)
        {
            using(var api=new SharedServer())api.Call("turn/interrupt",new{threadId=thread,turnId=turn});
        }
        public static void Steer(string thread,string turn,object[] input)
        {
            using(var api=new SharedServer())
            {
                if(Conversation.Str(api.Status(thread),"type")!="active")throw new IOException("共享服务未接入该轮，未发送。");
                var response=api.Call("turn/steer",new{threadId=thread,expectedTurnId=turn,input=input,clientUserMessageId=Guid.NewGuid().ToString("D")});
                if(Conversation.Str(response,"turnId")!=turn)throw new IOException("未收到对应轮次的回执，请核实后再发送。");
            }
        }
        public void Dispose()
        {
            timeout.Dispose();
            try{process.StandardInput.Close();if(!process.HasExited)process.Kill();}catch(Exception){}
            if(socket!=null)socket.Dispose();
            process.Dispose();
        }
    }
}
