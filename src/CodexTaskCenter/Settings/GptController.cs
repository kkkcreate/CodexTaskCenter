using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        readonly GptController gpt;
        GptAccountPage gptPage;

        void OpenGptSettings(bool showResets=false,bool showSwitcher=false)
        {
            if(closed)return;
            if(!settings)Settings(true);
            SelectSettingsPage("GptSettingsHost");
            if(showResets || showSwitcher)gptPage.Activate(showResets,showSwitcher);
        }
        bool GptInUse()
        {
            if(closed || ChatView.AnyBusy || treeTasks.Values.Any(t=>t.Running) || book.All.Any(w=>w.Checking))return true;
            var entries=shell==null?latest:shell.SessionEntries(latest);
            return entries.Any(e=>(e.Owned || e.Originator=="codex_task_center") && (e.Status=="inProgress" ||
                !String.IsNullOrWhiteSpace(e.Request) && e.Request!="可能需要回复" &&
                e.Status!="interrupted" && e.Status!="failed" && e.Status!="ready"));
        }
    }
    sealed partial class ChatView
    {
        internal static bool ChangingGpt;
        internal static void AccountChanged()
        {
            // 独立账号读取可能在工作线程完成，所有会话控件都在界面线程上刷新。
            var app=System.Windows.Application.Current;
            if(app!=null && !app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(AccountChanged));return;
            }
            foreach(var view in views.ToArray())
            {
                if(view.closed)continue;
                if(view.modelPanel!=null)view.modelPanel.IsOpen=false;
                // 外部历史会话可能仍显示为运行中，但本地已经没有正在执行的进程。此时也要释放旧路由，避免切换 API Key 后继续复用原连接。
                if(!view.Busy && !view.sending && view.queuedTurn==null && !view.Maintaining)view.ResetConnection();
                view.UpdateComposer();
            }
        }
    }

    sealed partial class GptController : IDisposable
    {
        readonly Func<bool> inUse;
        readonly Func<bool> saveWorkflow;
        readonly bool isolated;
        GptSnapshot state=new GptSnapshot();
        DateTime refreshed;
        CancellationTokenSource login;
        bool closed,needsCheck;
        internal event Action Changed;
        internal bool Busy {get;private set;}
        volatile bool browserLogin;
        internal bool LoggingIn {get{return browserLogin;}}
        internal bool CheckingLogin {get{return login!=null && !browserLogin;}}
        internal bool Loaded {get;private set;}
        internal string Message {get;private set;}
        internal GptIdentity Current {get{return state.Current;}}
        internal GptIdentity[] Accounts {get{return state.Accounts;}}
        internal GptLimit[] Limits {get{return state.Limits;}}
        internal GptSample[] Usage {get{return state.Usage;}}
        internal GptCredit[] Credits {get{return state.Credits;}}
        internal int? Available {get{return state.Available;}}
        internal bool SupportsSwitch {get{return state.SupportsSwitch;}}
        internal GptController(bool test,Func<bool> inUse,Func<bool> saveWorkflow=null)
        {
            isolated=test;this.inUse=inUse;this.saveWorkflow=saveWorkflow;
        }

        void Notify()
        {
            var callback=Changed;
            if(!closed && callback!=null)callback();
        }
#if TEST
        internal void SetPreview(GptSnapshot data)
        {
            if(!isolated)throw new InvalidOperationException("预览只允许使用隔离数据。");
            state=data;Loaded=true;Message=data.Message;Notify();
        }
        internal Task PreviewFailedRefresh(bool switching)
        {
            if(!isolated)throw new InvalidOperationException("预览只允许使用隔离数据。");
            return UpdateAccount(null,switching,null,()=>Task.FromException<GptSnapshot>(new IOException("模拟账号读取失败")));
        }
#endif
        static string Describe(Exception ex)
        {
            if(ex is OperationCanceledException)return "已取消登录。";
            if(ex is IOException || ex is TimeoutException)return ex.Message;
            return "无法完成账号操作，请检查本机 Codex 并刷新。";
        }
        internal void Refresh(bool force=false)
        {
            if(closed || isolated || Busy || LoggingIn || !force && Loaded && (DateTime.UtcNow-refreshed).TotalSeconds<45)return;
            Run(null,false);
        }
        async void Photos(GptSnapshot data)
        {
            foreach(var user in data.Accounts.Take(12))
            {
                if(closed || state!=data)return;
                if(user.Photo!=null || String.IsNullOrWhiteSpace(user.ImageUrl))continue;
                var image=await Task.Run(()=>GptPortrait.Load(user.ImageUrl));
                if(closed || state!=data)return;
                if(image!=null){user.Photo=image;Notify();}
            }
        }
        // 敏感操作不自动重试。回执丢失时，只重新读取现状。
        async void Run(Func<string> action,bool switching,GptIdentity expected=null)
        {
            if(closed || isolated || Busy)return;
            await UpdateAccount(action,switching,expected,ReadSnapshot);
        }
        Task<GptSnapshot> ReadSnapshot(){return ReadSnapshot(null);}
        Task<GptSnapshot> ReadSnapshot(GptSnapshot recent)
        {
            return Task.Run(()=>{
                GptSnapshot snapshot;
                try{snapshot=GptTransport.Read<GptSnapshot>(call=>GptSnapshot.Read(call,recent));}
                catch(IOException)
                {
                    if(keys.Current==null)throw;
                    snapshot=new GptSnapshot{Message="本机 Codex 账号暂不可用，已保留当前 API 账号。"};
                }
                if(!snapshot.ReusedUsage && keys.Current==null)ResetHistory.Include(snapshot);
                return WithKeys(snapshot);
            });
        }
        async Task UpdateAccount(Func<string> action,bool switching,GptIdentity expected,Func<Task<GptSnapshot>> read)
        {
            Busy=true;
            if(switching)ChatView.ChangingGpt=true;
            Message=null;Notify();
            string result=null;
            var prior=Current;
            try
            {
                if(action!=null)
                {
                    try{result=await Task.Run(action);}
                    catch(Exception ex){result=Describe(ex);}
                    if(closed)return;
                }
                // 切换可能已生效，即使随后读取账号失败，也不能沿用旧账号的空闲连接。
                if(switching){Version++;ChatView.AccountChanged();}
                var next=await read();
                if(closed)return;
                if(expected!=null && (next.Current==null || next.Current.Id!=expected.Id) && String.IsNullOrEmpty(result))
                    result="登录已返回，但当前账号与所选账号不一致，请重新核对。";
                if(!switching && (Loaded || prior!=null) && !SameLogin(prior,next.Current))
                {
                    Version++;
                    ChatView.AccountChanged();
                    ReportAccount(next.Current==null?"本机 Codex 已退出登录，对话和草稿已保留。":
                        "已同步外部登录的 "+next.Current.Name+"。下次发送时使用新账号。");
                }
                if(!next.ReusedUsage)refreshed=DateTime.UtcNow;
                state=next;
                needsCheck=false;Loaded=true;
                Message=String.Join(" ",new[]{result,state.Message}.Where(s=>!String.IsNullOrWhiteSpace(s)));
            }
            catch(Exception ex)
            {
                if(switching)needsCheck=true;
                state=new GptSnapshot();Loaded=false;
                Message=String.Join(" ",new[]{result,Describe(ex)}.Where(s=>!String.IsNullOrWhiteSpace(s)));
            }
            finally
            {
                if(switching)ChatView.ChangingGpt=false;
                browserLogin=false;
                if(login!=null){login.Dispose();login=null;}
                Busy=false;Notify();
            }
            if(!closed && Loaded)Photos(state);
        }
        void OpenUrl(string url)
        {
            if(!GptTransport.IsLoginUrl(url))throw new IOException("无法确认登录地址，请重新登录。");
            try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
            catch(Exception){throw new IOException("无法打开系统浏览器，请检查默认浏览器后重试。");}
            browserLogin=true;
            if(window!=null)window.Dispatcher.BeginInvoke(new Action(Notify));
        }
        internal async void Login()
        {
            if(!await PrepareSwitch("ChatGPT"))return;
            login=new CancellationTokenSource();
            var stop=login.Token;
            // 新账号由本应用独立登录，不覆盖终端、桌面端或其他账号的登录状态。
            Run(()=>{
                var account=new ApiProfile{Chat=true,Id=Guid.NewGuid().ToString("N")};
                bool added=false;
                try
                {
                    GptTransport.Login(OpenUrl,stop,account);
                    var snapshot=ReadProfile(account,null);
                    account.Remember(snapshot.Current);
                    stop.ThrowIfCancellationRequested();
                    var replaced=keys.Items.FirstOrDefault(k=>k.Chat && !String.IsNullOrEmpty(k.User) &&
                        k.User==account.User && k.Workspace==account.Workspace);
                    SetKeys(account,account,replaced);
                    added=true;
                    if(replaced!=null)replaced.ForgetLogin();
                    return "已登录 "+account.Name+"，可以在原对话继续。";
                }
                finally{if(!added)account.ForgetLogin();}
            },true);
        }
        // 编辑保留账号标识、顺序、原服务地址和首选模型。旧密钥不回填到界面。
        internal async Task<bool> EditApiAccount(ApiProfile source,string name,string key)
        {
            if(closed || Busy || preparing || keyReadFailed || source==null || source.Chat ||
                !keys.Items.Contains(source) || ChatView.ChangingGpt)return false;
            bool active=keys.Current==source;
            bool replacing=!String.IsNullOrEmpty(key) && key!=source.Key;
            try
            {
                var next=ApiProfile.Create(name,source.Address,replacing?key:source.Key);
                next.Id=source.Id;next.PreferredModel=source.PreferredModel;next.WireApi=source.WireApi;
                if(!replacing)next.Models=source.Models;
                if(keys.Items.Any(k=>k!=source && k.Address==next.Address && k.Key==next.Key))
                    throw new IOException("该密钥已保存在同一服务的其他账号中。");
                if(replacing)
                {
                    Busy=true;Message=null;Notify();
                    try{await Task.Run(()=>next.Verify(false));}
                    finally{Busy=false;}
                    if(closed || !keys.Items.Contains(source) || active!=(keys.Current==source))return false;
                    if(active && !await PrepareSwitch(next.Name))return false;
                }
                if(closed || Busy || !keys.Items.Contains(source) || active!=(keys.Current==source))return false;
                SetKeys(keys.Current,next,source);
                var identity=next.Identity();
                state.Accounts=Accounts.Select(account=>account.Profile==source?identity:account).ToArray();
                if(active)
                {
                    state.Current=identity;
                    if(replacing){Version++;ChatView.AccountChanged();}
                }
                Message=replacing?"已验证并更新 API Key。":"账号名称已保存。";
                return true;
            }
            catch(Exception ex){Message=Describe(ex);return false;}
            finally{Notify();}
        }
        internal async Task<bool> LoginWithKey(string key,string name,string address,string preferredModel=null,bool importing=false,string wireApi=null)
        {
            if(closed || isolated || Busy || preparing || keyReadFailed)return false;
            ApiProfile profile;
            try{profile=ApiProfile.Create(name,address,key);}
            catch(IOException ex){Message=ex.Message;Notify();return false;}
            var existing=keys.Items.FirstOrDefault(k=>k.Key==key && k.Address==profile.Address);
            if(importing && ApiProfile.SafeModel(preferredModel))profile.PreferredModel=preferredModel;
            if(importing && (wireApi=="responses" || wireApi=="chat"))profile.WireApi=wireApi;
            if(existing!=null)
            {
                if(importing)profile.Id=existing.Id;
                else profile=existing;
            }
            if(profile==keys.Current){Message="当前已在使用此 API 账号。";Notify();return true;}
            if(!InlinePrompt.Ask(importing?"从 CC Switch 导入并登录？":"使用 API Key 登录？","接口地址　"+profile.Address+"\n将向该地址验证密钥。切换后，后续请求和原对话上下文会发送到此服务，可能产生费用。密钥仅在本机加密保存。请确认你信任该服务。",null,"确认并登录","取消") ||
                !await PrepareSwitch(profile.Name))return false;
            await UpdateAccount(()=>{
                profile.Verify(false);
                if(profile==existing)SetKeys(profile);
                else SetKeys(profile,profile,existing);
                return null;
            },true,profile.Identity(),ReadSnapshot);
            return Loaded && Current!=null && Current.Profile==profile;
        }
        internal async void Switch(GptIdentity target)
        {
            if(!CanUse(target) || !Accounts.Contains(target) || !await PrepareSwitch(target.Name) || !Accounts.Contains(target))return;
            var before=Current;
            login=new CancellationTokenSource();
            var stop=login.Token;
            await UpdateAccount(()=>{SelectAccount(before,target,false,stop);return null;},true,target,ReadSnapshot);
            if(!closed)ReportAccount(Loaded && SameLogin(target,Current)?
                "已切换至 "+target.Name+"。已刷新连接，可以在原对话继续。":
                target.ApiKey && !String.IsNullOrWhiteSpace(Message)?Message:"未能确认账号切换成功。请核对当前账号，原消息未重发。");
        }
        internal void CancelLogin(){if(login!=null)login.Cancel();}
        internal async void Logout()
        {
            var user=Current;
            if(user==null || closed || isolated || Busy || ChatView.ChangingGpt || preparing)return;
            // 退出账号也要先保存工作流并停止本地会话，不能再被旧的占用提示直接拦截。
            bool prepared=inUse();
            if(prepared && !await PrepareSwitch("退出登录"))return;
            if(user!=Current || closed || Busy || ChatView.ChangingGpt)return;
            if(user.Profile!=null)
            {
                if(!prepared && !InlinePrompt.Ask("退出当前账号？","将清除任务中心保存的本次登录，恢复本机 Codex 登录状态。其他软件和对话记录不受影响。",null,"退出登录","取消"))return;
                if(user==Current)Run(()=>{user.Profile.ForgetLogin();SetKeys(null,null,user.Profile);return null;},true);
                return;
            }
            if(!user.ChatGpt && !user.ApiKey){InlinePrompt.Inform("由外部服务管理","请在配置该登录方式的服务中退出。");return;}
            if(!prepared && !InlinePrompt.Ask("退出 GPT 账号？","将退出本机 Codex 中的「"+user.Name+"」。对话记录和草稿会保留。",null,"退出登录","取消"))return;
            if(user!=Current)return;
            Run(()=>{GptTransport.Logout(user);return null;},true);
        }
        internal void Reset(GptCredit card)
        {
            if(closed || Busy || isolated || Current==null || !Current.ChatGpt || !(Available>0))return;
            if(card!=null && (!Credits.Contains(card) || !card.Available))return;
            var user=Current;
            int before=Available.Value;
            if(!InlinePrompt.Ask("确认使用一张重置卡？","账号　"+user.Name+"　"+user.Email+"\n"+
                "将恢复此账号适用的套餐额度。使用后预计剩余 "+(before-1)+" 张。此操作无法撤销。",null,"确认重置","取消") ||
                user!=Current || Busy || closed || Available!=before)return;
            string request=Guid.NewGuid().ToString();
            Run(()=>{
                var response=GptTransport.Consume(user.SessionId,user.WorkspaceId,card==null?null:card.Id,request,user.UserId,user.Profile);
                switch(Conversation.Str(response,"outcome"))
                {
                    case "reset":
                    case "alreadyRedeemed":
                        return ResetHistory.Append(user,card,request)?"已使用一张重置卡。":"重置成功，未能保存本机记录。";
                    case "nothingToReset":return "当前无需重置额度。";
                    case "noCredit":return "没有可用的重置卡。";
                    default:return "未能确认重置结果，请先核对剩余额度。";
                }
            },false);
        }
        public void Dispose()
        {
            closed=true;StopWatching();CancelLogin();Changed=null;
        }
    }
}
