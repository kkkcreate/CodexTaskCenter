using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        // 每个工作区独立记录进度，折叠和切换提示时保留原始开始时间。
        sealed class DeliveryProgress : IDisposable
        {
            readonly JiraBoard board;
            readonly OperationNotice notice;
            readonly string key;
            internal readonly Stopwatch Watch=Stopwatch.StartNew();
            internal readonly string[] Steps={"检查工作区","AI 审查","本地提交","推送代码","核对远程"};
            internal int Index;
            internal Action StopReview;
            internal string Detail,Target,Revision;
            internal string Position {get{return (Index+1)+"/"+Steps.Length;}}
            internal DeliveryProgress(JiraBoard owner,string issue,IssueReview review=null,string title=null)
            {
                board=owner;key=issue;
                notice=new OperationNotice(owner,"",this,review==null?null:TaskCaption(issue,title),
                    review==null?null:(Action)(()=>owner.ShowReviewTask(review)));
                Advance(0,"正在检查工作区、任务分支和文件变更…");
            }
            internal void Advance(int index,string detail)
            {
                Index=index;Detail=detail;
                notice.Update(key+" · 交付中 · "+Steps[index]+"  "+Position);
            }
            internal void DetailChanged(string status)
            {
                if(!notice.Visible || String.IsNullOrWhiteSpace(status))return;
                Detail=TaskNotice.Clean(status);
                if(board.shownDelivery==this)board.Label("DeliveryDetail").Text=Detail;
            }
            internal string Location
            {
                get{return Target==null?"":"目标分支  "+Target+(Revision==null?"":"   ·   "+Revision);}
            }
            public void Dispose(){notice.Dispose();}
        }

        DeliveryProgress shownDelivery;
        readonly DispatcherTimer deliveryClock=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        void UpdateDeliveryClock()
        {
            if(shownDelivery==null)
            {
                deliveryClock.Stop();return;
            }
            var elapsed=shownDelivery.Watch.Elapsed;
            Label("DeliveryClock").Text="已用 "+((int)elapsed.TotalMinutes).ToString("00")+":"+elapsed.Seconds.ToString("00");
            if(!UI<StackPanel>("DeliveryPanel").IsVisible)deliveryClock.Stop();
            else if(!deliveryClock.IsEnabled)deliveryClock.Start();
        }
        void ShowDeliveryProgress(DeliveryProgress progress)
        {
            shownDelivery=progress;
            Show("DeliveryPanel",progress!=null);Show("DeliveryClock",progress!=null);
            UpdateDeliveryClock();
            Label("ProgressLabel").FontWeight=progress==null?FontWeights.Normal:FontWeights.SemiBold;
            if(progress==null)return;
            PaintDeliverySteps(UI<UniformGrid>("DeliverySteps"),progress.Steps,progress.Index);
            Label("DeliveryDetail").Text=progress.Detail;
            Label("DeliveryDestination").Text=progress.Location;
            Show("DeliveryDestination",progress.Target!=null);
            Show("StopDeliveryReview",progress.Index==1 && progress.StopReview!=null);
        }
        static void PaintDeliverySteps(UniformGrid steps,string[] titles,int index,bool waiting=false)
        {
            steps.Children.Clear();
            steps.Columns=titles.Length;
            for(int i=0;i<titles.Length;i++)
            {
                bool current=i==index,done=i<index;
                var cell=new StackPanel{Margin=new Thickness(2,0,2,0)};
                cell.Children.Add(new Border{Height=4,CornerRadius=new CornerRadius(2),
                    Background=Ink(done?"#159475":current?(waiting?"#8357CE":"#0969BD"):"#E4EAF1")});
                var label=new TextBlock{Text=titles[i],FontSize=waiting?11.5:12,Margin=new Thickness(0,6,0,0),
                    TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,
                    FontWeight=current?FontWeights.SemiBold:FontWeights.Normal,
                    Foreground=Ink(done?"#087D60":current?(waiting?"#6941B7":"#0969BD"):"#697B91")};
                // 窄窗里统一收紧五个步骤的字号，避免“检查工作区”只剩末字换行。
                if(!waiting)cell.SizeChanged+=(s,e)=>{if(e.WidthChanged)label.FontSize=e.NewSize.Width<61?11:12;};
                cell.Children.Add(label);
                steps.Children.Add(cell);
            }
        }
    }
}
