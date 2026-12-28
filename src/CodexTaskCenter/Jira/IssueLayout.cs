using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        string activity="注释";
        double sessionMinWidth;
        bool RailOnly {get{return UI<DockPanel>("SessionPane").Visibility==Visibility.Collapsed;}}
        GridLength chatSize=new GridLength(45,GridUnitType.Star);
        readonly string[] activityIds={"AllActivity","Notes","WorkLogs","Changes"};
        void SetupIssueLayout()
        {
            sessionMinWidth=UI<ColumnDefinition>("SideWidth").MinWidth;
            Btn("ExpandChat").Click+=(s,e)=>Layout(true);
            Btn("PreviousIssue").Click+=(s,e)=>BackIssue();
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
            UI<GridSplitter>("SideDivider").MouseDoubleClick+=(s,e)=>{UI<ColumnDefinition>("SideWidth").Width=new GridLength(296);e.Handled=true;};
            UI<GridSplitter>("Divider").MouseDoubleClick+=(s,e)=>{
                UI<ColumnDefinition>("DetailColumn").Width=new GridLength(55,GridUnitType.Star);
                UI<ColumnDefinition>("ChatColumn").Width=new GridLength(45,GridUnitType.Star);
                e.Handled=true;
            };
            UI<Grid>("IssueInfo").SizeChanged+=(s,e)=>{if(e.WidthChanged)ArrangeInfo(e.NewSize.Width);};
        }
        void LayoutSessions(string active)
        {
            bool table=active=="TableView";
            bool compact=active!="Chats" && active!="Mine" && active!="Local";
            var tools=UI<DockPanel>("JiraTools");
            var host=UI<Grid>(table?"TableAccount":"SessionAccount");
            if(tools.Parent!=host)
            {
                ((Grid)tools.Parent).Children.Remove(tools);
                host.Children.Add(tools);
            }
            Show("SessionAccount",!compact && module=="Mine");
            if(compact==RailOnly)return;
            Show("SessionPane",!compact);
            Show("SideDivider",!compact);
            FitColumns(Root.ActualWidth);
        }
        void FitColumns(double width)
        {
            var left=UI<ColumnDefinition>("DetailColumn");
            var sidebar=UI<ColumnDefinition>("SideWidth");
            var main=UI<Grid>("Actions").ColumnDefinitions[2];
            bool compact=RailOnly;
            main.MinWidth=compact?0:606;
            double divider=compact?0:UI<GridSplitter>("SideDivider").Width;
            // 只约束实际宽度，保留分隔条最后写入的 Width，恢复时仍受窗口宽度限制。
            sidebar.MinWidth=compact?UI<Border>("MainRail").Width:sessionMinWidth;
            sidebar.MaxWidth=compact?sidebar.MinWidth:Math.Max(sidebar.MinWidth,width-divider-main.MinWidth);
            double available=width-sidebar.ActualWidth-divider-UI<GridSplitter>("Divider").Width;
            UI<ComboBox>("FilterList").Width=Math.Min(224,Math.Max(134,available-470));
            bool split=UI<ContentControl>("ChatHost").Visibility==Visibility.Visible && left.MinWidth>0 && available>0;
            left.MaxWidth=split?Math.Max(222,available-326):Double.PositiveInfinity;
            UI<ColumnDefinition>("ChatColumn").MaxWidth=split?Math.Max(326,available-222):Double.PositiveInfinity;
        }
        double statusWidth=182;
        void ArrangeInfo(double width)
        {
            // 窄栏把人员和日期移到详情前，保留用户手动选择的展开状态。
            bool side=width>=730;
            bool parallel=!side && width>=490;
            double labelWidth=side?68:98;
            UI<TextBlock>("AssigneeCaption").Width=labelWidth;
            foreach(DockPanel row in UI<StackPanel>("PersonRows").Children)((TextBlock)row.Children[0]).Width=labelWidth;
            foreach(DockPanel row in UI<StackPanel>("DateRows").Children)((TextBlock)row.Children[0]).Width=side || parallel?68:98;
            var aside=UI<Grid>("Aside");
            Grid.SetRow(UI<StackPanel>("IssueSections"),side?0:1);
            Grid.SetColumn(aside,side?1:0);
            UI<ColumnDefinition>("PersonWidth").Width=new GridLength(side?246:0);
            var dates=UI<Expander>("DateDetail");
            Grid.SetRow(dates,parallel?0:1);Grid.SetColumn(dates,parallel?1:0);
            UI<ColumnDefinition>("DatesWidth").Width=parallel?new GridLength(1,GridUnitType.Star):new GridLength(0);
            double column=parallel?Math.Max(statusWidth,width/2-23):statusWidth;
            bool split=width-(side?246:0)>=column+255;
            var state=UI<StackPanel>("StateValues");
            Grid.SetRow(state,split?0:1);Grid.SetColumn(state,split?1:0);
            UI<ColumnDefinition>("StateWidth").Width=new GridLength(split?column:0);
            foreach(DockPanel row in state.Children)((TextBlock)row.Children[0]).Width=split?68:98;
        }
        void Field(StackPanel target,string label,string value,double width,string color="#172F51",string[] labels=null,JiraPerson person=null)
        {
            var row=new DockPanel{MinHeight=24,Margin=new Thickness(0,1,6,1)};
            var name=new TextBlock{Text=label,Foreground=Ink("#627794"),Width=width,FontSize=12,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(name,Dock.Left);row.Children.Add(name);
            object content=String.IsNullOrEmpty(value)?"无":value;
            string template=null;
            if(label=="优先级"){template="PriorityTemplate";content=new Choice{Name=value};}
            else if(label=="状态")template="StatusTemplate";
            else if(labels!=null){template="LabelsTemplate";content=labels;}
            var item=new ContentControl{Content=content,Focusable=false,Foreground=Ink(color),FontSize=13,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Center};
            if(label=="报告人")
            {
                var icon=ActionIcons.Icon(ActionIcons.Person,Ink("#5279A7"));
                icon.Margin=new Thickness(0,0,5,0);
                DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);
                var reporter=new TextBlock{Text=(string)content,TextTrimming=TextTrimming.CharacterEllipsis,
                    HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
                if(person!=null && !String.IsNullOrWhiteSpace(value))PersonCard.Set(reporter,person);
                item.HorizontalAlignment=HorizontalAlignment.Left;
                item.Content=reporter;
            }
            else if(template==null)item.Content=new TextBlock{Text=(string)content,TextWrapping=TextWrapping.Wrap};
            if(template!=null)item.ContentTemplate=(DataTemplate)Root.FindResource(template);
            if(label=="状态" || label=="优先级" || label=="是否为产品功能" || label=="发布内容清单")
            {
                var button=new Button{Tag=label,Content=item,HorizontalContentAlignment=HorizontalAlignment.Left,
                    Padding=new Thickness(0,1,2,1),Margin=new Thickness(0),Background=Brushes.Transparent};
                if(label=="状态")
                {
                    button.HorizontalAlignment=HorizontalAlignment.Left;
                    button.Padding=new Thickness(4,2,4,2);
                    button.Margin=new Thickness(-4,0,0,0);
                }
                button.Click+=async(s,e)=>await PickField(label,button);
                row.Children.Add(button);
            }
            else row.Children.Add(item);
            target.Children.Add(row);
        }
        void ShowFacts(Ticket t,bool initial=true,bool refreshBody=true)
        {
            var values=UI<StackPanel>("KeyValues");values.Children.Clear();
            var status=UI<StackPanel>("StateValues");status.Children.Clear();
            var people=UI<StackPanel>("PersonRows");people.Children.Clear();
            var dates=UI<StackPanel>("DateRows");dates.Children.Clear();
            foreach(var field in t.DetailFields??IssueDetailField.Fallback(t))
                Field(field.Right?status:values,field.Label,field.Value(t),field.Right?68:98,
                    labels:field.Id=="labels"?t.LabelNames:null);
            var badge=new TextBlock{Text=t.Status,FontFamily=Root.FontFamily,FontSize=11,FontWeight=FontWeights.Bold};
            badge.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
            statusWidth=Math.Max(182,Math.Min(260,Math.Ceiling(badge.DesiredSize.Width)+100));
            Label("AssigneeName").Text=t.Assignee==""?"未分配":t.Assignee;
            PersonCard.Set(Label("AssigneeName"),String.IsNullOrWhiteSpace(t.Assignee)?null:t.Assigned);
            Field(people,"报告人",t.Reporter,68,"#1157AC",person:t.Reported);
            Field(dates,"创建日期",t.Created,68);
            Field(dates,"更新日期",t.Updated,68);
            if(t.Due!="")Field(dates,"到期日期",t.Due,68);
            ArrangeInfo(UI<Grid>("IssueInfo").ActualWidth);
            DrawRelations(t);
            Label("Title").Text=t.Summary;
            Label("Meta").Text=t.Key+"   ·   "+t.Status+"   ·   经办人 ";
            var assignee=new System.Windows.Documents.Run(t.Assignee==""?"未分配":t.Assignee);
            if(t.Assigned!=null)t.Assigned.Attach(assignee);
            Label("Meta").Inlines.Add(assignee);
            if(initial)
            {
                ShowFiles(t);
                UI<Expander>("Attachments").IsExpanded=t.Attachments!="";
                UI<Expander>("Description").Header="描述";
            }
            if(refreshBody)JiraRich.Display(Body,t,client);
            ShowActivity();
        }
        void ShowActivity()
        {
            if(selected==null || !details.ContainsKey(selected.Key))return;
            foreach(string id in activityIds)Btn(id).Tag=Btn(id).Content.ToString()==activity?"Active":null;
            JiraRich.Activity(UI<RichTextBox>("ActivityText"),details[selected.Key],client,activity);
        }
        void Layout(bool detail,bool collapsed=false)
        {
            var left=UI<ColumnDefinition>("DetailColumn");
            var right=UI<ColumnDefinition>("ChatColumn");
            if(left.Width.Value>0 && right.Width.Value>0)
            {
                savedSplit=left.Width;
                chatSize=right.Width;
            }
            left.MinWidth=detail?222:0;right.MinWidth=collapsed?0:326;
            left.Width=detail?savedSplit:new GridLength(0);
            right.Width=collapsed?new GridLength(0):chatSize;
            Show("ExpandChat",collapsed);
            Show("ChatHost",!collapsed);Show("Detail",detail);Show("Divider",detail && !collapsed);
            FitColumns(Root.ActualWidth);
        }
    }
}
