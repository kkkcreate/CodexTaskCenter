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
            var steps=UI<UniformGrid>("DeliverySteps");
            steps.Children.Clear();
            for(int i=0;i<progress.Steps.Length;i++)
            {
                bool current=i==progress.Index,done=i<progress.Index;
                var cell=new StackPanel{Margin=new Thickness(2,0,2,0)};
                cell.Children.Add(new Border{Height=4,CornerRadius=new CornerRadius(2),
                    Background=Ink(done?"#159475":current?"#0969BD":"#E4EAF1")});
                cell.Children.Add(new TextBlock{Text=progress.Steps[i],FontSize=12,Margin=new Thickness(0,6,0,0),
                    TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,
                    FontWeight=current?FontWeights.SemiBold:FontWeights.Normal,
                    Foreground=Ink(done?"#087D60":current?"#0969BD":"#697B91")});
                steps.Children.Add(cell);
            }
            Label("DeliveryDetail").Text=progress.Detail;
            Label("DeliveryDestination").Text=progress.Location;
            Show("DeliveryDestination",progress.Target!=null);
        }
    }
}
