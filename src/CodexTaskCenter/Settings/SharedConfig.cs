using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace TaskCenter
{
    // 独立的可分享字段清单。不能直接序列化账号、项目预设、全局设置或服务端返回对象。
    sealed class SharedConfig
    {
        public string Format="CodexTaskCenter/1";
        public string JiraSite,Name;
        public List<SiteInfo> Servers=new List<SiteInfo>();
        public List<ProjectInfo> Projects=new List<ProjectInfo>();
        public List<Mapping> Bindings=new List<Mapping>();
        public sealed class SiteInfo { public string Name,Address; public bool Preferred,Token; }
        public sealed class ProjectInfo { public string Key,Branch,Command,EnvironmentUrl; }
        public sealed class Mapping { public string Key,View,Job,EnvironmentUrl; public int Index; }
        internal const int Limit=524288;
        internal static bool ValidCommand(string command)
        {
            // 分享的运行命令只允许常见开发脚本，禁止传递任意参数、环境变量或命令链。
            return String.IsNullOrEmpty(command) || Regex.IsMatch(command,@"\A(?:(?:pnpm|npm|yarn|bun)(?: run)?|nr) (?:dev|start|serve|preview)(?:[:.-][a-zA-Z0-9_-]{1,40})?\z");
        }
        static string Site(string input)
        {
            var address=JenkinsBinding.Address(input);
            if(address=="" || address.Contains("?") || address.Contains("#") || address.Contains("|"))throw new IOException("站点地址无效，请移除查询参数和片段。");
            return address.TrimEnd('/');
        }
        static void Check(string v,int max=150)
        {
            if(String.IsNullOrWhiteSpace(v) || v.Length>max || v.Any(Char.IsControl) || v.Contains("|"))throw new IOException("配置字段为空、过长或包含非法字符。");
        }
        void Validate()
        {
            if(Format!="CodexTaskCenter/1" || Servers==null || Bindings==null || Projects==null || Servers.Count>100 || Bindings.Count>2000 || Projects.Count>2000)
                throw new IOException("不支持此配置版本或数量超出限制。");
            JiraSite=Site(JiraSite);Check(Name);
            foreach(var s in Servers)
            {
                if(s==null)throw new IOException("服务器记录为空。");
                Check(s.Name);s.Address=JenkinsClient.Normalize(s.Address);
            }
            foreach(var p in Projects)
            {
                if(p==null || !JiraClient.ValidKey(p.Key+"-1") || !ValidCommand(p.Command))throw new IOException("无效的项目预设或不支持的启动命令。");
                if(p.EnvironmentUrl!=null)
                {
                    p.EnvironmentUrl=JenkinsBinding.Address(p.EnvironmentUrl);
                    if(p.EnvironmentUrl.Contains("?") || p.EnvironmentUrl.Contains("#"))throw new IOException("共享地址不能含有查询参数或片段。");
                }
                if(!String.IsNullOrEmpty(p.Branch) && (!Regex.IsMatch(p.Branch,@"\Arefs/(heads|remotes)/[\p{L}\p{N}_./-]{1,230}\z") || p.Branch.Contains("..")))
                    throw new IOException("不支持该基准分支名。");
            }
            foreach(var b in Bindings)
            {
                if(b==null || !JiraClient.ValidKey(b.Key+"-1") || b.Index<0 || b.Index>=Servers.Count)throw new IOException("项目绑定无效。");
                Check(b.Job,600);
                b.Job=JenkinsClient.JobPath(new JenkinsServer{Site=Servers[b.Index].Address},b.Job);
                if(b.View!=null)JenkinsClient.ViewName(b.View);
                b.EnvironmentUrl=JenkinsBinding.Address(b.EnvironmentUrl);
                if(b.EnvironmentUrl.Contains("?") || b.EnvironmentUrl.Contains("#"))throw new IOException("共享地址不能含有查询参数或片段。");
            }
            if(Servers.Select(s=>s.Address).Distinct().Count()!=Servers.Count || Servers.Count(s=>s.Preferred)>1 ||
               Projects.Select(p=>p.Key).Distinct().Count()!=Projects.Count || Bindings.Select(b=>b.Key).Distinct().Count()!=Bindings.Count)
                throw new IOException("分享文件中存在重复的服务器或项目。");
        }
        internal static SharedConfig Create(LoginProfile profile,IEnumerable<ProjectPreset> presets,JenkinsConfig cfg,bool jira,bool jenkins,bool commands)
        {
            var data=new SharedConfig{JiraSite=Site(profile.Site),Name=profile.Alias};
            if(String.IsNullOrWhiteSpace(data.Name) || data.Name.IndexOf(profile.User,StringComparison.OrdinalIgnoreCase)>=0)data.Name=new Uri(data.JiraSite).Host;
            if(jira)foreach(var p in presets.Where(x=>x.Scope==profile.Identity))
            {
                JenkinsBinding old;
                var url=JenkinsBinding.Address(p.EnvironmentUrl??(cfg.Jobs.TryGetValue(p.Code,out old)?old.EnvironmentUrl:null));
                data.Projects.Add(new ProjectInfo{Key=p.Code,Branch=p.BaseRef,Command=commands && ValidCommand(p.RunCommand)?p.RunCommand:null,
                    EnvironmentUrl=url==""?"":new Uri(url).GetLeftPart(UriPartial.Path)});
            }
            if(jenkins)
            {
                foreach(var s in cfg.Servers)
                    data.Servers.Add(new SiteInfo{Name=String.IsNullOrWhiteSpace(s.Alias) || !String.IsNullOrEmpty(s.User) && s.Alias.IndexOf(s.User,StringComparison.OrdinalIgnoreCase)>=0?
                        new Uri(s.Site).Authority:s.Alias,Address=s.Site,Preferred=s.Id==cfg.DefaultId,Token=s.Token});
                foreach(var pair in cfg.Jobs)
                {
                    var b=pair.Value;
                    data.Bindings.Add(new Mapping{Key=pair.Key,Index=cfg.Servers.FindIndex(x=>x.Id==b.Server),View=b.View,Job=b.Job});
                }
            }
            data.Validate();return data;
        }
        internal string Encode()
        {
            Validate();
            var json=new JavaScriptSerializer().Serialize(this);
            if(System.Text.Encoding.UTF8.GetByteCount(json)>Limit)throw new IOException("配置文件过大。");
            return json;
        }
        internal static SharedConfig Decode(string json)
        {
            if(json==null || json.Length>Limit || !json.Contains("\"Format\"") || json.IndexOf("__type",StringComparison.OrdinalIgnoreCase)>=0)
                throw new IOException("文件不是有效的任务中心配置。");
            var v=new JavaScriptSerializer{MaxJsonLength=Limit,RecursionLimit=12}.Deserialize<SharedConfig>(json);
            if(v==null)throw new IOException("配置文件为空。");
            v.Validate();return v;
        }
        internal int Merge(Preferences prefs,LoginProfile local,Dictionary<string,string> directories,string file)
        {
            Validate();
            if(Site(local.Site)!=JiraSite || String.IsNullOrWhiteSpace(local.User))throw new IOException("请填写该 Jira 站点的本机用户名。");
            string key=local.Identity;
            var accounts=prefs.Accounts.ToList();var presets=prefs.Presets.ToList();
            var configs=new Dictionary<string,JenkinsConfig>(prefs.Jenkins);
            if(!accounts.Any(p=>p.Identity==key))accounts.Add(local);
            int skipped=0;
            foreach(var project in Projects)
            {
                string path;
                if(presets.Any(p=>p.Scope==key && p.Code==project.Key) || !directories.TryGetValue(project.Key,out path) || !Directory.Exists(path)){skipped++;continue;}
                presets.Add(new ProjectPreset{Scope=key,Code=project.Key,BaseRef=project.Branch,RunCommand=project.Command,Repository=path,EnvironmentUrl=project.EnvironmentUrl});
            }
            JenkinsConfig old;
            var cfg=configs.TryGetValue(key,out old)?old.Copy():new JenkinsConfig();
            var ids=new List<string>();
            foreach(var site in Servers)
            {
                var match=cfg.Servers.FirstOrDefault(s=>s.Site==site.Address);
                if(match==null)
                {
                    string name=site.Name;int i=1;
                    while(cfg.Servers.Any(s=>s.Alias==name))name=site.Name+" ("+(++i)+")";
                    match=new JenkinsServer{Id=Guid.NewGuid().ToString("N"),Site=site.Address,Alias=name,Token=site.Token};
                    cfg.Servers.Add(match);
                }
                if(site.Preferred && cfg.DefaultId==null)cfg.DefaultId=match.Id;
                ids.Add(match.Id);
            }
            if(cfg.DefaultId==null)cfg.DefaultId=ids.FirstOrDefault();
            foreach(var b in Bindings)
            {
                if(cfg.Jobs.ContainsKey(b.Key)){skipped++;continue;}
                cfg.Jobs.Add(b.Key,new JenkinsBinding{Server=ids[b.Index],View=b.View,Job=b.Job,EnvironmentUrl=b.EnvironmentUrl});
            }
            if(Servers.Count>0)configs[key]=cfg;
            var a=prefs.Accounts;var p0=prefs.Presets;var j=prefs.Jenkins;
            prefs.Accounts=accounts;prefs.Presets=presets;prefs.Jenkins=configs;
            try{prefs.Save(file);}catch{prefs.Accounts=a;prefs.Presets=p0;prefs.Jenkins=j;throw;}
            return skipped;
        }
    }
}
