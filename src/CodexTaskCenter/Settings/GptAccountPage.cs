using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TaskCenter
{
    internal sealed class GptAccountPage : UserControl
    {
        readonly GptController controller;
        readonly Grid view;
        readonly ScrollViewer scroll;
        readonly UniformGrid bars;
        readonly RadioButton balance,history;
        readonly Grid chooser;
        readonly Border menu;
        readonly Button login,change,refresh,reset;
        bool subscribed,narrow,openResets,openSwitcher,positionPending,tabChosen;
        string currentId;
        GptSample[] samples=new GptSample[0];
        int selectedDay=-1;
        static readonly Brush normal=Ink("#202327"),muted=Ink("#636A72"),blue=Ink("#0967BD"),line=Ink("#E8EBEF"),
            column=Ink("#379CFB"),selectedColumn=Ink("#076ACC");

        internal GptAccountPage(GptController controller)
        {
            this.controller=controller;
            using(var stream=typeof(GptAccountPage).Assembly.GetManifestResourceStream("GptAccountPage.xaml"))
                view=(Grid)XamlReader.Load(stream);
            Content=view;
            HorizontalContentAlignment=HorizontalAlignment.Stretch;
            VerticalContentAlignment=VerticalAlignment.Stretch;
            NameScope.SetNameScope(this,NameScope.GetNameScope(view));
            scroll=Get<ScrollViewer>("GptScroll");bars=Get<UniformGrid>("GptBars");
            balance=Get<RadioButton>("GptBalance");history=Get<RadioButton>("GptHistory");
            chooser=Get<Grid>("ChooserLayer");menu=Get<Border>("GptChooser");
            login=Get<Button>("GptLogin");change=Get<Button>("GptSwitch");
            refresh=Get<Button>("GptRefresh");reset=Get<Button>("GptReset");
            Get<Path>("RefreshIcon").Data=ActionIcons.Refresh;
            login.Click+=(s,e)=>OpenLogin();
            Get<Button>("LoginClose").Click+=(s,e)=>CloseLogin();
            Get<Grid>("LoginLayer").MouseLeftButtonDown+=(s,e)=>{
                if(e.OriginalSource==s){e.Handled=true;if(!controller.Busy)CloseLogin();}
            };
            var automatic=Get<System.Windows.Controls.Primitives.ToggleButton>("AutoSwitch");
            automatic.Click+=(s,e)=>controller.SetAutoSwitch(automatic.IsChecked==true);
            Get<Button>("GptLogout").Click+=(s,e)=>controller.Logout();
            Get<Button>("LoginCancel").Click+=(s,e)=>CloseLogin();
            Get<Button>("LoginAccept").Click+=(s,e)=>AcceptLogin();
            Get<RadioButton>("KeyMethod").Checked+=(s,e)=>LoginMethod(true);
            Get<RadioButton>("WebMethod").Checked+=(s,e)=>LoginMethod(false);
            Get<RadioButton>("ImportMethod").Checked+=(s,e)=>LoadImports();
            Get<PasswordBox>("KeyValue").PasswordChanged+=(s,e)=>Show("KeyWarning",false);
            Get<Border>("LoginPanel").PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;CloseLogin();login.Focus();}
                if(e.Key==Key.Enter && e.OriginalSource is PasswordBox){e.Handled=true;if(!e.IsRepeat)AcceptLogin();}
            };
            change.Click+=(s,e)=>OpenSwitcher();
            Get<Button>("GptOther").Click+=(s,e)=>OpenLogin();
            Get<Button>("GptCancelLogin").Click+=(s,e)=>controller.CancelLogin();
            Get<Button>("GptRetry").Click+=(s,e)=>controller.Refresh(true);
            refresh.Click+=(s,e)=>controller.Refresh(true);
            balance.Click+=ChooseTab;history.Click+=ChooseTab;
            reset.Click+=(s,e)=>{
                if(!(controller.Available>0))return;
                var cards=Credits().Where(c=>c.Available && !String.IsNullOrWhiteSpace(c.Id)).ToArray();
                if(cards.Length>1){balance.IsChecked=true;ChooseTab(balance,e);LocateResets();return;}
                // 服务有时只返回可用张数，由服务端选择适用的重置卡。
                controller.Reset(cards.FirstOrDefault());
            };
            bars.MouseLeave+=(s,e)=>ReadDay(samples.Length-1);
            bars.LostKeyboardFocus+=(s,e)=>ReadDay(samples.Length-1);
            bars.PreviewKeyDown+=BrowseDays;
            chooser.MouseLeftButtonDown+=(s,e)=>{if(e.OriginalSource==chooser){e.Handled=true;CloseSwitcher();}};
            chooser.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;if(accountDrag!=null)CancelAccountDrag();else CloseSwitcher();}
                if(e.Key==Key.Down || e.Key==Key.Up)
                {
                    var focused=Keyboard.FocusedElement as UIElement;
                    if(focused!=null)focused.MoveFocus(new TraversalRequest(e.Key==Key.Down?FocusNavigationDirection.Next:FocusNavigationDirection.Previous));
                    e.Handled=true;
                }
            };
            SizeChanged+=(s,e)=>{if(e.WidthChanged)SizePage(e.NewSize.Width);if(chooser.IsVisible)PositionMenu();};
            scroll.ScrollChanged+=(s,e)=>{if(e.OriginalSource==scroll && chooser.IsVisible)PositionMenu();};
            IsVisibleChanged+=(s,e)=>Subscribe((bool)e.NewValue);
            Loaded+=(s,e)=>Subscribe(IsVisible);
            Unloaded+=(s,e)=>Subscribe(false);
        }

        T Get<T>(string name) where T:FrameworkElement{return (T)view.FindName(name);}
        void Show(string name,bool visible){Get<FrameworkElement>(name).Visibility=visible?Visibility.Visible:Visibility.Collapsed;}
        static Brush Ink(string color)
        {
            var brush=(SolidColorBrush)new BrushConverter().ConvertFromString(color);
            brush.Freeze();return brush;
        }
        static TextBlock Text(string value,double size,Brush color=null,bool bold=false)
        {
            return new TextBlock{Text=value??"",FontSize=size,Foreground=color??normal,
                FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
        }
        static TextBlock SingleLine(string value,double size,Brush color=null,bool bold=false)
        {
            var caption=Text(value,size,color,bold);
            caption.TextWrapping=TextWrapping.NoWrap;caption.TextTrimming=TextTrimming.CharacterEllipsis;
            caption.ToolTip=value;return caption;
        }
        ApiProfile editingKey;
        void OpenEditor(ApiProfile profile)
        {
            if(controller.Busy || profile==null || profile.Chat)return;
            CloseSwitcher(false);CloseLogin();
            editingKey=profile;
            Get<RadioButton>("KeyMethod").IsChecked=true;
            LoginMethod(true);
            Get<TextBox>("KeyName").Text=profile.Name;
            Get<TextBox>("KeyAddress").Text=profile.Address;
            Get<PasswordBox>("KeyValue").Password=profile.Key;
            DisplayLogin(true);
            Get<TextBox>("KeyName").Focus();
        }
        void DisplayLogin(bool editing)
        {
            Get<TextBlock>("LoginTitle").Text=editing?"编辑 API Key 账号":"登录 GPT 账号";
            Get<TextBlock>("KeyLabel").Text="API Key";
            Get<TextBox>("KeyAddress").IsReadOnly=editing;
            Get<TextBlock>("KeyHelp").Text=editing?"已填入原密钥。修改后会先验证新密钥，验证成功再保存。":
                "仅填写信任的 Responses 兼容地址。密钥由 Windows 加密保存，API 用量单独计费。";
            if(editing)Get<Button>("LoginAccept").Content="保存";
            Show("LoginMethods",!editing);
            Show("LoginFeedback",false);
            Show("LoginLayer",true);Show("LoginPanel",true);
            scroll.IsEnabled=false;
            Get<ScrollViewer>("LoginScroll").ScrollToTop();
        }
        internal void OpenLogin()
        {
            CloseSwitcher(false);
            if(controller.Busy)return;
            CloseLogin();
            Get<RadioButton>("WebMethod").IsChecked=true;
            LoginMethod(false);
            DisplayLogin(false);
            Get<RadioButton>("WebMethod").Focus();
        }
        void CloseLogin()
        {
            Get<PasswordBox>("KeyValue").Clear();
            Get<TextBox>("KeyName").Clear();
            Get<TextBox>("KeyAddress").Text=ApiProfile.Official;
            Show("KeyWarning",false);
            importVersion++;
            Get<StackPanel>("ImportRows").Children.Clear();
            editingKey=null;
            Show("LoginPanel",false);Show("LoginLayer",false);
            scroll.IsEnabled=true;
            if(IsVisible && login.IsEnabled)login.Focus();
        }
        int importVersion;
        async void LoadImports()
        {
            int version=++importVersion;
            Get<PasswordBox>("KeyValue").Clear();
            Show("WebIntro",false);Show("KeyArea",false);Show("LoginAccept",false);Show("ImportArea",true);
            var rows=Get<StackPanel>("ImportRows");
            rows.Children.Clear();rows.Children.Add(Text("正在读取本机 Codex 配置…",12.5,muted));
            try
            {
#if TEST
                var sources=new[]{new CcSwitchSource{Name="开发接口",Address="https://dev.example.org/v1",Model="gpt-5.2"},
                    new CcSwitchSource{Name="测试接口",Address="https://test.example.org/v1",Model="gpt-5.1"}};
                await System.Threading.Tasks.Task.FromResult(0);
#else
                var sources=await System.Threading.Tasks.Task.Run(()=>CcSwitchSource.List(CcSwitchSource.Database));
#endif
                if(importVersion==version)ShowImports(sources);
            }
            catch(Exception)
            {
                if(importVersion!=version)return;
                rows.Children.Clear();rows.Children.Add(Text("无法读取 CC Switch 配置。请检查本机安装，或手动填写 API Key。",12.5,muted));
            }
        }
        void ShowImports(System.Collections.Generic.IEnumerable<CcSwitchSource> sources)
        {
            var rows=Get<StackPanel>("ImportRows");rows.Children.Clear();
            foreach(var source in sources)
            {
                var row=new DockPanel();
                var add=new Button{Content="导入",Height=30,Padding=new Thickness(11,0,11,0),Margin=new Thickness(12,0,0,0),
                    VerticalAlignment=VerticalAlignment.Center};
                add.SetResourceReference(StyleProperty,"SettingsButton");
                AutomationProperties.SetName(add,"导入 "+source.Name);
                add.Click+=async(s,e)=>{
                    if(controller.Busy)return;
                    ApiProfile profile;
                    try{profile=source.ReadSelected(CcSwitchSource.Database);}
                    catch(Exception){InlinePrompt.Inform("无法导入","配置已变化或密钥不可用，请刷新并检查 CC Switch。");LoadImports();return;}
                    if(await controller.LoginWithKey(profile.Key,profile.Name,profile.Address,profile.PreferredModel,true,profile.WireApi))CloseLogin();
                };
                DockPanel.SetDock(add,Dock.Right);row.Children.Add(add);
                var lines=new StackPanel();
                var caption=new DockPanel();
                var tag=new Border{Child=Text("API Key",11,Ink("#7041A2")),Background=Ink("#F1EBFC"),CornerRadius=new CornerRadius(4),
                    Margin=new Thickness(0,0,8,0),Padding=new Thickness(6,0,6,0),VerticalAlignment=VerticalAlignment.Center};
                caption.Children.Add(tag);caption.Children.Add(Text(source.Name,13.5,normal,true));lines.Children.Add(caption);
                lines.Children.Add(Text(source.Address+(source.Model==null?"":"  ·  "+source.Model),12,muted));
                row.Children.Add(lines);
                rows.Children.Add(new Border{BorderThickness=new Thickness(0,1,0,0),BorderBrush=line,Padding=new Thickness(0,10,0,10),Child=row});
            }
            if(rows.Children.Count==0)rows.Children.Add(Text("没有可导入的 Codex API Key。请检查 CC Switch 中的 Codex 配置和服务地址。",12.5,muted));
        }
        void LoginMethod(bool key)
        {
            importVersion++;
            Show("ImportArea",false);Show("LoginAccept",true);
            var input=Get<PasswordBox>("KeyValue");
            input.Clear();
            Show("KeyWarning",false);Show("KeyArea",key);Show("WebIntro",!key);
            Get<Button>("LoginAccept").Content=key?"使用 API Key 登录":"在浏览器中登录";
            if(key)input.Focus();
        }
        async void AcceptLogin()
        {
            if(controller.Busy || Get<RadioButton>("ImportMethod").IsChecked==true)return;
            if(Get<RadioButton>("KeyMethod").IsChecked==true)
            {
                var input=Get<PasswordBox>("KeyValue");
                string key=input.Password.Trim();
                if(key.Length==0 || key.Any(c=>Char.IsWhiteSpace(c) || Char.IsControl(c)))
                {Show("KeyWarning",true);input.Focus();return;}
                string name=Get<TextBox>("KeyName").Text;
                bool ok=editingKey!=null?await controller.EditApiAccount(editingKey,name,key):
                    await controller.LoginWithKey(key,name,Get<TextBox>("KeyAddress").Text);
                if(ok)CloseLogin();
                else if(!String.IsNullOrWhiteSpace(controller.Message))
                {
                    Get<TextBlock>("LoginFeedback").Text=controller.Message;
                    Show("LoginFeedback",true);
                }
            }
            else{CloseLogin();controller.Login();}
        }
        void DrawBackups(bool chat,bool busy)
        {
            var toggle=Get<ToggleButton>("AutoSwitch");
            bool available=controller.OrderedAccounts().Any(controller.CanUse);
            toggle.IsChecked=controller.AutoSwitch;
            toggle.IsEnabled=!busy && (available || controller.AutoSwitch);
            Show("BackupPane",chat || controller.Current!=null && controller.Current.ApiKey);
            Show("BackupCaution",controller.AutoSwitch);
            Get<TextBlock>("BackupDescription").Text=!available?"暂无可切换的账号，请先添加其他账号。":
                "当前账号固定在首行。开启后，按「切换账号」列表从第二行起依次尝试。";
        }
        void Subscribe(bool visible)
        {
            if(visible==subscribed)return;
            subscribed=visible;
            if(visible){controller.Changed+=UpdatePage;UpdatePage();}
            else
            {
                CloseLogin();
                controller.Changed-=UpdatePage;openResets=openSwitcher=false;
                CloseSwitcher(false);
            }
        }
        internal void Activate(bool showResets=false,bool showSwitcher=false)
        {
            CloseSwitcher(false);
            openResets=showResets;openSwitcher=showSwitcher;
            tabChosen=false;
            scroll.ScrollToTop();
            controller.Refresh();
            UpdatePage();
        }
        void UpdatePage()
        {
            if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(new Action(UpdatePage));return;}
            var user=controller.Current;
            bool chat=user!=null && user.ChatGpt;
            bool waiting=controller.LoggingIn,busy=controller.Busy || waiting;
            string id=user==null?null:user.Id;
            if(id!=currentId){currentId=id;tabChosen=false;CloseLogin();CloseSwitcher(false);}
            Get<Border>("LoginPanel").IsEnabled=!busy;
            if(busy)Show("LoginFeedback",false);
            Show("GptLogout",chat || user!=null && user.ApiKey);
            Get<Button>("GptLogout").IsEnabled=!busy;
            DrawBackups(chat,busy);
            Get<TextBlock>("GptQuotaTitle").Text=user!=null && user.ApiKey?"API 用量":"套餐限额";
            Get<Border>("GptHeaderIdentity").Child=Profile(user,false);
            login.SetResourceReference(StyleProperty,user==null?"primary":"SettingsButton");
            login.IsEnabled=change.IsEnabled=refresh.IsEnabled=reset.IsEnabled=!busy;
            Show("GptLogin",controller.Loaded || user!=null);
            Show("GptSwitch",user!=null || controller.OrderedAccounts().Count>0);
            string message=controller.Message;
            if(String.IsNullOrWhiteSpace(message))
                message=waiting?"请在浏览器中完成登录。":controller.CheckingLogin?"正在核对登录状态…":busy && user==null?"正在读取 GPT 账号…":
                    !controller.Loaded?"暂未获取到 GPT 账号信息。":null;
            Show("GptStatus",waiting || !String.IsNullOrWhiteSpace(message));
            Show("GptCancelLogin",waiting);Show("GptRetry",!busy && user==null);
            Get<TextBlock>("GptMessage").Text=message??"";
            Show("GptData",user!=null);
            Get<TextBlock>("RefreshLabel").Text=busy && !waiting?"刷新中…":"刷新";
            Show("UsageSection",chat);Show("ResetSection",chat);
            Show("QuotaDescription",chat);
            if(user!=null)DrawLimits(chat);
            if(chat)
            {
                DrawUsage();
                if(!tabChosen || openResets)
                {
                    bool showHistory=!openResets && !(controller.Available>0);
                    balance.IsChecked=!showHistory;history.IsChecked=showHistory;
                }
                DrawCredits();
            }
            if(chooser.IsVisible){if(busy)CloseSwitcher(false);else DrawAccounts();}
            if(!positionPending && (openSwitcher || openResets) && !busy && IsVisible)
            {
                // 等待账号数据和页面完成布局，再定位到重置区域或账号选择按钮。
                positionPending=true;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                    positionPending=false;
                    if(!IsVisible || controller.Busy || controller.LoggingIn)return;
                    if(openSwitcher){openSwitcher=false;OpenSwitcher();}
                    else if(openResets && Get<StackPanel>("ResetSection").IsVisible){tabChosen=true;LocateResets();}
                    openResets=false;
                }));
            }
        }
        void SizePage(double width)
        {
            bool wasNarrow=narrow;
            narrow=width<590;
            var pane=Get<StackPanel>("GptPane");
            pane.Margin=new Thickness(0,narrow?16:24,0,56);
            var profile=Get<Border>("GptHeaderIdentity");
            var actions=Get<WrapPanel>("GptHeaderActions");
            Grid.SetColumnSpan(profile,narrow?2:1);
            Grid.SetRow(actions,narrow?1:0);Grid.SetColumn(actions,narrow?0:1);
            Grid.SetColumnSpan(actions,narrow?2:1);
            actions.Margin=narrow?new Thickness(0,8,0,0):new Thickness(12,0,0,0);
            Get<Border>("ProfileHeader").Padding=new Thickness(0,0,0,narrow?16:20);
            Get<StackPanel>("QuotaSection").Margin=new Thickness(0,narrow?18:24,0,0);
            Get<Border>("QuotaBox").Padding=narrow?new Thickness(12,11,12,11):new Thickness(16,13,16,13);
            Get<Grid>("UsagePanel").Margin=narrow?new Thickness(2,13,2,0):new Thickness(16,13,16,0);
            bars.Height=narrow?96:114;
            if(wasNarrow!=narrow)
            {
                profile.Child=Profile(controller.Current,false);
                if(samples.Length>0)DrawUsage();
                if(controller.Current!=null && controller.Current.ChatGpt)DrawCredits();
            }
        }
        FrameworkElement Profile(GptIdentity account,bool small)
        {
            double size=small?30:narrow?36:42;
            var row=new DockPanel();
            var avatar=new Border{Width=size,Height=size,CornerRadius=new CornerRadius(size/2),
                Background=Ink(account==null?"#4B6898":account.ApiKey?"#8065BB":"#FA9810"),Margin=new Thickness(0,0,10,0)};
            if(account==null)avatar.Child=ActionIcons.Icon(ActionIcons.Person,Brushes.White);
            else if(account.Photo!=null)avatar.Background=new ImageBrush(account.Photo){Stretch=Stretch.UniformToFill};
            else if(!String.IsNullOrWhiteSpace(account.Initials))
            {
                var initials=SingleLine(account.Initials,small?11:16,Brushes.White,true);
                initials.HorizontalAlignment=HorizontalAlignment.Center;initials.FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI");
                avatar.Child=initials;
            }
            else avatar.Child=ActionIcons.Icon(ActionIcons.Person,Brushes.White);
            row.Children.Add(avatar);
            var info=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var heading=new DockPanel{HorizontalAlignment=HorizontalAlignment.Left};
            if(account!=null && (account.ApiKey || !String.IsNullOrWhiteSpace(account.Plan)))
            {
                var plan=new Border{Child=SingleLine(account.ApiKey?"API Key":account.Plan,11.5,Ink(account.ApiKey?"#7041A2":"#425675")),
                    Background=Ink(account.ApiKey?"#F1EBFC":"#F0F4F9"),
                    CornerRadius=new CornerRadius(5),Margin=new Thickness(8,0,0,0),Height=19,Padding=new Thickness(6,0,6,0),
                    MaxWidth=small?74:105,VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(plan,Dock.Right);heading.Children.Add(plan);
            }
            string name=account!=null?(account.ApiKey && account.Profile==null?"按量计费":account.Name):controller.Loaded?"未登录":"GPT 账号";
            if(String.IsNullOrWhiteSpace(name))name=account!=null && account.ChatGpt?"ChatGPT 账号":"当前账号";
            heading.Children.Add(SingleLine(name,small?13:16,null,true));info.Children.Add(heading);
            string email=account!=null?account.Email:controller.Loaded?"登录后可查看套餐额度和重置卡":null;
            if(!String.IsNullOrWhiteSpace(email))
            {
                var detail=SingleLine(email,12,muted);detail.Margin=new Thickness(0,2,0,0);info.Children.Add(detail);
            }
            row.Children.Add(info);return row;
        }
        Button AccountAction(Geometry shape,string title,Action click,bool accent=false)
        {
            var button=new Button{Content=ActionIcons.Icon(shape,accent?blue:Ink("#536C89")),Width=28,Height=28,
                Background=Brushes.Transparent,BorderThickness=new Thickness(),Padding=new Thickness(),Margin=new Thickness(1,0,1,0),
                VerticalAlignment=VerticalAlignment.Center,ToolTip=title,Cursor=Cursors.Hand};
            button.SetResourceReference(StyleProperty,"PlanIconAction");
            AutomationProperties.SetName(button,title);
            button.Click+=(s,e)=>click();
            return button;
        }
        void OpenSwitcher()
        {
            if(controller.Busy || controller.LoggingIn)return;
            CloseLogin();
            DrawAccounts();
            chooser.Visibility=Visibility.Visible;
            PositionMenu();
            change.Background=Ink("#EFF4F9");
            Get<ScrollViewer>("ChooserScroll").ScrollToTop();
            chooser.UpdateLayout();
            chooser.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
        void CloseSwitcher(bool focus=true)
        {
            CancelAccountDrag();
            if(chooser.Visibility!=Visibility.Visible)return;
            chooser.Visibility=Visibility.Collapsed;change.ClearValue(BackgroundProperty);
            if(focus)change.Focus();
        }
        void PositionMenu()
        {
            var position=change.TranslatePoint(new Point(change.ActualWidth,change.ActualHeight),view);
            double top=Math.Max(0,Math.Min(position.Y+8,ActualHeight-145));
            menu.Width=Math.Max(0,Math.Min(432,ActualWidth-4));
            menu.MaxHeight=Math.Max(0,ActualHeight-top-4);
            menu.Margin=new Thickness(Math.Max(0,Math.Min(position.X-menu.Width,ActualWidth-menu.Width)),top,0,0);
        }
        AccountRowDrag accountDrag;
        void CancelAccountDrag()
        {
            var drag=accountDrag;accountDrag=null;
            if(drag!=null)drag.Finish();
        }
        void SortableAccount(StackPanel list,Border row,Button button,StackPanel actions,GptIdentity target,int first)
        {
            var viewer=Get<ScrollViewer>("ChooserScroll");
            row.Cursor=button.Cursor=Cursors.SizeAll;
            row.PreviewMouseLeftButtonDown+=(s,e)=>{
                if(actions.IsMouseOver || controller.Busy || accountDrag!=null || !row.CaptureMouse())return;
                e.Handled=true;button.Focus();
                accountDrag=new AccountRowDrag(list,viewer,row,first,e.GetPosition(list));
            };
            row.MouseMove+=(s,e)=>{
                if(accountDrag==null || !row.IsMouseCaptured)return;
                if(e.LeftButton!=MouseButtonState.Pressed){CancelAccountDrag();return;}
                accountDrag.Track(e.GetPosition(list));e.Handled=true;
            };
            row.LostMouseCapture+=(s,e)=>{if(e.OriginalSource==row)CancelAccountDrag();};
            row.PreviewMouseLeftButtonUp+=(s,e)=>{
                if(accountDrag==null || !row.IsMouseCaptured)return;
                e.Handled=true;
                var drag=accountDrag;accountDrag=null;
                drag.Track(e.GetPosition(list));
                bool click=!drag.Moving && new Rect(button.RenderSize).Contains(e.GetPosition(button));
                int delta=drag.Finish();
                if(delta!=0)controller.MoveAccount(target,delta);
                else if(click && controller.CanUse(target))button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            row.Unloaded+=(s,e)=>{if(row.IsMouseCaptured)CancelAccountDrag();};
            row.PreviewKeyDown+=(s,e)=>{
                if(Keyboard.Modifiers!=ModifierKeys.Alt || e.Key!=Key.System)return;
                if(e.SystemKey!=Key.Up && e.SystemKey!=Key.Down)return;
                e.Handled=true;controller.MoveAccount(target,e.SystemKey==Key.Up?-1:1);
            };
        }
        void DrawAccounts()
        {
            var accounts=Get<StackPanel>("GptAccounts");
            CancelAccountDrag();
            accounts.Children.Clear();
            var items=controller.OrderedAccounts();
            bool signed=controller.Current!=null;
            Show("GptOtherHint",!controller.SupportsSwitch && !items.Any(controller.CanUse));
            bool sortable=items.Count>(signed?2:1);
            Show("PriorityHint",items.Count>1);
            Get<TextBlock>("PriorityHint").Text=(signed?"当前账号固定在首行。":"")+(sortable?"拖动其他账号调整顺序，":"")+"登录失效时按列表从上到下尝试。";
            for(int i=0;i<items.Count;i++)
            {
                var target=items[i];
                bool active=target==controller.Current;
                var row=new DockPanel{Margin=new Thickness(6,7,6,7)};
                var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(actions,Dock.Right);row.Children.Add(actions);
                if(active)
                {
                    actions.Children.Add(ActionIcons.Icon(ActionIcons.Check,blue));
                    var label=Text("当前",12,blue,true);label.Margin=new Thickness(3,0,7,0);
                    actions.Children.Add(label);
                }
                else if(controller.CanUse(target))
                {
                    var swap=Geometry.Parse("M1,4 H12 L9,1 L10,0 L15,5 L14,5.5 H1 Z M15,12 H4 L7,15 L6,16 L1,11 L2,10.5 H15 Z");
                    actions.Children.Add(AccountAction(swap,"切换到 "+target.Name,()=>{CloseSwitcher();controller.Switch(target);},true));
                }
                if(target.Profile!=null && !target.Profile.Chat)
                    actions.Children.Add(AccountAction(ActionIcons.Edit,"编辑 "+target.Name,()=>OpenEditor(target.Profile)));
                if(!active && GptController.BackupId(target)!=null)
                    actions.Children.Add(AccountAction(ActionIcons.Delete,"移除本机记录 "+target.Name,()=>controller.Forget(target)));
                var profile=Profile(target,true);
                var button=new Button{Content=profile,Background=Brushes.Transparent,Padding=new Thickness(3),Margin=new Thickness(),
                    HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=active?"当前账号":"切换到 "+target.Name+" · "+target.Email,
                    IsHitTestVisible=!active && controller.CanUse(target),Focusable=!active && controller.CanUse(target)};
                AutomationProperties.SetName(button,(active?"当前账号 ":"切换到 ")+target.Name+" "+target.Email);
                button.Click+=(s,e)=>{if(!active && controller.CanUse(target)){CloseSwitcher();controller.Switch(target);}};
                row.Children.Add(button);
                var slot=new Border{Child=row,CornerRadius=new CornerRadius(8),Background=active?Ink("#EFF6FF"):Brushes.Transparent};
                accounts.Children.Add(slot);
                if(!active && sortable)
                {
                    button.IsHitTestVisible=true;button.Focusable=true;
                    button.ToolTip="拖动或按 Alt+↑ / ↓ 调整顺序"+(controller.CanUse(target)?"，单击切换到 "+target.Name:"");
                    SortableAccount(accounts,slot,button,actions,target,signed?1:0);
                }
            }
        }
        void DrawLimits(bool supported)
        {
            var list=Get<StackPanel>("GptLimits");
            list.Children.Clear();
            if(supported)foreach(var limit in controller.Limits??new GptLimit[0])
            {
                if(limit==null)continue;
                int value=Math.Max(0,Math.Min(100,limit.Remaining));
                var row=new StackPanel{Margin=new Thickness(0,list.Children.Count==0?0:16,0,0)};
                row.Children.Add(Text(limit.Label,13,null,true));
                var meta=new DockPanel{Margin=new Thickness(0,3,0,0)};
                var amount=Text("剩余 "+value+"%",12,muted);
                amount.Margin=new Thickness(10,0,0,0);
                DockPanel.SetDock(amount,Dock.Right);meta.Children.Add(amount);
                meta.Children.Add(Text(limit.ResetText,12,muted));row.Children.Add(meta);
                var meter=Meter(value);meter.Margin=new Thickness(0,5,0,0);row.Children.Add(meter);
                list.Children.Add(row);
            }
            if(list.Children.Count==0)list.Children.Add(Text(controller.Current.ApiKey?"API 按用量计费，不使用 ChatGPT 套餐额度和重置卡。":!supported?"此账号不提供套餐限额。":
                controller.Busy?"正在读取套餐限额…":"暂无限额数据。",12.5,muted));
        }
        internal static Grid Meter(int remaining)
        {
            var meter=new Grid{Height=6};
            meter.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(remaining,GridUnitType.Star)});
            meter.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(100-remaining,GridUnitType.Star)});
            var track=new Border{Background=Ink("#E8E9EB"),CornerRadius=new CornerRadius(3)};
            Grid.SetColumnSpan(track,2);meter.Children.Add(track);
            if(remaining>0)meter.Children.Add(new Border{Background=Ink("#1C1E21"),
                CornerRadius=remaining==100?new CornerRadius(3):new CornerRadius(3,0,0,3)});
            return meter;
        }
        static string Scale(double value)
        {
            if(value>=100000000)return (value/100000000).ToString("0.##")+"亿";
            if(value>=10000)return (value/10000).ToString("0.##")+"万";
            return value.ToString("0");
        }
        void DrawUsage()
        {
            var today=DateTime.Today;
            var start=today.AddDays(-29);
            samples=(controller.Usage??new GptSample[0]).Where(s=>s!=null && s.Date.Date>=start && s.Date.Date<=today && s.Tokens>=0)
                .OrderBy(s=>s.Date).ToArray();
            bars.Children.Clear();selectedDay=-1;
            Show("UsageChart",samples.Length!=0);Show("UsageEmpty",samples.Length==0);
            if(samples.Length==0)
            {
                Get<TextBlock>("UsageEmpty").Text=controller.Busy?"正在读取用量…":controller.Usage==null?
                    "暂时无法获取用量记录。":"过去 30 天暂无用量记录。";
                return;
            }
            double peak=Math.Max(2,samples.Max(s=>s.Tokens));
            double step=Math.Max(1,Math.Pow(10,Math.Floor(Math.Log10(peak))-1));
            double high=Math.Ceiling(peak/(2*step))*2*step;
            Get<TextBlock>("UsageHigh").Text=Scale(high);
            Get<TextBlock>("UsageMiddle").Text=Scale(high/2);
            Get<TextBlock>("UsageStart").Text=start.ToString("M月d日");
            Get<TextBlock>("UsageCenter").Text=start.AddDays(15).ToString("M月d日");
            // 缺少记录的日期留白，避免把服务未返回的数据当作零消耗。
            for(int day=0;day<30;day++)
            {
                var slot=new Grid{Background=Brushes.Transparent};
                bars.Children.Add(slot);
                int index=Array.FindLastIndex(samples,s=>s.Date.Date==start.AddDays(day));
                if(index<0)continue;
                var sample=samples[index];
                var bar=new Border{Background=column,VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(2,2,0,0),
                    Height=sample.Tokens==0?0:Math.Max(2,bars.Height*sample.Tokens/high),Margin=new Thickness(0,0,narrow?1:2,0)};
                slot.Children.Add(bar);slot.Cursor=Cursors.Cross;slot.Tag=index;
                slot.ToolTip=sample.Date.ToString("M月d日")+"  "+sample.Tokens.ToString("N0",CultureInfo.InvariantCulture)+" Token";
                slot.MouseEnter+=(s,e)=>ReadDay(index);
                slot.MouseLeftButtonDown+=(s,e)=>{bars.Focus();ReadDay(index);};
                slot.MouseLeave+=(s,e)=>ReadDay(samples.Length-1);
            }
            ReadDay(samples.Length-1);
        }
        void ReadDay(int index)
        {
            if(index<0 || index>=samples.Length)return;
            var selected=samples[index];selectedDay=index;
            Get<TextBlock>("UsageNumber").Text=selected.Tokens.ToString("N0",CultureInfo.InvariantCulture)+" Token";
            Get<TextBlock>("UsageDay").Text=selected.Date.ToString("yyyy年M月d日")+" · 当日用量";
            foreach(Grid slot in bars.Children)
            {
                if(slot.Children.Count!=0)((Border)slot.Children[0]).Background=Equals(slot.Tag,index) && (slot.IsMouseOver || bars.IsKeyboardFocused)?selectedColumn:column;
            }
        }
        void BrowseDays(object sender,KeyEventArgs e)
        {
            if(samples.Length==0)return;
            switch(e.Key)
            {
                case Key.Left:ReadDay(Math.Max(0,selectedDay-1));break;
                case Key.Right:ReadDay(Math.Min(samples.Length-1,selectedDay+1));break;
                case Key.Home:ReadDay(0);break;
                case Key.End:ReadDay(samples.Length-1);break;
                default:return;
            }
            e.Handled=true;
        }
        void LocateResets()
        {
            var section=Get<StackPanel>("ResetSection");
            var point=section.TranslatePoint(new Point(),scroll);
            scroll.ScrollToVerticalOffset(Math.Max(0,scroll.VerticalOffset+point.Y-12));
        }
        void ChooseTab(object sender,RoutedEventArgs e)
        {
            tabChosen=true;openResets=false;DrawCredits();
        }
        GptCredit[] Credits(){return (controller.Credits??new GptCredit[0]).Where(c=>c!=null).ToArray();}
        void DrawCredits()
        {
            var list=Get<StackPanel>("GptCredits");
            list.Children.Clear();
            bool available=balance.IsChecked==true;
            int? count=controller.Available;
            var credits=Credits().Where(c=>c.Available==available).ToArray();
            bool chooseCard=available && count>0 && credits.Count(c=>!String.IsNullOrWhiteSpace(c.Id))>1;
            balance.Content=count.HasValue?"可用  "+count.Value:"可用";
            Show("GptReset",count>0 && !chooseCard);
            Get<TextBlock>("CreditCount").Text=credits.Length>0?"共 "+credits.Length+" 条":"";
            Get<TextBlock>("ResetDescription").Text=count.HasValue || credits.Length==0?"使用一张重置卡可恢复适用的套餐额度。":
                controller.Busy?"正在读取重置卡…":"暂时无法获取可用重置卡数量。";
            if(credits.Length==0)
            {
                string empty=controller.Busy?"正在读取重置卡…":available && count>0?"当前有 "+count.Value+" 张重置卡可用。":
                    !count.HasValue?"重置卡信息暂不可用。":available?"暂无可用的重置卡。":"暂无重置卡历史记录。";
                var label=Text(empty,12.5,muted);label.Margin=new Thickness(0,14,0,14);list.Children.Add(label);return;
            }
            foreach(var credit in credits)
            {
                var card=credit;
                var content=new DockPanel{Margin=new Thickness(0,9,5,9),MinHeight=36};
                if(chooseCard && !String.IsNullOrWhiteSpace(card.Id))
                {
                    var apply=new Button{Content="使用",Padding=new Thickness(10,0,10,0),Margin=new Thickness(8,0,0,0),
                        Height=30,VerticalAlignment=VerticalAlignment.Center,IsEnabled=!controller.Busy && !controller.LoggingIn};
                    apply.SetResourceReference(StyleProperty,"SettingsButton");
                    apply.Click+=(s,e)=>controller.Reset(card);
                    DockPanel.SetDock(apply,Dock.Right);content.Children.Add(apply);
                }
                bool showDateBelow=narrow && chooseCard;
                if(!String.IsNullOrWhiteSpace(card.Status) || !showDateBelow && !String.IsNullOrWhiteSpace(card.DateText))
                {
                    var meta=new StackPanel{Margin=new Thickness(8,0,0,0),MaxWidth=narrow?showDateBelow?64:136:245,VerticalAlignment=VerticalAlignment.Center};
                    if(!String.IsNullOrWhiteSpace(card.Status))meta.Children.Add(Text(card.Status,12.5));
                    if(!showDateBelow && !String.IsNullOrWhiteSpace(card.DateText))meta.Children.Add(Text(card.DateText,11.5,muted));
                    foreach(TextBlock field in meta.Children)field.TextAlignment=TextAlignment.Right;
                    DockPanel.SetDock(meta,Dock.Right);content.Children.Add(meta);
                }
                var detail=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                detail.Children.Add(Text(String.IsNullOrWhiteSpace(card.Title)?"重置卡":card.Title,12.5,null,true));
                if(!String.IsNullOrWhiteSpace(card.Description))detail.Children.Add(Text(card.Description,12,muted));
                if(showDateBelow && !String.IsNullOrWhiteSpace(card.DateText))detail.Children.Add(Text(card.DateText,11.5,muted));
                content.Children.Add(detail);
                list.Children.Add(new Border{BorderBrush=line,BorderThickness=new Thickness(0,0,0,1),Child=content});
            }
        }
    }
}
