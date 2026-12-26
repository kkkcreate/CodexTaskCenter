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
        public override string ToString(){return String.IsNullOrWhiteSpace(Alias)?Site:Alias+"  ·  "+Site;}
    }
    sealed class JenkinsBinding
    {
        public string Server,Job,EnvironmentUrl;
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
        internal bool Pending {get{return Result==null && (Number>0 || Queue>0);}}
    }
    sealed class JenkinsClient
    {
        readonly JenkinsServer server;
        readonly string root;
        readonly CookieContainer cookies=new CookieContainer();
        string crumbHeader,crumbValue;
        internal readonly string JobUrl;
        internal JenkinsClient(JenkinsServer server,string job=null)
        {
            this.server=server;
            root=Normalize(server.Site)+"/";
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
        string Request(string url,bool build=false,bool log=false,bool allowMissing=false)
        {
            var req=(HttpWebRequest)WebRequest.Create(url);
            req.Method=build?"POST":"GET";
            req.Timeout=req.ReadWriteTimeout=15000;
            req.AllowAutoRedirect=false;
            req.CookieContainer=cookies;
            if(build && crumbHeader!=null)req.Headers[crumbHeader]=crumbValue;
            req.KeepAlive=!build;
            if(build)req.ContentLength=0;
            if(!String.IsNullOrEmpty(server.User))
            {
                var token=server.Password();
                if(token=="")throw new IOException("请在 Jira 设置中填入 Jenkins 密码或 API 令牌。");
                req.Headers[HttpRequestHeader.Authorization]="Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes(server.User+":"+token));
            }
            try
            {
                using(var res=(HttpWebResponse)req.GetResponse())
                {
                    if(build)
                    {
                        Uri item;
                        if(res.StatusCode!=HttpStatusCode.Created || !Uri.TryCreate(new Uri(root),res.Headers["Location"],out item) ||
                           !item.AbsoluteUri.StartsWith(root,StringComparison.Ordinal) || !Regex.IsMatch(item.AbsoluteUri.Substring(root.Length),@"\Aqueue/item/[1-9]\d*/?\z"))
                            throw new IOException("Jenkins 没有返回有效的队列编号。请先在 Jenkins 核对是否受理，避免重复构建。");
                        return item.AbsolutePath.TrimEnd('/').Split('/').Last();
                    }
                    if(res.StatusCode!=HttpStatusCode.OK || (res.ContentType??"").Contains("text/html"))
                        throw new IOException("Jenkins 返回登录页或重定向，请核对地址与登录方式。");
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
                    if(res==null)throw new IOException("Jenkins 连接失败。"+ex.Message+(build?" 请先核对队列，不要重复构建。":""));
                    int code=(int)res.StatusCode;
                    if(allowMissing && code==404)return null;
                    throw new IOException("Jenkins HTTP "+code+" · "+(code==401 || code==403?"请检查登录方式、凭据及任务权限。":code==404?"找不到任务、队列或构建记录。":res.StatusDescription));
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
            string value=Request(path+"api/json?tree="+Uri.EscapeDataString(fields),allowMissing:allowMissing);
            if(value==null)return null;
            try{return new JavaScriptSerializer().DeserializeObject(value) as Map??new Map();}
            catch(ArgumentException){throw new IOException("Jenkins 未返回有效数据，请检查登录状态。");}
        }
        public List<string> Jobs()
        {
            var jobs=new List<string>();
            Action<Map,string> visit=null;
            visit=(item,prefix)=>{
                foreach(var row in Rows(item,"jobs"))
                {
                    string name=prefix+Read(row,"name");
                    if(row.ContainsKey("jobs"))visit(row,name+"/");
                    else if(!Regex.IsMatch(Read(row,"_class"),"Folder|MultiBranch|OrganizationFolder"))jobs.Add(name);
                }
            };
            string tree="name,_class";
            for(int i=0;i<5;i++)tree="name,_class,jobs["+tree+"]";
            visit(Query(root,tree),"");
            jobs.Sort(StringComparer.OrdinalIgnoreCase);
            return jobs;
        }
        internal string BusyReason()
        {
            var status=Query(JobUrl,"buildable,inQueue,queueItem[id],lastBuild[number,building],builds[number,building]{0,50},property[parameterDefinitions[name]],actions[parameterDefinitions[name]]");
            if(!String.Equals(Read(status,"buildable"),"True",StringComparison.OrdinalIgnoreCase))throw new IOException("此 Jenkins 任务不可构建，请核对配置和权限。");
            if(Read(status,"inQueue")=="True" || Conversation.Obj(status,"queueItem")!=null)return "任务已在排队，未重复构建。";
            var running=Rows(status,"builds").Concat(new[]{Conversation.Obj(status,"lastBuild")}).FirstOrDefault(r=>Read(r,"building")=="True");
            if(running!=null)return "构建 #"+Read(running,"number")+" 正在执行，未重复构建。";
            if(Read(status,"inQueue")!="False")throw new IOException("无法确定 Jenkins 队列状态。");
            if(Rows(status,"property").Concat(Rows(status,"actions")).Any(r=>Rows(r,"parameterDefinitions").Any()))
                throw new IOException("该任务需要参数，请在 Jenkins 页面手动构建。");
            return null;
        }
        internal long Start()
        {
            // 密码登录时保留同一会话的 Cookie 和防跨站请求凭据。构建请求不自动重发。
            if(!server.Token)
            {
                var value=Request(root+"crumbIssuer/api/json",allowMissing:true);
                if(value!=null)
                {
                    var data=new JavaScriptSerializer().DeserializeObject(value) as Map;
                    crumbHeader=Read(data,"crumbRequestField");crumbValue=Read(data,"crumb");
                    if(!Regex.IsMatch(crumbHeader??"",@"\A[.A-Za-z0-9_-]*[Cc]rumb[.A-Za-z0-9_-]*\z") ||
                        String.IsNullOrWhiteSpace(crumbValue) || crumbValue.Any(Char.IsControl))
                        throw new IOException("Jenkins 返回的防跨站请求凭据异常，未触发构建。");
                }
            }
            return long.Parse(Request(JobUrl+"build",true));
        }
        internal int QueueNumber(long id)
        {
            var data=Query(root+"queue/item/"+id+"/","id,cancelled,executable[number]",true);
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
            if(Read(data,"cancelled")=="True")return -1;
            int number;
            return int.TryParse(Read(Conversation.Obj(data,"executable"),"number"),out number)?number:0;
        }
        internal string Result(int number,long queue)
        {
            var data=Query(JobUrl+number+"/","number,queueId,building,result");
            if(Read(data,"number")!=number.ToString() || Read(data,"queueId")!=queue.ToString())throw new IOException("构建编号与本次队列不匹配，已暂停同步。");
            var result=Read(data,"result");
            return Read(data,"building")=="False" && !String.IsNullOrEmpty(result)?result:null;
        }
        internal string ConsoleTail(int number)
        {
            var value=Request(JobUrl+number+"/consoleText",false,true);
            value=Regex.Replace(value,@"\x1b\[[0-9;]*[A-Za-z]","");
            value=Regex.Replace(value,@"(?im)\b(password|authorization|token|secret)(\s*[:=]\s*).+$","$1$2***");
            return value.Length>120000?"… 仅显示日志末尾 …\n"+value.Substring(value.Length-120000):value;
        }
    }
}
