using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed class JenkinsConfig
    {
        public List<JenkinsServer> Servers=new List<JenkinsServer>();
        public Dictionary<string,JenkinsBinding> Jobs=new Dictionary<string,JenkinsBinding>();
        public string DefaultId;
        internal JenkinsConfig Copy()
        {
            return new JenkinsConfig{DefaultId=DefaultId,Servers=Servers.ToList(),Jobs=new Dictionary<string,JenkinsBinding>(Jobs)};
        }
    }
    sealed class JenkinsServer : LoginProfile
    {
        public string Id;
        public bool Token;
        // 仅同一个 Jira 账号下的同一项服务器配置复用会话，不把 Cookie 写入偏好或分享文件。
        readonly object gate=new object();
        JenkinsSession session;
        internal JenkinsSession Session()
        {
            lock(gate)
            {
                if(session==null || session.Site!=Site || session.User!=User || session.Secret!=Secret || session.Token!=Token)
                    session=new JenkinsSession(this);
                return session;
            }
        }
        public override string ToString(){return String.IsNullOrWhiteSpace(Alias)?Site:Alias+"  ·  "+Site;}
    }
    sealed class JenkinsAccessException : IOException
    {
        internal JenkinsAccessException(string message):base(message){}
    }
    sealed class JenkinsSession : LoginProfile
    {
        internal readonly bool Token;
        CookieContainer cookies=new CookieContainer();
        internal JenkinsSession(JenkinsServer config)
        {
            Site=config.Site;User=config.User;Secret=config.Secret;Token=config.Token;
        }
        internal CookieContainer Cookies {get{return System.Threading.Volatile.Read(ref cookies);}}
        internal CookieContainer Renew(CookieContainer expired)
        {
            // 并行请求可能持有旧会话，不能让迟到的失败响应清掉已经续好的会话。
            System.Threading.Interlocked.CompareExchange(ref cookies,new CookieContainer(),expired);
            return Cookies;
        }
        internal string Authorization()
        {
            string secret;
            try{secret=Password();}
            catch(System.Security.Cryptography.CryptographicException){secret="";}
            catch(FormatException){secret="";}
            if(String.IsNullOrWhiteSpace(User) || String.IsNullOrEmpty(secret))
                throw new JenkinsAccessException("无法读取 Jenkins 凭据，请在 Jira 设置中为此服务器填写自己的用户名和密码或 API 令牌。");
            return "Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes(User+":"+secret));
        }
    }
    sealed class JenkinsView
    {
        internal string Name;
        internal bool All;
        public override string ToString(){return All && Name=="all"?"所有":Name;}
    }
    sealed class JenkinsBinding
    {
        public string Server,View,Job,EnvironmentUrl;
        internal static string Address(string input)
        {
            if(String.IsNullOrWhiteSpace(input))return "";
            Uri uri;
            if(input.Length>2048 || input.Any(Char.IsControl) || input.Contains("\\") ||
                !Uri.TryCreate(input.Trim(),UriKind.Absolute,out uri) || (uri.Scheme!="https" && uri.Scheme!="http") ||
                !String.IsNullOrEmpty(uri.UserInfo) || uri.IsUnc || uri.Host=="")
                throw new IOException("请填写有效的 HTTP 或 HTTPS 地址，地址中不能包含账号密码。");
            return uri.AbsoluteUri;
        }
    }
    sealed class DeploymentRecord
    {
        public string Server,Job,Site,Result,EnvironmentUrl;
        public DateTime Finished;
        public long Queue;
        public int Number;
        public long SubmittedAt,StartedAt,EstimatedMs,DurationMs;
        public int PreviousNumber;
        public string QueueReason;
        internal bool Pending {get{return Result==null && (Number>0 || Queue>0 || SubmittedAt>0);}}
        internal bool Locating {get{return Pending && Queue<=0;}}
    }
    sealed partial class JenkinsClient
    {
        readonly JenkinsSession session;
        readonly string root;
        internal readonly string JobUrl;
        internal JenkinsClient(JenkinsServer server,string job=null)
        {
            session=server.Session();
            root=Normalize(session.Site)+"/";
            if(job!=null)JobUrl=root+String.Join("",JobPath(server,job).Split('/').Select(p=>"job/"+Uri.EscapeDataString(p)+"/"));
        }
        internal static string Normalize(string input)
        {
            Uri url;
            if(!Uri.TryCreate(JenkinsBinding.Address(input),UriKind.Absolute,out url) || (url.Scheme!="https" && url.Scheme!="http") ||
               url.UserInfo!="" || url.Query!="" || url.Fragment!="" || Regex.IsMatch(url.AbsolutePath,@"/(view|job)/"))
                throw new IOException("请填写 Jenkins 站点根地址，任务地址填在下方。");
            return url.AbsoluteUri.TrimEnd('/');
        }
        internal static string JobPath(JenkinsServer server,string input)
        {
            string path=(input??"").Trim().TrimEnd('/');
            if(path.Contains("://"))
            {
                string root=Normalize(server.Site)+"/";
                if(!path.StartsWith(root,StringComparison.Ordinal))throw new IOException("任务链接与所选 Jenkins 站点不同。");
                var match=Regex.Match(path.Substring(root.Length),@"\A(?:view/[^/]+/)*(?:job/([^/]+)(?:/|$))+(?:\d+(?:/(?:changes|console|git))?)?\z");
                if(!match.Success)throw new IOException("无法识别 Jenkins 任务链接。");
                path=String.Join("/",match.Groups[1].Captures.Cast<Capture>().Select(c=>Uri.UnescapeDataString(c.Value)));
            }
            if(path.Split('/').Any(p=>String.IsNullOrWhiteSpace(p) || p=="." || p==".." || p.Any(Char.IsControl) || p.Contains("\\")))
                throw new IOException("请选择 Jenkins 任务，文件夹与任务名用 / 分隔。");
            return path;
        }
        string Get(string url,out CookieContainer cookies,bool log=false,bool allowMissing=false,Action<HttpWebResponse> headers=null)
        {
            cookies=session.Cookies;
            bool hadSession=cookies.GetCookies(new Uri(url)).Count>0;
            try{return Send(url,cookies,log:log,allowMissing:allowMissing,headers:headers);}
            catch(JenkinsAccessException)
            {
                // 没有旧会话时，请求已使用本机凭据认证过，避免反复尝试失效的密码。
                if(!hadSession)throw;
                cookies=session.Renew(cookies);
                return Send(url,cookies,log:log,allowMissing:allowMissing,headers:headers);
            }
        }
        string Send(string url,CookieContainer cookies,bool build=false,bool log=false,bool allowMissing=false,string crumbHeader=null,string crumbValue=null,Action<HttpWebResponse> headers=null)
        {
            var req=(HttpWebRequest)WebRequest.Create(url);
            req.Method=build?"POST":"GET";
            req.Timeout=req.ReadWriteTimeout=15000;
            req.AllowAutoRedirect=false;
            req.CookieContainer=cookies;
            if(build && crumbHeader!=null)req.Headers[crumbHeader]=crumbValue;
            req.KeepAlive=!build;
            if(build)req.ContentLength=0;
            req.Headers[HttpRequestHeader.Authorization]=session.Authorization();
            try
            {
                using(var res=(HttpWebResponse)req.GetResponse())
                {
                    if(build)
                    {
                        int code=(int)res.StatusCode;
                        string location=res.Headers["Location"]??"";
                        if(Regex.IsMatch(location,@"(?i)/(login|securityRealm|signin)(?:/|[?#]|$)") ||
                            (res.ContentType??"").StartsWith("text/html",StringComparison.OrdinalIgnoreCase) && code==200 && location=="")
                            throw new JenkinsAccessException("Jenkins 返回登录页，请先核对登录状态和队列。");
                        if(code>=200 && code<300 || code==302 || code==303)
                            return Receipt(location,res.Headers["X-Queue-Id"]).ToString();
                        throw new IOException("构建回执异常，请核对 Jenkins 队列。");
                    }
                    if(res.StatusCode!=HttpStatusCode.OK || (res.ContentType??"").IndexOf("text/html",StringComparison.OrdinalIgnoreCase)>=0)
                        throw new JenkinsAccessException("Jenkins 返回了登录页或重定向。请核对服务器地址，使用单点登录的站点可在 Jira 设置中配置 API 令牌。");
                    if(headers!=null)headers(res);
                    using(var reader=new StreamReader(res.GetResponseStream(),Encoding.UTF8))
                    {
                        var buffer=new char[8192];int n;
                        var output=new StringBuilder();
                        while((n=reader.Read(buffer,0,buffer.Length))>0)
                        {
                            output.Append(buffer,0,n);
                            if(log && output.Length>160000)output.Remove(0,output.Length-140000);
                            if(!log && output.Length>2000000)throw new IOException("Jenkins 返回的数据过大。");
                        }
                        return output.ToString();
                    }
                }
            }
            catch(WebException ex)
            {
                using(var res=ex.Response as HttpWebResponse)
                {
                    if(res==null && build && (ex.Status==WebExceptionStatus.Timeout || ex.Status==WebExceptionStatus.ReceiveFailure || ex.Status==WebExceptionStatus.ConnectionClosed))
                        return "0";
                    if(res==null)throw new IOException("Jenkins 连接失败。"+ex.Message+(build?" 请先核对队列，不要重复构建。":""));
                    int code=(int)res.StatusCode;
                    if(allowMissing && code==404)return null;
                    if(code==401 || code==403)
                    {
                        if(build)session.Renew(cookies);
                        throw new JenkinsAccessException("Jenkins HTTP "+code+" · "+(code==401?"请在 Jira 设置中更新该服务器的密码或 API 令牌。":"访问被拒绝，请检查任务权限和凭据。")+
                            (build?" 构建请求未自动重发，请先核对队列。":""));
                    }
                    throw new IOException("Jenkins HTTP "+code+" · "+(code==404?"找不到任务、队列或构建记录。":res.StatusDescription));
                }
            }
        }
        static string Read(Map data,string name){return Conversation.Str(data,name);}
        static IEnumerable<Map> Rows(Map data,string key)
        {
            object rows;
            return data.TryGetValue(key,out rows) && rows is object[]?((object[])rows).OfType<Map>():Enumerable.Empty<Map>();
        }
        Map Query(string path,string fields,bool allowMissing=false)
        {
            CookieContainer cookies;
            string value=Get(path+"api/json?tree="+Uri.EscapeDataString(fields),out cookies,allowMissing:allowMissing);
            if(value==null)return null;
            try{return new JavaScriptSerializer().DeserializeObject(value) as Map??new Map();}
            catch(ArgumentException){throw new IOException("Jenkins 未返回有效数据，请检查登录状态。");}
        }
        internal static string ViewName(string name)
        {
            if(String.IsNullOrWhiteSpace(name) || name=="." || name==".." || name.Contains("/") || name.Contains("\\") || name.Any(Char.IsControl))
                throw new IOException("请选择有效的 Jenkins 视图。");
            return name;
        }
        internal List<JenkinsView> Views()
        {
            var views=new List<JenkinsView>();
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(var row in Rows(Query(root,"views[name,_class]"),"views"))
            {
                string name=Read(row,"name");
                if(!String.IsNullOrWhiteSpace(name) && seen.Add(name))
                    views.Add(new JenkinsView{Name=name,All=Read(row,"_class")=="hudson.model.AllView"});
            }
            return views;
        }
        internal List<string> Jobs(string view)
        {
            var jobs=new HashSet<string>(StringComparer.Ordinal);
            Action<Map,string> visit=null;
            visit=(item,prefix)=>{
                foreach(var row in Rows(item,"jobs"))
                {
                    string name=Read(row,"fullName");
                    if(String.IsNullOrWhiteSpace(name))name=prefix+Read(row,"name");
                    if(row.ContainsKey("jobs"))visit(row,name+"/");
                    else if(!Regex.IsMatch(Read(row,"_class")??"","Folder|MultiBranch") && Read(row,"buildable")!="False")jobs.Add(name);
                }
            };
            const string fields="name,fullName,_class,buildable";
            string tree=fields;
            for(int i=0;i<5;i++)tree=fields+",jobs["+tree+"]";
            visit(Query(root+"view/"+Uri.EscapeDataString(ViewName(view))+"/","jobs["+tree+"]"),"");
            return jobs.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToList();
        }
        internal string BusyReason()
        {
            var status=Query(JobUrl,"buildable,inQueue,queueItem[id],lastBuild[number,building],builds[number,building]{0,50},property[parameterDefinitions[name]],actions[parameterDefinitions[name]]");
            PreviousNumber=(int)Long(Conversation.Obj(status,"lastBuild"),"number");
            if(!String.Equals(Read(status,"buildable"),"True",StringComparison.OrdinalIgnoreCase))throw new IOException("此 Jenkins 任务不可构建，请核对配置和权限。");
            if(Read(status,"inQueue")=="True" || Conversation.Obj(status,"queueItem")!=null)return "任务已在排队，未重复构建。";
            var running=Rows(status,"builds").Concat(new[]{Conversation.Obj(status,"lastBuild")}).FirstOrDefault(r=>Read(r,"building")=="True");
            if(running!=null)return "构建 #"+Read(running,"number")+" 正在执行，未重复构建。";
            if(Read(status,"inQueue")!="False")throw new IOException("无法确定 Jenkins 队列状态。");
            if(Rows(status,"property").Concat(Rows(status,"actions")).Any(r=>Rows(r,"parameterDefinitions").Any()))
                throw new IOException("该任务需要参数，请在 Jenkins 页面手动构建。");
            return null;
        }
        internal long Start(){return PrepareStart()();}
        internal Func<long> PrepareStart()
        {
            // 密码登录时保留同一会话的 Cookie 和防跨站请求凭据。构建请求不自动重发。
            var cookies=session.Cookies;
            string crumbHeader=null,crumbValue=null;
            if(!session.Token)
            {
                var value=Get(root+"crumbIssuer/api/json",out cookies,allowMissing:true);
                if(value!=null)
                {
                    var data=new JavaScriptSerializer().DeserializeObject(value) as Map;
                    crumbHeader=Read(data,"crumbRequestField");crumbValue=Read(data,"crumb");
                    if(!Regex.IsMatch(crumbHeader??"",@"\A[.A-Za-z0-9_-]*[Cc]rumb[.A-Za-z0-9_-]*\z") ||
                        String.IsNullOrWhiteSpace(crumbValue) || crumbValue.Any(Char.IsControl))
                        throw new IOException("Jenkins 返回的防跨站请求凭据异常，未触发构建。");
                }
            }
            // 先准备认证，再由调用方持久化构建意图。回执不明时只读核对既有队列。
            return ()=>long.Parse(Send(JobUrl+"build",cookies,build:true,crumbHeader:crumbHeader,crumbValue:crumbValue));
        }
        internal int QueueNumber(long id,Action<string> reason=null)
        {
            if(id<=0)throw new IOException("仍在核对本次构建的队列编号。");
            var data=Query(root+"queue/item/"+id+"/","id,why,cancelled,executable[number]",true);
            if(data==null)
            {
                // 重启后队列可能已经过期。只按本次队列编号恢复，不能用最新构建替代。
                var builds=Query(JobUrl,"builds[number,queueId]{0,100}");
                var matches=Rows(builds,"builds").Where(item=>Read(item,"queueId")==id.ToString()).ToArray();
                int found;
                if(matches.Length==1 && int.TryParse(Read(matches[0],"number"),out found) && found>0)return found;
                throw new IOException("队列记录已过期，无法确认本次构建，请到 Jenkins 查看。");
            }
            if(Read(data,"id")!=id.ToString())throw new IOException("Jenkins 队列记录不匹配。");
            if(reason!=null)reason(Read(data,"why"));
            if(Read(data,"cancelled")=="True")return -1;
            int number;
            return int.TryParse(Read(Conversation.Obj(data,"executable"),"number"),out number)?number:0;
        }
        internal string Result(int number,long queue,Action<long,long,long> timing=null)
        {
            var data=Query(JobUrl+number+"/","number,queueId,building,result,timestamp,duration,estimatedDuration");
            if(Read(data,"number")!=number.ToString() || Read(data,"queueId")!=queue.ToString())throw new IOException("构建编号与本次队列不匹配，已暂停同步。");
            if(timing!=null)timing(Long(data,"timestamp"),Long(data,"estimatedDuration"),Long(data,"duration"));
            var result=Read(data,"result");
            return Read(data,"building")=="False" && !String.IsNullOrEmpty(result)?result:null;
        }
        internal string ConsoleTail(int number)
        {
            CookieContainer cookies;
            var value=Get(JobUrl+number+"/consoleText",out cookies,log:true);
            return CleanConsole(value);
        }
    }
}
