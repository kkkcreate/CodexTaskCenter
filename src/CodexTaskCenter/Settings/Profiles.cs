using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        sealed class Session
        {
            public JiraClient Client;
            public IssueFilter Filter;
            public string Key;
            public int Offset;
            public int PageSize;
            public string[] Terms;
            public bool Advanced;
        }
        readonly Dictionary<string,Session> sessions=new Dictionary<string,Session>();
        ComboBox ProfilePick {get{return UI<ComboBox>("ProfilePick");}}
        bool filling,editingProfile;
        static string Scope(LoginProfile profile){return profile.Identity;}
        string ProfileName(string scope)
        {
            if(scope=="local" || String.IsNullOrEmpty(scope))return "本地";
            var p=prefs.Accounts.FirstOrDefault(a=>Scope(a)==scope);
            if(p!=null && !String.IsNullOrWhiteSpace(p.Alias))return p.Alias;
            int split=scope.LastIndexOf('|');
            Uri parsed;
            if(split>0 && Uri.TryCreate(scope.Substring(0,split),UriKind.Absolute,out parsed))
                return parsed.Authority+parsed.AbsolutePath.TrimEnd('/')+" · "+scope.Substring(split+1);
            return scope.Replace("|"," · ");
        }
        string Origin(Entry e)
        {
            var issue=LinkedIssue(e);
            if(issue!=null)return module=="Mine" || String.IsNullOrEmpty(issue.Scope)?"":ProfileName(issue.Scope)+"   ·   ";
            var linked=book.All.FirstOrDefault(w=>w.Contains(e.DirectoryPath));
            if(linked!=null && linked.Scope!="local")return ProfileName(linked.Scope)+"   ·   ";
            var owned=chats.FirstOrDefault(k=>k.Value.ThreadId==e.Id && k.Key.StartsWith("jira:"));
            if(owned.Key!=null)
                foreach(var p in prefs.Accounts)
                    if(owned.Key.StartsWith("jira:"+Scope(p)+":",StringComparison.Ordinal))return ProfileName(Scope(p))+"   ·   ";
            return "";
        }
        void FillAccounts(LoginProfile target)
        {
            filling=true;
            ProfilePick.ItemsSource=prefs.Accounts.ToArray();
            ProfilePick.SelectedItem=target==null?null:prefs.Accounts.FirstOrDefault(x=>Scope(x)==Scope(target));
            filling=false;
            FillForm(target);
        }
        void FillForm(LoginProfile profile)
        {
            editingProfile=true;
            Box("Address").Text=profile==null?"":profile.Site??"";
            Box("Username").Text=profile==null?"":profile.User??"";
            Box("Nickname").Text=profile==null?"":profile.Alias??"";
            var password=UI<PasswordBox>("Password");
            password.Clear();
            try{if(profile!=null)password.Password=profile.Password();}
            catch(Exception){Say("此账号密码无法解密，请重新输入后保存。");}
            Flag("Remember").IsChecked=profile==null || !String.IsNullOrEmpty(profile.Secret);
            editingProfile=false;
            Btn("Forget").IsEnabled=ProfilePick.SelectedItem!=null;
            UpdateLoginState();
            if(settings)ChoosePresetAccount(profile==null?null:profile.Identity);
        }
        void UpdateLoginState()
        {
            string key=LoginProfile.Key(Box("Address").Text,Box("Username").Text);
            Btn("Connect").IsEnabled=!sessions.ContainsKey(key);
            Show("SaveProfile",!prefs.Accounts.Any(x=>x.Identity==key));
            Btn("Disconnect").IsEnabled=client!=null && key==client.Scope;
            Session active;
            var person=sessions.TryGetValue(key,out active)?active.Client.Self:null;
            Box("Username").ToolTip=person==null?null:person.Card;
            ProfilePick.ToolTip=person==null?(object)"选择已保存的 Jira 账号":person.Card;
        }
        LoginProfile FormProfile(out JiraClient api)
        {
            var pwd=UI<PasswordBox>("Password").Password;
            api=new JiraClient(Box("Address").Text,Box("Username").Text,pwd);
            var p=new LoginProfile{Site=api.Url,User=api.User,Alias=Box("Nickname").Text.Trim()};
            if(p.Alias!="" && prefs.Accounts.Any(x=>Scope(x)!=Scope(p) && String.Equals(p.Alias,x.Alias,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("此名称已使用，请设置不同的显示名称。");
            if(Flag("Remember").IsChecked==true)p.Remember(pwd);
            return p;
        }
        void UpdateSavedProfile(bool credential)
        {
            var saved=ProfilePick.SelectedItem as LoginProfile;
            if(!settings || closed || editingProfile || saved==null || saved.Identity!=LoginProfile.Key(Box("Address").Text,Box("Username").Text))return;
            var alias=Box("Nickname").Text.Trim();
            string previousAlias=saved.Alias,previousSecret=saved.Secret;
            bool previousAuto=prefs.AutoLogin;
            try
            {
                if(alias!="" && prefs.Accounts.Any(p=>p!=saved && String.Equals(alias,p.Alias,StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("此名称已被使用。");
                if(credential)
                {
                    var password=UI<PasswordBox>("Password").Password;
                    if(Flag("Remember").IsChecked!=true)saved.Secret=null;
                    else if(password.Length>0 && password!=saved.Password())saved.Remember(password);
                }
                if(alias==(saved.Alias??"") && saved.Secret==previousSecret)return;
                saved.Alias=alias;
                if(saved.Identity==prefs.Identity)
                {
                    prefs.Alias=alias;prefs.Secret=saved.Secret;
                    if(saved.Secret!=previousSecret)prefs.AutoLogin=!String.IsNullOrEmpty(saved.Secret) && sessions.ContainsKey(saved.Identity);
                }
                prefs.Save(prefsFile);
            }
            catch(Exception ex)
            {
                saved.Alias=previousAlias;saved.Secret=previousSecret;
                if(saved.Identity==prefs.Identity){prefs.Alias=previousAlias;prefs.Secret=previousSecret;prefs.AutoLogin=previousAuto;}
                Fail(ex);return;
            }
            filling=true;
            try{ProfilePick.Items.Refresh();ProfilePick.SelectedItem=saved;}
            finally{filling=false;}
            if(settings)ChoosePresetAccount(presetScope);
            else if(presetScope!=null)Label("PresetTitle").Text="Jira 项目预设   ·   "+ProfileName(presetScope);
            Account();Rebuild();
        }
        void SetupAccounts()
        {
            var password=UI<PasswordBox>("Password");
            Box("Address").TextChanged+=(s,e)=>{
                if(ProfilePick.SelectedItem==null || ((LoginProfile)ProfilePick.SelectedItem).Identity!=LoginProfile.Key(Box("Address").Text,Box("Username").Text))password.Clear();
                UpdateLoginState();
            };
            Box("Nickname").LostKeyboardFocus+=(s,e)=>UpdateSavedProfile(false);
            password.LostKeyboardFocus+=(s,e)=>UpdateSavedProfile(true);
            Flag("Remember").Click+=(s,e)=>UpdateSavedProfile(true);
            ProfilePick.DropDownOpened+=(s,e)=>UserItems(ProfilePick,x=>{
                Session session;
                return sessions.TryGetValue(((LoginProfile)x).Identity,out session)?session.Client.Self:null;
            });
            Box("Username").TextChanged+=(s,e)=>{password.Clear();UpdateLoginState();};
            ProfilePick.SelectionChanged+=(s,e)=>{if(!filling)FillForm(ProfilePick.SelectedItem as LoginProfile);};
            FillAccounts(prefs);
            Btn("AddProfile").Click+=(s,e)=>FillAccounts(null);
            Btn("AddSite").Click+=(s,e)=>{OpenLogin();FillAccounts(null);Box("Nickname").Focus();};
            Btn("AccountMenu").Click+=(s,e)=>AccountMenu();
            Btn("SaveProfile").Click+=(s,e)=>{
                try
                {
                    JiraClient api;
                    var p=FormProfile(out api);
                    prefs.SaveProfile(p);prefs.Save(prefsFile);
                    Account();FillAccounts(p);Rebuild();
                    Say("已保存 "+p+"。下次可以从 Jira 账号菜单直接连接。");
                }
                catch(Exception ex){Fail(ex);}
            };
            Btn("Forget").Click+=(s,e)=>{
                var p=ProfilePick.SelectedItem as LoginProfile;
                if(p==null)return;
                try
                {
                    if(!Ask(p+"\n移除本机保存的账号和密码，已连接的会话、工作区和任务不会被删除。","移除已保存账号"))return;
                    prefs.Forget(p.Site,p.User);prefs.Save(prefsFile);FillAccounts(null);Account();
                    Say("已清除本机保存的账号和密码。");
                }
                catch(Exception ex){Fail(ex);}
            };
            Btn("Disconnect").Click+=(s,e)=>Logout();
        }
        internal ContextMenu AccountChoices()
        {
            var menu=new ContextMenu{PlacementTarget=Btn("AccountMenu"),Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            menu.Style=(Style)Root.FindResource("workflowMenu");
            menu.MinWidth=Math.Min(360,Math.Max(226,Btn("AccountMenu").ActualWidth));
            menu.VerticalOffset=3;menu.HasDropShadow=true;
            var itemStyle=(Style)Root.FindResource("workflowItems");
            foreach(var key in sessions.Keys.Concat(prefs.Accounts.Select(Scope)).Distinct().ToArray())
            {
                string id=key;
                bool active=client!=null && id==client.Scope;
                var content=new DockPanel{MaxWidth=320};
                var mark=new TextBlock{Text=active?"\uE73E":sessions.ContainsKey(id)?"\uEA3B":"\uEA3A",FontFamily=new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),
                    Width=24,Foreground=Ink(active?"#0969BD":sessions.ContainsKey(id)?"#008568":"#68788B"),VerticalAlignment=VerticalAlignment.Center};
                content.Children.Add(mark);
                var names=new StackPanel();
                names.Children.Add(new TextBlock{Text=ProfileName(id),TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,Foreground=Ink(active?"#095AA6":"#20364D"),FontWeight=FontWeights.SemiBold});
                names.Children.Add(new TextBlock{Text=id.Replace("|"," · ")+(sessions.ContainsKey(id)?"":" · 未连接"),FontSize=11,Foreground=Ink("#63748A"),Margin=new Thickness(0,2,0,0),TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap});
                content.Children.Add(names);
                var row=new MenuItem{Header=content,Background=Ink(active?"#EAF3FF":"#FFFFFF"),Style=itemStyle,ToolTip=id.Replace("|","  ·  ")};
                row.Click+=async(s,e)=>await Activate(id);
                menu.Items.Add(row);
            }
            if(menu.Items.Count>0)menu.Items.Add(new Separator());
            var manage=new MenuItem{Header="＋   添加或管理账号",Style=itemStyle};
            manage.Click+=(s,e)=>{OpenLogin();FillAccounts(client==null?prefs:prefs.Accounts.FirstOrDefault(p=>Scope(p)==client.Scope));};
            menu.Items.Add(manage);
            if(client!=null)
            {
                var logout=new MenuItem{Header="↪    退出当前 Jira",Style=itemStyle,Foreground=Ink("#AB312A")};
                logout.Click+=(s,e)=>Logout();menu.Items.Add(logout);
            }
            return menu;
        }
        void AccountMenu(){AccountChoices().IsOpen=true;}
        void Account()
        {
            UpdateFilters();
            string name=client==null?"登录 Jira":ProfileName(client.Scope);
            Label("AccountState").Text=client==null?"Jira 账号":"已连接 "+sessions.Count+" 个 Jira   ·   当前 "+name;
            Label("AccountName").Text=client==null?"选择账号":name;
            UI<System.Windows.Shapes.Ellipse>("AccountDot").Fill=Ink(client==null?"#9BAEC0":"#008568");
            Btn("AccountMenu").ToolTip=client==null?"登录或切换 Jira":client.Display+" · "+client.Url+"\n在线账号 "+sessions.Count+" 个，点击切换";
            UpdateLoginState();
            Btn("Reload").IsEnabled=client!=null;
        }
        async void Logout()
        {
            if(client==null || Busy)return;
            try
            {
                var previousScope=client.Scope;
                sessions.Remove(previousScope);
                if(Scope(prefs)==previousScope){prefs.AutoLogin=false;prefs.Save(prefsFile);}
                client=null;version++;Reset();Mount(null);tickets.Clear();details.Clear();favourites.Clear();
                total=offset=0;filter=IssueFilter.Defaults().First();ResetFilters(true);Account();
                if(sessions.Count>0)await Activate(sessions.Keys.First());
                else {Module("Mine");OpenLogin();Say("已退出。未完成的对话和工作区仍保留。");}
            }
            catch(Exception ex){Fail(ex);}
        }
        async void ActivateDefault(){await Activate(Scope(prefs));}
        public async void AutoConnect()
        {
            if(!prefs.AutoLogin || String.IsNullOrEmpty(prefs.Secret) || client!=null || closed)return;
            if(!Planning){await Activate(Scope(prefs));return;}
            // 预登录不抢占用户正在编辑的计划或当前会话。
            try
            {
                var api=new JiraClient(prefs.Site,prefs.User,prefs.Password());
                await Task.Run(()=>api.Login());
                if(!closed && !sessions.ContainsKey(api.Scope) && prefs.Accounts.Any(p=>Scope(p)==api.Scope))
                {
                    sessions[api.Scope]=new Session{Client=api};
                    if(Planning)LoadSuggestions();
                }
            }
            catch(Exception){/* 打开 Jira 时允许用户重新登录。 */}
        }
        internal async Task Activate(string scope)
        {
            if(Busy)return;
            var p=prefs.Accounts.FirstOrDefault(x=>Scope(x)==scope);
            Busy=true;Root.IsEnabled=false;
            try
            {
                Session session;
                if(sessions.TryGetValue(scope,out session))
                {
                    if(p!=null){prefs.Choose(p);prefs.Save(prefsFile);FillAccounts(p);}
                    if(client==session.Client){Jira();return;}
                    Bind(session.Client);
                    await Reload();TableView();return;
                }
                OpenLogin();FillAccounts(p);
                if(p==null || String.IsNullOrEmpty(p.Secret))return;
                await Login();
            }
            catch(Exception ex){Fail(ex);}
            finally{Busy=false;Root.IsEnabled=true;}
        }
        async Task Login()
        {
            JiraClient candidate;
            var p=FormProfile(out candidate);
            if(sessions.ContainsKey(candidate.Scope))return;
            Say("正在登录 "+candidate.Url+" …");
            await Task.Run(()=>candidate.Login());
            if(closed)return;
            prefs.Choose(p);prefs.Save(prefsFile);FillAccounts(p);
            Bind(candidate);
            await Reload();
            TableView();
        }
        internal void Bind(JiraClient value)
        {
            if(client!=null)
            {
                var prev=sessions[client.Scope];
                prev.Filter=filter;prev.Key=jiraKey;prev.Offset=offset;prev.PageSize=RequestedSize;
                prev.Terms=new[]{UI<ComboBox>("FilterProject").Text,UI<ComboBox>("FilterType").Text,UI<ComboBox>("FilterStatus").Text,
                    UI<ComboBox>("FilterUser").Text,Box("FilterText").Text,UI<ComboBox>("Resolution").SelectedIndex.ToString()};
                prev.Advanced=UI<DockPanel>("AdvancedBar").Visibility==Visibility.Visible;
            }
            Session next;
            if(!sessions.TryGetValue(value.Scope,out next))sessions[value.Scope]=next=new Session();
            next.Client=value;
            Reset();Mount(null);client=value;details.Clear();tickets.Clear();
            ClosePresets();
            filter=next.Filter??IssueFilter.Defaults().First();offset=next.PageSize==RequestedSize?next.Offset:0;total=0;jiraKey=next.Key??"";
            favourites.Clear();ResetFilters(true);
            if(next.Terms!=null)
            {
                int i=0;
                foreach(string id in new[]{"FilterProject","FilterType","FilterStatus","FilterUser"})UI<ComboBox>(id).Text=next.Terms[i++];
                Box("FilterText").Text=next.Terms[4];
                UI<ComboBox>("Resolution").SelectedIndex=int.Parse(next.Terms[5]);
                Show("AdvancedBar",next.Advanced);Show("BasicBar",!next.Advanced);
            }
            Account();Module("Mine");
        }
    }
}
