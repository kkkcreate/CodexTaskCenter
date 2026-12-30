using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal static ChatView[] SwitchingTasks()
        {
            return views.Where(v=>!v.closed && (v.Busy || v.Maintaining || v.sending || v.queuedTurn!=null)).ToArray();
        }
        internal string SwitchLabel
        {
            get
            {
                string name=ticket!=null?ticket.Key:source!=null?source.Title:null;
                return (String.IsNullOrWhiteSpace(name)?"当前对话":name)+" · "+(reviewingDelivery?"AI 审查":"进行中");
            }
        }
        internal void StopForSwitch()
        {
            if(closed)return;
            if(queuedTurn!=null){RestoreQueue();UpdateComposer();}
            if(reviewingDelivery)StopReview();
            else if(treeStop!=null)treeStop.Cancel();
            else if(maintenance!=null)maintenance.Interrupt();
            else if(Busy && !ExternalReadOnly)PauseConversation();
        }
        void WatchAccount(Conversation agent)
        {
            if(GptAccount==null)return;
            int version=GptAccount.Version;
            agent.AccountUpdated=GptAccount.ExternalChange;
            agent.AccountFailure=error=>{if(GptAccount.Version==version)GptAccount.Failed(error);};
        }
    }
    sealed partial class GptController
    {
        ApiProfiles keys=new ApiProfiles();
        string keyPath;
        GptIdentity native;
        bool keyReadFailed,preparing;
        void LoadKeys()
        {
            keyPath=Path.Combine(Store.SettingsDir,"api-profiles.bin");
            try{keys=ApiProfiles.Load(keyPath);ApiProfile.Selected=keys.Current;}
            catch(Exception){keyReadFailed=true;}
        }
        void SetKeys(ApiProfile active,ApiProfile add=null,ApiProfile remove=null)
        {
            if(keyReadFailed)throw new IOException("无法读取本机密钥记录，已保留原文件。");
            var next=new ApiProfiles{Items=keys.Items.ToList(),Active=active==null?null:active.Id};
            if(remove!=null && add!=null)next.Items[next.Items.IndexOf(remove)]=add;
            else if(remove!=null)next.Items.Remove(remove);
            else if(add!=null)next.Items.Add(add);
            next.Save(keyPath);
            keys=next;
            ApiProfile.Selected=next.Current;
        }
        static GptSnapshot ReadProfile(ApiProfile profile,GptSnapshot recent,bool validate=false)
        {
            var data=GptTransport.Read<GptSnapshot>(call=>GptSnapshot.Read(call,recent,validate),profile);
            if(data.Current==null || !data.Current.ChatGpt)throw new InvalidLoginException();
            if(!String.IsNullOrEmpty(profile.User) && profile.User!=data.Current.UserId ||
                !String.IsNullOrEmpty(profile.Workspace) && profile.Workspace!=data.Current.WorkspaceId)
                throw new IOException("该账号的身份或工作区已变化，请重新登录。");
            if(!data.ReusedUsage)ResetHistory.Include(data);
            return data;
        }
        GptSnapshot WithKeys(GptSnapshot info)
        {
            native=info.Current;
            if(keyReadFailed)throw new IOException("无法读取本机账号，已暂停发送。请检查当前 Windows 用户和账号文件。");
            if(keys.Items.Count==0)return info;
            var all=info.Accounts.ToList();
            if(native!=null && !all.Any(x=>x.Id==native.Id))all.Insert(0,native);
            var active=keys.Current;
            foreach(var item in keys.Items)
            {
                var account=item.Identity();
                if(item==active)
                {
                    var selected=new GptSnapshot();
                    if(item.Chat)
                    {
                        try
                        {
                            selected=ReadProfile(item,null);
                            account=selected.Current;account.Profile=item;account.Id=item.Provider;
                        }
                        catch(InvalidLoginException){selected.Message="此账号登录已失效，请切换账号或重新登录。";}
                        catch(IOException){selected.Message="暂时无法核对登录状态，已保留当前账号。";}
                    }
                    selected.Current=account;
                    selected.SupportsSwitch=info.SupportsSwitch;
                    info=selected;
                }
                all.Add(account);
            }
            info.Accounts=all.ToArray();
            return info;
        }
        internal List<GptIdentity> OrderedAccounts()
        {
            var list=Accounts.Where(u=>u!=null && (Current==null || u.Id!=Current.Id) &&
                (options==null || !options.GptHiddenAccounts.Contains(BackupId(u)))).OrderBy(u=>{
                    int rank=options==null?-1:options.GptBackups.IndexOf(BackupId(u));
                    return rank<0?Int32.MaxValue:rank;
                }).ToList();
            if(Current!=null)list.Insert(0,Current);
            return list;
        }
        internal void MoveAccount(GptIdentity user,int delta)
        {
            if(Busy || preparing || options==null || user==Current || delta==0)return;
            var list=OrderedAccounts();
            int index=list.IndexOf(user),next=index+delta;
            if(index<0 || next<(Current==null?0:1) || next>=list.Count)return;
            list.RemoveAt(index);list.Insert(next,user);
            var before=options.GptBackups;
            options.GptBackups=list.Select(BackupId).Where(x=>x!=null).Distinct().ToList();
            try{persist();Message=null;}
            catch(Exception){options.GptBackups=before;Message="未保存账号顺序，请重试。";}
            Notify();
        }
        internal void Forget(GptIdentity user)
        {
            if(user==null || user==Current || Busy || options==null || !Accounts.Contains(user) || BackupId(user)==null)return;
            if(!InlinePrompt.Ask("保存进度并移除「"+user.Name+"」？",
                "将终止使用此账号的会话，并先保存工作流进度。仅移除任务中心保存的账号信息和对应密钥，不会注销服务端账号、退出其他软件或删除对话。",
                null,"保存并移除","取消",null,true) ||
                Busy || !Accounts.Contains(user) || user==Current)return;
            if(saveWorkflow!=null && !saveWorkflow())
            {
                Message="工作流进度保存失败，未移除账号。";Notify();return;
            }
            ForgetRecord(user);
        }
        internal void ForgetRecord(GptIdentity user)
        {
            if(user==null || user==Current || Busy || !Accounts.Contains(user) || options==null)return;
            var id=BackupId(user);
            if(id==null)return;
            var order=options.GptBackups;
            var hidden=options.GptHiddenAccounts;
            try
            {
                options.GptBackups=order.Where(s=>s!=id).ToList();
                if(user.Profile==null)options.GptHiddenAccounts=hidden.Concat(new[]{id}).Distinct().ToList();
                persist();
                if(user.Profile!=null){user.Profile.ForgetLogin();SetKeys(keys.Current,null,user.Profile);}
                state.Accounts=Accounts.Where(a=>a!=user).ToArray();
                Message="已移除任务中心的账号记录。";
            }
            catch(Exception){options.GptBackups=order;options.GptHiddenAccounts=hidden;Message="移除失败，请刷新账号后再试。";}
            Notify();
        }
        internal bool CanUse(GptIdentity account)
        {
            return account!=null && account!=Current && BackupId(account)!=null &&
                (account.Profile!=null || native!=null && native.Id==account.Id ||
                 account.ChatGpt && SupportsSwitch && (Current==null || Current.SessionId!=account.SessionId));
        }
        internal bool MaySend {get{return !keyReadFailed && !preparing && !needsCheck;}}
#if TEST
        internal Func<string,bool> PreviewChoice;
        internal Task<bool> CheckSwitchChoice(){return PrepareSwitch("模拟账号");}
#endif
        async Task<bool> PrepareSwitch(string name)
        {
            if(closed || Busy || preparing || ChatView.ChangingGpt)return false;
            if(!inUse())return true;
#if TEST
            if(isolated && PreviewChoice==null)return false;
#endif
            var active=ChatView.SwitchingTasks();
            var labels=String.Join("\n",active.Take(5).Select(v=>v.SwitchLabel));
            if(active.Length>5)labels+="\n另有 "+(active.Length-5)+" 项";
            var original=Current;
            bool confirmed;
            var detail="将切换至「"+name+"」。当前账号的会话会终止，工作流进度会先保存。已执行的操作不会撤销，切换成功后请在原对话继续。"+
                (String.IsNullOrWhiteSpace(labels)?"":"\n\n"+labels);
#if TEST
            if(isolated)confirmed=PreviewChoice(labels);
            else
#endif
            confirmed=InlinePrompt.Ask("保存进度并切换账号？",detail,null,"保存并切换","取消");
            if(!confirmed || closed || Busy || original!=Current || ChatView.ChangingGpt ||
                ChatView.SwitchingTasks().Except(active).Any())return false;
            preparing=ChatView.ChangingGpt=true;
            try
            {
                if(saveWorkflow!=null && !saveWorkflow())
                {
                    ReportAccount("工作流进度保存失败，未切换账号。请检查本地存储后重试。");
                    return false;
                }
                foreach(var view in active)view.StopForSwitch();
                for(int n=0;n<100 && !closed && ChatView.SwitchingTasks().Length>0;n++)await Task.Delay(120);
                if(!closed && original==Current)return true;
                ReportAccount("未能确认所有任务都已停止，未切换账号。请检查任务状态。");
                return false;
            }
            catch(Exception){ReportAccount("有任务无法停止，未切换账号。");return false;}
            finally{preparing=ChatView.ChangingGpt=false;}
        }
        // 只有明确的登录失效允许进入重新授权，网络故障或自动切换都不能触发浏览器。
        internal static GptSnapshot ValidateChat(Func<GptSnapshot> read,bool automatic,Action authorize)
        {
            try{return read();}
            catch(InvalidLoginException)
            {
                if(automatic)throw;
                authorize();
                return read();
            }
        }
        void SelectAccount(GptIdentity before,GptIdentity target,bool automatic,System.Threading.CancellationToken stop)
        {
            if(target.Profile!=null)
            {
                if(!keys.Items.Contains(target.Profile))throw new IOException("此账号记录已移除，请刷新后再试。");
                if(target.Profile.Chat)
                {
                    var snapshot=ValidateChat(()=>ReadProfile(target.Profile,null,true),automatic,
                        ()=>GptTransport.Login(OpenUrl,stop,target.Profile));
                    if(automatic && snapshot.Limits.Any(l=>l.Remaining<=0))throw new IOException("备用账号额度已用完，暂停自动切换。");
                }
                else target.Profile.Verify(automatic);
                stop.ThrowIfCancellationRequested();
                SetKeys(target.Profile);return;
            }
            if(native==null || native.Id!=target.Id)
            {
                if(automatic)GptTransport.UseBackup(native??before,target);
                else GptTransport.Switch(target.SessionId,target.WorkspaceId,OpenUrl,stop);
            }
            else
            {
                Func<GptSnapshot> inspect=()=>{
                    var account=GptTransport.Read<GptSnapshot>(call=>GptSnapshot.Read(call,null,true));
                    if(account.Current==null)throw new InvalidLoginException();
                    return account;
                };
                var check=target.ChatGpt?ValidateChat(inspect,automatic,()=>GptTransport.Login(OpenUrl,stop)):inspect();
                if(!SameLogin(target,check.Current))throw new IOException("本机登录已变化，请刷新后再试。");
                if(automatic && check.Limits.Any(l=>l.Remaining<=0))throw new IOException("该账号暂时没有可用额度。");
            }
            if(keys.Current!=null)SetKeys(null);
        }
    }
}
