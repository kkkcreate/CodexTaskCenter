using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        FrameworkElement ExitProgressRow(WorkflowCheckpoint item)
        {
            string title=TaskCaption(RecoveryTicket(item),item.Title);
            bool local=item.Kind=="local",git=item.Kind=="commit" || item.Kind=="push";
            var tone=Ink(local?"#6941B7":git?"#0869C5":"#087962");
            var state=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(10,0,0,0)};
            if(local)
            {
                var icon=new Grid{Width=17,Height=17};
                icon.Children.Add(new Ellipse{Margin=new Thickness(2),Stroke=tone,StrokeThickness=1.25});
                icon.Children.Add(new Path{Data=(Geometry)Root.FindResource("PauseMark"),Stroke=tone,StrokeThickness=1.5});
                state.Children.Add(icon);
            }
            else if(git)state.Children.Add(new Path{Style=(Style)Root.FindResource("BranchMark"),Stroke=tone});
            else state.Children.Add(ActionIcons.Icon(ActionIcons.Refresh,tone));
            state.Children.Add(new TextBlock{Text=item.Stage,ToolTip=item.Stage,MaxWidth=149,VerticalAlignment=VerticalAlignment.Center,
                FontSize=12.5,FontWeight=FontWeights.SemiBold,Foreground=tone,Margin=new Thickness(5,0,0,0),
                TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis});
            var top=new DockPanel();
            DockPanel.SetDock(state,Dock.Right);top.Children.Add(state);
            top.Children.Add(new TextBlock{Text=title,ToolTip=title,Foreground=Ink("#172E48"),FontWeight=FontWeights.SemiBold,
                TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=14,VerticalAlignment=VerticalAlignment.Center});
            var body=new StackPanel();
            body.Children.Add(top);
            if(!String.IsNullOrWhiteSpace(item.Hint))
                body.Children.Add(new TextBlock{Text=item.Hint,TextWrapping=TextWrapping.Wrap,LineHeight=19,
                    Margin=new Thickness(0,3,0,0),Foreground=Ink("#526B88"),FontSize=12.5});
            return new Border{BorderBrush=Ink("#E0E8F2"),BorderThickness=new Thickness(0,1,0,0),
                Padding=new Thickness(0,12,0,12),Child=body};
        }

        internal string AskSaveAndExit(WorkflowCheckpoint[] jobs,bool pending=false)
        {
            if(jobs==null || jobs.Length==0 && !pending)return "save";
            if(shell==null || shell!=InlinePrompt.Owner || InlinePrompt.Active)return "cancel";
            var win=shell.Window;
            var card=(Border)win.FindName("QuestionCard");
            var close=(Button)win.FindName("QuestionClose");
            var cancel=(Button)win.FindName("Dismiss");
            var scroll=(ScrollViewer)win.FindName("QuestionScroll");
            var content=(StackPanel)scroll.Content;
            var header=(DockPanel)close.Parent;
            var footer=(DockPanel)((StackPanel)cancel.Parent).Parent;
            var frame=(DockPanel)card.Child;
            double oldWidth=card.MaxWidth,oldHeight=scroll.MaxHeight;
            var history=new Viewbox{Width=21,Height=21,Margin=new Thickness(0,0,9,0),
                Child=new Path{Width=24,Height=24,Stroke=Ink("#0869C5"),StrokeThickness=2,
                    StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                    Data=Geometry.Parse("M3 4 V10 H9 M3 10 A9 9 0 1 1 5 18 M12 7 V12 L16 14")}};
            var list=new StackPanel{Name="ExitProgress",Margin=new Thickness(0,14,0,0)};
            foreach(var item in jobs)list.Children.Add(ExitProgressRow(item));
            var disclaimer=new DockPanel();
            var check=ActionIcons.Icon(ActionIcons.Check,Ink("#426585"));
            check.Margin=new Thickness(0,0,8,0);disclaimer.Children.Add(check);
            disclaimer.Children.Add(new TextBlock{Text="保留原对话、工作区和当前步骤。重新打开后不会自动提交、推送或发起部署。",
                Foreground=Ink("#456382"),TextWrapping=TextWrapping.Wrap,FontSize=12.5,LineHeight=19});
            var note=new Border{Background=Ink("#F1F6FB"),CornerRadius=new CornerRadius(7),Padding=new Thickness(12,10,12,10),
                Margin=new Thickness(0,10,0,0),Child=disclaimer};
            DockPanel.SetDock(note,Dock.Bottom);
            var minimize=new Button{Name="ExitMinimize",Content="最小化，继续运行",Foreground=Ink("#0869C5"),Height=32,
                HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(2,0,2,0),FontSize=13};
            bool keepRunning=false;
            RoutedEventHandler dismiss=(s,e)=>cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            minimize.Click+=(s,e)=>{keepRunning=true;dismiss(s,e);};
            // 只让任务列表滚动。窗口很窄时把最小化单独排在一行，保存和取消始终可见。
            Action layout=()=>{
                DockPanel.SetDock(minimize,win.Width<460?Dock.Top:Dock.Left);
                scroll.MaxHeight=Math.Min(440,Math.Max(80,win.Height-(win.Width<460?305:256)));
            };
            SizeChangedEventHandler resized=(s,e)=>layout();
            try
            {
                card.MaxWidth=588;
                close.Visibility=Visibility.Visible;close.Click+=dismiss;
                header.Children.Insert(header.Children.Count-1,history);
                content.Children.Add(list);
                frame.Children.Insert(frame.Children.IndexOf(scroll),note);
                footer.Children.Insert(0,minimize);
                win.SizeChanged+=resized;layout();
                string text=(jobs.Length==0?"仍有操作正在进行。":"有 "+jobs.Length+" 项任务尚未结束。")+
                    "下次打开时，可从「工作流」继续已保存的任务。"+
                    (pending?"部分操作可能中断，未发送的附件需重新添加。":"");
                bool accepted=InlinePrompt.Ask("保存工作进度并退出？",text,null,"保存进度并退出","取消");
                return accepted?"save":keepRunning?"minimize":"cancel";
            }
            finally
            {
                win.SizeChanged-=resized;
                header.Children.Remove(history);content.Children.Remove(list);
                frame.Children.Remove(note);footer.Children.Remove(minimize);
                close.Click-=dismiss;close.Visibility=Visibility.Collapsed;
                card.MaxWidth=oldWidth;scroll.MaxHeight=oldHeight;
            }
        }
    }
}
