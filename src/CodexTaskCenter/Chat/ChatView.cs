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
        // 只容许布局取整的误差，用户即使只向上滚动一行，也要暂停跟随新内容。
        bool AtLatest {get{return scroll.ScrollableHeight-scroll.VerticalOffset<=2;}}
        readonly RichTextBox input;
        readonly LinkDisplay draftLinks;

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
                view.RestorePause();
                view.UpdateTabSignal();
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
            if(closed || ex.Data.Contains("TreeNotified"))return;
            if(ErrorHandler!=null)ErrorHandler(title,ex);
            else Say(JiraBoard.ErrorReason(ex));
        }
        void Say(string message)
        {
            var state=Get<TextBlock>("State");
            if(Equals(state.Tag,message))return;
            bool follow=AtLatest;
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
            if(pauseSave!=null && pauseSave.IsEnabled)try{FlushPausedDraft();}catch(Exception ex){ChatError(ex,"保存暂停草稿失败");}
            closed=true;ClearQuestions();CloseQuickFiles();DisposePages();CloseProcesses();StopMic();timer.Stop();lock(views)views.Remove(this);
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
            ScrollThumbSize.UseOn(Root);
            history=Get<StackPanel>("History");
            scroll=Get<ScrollViewer>("Scroll");
            // 浮在消息上方的按钮是滚动区的同级控件，滚轮仍应作用于当前对话。
            Btn("Latest").MouseWheel+=ScrollOverButton;
            Btn("Earlier").MouseWheel+=ScrollOverButton;
            Get<StackPanel>("LatestDots").IsVisibleChanged+=(s,e)=>AnimateLatest((StackPanel)s);
            Btn("Latest").MouseEnter+=(s,e)=>PaintLatest((Button)s,true);
            Btn("Latest").MouseLeave+=(s,e)=>PaintLatest((Button)s,false);
            input=Get<RichTextBox>("Prompt");
            FileReferences.Wire(input,()=>dir,OpenReference);
            draftLinks=new LinkDisplay(input,OpenUserWebLink,Btn("DraftGlobe"));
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
            if(work==null && thread!=null && (defaults==null || !defaults.ThreadBranches.TryGetValue(thread,out ConversationBranch)))
                ConversationBranch=entry.GitBranch;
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
                if(!Root.IsVisible){timer.Stop();StopMic();CancelReplyVoice();return;}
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
                if((e.ViewportHeightChange<0 && oldGap<=2 && e.VerticalChange>=0) || (followSplit && e.ExtentHeightChange!=0))scroll.ScrollToEnd();
                UpdateOlderButton();
                UpdateLatest();
                if(e.VerticalChange<0 && scroll.VerticalOffset<65)Earlier();
                CheckSeen();
            };
        }
        void ScrollOverButton(object sender,MouseWheelEventArgs e)
        {
            e.Handled=true;
            scroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice,e.Timestamp,e.Delta){RoutedEvent=Mouse.MouseWheelEvent});
        }
        void UpdateLatest()
        {
            var latest=Btn("Latest");
            if(AtLatest)
            {
                latest.Visibility=Visibility.Collapsed;
                return;
            }
            PaintLatest(latest,latest.IsMouseOver);
            latest.Visibility=Visibility.Visible;
        }
        void PaintLatest(Button latest,bool hovered)
        {
            bool working=IsBusy || ExternalRunning || sending;
            bool dots=working && !hovered;
            // 运行时只收窄可见背景，保留两侧命中区域，防止边缘悬浮时反复切换。
            latest.Width=working?40:32;
            latest.Padding=working && hovered?new Thickness(4,0,4,0):new Thickness(0);
            Get<FrameworkElement>("LatestArrow").Visibility=dots?Visibility.Collapsed:Visibility.Visible;
            Get<StackPanel>("LatestDots").Visibility=dots?Visibility.Visible:Visibility.Collapsed;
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
            followSplit=AtLatest;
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
            try
            {
                Store.MarkSeen(source);
                source.Unread=false;seenTabTurn=source.Turn;UpdateTabSignal();
                if(InlinePrompt.Owner!=null)InlinePrompt.Owner.UpdateAttention();
            }
            catch(IOException ex){ChatError(ex,"查看记录保存失败");}
            catch(UnauthorizedAccessException ex){ChatError(ex,"无法保存查看记录");}
        }
        const int Batch=64;
        long oldest,recentStart;
        bool more,loadingOlder;
        string firstMessage;
        void PrependHistory(List<FlowItem> rows)
        {
            var tail=activity;
            var page=new StackPanel();
            var height=scroll.ExtentHeight;
            var top=scroll.VerticalOffset;
            try
            {
                MessageBlock first;
                activity=firstMessage!=null && messages.TryGetValue(firstMessage,out first)?first.Run:null;
                int count=rows.Count;
                // 翻页边界可能正好落在一个执行组内。将相邻的旧步骤按原顺序补入已有组。
                while(activity!=null && count>0)
                {
                    var row=rows[count-1];
                    if(row.Turn!=activity.Turn || row.Kind!="步骤")break;
                    Add(row.Kind,row.Turn+"/"+row.Id,row.Text,false,activity.Owner,row.Images,row.Details,row.Time,true);
                    count--;
                }
                activity=null;
                for(int i=0;i<count;i++)
                {
                    var row=rows[i];
                    Add(row.Kind,row.Turn+"/"+row.Id,row.Text,false,page,row.Images,row.Details,row.Time);
                    if(row.FirstUser)OfferFirstEdit(row.Turn+"/"+row.Id);
                    ShowSummary(row.Turn+"/"+row.Id,row.Turn,row.Summary);
                }
                firstMessage=rows[0].Turn+"/"+rows[0].Id;
                if(page.Children.Count>0){history.Children.Insert(0,page);RefreshUserGroups(history);}
                scroll.UpdateLayout();
                scroll.ScrollToVerticalOffset(top+scroll.ExtentHeight-height);
            }
            finally{activity=tail;}
        }
        async void Earlier()
        {
            if(closed || !more || loadingOlder || reading || thread==null)return;
            loadingOlder=true;
            try
            {
                long cursor=oldest;
                var rows=await Task.Run(()=>FlowItem.History(thread,cursor,Batch+1,null,new HashSet<string>()));
                if(closed || cursor!=oldest)return;
                more=rows.Count>Batch;
                if(more)rows.RemoveAt(0);
                if(rows.Count==0)return;
                oldest=rows[0].Ordinal;
                PrependHistory(rows);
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
                var known=first?new HashSet<string>():new HashSet<string>(summarizedTurns);
                string key=null;
                var rows=await Task.Run(()=>{
                    var list=first?FlowItem.History(id,null,Batch+1,null,known):FlowItem.History(id,null,0,start,known);
                    key=String.Join("\n",list.Select(x=>x.Turn+x.Id+x.Final+x.Text));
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
                bool bottom=historyKey==null || AtLatest;
                if(first)
                {
                    more=rows.Count>Batch;
                    if(more)rows.RemoveAt(0);
                    oldest=rows[0].Ordinal;
                    history.Children.Clear();ResetTranscript();
                    firstMessage=rows[0].Turn+"/"+rows[0].Id;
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
                    if(row.FirstUser)OfferFirstEdit(rowId);
                    ShowSummary(rowId,row.Turn,row.Summary);
                }
                if(first)foreach(var pending in pendingExternal)history.Children.Add(pending.View);
                RefreshUserGroups(history);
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
        void WatchConversation(Conversation agent)
        {
            WatchAccount(agent);
            agent.ComputerEnabled=()=>ComputerUseEnabled;
            var panel=InlinePrompt.Owner;
            if(panel!=null)agent.ComputerActivity=active=>{
                string key=ticket==null?"":ticket.Key;
                panel.SetComputerActivity(agent,active?(key??""):null);
            };
        }
        void Changed(bool running,string message)
        {
            if(closed) return;
            thread=conversation.ThreadId;
            TrackPause(running);
            if(!running)ClearQuestions();
            ReportTurnState(running);
            if(workspace==null && !String.IsNullOrWhiteSpace(ConversationBranch))RememberBranch(ConversationBranch);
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
                FinishSummary(conversation.FinalMessageId,LastCompleted,conversation.Summary);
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
            var panel=InlinePrompt.Owner;
            string id=thread;
            if(panel==null || String.IsNullOrEmpty(id) || (!method.EndsWith("/requestApproval") && method!=ToolPermissionRequest))return AnswerRequest(method,args);
            panel.LocalRequest(id,"待批准权限",Get<TextBlock>("Heading").Text,dir);
            try{return AnswerRequest(method,args);}
            finally{panel.LocalRequest(id,null,null);}
        }
        object AnswerRequest(string method,Map args)
        {
            if(method==ToolPermissionRequest)return ToolApproval(args);
            if(method=="item/commandExecution/requestApproval" || method=="item/fileChange/requestApproval" || method=="item/permissions/requestApproval")
                return Review(method,args);
            return null;
        }
    }
}
