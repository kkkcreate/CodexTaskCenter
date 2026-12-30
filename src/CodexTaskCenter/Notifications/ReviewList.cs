using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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
            var header=new DockPanel{Margin=new Thickness(0,0,0,5)};
            var all=new Button{Style=(Style)Root.FindResource("NoticeLink"),FontSize=12,Margin=new Thickness(4,0,0,0),Padding=new Thickness(2,4,2,4)};
            DockPanel.SetDock(all,Dock.Right);
            header.Children.Add(all);
            var checks=new List<CheckBox>();
            var selectAll=new CheckBox{Content="全选",Margin=new Thickness(0,0,9,0),VerticalAlignment=VerticalAlignment.Center,
                Style=(Style)Root.FindResource(typeof(CheckBox)),FontSize=12,Cursor=Cursors.Hand};
            header.Children.Add(selectAll);
            var counter=new TextBlock{Foreground=Ink("#526782"),FontSize=12,VerticalAlignment=VerticalAlignment.Center};
            header.Children.Add(counter);
            Action sync=()=>{
                int total=note.SelectedFindings.Count;
                bool editable=!note.Retired && !note.Sent && !note.Sending;
                selectAll.IsEnabled=editable;
                selectAll.IsChecked=total==0?(bool?)false:total==checks.Count?true:(bool?)null;
                counter.Text="已选 "+total+" / "+checks.Count;
                for(int i=0;i<checks.Count;i++)
                {
                    checks[i].IsChecked=note.SelectedFindings.Contains(i);
                    checks[i].IsEnabled=editable;
                }
            };
            Action changed=()=>{
                if(note.ReplyHint==EmptyReplyHint)note.ReplyHint=null;
                sync();UpdateReplyActions(note);
            };
            selectAll.Click+=(s,e)=>{
                note.SelectedFindings.Clear();
                if(selectAll.IsChecked==true)note.SelectedFindings.UnionWith(Enumerable.Range(0,checks.Count));
                changed();
            };
            scroll.Loaded+=(s,e)=>{note.ReplyChanged-=sync;note.ReplyChanged+=sync;sync();};
            scroll.Unloaded+=(s,e)=>note.ReplyChanged-=sync;
            stack.Children.Add(header);
            var details=new List<FrameworkElement>();
            var arrows=new List<Path>();
            var badges=new List<Border>();
            Action update=()=>{
                for(int i=0;i<details.Count;i++)
                {
                    bool visible=details[i].Visibility==Visibility.Visible;
                    arrows[i].RenderTransform=new RotateTransform(visible?180:0);
                    badges[i].Background=Ink(visible?"#E5F0FF":"#F0F4F8");
                    ((TextBlock)badges[i].Child).Foreground=Ink(visible?"#1067C5":"#556B84");
                }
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
                var row=new DockPanel();
                int index=number;
                var pick=new CheckBox{Style=(Style)Root.FindResource("PickCheck"),VerticalAlignment=VerticalAlignment.Top,
                    Height=21,Margin=new Thickness(0,10,8,0),Cursor=Cursors.Hand};
                System.Windows.Automation.AutomationProperties.SetName(pick,"选择第 "+(index+1)+" 项 "+item.title);
                pick.Click+=(s,e)=>{
                    if(pick.IsChecked==true)note.SelectedFindings.Add(index);else note.SelectedFindings.Remove(index);
                    changed();
                };
                checks.Add(pick);row.Children.Add(pick);block.Children.Add(row);
                var grid=new DockPanel{Margin=new Thickness(0,10,3,10)};
                var badge=new Border{Background=Ink("#E8F2FF"),CornerRadius=new CornerRadius(5),MinWidth=21,Height=21,
                    Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Top,Child=new TextBlock{
                    Text=(++number).ToString(),Foreground=Ink("#125CA9"),FontWeight=FontWeights.SemiBold,FontSize=12,
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
                grid.Children.Add(badge);
                var body=new StackPanel{Visibility=number==1?Visibility.Visible:Visibility.Collapsed};
                Action layout=()=>body.Margin=new Thickness(scroll.ActualWidth>=480?53:0,0,4,9);
                layout();scroll.SizeChanged+=(o,e)=>layout();
                ReviewDetail(body,true,item.impact);
                ReviewDetail(body,false,item.fix);
                var files=Regex.Split(item.location??"",@"[,，;；、\r\n]+").Select(x=>x.Trim()).Where(x=>x!="").Distinct().ToArray();
                if(files.Length!=0)
                {
                    var paths=new WrapPanel();
                    foreach(var file in files)
                    {
                        string name=file.Substring(Math.Max(file.LastIndexOf('/'),file.LastIndexOf('\\'))+1);
                        var path=new TextBlock{Text=name,ToolTip=file,Foreground=Ink("#315578"),TextWrapping=TextWrapping.Wrap,
                            FontFamily=new FontFamily("Consolas, Microsoft YaHei UI"),FontSize=11.5};
                        paths.Children.Add(new Border{Background=Ink("#F4F7FA"),CornerRadius=new CornerRadius(4),
                            Margin=new Thickness(0,2,6,3),Padding=new Thickness(6,3,6,3),Child=path});
                    }
                    body.Children.Add(paths);
                }
                var heading=new StackPanel();
                heading.Children.Add(new TextBlock{Text=item.title,Foreground=Ink("#162F4D"),TextWrapping=TextWrapping.Wrap,
                    FontWeight=FontWeights.SemiBold,LineHeight=20,FontSize=13});
                if(body.Children.Count!=0)
                {
                    var arrow=new Path{Data=UI<Path>("NoticeChevron").Data,Stroke=Ink("#54677E"),StrokeThickness=1.4,Width=10,Height=6,
                        Margin=new Thickness(8,7,0,0),VerticalAlignment=VerticalAlignment.Top,StrokeLineJoin=PenLineJoin.Round,
                        RenderTransformOrigin=new Point(.5,.5)};
                    DockPanel.SetDock(arrow,Dock.Right);grid.Children.Add(arrow);arrows.Add(arrow);
                    badges.Add(badge);details.Add(body);
                    if(files.Length!=0)
                    {
                        int count=files.Select(x=>Regex.Replace(x,@":\d+.*$","")).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                        var quantity=new TextBlock{Text=count+" 个文件",ToolTip=item.location,Foreground=Ink("#60758F"),
                            FontSize=12,LineHeight=20,Margin=new Thickness(8,0,2,0),VerticalAlignment=VerticalAlignment.Top};
                        DockPanel.SetDock(quantity,Dock.Right);
                        grid.Children.Add(quantity);
                    }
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
                    row.Children.Add(button);
                }
                else row.Children.Add(grid);
                grid.Children.Add(heading);
                block.Children.Add(body);
                stack.Children.Add(new Border{BorderBrush=Ink("#DFE7F1"),BorderThickness=new Thickness(0,1,0,0),Child=block});
            }
            AppendReviewContext(stack,note);
            sync();update();
            return scroll;
        }

        // 保留原记录里的检查范围和交付信息，不重复输出已分组的问题正文。
        static void AppendReviewContext(StackPanel stack,TaskNotice note)
        {
            string raw=TaskNotice.Clean(note.Reason);
            string branch=TaskNotice.Clean(note.DeliveryTarget),revision="",push="",checks="";
            var tail=Regex.Match(raw,@"(?m)^(?:目标分支[ \t　]+|本地提交[ \t　]+|本次尚未推送。|已确认远程包含提交，|尚未确认远程包含本次提交，)");
            if(tail.Success)
            {
                foreach(string line in raw.Substring(tail.Index).Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries))
                {
                    if(line.StartsWith("目标分支",StringComparison.Ordinal))branch=line.Substring(4).Trim();
                    else if(line.StartsWith("本地提交",StringComparison.Ordinal))revision=line.Substring(4).Trim();
                    else if(line=="本次尚未推送。" || line.StartsWith("已确认远程包含提交，",StringComparison.Ordinal) ||
                        line.StartsWith("尚未确认远程包含本次提交，",StringComparison.Ordinal))push=line.TrimEnd('。');
                }
                raw=raw.Substring(0,tail.Index);
            }
            var info=Regex.Match(raw,@"(?m)^检查说明[　:： \t]+");
            if(info.Success)checks=raw.Substring(info.Index+info.Length).Trim();
            var rows=new StackPanel();
            Action<string,string> add=(name,value)=>{
                if(String.IsNullOrWhiteSpace(value))return;
                var row=new DockPanel{Margin=new Thickness(0,1,0,1)};
                row.Children.Add(new TextBlock{Text=name,FontSize=12,LineHeight=19,Foreground=Ink("#596F89"),Margin=new Thickness(0,0,10,0)});
                row.Children.Add(new TextBlock{Text=value,ToolTip=value,TextWrapping=TextWrapping.Wrap,FontSize=12,LineHeight=19,Foreground=Ink("#243E5A")});
                rows.Children.Add(row);
            };
            add("目标分支",branch);add("本地提交",revision);add("推送状态",push);add("检查说明",checks);
            if(rows.Children.Count!=0)stack.Children.Add(new Border{Background=Ink("#F5F8FC"),Child=rows,
                Padding=new Thickness(11,7,11,7),Margin=new Thickness(0,4,3,5),CornerRadius=new CornerRadius(7)});
        }
        static void ReviewDetail(StackPanel pane,bool risk,string text)
        {
            if(String.IsNullOrWhiteSpace(text))return;
            var color=Ink(risk?"#AD490B":"#0964BB");
            var title=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,4)};
            title.Children.Add(new Path{Width=15,Height=15,Stretch=Stretch.Uniform,Stroke=color,StrokeThickness=1.35,
                VerticalAlignment=VerticalAlignment.Center,StrokeLineJoin=PenLineJoin.Round,StrokeEndLineCap=PenLineCap.Round,
                StrokeStartLineCap=PenLineCap.Round,Margin=new Thickness(0,0,6,0),Data=Geometry.Parse(risk?
                "M8,1 L15,14 H1 Z M8,5.8 V9 M8,11.5 V11.7":"M8,1 A7,7 0 1 0 8,15 A7,7 0 1 0 8,1 M4.7,8 L7,10.3 L11.3,5.8")});
            title.Children.Add(new TextBlock{Text=risk?"可能的影响":"修复建议",FontSize=12.5,FontWeight=FontWeights.SemiBold,
                Foreground=color,VerticalAlignment=VerticalAlignment.Center});
            var section=new StackPanel();
            section.Children.Add(title);
            section.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=13,LineHeight=20,Foreground=Ink("#243E5A")});
            pane.Children.Add(new Border{CornerRadius=new CornerRadius(8),Background=Ink(risk?"#FFF5EB":"#F0F6FF"),
                Padding=new Thickness(12,9,12,10),Margin=new Thickness(0,0,0,7),Child=section});
        }
    }
}
