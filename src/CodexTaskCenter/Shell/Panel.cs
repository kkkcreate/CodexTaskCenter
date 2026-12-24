using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Markup;
using Forms = System.Windows.Forms;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed class Panel
    {
        public readonly Window Window;
        readonly StackPanel rows;
        readonly TextBlock sync, heading;
        readonly Button[] tabs;
        readonly string[] names = {"执行中","待查看","待验证","已完成"};
        readonly string[] colors = {"#007F6A","#AB5B12","#6350AC","#43699D"};
        readonly string[] tints = {"#E2F3EF","#FCF0D8","#EFEAFF","#E2ECFB"};
        readonly DispatcherTimer squareClick=new DispatcherTimer();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval=TimeSpan.FromSeconds(3) };
        readonly Dictionary<Entry,TextBlock> clocks = new Dictionary<Entry,TextBlock>();
        readonly string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexTaskCenter","panel.txt");
        double fullHeight,fullWidth=380;
        bool mini,exiting;
        const double BarHeight=76;
        bool maximized,resumeMaximized;
        Rect normal;
        Point? squareOrigin;
        List<Entry> previous;
        readonly CompletionTracker completions=new CompletionTracker();
        readonly Queue<Entry> pending=new Queue<Entry>();
        Window notice;
        JiraBoard board;
        Forms.NotifyIcon tray;
        bool loading, notifying=true, closed;
        int filter=-1;
        string lastLayout;
        static SolidColorBrush Ink(string code)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(code));
            b.Freeze();
            return b;
        }
        T Find<T>(string id) where T:FrameworkElement { return (T)Window.FindName(id); }

        public Panel(string sampleBook=null)
        {
            testBook=sampleBook;
            InlinePrompt.Owner=this;
            try { Options=sampleBook==null ? Preferences.Load(Path.Combine(Store.SettingsDir,"preferences.json"),true) : new Preferences(); }
            catch(Exception){Options=new Preferences();}
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Panel.xaml"))
                Window=(Window)XamlReader.Load(stream);
            fullHeight = Window.Height;
            Window.Height=fullHeight;
            heading=Find<TextBlock>("Heading");
            rows=Find<StackPanel>("Rows");
            sync=Find<TextBlock>("Sync");
            tabs=new[]{ Find<Button>("Running"),Find<Button>("Review"),Find<Button>("Verify"),Find<Button>("Done") };
            for(int i=0;i<tabs.Length;i++)
            {
                int index=i;
                tabs[i].ToolTip="只看"+names[i]+"，再点一次显示全部";
                tabs[i].Click+=(s,e)=>{
                    filter=filter==index ? -1 : index;
                    lastLayout=null;
                    if(previous!=null) Draw(previous, Store.Now);
                    Find<ScrollViewer>("Scroller").ScrollToTop();
                };
            }
            var header=Find<Border>("Header");
            Point? press=null;
            squareClick.Tick+=(s,e)=>OpenCard();
            bool dragging=false,secondClick=false;
            header.MouseLeftButtonDown+=(s,e)=>{
                if(e.Handled) return;
                if(!mini && e.ClickCount==2) { ToggleMaximize(); return; }
                secondClick=mini && squareClick.IsEnabled && e.ClickCount==2;
                squareClick.Stop();
                press=e.GetPosition(Window);
                header.CaptureMouse();
            };
            header.MouseLeftButtonUp+=(s,e)=>{
                bool open=mini && press.HasValue && !dragging;
                header.ReleaseMouseCapture();
                if(open)SquareReleased(secondClick);
                else if(mini)SavePanel();
            };
            header.LostMouseCapture+=(s,e)=>{ press=null; dragging=false; };
            header.MouseMove+=(s,e)=>{
                if(!press.HasValue || e.LeftButton!=MouseButtonState.Pressed) return;
                Vector delta=e.GetPosition(Window)-press.Value;
                if(!dragging && Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
                   Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
                if(maximized){double fraction=press.Value.X/Window.Width;ToggleMaximize();press=new Point(Window.Width*fraction,press.Value.Y);}
                if(mini)squareOrigin=null;
                dragging=true;
                var mouse=Forms.Cursor.Position;
                var area=WorkArea(Forms.Screen.FromPoint(mouse));
                var rect=ClampWindow(area,mouse.X*scale-press.Value.X,mouse.Y*scale-press.Value.Y,Window.Width,Window.Height);
                ApplyBounds(rect);
            };
            Find<Button>("Maximize").Click+=(s,e)=>ToggleMaximize();
            Find<Button>("Pin").Click+=(s,e)=>Configure(notifying,!Window.Topmost);
            Find<Button>("Minimize").Click+=(s,e)=>Minimize(Forms.Cursor.Position);
            Find<Button>("GoPlan").Click+=(s,e)=>{if(InlinePrompt.Active)return;Expand();if(board!=null && !board.Busy)board.OpenPlans();};
            Find<Button>("Jira").Click+=(s,e)=>OpenBoard();
            Find<Button>("Chat").Click+=(s,e)=>NewChat();
            Find<Button>("Options").Click+=(s,e)=>OpenSettings();
            var actions=new ContextMenu{Style=(Style)Window.FindResource("Flyout")};
            var size=new MenuItem();
            var pin=new MenuItem();
            var square=new MenuItem{Header="缩为小方块"};
            var chat=new MenuItem{Header="新建对话",InputGestureText="Ctrl+N"};
            var native=new MenuItem{Header="在 ChatGPT 中新建聊天"};
            var preferences=new MenuItem{Header="设置"};
            actions.Opened+=(s,e)=>{
                squareClick.Stop();
                pin.Header=Window.Topmost?"取消置顶":"窗口置顶";
                size.Header=Wide?"切换到任务卡片":"展开完整工作台";
                square.IsEnabled=!mini;
            };
            size.Click+=(s,e)=>{
                if(maximized){ToggleMaximize();if(Wide)Fit(cardSize);}
                else if(Wide){RememberSize();Fit(cardSize);}
                else Expand();
            };
            square.Click+=(s,e)=>Minify(Forms.Cursor.Position);
            pin.Click+=(s,e)=>Configure(notifying,!Window.Topmost);
            chat.Click+=(s,e)=>NewChat();
            native.Visibility=Conversation.Desktop?Visibility.Visible:Visibility.Collapsed;
            native.Click+=(s,e)=>NativeChat();
            preferences.Click+=(s,e)=>OpenSettings();
            actions.Items.Add(size);actions.Items.Add(square);actions.Items.Add(pin);
            actions.Items.Add(new Separator());actions.Items.Add(chat);actions.Items.Add(native);
            actions.Items.Add(new Separator());actions.Items.Add(preferences);
            header.ContextMenu=actions;
            header.ToolTip="双击最大化或还原，右键切换视图、置顶或新建对话";
            Find<Button>("Quit").Click+=(s,e)=>Window.Close();
            Find<Button>("Quit").MouseEnter+=(s,e)=>{var b=(Button)s;b.Background=Ink("#C42B1C");b.Foreground=Brushes.White;};
            Find<Button>("Quit").MouseLeave+=(s,e)=>{var b=(Button)s;b.Background=Brushes.Transparent;b.Foreground=Ink("#44566C");};
            ConnectEdges();
            Find<Button>("Bell").Click+=(s,e)=>Configure(!notifying,Window.Topmost);
            Find<Button>("Refresh").Click+=(s,e)=>Refresh();
            Window.KeyDown+=(s,e)=>{
                if(Find<Grid>("ImageLayer").Visibility==Visibility.Visible)return;
                if(InlinePrompt.Active)
                {
                    if(e.Key==Key.Escape) Find<Button>("Dismiss").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return;
                }
                if(ChatView.TerminalFocused)return;
                if(e.Key==Key.Escape && Window.IsActive && !mini)Minimize();
                if(e.Key==Key.F5) Refresh();
                if(e.Key==Key.N && Keyboard.Modifiers==ModifierKeys.Control && !e.IsRepeat) NewChat();
            };
            ChatImages.Wire(Window);
            Frame();SetTools();
        }

        void SetTools()
        {
            var pin=Find<Button>("Pin");
            pin.Foreground=Ink(Window.Topmost?"#0969BD":"#44566C");
            pin.ToolTip=Window.Topmost?"取消置顶":"窗口置顶";
            System.Windows.Automation.AutomationProperties.SetName(pin,(string)pin.ToolTip);
            var icon=Find<System.Windows.Shapes.Path>("PinIcon");
            icon.Fill=Window.Topmost?pin.Foreground:Brushes.Transparent;
            icon.RenderTransform=new RotateTransform(Window.Topmost?0:35);
            Find<Button>("Minimize").ToolTip=Options.MinimizeToTaskbar?"最小化到任务栏":"缩为小方块";
            Find<Button>("Quit").ToolTip=Options.ExitOnClose?"退出任务中心":"最小化到任务栏，右键托盘图标可退出";
            var bell=Find<Button>("Bell");
            bell.Foreground=Ink(notifying ? "#0969BD" : "#8795A6");
            bell.Content=notifying ? "\uEA8F" : "\uE7ED";
            bell.ToolTip=notifying ? "关闭错误提醒" : "开启错误提醒";
        }

        void Frame()
        {
            var border=Find<Border>("Frame");
            border.Margin=new Thickness(maximized?0:10);
            border.CornerRadius=new CornerRadius(maximized?0:14);
            var header=Find<Border>("Header");
            header.CornerRadius=mini?new CornerRadius(14):maximized?new CornerRadius(0):new CornerRadius(14,14,0,0);
            border.Background=header.Background=mini?Ink("#0969BD"):Ink("#F3F6FA");
            header.BorderThickness=mini?new Thickness(0):new Thickness(0,0,0,1);
            header.Padding=mini?new Thickness(0):new Thickness(13,0,7,0);
            Find<FrameworkElement>("NormalHeader").Visibility=mini?Visibility.Collapsed:Visibility.Visible;
            Find<FrameworkElement>("Square").Visibility=mini?Visibility.Visible:Visibility.Collapsed;
            Find<Button>("Maximize").Content=maximized?"\uE923":"\uE922";
            Find<Button>("Maximize").ToolTip=maximized?"还原窗口":"最大化";
        }
        internal void ToggleMaximize()
        {
            if(mini)Unminify();
            var area=WorkArea(ScreenAtHeader(HeaderTop));
            if(!maximized)
            {
                RememberSize();
                normal=new Rect(double.IsNaN(Window.Left)?area.Left:Window.Left,double.IsNaN(Window.Top)?area.Top:Window.Top,Window.Width,Window.Height);
                maximized=true;Frame();ApplyBounds(area);
            }
            else
            {
                maximized=false;Frame();
                ApplyBounds(ClampWindow(area,normal.Left,normal.Top,normal.Width,normal.Height));
            }
            SavePanel();
        }
        void Minimize(System.Drawing.Point? pointer=null)
        {
            if(Options.MinimizeToTaskbar)Window.WindowState=WindowState.Minimized;
            else Minify(pointer);
        }
        internal void SquareReleased(bool doubleClick)
        {
            if(!mini)return;
            squareClick.Stop();
            // 等待系统双击间隔，防止第一次松开就还原窗口。
            if(!doubleClick)
            {
                squareClick.Interval=TimeSpan.FromMilliseconds(Forms.SystemInformation.DoubleClickTime);
                squareClick.Start();
                return;
            }
            if(resumeMaximized){Unminify();return;}
            mini=false;Frame();
            Fit(desktopSize,squareOrigin);
        }
        void OpenCard()
        {
            squareClick.Stop();
            if(!mini)return;
            mini=false;resumeMaximized=false;Frame();
            Fit(new Size(390,740),squareOrigin);
        }
        internal static Rect SquareBounds(Rect area,Point pointer)
        {
            return ClampWindow(area,pointer.X-BarHeight/2,pointer.Y-BarHeight/2,BarHeight,BarHeight);
        }
        internal void Minify(System.Drawing.Point? pointer=null)
        {
            if(mini)return;
            if(!maximized)RememberSize();
            resumeMaximized=maximized;
            // 方块未拖动时，展开仍使用原窗口的位置。
            squareOrigin=maximized?normal.TopLeft:new Point(Window.Left,Window.Top);
            // 直接隐藏工作台并进入方块，避免最大化窗口先恢复到中间尺寸并触发布局。
            maximized=false;mini=true;Frame();
            Layout();
            Window.Width=Window.Height=BarHeight;
            if(pointer.HasValue)
            {
                var mouse=pointer.Value;
                var area=WorkArea(Forms.Screen.FromPoint(mouse));
                ApplyBounds(SquareBounds(area,new Point(mouse.X*scale,mouse.Y*scale)));
            }
            SavePanel();
        }
        internal void Unminify()
        {
            if(!mini)return;
            squareClick.Stop();
            mini=false;maximized=resumeMaximized;resumeMaximized=false;Frame();
            if(maximized)
            {
                var area=WorkArea(ScreenAtHeader(HeaderTop));
                var origin=squareOrigin??new Point(Window.Left,Window.Top);
                normal=ClampWindow(area,origin.X,origin.Y,fullWidth,fullHeight);
                ApplyBounds(area);SavePanel();
            }
            else Fit(new Size(fullWidth,fullHeight),squareOrigin);
        }

        static string Summary(List<Entry> data,long now)
        {
            int running=data.Count(x=>x.Category(now)==Group.Running);
            int review=data.Count(x=>x.Category(now)==Group.Review);
            return "执行 "+running+"  待看 "+review+"  待验证 "+data.Count(x=>x.Category(now)==Group.Verify)+"  未读 "+data.Count(x=>x.Unread);
        }

        static TextBlock Text(string value,int size,string ink)
        {
            return new TextBlock { Text=value, FontSize=size, Foreground=Ink(ink), TextTrimming=TextTrimming.CharacterEllipsis,
                VerticalAlignment=VerticalAlignment.Center };
        }

        void AddRow(Entry e,long now)
        {
            int group=(int)e.Category(now);
            var b=new Button { Background=e.Unread ? Ink("#E7F0FF") : Brushes.White, HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Padding=new Thickness(12,10,12,10), Margin=new Thickness(0,0,0,5), ToolTip=e.Title+"\n"+e.Project+"\n单击打开会话，右键复制标题或链接" };
            var lines=new StackPanel();
            var top=new DockPanel();
            var time=Text(e.Time(now),12,colors[group]);
            time.FontFamily=new FontFamily("Consolas");
            time.Margin=new Thickness(9,0,0,0);
            DockPanel.SetDock(time,Dock.Right);
            top.Children.Add(time);
            if(e.Status=="inProgress") clocks.Add(e,time);
            var title=Text((e.Unread ? "●  " : "")+e.Title,13,e.Unread ? "#174DA6" : "#172B43");
            title.FontWeight=FontWeights.SemiBold;
            top.Children.Add(title);
            lines.Children.Add(top);
            var sub=new DockPanel {Margin=new Thickness(0,6,0,0)};
            var flow=new Button {Content="查看流程",FontSize=11,Foreground=Ink("#225892"),Padding=new Thickness(6,2,6,2),Background=Ink("#E6F0FB")};
            DockPanel.SetDock(flow,Dock.Right);
            flow.Click+=(s,a)=>{a.Handled=true;OpenEntry(e);};
            sub.Children.Add(flow);
            var label=Text(e.Label(now),11,colors[group]);
            label.Margin=new Thickness(0,0,9,0);
            if(e.Category(now)==Group.Review && e.Status=="inProgress") label.ToolTip="超过一小时无更新，可能仍在运行";
            sub.Children.Add(label);
            sub.Children.Add(Text(e.Project,11,"#637792"));
            lines.Children.Add(sub);
            b.Content=lines;
            b.Click+=(s,a)=>OpenEntry(e);
            b.ContextMenu=new ContextMenu{Style=(Style)Window.FindResource("Flyout")};
            foreach(string name in new[]{"复制标题","复制会话链接"})
            {
                var item=new MenuItem {Header=name};
                item.Click+=(s,a)=>{
                    try { Clipboard.SetText(name=="复制标题" ? e.Title : e.Link); }
                    catch(System.Runtime.InteropServices.ExternalException){ sync.Text="剪贴板正忙，请重试。"; }
                };
                b.ContextMenu.Items.Add(item);
            }
            rows.Children.Add(b);
        }

        internal void RefreshCards()
        {
            if(previous!=null)Draw(previous,Store.Now);
        }
        public void Draw(List<Entry> data,long now)
        {
            data=data.Where(x=>!Options.Archived(x.Id) || x.Status=="inProgress").ToList();
            foreach(var entry in data)entry.PendingVerification=Options.Pending(entry);
            var groups=data.ToLookup(x=>(int)x.Category(now));
            string summary=Summary(data,now);
            if(tray!=null) tray.Text="Codex  ·  "+summary;
            int attention=data.Count(x=>x.Request!=null || x.Unread || x.PendingVerification);
            int count=attention>0 ? attention : groups[(int)Group.Running].Count();
            Find<TextBlock>("BadgeText").Text=count>99?"99+":count.ToString();
            Find<Border>("Badge").Background=Ink(attention>0?"#FFD088":"#64E5C3");
            Find<Grid>("Square").ToolTip=summary+" · 单击打开任务卡片，双击打开完整工作台，按住拖动";
            if(!ChatView.AnyBusy && (board==null || !board.Busy))heading.Text="Codex 任务中心";
            // 列表没变化时只更新计时器，保留焦点、滚动位置和右键菜单。
            string key=String.Join("\n",data.Select(x=>String.Join("|",x.Id,x.Turn,x.Title,x.Project,x.Status,x.Request,x.Unread,x.Category(now),x.End)));
            if(key==lastLayout)
            {
                foreach(var pair in clocks) pair.Value.Text=pair.Key.Time(now);
                previous=data;
                return;
            }
            bool newActive=previous!=null && data.Any(x=>x.Category(now)==Group.Running && !previous.Any(y=>y.Id==x.Id && y.Turn==x.Turn));
            clocks.Clear();
            rows.Children.Clear();
            for(int i=0;i<tabs.Length;i++)
            {
                var items=groups[i].ToList();
                tabs[i].Content=names[i]+" "+items.Count;
                tabs[i].FontSize=items.Count>99?10:12;
                tabs[i].FontWeight=FontWeights.SemiBold;
                tabs[i].Background=Ink(filter==i ? colors[i] : tints[i]);
                tabs[i].Foreground=filter==i ? Brushes.White : Ink(colors[i]);
                if(filter!=-1 && filter!=i) continue;
                if(items.Count==0 && filter==-1 && (i>0 || data.Count==0)) continue;
                string section=new[]{"当前任务","待查看 · 需要回复、授权或运行异常","待验证 · 等待你验证处理结果","已完成 · "+items.Count(x=>x.Unread)+" 项未确认 · 已查看保留 24 小时"}[i];
                var caption=Text(section,11,"#5F7188");
                caption.Margin=new Thickness(3,8,0,7);
                rows.Children.Add(caption);
                foreach(var entry in items) AddRow(entry,now);
                if(items.Count==0) Empty(i==0 ? "当前没有正在执行的任务" : "暂无相关任务");
            }
            if(rows.Children.Count==0) Empty("最近 24 小时没有本地任务");
            if(newActive && filter==-1) Find<ScrollViewer>("Scroller").ScrollToTop();
            lastLayout=key;
            previous=data;
        }

        void Empty(string message)
        {
            var line=Text(message,13,"#6C7F96");
            line.Margin=new Thickness(3,15,3,18);
            line.HorizontalAlignment=HorizontalAlignment.Center;
            rows.Children.Add(line);
        }

        internal void Refresh()
        {
            if(loading || closed) return;
            if(!Store.HistoryAvailable)
            {
                if(previous==null)Draw(new List<Entry>(),Store.Now);
                sync.Text="本地会话库未连接";
                sync.ToolTip="仍可使用 Jira、项目和终端。独立 Codex CLI 登录后可发起对话。";
                return;
            }
            loading=true;
            // 首次刷新可能早于主消息循环，必须显式回到窗口线程更新界面和错误提示。
            var dispatcher=Window.Dispatcher;
            var pendingReviews=new HashSet<string>(Options.IssueChats.Keys.Where(id=>!Options.ThreadReviews.ContainsKey(id)));
            pendingReviews.UnionWith(Options.Plans.Where(p=>p.Thread!=null && !p.Done).Select(p=>p.Thread));
            pendingReviews.UnionWith(Options.ThreadReviews.Values.Where(r=>r!=null && r.Pending).Select(r=>r.Thread));
            pendingReviews.ExceptWith(Options.Archives.Keys);
            Task.Run(()=>Store.Load(pendingReviews)).ContinueWith(result=>{
                if(!dispatcher.HasShutdownStarted)
                    dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>FinishRefresh(result)));
            },TaskScheduler.Default);
        }

        void FinishRefresh(Task<TaskSnapshot> result)
        {
            Window.Dispatcher.VerifyAccess();
            try
            {
                var snapshot=result.GetAwaiter().GetResult();
                if(closed) return;
                foreach(var item in snapshot.Current.Concat(snapshot.Ended))
                {
                    IssueLink link;
                    if(Options.IssueChats.TryGetValue(item.Id,out link) && link!=null)item.Issue=link;
                    if(item.Issue!=null)item.Title="Jira   "+item.Issue.Key+"  "+item.Issue.Summary;
                }
                ChatView.Sync(snapshot.Current);
                if(board!=null) board.Sync(snapshot.Current);
                Draw(snapshot.Current,Store.Now);
                foreach(var entry in completions.Collect(snapshot.Ended))
                    if(notifying && !Options.Archived(entry.Id))
                    {
                        if(entry.Request=="待批准权限")PermissionRequested(entry.Id);
                        else if(entry.Status=="failed")pending.Enqueue(entry);
                    }
                ShowNextNotice();
                sync.Foreground=Ink("#61748B");
                sync.Text="每 3 秒刷新  ·  "+DateTime.Now.ToString("HH:mm:ss");
                sync.ToolTip="已结束任务从 "+DateTimeOffset.FromUnixTimeSeconds(Store.Since).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")+" 开始统计。文字提问为推测，权限提醒需要信任本地钩子。";
            }
            catch(Exception ex)
            {
                if(closed) return;
                sync.Text=previous==null ? "读取失败 · 悬停查看原因" : "更新失败 · 显示上次结果";
                sync.ToolTip=ex.Message;
                sync.Foreground=Ink("#B54231");
                if(tray!=null) tray.Text="Codex 任务中心 · 更新失败";
            }
            finally { loading=false; }
        }

        internal readonly Preferences Options;
        internal bool Notify {get{return notifying;}}
        internal JiraBoard Board {get{return board;}}
        readonly string testBook;
        const double WideWidth=900,WideHeight=600;
        Size desktopSize=new Size(1280,800),cardSize=new Size(380,540);
        bool Wide
        {
            get
            {
                if(mini)return false;
                if(Window.Width>=WideWidth && Window.Height>=WideHeight)return true;
                var area=WorkArea(ScreenAtHeader(HeaderTop));
                return Window.Width>=Math.Min(area.Width,WideWidth) && Window.Height>=Math.Min(area.Height,WideHeight);
            }
        }
        internal void Configure(bool notify,bool pinned)
        {
            notifying=notify;
            Window.Topmost=pinned;
            if(!notify)ClearNotices();
            SetTools();
            SavePanel();
        }
        bool pendingSave;
        void SavePanel()
        {
            if(testBook!=null || pendingSave)return;
            pendingSave=true;
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                pendingSave=false;
                if(!closed)WritePanel();
            }));
        }
        void WritePanel()
        {
            if(testBook!=null || double.IsNaN(Window.Left) || double.IsNaN(Window.Top))return;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(config));
                File.WriteAllLines(config,new[]{((int)Math.Round(maximized?normal.Left:Window.Left)).ToString(),((int)Math.Round(maximized?normal.Top:HeaderTop)).ToString(),
                    Window.Topmost?"1":"0",notifying?"1":"0",mini?"2":maximized?"3":"0",
                    ((int)Math.Round(fullWidth)).ToString(),((int)Math.Round(fullHeight)).ToString()});
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        void EnsureBoard()
        {
            if(board==null)
            {
                board=new JiraBoard(testBook,this);
                Find<ContentControl>("Desktop").Content=board.Root;
                board.Sync(previous??new List<Entry>());
            }
        }
        void Layout()
        {
            bool wide=Wide;
            if(wide)EnsureBoard();
            foreach(string id in new[]{"Tabs","Scroller","Foot"})
                Find<FrameworkElement>(id).Visibility=mini || wide ? Visibility.Collapsed : Visibility.Visible;
            var desktop=Find<ContentControl>("Desktop");
            desktop.Visibility=wide ? Visibility.Visible : Visibility.Collapsed;
            if(wide)
            {
                double factor=Math.Min((Window.Width-22)/(WideWidth-22),(Window.Height-BarHeight)/(WideHeight-BarHeight));
                desktop.LayoutTransform=factor<1 ? new ScaleTransform(factor,factor) : Transform.Identity;
            }
            Find<Grid>("Resizers").Visibility=mini || maximized ? Visibility.Collapsed : Visibility.Visible;
        }
        internal static Rect ResizeBounds(Rect area,Rect start,string edge,double dx,double dy)
        {
            var r=ClampWindow(area,start.Left,start.Top,start.Width,start.Height);
            double l=r.Left,t=r.Top,right=r.Right,b=r.Bottom;
            double minW=Math.Min(380,area.Width),minH=Math.Min(290,area.Height);
            if(edge.Contains("L"))l=Math.Max(area.Left,Math.Min(l+dx,right-minW));
            if(edge.Contains("R"))right=Math.Min(area.Right,Math.Max(right+dx,l+minW));
            if(edge.Contains("T"))t=Math.Max(area.Top,Math.Min(t+dy,b-minH));
            if(edge.Contains("B"))b=Math.Min(area.Bottom,Math.Max(b+dy,t+minH));
            return new Rect(l,t,right-l,b-t);
        }
        void ConnectEdges()
        {
            foreach(System.Windows.Controls.Primitives.Thumb thumb in Find<Grid>("Resizers").Children)
            {
                var start=new Rect();
                var area=new Rect();
                var at=new System.Drawing.Point();
                thumb.DragStarted+=(s,e)=>{
                    start=new Rect(Window.Left,Window.Top,Window.Width,Window.Height);
                    area=WorkArea(ScreenAtHeader(HeaderTop));
                    at=Forms.Cursor.Position;
                    RememberSize();
                };
                thumb.DragDelta+=(s,e)=>{
                    if(mini)return;
                    var pos=Forms.Cursor.Position;
                    Resize(ResizeBounds(area,start,(string)thumb.Tag,(pos.X-at.X)*scale,(pos.Y-at.Y)*scale));
                };
                thumb.DragCompleted+=(s,e)=>{RememberSize();SavePanel();};
            }
        }
        void RememberSize()
        {
            if(mini)return;
            if(Wide)desktopSize=new Size(Window.Width,Window.Height);
            else cardSize=new Size(Window.Width,Window.Height);
        }
        internal void Resize(Rect r)
        {
            fullWidth=r.Width;
            fullHeight=r.Height;
            ApplyBounds(r);
        }
        void Fit(Size target,Point? origin=null)
        {
            var area=WorkArea(ScreenAtHeader(HeaderTop));
            var position=origin??new Point(Window.Left,HeaderTop);
            double x=double.IsNaN(position.X)?area.Left:position.X;
            double y=double.IsNaN(position.Y)?area.Top:position.Y;
            Resize(ClampWindow(area,x,y,target.Width,target.Height));
            SavePanel();
        }
        public void Expand()
        {
            if(Window.WindowState==WindowState.Minimized)Window.WindowState=WindowState.Normal;
            if(mini)Unminify();
            if(!Wide){RememberSize();Fit(desktopSize);}
            if(Window.IsVisible)Window.Activate();
        }
        void OpenBoard()
        {
            if(InlinePrompt.Active)return;
            Expand();
            if(board!=null && !board.Busy)board.Jira();
        }
        void NewChat()
        {
            if(InlinePrompt.Active)return;
            Expand();
            if(board!=null && !board.Busy)board.NewChat();
        }
        public void AfterHandoff()
        {
            if(Window.Topmost && !mini)Minimize();
        }
        void NativeChat()
        {
            try {System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("codex://new"){UseShellExecute=true});AfterHandoff();}
            catch(Exception){heading.Text="无法打开 ChatGPT 客户端";}
        }
        void OpenEntry(Entry entry)
        {
            if(InlinePrompt.Active)return;
            Expand();
            if(board!=null && !board.Busy)board.OpenEntry(previous==null ? entry : previous.FirstOrDefault(x=>x.Id==entry.Id)??entry);
        }
        void OpenSettings()
        {
            if(InlinePrompt.Active)return;
            Expand();
            if(board!=null && !board.Busy)board.Settings(true);
        }

        void ClearNotices()
        {
            pending.Clear();
            if(notice!=null) notice.Close();
        }

        readonly HashSet<string> checkingApproval=new HashSet<string>();
        async void PermissionRequested(string id)
        {
            if(closed || !notifying || ChatView.Handling(id) || !checkingApproval.Add(id))return;
            try
            {
                // 钩子也会在自动审核之前触发。仅在服务明确等待人工审批时提醒。
                await Task.Delay(1200);
                if(closed || !notifying || ChatView.Handling(id))return;
                var state=await Task.Run(()=>SharedServer.Inspect(id));
                var current=previous==null?null:previous.FirstOrDefault(x=>x.Id==id && x.Status=="inProgress");
                if(closed || !notifying || current==null || state!="waitingOnApproval")return;
                pending.Enqueue(new Entry{Id=id,Turn=current.Turn,Request="待批准权限",Status="inProgress",Start=Store.Now,Title=current.Title,Project=current.Project});
                ShowNextNotice();
                await Task.Delay(8500);
            }
            catch(Exception){}
            finally{checkingApproval.Remove(id);}
        }

        internal void WorktreeWarning(Entry task,Workspace work)
        {
            if(closed || !notifying || tray==null)return;
            pending.Enqueue(new Entry{Id=task.Id,Turn=task.Turn,Title=work.Retained,Request=work.Key+" · 工作区已保留",Status="completed",DirectoryPath=work.Folder,Project=task.Project});
            ShowNextNotice();
        }
        internal Window CreateNotice(Entry entry)
        {
            Rect area=WorkArea(ScreenAtHeader(HeaderTop));
            var popup=new Window {
                Title="Codex 任务提醒", Width=344, Height=110,
                Left=area.Right-360, Top=area.Bottom-126, WindowStartupLocation=WindowStartupLocation.Manual,
                WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize, AllowsTransparency=true,
                Background=Brushes.Transparent, ShowInTaskbar=false, ShowActivated=false, Topmost=true,
                FontFamily=Window.FontFamily, Cursor=Cursors.Hand
            };
            var box=new Border { Background=Ink("#FFFFFF"), CornerRadius=new CornerRadius(14),
                Padding=new Thickness(16,12,11,12), BorderBrush=Ink("#DCE3EB"), BorderThickness=new Thickness(1) };
            var layout=new DockPanel();
            var dismiss=new Button { Content="×", FontSize=19, Width=26, Height=26,
                Background=Brushes.Transparent, BorderThickness=new Thickness(0), Foreground=Ink("#52647A"),
                VerticalAlignment=VerticalAlignment.Top, ToolTip="关闭提醒" };
            dismiss.Click+=(s,e)=>popup.Close();
            DockPanel.SetDock(dismiss,Dock.Right);
            layout.Children.Add(dismiss);
            var lines=new StackPanel { Background=Brushes.Transparent, ToolTip="点击打开对应会话" };
            bool ok=entry.Request==null && entry.Status=="completed";
            lines.Children.Add(Text(entry.Request ?? (ok ? (entry.PendingVerification?"AI 已处理 · 待验证":"✓  任务已完成") : "!  任务失败"),13,ok ? "#007763" : "#995617"));
            var title=Text(entry.Title,15,"#142C49");
            title.FontWeight=FontWeights.SemiBold;
            title.Margin=new Thickness(0,6,0,5);
            lines.Children.Add(title);
            lines.Children.Add(Text(entry.Project+"  ·  "+(entry.Request==null ? entry.Time(Store.Now) : "点击查看"),12,"#536E89"));
            lines.MouseLeftButtonUp+=(s,e)=>{
                popup.Close();
                if(entry.Request!="待批准权限"){OpenEntry(entry);return;}
                if(!Conversation.Desktop){OpenEntry(entry);return;}
                try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(entry.Link){UseShellExecute=true});AfterHandoff();}
                catch(Exception){OpenEntry(entry);}
            };
            layout.Children.Add(lines);
            box.Child=layout;
            popup.Content=box;
            return popup;
        }

        // 独立提醒不依赖系统托盘气泡，折叠或隐藏主窗口时也不抢占输入焦点。
        void ShowNextNotice()
        {
            if(closed || !notifying || pending.Count==0 || notice!=null) return;
            var entry=pending.Dequeue();
            var popup=CreateNotice(entry);
            var timeout=new DispatcherTimer { Interval=TimeSpan.FromSeconds(8) };
            timeout.Tick+=(s,e)=>popup.Close();
            popup.Closed+=(s,e)=>{
                timeout.Stop();
                notice=null;
                if(pending.Count>0) Window.Dispatcher.BeginInvoke(new Action(ShowNextNotice));
            };
            popup.Show();
            notice=popup;
            timeout.Start();
            System.Media.SystemSounds.Asterisk.Play();
        }

        // 统一使用 WPF 的逻辑坐标，保留左侧或上方显示器的负坐标。
        readonly double scale=SystemParameters.PrimaryScreenWidth/Forms.Screen.PrimaryScreen.Bounds.Width;
        double HeaderTop { get { return Window.Top; } }
        Forms.Screen ScreenAtHeader(double y)
        {
            if(double.IsNaN(Window.Left) || double.IsNaN(y)) return Forms.Screen.PrimaryScreen;
            return Forms.Screen.FromPoint(new System.Drawing.Point((int)((Window.Left+Window.Width/2)/scale),(int)((y+BarHeight/2)/scale)));
        }
        Rect WorkArea(Forms.Screen screen)
        {
            var a=screen.WorkingArea;
            return new Rect(a.Left*scale,a.Top*scale,a.Width*scale,a.Height*scale);
        }
        internal static Rect ClampWindow(Rect area,double x,double y,double width,double height)
        {
            width=Math.Min(width,area.Width);
            height=Math.Min(height,area.Height);
            return new Rect(Math.Max(area.Left,Math.Min(x,area.Right-width)),
                Math.Max(area.Top,Math.Min(y,area.Bottom-height)),width,height);
        }
        void ApplyBounds(Rect rect)
        {
            if(Window.Left!=rect.Left)Window.Left=rect.Left;
            if(Window.Top!=rect.Top)Window.Top=rect.Top;
            if(Window.Width!=rect.Width)Window.Width=rect.Width;
            if(Window.Height!=rect.Height)Window.Height=rect.Height;
            if(!mini && !maximized){fullWidth=rect.Width;fullHeight=rect.Height;}
            Layout();
        }
        void Restore()
        {
            string mode="0";
            Window.Left=SystemParameters.WorkArea.Right-Window.Width-8;
            Window.Top=SystemParameters.WorkArea.Top+10;
            try
            {
                string[] lines=File.ReadAllLines(config);
                if(lines.Length>=5)
                {
                    if(lines.Length>=7)
                    {
                        fullWidth=Math.Max(380,int.Parse(lines[5]));
                        fullHeight=Math.Max(290,int.Parse(lines[6]));
                    }
                    Window.Left=int.Parse(lines[0]);
                    Window.Top=int.Parse(lines[1]);
                    Window.Topmost=lines[2]=="1";
                    notifying=lines[3]=="1";
                    mode=lines[4];
                }
            }
            catch(Exception) { }
            SetTools();
            if(mode=="2")
            {
                // 保存的是方块左上角，按方块尺寸选择显示器并限制边界。
                Window.Width=fullWidth;
                Window.Height=fullHeight;
                Minify();
                squareOrigin=null;
                ApplyBounds(ClampWindow(WorkArea(ScreenAtHeader(HeaderTop)),Window.Left,Window.Top,BarHeight,BarHeight));
                return;
            }
            var area=WorkArea(ScreenAtHeader(HeaderTop));
            ApplyBounds(ClampWindow(area,Window.Left,Window.Top,fullWidth,fullHeight));
            if(mode=="3")ToggleMaximize();
        }

        public void Reveal()
        {
            if(closed) return;
            Window.Show();
            Window.WindowState=WindowState.Normal;
            if(mini)Unminify();
            Window.Activate();
            Refresh();
        }

        public void Start()
        {
            Restore();
            // 直接从程序资源按系统缩放选图，避免快捷方式和系统缓存保留旧版图标。
            var assembly=Assembly.GetExecutingAssembly();
            var iconStream=assembly.GetManifestResourceStream("TaskCenterBlue.ico");
            var icon=iconStream==null ? System.Drawing.Icon.ExtractAssociatedIcon(assembly.Location) : new System.Drawing.Icon(iconStream,Forms.SystemInformation.SmallIconSize);
            if(iconStream==null)Window.Icon=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            else
            {
                iconStream.Position=0;
                var frames=new System.Windows.Media.Imaging.IconBitmapDecoder(iconStream,System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                Window.Icon=frames.Frames.Last();
            }
            tray=new Forms.NotifyIcon { Icon=icon, Text="Codex 任务中心",Visible=true };
            var menu=new Forms.ContextMenu();
            menu.MenuItems.Add("打开任务中心",(s,e)=>Reveal());
            menu.MenuItems.Add("我的计划",(s,e)=>{if(InlinePrompt.Active)return;Expand();if(board!=null && !board.Busy)board.OpenPlans();});
            menu.MenuItems.Add("Jira 工作台",(s,e)=>OpenBoard());
            menu.MenuItems.Add("新建聊天",(s,e)=>NewChat());
            if(Conversation.Desktop)menu.MenuItems.Add("在 ChatGPT 中新建",(s,e)=>NativeChat());
            menu.MenuItems.Add("设置",(s,e)=>OpenSettings());
            menu.MenuItems.Add("退出",(s,e)=>{exiting=true;Window.Close();exiting=false;});
            tray.ContextMenu=menu;
            tray.MouseClick+=(s,e)=>{
                if(e.Button!=Forms.MouseButtons.Left)return;
                if(Window.IsVisible && Window.WindowState!=WindowState.Minimized && !mini)Window.WindowState=WindowState.Minimized;
                else Reveal();
            };
            Window.Closing+=(s,e)=>{
                if(InlinePrompt.Active){e.Cancel=true;return;}
                if(!exiting && !Options.ExitOnClose){e.Cancel=true;SavePanel();Window.WindowState=WindowState.Minimized;return;}
                if((board!=null && (board.Busy || board.CheckingWorktrees)) || ChatView.AnyBusy) { e.Cancel=true; Expand();heading.Text="请先完成操作或撤回排队消息"; }
            };
            Window.Closed+=(s,e)=>{
                closed=true;squareClick.Stop();
                ChatView.CloseAll();
                if(board!=null) board.Dispose();
                ClearNotices();
                timer.Stop();
                tray.Dispose();
                menu.Dispose();
                icon.Dispose();if(iconStream!=null)iconStream.Dispose();
                WritePanel();
            };
            Window.Show();
            var dispatcher=Window.Dispatcher;
            PermissionBridge.Listen(id=>{
                if(!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(new Action(()=>PermissionRequested(id)));
            });
            timer.Tick+=(s,e)=>Refresh();
            timer.Start();
            Window.Dispatcher.BeginInvoke(new Action(Refresh));
            if(Options.AutoLogin && !String.IsNullOrEmpty(Options.Secret))
                Window.Dispatcher.BeginInvoke(new Action(()=>{if(!closed){EnsureBoard();board.AutoConnect();}}));
        }
    }
}
