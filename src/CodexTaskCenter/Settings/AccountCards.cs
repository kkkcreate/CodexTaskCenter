using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        LoginProfile editingAccount;
        bool updatingSettingsAccounts;
        LoginProfile ProfileFor(string scope)
        {
            var saved=prefs.Accounts.FirstOrDefault(x=>x.Identity==scope);
            if(saved!=null)return saved;
            Session session;
            if(scope==null || !sessions.TryGetValue(scope,out session))return null;
            return new LoginProfile{Site=session.Client.Url,User=session.Client.User};
        }
        LoginProfile DefaultProfile()
        {
            return ProfileFor(client==null?prefs.Identity:client.Scope)??prefs.Accounts.FirstOrDefault()??ProfileFor(sessions.Keys.FirstOrDefault());
        }
        void SetupSettingsNavigation()
        {
            SetupSoftwareUpdates();
            var tabs=UI<WrapPanel>("SettingsTabs");
            foreach(var tab in tabs.Children.OfType<RadioButton>())
                tab.Checked+=(s,e)=>SelectSettingsPage((string)tab.Tag);
            tabs.SizeChanged+=(s,e)=>{
                if(!e.WidthChanged)return;
                double width=e.NewSize.Width;
                foreach(var tab in tabs.Children.OfType<RadioButton>())
                {
                    tab.FontSize=width<505?12:width<620?13:14;
                    tab.Margin=new Thickness(0,0,tab.Name=="SoftwareTab"?0:width<435?7:width<550?14:24,0);
                }
                bool compact=width<590;
                foreach(var name in new[]{"ImportSettings","ExportSettings","ShareSettings"})
                {
                    Show(name+"Label",!compact);
                    Btn(name).Padding=new Thickness(compact?7:11,0,compact?7:11,0);
                }
                Show("PresetCount",width>=550);
            };
            UI<StackPanel>("GeneralForm").SizeChanged+=(s,e)=>{
                if(!e.WidthChanged)return;
                double width=e.NewSize.Width;
                foreach(string name in new[]{"MinimizeMode","CloseMode"})
                {
                    var mode=UI<ComboBox>(name);
                    DockPanel.SetDock(mode,width<415?Dock.Bottom:Dock.Right);
                    mode.Width=width<415?Double.NaN:width<620?145:178;
                    mode.Margin=width<415?new Thickness(0,9,0,0):new Thickness(14,0,0,0);
                }
                var actions=UI<StackPanel>("RootActions");
                DockPanel.SetDock(actions,width<560?Dock.Bottom:Dock.Right);
                actions.Margin=width<560?new Thickness(0,10,0,0):new Thickness(10,0,0,0);
            };
            var picker=UI<ComboBox>("SettingsAccount");
            picker.SelectionChanged+=(s,e)=>{
                var scope=picker.SelectedValue as string;
                if(updatingSettingsAccounts || !settings || scope==null || editingAccount!=null && editingAccount.Identity==scope)return;
                FillAccounts(ProfileFor(scope));
            };
            Btn("DeleteProfile").Click+=(s,e)=>{if(editingAccount!=null)DeleteAccount(editingAccount);};
            UI<DockPanel>("JenkinsSettings").SizeChanged+=(s,e)=>{
                if(e.HeightChanged)UI<ScrollViewer>("JenkinsServers").MaxHeight=Math.Max(50,e.NewSize.Height*.32);
            };
            AlignSettingsHeader("PresetHeader","PresetScroll","Mappings");
            AlignSettingsHeader("JenkinsHeader","JenkinsJobs","JenkinsMappings");
        }
        void AlignSettingsHeader(string name,string viewer,string list)
        {
            var header=UI<StackPanel>(name);
            var scroll=UI<ScrollViewer>(viewer);
            var rows=UI<StackPanel>(list);
            SizeChangedEventHandler align=(s,e)=>header.Margin=new Thickness(0,0,Math.Max(0,scroll.ActualWidth-rows.ActualWidth),0);
            scroll.SizeChanged+=align;
            rows.SizeChanged+=align;
        }
        void SelectSettingsPage(string page)
        {
            var tabs=UI<WrapPanel>("SettingsTabs").Children.OfType<RadioButton>();
            var selectedTab=tabs.First(t=>(string)t.Tag==page);
            if(!selectedTab.IsEnabled){SelectSettingsPage("AccountPage");return;}
            if(selectedTab.IsChecked!=true){selectedTab.IsChecked=true;return;}
            if(page!="AccountPage" && hideAccountPassword!=null)hideAccountPassword();
            foreach(var tab in tabs)Show((string)tab.Tag,tab==selectedTab);
            Show("AccountContext",page!="General" && page!="GptSettingsHost" && page!="SoftwarePage");
            if(page=="SoftwarePage" && !updateChecked)CheckUpdate();
            if(page=="GptSettingsHost")
            {
                if(gptPage==null)UI<Border>("GptSettingsHost").Child=gptPage=new GptAccountPage(gpt);
                gptPage.Activate();
            }
            var scroll=Root.FindName(page) as ScrollViewer;
            if(scroll!=null)scroll.ScrollToTop();
            if(page=="DeliverySection")RefreshDeliveryScopes();
        }
        void FillAccounts(LoginProfile target)
        {
            var profile=target==null?null:ProfileFor(target.Identity);
            if(profile==null && target==prefs)profile=DefaultProfile();
            bool changed=profile==null || editingAccount==null || editingAccount.Identity!=profile.Identity;
            if(hideAccountPassword!=null)hideAccountPassword();
            editingAccount=profile;
            FillForm(profile);
            if(!settings)return;
            RefreshSettingsAccounts();
            if(changed)Box("PresetSearch").Clear();
            string scope=profile==null?null:profile.Identity;
            OpenPresets(scope);
            LoadJenkins(scope);
            if(UI<RadioButton>("DeliveryTab").IsChecked==true)RefreshDeliveryScopes();
        }
        void RefreshSettingsAccounts()
        {
            // 选择只影响设置页，不登录、不切换当前工单和会话。
            string scope=editingAccount==null?null:editingAccount.Identity;
            var picker=UI<ComboBox>("SettingsAccount");
            var choices=prefs.Accounts.Select(p=>p.Identity).Concat(sessions.Keys).Distinct().Select(key=>{
                var profile=ProfileFor(key);
                return new{Scope=key,Name=String.IsNullOrWhiteSpace(profile.Alias)?profile.User:profile.Alias,
                    Detail=profile.User+" · "+profile.Site,Color=Ink(sessions.ContainsKey(key)?"#008568":"#9BAEC0")};
            }).ToList();
            updatingSettingsAccounts=true;
            try
            {
                picker.ItemsSource=choices;
                picker.SelectedValue=scope;
            }
            finally{updatingSettingsAccounts=false;}
            Show("SettingsAccount",choices.Count>0);
            var status=Label("SettingsServer");
            status.Text=scope==null?"尚未添加 Jira 账号":(sessions.ContainsKey(scope)?"已连接":"未连接")+"   ·   "+editingAccount.Site;
            status.ToolTip=scope==null?null:editingAccount.ToString();
            Show("DeleteProfile",scope!=null);
            AutomationProperties.SetName(Btn("DeleteProfile"),"删除账号 "+ProfileName(scope));
        }
        bool UsesAccount(string scope,string thread,string folder,IssueLink issue=null)
        {
            // 旧对话的标题和工单号可能在不同站点重复，只认可明确的账号关联或实际使用的工作树。
            IssueLink saved;
            if(!String.IsNullOrEmpty(thread) && prefs.IssueChats.TryGetValue(thread,out saved) && saved!=null)issue=saved;
            if(issue!=null && issue.Scope==scope)return true;
            return book.All.Any(w=>w.Scope==scope && (
                !w.Removed && (w.Contains(folder) || !String.IsNullOrEmpty(thread) && w.ThreadId==thread) ||
                w.AddedTrees.Any(t=>!t.Removed && t.Issue==w.Match && Worktrees.ExtraWorkspace(w,t).Contains(folder))));
        }
        bool AccountInUse(string scope)
        {
            if(treeTasks.Values.Any(t=>t.Running && (t.Entry.Issue!=null && t.Entry.Issue.Scope==scope ||
                t.Work!=null && t.Work.Scope==scope)))return true;
            // 账号页的筛选不影响后台对话。已结束的普通问句只产生提示，不代表仍在等待用户操作。
            var entries=shell==null?latest:shell.SessionEntries(latest);
            var active=entries.Where(e=>e.Status=="inProgress" || !String.IsNullOrWhiteSpace(e.Request) &&
                e.Request!="可能需要回复" && e.Status!="failed" && e.Status!="interrupted" && e.Status!="ready").ToList();
            if(active.Any(e=>UsesAccount(scope,e.Id,e.DirectoryPath,e.Issue)))return true;
            // 首条消息发送和排队时可能尚无线程编号，直接检查页签绑定的账号和工作区。
            foreach(var view in chats.Values.Concat(new[]{current}).Distinct())
            {
                if(view==null || !view.RunningTab && !view.PreparingTree &&
                    (view.ThreadId==null || !active.Any(e=>e.Id==view.ThreadId)))continue;
                var work=view.IssueWorkspace;
                if(view.DraftScope==scope || work!=null && work.Scope==scope || UsesAccount(scope,view.ThreadId,view.Folder))return true;
            }
            return false;
        }
        bool CanDeleteAccount(string scope)
        {
            if(closed)return false;
            if(AccountInUse(scope))
            {
                InlinePrompt.Inform("暂时无法删除账号","「"+ProfileName(scope)+"」仍有对话正在进行。请先结束相关对话，再删除此账号。");
                return false;
            }
            if(Busy){ReportResult("上一项操作尚未结束，请稍后再删除账号。",true);return false;}
            return true;
        }
        void DeleteAccount(LoginProfile profile)
        {
            string scope=profile.Identity;
            if(!CanDeleteAccount(scope))return;
            if(!InlinePrompt.Ask("删除此 Jira 账号？",profile+"\n\n将断开此账号，删除本机保存的登录信息、今日推荐来源、开发完成状态和项目预设。保留 Jira 服务器数据、计划、对话和工作区。",null,"删除","取消",danger:true))return;
            // 确认框打开期间仍会刷新对话，也可能开始发送排队的消息。
            if(!CanDeleteAccount(scope))return;
            try
            {
                prefs.Forget(profile,prefsFile);
                DisconnectAccount(scope);
                if(editingAccount!=null && editingAccount.Identity!=scope)FillAccounts(editingAccount);
                else FillAccounts(DefaultProfile());
                Account();Rebuild();
            }
            catch(Exception ex){Fail(ex);}
        }
        void DisconnectAccount(string scope)
        {
            sessions.Remove(scope);
            if(suggestionSource!=null && suggestionSource.Scope==scope)
            {
                suggestionGeneration++;suggestionSource=null;suggestions=null;suggestionLoading=false;
            }
            if(client==null || client.Scope!=scope)return;
            client=null;Reset();Mount(null);tickets.Clear();details.Clear();favourites.Clear();
            total=offset=0;filter=IssueFilter.Defaults().First();ResetFilters();
            // 清理当前连接后仍留在设置页，不触发其他账号登录。
            OpenLogin();
        }
    }
}
