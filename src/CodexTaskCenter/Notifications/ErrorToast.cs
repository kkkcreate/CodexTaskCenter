using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        readonly List<TaskNotice> failures=new List<TaskNotice>();
        readonly System.Windows.Threading.DispatcherTimer toastTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(10)};
        TaskNotice lastFailure;
        bool toastExpanded;

        // 在任务卡片和工作台共用的窗口层显示操作结果，图片预览时也可阅读和关闭。
        internal void MountNotices(Grid frame,FrameworkElement normalHeader)
        {
            var toast=UI<Grid>("ErrorToast");
            UI<Grid>("Actions").Children.Remove(toast);
            TextElement.SetFontFamily(toast,Root.FontFamily);
            var layer=new Grid();
            toast.Width=toast.MaxWidth;
            layer.SetBinding(UIElement.VisibilityProperty,new System.Windows.Data.Binding("Visibility"){Source=normalHeader});
            layer.SizeChanged+=(s,e)=>{
                // 先固定可用宽度，再计算省略号。避免摘要长度反复改变容器宽度，阻塞布局和滚动。
                toast.Width=Math.Max(toast.MinWidth,Math.Min(toast.MaxWidth,e.NewSize.Width-toast.Margin.Left-toast.Margin.Right));
                Box("ToastDetails").MaxHeight=Math.Max(50,Math.Min(230,e.NewSize.Height-154));
            };
            layer.Children.Add(toast);
            frame.Children.Add(layer);
        }
        void SetupErrors()
        {
            var toast=UI<Grid>("ErrorToast");
            Root.IsEnabledChanged+=(s,e)=>RefreshRetry();
            toastTimer.Tick+=(s,e)=>HideToast();
            toast.MouseEnter+=(s,e)=>toastTimer.Stop();
            toast.MouseLeave+=(s,e)=>StartToastTimer();
            toast.IsKeyboardFocusWithinChanged+=(s,e)=>StartToastTimer();
            toast.IsVisibleChanged+=(s,e)=>StartToastTimer();
            Label("NoticeSummary").SizeChanged+=(s,e)=>MeasureSummary();
            Btn("DismissToast").Click+=(s,e)=>HideToast();
            Btn("NoticeTip").Click+=(s,e)=>{
                toastExpanded=!toastExpanded;
                Show("NoticeSummary",!toastExpanded);Show("ToastDetails",toastExpanded);
                Btn("NoticeTip").Content=toastExpanded?"收起详情":"查看详情";
                if(toastExpanded)Box("ToastDetails").ScrollToHome();
                StartToastTimer();
            };
            Btn("ToastRetry").Click+=async(s,e)=>{
                var error=lastFailure;
                if(error==null || Busy || closed)return;
                string block=RetryBlock(error);
                if(block!=null){RefreshRetry();return;}
                HideToast();
                try{await RetryNotice(error);}catch(Exception ex){if(error.IsResult)ReportError("撤销失败",ex);else RecordFailure(error,ErrorReason(ex));}
            };
        }
        void StartToastTimer()
        {
            toastTimer.Stop();
            var toast=UI<Grid>("ErrorToast");
            if(!closed && !toastExpanded && toast.IsVisible && !toast.IsMouseOver && !toast.IsKeyboardFocusWithin)toastTimer.Start();
        }
        void HideToast()
        {
            if(lastFailure!=null)ResolveNotice(lastFailure);
        }
        void MeasureSummary()
        {
            var text=Label("NoticeSummary");
            if(lastFailure==null || toastExpanded || text.ActualWidth<1 || text.Visibility!=Visibility.Visible)return;
            // 用当前字体和实际可用宽度排版，避免按字数估算中英文与换行后的高度。
            var value=lastFailure.Reason;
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
            Show("NoticeTip",more);
            Show("ToastActions",more || Btn("ToastRetry").Visibility==Visibility.Visible);
        }
        void RefreshRetry()
        {
            if(lastFailure==null)return;
            var button=Btn("ToastRetry");
            string block=RetryBlock(lastFailure);
            button.IsEnabled=block==null && Root.IsEnabled;button.ToolTip=block;
            ToolTipService.SetShowOnDisabled(button,true);
        }
        void PresentError()
        {
            toastTimer.Stop();toastExpanded=false;
            lastFailure=failures.FirstOrDefault();
            var item=lastFailure;
            Show("ErrorToast",item!=null);
            Box("ToastDetails").Text=Label("NoticeSummary").Text=item==null?"":item.Reason;
            if(item==null)return;
            bool compact=item.IsResult && item.Reason.Length<=22 && !item.Reason.Contains("\n");
            Label("NoticeTitle").Text=compact?item.Reason:item.Title;
            var tone=Ink(item.Kind=="success"?"#087D60":item.Kind=="info"?"#1268BA":"#C73B37");
            UI<System.Windows.Shapes.Ellipse>("NoticeRing").Stroke=tone;
            var mark=UI<System.Windows.Shapes.Path>("NoticeMark");
            mark.Stroke=tone;
            mark.Data=System.Windows.Media.Geometry.Parse(item.Kind=="success"?"M4.8,8.6 L7.4,11.1 L12.2,5.9":
                item.Kind=="info"?"M8.5,5 L8.5,5.3 M8.5,8 L8.5,12":"M6,6 L11,11 M11,6 L6,11");
            toastTimer.Interval=TimeSpan.FromSeconds(item.IsResult && item.Retry==null?3:10);
            Show("ToastDetails",false);Show("NoticeSummary",!compact);
            Btn("NoticeTip").Content="查看详情";Show("NoticeTip",false);
            Btn("ToastRetry").Content=item.RetryLabel;
            bool retry=item.Retry!=null || item.Kind=="query" || item.Kind=="detail" || item.Kind=="today" || item.Kind=="remove";
            Show("ToastRetry",retry);Show("ToastActions",retry);
            RefreshRetry();MeasureSummary();StartToastTimer();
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
        // 短提示只显示最近一次操作。错误和带撤销按钮的结果保留到用户看过为止。
        internal void ReportResult(string message,bool info=false,Action undo=null)
        {
            string reason=TaskNotice.Clean(message);
            if(closed || reason.Length==0)return;
            var item=new TaskNotice{Kind=info?"info":"success",Title=info?"提示":"操作完成",Reason=reason,
                Target=Guid.NewGuid().ToString(),RetryLabel="撤销",Retry=undo};
            bool replace=lastFailure!=null && lastFailure.IsResult && lastFailure.Retry==null && !toastExpanded;
            failures.RemoveAll(n=>n.IsResult && n.Retry==null && (n!=lastFailure || replace));
            failures.Add(item);
            if(lastFailure==null || replace)PresentError();
        }
        void RecordFailure(TaskNotice item,string reason)
        {
            if(closed)return;
            item.Reason=TaskNotice.Clean(reason);
            if(String.IsNullOrEmpty(item.Reason))item.Reason="未收到错误说明，请重新尝试。";
            bool preempt=lastFailure!=null && lastFailure.IsResult && !toastExpanded;
            if(preempt && lastFailure.Retry==null)failures.Remove(lastFailure);
            int index=failures.FindIndex(n=>n.Same(item));
            if(index<0)
            {
                int firstResult=failures.FindIndex(n=>n.IsResult);
                if(firstResult<0 || (firstResult==0 && toastExpanded))failures.Add(item);
                else failures.Insert(firstResult,item);
            }
            else if(index==0 && toastExpanded && lastFailure.Reason==item.Reason)return;
            else failures[index]=item;
            if(lastFailure==null || preempt || index==0)PresentError();
        }
        void ResolveNotice(TaskNotice item)
        {
            failures.RemoveAll(n=>n.Same(item));
            if(lastFailure!=null && lastFailure.Same(item))PresentError();
        }
        void ResolveRemoval(Workspace w)
        {
            foreach(var n in failures.Where(x=>x.Kind=="remove" && x.Target==w.Tag && x.Scope==w.Scope).ToArray())ResolveNotice(n);
        }
        void RemovalFailed(Workspace w,string reason)
        {
            RecordFailure(TaskNotice.Removal(w),reason);
        }
        Workspace NoticeWorkspace(TaskNotice n)
        {
            return book.All.FirstOrDefault(w=>w.Tag==n.Target && w.Scope==n.Scope);
        }
        string RetryBlock(TaskNotice n)
        {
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
            if(n.Kind=="remove"){await RemoveLocal(NoticeWorkspace(n));return;}
            if(n.Kind!="query" && n.Kind!="detail" && n.Kind!="today")return;
            if(client==null || client.Scope!=n.Scope)await Activate(n.Scope);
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
            TableView();
            await RunAction(async()=>{
                await LoadPage(new IssueFilter{Name=n.Filter,Jql=n.Query},n.Start,n.Size);
                if(client!=null && client.Scope==n.Scope)TableView();
            });
        }

    }
}
