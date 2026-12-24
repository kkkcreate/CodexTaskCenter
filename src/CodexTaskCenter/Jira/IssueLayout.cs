using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        bool focusIssue;
        string activity="注释";
        GridLength chatSize=new GridLength(45,GridUnitType.Star);
        readonly string[] activityIds={"AllActivity","Notes","WorkLogs","Changes"};
        void SetupIssueLayout()
        {
            Btn("FocusIssue").Click+=(s,e)=>{
                focusIssue=!focusIssue;
                Layout(true);
            };
            Btn("BottomComment").Click+=(s,e)=>{
                Btn("Comment").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            };
            foreach(string name in activityIds)Btn(name).Click+=(s,e)=>{
                activity=Btn(name).Content.ToString();
                ShowActivity();
            };
            Root.SizeChanged+=(s,e)=>{
                if(e.WidthChanged)FitColumns(e.NewSize.Width);
                UI<ScrollViewer>("FilterScroll").MaxHeight=Math.Max(160,e.NewSize.Height-280);
            };
            UI<Border>("Sidebar").SizeChanged+=(s,e)=>{if(e.WidthChanged)FitColumns(Root.ActualWidth);};
            foreach(var id in new[]{"SideDivider","Divider"})
            {
                var grip=UI<GridSplitter>(id);
                ChatView resized=null;
                var held=new System.Collections.Generic.List<RichTextBox>();
                grip.DragStarted+=(s,e)=>{
                    resized=current;
                    if(resized!=null)resized.StartSplit();
                    var viewport=UI<ScrollViewer>("DetailScroll");
                    foreach(var box in new[]{Body,UI<RichTextBox>("ActivityText")})
                    {
                        if(box.ActualWidth<=0 || !Double.IsNaN(box.Width) || !viewport.IsAncestorOf(box))continue;
                        double top=box.TranslatePoint(new Point(),viewport).Y;
                        if(top+box.ActualHeight>=-80 && top<=viewport.ActualHeight+80)continue;
                        box.Width=box.ActualWidth;held.Add(box);
                    }
                };
                grip.DragCompleted+=(s,e)=>{
                    foreach(var box in held)box.ClearValue(FrameworkElement.WidthProperty);
                    held.Clear();
                    if(resized!=null)resized.EndSplit();
                    resized=null;
                };
            }
            UI<GridSplitter>("SideDivider").MouseDoubleClick+=(s,e)=>{UI<ColumnDefinition>("SideWidth").Width=new GridLength(228);e.Handled=true;};
            UI<GridSplitter>("Divider").MouseDoubleClick+=(s,e)=>{
                UI<ColumnDefinition>("DetailColumn").Width=new GridLength(55,GridUnitType.Star);
                UI<ColumnDefinition>("ChatColumn").Width=new GridLength(45,GridUnitType.Star);
                e.Handled=true;
            };
            UI<Grid>("IssueInfo").SizeChanged+=(s,e)=>{if(e.WidthChanged)ArrangeInfo(e.NewSize.Width);};
        }
        void FitColumns(double width)
        {
            var left=UI<ColumnDefinition>("DetailColumn");
            var sidebar=UI<ColumnDefinition>("SideWidth");
            var main=UI<Grid>("Actions").ColumnDefinitions[2];
            double divider=UI<GridSplitter>("SideDivider").Width;
            sidebar.MaxWidth=Math.Max(sidebar.MinWidth,width-divider-main.MinWidth);
            double available=width-sidebar.ActualWidth-divider-UI<GridSplitter>("Divider").Width;
            bool split=UI<ContentControl>("ChatHost").Visibility==Visibility.Visible && left.MinWidth>0 && available>0;
            left.MaxWidth=split?Math.Max(222,available-326):Double.PositiveInfinity;
            UI<ColumnDefinition>("ChatColumn").MaxWidth=split?Math.Max(326,available-222):Double.PositiveInfinity;
        }
        void ArrangeInfo(double width)
        {
            bool side=width>=710;
            bool split=width-(side?225:0)>=405;
            var aside=UI<StackPanel>("Aside");
            if((bool?)aside.Tag==side && UI<ColumnDefinition>("StateWidth").Width.Value==(split?168:0))return;
            Grid.SetRow(aside,side?0:1);Grid.SetColumn(aside,side?1:0);
            UI<ColumnDefinition>("PersonWidth").Width=new GridLength(side?225:0);
            var state=UI<StackPanel>("StateValues");
            Grid.SetRow(state,split?0:1);Grid.SetColumn(state,split?1:0);
            UI<ColumnDefinition>("StateWidth").Width=new GridLength(split?168:0);
            if((bool?)aside.Tag!=side)
            {
                aside.Tag=side;
                UI<Expander>("DateDetail").IsExpanded=side;
            }
        }
        void Field(StackPanel target,string label,string value,double width,string color="#172F51",string[] labels=null,JiraPerson person=null)
        {
            var row=new DockPanel{Margin=new Thickness(0,3,6,3)};
            var name=new TextBlock{Text=label,Foreground=Ink("#627794"),Width=width,FontSize=12,VerticalAlignment=VerticalAlignment.Top};
            DockPanel.SetDock(name,Dock.Left);row.Children.Add(name);
            object content=String.IsNullOrEmpty(value)?"无":value;
            string template=null;
            if(label=="优先级"){template="PriorityTemplate";content=new Choice{Name=value};}
            else if(label=="状态")template="StatusTemplate";
            else if(labels!=null){template="LabelsTemplate";content=labels;}
            var item=new ContentControl{Content=content,Focusable=false,Foreground=Ink(color),FontSize=13,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Top};
            if(person!=null)item.ToolTip=person.Card;
            if(template!=null)item.ContentTemplate=(DataTemplate)Root.FindResource(template);
            if(label=="状态" || label=="优先级" || label=="是否为产品功能" || label=="发布内容清单")
            {
                var button=new Button{Tag=label,Content=item,ToolTip="修改"+label,HorizontalContentAlignment=HorizontalAlignment.Left,
                    Padding=new Thickness(2,1,4,1),Margin=new Thickness(0),Background=Brushes.Transparent};
                button.Click+=async(s,e)=>await PickField(label,button);
                row.Children.Add(button);
            }
            else row.Children.Add(item);
            target.Children.Add(row);
        }
        void ShowFacts(Ticket t)
        {
            var values=UI<StackPanel>("KeyValues");values.Children.Clear();
            var status=UI<StackPanel>("StateValues");status.Children.Clear();
            var people=UI<StackPanel>("PersonRows");people.Children.Clear();
            var dates=UI<StackPanel>("DateRows");dates.Children.Clear();
            Field(values,"类型",t.Type,98);
            Field(values,"优先级",t.Priority,98);
            Field(values,"模块",t.Components,98);
            Field(values,"标签",t.Labels,98,labels:t.LabelNames);
            Field(values,"是否为产品功能",t.Product,98);
            Field(values,"发布内容清单",t.Release,98);
            if(t.Config!="未返回")Field(values,"配置更新说明",t.Config,98);
            Field(status,"状态",t.Status,66);
            Field(status,"解决结果",t.Resolution==""?"未解决":t.Resolution,66);
            Label("AssigneeName").Text=t.Assignee==""?"未分配":t.Assignee;
            Btn("CurrentAssignee").ToolTip=t.Assigned==null?(object)"点击修改经办人":t.Assigned.Card;
            Field(people,"报告人",t.Reporter,68,"#1157AC",person:t.Reported);
            Field(dates,"创建日期",t.Created,68);
            Field(dates,"更新日期",t.Updated,68);
            if(t.Due!="")Field(dates,"到期日期",t.Due,68);
            string trail=String.Join("    /    ",new[]{t.ProjectName,t.Parent,t.Key}.Where(x=>!String.IsNullOrWhiteSpace(x)));
            Label("Trail").Text=trail;Label("Trail").ToolTip=trail;
            Label("Title").Text=t.Summary;
            Label("Meta").Text=t.Key+"   ·   "+t.Status+"   ·   经办人 ";
            var assignee=new System.Windows.Documents.Run(t.Assignee==""?"未分配":t.Assignee);
            if(t.Assigned!=null)t.Assigned.Attach(assignee);
            Label("Meta").Inlines.Add(assignee);
            ShowFiles(t);
            UI<Expander>("Attachments").IsExpanded=t.Attachments!="";
            UI<Expander>("Description").Header="描述";
            JiraRich.Display(Body,t,client);
            ShowActivity();
        }
        void ShowActivity()
        {
            if(selected==null || !details.ContainsKey(selected.Key))return;
            foreach(string id in activityIds)Btn(id).Tag=Btn(id).Content.ToString()==activity?"Active":null;
            JiraRich.Activity(UI<RichTextBox>("ActivityText"),details[selected.Key],client,activity);
        }
        void Layout(bool detail)
        {
            var left=UI<ColumnDefinition>("DetailColumn");
            var right=UI<ColumnDefinition>("ChatColumn");
            if(left.Width.Value>0 && right.Width.Value>0)
            {
                savedSplit=left.Width;
                chatSize=right.Width;
            }
            bool single=detail && selected!=null && focusIssue;
            left.MinWidth=detail?222:0;right.MinWidth=single?0:326;
            left.Width=detail?savedSplit:new GridLength(0);
            right.Width=single?new GridLength(0):chatSize;
            Show("ChatHost",!single);Show("Detail",detail);Show("Divider",detail && !single);
            FitColumns(Root.ActualWidth);
            Show("FocusIssue",selected!=null);
            Btn("FocusIssue").Content=single?"显示对话":"专注工单";
        }
    }
}
