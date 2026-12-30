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
            public DateTime NextAssignments;
            public bool CheckingAssignments;
            public IssueFilter Filter;
            public string Key;
            public int Offset;
            public int PageSize;
            public FilterOption[][] Terms;
            public string Keyword;
        }
        readonly Dictionary<string,Session> sessions=new Dictionary<string,Session>();
        bool editingProfile;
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
            if(issue!=null)return String.IsNullOrEmpty(issue.Scope)?"":ProfileName(issue.Scope)+"   ·   ";
            var linked=book.All.FirstOrDefault(w=>w.Contains(e.DirectoryPath));
            if(linked!=null && linked.Scope!="local")return ProfileName(linked.Scope)+"   ·   ";
            var owned=chats.FirstOrDefault(k=>k.Value.ThreadId==e.Id && k.Key.StartsWith("jira:"));
            if(owned.Key!=null)
                foreach(var p in prefs.Accounts)
                    if(owned.Key.StartsWith("jira:"+Scope(p)+":",StringComparison.Ordinal))return ProfileName(Scope(p))+"   ·   ";
            return "";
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
            catch(Exception ex){ReportError("无法解密密码，请重新输入后保存",ex);}
            Flag("Remember").IsChecked=profile==null || !String.IsNullOrEmpty(profile.Secret);
            editingProfile=false;
            UpdateLoginState();
        }
        void UpdateLoginState()
        {
            string key=LoginProfile.Key(Box("Address").Text,Box("Username").Text);
            bool online=sessions.ContainsKey(key);
            Btn("Connect").IsEnabled=!online;
            Show("Connect",!online);
            Show("SaveProfile",!prefs.Accounts.Any(x=>x.Identity==key));
            Show("Disconnect",online && editingAccount!=null && key==editingAccount.Identity);
            if(settings && !editingProfile)
            {
                bool saved=editingAccount!=null && key==editingAccount.Identity;
                UI<RadioButton>("PresetsTab").IsEnabled=UI<RadioButton>("JenkinsTab").IsEnabled=saved;
                Show("AccountRecommendation",saved);
                if(!saved && (UI<RadioButton>("PresetsTab").IsChecked==true || UI<RadioButton>("JenkinsTab").IsChecked==true))
                    SelectSettingsPage("AccountPage");
            }
            Session active;
            var person=sessions.TryGetValue(key,out active)?active.Client.Self:null;
            PersonCard.Set(Box("Username"),person);
        }
        LoginProfile FormProfile(out JiraClient api)
        {
            return CreateProfile(Box("Address").Text,Box("Username").Text,UI<PasswordBox>("Password").Password,
                Box("Nickname").Text,Flag("Remember").IsChecked==true,out api);
        }
        LoginProfile CreateProfile(string address,string user,string pwd,string alias,bool remember,out JiraClient api)
        {
            api=new JiraClient(address,user,pwd);
            var p=new LoginProfile{Site=api.Url,User=api.User,Alias=alias.Trim()};
            if(p.Alias!="" && prefs.Accounts.Any(x=>Scope(x)!=Scope(p) && String.Equals(p.Alias,x.Alias,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("此名称已使用，请设置不同的显示名称。");
            if(remember)p.Remember(pwd);
            return p;
        }
        async Task AddAccount()
        {
            var dialog=new ConfigDialog(Root,"添加 Jira 账号","保存账号",460);
            var alias=dialog.Field("自定义名称",new TextBox{Name="NewNickname",MaxLength=40});
            var address=dialog.Field("Jira 站点地址",new TextBox{Name="NewAddress"});
            var user=dialog.Field("用户名",new TextBox{Name="NewUsername"});
            var password=new PasswordBox{Name="NewPassword"};
            var container=new Grid();
            container.Children.Add(password);
            PasswordEye(container,password,null,null);
            dialog.Field("密码",container);
            var remember=new CheckBox{Content="在这台电脑记住密码",IsChecked=true,Margin=new Thickness(0,12,0,0)};
            dialog.Fields.Children.Add(remember);
            var connect=new Button{Content="登录并同步",Margin=new Thickness(0)};
            dialog.Extras.Children.Add(connect);
            LoginProfile profile=null;
            JiraClient candidate=null;
            bool connected=false;
            Action validate=()=>{
                profile=CreateProfile(address.Text,user.Text,password.Password,alias.Text,remember.IsChecked==true,out candidate);
                if(ProfileFor(profile.Identity)!=null)throw new ArgumentException("此站点和用户名已添加，请在原账号中修改。");
            };
            dialog.Apply=()=>{validate();return true;};
            connect.Click+=async (s,e)=>{
                try
                {
                    validate();
                    dialog.Fields.IsEnabled=connect.IsEnabled=dialog.Submit.IsEnabled=false;
                    dialog.Status("正在连接 Jira…",false);
                    await Task.Run(()=>candidate.Login());
                    if(!dialog.IsVisible || closed)return;
                    connected=true;
                    dialog.DialogResult=true;
                }
                catch(Exception ex){if(dialog.IsVisible)dialog.Status(ex.Message);}
                finally{dialog.Fields.IsEnabled=connect.IsEnabled=dialog.Submit.IsEnabled=true;}
            };
            dialog.Loaded+=(s,e)=>alias.Focus();
            if(dialog.ShowDialog()!=true || closed)return;
            if(connected){await CompleteLogin(profile,candidate);return;}
            prefs.SaveProfile(profile);prefs.Save(prefsFile);
            if(!settings)OpenLogin();
            SelectSettingsPage("AccountPage");
            Account();FillAccounts(profile);Rebuild();
        }
        void UpdateSavedProfile(bool credential)
        {
            var saved=editingAccount;
            if(!settings || closed || editingProfile || saved==null || !prefs.Accounts.Contains(saved) || saved.Identity!=LoginProfile.Key(Box("Address").Text,Box("Username").Text))return;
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
            if(previousAlias!=alias)RefreshSettingsAccounts();
            Account();Rebuild();
        }
        Action hideAccountPassword;
        // 明文只在当前输入框主动展开时存在。切换账号、离开窗口或切换分类后立即清空。
        void PasswordEye(Grid field,PasswordBox password,Func<string> saved,Action changed)
        {
            field.Height=36;
            password.Padding=new Thickness(9,0,36,0);
            password.VerticalContentAlignment=VerticalAlignment.Center;
            var plain=new TextBox{Padding=password.Padding,MaxLength=password.MaxLength,IsUndoEnabled=false,
                VerticalContentAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed,ContextMenu=null};
            var icon=new System.Windows.Shapes.Path{Width=18,Height=18,Stroke=Ink("#64758B"),StrokeThickness=1.5,
                StrokeStartLineCap=System.Windows.Media.PenLineCap.Round,StrokeEndLineCap=System.Windows.Media.PenLineCap.Round};
            var eye=new Button{Content=icon,Width=28,Height=28,Padding=new Thickness(0),Margin=new Thickness(0,0,4,0),
                HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Background=System.Windows.Media.Brushes.Transparent};
            field.Children.Add(plain);field.Children.Add(eye);
            bool syncing=false,showing=false;
            Action<bool> set=value=>{
                if(syncing)return;
                syncing=true;
                try
                {
                    string text=value?password.Password:"";
                    if(value && text=="" && saved!=null)text=saved()??"";
                    showing=value;
                    plain.Text=text;
                    password.Visibility=value?Visibility.Collapsed:Visibility.Visible;
                    plain.Visibility=value?Visibility.Visible:Visibility.Collapsed;
                    icon.Data=System.Windows.Media.Geometry.Parse("M1 9 Q9 -3 17 9 Q9 21 1 9 Z M11.7 9 A2.7 2.7 0 1 1 6.3 9 A2.7 2.7 0 1 1 11.7 9"+(value?" M2 2 L16 16":""));
                    System.Windows.Automation.AutomationProperties.SetName(eye,value?"隐藏密码":"显示密码");
                }
                finally{syncing=false;}
            };
            set(false);
            if(field.Name=="PasswordField")hideAccountPassword=()=>set(false);
            eye.Click+=(s,e)=>{
                try{set(!showing);if(showing){plain.Focus();plain.CaretIndex=plain.Text.Length;}else password.Focus();}
                catch(Exception ex){set(false);ReportError("无法显示保存的凭据",ex);}
            };
            plain.TextChanged+=(s,e)=>{
                if(!showing || syncing)return;
                syncing=true;
                try{password.Password=plain.Text;}finally{syncing=false;}
            };
            password.PasswordChanged+=(s,e)=>{if(showing && !syncing)set(false);};
            field.IsKeyboardFocusWithinChanged+=(s,e)=>{
                if(!(bool)e.NewValue){set(false);if(changed!=null)changed();}
            };
            Window window=null;
            EventHandler hide=(s,e)=>set(false);
            field.Loaded+=(s,e)=>{window=Window.GetWindow(field);if(window!=null)window.Deactivated+=hide;};
            field.Unloaded+=(s,e)=>{if(window!=null)window.Deactivated-=hide;window=null;set(false);};
            field.IsVisibleChanged+=(s,e)=>{if(!(bool)e.NewValue)set(false);};
        }
        void SetupAccounts()
        {
            SetupSettingsNavigation();
            var password=UI<PasswordBox>("Password");
            Box("Address").TextChanged+=(s,e)=>{
                if(editingAccount==null || editingAccount.Identity!=LoginProfile.Key(Box("Address").Text,Box("Username").Text))password.Clear();
                UpdateLoginState();
            };
            Box("Nickname").LostKeyboardFocus+=(s,e)=>UpdateSavedProfile(false);
            PasswordEye(UI<Grid>("PasswordField"),password,null,()=>UpdateSavedProfile(true));
            Flag("Remember").Click+=(s,e)=>UpdateSavedProfile(true);
            Box("Username").TextChanged+=(s,e)=>{password.Clear();UpdateLoginState();};
            FillAccounts(prefs);
            Job("AddProfile",AddAccount);
            Job("AddSite",AddAccount);
            Btn("AccountMenu").Click+=(s,e)=>AccountMenu();
            Btn("SaveProfile").Click+=(s,e)=>{
                try
                {
                    JiraClient api;
                    var p=FormProfile(out api);
                    prefs.SaveProfile(p);prefs.Save(prefsFile);
                    Account();FillAccounts(p);Rebuild();
                }
                catch(Exception ex){Fail(ex);}
            };
            Btn("Disconnect").Click+=(s,e)=>{
                if(editingAccount==null || Busy)return;
                try
                {
                    var scope=editingAccount.Identity;
                    if(prefs.Identity==scope){prefs.AutoLogin=false;prefs.Save(prefsFile);}
                    DisconnectAccount(scope);
                    FillAccounts(ProfileFor(scope)??DefaultProfile());Account();Rebuild();
                }
                catch(Exception ex){Fail(ex);}
            };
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
                FrameworkElement mark=active?(FrameworkElement)ActionIcons.Icon(ActionIcons.Check,Ink("#0969BD")):
                    new TextBlock{Text=sessions.ContainsKey(id)?"\uEA3B":"\uEA3A",FontFamily=new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),
                        Width=24,Foreground=Ink(sessions.ContainsKey(id)?"#008568":"#68788B"),VerticalAlignment=VerticalAlignment.Center};
                if(active)mark.Margin=new Thickness(0,0,8,0);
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
            var manage=new MenuItem{Header="添加或管理账号",HeaderTemplate=(DataTemplate)Root.FindResource("addAction"),Style=itemStyle};
            manage.Click+=(s,e)=>OpenLogin();
            menu.Items.Add(manage);
            if(client!=null)
            {
                var exit=new StackPanel{Orientation=Orientation.Horizontal};
                exit.Children.Add(new System.Windows.Shapes.Path{Width=14,Height=14,Stroke=Ink("#AB312A"),VerticalAlignment=VerticalAlignment.Center,StrokeThickness=1.5,
                    Data=System.Windows.Media.Geometry.Parse("M6 1 H2 V13 H6 M5 7 H13 M10 4 L13 7 10 10")});
                exit.Children.Add(new TextBlock{Text="退出当前 Jira",Margin=new Thickness(6,0,0,0)});
                var logout=new MenuItem{Header=exit,Style=itemStyle,Foreground=Ink("#AB312A")};
                logout.Click+=(s,e)=>Logout();menu.Items.Add(logout);
            }
            return menu;
        }
        void AccountMenu()
        {
            var menu=AccountChoices();
            var arrow=UI<System.Windows.Shapes.Path>("AccountArrow");
            menu.Opened+=(s,e)=>arrow.LayoutTransform=new System.Windows.Media.RotateTransform(180);
            menu.Closed+=(s,e)=>arrow.ClearValue(FrameworkElement.LayoutTransformProperty);
            DropMenu.Toggle(menu);
        }
        void AccountLabel()
        {
            Label("AccountName").Text=client==null?"选择账号":ProfileName(client.Scope);
            Btn("AccountMenu").ToolTip=client==null?"登录或切换 Jira":client.Display+" · "+client.Url+" · "+client.User+
                (filter==null?"":"\n当前筛选器 "+filter.Name)+"\n在线账号 "+sessions.Count+" 个，点击切换";
        }
        void Account()
        {
            UpdateFilters();
            AccountLabel();
            Show("AddSite",client==null);
            UI<System.Windows.Shapes.Ellipse>("AccountDot").Fill=Ink(client==null?"#9BAEC0":"#008568");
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
                total=offset=0;filter=IssueFilter.Defaults().First();ResetFilters();Account();
                if(sessions.Count>0)await Activate(sessions.Keys.First());
                else {Module("Mine");OpenLogin();}
            }
            catch(Exception ex){Fail(ex);}
        }
        async void ActivateDefault(){await Activate(Scope(prefs));}
        public async void AutoConnect()
        {
            if(!prefs.AutoLogin || String.IsNullOrEmpty(prefs.Secret) || client!=null || closed)return;
            // 预登录只缓存连接，即使用户已切入会话也不改变当前页面。
            try
            {
                var api=new JiraClient(prefs.Site,prefs.User,prefs.Password());
                await Task.Run(()=>api.Login());
                if(!closed && !sessions.ContainsKey(api.Scope) && prefs.Accounts.Any(p=>Scope(p)==api.Scope))
                {
                    sessions[api.Scope]=new Session{Client=api};
                    if(Planning){SyncPlanAssignees(true);LoadSuggestions();}
                }
            }
            catch(Exception){/* 打开 Jira 时允许用户重新登录。 */}
        }
        internal async Task Activate(string scope,bool openList=true)
        {
            if(Busy || closed)return;
            var p=prefs.Accounts.FirstOrDefault(x=>Scope(x)==scope);
            Busy=true;
            try
            {
                Session session;
                JiraClient api;
                if(sessions.TryGetValue(scope,out session))api=session.Client;
                else if(!openList && p!=null && !String.IsNullOrEmpty(p.Secret))
                {
                    // 直达工单时保持原页面，避免过渡到设置或搜索列表。
                    int seq=version;
                    var origin=module;
                    bool fromPlan=Planning,fromFlow=FlowVisible,fromSettings=settings;
                    var secret=p.Secret;
                    api=new JiraClient(p.Site,p.User,p.Password());
                    using(Track("正在连接 Jira"))await Task.Run(()=>api.Login());
                    if(closed || seq!=version || origin!=module || fromPlan!=Planning || fromFlow!=FlowVisible || fromSettings!=settings || api.Scope!=scope)return;
                    // 保存设置会重建账号对象，按身份和凭据核对登录期间的变化。
                    p=prefs.Accounts.FirstOrDefault(x=>Scope(x)==scope && x.Secret==secret);
                    if(p==null)return;
                    if(sessions.TryGetValue(scope,out session))api=session.Client;
                }
                else
                {
                    OpenLogin();FillAccounts(p);
                    if(p!=null && !String.IsNullOrEmpty(p.Secret))await Login();
                    return;
                }
                if(p!=null){prefs.Choose(p);prefs.Save(prefsFile);FillAccounts(p);}
                if(client==api){if(openList)Jira();return;}
                Bind(api,!openList);
                if(openList){TableView();await Reload();}
            }
            catch(Exception ex){Fail(ex);}
            finally{Busy=false;}
        }
        async Task Login()
        {
            JiraClient candidate;
            var p=FormProfile(out candidate);
            if(sessions.ContainsKey(candidate.Scope))return;
            int seq=version;
            var form=UI<StackPanel>("AccountForm");
            var picker=UI<ComboBox>("SettingsAccount");
            form.IsEnabled=picker.IsEnabled=false;
            using(Track("正在连接 Jira"))
            try{await Task.Run(()=>candidate.Login());}
            finally{form.IsEnabled=picker.IsEnabled=true;}
            if(closed || seq!=version || !settings)return;
            await CompleteLogin(p,candidate);
        }
        async Task CompleteLogin(LoginProfile p,JiraClient candidate)
        {
            prefs.Choose(p);prefs.Save(prefsFile);FillAccounts(p);
            Bind(candidate);
            TableView();
            await Reload();
            if(!closed && client==candidate && !UI<DockPanel>("Results").IsVisible)ReportResult("已连接 Jira");
        }
        internal void Bind(JiraClient value,bool deferList=false)
        {
            if(client!=null)
            {
                var prev=sessions[client.Scope];
                prev.Filter=filter;prev.Key=jiraKey;prev.Offset=offset;prev.PageSize=RequestedSize;
                prev.Terms=searchFields.Select(field=>controls[FieldId("",field)].Snapshot).ToArray();
                prev.Keyword=Box("FilterText").Text;
            }
            Session next;
            if(!sessions.TryGetValue(value.Scope,out next))sessions[value.Scope]=next=new Session();
            next.Client=value;
            Reset();Mount(null);client=value;details.Clear();tickets.Clear();
            ClosePresets();
            filter=next.Filter??IssueFilter.Defaults().First();offset=next.PageSize==RequestedSize?next.Offset:0;total=0;jiraKey=next.Key??"";
            favourites.Clear();ResetFilters();
            if(next.Terms!=null)
            {
                ResetBasic("",next.Terms);
                Box("FilterText").Text=next.Keyword;
            }
            issueListPending=deferList;
            Account();Module(deferList && module=="Chats"?"Chats":"Mine");
        }
    }
}
