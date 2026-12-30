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
    sealed partial class Panel
    {
        public readonly Window Window;
        readonly StackPanel rows;
        readonly TextBlock sync, heading;
        readonly Dictionary<Conversation,string> computerSessions=new Dictionary<Conversation,string>();
        readonly Button[] tabs;
        readonly string[] names = {"执行中","待查看","待验证","待部署","已完成"};
        readonly string[] colors = {"#007F6A","#AB5B12","#6350AC","#11699D","#43699D"};
        readonly string[] tints = {"#E2F3EF","#FCF0D8","#EFEAFF","#E1F3FC","#E2ECFB"};
        readonly DispatcherTimer timer = new DispatcherTimer { Interval=TimeSpan.FromSeconds(3) };
        readonly Dictionary<Entry,TextBlock> clocks = new Dictionary<Entry,TextBlock>();
        readonly string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexTaskCenter","panel.txt");
        double fullHeight,fullWidth=380;
        bool mini,exiting,squareClicked;
        const double BarHeight=76;
        bool maximized,resumeMaximized;
        Rect normal;
        Point? squareOrigin;
        List<Entry> previous;
        int taskbarCount=-1;
        readonly CompletionTracker completions=new CompletionTracker();
        sealed class Reminder
        {
            internal Entry Entry;
        }
        readonly Queue<Reminder> pending=new Queue<Reminder>();
        Window notice;
        JiraBoard board;
        string lastSyncError;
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
            ImePlacement.Install();
            testBook=sampleBook;
            InlinePrompt.Owner=this;
            try { Options=sampleBook==null ? Preferences.Load(Path.Combine(Store.SettingsDir,"preferences.json"),true) : new Preferences(); }
            catch(Exception){Options=new Preferences();}
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Panel.xaml"))
                Window=(Window)XamlReader.Load(stream);
            ScrollThumbSize.UseOn(Window);
            Window.SourceInitialized+=(s,e)=>{
                var source=(System.Windows.Interop.HwndSource)PresentationSource.FromVisual(Window);
                source.AddHook(ThumbnailMessage);
                if(mini)SetMiniThumbnail();
            };
            Window.Resources["CheckMark"]=ActionIcons.Check;
            Find<ContentControl>("CopyImageMark").Content=ActionIcons.Copy(Ink("#354860"));
            fullHeight = Window.Height;
            Window.Height=fullHeight;
            heading=Find<TextBlock>("Heading");
            Find<DockPanel>("TitleArea").SizeChanged+=(s,e)=>{if(e.WidthChanged)ArrangeComputerActivity();};
            rows=Find<StackPanel>("Rows");
            sync=Find<TextBlock>("Sync");
            tabs=new[]{ Find<Button>("Running"),Find<Button>("Review"),Find<Button>("Verify"),Find<Button>("Deploy"),Find<Button>("Done") };
            Find<Grid>("Tabs").SizeChanged+=(s,e)=>{if(e.WidthChanged)ArrangeFilters(e.NewSize.Width);};
            for(int i=0;i<tabs.Length;i++)
            {
                int index=i;
                tabs[i].Click+=(s,e)=>{
                    filter=filter==index ? -1 : index;
                    lastLayout=null;
                    if(previous!=null) Draw(previous, Store.Now);
                    Find<ScrollViewer>("Scroller").ScrollToTop();
                };
            }
            var header=Find<Border>("Header");
            Point? press=null;
            bool dragging=false,squareDoubleClick=false;
            Window.DpiChanged+=(s,e)=>Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                if(closed || !Window.IsLoaded || (!mini && !maximized))return;
                // 从低缩放屏移入高缩放屏后，方块实际像素变大，需按新尺寸检查一次边界。
                var area=WorkArea(HeaderScreen());
                var position=Origin;
                ApplyBounds(mini?ClampWindow(area,position.X,position.Y,BarHeight,BarHeight):area);
            }));
            header.MouseLeftButtonDown+=(s,e)=>{
                if(e.Handled) return;
                if(!mini && e.ClickCount==2) { ToggleMaximize(); return; }
                // 只接受方块内的连续两次点击，缩小按钮的点击和拖动都不计入。
                squareDoubleClick=mini && squareClicked && e.ClickCount>1;
                squareClicked=false;
                press=e.GetPosition(Window);
                header.CaptureMouse();
            };
            header.MouseLeftButtonUp+=(s,e)=>{
                bool click=mini && press.HasValue && !dragging;
                bool moved=dragging;
                header.ReleaseMouseCapture();
                if(click && squareDoubleClick)Unminify();
                else if(moved)SavePanel();
                else squareClicked=click;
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
                // 普通窗口和卡片跨屏时只移动位置，不重新排版或按当前显示器裁剪。
                var point=new Point(mouse.X*scale-press.Value.X,mouse.Y*scale-press.Value.Y);
                if(mini)point=ClampWindow(WorkArea(Forms.Screen.FromPoint(mouse)),point.X,point.Y,BarHeight,BarHeight).TopLeft;
                MoveToPixels((int)Math.Round(point.X/scale),(int)Math.Round(point.Y/scale));
            };
            Find<Button>("Maximize").Click+=(s,e)=>ToggleMaximize();
            Find<Button>("Minimize").Click+=(s,e)=>Minimize(Forms.Cursor.Position);
            Find<Button>("GoPlan").Click+=(s,e)=>{if(InlinePrompt.Active)return;Expand();if(board!=null && !board.Busy)board.OpenPlans();};
            Find<Button>("Jira").Click+=(s,e)=>OpenBoard();
            Find<Button>("Chat").Click+=(s,e)=>NewChat();
            Find<Button>("Options").Click+=(s,e)=>OpenSettings();
            var actions=new ContextMenu{Style=(Style)Window.FindResource("Flyout")};
            var size=new MenuItem{Header="展开完整工作台"};
            var square=new MenuItem{Header="缩为小方块"};
            var chat=new MenuItem{Header="新建对话",InputGestureText="Ctrl+N"};
            var native=new MenuItem{Header="在 ChatGPT 中新建聊天"};
            var preferences=new MenuItem{Header="设置"};
            actions.Opened+=(s,e)=>{
                size.Visibility=Wide?Visibility.Collapsed:Visibility.Visible;
                square.IsEnabled=!mini;
            };
            size.Click+=(s,e)=>Expand();
            square.Click+=(s,e)=>Minify(Forms.Cursor.Position);
            chat.Click+=(s,e)=>NewChat();
            native.Visibility=Conversation.Desktop?Visibility.Visible:Visibility.Collapsed;
            native.Click+=(s,e)=>NativeChat();
            preferences.Click+=(s,e)=>OpenSettings();
            actions.Items.Add(size);actions.Items.Add(square);
            actions.Items.Add(new Separator());actions.Items.Add(chat);actions.Items.Add(native);
            actions.Items.Add(new Separator());actions.Items.Add(preferences);
            header.ContextMenu=actions;
            Find<Button>("Quit").Click+=(s,e)=>Window.Close();
            Find<Button>("Quit").MouseEnter+=(s,e)=>{var b=(Button)s;b.Background=Ink("#C42B1C");b.Foreground=Brushes.White;};
            Find<Button>("Quit").MouseLeave+=(s,e)=>{var b=(Button)s;b.Background=Brushes.Transparent;b.Foreground=Ink("#44566C");};
            ConnectEdges();
            Find<Button>("Bell").Click+=(s,e)=>Configure(!notifying);
            Find<Button>("Refresh").Content=ActionIcons.Icon(ActionIcons.Refresh,Ink("#526782"));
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
            System.Windows.Automation.AutomationProperties.SetHelpText(Find<Button>("Minimize"),Options.MinimizeToTaskbar?"最小化到任务栏":"缩为小方块");
            System.Windows.Automation.AutomationProperties.SetHelpText(Find<Button>("Quit"),Options.ExitOnClose?"退出任务中心":"最小化到任务栏，右键托盘图标可退出");
            var bell=Find<Button>("Bell");
            bell.Foreground=Ink(notifying ? "#0969BD" : "#8795A6");
            bell.Content=notifying ? "\uEA8F" : "\uE7ED";
            bell.ToolTip=notifying ? "关闭错误提醒" : "开启错误提醒";
        }

        void Frame()
        {
            Window.Topmost=mini;
            SetMiniThumbnail();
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
            System.Windows.Automation.AutomationProperties.SetName(Find<Button>("Maximize"),maximized?"还原窗口":"最大化");
        }
        void BringWorkbenchForward()
        {
            if(mini || !Window.IsVisible || Window.WindowState==WindowState.Minimized)return;
            // 取消置顶后只在本次操作中移到普通窗口最前面，用户切换应用时不再抢回焦点。
            var hwnd=new System.Windows.Interop.WindowInteropHelper(Window).Handle;
            const uint keepSize=1,keepPosition=2,noActivate=16,keepOwnerOrder=512;
            if(hwnd!=IntPtr.Zero)SetWindowPos(hwnd,IntPtr.Zero,0,0,0,0,keepSize|keepPosition|noActivate|keepOwnerOrder);
            Window.Activate();
        }
        internal void ToggleMaximize()
        {
            if(mini)Unminify();
            if(!maximized)
            {
                var area=WorkArea(HeaderScreen());
                RememberSize();
                normal=new Rect(Origin,new Size(Window.Width,Window.Height));
                maximized=true;Frame();ApplyBounds(area);
            }
            else
            {
                maximized=false;Frame();
                ApplyBounds(normal);
            }
            BringWorkbenchForward();
            SavePanel();
        }
        void Minimize(System.Drawing.Point? pointer=null)
        {
            if(Options.MinimizeToTaskbar)Window.WindowState=WindowState.Minimized;
            else Minify(pointer);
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
            squareOrigin=maximized?normal.TopLeft:Origin;
            // 直接隐藏工作台并进入方块，避免最大化窗口先恢复到中间尺寸并触发布局。
            maximized=false;mini=true;squareClicked=false;Frame();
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
            mini=false;maximized=resumeMaximized;resumeMaximized=false;Frame();
            if(maximized)
            {
                var area=WorkArea(HeaderScreen());
                var origin=squareOrigin??Origin;
                normal=ClampWindow(area,origin.X,origin.Y,fullWidth,fullHeight);
                ApplyBounds(area);SavePanel();
            }
            else if(squareOrigin.HasValue && fullWidth>=WideWidth){Resize(new Rect(squareOrigin.Value,new Size(fullWidth,fullHeight)));SavePanel();}
            else Fit(desktopSize);
            BringWorkbenchForward();
        }

        static string Summary(List<Entry> data,long now)
        {
            int running=data.Count(x=>x.Category(now)==Group.Running);
            int review=data.Count(x=>x.Category(now)==Group.Review);
            return "执行 "+running+"  待看 "+review+"  待验证 "+data.Count(x=>x.Category(now)==Group.Verify)+"  待部署 "+data.Count(x=>x.Category(now)==Group.Deploy)+"  未读 "+data.Count(x=>x.Unread);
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
                Padding=new Thickness(12,10,12,10), Margin=new Thickness(0,0,0,5), ToolTip=e.Title+"\n"+e.Project };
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
                    try { Clipboard.SetText(name=="复制标题" ? e.Title : e.Link);if(board!=null)board.ReportResult("已"+name); }
                    catch(System.Runtime.InteropServices.ExternalException ex){if(board!=null)board.ReportError("复制失败",ex);}
                };
                b.ContextMenu.Items.Add(item);
            }
            rows.Children.Add(b);
        }

        internal void RefreshCards()
        {
            if(previous!=null)Draw(previous,Store.Now);
        }
        // 只向任务栏提交角标，保留窗口标题和预览中的原始应用图标。
        internal static ImageSource CountIcon(int count)
        {
            if(count<=0)return null;
            var layer=new DrawingGroup();
            using(var drawing=layer.Open())
            {
                const double centerY=8.5;
                double width=count>99?23:count>9?20:17;
                const double x=0;
                drawing.DrawRectangle(Brushes.Transparent,null,new Rect(0,centerY-width/2,width,width));
                drawing.DrawRoundedRectangle(Ink("#25262B"),null,new Rect(x,0,width,centerY*2),centerY,centerY);
                var text=new FormattedText(count>99?"99":count.ToString(),System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),
                    count>99?11:count>9?13:15.5,Brushes.White,1);
                var digits=text.BuildGeometry(new Point());
                var rect=digits.Bounds;
                // 数字取字形可见范围，加号用同一条中心线绘制，避免字体基线使加号偏低。
                const double plus=6,space=1;
                var start=x+(width-rect.Width-(count>99?plus+space:0))/2;
                drawing.PushTransform(new TranslateTransform(start-rect.X,centerY-rect.Y-rect.Height/2));
                drawing.DrawGeometry(Brushes.White,null,digits);
                drawing.Pop();
                if(count>99)
                {
                    double cx=start+rect.Width+space+plus/2;
                    const double weight=1.6;
                    drawing.DrawRectangle(Brushes.White,null,new Rect(cx-plus/2,centerY-weight/2,plus,weight));
                    drawing.DrawRectangle(Brushes.White,null,new Rect(cx-weight/2,centerY-plus/2,weight,plus));
                }
            }
            var image=new DrawingImage(layer);
            image.Freeze();
            return image;
        }
        void ArrangeFilters(double width)
        {
            if(width<=0)return;
            int columns=width>=510?tabs.Length:width>=282?3:2;
            var grid=Find<Grid>("Tabs");
            int slots=columns==tabs.Length?tabs.Length:6;
            if(grid.ColumnDefinitions.Count!=slots)
            {
                grid.ColumnDefinitions.Clear();
                for(int i=0;i<slots;i++)grid.ColumnDefinitions.Add(new ColumnDefinition());
            }
            for(int i=0;i<tabs.Length;i++)
            {
                var button=tabs[i];
                Grid.SetRow(button,i/columns);
                int span=slots/Math.Min(columns,tabs.Length-i/columns*columns);
                Grid.SetColumn(button,i%columns*span);
                Grid.SetColumnSpan(button,span);
                button.Margin=new Thickness(i%columns==0?0:3,i<columns?0:6,i%columns==columns-1?0:3,0);
                button.Height=columns==tabs.Length?38:32;
                button.Padding=new Thickness(2,0,2,0);
                button.FontSize=width/columns<108?11:12;
            }
        }
        void UpdateTaskbar(int count)
        {
            if(taskbarCount==count && Window.TaskbarItemInfo!=null)return;
            if(Window.TaskbarItemInfo==null)Window.TaskbarItemInfo=new System.Windows.Shell.TaskbarItemInfo();
            Window.TaskbarItemInfo.Overlay=CountIcon(count);
            Window.TaskbarItemInfo.Description=count==0?"Codex 任务中心":"Codex 任务中心 · "+count+" 条对话需要查看";
            taskbarCount=count;
        }
        readonly Dictionary<string,Entry> localRequests=new Dictionary<string,Entry>();
        readonly Dictionary<string,string> answeredRequests=new Dictionary<string,string>();
        internal IEnumerable<Entry> SessionEntries(List<Entry> entries)
        {
            if(localRequests.Count==0)return entries;
            // 新会话的第一次提问可能早于历史库写入，同一个会话只展示一行。
            return entries.Select(e=>e.Id!=null && localRequests.ContainsKey(e.Id)?e.WithLocalRequest(localRequests[e.Id].Request):e)
                .Concat(localRequests.Values.Where(local=>!entries.Any(e=>e.Id==local.Id)));
        }
        internal void LocalRequest(string id,string request,string title,string folder=null)
        {
            if(request==null)
            {
                Entry pending;
                if(!localRequests.TryGetValue(id,out pending))return;
                localRequests.Remove(id);
                var entry=previous==null?null:previous.FirstOrDefault(e=>e.Id==id && e.Request==pending.Request && e.Status=="inProgress");
                if(entry!=null && entry.RequestId!=null)
                {
                    answeredRequests[id]=entry.Turn+"/"+entry.RequestId;
                    entry.Request=null;
                }
            }
            else localRequests[id]=new Entry{Id=id,Title=String.IsNullOrWhiteSpace(title)?"新会话":title,Status="inProgress",
                Request=request,DirectoryPath=folder,Start=Store.Now,Owned=true};
            UpdateAttention();
            if(board!=null)board.RefreshSessions();
        }
        void SkipAnsweredRequests(List<Entry> entries)
        {
            // 仅抑制相同轮次的同一个请求，防止回复后在途的轮询结果让标签闪回。
            foreach(var pair in answeredRequests.ToArray())
            {
                var e=entries.FirstOrDefault(item=>item.Id==pair.Key);
                if(e!=null && e.Status=="inProgress" && pair.Value==e.Turn+"/"+e.RequestId)e.Request=null;
                else answeredRequests.Remove(pair.Key);
            }
        }
        internal void UpdateAttention(List<Entry> data=null)
        {
            // 三处角标按会话去重，已读的待验证结果和单纯运行中的任务不计数。
            var reminders=SessionEntries(data??previous??new List<Entry>()).Where(x=>x.NeedsAttention &&
                (x.Request!=null && x.Request!="可能需要回复" || !Options.HistoryOnly(x.Id,x.Turn)))
                .GroupBy(x=>x.Id).Select(g=>g.First()).ToList();
            int count=reminders.Count;
            UpdateTaskbar(count);
            var badge=Find<Border>("Badge");
            badge.Visibility=count==0?Visibility.Collapsed:Visibility.Visible;
            var number=Find<TextBlock>("BadgeText");
            number.Text=count>99?"99+":count.ToString();
            number.FontSize=count>99?9:10;
            badge.Width=badge.Height=count>99?24:count>9?20:18;
            var headingText="需要查看的对话 · "+count+" 条";
            var rowsText=reminders.Take(6).Select(x=>(x.Request??(x.Status=="failed"?"失败未查看":x.Status=="interrupted"?"中断未查看":"完成未查看"))+"   "+(String.IsNullOrWhiteSpace(x.Title)?"未命名会话":x.Title));
            string detail=String.Join("\n",new[]{headingText}.Concat(rowsText))+(count>6?"\n另有 "+(count-6)+" 项":"");
            if(!Equals(badge.Tag,detail))
            {
                badge.Tag=detail;
                badge.ToolTip=new TextBlock{Text=detail,MaxWidth=330,MaxHeight=260,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,LineHeight=20};
                System.Windows.Automation.AutomationProperties.SetName(badge,detail);
            }
        }
        // 只在本窗口显示操作来源。并行会话分别结束，避免一条回执提前收起全部提示。
        internal void SetComputerActivity(Conversation agent,string key)
        {
            if(key==null)computerSessions.Remove(agent);else computerSessions[agent]=key;
            if(!closed)ArrangeComputerActivity();
        }
        void ArrangeComputerActivity()
        {
            int count=computerSessions.Count;
            var badge=Find<Border>("ComputerBadge");
            double width=Find<DockPanel>("TitleArea").ActualWidth;
            bool narrow=count>0 && width<362;
            heading.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
            badge.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
            if(count==0)return;
            var context=Find<TextBlock>("ComputerContext");
            context.Text=count==1?computerSessions.Values.First():count+" 个会话";
            bool hasContext=context.Text!="" && width>=178;
            Find<Border>("ComputerDivider").Visibility=hasContext?Visibility.Visible:Visibility.Collapsed;
            Find<TextBlock>("ComputerAction").Text=width>0 && width<(hasContext?235:160)?"操作中":"正在操作电脑";
            System.Windows.Automation.AutomationProperties.SetName(badge,"任务中心正在操作电脑 "+context.Text);
        }
        public void Draw(List<Entry> data,long now)
        {
            data=data.Where(x=>!Options.Archived(x.Id) || x.Status=="inProgress").Distinct().ToList();
            foreach(var entry in data)Options.ApplyReview(entry);
            var groups=data.ToLookup(x=>(int)x.Category(now));
            UpdateAttention(data);
            string summary=Summary(data,now);
            if(tray!=null) tray.Text="Codex  ·  "+summary;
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
                tabs[i].FontWeight=FontWeights.SemiBold;
                tabs[i].Background=Ink(filter==i ? colors[i] : tints[i]);
                tabs[i].Foreground=filter==i ? Brushes.White : Ink(colors[i]);
                if(filter!=-1 && filter!=i) continue;
                if(items.Count==0 && filter==-1 && (i>0 || data.Count==0)) continue;
                string section=new[]{"当前任务","待查看 · 需要回复、授权或运行异常","待验证 · 等待你验证处理结果","待部署 · 等待 Jenkins 构建成功","已完成 · "+items.Count(x=>x.Unread)+" 项未确认 · 已查看保留 24 小时"}[i];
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
            pendingReviews.UnionWith(Options.Forks.Keys);
            pendingReviews.UnionWith(Options.Forks.Values.Select(f=>f.Parent));
            pendingReviews.UnionWith(Options.Plans.Where(p=>p.Thread!=null && !p.Done).Select(p=>p.Thread));
            pendingReviews.UnionWith(Options.ThreadReviews.Values.Where(r=>r!=null && (r.Pending || r.AwaitDeployment || r.AwaitOnline) && !Options.DevelopmentComplete(r)).Select(r=>r.Thread));
            pendingReviews.ExceptWith(Options.Archives.Keys);
            var paused=Options.Pauses.Where(pair=>!pair.Value.Dismissed && !Options.Archived(pair.Key)).ToDictionary(pair=>pair.Key,pair=>pair.Value.Turn);
            Task.Run(()=>Store.Load(pendingReviews,false,paused)).ContinueWith(result=>{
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
                SkipAnsweredRequests(snapshot.Current);
                if(board!=null)board.SyncPauses(snapshot.Current);
                ChatView.Sync(snapshot.Current);
                if(board!=null) board.Sync(snapshot.Current);
                Draw(snapshot.Current,Store.Now);
                foreach(var entry in completions.Collect(snapshot.Ended))
                    if(notifying && !Options.Archived(entry.Id))
                    {
                        if(entry.Request=="待批准权限")PermissionRequested(entry.Id);
                        else if(entry.Status=="failed")pending.Enqueue(new Reminder{Entry=entry});
                    }
                ShowNextNotice();
                sync.Foreground=Ink("#61748B");
                sync.Text="每 3 秒刷新  ·  "+DateTime.Now.ToString("HH:mm:ss");
                lastSyncError=null;
                sync.ToolTip="已结束任务从 "+DateTimeOffset.FromUnixTimeSeconds(Store.Since).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")+" 开始统计。文字提问为推测，权限提醒需要信任本地钩子。";
            }
            catch(Exception ex)
            {
                if(closed) return;
                sync.Text=previous==null?"等待重新同步":"显示上次结果";
                sync.ToolTip=null;
                if(board!=null && lastSyncError!=ex.Message)
                {
                    board.ReportError("会话列表更新失败",ex);lastSyncError=ex.Message;
                }
                sync.Foreground=Ink("#B54231");
                if(tray!=null) tray.Text="Codex 任务中心 · 更新失败";
            }
            finally { loading=false; }
        }

        internal readonly Preferences Options;
        internal bool Notify {get{return notifying;}}
        internal JiraBoard Board {get{return board;}}
        readonly string testBook;
        const double WideWidth=900;
        Size desktopSize=new Size(1280,800);
        bool Wide
        {
            get
            {
                if(mini)return false;
                if(Window.Width>=WideWidth)return true;
                return Window.Width>=WorkArea(HeaderScreen()).Width;
            }
        }
        internal void Configure(bool notify)
        {
            notifying=notify;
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
                var pos=maximized?normal.TopLeft:Origin;
                double systemScale=SystemParameters.PrimaryScreenWidth/Forms.Screen.PrimaryScreen.Bounds.Width;
                // 旧版第三项记录手动置顶，保留占位避免错读后面的窗口模式和尺寸。
                File.WriteAllLines(config,new[]{((int)Math.Round(pos.X*systemScale/scale)).ToString(),((int)Math.Round(pos.Y*systemScale/scale)).ToString(),
                    "0",notifying?"1":"0",mini?"2":maximized?"3":"0",
                    ((int)Math.Round(fullWidth)).ToString(),((int)Math.Round(fullHeight)).ToString()});
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        void EnsureBoard()
        {
            if(board==null)
            {
                board=new JiraBoard(testBook,this);
                Find<ContentControl>("Desktop").Content=board.Root;
                // 工作台可能晚于小方块创建。绑定角标本身的状态，避免父级隐藏或列表筛选影响计数。
                var badge=Find<Border>("Badge");
                var conversations=(Border)board.Root.FindName("ConversationBadge");
                conversations.SetBinding(UIElement.VisibilityProperty,new System.Windows.Data.Binding("Visibility"){Source=badge});
                conversations.SetBinding(FrameworkElement.ToolTipProperty,new System.Windows.Data.Binding("Tag"){Source=badge});
                ((TextBlock)board.Root.FindName("ConversationCount")).SetBinding(TextBlock.TextProperty,
                    new System.Windows.Data.Binding("Text"){Source=Find<TextBlock>("BadgeText")});
                board.MountNotices((Grid)Find<Border>("Frame").Child,Find<FrameworkElement>("NormalHeader"));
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
            Find<Grid>("Resizers").Visibility=mini || maximized ? Visibility.Collapsed : Visibility.Visible;
        }
        internal static Rect ResizeBounds(Rect start,string edge,double dx,double dy)
        {
            double l=start.Left,t=start.Top,right=start.Right,b=start.Bottom;
            if(edge.Contains("L"))l=Math.Min(l+dx,right-380);
            if(edge.Contains("R"))right=Math.Max(right+dx,l+380);
            if(edge.Contains("T"))t=Math.Min(t+dy,b-290);
            if(edge.Contains("B"))b=Math.Max(b+dy,t+290);
            return new Rect(l,t,right-l,b-t);
        }
        void ConnectEdges()
        {
            foreach(System.Windows.Controls.Primitives.Thumb thumb in Find<Grid>("Resizers").Children)
            {
                var start=new Rect();
                var at=new System.Drawing.Point();
                double startScale=1;
                thumb.DragStarted+=(s,e)=>{
                    startScale=scale;
                    start=new Rect(Origin,new Size(Window.Width,Window.Height));
                    at=Forms.Cursor.Position;
                    RememberSize();
                };
                thumb.DragDelta+=(s,e)=>{
                    if(mini)return;
                    var pos=Forms.Cursor.Position;
                    var currentScale=scale;
                    var baseline=new Rect(start.X/startScale*currentScale,start.Y/startScale*currentScale,start.Width,start.Height);
                    Resize(ResizeBounds(baseline,(string)thumb.Tag,(pos.X-at.X)*currentScale,(pos.Y-at.Y)*currentScale));
                };
                thumb.DragCompleted+=(s,e)=>{RememberSize();SavePanel();};
            }
        }
        void RememberSize()
        {
            if(Wide)desktopSize=new Size(Window.Width,Window.Height);
        }
        internal void Resize(Rect r)
        {
            fullWidth=r.Width;
            fullHeight=r.Height;
            ApplyBounds(r);
        }
        void Fit(Size target,Point? origin=null)
        {
            var area=WorkArea(HeaderScreen());
            var position=origin??Origin;
            double x=double.IsNaN(position.X)?area.Left:position.X;
            double y=double.IsNaN(position.Y)?area.Top:position.Y;
            Resize(ClampWindow(area,x,y,target.Width,target.Height));
            SavePanel();
        }
        public void Expand()
        {
            if(Window.WindowState==WindowState.Minimized)Window.WindowState=WindowState.Normal;
            if(mini)Unminify();
            else
            {
                if(!Wide)Fit(desktopSize);
                BringWorkbenchForward();
            }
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
        void NativeChat()
        {
            try {System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("codex://new"){UseShellExecute=true});}
            catch(Exception ex){if(board!=null)board.ReportError("无法打开 ChatGPT 客户端",ex);}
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
                pending.Enqueue(new Reminder{Entry=new Entry{Id=id,Turn=current.Turn,Request="待批准权限",Status="inProgress",Start=Store.Now,Title=current.Title,Project=current.Project}});
                ShowNextNotice();
                await Task.Delay(8500);
            }
            catch(Exception){}
            finally{checkingApproval.Remove(id);}
        }

        internal Window CreateNotice(Entry entry)
        {
            Rect area=WorkArea(HeaderScreen());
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
            var lines=new StackPanel { Background=Brushes.Transparent, Cursor=Cursors.Hand };
            bool ok=entry.Request==null && entry.Status=="completed";
            lines.Children.Add(Text(entry.Request ?? (ok ? (entry.AwaitingVerification?"待验证":entry.PendingDeployment?"待部署":"✓  任务已完成") : "!  任务失败"),13,ok ? "#007763" : "#995617"));
            var title=Text(entry.Title,15,"#142C49");
            title.FontWeight=FontWeights.SemiBold;
            title.Margin=new Thickness(0,6,0,5);
            lines.Children.Add(title);
            lines.Children.Add(Text(entry.Project+"  ·  "+(entry.Request==null ? entry.Time(Store.Now) : "点击查看"),12,"#536E89"));
            lines.MouseLeftButtonUp+=(s,e)=>{
                popup.Close();
                if(entry.Request!="待批准权限"){OpenEntry(entry);return;}
                if(!Conversation.Desktop){OpenEntry(entry);return;}
                try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(entry.Link){UseShellExecute=true});}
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
            if(pending.Count==0)return;
            var next=pending.Dequeue();
            var popup=CreateNotice(next.Entry);
            var timeout=new DispatcherTimer { Interval=TimeSpan.FromSeconds(8) };
            timeout.Tick+=(s,e)=>popup.Close();
            popup.Closed+=(s,e)=>{
                timeout.Stop();
                notice=null;
                if(pending.Count>0) Window.Dispatcher.BeginInvoke(new Action(ShowNextNotice));
            };
            popup.Show();
            notice=popup;
            if(next.Entry.Status!="failed")timeout.Start();
            System.Media.SystemSounds.Asterisk.Play();
        }

        // 统一使用 WPF 的逻辑坐标，保留左侧或上方显示器的负坐标。
        double scale {get{return 1.0/VisualTreeHelper.GetDpi(Window).DpiScaleX;}}
        // DPI 刚发生变化时，WPF 的 Left 和 Top 可能仍引用上一块屏幕的坐标。
        Point Origin
        {
            get
            {
                if(!Window.IsLoaded || PresentationSource.FromVisual(Window)==null)return new Point(Window.Left,Window.Top);
                var position=Window.PointToScreen(new Point());
                return new Point(position.X*scale,position.Y*scale);
            }
        }
        Forms.Screen HeaderScreen()
        {
            var origin=Origin;
            if(double.IsNaN(origin.X) || double.IsNaN(origin.Y))return Forms.Screen.PrimaryScreen;
            return Forms.Screen.FromPoint(new System.Drawing.Point((int)((origin.X+Window.Width/2)/scale),(int)((origin.Y+BarHeight/2)/scale)));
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
        [System.Runtime.InteropServices.DllImport("user32.dll",SetLastError=true)]
        static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
        internal void MoveToPixels(int x,int y)
        {
            // 一次传入两个物理坐标，避免跨屏时先写 Left 引发 DPI 切换，Top 又把窗口带回原屏幕。
            var hwnd=new System.Windows.Interop.WindowInteropHelper(Window).Handle;
            const uint keepSize=1,keepOrder=4,noActivate=16;
            if(hwnd!=IntPtr.Zero && SetWindowPos(hwnd,IntPtr.Zero,x,y,0,0,keepSize|keepOrder|noActivate))return;
            Window.Left=x*scale;Window.Top=y*scale;
        }
        void ApplyBounds(Rect rect)
        {
            if(Window.IsLoaded)
            {
                if(Origin!=rect.TopLeft)MoveToPixels((int)Math.Round(rect.X/scale),(int)Math.Round(rect.Y/scale));
            }
            else
            {
                if(Window.Left!=rect.Left)Window.Left=rect.Left;
                if(Window.Top!=rect.Top)Window.Top=rect.Top;
            }
            if(Window.Width!=rect.Width)Window.Width=rect.Width;
            if(Window.Height!=rect.Height)Window.Height=rect.Height;
            if(!mini && !maximized){fullWidth=rect.Width;fullHeight=rect.Height;}
            Layout();
        }
        void Restore()
        {
            string mode="0";
            fullWidth=desktopSize.Width;fullHeight=desktopSize.Height;
            Window.Left=SystemParameters.WorkArea.Right-fullWidth-8;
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
                ApplyBounds(ClampWindow(WorkArea(HeaderScreen()),Window.Left,Window.Top,BarHeight,BarHeight));
                return;
            }
            var area=WorkArea(HeaderScreen());
            ApplyBounds(ClampWindow(area,Window.Left,Window.Top,fullWidth,fullHeight));
            if(mode=="3")ToggleMaximize();
        }

        public void Reveal()
        {
            if(closed) return;
            Window.Show();
            Window.WindowState=WindowState.Normal;
            if(mini)Unminify();
            else BringWorkbenchForward();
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
            menu.MenuItems.Add("退出",(s,e)=>RequestQuit());
            tray.ContextMenu=menu;
            tray.MouseClick+=(s,e)=>{
                if(e.Button!=Forms.MouseButtons.Left)return;
                if(Window.IsVisible && Window.WindowState!=WindowState.Minimized && !mini)Window.WindowState=WindowState.Minimized;
                else Reveal();
            };
            TrackWindowsExit();
            Window.Closing+=(s,e)=>{
                if(systemExit)return;
                if(InlinePrompt.Active){e.Cancel=true;return;}
                if(!exiting && !Options.ExitOnClose){e.Cancel=true;SavePanel();Window.WindowState=WindowState.Minimized;return;}
                if(!ApproveExit())e.Cancel=true;
                if(!e.Cancel)WritePanel();
            };
            Window.Closed+=(s,e)=>{
                StopTrackingExit();
                closed=true;
                ChatView.CloseAll();
                if(board!=null) board.Dispose();
                ClearNotices();
                timer.Stop();
                tray.Dispose();
                menu.Dispose();
                icon.Dispose();if(iconStream!=null)iconStream.Dispose();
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
