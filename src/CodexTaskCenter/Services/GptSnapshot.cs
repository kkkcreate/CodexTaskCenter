using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed class GptIdentity
    {
        internal string Id,Name,Email,Initials,Plan,SessionId,WorkspaceId,UserId,ImageUrl;
        internal bool ChatGpt;
        internal ApiProfile Profile;
        internal static bool KeyType(string type){return String.Equals(type,"apiKey",StringComparison.OrdinalIgnoreCase);}
        internal bool ApiKey {get{return !ChatGpt && (Profile!=null || KeyType(Id));}}
        internal ImageSource Photo;
    }
    sealed class GptLimit
    {
        internal string Label,ResetText;
        internal int Remaining;
    }
    sealed class GptCredit
    {
        internal string Id,Title,Description,Status,DateText;
        internal bool Available;
    }
    sealed class GptSample
    {
        internal DateTime Date;
        internal long Tokens;
    }
    sealed class GptSnapshot
    {
        internal GptIdentity Current;
        internal GptIdentity[] Accounts=new GptIdentity[0];
        internal GptLimit[] Limits=new GptLimit[0];
        internal GptSample[] Usage;
        internal GptCredit[] Credits=new GptCredit[0];
        internal int? Available;
        internal bool SupportsSwitch,ReusedUsage;
        internal string Message;

        static string Text(Map item,string field){return Conversation.Str(item,field).Trim();}
        static bool Yes(Map item,string field){return String.Equals(Text(item,field),"true",StringComparison.OrdinalIgnoreCase);}
        static string First(params string[] values){return values.FirstOrDefault(x=>!String.IsNullOrWhiteSpace(x))??"";}
        static string Email(string raw)
        {
            int at=raw.IndexOf('@');
            return at<=0?"":raw.Substring(0,Math.Min(2,Math.Max(0,at-1)))+"••••"+raw.Substring(at);
        }
        static GptIdentity Identity(Map session,Map account,string uid,string fallbackId)
        {
            var id=Text(session,"sessionId");
            string workspace=First(Text(session,"selectedWorkspaceAccountId"),fallbackId);
            var choices=SharedServer.Rows(session,"workspaces").Where(x=>!Yes(x,"isDeactivated")).ToArray();
            var selected=choices.FirstOrDefault(x=>Text(x,"accountId")==workspace);
            if(selected==null && workspace=="" && choices.Length==1){selected=choices[0];workspace=Text(selected,"accountId");}
            string mail=First(Text(account,"email"),Text(session,"email"));
            string name=First(Text(session,"displayName"),mail.Split('@')[0],Text(account,"workspaceName"),Text(selected,"name"),"ChatGPT");
            if(name.Contains("@"))name=name.Split('@')[0];
            string plan=Text(account,"planType");
            if(plan=="unknown")plan="";
            if(plan!="")plan=CultureInfo.InvariantCulture.TextInfo.ToTitleCase(plan.Replace('_',' '));
            if(plan=="")plan=First(Text(selected,"name"),"ChatGPT");
            uid=First(uid,Text(session,"userId"));
            var letters=new StringInfo(First(name,"GPT"));
            return new GptIdentity{Id=First(id,uid,mail,"chatgpt")+"|"+workspace,SessionId=id,UserId=uid,WorkspaceId=workspace,
                Name=First(name,"ChatGPT"),Email=Email(mail),Plan=plan,Initials=letters.SubstringByTextElements(0,Math.Min(2,letters.LengthInTextElements)).ToUpperInvariant(),
                ChatGpt=true,ImageUrl=First(Text(session,"imageUrl"),Text(selected,"imageUrl"))};
        }
        static DateTime? Date(Map row,string field)
        {
            long value;
            if(!Int64.TryParse(Text(row,field),out value) || value<=0 || value>253402300799L)return null;
            return DateTimeOffset.FromUnixTimeSeconds(value).LocalDateTime;
        }
        static GptLimit Limit(Map data,string fallback)
        {
            int minutes,used;
            if(!Int32.TryParse(Text(data,"usedPercent"),out used))return null;
            Int32.TryParse(Text(data,"windowDurationMins"),out minutes);
            string label=minutes==10080?"每周限额":minutes==1440?"每日限额":minutes<=0?fallback:
                minutes%60==0?(minutes/60)+" 小时限额":minutes+" 分钟限额";
            var reset=Date(data,"resetsAt");
            string time="未提供重置时间";
            if(reset.HasValue)
            {
                var left=reset.Value-DateTime.Now;
                time=left.TotalMinutes<1?"即将重置":left.Days>0?left.Days+" 天 "+left.Hours+" 小时后重置":
                    (left.Hours>0?left.Hours+" 小时 ":"")+left.Minutes+" 分钟后重置";
            }
            return new GptLimit{Label=label,Remaining=100-Math.Max(0,Math.Min(100,used)),ResetText=time};
        }
        static GptCredit Credit(Map data)
        {
            string id=Text(data,"id"),status=Text(data,"status");
            DateTime? expires=Date(data,"expiresAt"),granted=Date(data,"grantedAt");
            bool expired=expires.HasValue && expires.Value<DateTime.Now;
            string date=expires.HasValue?"到期 "+expires.Value.ToString("yyyy-MM-dd HH:mm"):granted.HasValue?"发放 "+granted.Value.ToString("yyyy-MM-dd HH:mm"):"";
            return new GptCredit{Id=id,Title=First(Text(data,"title"),"套餐限额重置卡"),Description=Text(data,"description"),
                Status=status=="redeemed"?"已使用":status=="redeeming"?"使用中":expired?"已过期":status=="available"?"可用":"未知",
                Available=status=="available" && !expired && id!="" && Text(data,"resetType")=="codexRateLimits",DateText=date};
        }
        static GptSample Sample(Map data)
        {
            DateTime date;long tokens;
            if(!DateTime.TryParseExact(Text(data,"startDate"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date) ||
               !Int64.TryParse(Text(data,"tokens"),out tokens) || tokens<0 || date<DateTime.Today.AddDays(-29) || date>DateTime.Today)return null;
            return new GptSample{Date=date,Tokens=tokens};
        }
        static IOException Changed(){return new IOException("登录账号或工作区已变化，请刷新后重试。");}
        internal static GptSnapshot Read(Func<string,object,Map> call){return Read(call,null);}
        internal static GptSnapshot Read(Func<string,object,Map> call,GptSnapshot recent,bool validate=false)
        {
            var snapshot=new GptSnapshot();
            var root=call("account/read",new{refreshToken=validate});
            var account=Conversation.Obj(root,"account");
            string uid=Text(root,"userId"),type=Text(account,"type");
            if(account!=null && type!="chatgpt")
            {
                if(GptIdentity.KeyType(type))
                {
                    snapshot.Current=new GptIdentity{Id="apiKey",Name="OpenAI API Key",Plan="按量计费",Initials="AI",Email=""};
                    return snapshot;
                }
                string description=type=="amazonBedrock"?"Amazon Bedrock":type=="gcp"?"Google Cloud":"外部服务";
                snapshot.Current=new GptIdentity{Id=type,Name=description,Plan="非 ChatGPT 登录",Initials="AI",Email="",UserId=uid};
                return snapshot;
            }
            Map list=null;
            try{list=call("accountSession/list",new{refreshWorkspaceMetadata=false});}
            catch(IOException ex){if(!GptTransport.IsUnsupported(ex))snapshot.Message="暂时无法读取其他登录账号。";}
            var sessions=SharedServer.Rows(list,"sessions").ToArray();
            var active=sessions.FirstOrDefault(s=>Yes(s,"isActive"));
            var selectedId=Text(list,"activeSessionId");
            string workspace=Text(Conversation.Obj(account,"workspaceRouting"),"chatgptAccountId");
            snapshot.SupportsSwitch=Yes(list,"supportsChatgptAccountSwitching");
            if(account!=null)
            {
                if(active!=null && ((selectedId!="" && selectedId!=Text(active,"sessionId")) ||
                   (uid!="" && Text(active,"userId")!="" && uid!=Text(active,"userId")) ||
                   (workspace!="" && Text(active,"selectedWorkspaceAccountId")!="" && workspace!=Text(active,"selectedWorkspaceAccountId"))))throw Changed();
                snapshot.Current=Identity(active,account,uid,workspace);
            }
            var people=new List<GptIdentity>();
            if(snapshot.Current!=null)people.Add(snapshot.Current);
            if(snapshot.SupportsSwitch)
                foreach(var row in sessions.Where(s=>!Yes(s,"isActive")))
                {
                    var user=Identity(row,null,null,null);
                    if(user.SessionId!="" && user.WorkspaceId!="" && !people.Any(x=>x.Id==user.Id) &&
                        SharedServer.Rows(row,"workspaces").Any(w=>!Yes(w,"isDeactivated") && Text(w,"accountId")==user.WorkspaceId))people.Add(user);
                }
            snapshot.Accounts=people.ToArray();
            if(snapshot.Current==null)return snapshot;
            // 轻量核对时沿用同一用户、同一工作区的用量，仍更新本机授权列表。
            if(recent!=null && recent.Current!=null && recent.Current.Id==snapshot.Current.Id &&
               recent.Current.UserId==snapshot.Current.UserId && recent.Current.Email==snapshot.Current.Email)
            {
                snapshot.ReusedUsage=true;
                snapshot.Limits=recent.Limits;
                snapshot.Available=recent.Available;
                snapshot.Credits=recent.Credits;
                snapshot.Usage=recent.Usage;
                snapshot.Message=snapshot.Message??recent.Message;
                foreach(var user in snapshot.Accounts)
                {
                    var previous=recent.Accounts.FirstOrDefault(a=>a.Id==user.Id && a.ImageUrl==user.ImageUrl);
                    if(previous!=null)user.Photo=previous.Photo;
                }
                return snapshot;
            }
            Map quota=null;
            try{quota=call("account/rateLimits/read",new{excludeResetCreditDetails=false});}
            catch(IOException ex)
            {
                if(validate && ex is InvalidLoginException)throw;
                snapshot.Message="暂时无法读取套餐限额，请稍后刷新。";
            }
            string owner=Text(quota,"accountId");
            if(owner!="" && snapshot.Current.WorkspaceId!="" && owner!=snapshot.Current.WorkspaceId)throw Changed();
            if(owner!="")snapshot.Current.WorkspaceId=owner;
            var main=Conversation.Obj(quota,"rateLimits")??Conversation.Obj(Conversation.Obj(quota,"rateLimitsByLimitId"),"codex");
            snapshot.Limits=new[]{Limit(Conversation.Obj(main,"primary"),"主要限额"),Limit(Conversation.Obj(main,"secondary"),"次要限额")}.Where(x=>x!=null).ToArray();
            var cards=Conversation.Obj(quota,"rateLimitResetCredits");
            int count;
            if(Int32.TryParse(Text(cards,"availableCount"),out count) && count>=0)snapshot.Available=count;
            snapshot.Credits=SharedServer.Rows(cards,"credits").Select(Credit).ToArray();
            try
            {
                var usage=call("account/usage/read",new{});
                snapshot.Usage=SharedServer.Rows(usage,"dailyUsageBuckets").Select(Sample).Where(x=>x!=null).OrderBy(x=>x.Date).ToArray();
            }
            catch(IOException){snapshot.Usage=null;}
            // 配额和用量是分开获取的，若期间用户在其他客户端切换账号则丢弃整批数据。
            var end=call("account/read",new{refreshToken=false});
            var latest=Conversation.Obj(end,"account");
            if(Text(end,"userId")!=uid || Text(latest,"type")!=type || Text(latest,"email")!=Text(account,"email") ||
               Text(Conversation.Obj(latest,"workspaceRouting"),"chatgptAccountId")!=workspace)throw Changed();
            return snapshot;
        }
    }
}
