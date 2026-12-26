using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed partial class ChatView : IDisposable
    {
        static readonly List<ChatView> views=new List<ChatView>();
        public readonly UserControl Root;
        public string ThreadId {get{return thread;}}
        public string Folder {get{return dir;}}
        string draftText;
        public string Draft
        {
            get{return draftText??(draftText=FileReferences.Read(input));}
            set{draftText=null;FileReferences.Set(input,value);}
        }
        Ticket ticket;
        internal Action<string> LinkIssue,LinkPlan;
        public bool HasSession {get{return thread!=null || conversation!=null;}}
        public bool IsBusy {get{return Busy || Maintaining;}}
        readonly StackPanel history;
        readonly ScrollViewer scroll;
        readonly RichTextBox input;

        readonly DispatcherTimer timer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(3)};
        Entry source;
        bool liveAnswerVisible;
        string visibleTurn;
        Workspace workspace;
        Conversation conversation;
        string dir,thread,historyKey;
        bool reading,closed;
        int retryCount;
        bool Busy { get {return conversation!=null && conversation.Busy;} }
        public static bool Handling(string id){return views.Any(v=>v.thread==id && v.Busy);}
        public static bool AnyBusy {get {return views.Any(v=>v.Busy || v.Maintaining || v.sending || v.queuedTurn!=null);}}
        public static void Sync(List<Entry> data)
        {
            foreach(var view in views)
            {
                if(view.thread==null || view.Archived) continue;
                var current=data.FirstOrDefault(e=>e.Id==view.thread);
                if(current==null) continue;
                bool changed=view.source==null || current.Turn!=view.source.Turn || current.Status!=view.source.Status ||
                    current.Owned!=view.source.Owned || current.Originator!=view.source.Originator;
                if(changed && view.source!=null && current.Status=="completed" && current.Request==null &&
                    (view.source.Status=="inProgress" || current.Turn!=view.source.Turn))CloseTaskTerminals(view,current.Turn);
                view.source=current;
                if(changed)view.SourceChanged();
                if(!view.Busy && view.Root.IsVisible) view.CheckSeen();
            }
        }
        public static bool InUse(Workspace w) {lock(views)return views.ToArray().Any(v=>(v.Busy || v.Maintaining || v.queuedTurn!=null || v.sending) && w.Contains(v.dir));}
        public static void CloseAll() {foreach(var v in views.ToArray()) v.Dispose();}
        T Get<T>(string id) where T:FrameworkElement {return (T)Root.FindName(id);}
        Button Btn(string id){return Get<Button>(id);}
        internal Action<string,Exception> ErrorHandler;
        internal Action<string,bool> ResultHandler;
        void ChatResult(string message,bool info=false)
        {
            if(!closed && ResultHandler!=null)ResultHandler(message,info);
        }
        void ChatError(Exception ex,string title="对话操作失败")
        {
            if(closed)return;
            if(ErrorHandler!=null)ErrorHandler(title,ex);
            else Say(JiraBoard.ErrorReason(ex));
        }
        void Say(string message)
        {
            var state=Get<TextBlock>("State");
            if(Equals(state.Tag,message))return;
            bool follow=scroll.ScrollableHeight-scroll.VerticalOffset<44;
            if(message.StartsWith("正在重连"))message=System.Text.RegularExpressions.Regex.Replace(message,@"(?i)Reconnecting[.\s…]*","").Trim();
            Get<TextBlock>("State").Visibility=String.IsNullOrWhiteSpace(message)?Visibility.Collapsed:Visibility.Visible;
            Get<TextBlock>("State").Text=message.Replace("\r"," ").Replace("\n"," ");
            state.Tag=message;
            if(follow && !String.IsNullOrEmpty(message))scroll.ScrollToEnd();
        }
        public void Dispose()
        {
            if(treeScan!=null)treeScan.Cancel();
            if(closed)return;
            closed=true;CloseQuickFiles();DisposePages();CloseProcesses();StopMic();timer.Stop();lock(views)views.Remove(this);
            if(conversation!=null)conversation.Dispose();
        }
        internal void RefreshTicket(Ticket value,JiraClient api)
        {
            if(ticket==null || ticket.Key!=value.Key || ticketApi!=api)return;
            ticket=value;RefreshTicketText();UpdatePlus();
            Get<TextBlock>("Heading").Text=value.ChatTitle;
        }
        public void SetTicket(Ticket value,JiraClient api=null)
        {
            bool changed=ticket==null || value==null || ticket.Key!=value.Key || (ticketApi==null?api!=null:api==null || ticketApi.Scope!=api.Scope);
            ticket=value;ticketApi=api;
            if(ShowIssueTools!=null && fileOpen && selectedTab!=null && selectedTab.Kind==PageType.Start)ShowIssueTools(this);
            LayoutFiles();
            if(changed)
            {
                ClearTicketFiles();editedTicketText=null;
                if(value!=null && !HasSession)TicketFiles();
            }
            else RefreshTicketText();
            UpdatePlus();
            if(value!=null)Get<TextBlock>("Heading").Text=value.ChatTitle;
            if(value!=null && !HasSession)
            {
                Get<TextBlock>("Welcome").Text="关于 "+value.Key+"，想先问什么？";
                Get<TextBlock>("Intro").Text="检查左侧任务内容，在下方输入问题。";
            }
        }
        public ChatView(Entry entry=null,Workspace work=null,string draft="",string folder=null,Preferences defaults=null,Action saveDefaults=null)
        {
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Chat.xaml"))
                Root=(UserControl)XamlReader.Load(stream);
            history=Get<StackPanel>("History");
            scroll=Get<ScrollViewer>("Scroll");
            Get<StackPanel>("LatestDots").IsVisibleChanged+=(s,e)=>AnimateLatest((StackPanel)s);
            scroll.Loaded+=(s,e)=>{
                var bar=scroll.Template.FindName("PART_VerticalScrollBar",scroll) as FrameworkElement;
                if(bar!=null)bar.Style=(Style)Root.FindResource("ChatScrollBar");
            };
            input=Get<RichTextBox>("Prompt");
            FileReferences.Wire(input,()=>dir,OpenReference);
            input.TextChanged+=(s,e)=>{
                draftText=null;
                Get<TextBlock>("PromptHint").Visibility=Draft.Length==0?Visibility.Visible:Visibility.Collapsed;
            };
            Draft=draft;
            source=entry;
            permissionDefaults=defaults;
            savePermissionDefaults=saveDefaults;
            workspace=work;
            thread=entry==null?null:entry.Id;
            dir=work!=null ? work.Folder : entry!=null ? entry.DirectoryPath : folder ?? Path.Combine(Store.SettingsDir,"Chats");
            var title=entry!=null ? entry.Title : work!=null ? work.Key+"   ·   "+work.Branch : "新对话";
            Get<TextBlock>("Heading").Text=title;
            if(entry!=null && entry.SourceLabel!=null)
            {
                Get<TextBlock>("ConversationOrigin").Text=entry.SourceLabel;
                Get<Border>("OriginBadge").Visibility=Visibility.Visible;
            }

            UpdatePath();
            SetupComposer();SetupTerminal();SetupFiles();SetupArchive();
            lock(views)views.Add(this);
            Root.IsVisibleChanged+=(s,e)=>{
                if(!Root.IsVisible){timer.Stop();StopMic();return;}
                if(Archived){RefreshHistory();return;}
                LoadSettings();
                if(source!=null && conversation==null){RefreshHistory();timer.Start();ProbeActive();}
                else CheckSeen();
            };
            timer.Tick+=(s,e)=>RefreshHistory();
            scroll.ScrollChanged+=(s,e)=>{
                if(e.OriginalSource!=scroll)return;
                // 输入区变高会压缩消息视口。只跟随原先贴底的对话，保留上翻时的阅读位置。
                double oldGap=(e.ExtentHeight-e.ExtentHeightChange)-(e.ViewportHeight-e.ViewportHeightChange)-(e.VerticalOffset-e.VerticalChange);
                if((e.ViewportHeightChange<0 && oldGap<8) || (followSplit && e.ExtentHeightChange!=0))scroll.ScrollToEnd();
                UpdateOlderButton();
                UpdateLatest();
                if(e.VerticalChange<0 && scroll.VerticalOffset<65)Earlier();
                CheckSeen();
            };
        }
        void UpdateLatest()
        {
            var latest=Btn("Latest");
            if(scroll.ScrollableHeight-scroll.VerticalOffset<=35)
            {
                latest.Visibility=Visibility.Collapsed;
                return;
            }
            bool working=IsBusy || ExternalRunning || sending;
            latest.Width=working?40:32;
            Get<FrameworkElement>("LatestArrow").Visibility=working?Visibility.Collapsed:Visibility.Visible;
            Get<StackPanel>("LatestDots").Visibility=working?Visibility.Visible:Visibility.Collapsed;
            latest.Visibility=Visibility.Visible;
        }
        static void AnimateLatest(StackPanel dots)
        {
            // 只在按钮可见时运行动画。新消息和滚动均不重置跳动节奏。
            for(int i=0;i<dots.Children.Count;i++)
            {
                var dot=dots.Children[i];
                var shift=dot.RenderTransform as TranslateTransform;
                if(shift==null)dot.RenderTransform=shift=new TranslateTransform();
                if(!dots.IsVisible || !SystemParameters.ClientAreaAnimation)
                {
                    shift.BeginAnimation(TranslateTransform.YProperty,null);
                    continue;
                }
                var bounce=new DoubleAnimationUsingKeyFrames{
                    BeginTime=TimeSpan.FromMilliseconds(120*i),Duration=TimeSpan.FromMilliseconds(900),
                    RepeatBehavior=RepeatBehavior.Forever
                };
                var ease=new SineEase{EasingMode=EasingMode.EaseInOut};
                bounce.KeyFrames.Add(new EasingDoubleKeyFrame(-3.5,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160)),ease));
                bounce.KeyFrames.Add(new EasingDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(320)),ease));
                shift.BeginAnimation(TranslateTransform.YProperty,bounce);
            }
        }
        // 拖动时只重排可见内容。屏外消息保持原测量宽度，松开后恢复自动布局。
        readonly List<FrameworkElement> heldRows=new List<FrameworkElement>();
        bool followSplit;
        void HoldRows(StackPanel page)
        {
            foreach(FrameworkElement row in page.Children)
            {
                if(row.Visibility!=Visibility.Visible || row.ActualWidth<=0 || row.ActualHeight<=0 || !Double.IsNaN(row.Width))continue;
                double top=row.TranslatePoint(new Point(),scroll).Y;
                if(top+row.ActualHeight < -80 || top>scroll.ActualHeight+80)
                {
                    row.Width=row.ActualWidth;
                    heldRows.Add(row);
                }
                else if(row is StackPanel)HoldRows((StackPanel)row);
            }
        }
        internal void StartSplit()
        {
            if(heldRows.Count!=0 || scroll.ActualHeight<=0)return;
            followSplit=scroll.ScrollableHeight-scroll.VerticalOffset<35;
            HoldRows(history);
        }
        internal void EndSplit()
        {
            foreach(var row in heldRows)row.ClearValue(FrameworkElement.WidthProperty);
            heldRows.Clear();
            if(followSplit)scroll.ScrollToEnd();
            followSplit=false;
        }
        void UpdatePath()
        {
            CloseQuickFiles();
            if(terminals.Any(t=>!String.Equals(t.Directory,dir,StringComparison.OrdinalIgnoreCase)))CloseTerminals();
            Get<TextBlock>("Location").Text=dir;
            Get<TextBlock>("Location").ToolTip=dir;
        }
        void CheckSeen()
        {
            var owner=Window.GetWindow(Root);
            if(!Root.IsVisible || !scroll.IsVisible || owner==null || !owner.IsActive || owner.WindowState==WindowState.Minimized || Busy || source==null ||
                (conversation==null ? visibleTurn!=source.Turn : !liveAnswerVisible || conversation.CompletedTurn!=source.Turn) ||
                !source.Unread || scroll.ScrollableHeight-scroll.VerticalOffset>8) return;
            try {Store.MarkSeen(source);}
            catch(IOException ex){ChatError(ex,"查看记录保存失败");}
            catch(UnauthorizedAccessException ex){ChatError(ex,"无法保存查看记录");}
        }
        const int Batch=64;
        long oldest,recentStart;
        bool more,loadingOlder;
        async void Earlier()
        {
            if(closed || !more || loadingOlder || reading || thread==null)return;
            loadingOlder=true;
            try
            {
                long cursor=oldest;
                var rows=await Task.Run(()=>FlowItem.History(thread,cursor,Batch+1));
                if(closed || cursor!=oldest)return;
                more=rows.Count>Batch;
                if(more)rows.RemoveAt(0);
                if(rows.Count==0)return;
                oldest=rows[0].Ordinal;
                double top=scroll.VerticalOffset;
                var page=new StackPanel();
                var tail=lastGroup;
                lastGroup=null;
                foreach(var row in rows)Add(row.Kind,row.Turn+"/"+row.Id,row.Text,false,page,row.Images,row.Details,row.Time);
                lastGroup=tail;
                history.Children.Insert(0,page);scroll.UpdateLayout();
                scroll.ScrollToVerticalOffset(top+page.ActualHeight);
                UpdateOlderButton();
            }
            catch(Exception ex){ChatError(ex);}
            finally{loadingOlder=false;}
        }
        void UpdateOlderButton()
        {
            Btn("Earlier").Visibility=more && scroll.VerticalOffset<65 ? Visibility.Visible:Visibility.Collapsed;
        }
        sealed class PendingExternal {public string Id,Turn,Raw;public StackPanel View;}
        readonly List<PendingExternal> pendingExternal=new List<PendingExternal>();
        async void RefreshHistory()
        {
            if(reading || closed || sending || conversation!=null) return;
            reading=true;
            try
            {
                bool first=historyKey==null;
                var id=thread;
                long start=recentStart;
                string key=null;
                var rows=await Task.Run(()=>{
                    var list=first?FlowItem.History(id,null,Batch+1):FlowItem.History(id,null,0,start);
                    key=String.Join("\n",list.Select(x=>x.Turn+x.Id+x.Text));
                    return list;
                });
                if(closed || thread!=id || sending || conversation!=null) return;
                if(retryCount>0){retryCount=0;Say("");}
                if(!Maintaining && ExternalRunning && queuedTurn==null)
                {
                    var active=rows.LastOrDefault(x=>x.Turn==source.Turn && x.Kind=="步骤" && x.Text.EndsWith("执行中"));
                    Say(source.Request??(active==null?"正在执行…":active.Text.StartsWith("执行命令")?"正在执行命令…":active.Text.StartsWith("修改文件")?"正在编辑文件…":active.Text.StartsWith("读取文件")?"正在读取文件…":"正在执行…"));
                }
                if(Archived && rows.Count==0 && history.Children.Count==0)Get<TextBlock>("Welcome").Text="未找到本机历史记录";
                if(key==historyKey || rows.Count==0) return;
                bool bottom=historyKey==null || scroll.ScrollableHeight-scroll.VerticalOffset<35;
                if(first)
                {
                    more=rows.Count>Batch;
                    if(more)rows.RemoveAt(0);
                    oldest=rows[0].Ordinal;
                    history.Children.Clear();ResetTranscript();
                }
                recentStart=rows[Math.Max(0,rows.Count-Batch)].Ordinal;
                foreach(var row in rows)
                {
                    string rowId=row.Turn+"/"+row.Id;
                    if(row.Kind=="你" && !messages.ContainsKey(rowId))
                    {
                        var pending=pendingExternal.FirstOrDefault(p=>p.Turn==row.Turn && p.Raw.Trim()==row.Text.Trim());
                        if(pending!=null){history.Children.Remove(pending.View);messages.Remove(pending.Id);pendingExternal.Remove(pending);}
                    }
                    Add(row.Kind,rowId,row.Text,false,null,row.Images,row.Details,row.Time);
                }
                if(first)foreach(var pending in pendingExternal)history.Children.Add(pending.View);
                historyKey=key;
                var last=rows.LastOrDefault(x=>x.Kind=="Codex");
                visibleTurn=last==null?null:last.Turn;
                if(bottom)scroll.ScrollToEnd();
                UpdateOlderButton();
                await Root.Dispatcher.InvokeAsync(CheckSeen,DispatcherPriority.ContextIdle).Task;
            }
            catch(Exception ex){if(Archived){Get<TextBlock>("Welcome").Text="历史记录读取失败";ChatError(ex);return;}Say("正在重连… 第 "+(++retryCount)+" 次 · "+ex.Message);}
            finally {reading=false;}
        }

        string composerState;
        void Changed(bool running,string message)
        {
            if(closed) return;
            thread=conversation.ThreadId;
            if(workspace!=null && !String.IsNullOrEmpty(thread) && String.IsNullOrEmpty(workspace.ThreadId) &&
                (workspace.Scope!="local" || workspace.Contains(dir)))workspace.ThreadId=thread;
            if(LinkPlan!=null && !String.IsNullOrEmpty(thread))
            {
                try{LinkPlan(thread);LinkPlan=null;}catch(Exception ex){ChatError(ex,"计划关联失败");}
            }
            if(LinkIssue!=null && !String.IsNullOrEmpty(thread))
            {
                try{LinkIssue(thread);LinkIssue=null;}catch(IOException){}catch(UnauthorizedAccessException){}
            }
            if(message=="本轮已完成")
            {
                LastCompleted=conversation.CompletedTurn;
                CloseTaskTerminals(this,LastCompleted);
            }
            else if(running)LastCompleted=null;
            if(!String.IsNullOrEmpty(conversation.Model))settings.Model=conversation.Model;
            if(!String.IsNullOrEmpty(conversation.Effort))settings.Effort=conversation.Effort;
            if(thread!=null && source==null && !Store.IsOwned(thread))
            {
                try { Store.Remember(thread); }
                catch(IOException) { message+="（无法保存续聊记录）"; }
                catch(UnauthorizedAccessException) { message+="（无法保存续聊记录）"; }
            }
            var state=thread+"|"+running+"|"+conversation.CanSteer+"|"+settings.Model+"|"+settings.Effort;
            if(state!=composerState)
            {
                composerState=state;
                Btn("Open").Visibility=thread==null || !Conversation.Desktop ? Visibility.Collapsed:Visibility.Visible;
                UpdateComposer();
            }
            if(!running && message!="本轮已完成" && message!="已停止" && !String.IsNullOrWhiteSpace(message) && ErrorHandler!=null)
            {
                Say("");
                if(!sending)ChatError(new IOException(message),"对话执行失败");
                return;
            }
            if(!running && message=="已停止"){Say("");return;}
            Say(message=="本轮已完成"?"":message);
        }

        object Approval(string method,Map args)
        {
            if(method=="item/commandExecution/requestApproval" || method=="item/fileChange/requestApproval" || method=="item/permissions/requestApproval")
                return Review(method,args);
            if(method=="item/tool/requestUserInput" && args!=null && args.ContainsKey("questions"))
            {
                var answers=new Dictionary<string,object>();
                foreach(var q in (args["questions"] as System.Collections.IEnumerable ?? new object[0]).OfType<Map>())
                {
                    if(Conversation.Str(q,"isSecret")=="True")continue;
                    var response=new ComboBox {IsEditable=true,Margin=new Thickness(0,10,0,10),Padding=new Thickness(6)};
                    if(q.ContainsKey("options")) foreach(var opt in (q["options"] as System.Collections.IEnumerable ?? new object[0]).OfType<Map>())
                        response.Items.Add(Conversation.Str(opt,"label"));
                    if(response.Items.Count>0)
                    {
                        var style=Root.TryFindResource(typeof(ComboBox)) as Style;
                        if(style!=null){response.Style=style;response.ItemContainerStyle=Root.TryFindResource(typeof(ComboBoxItem)) as Style;}
                        new SearchPicker(response);
                    }
                    if(!InlinePrompt.Ask("补充信息或选择方案",Conversation.Str(q,"question"),response)) break;
                    answers[Conversation.Str(q,"id")]=new {answers=new[]{response.Text}};
                }
                return new {answers=answers};
            }
            return null;
        }
    }
}
