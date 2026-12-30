using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        // 审查弹窗、工作流和原对话共用同一份清单。展开只改变阅读范围，不改变发送范围。
        ScrollViewer ReviewList(TaskNotice note,double maxHeight)
        {
            var stack=new StackPanel();
            var scroll=new ScrollViewer{Content=stack,MaxHeight=maxHeight,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Focusable=false};
            var header=new DockPanel{Margin=new Thickness(0,0,0,3)};
            var all=new Button{Style=(Style)Root.FindResource("NoticeLink"),FontSize=12,Margin=new Thickness(4,0,0,0),Padding=new Thickness(2,4,2,4)};
            DockPanel.SetDock(all,Dock.Right);
            header.Children.Add(all);
            header.Children.Add(new TextBlock{Text=note.Findings.Length+" 项待处理",FontWeight=FontWeights.SemiBold,
                Foreground=Ink("#172F4D"),FontSize=13,VerticalAlignment=VerticalAlignment.Center});
            stack.Children.Add(header);
            var details=new List<FrameworkElement>();
            var arrows=new List<Path>();
            Action update=()=>{
                for(int i=0;i<details.Count;i++)arrows[i].RenderTransform=new RotateTransform(details[i].Visibility==Visibility.Visible?180:0);
                all.Content=details.All(x=>x.Visibility==Visibility.Visible)?"全部收起":"全部展开";
                all.Visibility=details.Count>0?Visibility.Visible:Visibility.Collapsed;
            };
            all.Click+=(s,e)=>{
                var mode=details.All(x=>x.Visibility==Visibility.Visible)?Visibility.Collapsed:Visibility.Visible;
                foreach(var body in details)body.Visibility=mode;
                update();
            };
            int number=0;
            foreach(var item in note.Findings)
            {
                var block=new StackPanel();
                var grid=new DockPanel{Margin=new Thickness(0,7,2,7)};
                var badge=new Border{Background=Ink("#E8F2FF"),CornerRadius=new CornerRadius(5),MinWidth=20,Height=20,
                    Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Top,Child=new TextBlock{
                    Text=(++number).ToString(),Foreground=Ink("#125CA9"),FontWeight=FontWeights.SemiBold,FontSize=12,
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
                grid.Children.Add(badge);
                var body=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(28,0,5,7)};
                ReviewDetail(body,"影响",item.impact);
                ReviewDetail(body,"建议",item.fix);
                var heading=new StackPanel();
                heading.Children.Add(new TextBlock{Text=item.title,Foreground=Ink("#162F4D"),TextWrapping=TextWrapping.Wrap,
                    FontWeight=FontWeights.SemiBold,LineHeight=20,FontSize=13});
                if(!String.IsNullOrEmpty(item.location))heading.Children.Add(new TextBlock{
                    Text=item.location,ToolTip=item.location,Foreground=Ink("#586F8B"),Margin=new Thickness(0,2,0,0),
                    FontFamily=new FontFamily("Consolas, Microsoft YaHei UI"),FontSize=12,TextWrapping=TextWrapping.Wrap});
                if(body.Children.Count!=0)
                {
                    var arrow=new Path{Data=UI<Path>("NoticeChevron").Data,Stroke=Ink("#54677E"),StrokeThickness=1.4,Width=10,Height=6,
                        Margin=new Thickness(8,7,0,0),VerticalAlignment=VerticalAlignment.Top,StrokeLineJoin=PenLineJoin.Round,
                        RenderTransformOrigin=new Point(.5,.5)};
                    DockPanel.SetDock(arrow,Dock.Right);grid.Children.Add(arrow);arrows.Add(arrow);
                    details.Add(body);
                    var template=new ControlTemplate(typeof(Button));
                    var outer=new FrameworkElementFactory(typeof(Border));
                    outer.SetValue(Border.BackgroundProperty,Brushes.Transparent);
                    outer.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
                    template.VisualTree=outer;
                    var button=new Button{Content=grid,Template=template,Cursor=Cursors.Hand,Padding=new Thickness(0),Margin=new Thickness(0),
                        HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
                    System.Windows.Automation.AutomationProperties.SetName(button,number+". "+item.title);
                    button.Click+=(s,e)=>{
                        body.Visibility=body.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
                        update();
                    };
                    button.MouseEnter+=(s,e)=>grid.Background=Ink("#F5F9FF");
                    button.MouseLeave+=(s,e)=>grid.Background=null;
                    block.Children.Add(button);
                }
                else block.Children.Add(grid);
                grid.Children.Add(heading);
                block.Children.Add(body);
                stack.Children.Add(new Border{BorderBrush=Ink("#DFE7F1"),BorderThickness=new Thickness(0,1,0,0),Child=block});
            }
            update();
            return scroll;
        }
        static void ReviewDetail(StackPanel pane,string label,string text)
        {
            if(String.IsNullOrWhiteSpace(text))return;
            var row=new DockPanel{Margin=new Thickness(0,2,0,3)};
            row.Children.Add(new TextBlock{Text=label,FontSize=12,Foreground=Ink("#556E89"),LineHeight=19,Margin=new Thickness(0,0,8,0)});
            row.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=12.5,LineHeight=19,Foreground=Ink("#223F5D")});
            pane.Children.Add(row);
        }
    }
}
