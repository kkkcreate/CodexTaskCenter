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
            return entries.Any(e=>e.Status=="inProgress" || !String.IsNullOrWhiteSpace(e.Request) &&
                e.Request!="可能需要回复" && e.Status!="interrupted" && e.Status!="failed" && e.Status!="ready");
        }
    }
    sealed partial class ChatView
    {
        internal static bool ChangingGpt;
        internal static void AccountChanged()
        {
            // 下次发送时使用切换后的服务，已存在的对话文本和草稿不受影响。
            foreach(var view in views.ToArray())
            {
                if(!view.closed && !view.RunningTab && !view.Maintaining)view.ResetConnection();
            }
        }
    }

    sealed class GptController : IDisposable
    {
        readonly Func<bool> inUse;
        readonly bool isolated;
        GptSnapshot state=new GptSnapshot();
        DateTime refreshed;
        CancellationTokenSource login;
        bool closed;
        internal event Action Changed;
        internal bool Busy {get;private set;}
        internal bool LoggingIn {get{return login!=null;}}
        internal bool Loaded {get;private set;}
        internal string Message {get;private set;}
        internal GptIdentity Current {get{return state.Current;}}
        internal GptIdentity[] Accounts {get{return state.Accounts;}}
        internal GptLimit[] Limits {get{return state.Limits;}}
        internal GptSample[] Usage {get{return state.Usage;}}
        internal GptCredit[] Credits {get{return state.Credits;}}
        internal int? Available {get{return state.Available;}}
        internal bool SupportsSwitch {get{return state.SupportsSwitch;}}
        internal GptController(bool test,Func<bool> inUse){isolated=test;this.inUse=inUse;}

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
                if(String.IsNullOrWhiteSpace(user.ImageUrl))continue;
                var image=await Task.Run(()=>GptPortrait.Load(user.ImageUrl));
                if(closed || state!=data)return;
                if(image!=null){user.Photo=image;Notify();}
            }
        }
        // 敏感操作不自动重试。回执丢失时，只重新读取现状。
        async void Run(Func<string> action,bool switching,GptIdentity expected=null)
        {
            if(closed || isolated || Busy)return;
            await UpdateAccount(action,switching,expected,()=>Task.Run(()=>{
                var snapshot=GptTransport.Read<GptSnapshot>(GptSnapshot.Read);
                ResetHistory.Include(snapshot);
                return snapshot;
            }));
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
                if(switching)ChatView.AccountChanged();
                var next=await read();
                if(closed)return;
                if(expected!=null && (next.Current==null || next.Current.Id!=expected.Id) && String.IsNullOrEmpty(result))
                    result="登录已返回，但当前账号与所选账号不一致，请重新核对。";
                if(!switching && prior!=null && (next.Current==null || next.Current.Id!=prior.Id))ChatView.AccountChanged();
                state=next;
                Loaded=true;refreshed=DateTime.UtcNow;
                Message=String.Join(" ",new[]{result,state.Message}.Where(s=>!String.IsNullOrWhiteSpace(s)));
            }
            catch(Exception ex)
            {
                state=new GptSnapshot();Loaded=false;
                Message=String.Join(" ",new[]{result,Describe(ex)}.Where(s=>!String.IsNullOrWhiteSpace(s)));
            }
            finally
            {
                if(switching)ChatView.ChangingGpt=false;
                if(login!=null){login.Dispose();login=null;}
                Busy=false;Notify();
            }
            if(!closed && Loaded)Photos(state);
        }
        bool CanChange()
        {
            if(closed || isolated || Busy || ChatView.ChangingGpt)return false;
            if(!inUse())return true;
            InlinePrompt.Inform("暂时无法更换登录账号","还有对话在运行或等待操作。请先处理这些对话，再登录、切换或退出账号。");
            return false;
        }
        static void OpenUrl(string url)
        {
            if(!GptTransport.IsLoginUrl(url))throw new IOException("无法确认登录地址，请重新登录。");
            try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
            catch(Exception){throw new IOException("无法打开系统浏览器，请检查默认浏览器后重试。");}
        }
        internal void Login()
        {
            if(!CanChange())return;
            bool add=Current!=null && SupportsSwitch;
            if(Current!=null && !add && (!InlinePrompt.Ask("使用其他账号登录？","登录成功后，本机 Codex 将使用新账号。已有对话和草稿会保留。",null,"继续登录","取消") || !CanChange()))return;
            login=new CancellationTokenSource();
            var stop=login.Token;
            Run(()=>{
                if(add)GptTransport.Add(true,OpenUrl,stop);
                else GptTransport.Login(OpenUrl,stop);
                return null;
            },true);
        }
        internal void Switch(GptIdentity target)
        {
            if(!SupportsSwitch || target==null || !Accounts.Contains(target) || target==Current || !CanChange())return;
            login=new CancellationTokenSource();
            var stop=login.Token;
            Run(()=>{GptTransport.Switch(target.SessionId,target.WorkspaceId,OpenUrl,stop);return null;},true,target);
        }
        internal void CancelLogin(){if(login!=null)login.Cancel();}
        internal void Logout()
        {
            var user=Current;
            if(user==null || !CanChange())return;
            if(!user.ChatGpt){InlinePrompt.Inform("由外部服务管理","请在配置该登录方式的服务中退出。");return;}
            if(!InlinePrompt.Ask("退出 GPT 账号？","将退出本机 Codex 中的「"+user.Name+"」。对话记录和草稿会保留。",null,"退出登录","取消") ||
               user!=Current || !CanChange())return;
            Run(()=>{GptTransport.Logout(user.SessionId,user.WorkspaceId,user.UserId);return null;},true);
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
                var response=GptTransport.Consume(user.SessionId,user.WorkspaceId,card==null?null:card.Id,request,user.UserId);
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
            closed=true;CancelLogin();Changed=null;
        }
    }
}
