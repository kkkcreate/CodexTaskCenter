using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal GptController GptAccount;
        int accountVersion;
    }

    sealed partial class GptController
    {
        Preferences options;
        Action persist;
        Action<string> notifyAccount;
        Window window;
        DispatcherTimer watcher;
        DateTime lastCheck,stamp;
        string authPath;
        bool requested,credentialsChanged;
        string failedAccount;
        Task syncing;
        internal int Version {get;private set;}

        internal void Watch(Window host,Preferences settings,Action save,Action<string> report)
        {
            options=settings;persist=save;notifyAccount=report;
            if(options.GptBackups==null)options.GptBackups=new List<string>();
            if(options.GptHiddenAccounts==null)options.GptHiddenAccounts=new List<string>();
            if(isolated || host==null)return;
            LoadKeys();
            window=host;
            window.Activated+=Activated;
            // 只观察文件时间，不读取、复制或改写本机 Codex 的凭据。
            string home=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(String.IsNullOrWhiteSpace(home))home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
            authPath=Path.Combine(home,"auth.json");
            stamp=AuthStamp();
            watcher=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
            watcher.Tick+=Poll;
            watcher.Start();
        }
        void StopWatching()
        {
            if(window!=null)window.Activated-=Activated;
            if(watcher!=null){watcher.Stop();watcher.Tick-=Poll;}
            notifyAccount=null;
        }
        DateTime AuthStamp()
        {
            try{return File.GetLastWriteTimeUtc(authPath);}
            catch(Exception){return stamp;}
        }
        void ReportAccount(string text)
        {
            if(!closed && notifyAccount!=null)notifyAccount(text);
        }
        internal static string BackupId(GptIdentity user)
        {
            if(user!=null && (user.Profile!=null || user.ApiKey))return user.Id;
            if(user!=null && user.ChatGpt && String.IsNullOrWhiteSpace(user.SessionId) && !String.IsNullOrWhiteSpace(user.UserId))
            {
                using(var hash=SHA256.Create())
                    return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(user.UserId+"\n"+user.WorkspaceId)));
            }
            if(user==null || !user.ChatGpt || String.IsNullOrWhiteSpace(user.SessionId) ||
                String.IsNullOrWhiteSpace(user.WorkspaceId))return null;
            string id=String.IsNullOrWhiteSpace(user.UserId)?user.SessionId:user.UserId;
            using(var hash=SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(id+"\n"+user.WorkspaceId)));
        }
        internal bool AutoSwitch {get{return options!=null && options.GptAutoSwitch;}}
        internal void SetAutoSwitch(bool enabled)
        {
            if(options==null || Busy || enabled==AutoSwitch || enabled && !OrderedAccounts().Any(CanUse))return;
            bool before=options.GptAutoSwitch;
            options.GptAutoSwitch=enabled;
            try{persist();Message=null;}
            catch(Exception){options.GptAutoSwitch=before;Message="自动切换设置未保存，请重试。";}
            Notify();
        }
        internal GptIdentity BackupFor(string account,DateTime now)
        {
            if(inUse() || !CanRecover(account,now))return null;
            return OrderedAccounts().FirstOrDefault(CanUse);
        }
        bool CanRecover(string account,DateTime now)
        {
            return AutoSwitch && now.Ticks>=options.GptNextBackupUtcTicks && Current!=null && Current.Id==account &&
                BackupId(Current)!=null && !Limits.Any(l=>l.Remaining<=0);
        }

        // 只处理本轮服务端明确给出的登录失效，排除额度、限流、验证及工具自身的报错。
        internal static bool Expired(string message)
        {
            if(String.IsNullOrWhiteSpace(message))return false;
            string s=message.ToLowerInvariant();
            if(Regex.IsMatch(s,@"quota|limit|429|403|billing|security|challenge|captcha|verification|suspicious|mfa|deactivated|blocked|额度|限流|验证|风控|封禁"))return false;
            return Regex.IsMatch(s,@"\b(unauthorized|invalid_api_key|incorrect api key|invalid_grant|token_expired|refresh_token_(expired|revoked|reused)|not_authenticated)\b|(?:auth(?:entication)?|access token|refresh token|login|session|credentials?) (?:has |have |is )?(expired|revoked)|please (?:sign|log) in again|(?:http(?: status)?[ :]+401|401 unauthorized)|登录(状态)?已?(过期|失效)");
        }
        internal void Failed(string error)
        {
            if(closed || isolated || ChatView.ChangingGpt || !Expired(error))return;
            failedAccount=Current==null?null:Current.Id;
            ExternalChange();
        }
        internal void ExternalChange()
        {
            if(closed || isolated || ChatView.ChangingGpt)return;
            requested=credentialsChanged=true;
        }
        void Activated(object sender,EventArgs e)
        {
            if(DateTime.UtcNow-lastCheck>TimeSpan.FromSeconds(3))requested=true;
            Poll(sender,e);
        }
        void Poll(object sender,EventArgs e){BeforeSend(false);}
        internal Task BeforeSend(bool sending=true)
        {
            if(closed || isolated || watcher==null)return Task.CompletedTask;
            if(syncing!=null && !syncing.IsCompleted)return syncing;
            var modified=AuthStamp();
            if(modified!=stamp)
            {
                stamp=modified;
                ExternalChange();
            }
            if(sending && DateTime.UtcNow-lastCheck>TimeSpan.FromSeconds(10))requested=true;
            if(!requested || Busy || ChatView.ChangingGpt || InlinePrompt.Active)return Task.CompletedTask;
            lastCheck=DateTime.UtcNow;
            requested=false;
            // 回到窗口只核对身份。同一个账号的用量和历史留给设置页或头像菜单按需刷新。
            syncing=Synchronize(()=>ReadSnapshot(Loaded && failedAccount==null?state:null),
                (from,to)=>SelectAccount(from,to,true,System.Threading.CancellationToken.None));
            return syncing;
        }
#if TEST
        internal Task PreviewSync(string error,Func<Task<GptSnapshot>> read,Action<GptIdentity,GptIdentity> change)
        {
            if(!isolated)throw new InvalidOperationException("仅供模拟账号使用。");
            failedAccount=Expired(error) && Current!=null?Current.Id:null;
            credentialsChanged=true;
            return Synchronize(read,change);
        }
#endif
        async Task Synchronize(Func<Task<GptSnapshot>> read,Action<GptIdentity,GptIdentity> change)
        {
            var previous=Current;
            var failed=failedAccount;
            bool reconnect=credentialsChanged;
            failedAccount=null;credentialsChanged=false;
            await UpdateAccount(null,false,null,read);
            if(closed || !Loaded || !SameLogin(previous,Current))return;
            if(reconnect)
            {
                Version++;
                ChatView.AccountChanged();
            }
            if(failed==null || Current==null || Current.Id!=failed)return;
            var candidates=OrderedAccounts().Where(CanUse).ToList();
            if(!CanRecover(failed,DateTime.UtcNow) || candidates.Count==0)
            {
                ReportAccount("登录已失效。请在账号设置中重新登录或选择可用账号，原消息未自动重发。");
                return;
            }
            if(!await PrepareSwitch(candidates[0].Name))
            {
                ReportAccount("未切换账号。原对话和草稿已保留。");
                return;
            }
            if(closed || !CanRecover(failed,DateTime.UtcNow) || inUse())return;
            // 一次失效事件只走一轮，重启后也保留冷却时间。只跳过明确失效的授权，回执未知时立即停止。
            var priorDeadline=options.GptNextBackupUtcTicks;
            options.GptNextBackupUtcTicks=DateTime.UtcNow.AddMinutes(10).Ticks;
            try{persist();}
            catch(Exception)
            {
                options.GptNextBackupUtcTicks=priorDeadline;
                ReportAccount("无法保存备用账号状态，未自动切换。请在账号设置中核对。");
                return;
            }
            GptIdentity selected=null;
            await UpdateAccount(()=>{
                foreach(var target in candidates)
                {
                    if(closed)break;
                    try{change(previous,target);selected=target;break;}
                    catch(InvalidLoginException){continue;}
                }
                return selected==null?"备用账号均需重新授权。":null;
            },true,null,read);
            if(closed)return;
            ReportAccount(Loaded && selected!=null && SameLogin(selected,Current)?
                "已切换至备用账号 "+selected.Name+"。连接已刷新，请在原对话继续。原消息未重发。":
                "未能确认备用账号可用，已停止自动切换。请在账号设置中核对。");
        }
        static bool SameLogin(GptIdentity left,GptIdentity right)
        {
            return left==null || right==null?left==right:left.Id==right.Id && (left.Profile!=null || left.SessionId==right.SessionId) &&
                (String.IsNullOrEmpty(left.UserId) || String.IsNullOrEmpty(right.UserId) || left.UserId==right.UserId);
        }
    }
}
