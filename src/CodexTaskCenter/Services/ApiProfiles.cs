using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    // 仅保存用户在任务中心添加的密钥。名称、地址和密钥一起受当前 Windows 用户保护，独立于可导出的设置。
    sealed class ApiProfile
    {
        public string Id,Name,Address,Key,PreferredModel,WireApi;
        internal bool Relay {get{return !Chat && Address!=Official;}}
        internal string ModelProvider {get{return Relay?"taskcenter_api":"openai";}}
        internal string WireApiValue {get{return String.Equals(WireApi,"chat",StringComparison.OrdinalIgnoreCase)?"chat":"responses";}}
        internal string[] Models;
        internal static bool SafeModel(string value)
        {
            return !String.IsNullOrEmpty(value) && Regex.IsMatch(value,@"\A[a-zA-Z0-9][a-zA-Z0-9._:/-]{0,127}\z");
        }
        internal string PickModel(string requested)
        {
            if(!Relay)return requested;
            var models=Models;
            if(models==null)return requested??PreferredModel;
            if(models.Contains(requested))return requested;
            if(models.Contains(PreferredModel))return PreferredModel;
            // 中转站的模型列表可能包含绘图、向量等非对话模型。
            return models.FirstOrDefault(s=>Regex.IsMatch(s,@"^gpt-\d+(\.\d+)?(-[a-z\d-]+)?$",RegexOptions.IgnoreCase) &&
                !Regex.IsMatch(s,@"audio|image|realtime|transcribe|tts|search|embedding",RegexOptions.IgnoreCase))
                ??models.FirstOrDefault(s=>s.IndexOf("codex",StringComparison.OrdinalIgnoreCase)>=0)??models.First();
        }
        internal string[] ReadModels()
        {
            if(Models==null)Verify(false);
            return Models;
        }
        public bool Chat;
        public string User,Workspace,Plan,Mail,Initials;
#if TEST
        internal string Home {get{return Path.Combine(TurnSettings.Home,"mock-accounts",Id);}}
#else
        internal string Home {get{return Path.Combine(Store.SettingsDir,"accounts",Id);}}
#endif
        internal void Remember(GptIdentity account)
        {
            if(account==null || !account.ChatGpt)throw new InvalidLoginException();
            if(User!=null && (User!=account.UserId || Workspace!=account.WorkspaceId))
                throw new IOException("登录身份已变化，请重新确认账号。");
            Name=account.Name;Mail=account.Email;Plan=account.Plan;Initials=account.Initials;
            User=account.UserId;Workspace=account.WorkspaceId;
        }
        public const string Official="https://api.openai.com/v1";
        internal static ApiProfile Selected;
        internal string Provider {get{return "taskcenter_"+Id;}}
        internal static string Endpoint(string value)
        {
            string input=(value??"").Trim().TrimEnd('/');
            if(input.Length==0)return Official;
            Uri uri;
            if(!Uri.TryCreate(input,UriKind.Absolute,out uri) || uri.UserInfo!="" || uri.Query!="" || uri.Fragment!="" ||
                uri.HostNameType==UriHostNameType.Unknown || input.Length>512 ||
                !Regex.IsMatch(input,@"^https?://[a-z0-9.:\[\]_-]+(?:/[\w./~-]*)?$",RegexOptions.IgnoreCase) ||
                uri.Scheme!="https" && !(uri.Scheme=="http" && (uri.IdnHost=="127.0.0.1" || uri.IdnHost=="::1" || uri.IdnHost=="localhost")) ||
                uri.AbsolutePath.EndsWith("/responses",StringComparison.OrdinalIgnoreCase))
                throw new IOException("请填写 HTTPS 服务根地址，如 https://api.openai.com/v1 。仅本机回环地址可使用 HTTP。");
            return uri.AbsoluteUri.TrimEnd('/');
        }
        internal static ApiProfile Create(string name,string address,string key)
        {
            address=Endpoint(address);
            if(String.IsNullOrWhiteSpace(key) || key.Length>2048 || key.Any(c=>c<'!' || c>'~'))
                throw new IOException("请检查 API Key 格式。");
            name=(name??"").Trim();
            if(name=="" || name==key)name=new Uri(address).Host;
            if(name.Length>80 || name.Any(Char.IsControl))throw new IOException("请使用不超过 80 个字符的账号名称。");
            return new ApiProfile{Id=Guid.NewGuid().ToString("N"),Name=name,Address=address,Key=key,WireApi="responses"};
        }
        internal GptIdentity Identity()
        {
            if(Chat)return new GptIdentity{Id=Provider,Name=Name,Initials=Initials,Email=Mail,Plan=Plan,
                Profile=this,ChatGpt=true,UserId=User,WorkspaceId=Workspace};
            return new GptIdentity{Id=Provider,Name=Name,Initials="API",Email=Address,Plan="API Key",Profile=this};
        }
        // 仅向已确认的地址检查密钥，不携带用户消息、文件或对话历史，不跟随重定向。
        internal void Verify(bool automatic)
        {
            var request=(HttpWebRequest)WebRequest.Create(Endpoint(Address)+"/models");
            request.Timeout=request.ReadWriteTimeout=6500;
            request.AllowAutoRedirect=false;
            request.Headers["Authorization"]="Bearer "+Key;
            request.Accept="application/json";
            try
            {
                using(var response=(HttpWebResponse)request.GetResponse())
                {
                    if((int)response.StatusCode!=200 || response.ContentType==null ||
                        response.ContentType.IndexOf("json",StringComparison.OrdinalIgnoreCase)<0)
                        throw new IOException("接口未返回有效的模型列表，请检查服务地址。");
                    using(var reader=new StreamReader(response.GetResponseStream()))
                    {
                        var buffer=new char[1024*1024];
                        int length=reader.ReadBlock(buffer,0,buffer.Length);
                        var reply=new JavaScriptSerializer().Deserialize<Map>(new string(buffer,0,length));
                        var models=reply==null?null:SharedServer.Rows(reply,"data").Select(m=>Conversation.Str(m,"id"))
                            .Where(SafeModel).Distinct().ToArray();
                        if(models==null || models.Length==0)throw new IOException("服务没有返回可用模型，请核对密钥权限。");
                        Models=models;
                    }
                }
            }
            catch(WebException ex)
            {
                using(var response=ex.Response as HttpWebResponse)
                {
                    int code=response==null?0:(int)response.StatusCode;
                    if(code==401)throw new InvalidLoginException(Address==Official?
                        "官方接口拒绝了此 API Key（401）。请检查密钥是否有效。使用中转站时请填写对应的 API 服务地址。":
                        "API 服务拒绝了此密钥（401）。请检查 API Key 是否仍有效，以及服务地址是否匹配。");
                    if(code==403)throw new IOException("API 服务拒绝访问（403）。请检查 API Key 的有效性和模型列表权限。");
                    if(!automatic && (code==404 || code==405))
                        throw new IOException("此接口不支持列出模型，请检查服务根地址及 /models 接口。");
                    throw new IOException("无法验证该接口"+(code==0?"":"（HTTP "+code+"）")+"，请检查地址、权限或稍后重试。");
                }
            }
        }
        // 各账号独立登录，共享本机会话库。兼容服务使用流式 HTTP，避免 WebSocket 握手失败后重复提交。
        internal void Configure(ProcessStartInfo start)
        {
            if(!Regex.IsMatch(Id,@"^[a-f0-9]{32}$") || !Chat && Address!=Endpoint(Address))
                throw new IOException("账号配置无效。");
            var database=Path.GetFullPath(TurnSettings.Home).Replace('\\','/');
            if(database.Contains("'") || database.Contains("\""))throw new IOException("请检查 Codex 目录中的特殊字符。");
            Directory.CreateDirectory(Home);
            start.EnvironmentVariables["CODEX_HOME"]=Home;
            foreach(string key in new[]{"OPENAI_API_KEY","CODEX_API_KEY","OPENAI_BASE_URL","CODEX_SQLITE_HOME","CHATGPT_BASE_URL"})
                start.EnvironmentVariables.Remove(key);
            start.Arguments+=" -c \"sqlite_home='"+database+"'\" -c \"model_provider='"+ModelProvider+"'\""+
                " -c \"cli_auth_credentials_store='"+(Chat?"file":"ephemeral")+"'\"";
            if(Relay)start.Arguments+=" -c \"model_providers."+ModelProvider+"={name='API',base_url='"+Address+
                "',wire_api='"+WireApiValue+"',requires_openai_auth=true,supports_websockets=false}\"";
            else if(!Chat)start.Arguments+=" -c \"openai_base_url='"+Address+"'\"";
        }
        internal bool Matches(Map config)
        {
            if(Chat || Conversation.Str(config,"cli_auth_credentials_store")!="ephemeral" ||
                Conversation.Str(config,"model_provider")!=ModelProvider)return false;
            if(!Relay)return Conversation.Str(config,"openai_base_url")==Address;
            var route=Conversation.Obj(Conversation.Obj(config,"model_providers"),ModelProvider);
            return Conversation.Str(route,"base_url")==Address && Conversation.Str(route,"wire_api")==WireApiValue &&
                Conversation.Str(route,"supports_websockets")=="False" && Conversation.Str(route,"requires_openai_auth")=="True";
        }
        internal void ForgetLogin()
        {
            if(!Chat || !Regex.IsMatch(Id,@"^[a-f0-9]{32}$") || !Directory.Exists(Home))return;
            var root=Path.GetDirectoryName(Home);
            if((File.GetAttributes(Home)&FileAttributes.ReparsePoint)!=0 ||
                (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new IOException("账号目录已变更，已停止移除。");
            // 只移除本应用创建的授权文件，保留对话历史和其他客户端登录。
            File.Delete(Path.Combine(Home,"auth.json"));
        }
    }
    sealed class InvalidLoginException : IOException
    {
        internal InvalidLoginException(string message="授权已失效，请重新登录。"):base(message){}
    }
    sealed class ApiProfiles
    {
        public string Active;
        public List<ApiProfile> Items=new List<ApiProfile>();
        static readonly byte[] Purpose=Encoding.UTF8.GetBytes("CodexTaskCenter/api-profiles/v1");
        internal ApiProfile Current {get{return Items.FirstOrDefault(k=>k.Id==Active);}}
        internal static ApiProfiles Load(string path)
        {
            if(!File.Exists(path))return new ApiProfiles();
            byte[] clear=ProtectedData.Unprotect(File.ReadAllBytes(path),Purpose,DataProtectionScope.CurrentUser);
            try
            {
                var profiles=new JavaScriptSerializer().Deserialize<ApiProfiles>(Encoding.UTF8.GetString(clear));
                if(profiles==null || profiles.Items==null || profiles.Active!=null && profiles.Current==null)
                    throw new IOException("API 账号配置损坏，请检查。");
                return profiles;
            }
            finally{Array.Clear(clear,0,clear.Length);}
        }
        internal void Save(string path)
        {
            var clear=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this));
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(tmp,ProtectedData.Protect(clear,Purpose,DataProtectionScope.CurrentUser));
                if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
            }
            finally{Array.Clear(clear,0,clear.Length);if(File.Exists(tmp))File.Delete(tmp);}
        }
    }
}
