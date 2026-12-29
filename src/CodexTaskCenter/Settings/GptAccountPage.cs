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
            login.Click+=(s,e)=>controller.Login();
            change.Click+=(s,e)=>OpenSwitcher();
            Get<Button>("GptOther").Click+=(s,e)=>{CloseSwitcher();controller.Login();};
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
                if(e.Key==Key.Escape){e.Handled=true;CloseSwitcher();}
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
        void Subscribe(bool visible)
        {
            if(visible==subscribed)return;
            subscribed=visible;
            if(visible){controller.Changed+=UpdatePage;UpdatePage();}
            else
            {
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
            if(id!=currentId){currentId=id;tabChosen=false;CloseSwitcher(false);}
            Get<Border>("GptHeaderIdentity").Child=Profile(user,false);
            login.SetResourceReference(StyleProperty,user==null?"primary":"SettingsButton");
            login.IsEnabled=change.IsEnabled=refresh.IsEnabled=reset.IsEnabled=!busy;
            Show("GptLogin",controller.Loaded || user!=null);
            Show("GptSwitch",user!=null || controller.SupportsSwitch && Accounts().Length>0);
            string message=controller.Message;
            if(String.IsNullOrWhiteSpace(message))
                message=waiting?"请在浏览器中完成登录。":busy && user==null?"正在读取 GPT 账号…":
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
            narrow=width<490;
            var pane=Get<StackPanel>("GptPane");
            pane.Margin=new Thickness(0,narrow?16:24,0,56);
            var profile=Get<Border>("GptHeaderIdentity");
            Grid.SetColumnSpan(profile,narrow?3:1);
            Grid.SetRow(login,narrow?1:0);Grid.SetColumn(login,narrow?0:1);Grid.SetRow(change,narrow?1:0);
            login.Margin=narrow?new Thickness(0,10,0,0):new Thickness(12,0,0,0);
            change.Margin=new Thickness(9,narrow?10:0,0,0);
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
                Background=Ink(account==null?"#4B6898":"#FA9810"),Margin=new Thickness(0,0,10,0)};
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
            if(account!=null && !String.IsNullOrWhiteSpace(account.Plan))
            {
                var plan=new Border{Child=SingleLine(account.Plan,11.5,Ink("#425675")),Background=Ink("#F0F4F9"),
                    CornerRadius=new CornerRadius(5),Margin=new Thickness(8,0,0,0),Height=19,Padding=new Thickness(6,0,6,0),
                    MaxWidth=small?74:105,VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(plan,Dock.Right);heading.Children.Add(plan);
            }
            string name=account!=null?account.Name:controller.Loaded?"未登录":"GPT 账号";
            if(String.IsNullOrWhiteSpace(name))name=account!=null && account.ChatGpt?"ChatGPT 账号":"当前账号";
            heading.Children.Add(SingleLine(name,small?13:16,null,true));info.Children.Add(heading);
            string email=account!=null?account.Email:controller.Loaded?"登录后可查看套餐额度和重置卡":null;
            if(!String.IsNullOrWhiteSpace(email))
            {
                var detail=SingleLine(email,12,muted);detail.Margin=new Thickness(0,2,0,0);info.Children.Add(detail);
            }
            row.Children.Add(info);return row;
        }
        GptIdentity[] Accounts(){return controller.Accounts??new GptIdentity[0];}
        void OpenSwitcher()
        {
            if(controller.Busy || controller.LoggingIn)return;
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
            if(chooser.Visibility!=Visibility.Visible)return;
            chooser.Visibility=Visibility.Collapsed;change.ClearValue(BackgroundProperty);
            if(focus)change.Focus();
        }
        void PositionMenu()
        {
            var position=change.TranslatePoint(new Point(change.ActualWidth,change.ActualHeight),view);
            double top=Math.Max(0,Math.Min(position.Y+8,ActualHeight-145));
            menu.Width=Math.Max(0,Math.Min(268,ActualWidth-4));
            menu.MaxHeight=Math.Max(0,ActualHeight-top-4);
            menu.Margin=new Thickness(Math.Max(0,Math.Min(position.X-menu.Width,ActualWidth-menu.Width)),top,0,0);
        }
        void DrawAccounts()
        {
            var accounts=Get<StackPanel>("GptAccounts");
            accounts.Children.Clear();
            Show("GptOtherHint",!controller.SupportsSwitch);
            var items=Accounts().Where(a=>a!=null).ToList();
            if(controller.Current!=null && !items.Any(a=>a.Id==controller.Current.Id))items.Insert(0,controller.Current);
            foreach(var account in items)
            {
                var target=account;
                bool active=controller.Current!=null && controller.Current.Id==target.Id;
                var row=new DockPanel();
                if(active)
                {
                    var tick=ActionIcons.Icon(ActionIcons.Check,blue);DockPanel.SetDock(tick,Dock.Right);row.Children.Add(tick);
                }
                row.Children.Add(Profile(target,true));
                var button=new Button{Content=row,Background=Brushes.Transparent,Padding=new Thickness(8),Margin=new Thickness(),
                    HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=active?"当前账号":"切换到此账号"};
                AutomationProperties.SetName(button,(active?"当前账号 ":"切换到 ")+target.Name+" "+target.Email);
                button.Click+=(s,e)=>{CloseSwitcher();if(!active)controller.Switch(target);};
                accounts.Children.Add(button);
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
            if(list.Children.Count==0)list.Children.Add(Text(!supported?"此账号不提供套餐限额。":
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
