using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TaskCenter
{
    sealed class Preferences : LoginProfile
    {
        public Dictionary<string,ArchivedChat> Archives=new Dictionary<string,ArchivedChat>();
        public Dictionary<string,SessionPause> Pauses=new Dictionary<string,SessionPause>();
        internal bool Paused(string thread,string turn,bool includeDismissed=false)
        {
            SessionPause pause;
            return !String.IsNullOrEmpty(thread) && !String.IsNullOrEmpty(turn) && !Archived(thread) &&
                Pauses.TryGetValue(thread,out pause) && pause!=null && pause.Turn==turn && pause.Confirmed &&
                (includeDismissed || !pause.Dismissed);
        }
        internal bool Paused(Entry entry,bool includeDismissed=false)
        {
            return entry!=null && entry.Status=="interrupted" && (entry.Owned || entry.Originator=="codex_task_center") &&
                !entry.FromChatGPT && !entry.AwaitingVerification && !entry.PendingDeployment && Paused(entry.Id,entry.Turn,includeDismissed);
        }
        public List<string> SeenTaskNotices=new List<string>();
        public bool GptAutoSwitch;
        public List<string> GptBackups=new List<string>();
        public List<string> GptHiddenAccounts=new List<string>();
        public long GptNextBackupUtcTicks;
        public bool Archived(string id){return !String.IsNullOrEmpty(id) && Archives.ContainsKey(id);}
        public Dictionary<string,PlanSource> PlanSources=new Dictionary<string,PlanSource>();
        public Dictionary<string,Dictionary<string,string>> DevelopmentStatuses=new Dictionary<string,Dictionary<string,string>>();
        public List<PlannedTask> Plans=new List<PlannedTask>();
        public int JiraPageSize {get;set;}
        public int? NewChatPermission {get;set;}
        public bool? NewChatWritable {get;set;}
        public bool ComputerUseEnabled=true;
        public bool MinimizeToTaskbar {get;set;}
        public string WorktreeRoot {get;set;}
        public Dictionary<string,IssueReview> IssueReviews=new Dictionary<string,IssueReview>();
        public Dictionary<string,IssueReview> ThreadReviews=new Dictionary<string,IssueReview>();
        public Dictionary<string,string> ThreadBranches=new Dictionary<string,string>();
        public DeliveryOptions Delivery=new DeliveryOptions();
        public Dictionary<string,JenkinsConfig> Jenkins=new Dictionary<string,JenkinsConfig>();
        public Dictionary<string,DeliveryOptions> AccountDelivery=new Dictionary<string,DeliveryOptions>();
        internal bool DevelopmentComplete(string scope,string id,string name,bool done)
        {
            Dictionary<string,string> rules;
            if(scope!=null && DevelopmentStatuses.TryGetValue(scope,out rules) && rules!=null && rules.Count!=0)
                return !String.IsNullOrEmpty(id)?rules.ContainsKey(id):!String.IsNullOrWhiteSpace(name) && rules.Values.Contains(name,StringComparer.OrdinalIgnoreCase);
            return PlannedTask.Stage(name,done)==JiraStage.Closed;
        }
        internal bool DevelopmentComplete(IssueReview review)
        {
            int part=review==null || review.Issue==null?-1:review.Issue.LastIndexOf('|');
            return part>0 && DevelopmentComplete(review.Issue.Substring(0,part),review.JiraStatusId,review.JiraStatus,review.JiraDone);
        }
        internal bool Transferred(string issue)
        {
            if(String.IsNullOrEmpty(issue))return false;
            var plan=Plans.FirstOrDefault(p=>p.Issue==issue);
            if(plan!=null && plan.Transferred)return true;
            IssueReview review;
            return IssueReviews.TryGetValue(issue,out review) && review!=null && review.Transferred;
        }
        internal void ApplyReview(Entry entry)
        {
            entry.PendingVerification=Pending(entry);
            entry.PendingOnline=false;
            IssueReview review;
            entry.PendingDeployment=false;
            if(!String.IsNullOrEmpty(entry.Id) && !Archived(entry.Id) && entry.Status=="completed" && entry.Request==null &&
                ThreadReviews.TryGetValue(entry.Id,out review) && review!=null && review.Matches(entry.Id,entry.Turn) &&
                !review.Transferred && !Transferred(review.Issue) && !DevelopmentComplete(review))
            {
                entry.PendingDeployment=review.AwaitDeployment;
                entry.PendingOnline=review.AwaitOnline;
            }
        }
        public bool Pending(Entry entry)
        {
            if(Archived(entry.Id) || entry.Status!="completed" || entry.Request!=null || String.IsNullOrEmpty(entry.Id))return false;
            IssueReview review;
            if(ThreadReviews.TryGetValue(entry.Id,out review) && review!=null && review.Matches(entry.Id,entry.Turn))
                return review.Pending && !review.Transferred && !Transferred(review.Issue) && !DevelopmentComplete(review);
            IssueLink link=entry.Issue;
            if(link==null)IssueChats.TryGetValue(entry.Id,out link);
            if(link!=null && Transferred(link.Scope+"|"+link.Key))return false;
            var plan=Plans.FirstOrDefault(p=>p.Thread==entry.Id && p.Key==null);
            if(plan!=null)return !plan.Done || plan.DoneTurn!=entry.Turn;
            return IssueChats.ContainsKey(entry.Id) || entry.Issue!=null;
        }
        public bool ExitOnClose {get;set;}
        public bool AutoLogin {get;set;}
        public List<LoginProfile> Accounts {get;set;}
        public List<ProjectPreset> Presets {get;set;}
        public Dictionary<string,IssueLink> IssueChats=new Dictionary<string,IssueLink>();
        public Dictionary<string,ChatFork> Forks=new Dictionary<string,ChatFork>();
        internal bool HistoryOnly(string id,string turn)
        {
            return id!=null && Forks.Values.Any(f=>!f.Parallel && f.Parent==id && f.ParentTurn==turn);
        }
        public void Capture()
        {
            if(String.IsNullOrEmpty(Site)||String.IsNullOrEmpty(User))return;
            Accounts.RemoveAll(a=>a.Identity==Identity);
            Accounts.Insert(0,new LoginProfile{Alias=Alias,Site=Site,User=User,Secret=Secret});
        }
        public void Choose(LoginProfile profile)
        {
            Alias=profile.Alias;Site=profile.Site;User=profile.User;Secret=profile.Secret;
            AutoLogin=!String.IsNullOrEmpty(Secret);
            Capture();
        }
        public string Repository {get;set;}
        public List<IssueFilter> Filters {get;set;}
        public List<string> Projects {get;set;}
        public Preferences() {AutoLogin=true;Accounts=new List<LoginProfile>();Presets=new List<ProjectPreset>();Projects=new List<string>();Filters=new List<IssueFilter>();}
        public static Preferences Load(string file,bool upgrade=false)
        {
            if(!File.Exists(file)) return new Preferences();
            var value=new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(file));
            if(value==null || value.Projects==null) throw new IOException("设置文件格式异常。");
            if(value.Archives==null)value.Archives=new Dictionary<string,ArchivedChat>();
            if(value.Pauses==null)value.Pauses=new Dictionary<string,SessionPause>();
            foreach(var pair in value.Pauses.Where(p=>p.Value==null || String.IsNullOrWhiteSpace(p.Value.Turn)).ToArray())
                value.Pauses.Remove(pair.Key);
            if(value.SeenTaskNotices==null)value.SeenTaskNotices=new List<string>();
            if(value.PlanSources==null)value.PlanSources=new Dictionary<string,PlanSource>();
            if(value.DevelopmentStatuses==null)value.DevelopmentStatuses=new Dictionary<string,Dictionary<string,string>>();
            foreach(var pair in value.DevelopmentStatuses.ToArray())
            {
                var statuses=pair.Value;
                if(statuses!=null)
                    foreach(var status in statuses.Where(x=>String.IsNullOrWhiteSpace(x.Key) || String.IsNullOrWhiteSpace(x.Value)).ToArray())
                        statuses.Remove(status.Key);
                if(statuses==null || statuses.Count==0)value.DevelopmentStatuses.Remove(pair.Key);
            }
            if(value.Plans==null)value.Plans=new List<PlannedTask>();
            if(value.IssueReviews==null)value.IssueReviews=new Dictionary<string,IssueReview>();
            if(value.ThreadReviews==null)value.ThreadReviews=new Dictionary<string,IssueReview>();
            if(value.Delivery==null)value.Delivery=new DeliveryOptions();
            if(value.Jenkins==null)value.Jenkins=new Dictionary<string,JenkinsConfig>();
            if(value.ThreadBranches==null)value.ThreadBranches=new Dictionary<string,string>();
            if(value.AccountDelivery==null)value.AccountDelivery=new Dictionary<string,DeliveryOptions>();
            foreach(var pair in value.IssueReviews.ToArray())
            {
                var review=pair.Value;
                if(review==null || String.IsNullOrEmpty(review.Thread))continue;
                IssueReview thread;
                if(value.ThreadReviews.TryGetValue(review.Thread,out thread) && thread!=null)
                {
                    if(thread.Issue==pair.Key)value.IssueReviews[pair.Key]=thread;
                    continue;
                }
                review.Issue=pair.Key;
                value.ThreadReviews[review.Thread]=review;
            }
            if(value.IssueChats==null)value.IssueChats=new Dictionary<string,IssueLink>();
            if(value.Forks==null)value.Forks=new Dictionary<string,ChatFork>();
            if(value.Accounts==null)value.Accounts=new List<LoginProfile>();
            if(value.Presets==null)value.Presets=new List<ProjectPreset>();
            if(value.Filters==null)value.Filters=new List<IssueFilter>();
            // 旧配置中的站点末尾可能带斜杠。保留有名称的原始记录，避免改变密码加密时使用的地址。
            var all=value.Accounts.Where(a=>a!=null && !String.IsNullOrWhiteSpace(a.Site) && !String.IsNullOrWhiteSpace(a.User)).ToList();
            bool duplicate=all.GroupBy(x=>x.Identity).Any(x=>x.Count()>1);
            if(!String.IsNullOrWhiteSpace(value.Site) && !String.IsNullOrWhiteSpace(value.User))all.Insert(0,value);
            value.Accounts=all.GroupBy(a=>a.Identity).Select(group=>group.OrderByDescending(a=>!String.IsNullOrWhiteSpace(a.Alias))
                .ThenByDescending(a=>!String.IsNullOrEmpty(a.Secret)).First()).ToList();
            var primary=value.Accounts.FirstOrDefault(a=>a.Identity==value.Identity);
            if(primary!=null)
            {
                value.Site=primary.Site;value.Alias=primary.Alias;value.User=primary.User;value.Secret=primary.Secret;
            }
            value.Capture();
            if(upgrade && duplicate)
            {
                try{value.Save(file);}
                catch(IOException){/* 保留内存中的配置，供下次保存重试。 */}
                catch(UnauthorizedAccessException){/* 只读环境仍允许正常使用。 */}
            }
            return value;
        }
        public void SaveDevelopmentStatuses(string scope,Dictionary<string,string> statuses,string file)
        {
            var previous=DevelopmentStatuses;
            DevelopmentStatuses=new Dictionary<string,Dictionary<string,string>>(previous);
            if(statuses.Count==0)DevelopmentStatuses.Remove(scope);
            else DevelopmentStatuses[scope]=statuses;
            try{Save(file);}
            catch{DevelopmentStatuses=previous;throw;}
        }
        public void Forget(LoginProfile account,string file)
        {
            string key=account.Identity;
            var accounts=Accounts;
            var presets=Presets;
            var sources=PlanSources;
            var statuses=DevelopmentStatuses;
            var deliveries=AccountDelivery;
            var jenkins=Jenkins;
            var primary=new LoginProfile{Site=Site,User=User,Secret=Secret,Alias=Alias};
            bool automatic=AutoLogin;
            try
            {
                Accounts=accounts.Where(a=>a.Identity!=key).ToList();
                Presets=presets.Where(p=>p.Scope!=key).ToList();
                PlanSources=new Dictionary<string,PlanSource>(sources);
                PlanSources.Remove(key);
                DevelopmentStatuses=new Dictionary<string,Dictionary<string,string>>(statuses);
                DevelopmentStatuses.Remove(key);
                AccountDelivery=new Dictionary<string,DeliveryOptions>(deliveries);
                AccountDelivery.Remove(key);
                Jenkins=new Dictionary<string,JenkinsConfig>(jenkins);
                Jenkins.Remove(key);
                if(key==Identity){Site=User=Secret=Alias=null;AutoLogin=false;}
                Save(file);
            }
            catch
            {
                Accounts=accounts;Presets=presets;PlanSources=sources;
                DevelopmentStatuses=statuses;
                AccountDelivery=deliveries;
                Jenkins=jenkins;
                Site=primary.Site;User=primary.User;Secret=primary.Secret;Alias=primary.Alias;AutoLogin=automatic;
                throw;
            }
        }
        public void SaveProfile(LoginProfile profile)
        {
            Accounts.RemoveAll(a=>a.Identity==profile.Identity);
            Accounts.Add(profile);
            if(String.IsNullOrEmpty(Site) || Identity==profile.Identity)Choose(profile);
        }
        public void Save(string file)
        {
            string tmp=file+".tmp";
            File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(this),Encoding.UTF8);
            if(File.Exists(file))File.Replace(tmp,file,null);
            else File.Move(tmp,file);
        }
    }
    class LoginProfile
    {
        internal static string Key(string site,string user)
        {
            Uri uri;
            string address=(site??"").Trim();
            if(Uri.TryCreate(address,UriKind.Absolute,out uri) && (uri.Scheme=="http" || uri.Scheme=="https"))address=uri.AbsoluteUri;
            return address.TrimEnd('/')+"|"+(user??"").Trim();
        }
        internal string Identity {get{return Key(Site,User);}}
        public string Alias {get;set;}
        public string Site {get;set;}
        public string User {get;set;}
        public string Secret {get;set;}
        public override string ToString(){return (String.IsNullOrEmpty(Alias)?"":Alias+"    ·    ")+User+"   ·   "+Site;}
        // 将保存的密码绑定到当前 Windows 用户、站点和账号。
        byte[] Context {get{return Encoding.UTF8.GetBytes("CodexTaskCenter\n"+Site+"\n"+User);}}
        public void Remember(string password)
        {
            Secret=String.IsNullOrEmpty(password)?null:Convert.ToBase64String(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(password),Context,DataProtectionScope.CurrentUser));
        }
        public string Password()
        {
            if(String.IsNullOrEmpty(Secret))return "";
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Secret),Context,DataProtectionScope.CurrentUser));
        }
    }
    sealed class IssueLink
    {
        public string Scope,Key,Summary;
    }
    sealed class ProjectPreset
    {
        public DeliveryOptions Delivery;
        public string Scope {get;set;}
        public string Code {get;set;}
        public string Repository {get;set;}
        public string BaseRef {get;set;}
        public string RunCommand {get;set;}
        public string EnvironmentUrl {get;set;}
    }
}
