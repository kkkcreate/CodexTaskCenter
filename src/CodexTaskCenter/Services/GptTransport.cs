using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    // 登录状态、授权回调和凭据都由本机 Codex 管理。所有请求由调用方在后台执行。
    internal static class GptTransport
    {
        static string Field(Map row,string key){return Conversation.Str(row,key);}
        static bool Flag(Map row,string key){return String.Equals(Field(row,key),"true",StringComparison.OrdinalIgnoreCase);}

        internal static bool IsUnsupported(Exception ex)
        {
            return ex is NotSupportedException || ex!=null && (Equals(ex.Data["code"],-32601) || Equals(ex.Data["unsupported"],true));
        }
        static IOException RpcFailure(SharedServer.RpcException ex)
        {
            // 服务原文可能包含授权地址、账号或请求参数，只向上层传递错误码和本地说明。
            string text=ex.Message.ToLowerInvariant();
            bool unsupported=ex.Code==-32601 || text.Contains("method not found") || text.Contains("unknown method") ||
                text.Contains("unknown variant") || text.Contains("not supported") || text.Contains("unsupported") || text.Contains("experimentalapi");
            bool expired=!unsupported && ex.Code!=-32602 && (ex.Code==401 || GptController.Expired(text) ||
                text.Contains("not logged in") || text.Contains("not authenticated") || text.Contains("browser login required"));
            string reason=unsupported?"当前 Codex 版本或账号不支持此操作。":
                ex.Code==-32602?"本机 Codex 未接受账号操作参数，请刷新后重试。":
                expired?"登录状态已失效，请重新登录。":"Codex 未能完成账号操作，请刷新账号状态。";
            IOException error=expired?new InvalidLoginException(reason):new IOException(reason+"（错误码 "+ex.Code+"）");
            error.Data["code"]=ex.Code;
            error.Data["unsupported"]=unsupported;
            return error;
        }
        static SharedServer Open(ApiProfile profile=null)
        {
            try
            {
                if(profile!=null)return new SharedServer(true,true,true,profile);
                // 只有代理握手失败才能回退。服务已返回协议错误或请求已发出后，不换连接重试。
                try{return new SharedServer(true,false,true);}
                catch(SharedServer.RpcException){throw;}
                catch(IOException){}
                catch(WebSocketException){}
                return new SharedServer(true,true,true);
            }
            catch(SharedServer.RpcException ex){throw RpcFailure(ex);}
            catch(FileNotFoundException){throw new IOException("未找到本机 Codex，请检查客户端安装。");}
            catch(Exception){throw new IOException("无法连接本机 Codex 账号服务，请检查客户端是否可用。");}
        }
        static Map Request(SharedServer api,string method,object args,Action<Map> notification=null)
        {
            try
            {
                api.SetTimeout(30000);
                var result=api.Call(method,args,notification);
                if(result==null)throw new IOException();
                return result;
            }
            catch(SharedServer.RpcException ex){throw RpcFailure(ex);}
            catch(Exception){throw new IOException("未收到 Codex 的有效回执。请先刷新账号状态，核实操作结果。");}
        }
        internal static Map Call(string method,object args)
        {
            return Read(call=>call(method,args));
        }
        internal static T Read<T>(Func<Func<string,object,Map>,T> load,ApiProfile profile=null)
        {
            // 一次刷新始终在同一连接上读取，避免把不同账号的资料和额度合并显示。
            using(var api=Open(profile))return load((method,args)=>{
                if(method!="account/read" && method!="accountSession/list" && method!="account/rateLimits/read" && method!="account/usage/read")
                    throw new ArgumentException("仅支持读取账号、登录列表、限额和用量。");
                return Request(api,method,args??new{});
            });
        }
        static Map Sessions(SharedServer api)
        {
            return Request(api,"accountSession/list",new{refreshWorkspaceMetadata=false});
        }
        static IOException Changed(){return new IOException("无法确认当前登录的账号或工作区，未执行操作。请刷新后重试。");}
        static Map ActiveSession(Map list,string sessionId)
        {
            var active=Field(list,"activeSessionId");
            if(active!="" && active!=sessionId)return null;
            return SharedServer.Rows(list,"sessions").FirstOrDefault(r=>Field(r,"sessionId")==sessionId && Flag(r,"isActive"));
        }
        static void CheckOwner(SharedServer api,string sessionId,string accountId,string userId)
        {
            // 团队工作区可以由多人共用，独立服务不能只凭工作区编号识别当前用户。
            bool session=!String.IsNullOrWhiteSpace(sessionId),user=!String.IsNullOrWhiteSpace(userId);
            bool workspace=!String.IsNullOrWhiteSpace(accountId);
            if(!session && !user && (api.Standalone || !workspace))throw Changed();
            var row=session?ActiveSession(Sessions(api),sessionId):null;
            if(session && row==null)throw Changed();
            string owner=Field(row,"userId"),selected=Field(row,"selectedWorkspaceAccountId");
            if(user && owner!="" && owner!=userId || workspace && selected!="" && selected!=accountId)throw Changed();
            if(user && owner=="" || workspace && selected=="")
            {
                var account=Request(api,"account/read",new{refreshToken=false});
                if(Field(Conversation.Obj(account,"account"),"type")!="chatgpt")throw Changed();
                if(Field(account,"userId")!="")owner=Field(account,"userId");
                string routed=Field(Conversation.Obj(account,"workspaceRouting"),"chatgptAccountId");
                if(routed!="")selected=routed;
            }
            if(user && owner!=userId)throw Changed();
            if(workspace && selected=="")
                selected=Field(Request(api,"account/rateLimits/read",new{excludeResetCreditDetails=true}),"accountId");
            if(workspace && selected!=accountId)throw Changed();
        }
        internal static Map Consume(string sessionId,string accountId,string creditId,string idempotencyKey,string userId=null,ApiProfile profile=null)
        {
            if(String.IsNullOrWhiteSpace(idempotencyKey))throw new ArgumentException("重置请求缺少操作编号。");
            var args=new Map{{"idempotencyKey",idempotencyKey}};
            if(!String.IsNullOrWhiteSpace(creditId))args["creditId"]=creditId;
            using(var api=Open(profile))
            {
                CheckOwner(api,sessionId,accountId,userId);
                return Request(api,"account/rateLimitResetCredit/consume",args);
            }
        }
        internal static void KeyLogin(string key,Func<string,object,Map> call)
        {
            if(String.IsNullOrWhiteSpace(key) || key.Any(c=>Char.IsWhiteSpace(c) || Char.IsControl(c)))
                throw new IOException("请填写完整的 API Key，密钥中不能包含空白字符。");
            var result=call("account/login/start",new{type="apiKey",apiKey=key});
            if(!GptIdentity.KeyType(Field(result,"type")))throw new IOException("Codex 没有确认 API Key 登录，请刷新核对。");
        }
        internal static void LoginWithKey(string key)
        {
            using(var api=Open())KeyLogin(key,(method,args)=>Request(api,method,args));
        }
        internal static void EndLogin(GptIdentity user,Func<string,object,Map> call,Action checkOwner)
        {
            if(user.ChatGpt)checkOwner();
            else
            {
                // API Key 没有 ChatGPT 会话编号。先核对登录方式，避免退出刚在外部切换的账号。
                var before=call("account/read",new{refreshToken=false});
                if(!user.ApiKey || !GptIdentity.KeyType(Field(Conversation.Obj(before,"account"),"type")))throw Changed();
            }
            call("account/logout",null);
            var after=call("account/read",new{refreshToken=false});
            if(after==null || !after.ContainsKey("account") || after["account"]!=null)
                throw new IOException("本机 Codex 仍有登录账号，请核对当前状态。");
        }
        internal static void Logout(GptIdentity user)
        {
            using(var api=Open())EndLogin(user,(method,args)=>Request(api,method,args),
                ()=>CheckOwner(api,user.SessionId,user.WorkspaceId,user.UserId));
        }
        internal static void UseBackup(GptIdentity previous,GptIdentity target)
        {
            using(var api=Open())
            {
                var current=Request(api,"account/read",new{refreshToken=false});
                if(Field(Conversation.Obj(current,"account"),"type")!="chatgpt")throw Changed();
                CheckOwner(api,previous.SessionId,previous.WorkspaceId,previous.UserId);
                var list=Sessions(api);
                var other=SharedServer.Rows(list,"sessions").FirstOrDefault(s=>Field(s,"sessionId")==target.SessionId && !Flag(s,"isActive"));
                if(!Flag(list,"supportsChatgptAccountSwitching") || other==null || !SharedServer.Rows(other,"workspaces").Any(w=>
                    Field(w,"accountId")==target.WorkspaceId && !Flag(w,"isDeactivated")))throw Changed();
                // 自动切换仅使用已有授权，不能在后台弹出网页登录或获取新的凭据。
                var result=Request(api,"accountSession/switch",new{sessionId=target.SessionId,accountId=target.WorkspaceId,allowBrowserLogin=false});
                if(Field(ActiveSession(result,target.SessionId),"selectedWorkspaceAccountId")!=target.WorkspaceId)
                    throw new IOException("备用账号需要重新授权或无法使用，请在账号设置中核对。");
            }
        }
        internal static void Login(Action<string> openUrl,CancellationToken cancel,ApiProfile profile=null)
        {
            Authorize("account/login/start",new{type="chatgpt"},openUrl,cancel,profile:profile);
        }
        internal static void Add(bool switchToAddedAccount,Action<string> openUrl,CancellationToken cancel)
        {
            Authorize("accountSession/add",new{switchToAddedAccount},openUrl,cancel);
        }
        internal static void Switch(string sessionId,string accountId,Action<string> openUrl,CancellationToken cancel)
        {
            if(String.IsNullOrWhiteSpace(sessionId) || String.IsNullOrWhiteSpace(accountId))throw Changed();
            try{Authorize("accountSession/switch",new{sessionId,accountId,allowBrowserLogin=false},null,cancel,sessionId,accountId);}
            catch(InvalidLoginException)
            {
                cancel.ThrowIfCancellationRequested();
                Authorize("accountSession/switch",new{sessionId,accountId,allowBrowserLogin=true},openUrl,cancel,sessionId,accountId);
            }
        }
        static void Authorize(string method,object args,Action<string> openUrl,CancellationToken cancel,string sessionId=null,string accountId=null,ApiProfile profile=null)
        {
            cancel.ThrowIfCancellationRequested();
            using(var api=Open(profile))
            {
                if(sessionId!=null)
                {
                    var list=Sessions(api);
                    var target=SharedServer.Rows(list,"sessions").FirstOrDefault(r=>Field(r,"sessionId")==sessionId);
                    var workspace=SharedServer.Rows(target,"workspaces").FirstOrDefault(w=>Field(w,"accountId")==accountId);
                    if(target==null || (workspace==null?Field(target,"selectedWorkspaceAccountId")!=accountId:Flag(workspace,"isDeactivated")))
                        throw Changed();
                    if(!Flag(list,"supportsChatgptAccountSwitching") && !Flag(target,"isActive"))
                        throw new NotSupportedException("本机 Codex 仅支持切换当前账号下的工作区。");
                }
                cancel.ThrowIfCancellationRequested();
                var early=new List<Map>();
                var result=Request(api,method,args,m=>{
                    if(Field(m,"method")=="account/login/completed")early.Add(Conversation.Obj(m,"params"));
                });
                if(sessionId!=null && result.ContainsKey("sessions"))
                {
                    if(Field(ActiveSession(result,sessionId),"selectedWorkspaceAccountId")!=accountId)
                        throw new IOException("Codex 未确认目标工作区，请刷新账号状态。");
                    return;
                }
                // 切换工作区需要单点登录时，不同版本的协议可能使用下划线字段。
                string id=Field(result,"loginId"),url=Field(result,"authUrl");
                if(id=="")id=Field(result,"login_id");
                if(url=="")url=Field(result,"auth_url");
                if(String.IsNullOrWhiteSpace(id))throw new IOException("本机 Codex 未返回登录编号，请刷新后重试。");
                if(openUrl==null)throw new InvalidLoginException();
                WaitForLogin(api,id,url,early.FirstOrDefault(m=>Field(m,"loginId")==id),openUrl,cancel);
            }
        }
        internal static bool IsLoginUrl(string url)
        {
            Uri uri;
            if(!Uri.TryCreate(url,UriKind.Absolute,out uri) || uri.Scheme!=Uri.UriSchemeHttps ||
                !uri.IsDefaultPort || uri.UserInfo!="" || url.Any(Char.IsControl))return false;
            string host=uri.IdnHost;
            return host=="openai.com" || host=="chatgpt.com" || host.EndsWith(".openai.com",StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".chatgpt.com",StringComparison.OrdinalIgnoreCase);
        }
        static void WaitForLogin(SharedServer api,string id,string url,Map completed,Action<string> openUrl,CancellationToken cancel)
        {
            Task<Map> pending=null;
            using(var stop=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            try
            {
                if(completed==null)
                {
                    cancel.ThrowIfCancellationRequested();
                    if(!IsLoginUrl(url))throw new IOException("Codex 返回的登录地址无效，未打开浏览器。");
                    api.SetTimeout(Timeout.Infinite);
                    try{openUrl(new Uri(url).AbsoluteUri);}
                    catch(Exception){throw new IOException("无法打开登录页面，请检查默认浏览器设置。");}
                    var deadline=Task.Delay(TimeSpan.FromMinutes(5),stop.Token);
                    while(completed==null)
                    {
                        pending=api.ReceiveAsync();
                        if(deadline.IsCompleted || Task.WhenAny(pending,deadline).GetAwaiter().GetResult()!=pending)
                        {
                            cancel.ThrowIfCancellationRequested();
                            throw new TimeoutException("等待浏览器登录超时，请重新登录。");
                        }
                        Map message;
                        try{message=pending.GetAwaiter().GetResult();}
                        catch(Exception){throw new IOException("本机 Codex 登录连接已中断，请刷新账号状态。");}
                        pending=null;
                        if(Field(message,"method")!="account/login/completed" || message.ContainsKey("id"))continue;
                        var reply=Conversation.Obj(message,"params");
                        if(Field(reply,"loginId")==id)completed=reply;
                    }
                }
                if(!Flag(completed,"success"))throw new IOException("未能完成浏览器登录，请检查授权结果后重试。");
            }
            finally
            {
                stop.Cancel();
                if(completed==null)CancelLogin(api,id,pending);
            }
        }
        static void CancelLogin(SharedServer api,string id,Task<Map> pending)
        {
            // 只取消本次授权。先接完已经挂起的读取，避免两个读取同时消费一个连接。
            try
            {
                api.SetTimeout(2500);
                api.Send(new{id="cancel",method="account/login/cancel",@params=new{loginId=id}});
                var reply=pending==null?api.Receive():pending.GetAwaiter().GetResult();
                while(reply.ContainsKey("method") || Field(reply,"id")!="cancel")reply=api.Receive();
            }
            catch(Exception){/* 连接断开时保留原始的取消或超时结果，不另开连接。 */}
        }
    }
}
