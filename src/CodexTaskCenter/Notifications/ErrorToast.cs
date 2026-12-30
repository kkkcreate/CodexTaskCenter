using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        readonly List<TaskNotice> failures=new List<TaskNotice>();
        readonly System.Windows.Threading.DispatcherTimer toastTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(10)};
        TaskNotice lastFailure;
        bool toastExpanded,toastWide,groupExpanded,replySwitcher;
        NoticeDrag noticeDrag;
        int noticeReadAt;
        double noticeReadTop,noticeRestoredOffset;
        string taskSummary;

        // 在任务卡片和工作台共用的窗口层显示操作结果，图片预览时也可阅读和关闭。
        internal void MountNotices(Grid frame,FrameworkElement normalHeader)
        {
            var toast=UI<StackPanel>("NoticeStack");
            var viewport=UI<ScrollViewer>("NoticeViewport");
            toast.Resources["CheckMark"]=ActionIcons.Check;
            UI<Grid>("Actions").Children.Remove(viewport);
            TextElement.SetFontFamily(toast,Root.FontFamily);
            var layer=new Grid{ClipToBounds=true};
            // 顶部为窗口控制区留出空间，缩小、关闭等操作始终可用。
            Action fitHeader=()=>layer.Margin=new Thickness(0,normalHeader.ActualHeight,0,0);
            normalHeader.SizeChanged+=(s,e)=>fitHeader();
            fitHeader();
            layer.SetBinding(UIElement.VisibilityProperty,new System.Windows.Data.Binding("Visibility"){Source=normalHeader});
            layer.SizeChanged+=(s,e)=>FitNotice();
            toast.SizeChanged+=(s,e)=>FitNotice();
            Box("ToastDetails").SizeChanged+=(s,e)=>FitNotice();
            viewport.ScrollChanged+=(s,e)=>{
                if(e.OriginalSource==viewport && viewport.ScrollableHeight>0 && (e.ExtentHeightChange>0 || e.ViewportHeightChange<0))
                    viewport.ScrollToBottom();
            };
            layer.Children.Add(viewport);
            noticeDrag=new NoticeDrag(layer,viewport,active=>{if(active)toastTimer.Stop();else StartToastTimer();});
            noticeDrag.Attach(UI<Grid>("NoticeDragHeader"),Btn("NoticeOpen"));
            noticeDrag.Attach(UI<DockPanel>("ProgressDragHeader"),Btn("ProgressOpen"));
            frame.Children.Add(layer);
        }
        // 每个异步请求只清理自己的提示，多个请求并发时始终保留尚未结束的进度。
        readonly List<OperationNotice> activeOperations=new List<OperationNotice>();
        sealed class OperationNotice : IDisposable
        {
            readonly JiraBoard board;
            readonly System.Windows.Threading.DispatcherTimer delay=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
            internal string Text;
            internal readonly string TaskTitle;
            internal readonly Action Open;
            internal readonly DeliveryProgress Delivery;
            internal bool Visible;
            internal OperationNotice(JiraBoard owner,string text,DeliveryProgress delivery=null,string taskTitle=null,Action open=null)
            {
                TaskTitle=taskTitle;Open=open;
                Text=text;board=owner;Delivery=delivery;
                int index=board.activeOperations.FindIndex(n=>n.Delivery!=null);
                if(delivery==null && index>=0)board.activeOperations.Insert(index,this);
                else board.activeOperations.Add(this);
                if(delivery!=null){Visible=true;return;}
                delay.Tick+=Reveal;
                delay.Start();
            }
            internal void Update(string text)
            {
                if(!Visible || Text==text)return;
                Text=text;
                board.UpdateProgress();
            }
            void Reveal(object sender,EventArgs args)
            {
                delay.Stop();
                Visible=true;board.UpdateProgress();
            }
            public void Dispose()
            {
                delay.Stop();delay.Tick-=Reveal;
                if(!board.activeOperations.Remove(this) || !Visible)return;
                Visible=false;board.UpdateProgress();
            }
        }
        IDisposable Track(string text,string taskTitle=null,Action open=null){return new OperationNotice(this,text,null,taskTitle,open);}
        void BindNoticeLink(string name,Action action,string title)
        {
            var link=Btn(name);
            link.IsEnabled=action!=null;link.Tag=action;link.IsHitTestVisible=action!=null;
            link.ToolTip=action==null?null:(name=="NoticeOpen"?"打开原对话 · ":"查看任务详情 · ")+title+"\n拖动标题可移动通知";
            System.Windows.Automation.AutomationProperties.SetName(link,title??"");
        }
        async void ShowReviewTask(IssueReview review)
        {
            try{await OpenReviewConversation(review);}catch(Exception ex){Fail(ex);}
        }
        static string TaskCaption(string key,string title)
        {
            string text=(title??"").Split('\r','\n')[0].Trim();
            if(String.IsNullOrWhiteSpace(key))return text;
            return text.Length==0 || text==key?key:key+" · "+text;
        }
        void UpdateProgress()
        {
            var item=activeOperations.LastOrDefault(n=>n.Visible);
            var toast=UI<Border>("ProgressToast");
            toast.Margin=new Thickness(0,0,0,lastFailure==null?0:8);
            string title=item==null?null:item.TaskTitle;
            Label("ProgressTask").Text=title??"";Label("ProgressTask").ToolTip=title;
            Show("ProgressOpen",!String.IsNullOrWhiteSpace(title));
            BindNoticeLink("ProgressOpen",item==null?null:item.Open,title);
            Label("ProgressLabel").Text=item==null?"":item.Text+(item.Delivery==null?"…":"");
            ShowDeliveryProgress(item==null?null:item.Delivery);
            Show("ProgressToast",item!=null && !closed);
            Show("NoticeViewport",!closed && (item!=null || lastFailure!=null));
            RefreshGroup();
        }
        // 只统计仍可操作的通知，工作流历史和左侧待回复请求不额外弹窗。
        bool PendingNotice(TaskNotice note)
        {
            if(note==null || note.Retired || note.Sent || note.Sending)return false;
            if(!note.LocalCheck)return FollowableError(note) && FailureAvailable(note);
            var review=NoticeReview(note);
            return note.Work!=null && review!=null && review.Pending && LocalCheckWork(review)==note.Work &&
                !prefs.Archived(note.Thread) && !DevelopmentComplete(note.Issue) && ReplyCurrent(note,review);
        }
        void RefreshGroup()
        {
            var pending=activeOperations.Where(op=>op.Visible).Reverse().Skip(1).ToArray();
            var replies=new List<TaskNotice>();
            var results=new List<TaskNotice>();
            var seen=new HashSet<object>();
            if(PendingNotice(lastFailure))seen.Add(lastFailure.ConversationKey);
            foreach(var note in failures)
            {
                if(note==lastFailure)continue;
                if(!PendingNotice(note))results.Add(note);
                else if(seen.Add(note.ConversationKey))replies.Add(note);
            }
            int count=pending.Length+results.Count;
            if(!replySwitcher && replies.Count>0)groupExpanded=true;
            replySwitcher=replies.Count>0;
            UpdateNoticeCategory(lastFailure);
            if(count==0 && !replySwitcher)groupExpanded=false;
            Show("NoticeGroup",count>0 || replySwitcher);Show("NoticeHistory",groupExpanded);
            var caption=Label("GroupLabel");
            caption.TextWrapping=TextWrapping.Wrap;
            caption.FontSize=replySwitcher?12.5:12;
            Btn("ToggleNotices").MinHeight=replySwitcher?36:0;
            Btn("ToggleNotices").ToolTip=groupExpanded?"收起其他对话和提示":"展开其他对话和提示";
            if(replySwitcher)
            {
                caption.Text="另有 ";
                caption.Inlines.Add(new Run(replies.Count+" 个对话待处理"){Foreground=Ink("#233954"),FontWeight=FontWeights.SemiBold,FontSize=13});
                if(count>0)caption.Inlines.Add(new Run(" · "+count+" 条提示"));
            }
            else caption.Text=groupExpanded?"收起其他提示":"另有 "+count+" 条提示";
            UI<System.Windows.Shapes.Path>("GroupArrow").Data=Geometry.Parse(groupExpanded?"M1,2 L6,7 L11,2":"M1,7 L6,2 L11,7");
            var rows=UI<StackPanel>("NoticeRows");
            rows.Children.Clear();
            if(!groupExpanded)return;
            foreach(var note in replies)AddReplyRow(rows,note);
            foreach(var note in results)
            {
                var item=note;
                string text=item.IsResult && (item.Title=="操作完成" || item.Title=="提示")?item.Reason:NoticeHeading(item)+" · "+item.Reason;
                AddNoticeRow(rows,text,item.LocalCheck?"#6941B7":item.IsResult?"#087D60":"#C73B37",()=>{
                    SelectNotice(item,false);
                },()=>DismissNotice(item));
            }
            foreach(var op in pending)
            {
                var item=op;
                AddNoticeRow(rows,TaskCaption(item.TaskTitle,item.Text)+"…","#1268BA",()=>{
                    if(!activeOperations.Remove(item))return;
                    activeOperations.Add(item);groupExpanded=false;UpdateProgress();
                },item.Dispose);
            }
        }
        void SelectNotice(TaskNotice item,bool keepList)
        {
            if(keepList && !PendingNotice(item)){RefreshGroup();return;}
            if(!failures.Remove(item))return;
            noticeDrag.PinCorner();
            MarkNoticeSeen(item);
            failures.Insert(0,item);
            groupExpanded=keepList;
            PresentError();
        }
        void AddReplyRow(StackPanel rows,TaskNotice item)
        {
            string key=String.IsNullOrEmpty(item.Issue)?item.Work==null?"":item.Work.Key:item.Issue.Substring(item.Issue.LastIndexOf('|')+1);
            bool local=item.LocalCheck;
            string category=local?"待确认":"待补充";
            string stage=local?"本地验证":FailureHeading(item);
            if(!String.IsNullOrEmpty(key) && stage.StartsWith(key+" · ",StringComparison.Ordinal))stage=stage.Substring(key.Length+3);
            if(item.Kind=="build" && item.Build!=null && item.Build.Number>0)stage="Jenkins "+stage+" #"+item.Build.Number;
            var ticket=KnownTicket(item.Issue);
            var work=item.Work??book.All.FirstOrDefault(w=>w.Match==item.Issue && w.ThreadId==item.Thread);
            string summary=ticket!=null?ticket.Summary:work!=null?work.Summary:null;
            if(!String.IsNullOrWhiteSpace(summary) && summary!=key)stage+=" · "+summary;
            var line=new DockPanel();
            if(local)
            {
                var check=Ink("#7755C2");
                line.Children.Add(new Border{BorderBrush=check,BorderThickness=new Thickness(1.5),CornerRadius=new CornerRadius(4),
                    VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0),
                    Child=new System.Windows.Shapes.Path{Data=ActionIcons.Check,Width=12,Height=12,Fill=check,Stretch=Stretch.Uniform,Margin=new Thickness(1)}});
            }
            else line.Children.Add(new System.Windows.Shapes.Path{Data=UI<System.Windows.Shapes.Path>("FollowUpChatIcon").Data,
                Stroke=Ink("#176BBB"),StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round,Width=16,Height=16,
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)});
            var arrow=new System.Windows.Shapes.Path{Data=UI<System.Windows.Shapes.Path>("NoticeChevron").Data,
                Stroke=Ink("#5F7D99"),StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round,Width=10,Height=6,
                LayoutTransform=new RotateTransform(-90),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,3,0)};
            DockPanel.SetDock(arrow,Dock.Right);line.Children.Add(arrow);
            var badge=new TextBlock{Text="有草稿",FontSize=12,Foreground=Ink("#0967BD"),
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,0,0)};
            DockPanel.SetDock(badge,Dock.Right);line.Children.Add(badge);
            var caption=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var head=new WrapPanel();
            var title=String.IsNullOrEmpty(key)?stage:key;
            head.Children.Add(new TextBlock{Text=title,FontSize=12.5,Foreground=Ink("#172E48"),FontWeight=FontWeights.SemiBold,
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0),TextTrimming=TextTrimming.CharacterEllipsis});
            head.Children.Add(new Border{CornerRadius=new CornerRadius(5),Background=Ink(local?"#F2EDFF":"#FFF4E5"),Padding=new Thickness(6,2,6,2),
                Child=new TextBlock{Text=category,FontSize=11.5,Foreground=Ink(local?"#6442B4":"#935609")}});
            caption.Children.Add(head);
            if(stage!=title)caption.Children.Add(new TextBlock{Text=stage,Foreground=Ink("#5B6F85"),FontSize=12,
                TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,2,0,0)});
            line.Children.Add(caption);
            var open=new Button{Content=line,Tag=item,MinHeight=56,ToolTip="切换到 "+key+" · "+stage,Cursor=System.Windows.Input.Cursors.Hand,Margin=new Thickness(0),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Background=Brushes.Transparent,Padding=new Thickness(8,6,8,6)};
            Action update=()=>{
                string feedback;
                var review=local?NoticeReview(item):null;
                bool draft=!String.IsNullOrWhiteSpace(item.Draft) || review!=null && localFeedback.TryGetValue(review,out feedback) && !String.IsNullOrWhiteSpace(feedback);
                badge.Visibility=draft?Visibility.Visible:Visibility.Collapsed;
                System.Windows.Automation.AutomationProperties.SetName(open,"切换到 "+key+" "+category+" "+stage+(draft?" 有草稿":""));
            };
            update();
            open.Loaded+=(s,e)=>{item.ReplyChanged+=update;update();};
            open.Unloaded+=(s,e)=>item.ReplyChanged-=update;
            open.Click+=(s,e)=>SelectNotice(item,true);
            rows.Children.Add(new Border{BorderThickness=new Thickness(0,rows.Children.Count==0?1:0,0,1),BorderBrush=Ink("#E6EDF5"),Child=open});
        }
        void AddNoticeRow(StackPanel rows,string text,string color,Action show,Action dismiss)
        {
            var row=new DockPanel{Margin=new Thickness(2,1,2,1)};
            var close=new Button{Content="×",FontSize=16,Width=26,Height=26,Background=Brushes.Transparent,
                Foreground=Ink("#526173"),Margin=new Thickness(2,0,0,0),Padding=new Thickness(0)};
            System.Windows.Automation.AutomationProperties.SetName(close,"关闭此提示");
            close.Click+=(s,e)=>dismiss();
            DockPanel.SetDock(close,Dock.Right);row.Children.Add(close);
            var content=new DockPanel();
            content.Children.Add(new System.Windows.Shapes.Ellipse{Width=7,Height=7,Fill=Ink(color),Margin=new Thickness(0,0,10,0)});
            content.Children.Add(new TextBlock{Text=text.Replace("\r"," ").Replace("\n"," "),FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis});
            var open=new Button{Content=content,Tag=text,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Background=Brushes.Transparent,Margin=new Thickness(0),Padding=new Thickness(8,7,4,7)};
            open.Click+=(s,e)=>show();row.Children.Add(open);
            rows.Children.Add(row);
        }
        void SetupErrors()
        {
            SetupFollowUp();
            // 后台交付退出检查状态前可能已登记失败，待其结束后再核对可操作性。
            FailureRepliesChanged+=()=>{if(failures.Count>1)RefreshGroup();};
            foreach(var name in new[]{"ProgressOpen","NoticeOpen"})
                Btn(name).Click+=(s,e)=>{
                    var open=((Button)s).Tag as Action;
                    if(open==null || closed)return;
                    try{if(shell!=null)shell.Expand();open();}catch(Exception ex){Fail(ex);}
                };
            var toast=UI<StackPanel>("NoticeStack");
            deliveryClock.Tick+=(s,e)=>UpdateDeliveryClock();
            UI<StackPanel>("DeliveryPanel").IsVisibleChanged+=(s,e)=>UpdateDeliveryClock();
            Btn("ToggleNotices").Click+=(s,e)=>{
                noticeDrag.PinCorner();
                if(toastExpanded && !replySwitcher)Btn("NoticeTip").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                groupExpanded=!groupExpanded;RefreshGroup();StartToastTimer();
            };
            var arc=(RotateTransform)UI<System.Windows.Shapes.Path>("ProgressArc").RenderTransform;
            UI<Border>("ProgressToast").IsVisibleChanged+=(s,e)=>{
                arc.BeginAnimation(RotateTransform.AngleProperty,(bool)e.NewValue && SystemParameters.ClientAreaAnimation?
                    new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(900)){RepeatBehavior=RepeatBehavior.Forever}:null);
            };
            Btn("DismissProgress").Click+=(s,e)=>{
                var item=activeOperations.LastOrDefault(op=>op.Visible);
                if(item!=null)item.Dispose();
            };
            Root.IsEnabledChanged+=(s,e)=>RefreshRetry();
            toastTimer.Tick+=(s,e)=>ExpireResult();
            toast.MouseEnter+=(s,e)=>toastTimer.Stop();
            toast.MouseLeave+=(s,e)=>StartToastTimer();
            toast.IsKeyboardFocusWithinChanged+=(s,e)=>StartToastTimer();
            toast.IsVisibleChanged+=(s,e)=>StartToastTimer();
            Label("NoticeSummary").SizeChanged+=(s,e)=>MeasureSummary();
            Btn("DismissToast").Click+=(s,e)=>HideToast();
            Btn("NoticeZoom").Click+=(s,e)=>{
                noticeDrag.PinCorner();
                if(lastFailure==null || lastFailure.IsResult || lastFailure.LocalCheck)return;
                MarkNoticeSeen(lastFailure);
                if(groupExpanded){groupExpanded=false;RefreshGroup();}
                if(toastExpanded)SaveNoticePosition();
                SetNoticeZoom(!toastWide);
                if(toastExpanded)RestoreNoticePosition();
                else if(toastWide && !lastFailure.HasFindings && Btn("NoticeTip").Visibility==Visibility.Visible)
                    Btn("NoticeTip").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            UI<System.Windows.Shapes.Path>("NoticeChevron").MouseLeftButtonUp+=(s,e)=>{e.Handled=true;Btn("NoticeTip").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
            Btn("StopDeliveryReview").Click+=(s,e)=>{
                var job=shownDelivery;
                if(job==null || job.Index!=1 || job.StopReview==null)return;
                job.StopReview();
                job.StopReview=null;
                Show("StopDeliveryReview",false);
            };
            Btn("NoticeTip").Click+=(s,e)=>{
                if(lastFailure==null || Btn("NoticeTip").Visibility!=Visibility.Visible)return;
                noticeDrag.PinCorner();
                MarkNoticeSeen(lastFailure);
                if(toastExpanded)SaveNoticePosition();
                SetNoticeDetails(!toastExpanded);
                StartToastTimer();
            };
            Btn("ToastRetry").Click+=async(s,e)=>{
                var error=lastFailure;
                if(error==null || Busy || closed)return;
                string block=RetryBlock(error);
                if(block!=null){RefreshRetry();return;}
                MarkNoticeSeen(error);
                if(error.IsResult)HideToast();
                try{await RetryNotice(error);}catch(Exception ex){if(error.IsResult)ReportError("撤销失败",ex);else RecordFailure(error,ErrorReason(ex));}
            };
        }
        void SetNoticeDetails(bool expanded)
        {
            if(lastFailure!=null && lastFailure.HasFindings)return;
            toastExpanded=expanded;
            Show("NoticeSummary",!expanded);Show("ToastDetails",expanded);
            Show("NoticeSnippet",!expanded && taskSummary!=null);
            UI<System.Windows.Shapes.Path>("NoticeChevron").RenderTransform=new RotateTransform(expanded?180:0);
            Btn("NoticeTip").Content=expanded?"收起详情":"查看详情";
            if(!expanded){MeasureSummary();return;}
            Show("NoticeTip",true);Show("ToastActions",true);
            Grid.SetRow(UI<DockPanel>("ToastActions"),2);
            RestoreNoticePosition();
        }
        void SetNoticeZoom(bool wide)
        {
            toastWide=wide;
            var button=Btn("NoticeZoom");
            string label=wide?"还原提示":"放大提示";
            button.ToolTip=label;
            System.Windows.Automation.AutomationProperties.SetName(button,label);
            UI<System.Windows.Shapes.Path>("NoticeZoomIcon").Data=Geometry.Parse(wide?"M2,7 H7 V2 M10,15 V10 H15":"M2,7 V2 H7 M10,15 H15 V10");
            Box("FollowUpText").MinHeight=wide?80:56;
            FitNotice();
        }
        // 换行位置随宽度而变，用首行字符和行内偏移定位到同一段文字。
        void SaveNoticePosition()
        {
            var details=Box("ToastDetails");
            // 放大后页尾可能自动向前补齐。用户还没滚动时，仍保留放大前的阅读位置。
            if(Math.Abs(details.VerticalOffset-noticeRestoredOffset)<.5 || details.ExtentHeight<=details.ViewportHeight+.5)return;
            int line=details.GetFirstVisibleLineIndex();
            if(line<0)return;
            noticeReadAt=Math.Max(0,details.GetCharacterIndexFromLineIndex(line));
            var rect=details.GetRectFromCharacterIndex(noticeReadAt);
            noticeReadTop=rect.IsEmpty?0:rect.Top;
        }
        void RestoreNoticePosition()
        {
            var details=Box("ToastDetails");
            if(noticeReadAt==0 && noticeReadTop==0){noticeRestoredOffset=0;details.ScrollToHome();return;}
            details.UpdateLayout();
            var rect=details.GetRectFromCharacterIndex(noticeReadAt);
            double target=rect.IsEmpty?0:details.VerticalOffset+rect.Top-noticeReadTop;
            noticeRestoredOffset=Math.Max(0,Math.Min(details.ExtentHeight-details.ViewportHeight,target));
            details.ScrollToVerticalOffset(noticeRestoredOffset);
        }
        void StartToastTimer()
        {
            toastTimer.Stop();
            if(noticeDrag!=null && noticeDrag.Active)return;
            var toast=UI<StackPanel>("NoticeStack");
            if(!closed && lastFailure!=null && lastFailure.IsResult && !groupExpanded && !toastExpanded && toast.IsVisible && !toast.IsMouseOver && !toast.IsKeyboardFocusWithin)toastTimer.Start();
        }
        void ExpireResult()
        {
            // 已排队的计时回调也要重新核对类型，不能误关刚出现的错误。
            toastTimer.Stop();
            if(lastFailure==null || !lastFailure.IsResult || toastExpanded || groupExpanded || noticeDrag!=null && noticeDrag.Active)return;
            if(lastFailure.Retry==null)failures.RemoveAll(n=>n.IsResult && n.Retry==null && n!=lastFailure);
            HideToast();
        }
        void HideToast()
        {
            if(lastFailure!=null)DismissNotice(lastFailure);
        }
        void MeasureSummary()
        {
            var text=Label("NoticeSummary");
            if(lastFailure==null || toastExpanded || text.ActualWidth<1 || text.Visibility!=Visibility.Visible)return;
            // 用当前字体和实际可用宽度排版，避免按字数估算中英文与换行后的高度。
            var value=taskSummary??lastFailure.Reason;
            var full=new TextBlock{Text=value,FontFamily=text.FontFamily,FontSize=text.FontSize,FontWeight=text.FontWeight,
                TextWrapping=text.TextWrapping,LineHeight=text.LineHeight,LineStackingStrategy=text.LineStackingStrategy};
            full.Measure(new Size(text.ActualWidth,Double.PositiveInfinity));
            bool more=full.DesiredSize.Height>text.MaxHeight+0.5;
            // 第二行恰好以换行符结尾时，系统自带的省略号不会出现。
            if(more)
            {
                int low=0,high=Math.Min(value.Length,512);
                while(low<high)
                {
                    int mid=(low+high+1)/2;
                    full.Text=value.Substring(0,mid).TrimEnd()+"…";
                    full.Measure(new Size(text.ActualWidth,Double.PositiveInfinity));
                    if(full.DesiredSize.Height<=text.MaxHeight+0.5)low=mid;else high=mid-1;
                }
                if(low>0 && Char.IsHighSurrogate(value[low-1]))low--;
                text.Text=value.Substring(0,low).TrimEnd()+"…";
            }
            else text.Text=value;
            bool details=more || taskSummary!=null && !String.Equals(taskSummary,lastFailure.Reason,StringComparison.Ordinal);
            Show("NoticeTip",details);
            var retry=Btn("ToastRetry");
            var actions=UI<DockPanel>("ToastActions");
            bool compact=!details && lastFailure.AllowsReply && retry.Visibility==Visibility.Visible &&
                Btn("Redeploy").Visibility!=Visibility.Visible && full.DesiredSize.Height<=text.LineHeight;
            if(compact)
            {
                retry.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
                compact=full.DesiredSize.Width+retry.DesiredSize.Width+16<=text.ActualWidth;
            }
            // 单行错误有足够空间时把重试放到同一行，不改变用于测量的正文宽度。
            Grid.SetRow(actions,compact?1:2);
            actions.Margin=new Thickness(0,compact?3:5,2,0);
            Show("ToastActions",details || Btn("ResultConversation").Visibility==Visibility.Visible ||
                retry.Visibility==Visibility.Visible || Btn("Redeploy").Visibility==Visibility.Visible);
        }
        void NoticeExcerpt(TaskNotice item)
        {
            taskSummary=null;
            Show("NoticeSnippet",false);
            Label("NoticeCode").Text="";
            UI<System.Windows.Shapes.Path>("NoticeChevron").RenderTransform=Transform.Identity;
            if(item==null || item.HasFindings || !item.AllowsReply)return;
            bool file=item.Kind=="remove" || item.Kind=="cleanup";
            string detail;
            if(file)
            {
                var path=Regex.Match(item.Reason,@"(?m)^[ \t]*(?:\?\?|[MADRCU]{1,2})[ \t]+([^\r\n]+)");
                if(!path.Success)return;
                taskSummary=item.Reason.Split('\n')[0].Trim();
                detail=path.Groups[1].Value;
            }
            else
            {
                if(item.Kind!="delivery" || !item.Title.Contains("提交失败"))return;
                var error=Regex.Match(item.Reason,@"(?im)^[ \t]*(\d+:\d+)[ \t]+error[ \t]+([^\r\n]+)");
                if(!error.Success)return;
                var count=Regex.Match(item.Reason,@"(?im)(?:^|\()[ \t]*(\d+)[ \t]+errors?\b");
                taskSummary="提交前检查发现"+(count.Success?" "+count.Groups[1].Value+" 个":"")+"错误，代码尚未推送。";
                detail=error.Groups[1].Value+"  "+error.Groups[2].Value;
            }
            Label("NoticeSummary").Text=taskSummary;
            Label("NoticeCode").Text=detail;Label("NoticeCode").ToolTip=detail;
            UI<System.Windows.Shapes.Path>("NoticeGlyph").Data=Geometry.Parse(file?
                "M3,1 H10 L14,5 V15 H3 Z M10,1 V5 H14 M6,8 H11 M6,11 H9":
                "M2,2 H14 Q15,2 15,3 V13 Q15,14 14,14 H2 Q1,14 1,13 V3 Q1,2 2,2 Z M4,6 L6,8 L4,10 M8,10 H12");
            Show("NoticeSnippet",true);
        }
        void RefreshRetry()
        {
            if(lastFailure==null)return;
            var button=Btn("ToastRetry");
            string block=RetryBlock(lastFailure);
            button.IsEnabled=block==null && Root.IsEnabled;button.ToolTip=block;
            ToolTipService.SetShowOnDisabled(button,true);
        }
        void SaveNoticeView(TaskNotice item)
        {
            if(item==null || !item.AllowsReply)return;
            if(toastExpanded)SaveNoticePosition();
            item.Zoomed=toastWide;item.DetailsOpen=toastExpanded;
            item.ReadAt=noticeReadAt;item.ReadTop=noticeReadTop;
            var input=Box("FollowUpText");
            item.InputStart=input.SelectionStart;item.InputLength=input.SelectionLength;item.InputTop=input.VerticalOffset;
        }
        void PresentError()
        {
            SaveNoticeView(lastFailure);
            toastTimer.Stop();toastExpanded=false;
            var item=failures.FirstOrDefault();
            // 卡片共用输入框。切换时只放开旧卡片的焦点，避免连续回车发送下一条。
            if(lastFailure!=null && (item==null || !lastFailure.Same(item)) && UI<Grid>("ErrorToast").IsKeyboardFocusWithin)
                System.Windows.Input.Keyboard.ClearFocus();
            lastFailure=item;
            noticeReadAt=item==null?0:Math.Min(item.ReadAt,(item.Reason??"").Length);
            noticeReadTop=item==null?0:item.ReadTop;noticeRestoredOffset=0;
            SetNoticeZoom(item!=null && item.Zoomed);
            bool local=item!=null && item.LocalCheck;
            UpdateNoticeCategory(item);
            Show("LocalToast",local);
            if(local)Label("LocalToastText").Text=item.Reason;
            Show("NoticeZoom",item!=null && !item.IsResult && !local);
            Show("ErrorToast",item!=null);
            PresentFollowUp(item);
            UpdateProgress();
            Show("Redeploy",item!=null && !item.Retired && item.Kind=="build" && item.Build!=null);
            Show("ResultConversation",item!=null && item.IsResult && item.CanOpen);
            Box("ToastDetails").Text=Label("NoticeSummary").Text=item==null || item.HasFindings?"":item.Reason;
            var issues=UI<ContentControl>("ToastIssues");
            issues.Content=item!=null && item.HasFindings?ReviewList(item,230):null;
            Show("ToastIssues",issues.Content!=null);
            NoticeExcerpt(item);
            if(item==null)return;
            bool compact=item.IsResult && !item.CanOpen && item.Reason.Length<=22 && !item.Reason.Contains("\n");
            Label("NoticeTitle").Text=compact?item.Reason:local && replySwitcher && item.Work!=null?
                item.Work.Key+" · 本地验证":NoticeHeading(item);
            BindNoticeLink("NoticeOpen",item.CanOpen?(Action)(()=>{if(local)ShowReviewTask(NoticeReview(item));else FollowUp(item,false);}):null,Label("NoticeTitle").Text);
            var tone=Ink(local?"#6941B7":item.Kind=="success"?"#087D60":item.Kind=="info"?"#1268BA":"#C73B37");
            UI<System.Windows.Shapes.Ellipse>("NoticeRing").Stroke=tone;
            var mark=UI<System.Windows.Shapes.Path>("NoticeMark");
            mark.Stroke=tone;
            mark.Data=local?(Geometry)Root.FindResource("PauseMark"):Geometry.Parse(item.Kind=="success"?"M4.8,8.6 L7.4,11.1 L12.2,5.9":
                item.Kind=="info"?"M8.5,5 L8.5,5.3 M8.5,8 L8.5,12":"M6,6 L11,11 M11,6 L6,11");
            toastTimer.Interval=TimeSpan.FromSeconds(item.IsResult && !item.CanOpen && item.Retry==null?3:10);
            Show("ToastDetails",false);Show("NoticeSummary",!compact && !local && !item.HasFindings);
            Grid.SetRow(UI<DockPanel>("ToastActions"),2);
            Btn("NoticeTip").Content="查看详情";Show("NoticeTip",false);
            Btn("ToastRetry").Content=item.RetryLabel;
            if(item.RetryLabel=="打开 Jenkins")ActionIcons.ExternalAction(Btn("ToastRetry"));
            else Btn("ToastRetry").ClearValue(System.Windows.Automation.AutomationProperties.NameProperty);
            bool link=item.CanOpen || item.RetryLabel=="查看日志";
            Btn("ToastRetry").Style=(Style)Root.FindResource(link?"NoticeLink":"primary");
            Btn("ToastRetry").Padding=link?new Thickness(3,5,3,5):new Thickness(14,6,14,6);
            bool retry=!item.Retired && (item.Retry!=null || item.Kind=="query" || item.Kind=="detail" || item.Kind=="today" || item.Kind=="remove" ||
                item.Kind=="create" || item.Kind=="delivery" && item.RetryLabel!="重试");
            Show("ToastRetry",retry);Show("ToastActions",!local && (retry || item.CanOpen) &&
                (!item.HasFindings || !item.AllowsReply || item.ReviewEditing || item.Retired || item.Sent));
            RefreshRetry();MeasureSummary();
            if(item.AllowsReply)
            {
                var input=Box("FollowUpText");
                int start=Math.Min(item.InputStart,input.Text.Length);
                input.Select(start,Math.Min(item.InputLength,input.Text.Length-start));
                input.ScrollToVerticalOffset(item.InputTop);
                if(item.DetailsOpen)SetNoticeDetails(true);
            }
            StartToastTimer();
        }
        internal static string ErrorReason(Exception ex)
        {
            var reasons=new List<string>();
            for(var cause=ex;cause!=null;cause=cause.InnerException)
            {
                string message=cause.Message;
                if(!String.IsNullOrWhiteSpace(message) && !reasons.Any(line=>line.Contains(message)))reasons.Add(message);
            }
            return reasons.Count==0?ex.GetBaseException().GetType().Name:String.Join("\n",reasons);
        }
        internal void ReportError(string title,Exception ex)
        {
            var reason=TaskNotice.Clean(ErrorReason(ex));
            RecordFailure(new TaskNotice{Kind="other",Title=title,Target=title+"\n"+reason},reason);
        }
        // 普通结果合并重复项，最多保留最近三条，错误和撤销操作优先。
        internal void ReportResult(string message,bool info=false,Action undo=null,string title=null,IssueReview review=null)
        {
            string reason=TaskNotice.Clean(message);
            if(closed || reason.Length==0)return;
            var item=new TaskNotice{Kind=info?"info":"success",Title=title??(info?"提示":"操作完成"),Reason=reason,
                Target=Guid.NewGuid().ToString(),RetryLabel="撤销",Retry=undo}.ForReview(review);
            bool replace=lastFailure!=null && lastFailure.IsResult && lastFailure.Retry==null && !toastExpanded && !groupExpanded;
            if(undo==null)failures.RemoveAll(n=>n.IsResult && n.Retry==null && n.Thread==item.Thread && n.Reason==reason && (n!=lastFailure || replace));
            int index=failures.FindIndex(n=>n.IsResult && n.Retry==null && (n!=lastFailure || replace));
            if(lastFailure!=null && lastFailure.Retired && !toastExpanded && !groupExpanded){index=0;replace=true;}
            failures.Insert(index==-1?failures.Count:index,item);
            foreach(var old in failures.Where(n=>n.IsResult && n.Retry==null).Skip(3).ToList())failures.Remove(old);
            if(lastFailure==null || replace)PresentError();else RefreshGroup();
        }
        void MarkNoticeSeen(TaskNotice item)
        {
            if(item==null || item.Receipt==null || prefs.SeenTaskNotices.Contains(item.Receipt))return;
            var receipts=prefs.SeenTaskNotices;
            receipts.Add(item.Receipt);
            if(receipts.Count>512)receipts.RemoveRange(0,receipts.Count-512);
            try{prefs.Save(prefsFile);}
            catch(Exception ex){receipts.Remove(item.Receipt);System.Diagnostics.Trace.TraceWarning("保存已读提示失败："+ex.Message);}
        }
        void RecordFailure(TaskNotice item,string reason,bool automatic=false)
        {
            if(closed)return;
            item.Reason=TaskNotice.Clean(reason);
            if(item.Kind=="delivery" && !item.HasFindings && item.Reason.Contains("项待处理问题"))
                item.Findings=ReviewFinding.Numbered(item.Reason);
            if(String.IsNullOrEmpty(item.Reason))item.Reason="未收到错误说明，请重新尝试。";
            if(item.Kind=="remove" || item.Kind=="cleanup" || item.Kind=="jenkins")
            {
                item.Receipt=item.ReceiptKey();
                if(automatic && item.MainRemoval && failures.Any(n=>!n.Retired && n.Same(item) && n.Receipt==item.Receipt))return;
                if(automatic && (prefs.SeenTaskNotices.Contains(item.Receipt) ||
                    item.MainRemoval && prefs.SeenTaskNotices.Contains(item.ReceiptKey(true))))
                {
                    if(!failureReplies.Any(n=>n.Same(item) && n.Receipt==item.Receipt))RememberFailure(item);
                    return;
                }
            }
            item.Retired=false;
            bool preempt=lastFailure!=null && (lastFailure.IsResult || lastFailure.Retired) && !toastExpanded;
            if(preempt && lastFailure.IsResult && lastFailure.Retry==null)failures.Remove(lastFailure);
            int index=failures.FindIndex(n=>n.Same(item));
            if(index<0)
            {
                int firstResult=failures.FindIndex(n=>n.IsResult || n.Retired);
                if(firstResult<0 || (firstResult==0 && toastExpanded))failures.Add(item);
                else failures.Insert(firstResult,item);
            }
            else if((automatic || index==0 && toastExpanded || failures[index].Sending) && failures[index].Reason==item.Reason)return;
            else
            {
                var previous=failures[index];
                if(previous==lastFailure)SaveNoticeView(previous);
                item.Draft=previous.Draft;
                item.IncludeReason=previous.IncludeReason;
                item.ContinueAfterFix=previous.ContinueAfterFix;
                item.Zoomed=previous.Zoomed;
                item.DetailsOpen=!item.HasFindings && previous.DetailsOpen;
                item.ReviewEditing=previous.ReviewEditing || !String.IsNullOrWhiteSpace(item.Draft);
                item.InputStart=previous.InputStart;item.InputLength=previous.InputLength;item.InputTop=previous.InputTop;
                if(previous.Reason==item.Reason)
                {
                    if(item.HasFindings)item.SelectedFindings.UnionWith(previous.SelectedFindings);
                    item.ReadAt=previous.ReadAt;item.ReadTop=previous.ReadTop;
                    item.ReplyHint=previous.ReplyHint;
                }
                failures[index]=item;
            }
            RememberFailure(item);
            if(lastFailure==null || preempt || index==0)PresentError();else RefreshGroup();
        }
        static string NoticeHeading(TaskNotice item)
        {
            var title=item.HasFindings?(item.Title??"").Replace("AI 审查失败","AI 审查未通过"):item.Title;
            return item.Retired?"上次错误 · "+title:title;
        }
        // 后台刷新成功或切换工单时只撤掉失效的操作，原错误留给用户查看和关闭。
        void ResolveNotice(TaskNotice item)
        {
            var note=failures.FirstOrDefault(n=>!n.IsResult && !n.Retired && n.Same(item));
            RetireFailure(item);
            if(note==null)return;
            note.Retired=true;note.Retry=null;
            if(note==lastFailure)
            {
                Label("NoticeTitle").Text=NoticeHeading(note);
                PresentFollowUp(note);
                Show("Redeploy",false);Show("ToastRetry",false);Show("ToastActions",Btn("NoticeTip").Visibility==Visibility.Visible);
            }
            RefreshGroup();
        }
        void DismissNotice(TaskNotice item)
        {
            MarkNoticeSeen(item);
            int removed=failures.RemoveAll(n=>n.Same(item));
            if(lastFailure!=null && lastFailure.Same(item))PresentError();
            else if(removed>0){RefreshGroup();StartToastTimer();}
        }
        void ResolveRemoval(Workspace w,string extraFolder=null)
        {
            foreach(var n in failures.Concat(failureReplies).Distinct().Where(x=>(x.Kind=="remove" || x.Kind=="cleanup") &&
                x.Work==w && x.Target==(extraFolder??w.Tag) && x.Scope==w.Scope).ToArray())
            {
                RetireFailure(n);
                if(failures.Contains(n))DismissNotice(n);
            }
        }
        void RemovalFailed(Workspace w,string reason,bool automatic=false)
        {
            RecordFailure(TaskNotice.Removal(w),reason,automatic);
        }
        Workspace NoticeWorkspace(TaskNotice n)
        {
            return book.All.FirstOrDefault(w=>w.Tag==n.Target && w.Scope==n.Scope);
        }
        string RetryBlock(TaskNotice n)
        {
            if(n.Retired)return "该操作已结束";
            if(n.Sending || n.Sent && n.Retry==null)return "请在原会话中核对最新状态。";
            if(n.Kind!="remove")return null;
            var w=NoticeWorkspace(n);
            var block=RemovalBlock(w);
            if(block!=null)return block;
            if(w.ThreadId!=n.Thread || w.TurnId!=n.Turn)return "任务已变化，请到原工作区重新检查。";
            return null;
        }
        async Task RetryNotice(TaskNotice n)
        {
            if(closed || Busy || RetryBlock(n)!=null)return;
            if(n.Retry!=null){n.Retry();return;}
            if(n.Kind=="delivery" || n.Kind=="create"){await RetryTask(n,false);return;}
            if(n.Kind=="remove"){await RemoveLocal(NoticeWorkspace(n));return;}
            if(n.Kind!="query" && n.Kind!="detail" && n.Kind!="today")return;
            if(client==null || client.Scope!=n.Scope)await Activate(n.Scope,openList:n.Kind=="query");
            if(closed || client==null || client.Scope!=n.Scope || Busy)return;
            if(n.Kind=="today"){suggestionTime=DateTime.MinValue;OpenPlans();return;}
            if(n.Kind=="detail")
            {
                var entry=latest.FirstOrDefault(e=>e.Id==n.Thread);
                await SelectTicket(tickets.FirstOrDefault(t=>t.Key==n.Target)??new Ticket{Key=n.Target,Project=n.Target.Split('-')[0]},entry);
                return;
            }
            if(filter!=null && filter.Jql==n.Query && UI<DockPanel>("Results").Visibility==Visibility.Visible)
            {
                await ChangePage(n.Start,n.Size);return;
            }
            if(UI<DockPanel>("Results").Visibility!=Visibility.Visible)TableView();
            await RunAction(()=>LoadPage(new IssueFilter{Name=n.Filter,Jql=n.Query},n.Start,n.Size));
        }

    }
}
