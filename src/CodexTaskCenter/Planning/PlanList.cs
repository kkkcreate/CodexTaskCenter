using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        readonly HashSet<string> collapsedPlanGroups=new HashSet<string>();
        IInputElement planDetailReturn;

        StackPanel PlanGroup(StackPanel list,string name,int count)
        {
            var key=planTab+":"+name;
            var rows=new StackPanel();
            var arrow=new Path{Style=(Style)Root.FindResource("DropArrow")};
            var content=new StackPanel{Orientation=Orientation.Horizontal};
            content.Children.Add(arrow);
            var title=PlanText(name,name=="逾期未完成"?"#AD4134":"#182F48",15,true);
            title.Margin=new Thickness(9,0,9,0);
            content.Children.Add(title);
            var total=PlanText(count.ToString(),"#536981",12,true);
            total.HorizontalAlignment=HorizontalAlignment.Center;
            content.Children.Add(new Border{Background=Ink("#EDF2F8"),MinWidth=21,Height=20,Padding=new Thickness(6,0,6,0),
                CornerRadius=new CornerRadius(6),VerticalAlignment=VerticalAlignment.Center,Child=total});
            var toggle=new Button{Content=content,Background=Brushes.Transparent,Height=36,Margin=new Thickness(0,0,14,0),Padding=new Thickness(8,0,2,0)};
            Action update=()=>{
                bool folded=collapsedPlanGroups.Contains(key);
                arrow.RenderTransform=new RotateTransform(folded?0:90);
                rows.Visibility=folded?Visibility.Collapsed:Visibility.Visible;
                AutomationProperties.SetName(toggle,(folded?"展开":"收起")+name+"，"+count+" 项");
            };
            toggle.Click+=(s,e)=>{if(!collapsedPlanGroups.Remove(key))collapsedPlanGroups.Add(key);update();};
            update();
            var header=new DockPanel{Margin=new Thickness(0,list.Children.Count==0?0:16,0,3)};
            header.Children.Add(toggle);
            header.Children.Add(new Border{Background=Ink("#E3EAF1"),Height=1,VerticalAlignment=VerticalAlignment.Center,SnapsToDevicePixels=true});
            list.Children.Add(header);list.Children.Add(rows);
            return rows;
        }

        static Border PlanCheck()
        {
            return new Border{Background=Ink("#129478"),Width=18,Height=18,CornerRadius=new CornerRadius(9),
                Child=ActionIcons.Icon(ActionIcons.Check,Brushes.White),VerticalAlignment=VerticalAlignment.Center};
        }
        static DateTime? PlanStamp(Entry entry)
        {
            if(entry==null || entry.Start<=0)return null;
            long time=entry.Status=="inProgress"?entry.Start:entry.End;
            if(time<=0)return null;
            return DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime;
        }
        void ShowPlanDetail(PlannedTask plan)
        {
            var layer=UI<Grid>("PlanDetailLayer");
            if(layer.Visibility!=Visibility.Visible)planDetailReturn=Keyboard.FocusedElement;
            Label("PlanDetailTitle").Text=plan.Title;
            var fields=UI<StackPanel>("PlanDetailFields");
            fields.Children.Clear();
            Action<string,string> add=(key,value)=>{
                if(String.IsNullOrWhiteSpace(value))return;
                var row=new DockPanel{Margin=new Thickness(0,12,0,0)};
                var label=PlanText(key,"#5C7088",13);
                label.Width=104;label.VerticalAlignment=VerticalAlignment.Top;
                row.Children.Add(label);
                bool done=key=="状态";
                if(done)
                {
                    var check=PlanCheck();
                    check.Margin=new Thickness(0,0,6,0);row.Children.Add(check);
                }
                var text=PlanText(value,done?"#08785F":"#263F5C",13);
                text.TextWrapping=TextWrapping.Wrap;text.TextTrimming=TextTrimming.None;
                row.Children.Add(text);fields.Children.Add(row);
            };
            add("工单",plan.Key);
            if(plan.Key!=null)add("项目",ProfileName(plan.Scope));
            add("状态","已完成");
            if(plan.JiraStatus!="已完成")add("Jira 状态",plan.JiraStatus);
            add("计划日期",plan.Date.ToString("yyyy-MM-dd"));
            var stamp=PlanStamp(PlanEntry(plan));
            if(stamp.HasValue)add("结束时间",stamp.Value.ToString("yyyy-MM-dd HH:mm"));
            add("目标与验收标准",plan.Goal);
            Show("PlanDetailLayer",true);
            UI<ScrollViewer>("PlanDetailScroll").ScrollToTop();
            Btn("PlanDetailClose").Focus();
        }
        void ClosePlanDetail()
        {
            Show("PlanDetailLayer",false);
            if(planDetailReturn!=null)planDetailReturn.Focus();
            planDetailReturn=null;
        }

        void PlanHeadline(TextBlock title,PlannedTask plan,bool done)
        {
            title.Text=plan.Title;
            if(done){title.Foreground=Ink("#4D627B");title.FontWeight=FontWeights.Normal;return;}
            if((planTab!="PlanDay" && planTab!="PlanWeek") || String.IsNullOrEmpty(plan.Title) ||
                !prefs.Archives.Values.Any(a=>plan.Key!=null?a.Matches(plan.Scope,plan.Key):a.Plan==plan.Id))return;
            var archive=new Button{Width=22,Height=22,Padding=new Thickness(3),Margin=new Thickness(5,0,0,0),
                ToolTip="已归档 · 查看归档对话",Background=Brushes.Transparent,
                Content=new Path{Data=(Geometry)Root.FindResource("ArchiveGlyph"),Width=14,Height=14,Stretch=Stretch.Uniform,
                    Stroke=Ink("#5C7590"),StrokeThickness=1.6,StrokeLineJoin=PenLineJoin.Round}};
            AutomationProperties.SetName(archive,"查看已归档对话");
            archive.Click+=(s,e)=>{
                e.Handled=true;
                if(!closed && (!Busy || Listing))OpenArchives(plan.Scope,plan.Key,plan.Key==null?plan:null);
            };
            // 标题换行时把末尾文字与图标一起换行，保留归档按钮的独立点击范围。
            var starts=StringInfo.ParseCombiningCharacters(plan.Title);
            int cut=starts[Math.Max(0,starts.Length-2)];
            title.Text=plan.Title.Substring(0,cut);
            var tail=new StackPanel{Orientation=Orientation.Horizontal};
            tail.Children.Add(PlanText(plan.Title.Substring(cut),"#182F48",14,true));
            tail.Children.Add(archive);
            title.Inlines.Add(new InlineUIContainer(tail){BaselineAlignment=BaselineAlignment.Center});
        }

        static DockPanel PlanStatus(string state)
        {
            string ink="#9C580B",dot="#E59A32";
            switch(state)
            {
                case "待验证":ink="#6542B5";dot="#8D69D8";break;
                case "待办":ink="#526B87";dot="#879DB6";break;
                case "执行中":ink="#00765E";dot="#14A487";break;
                case "待部署":ink="#0965BB";dot="#368AD9";break;
                case "待处理":ink="#AD4134";dot="#DE675B";break;
            }
            var panel=new DockPanel{VerticalAlignment=VerticalAlignment.Center,ToolTip=state};
            panel.Children.Add(new Ellipse{Width=7,Height=7,Fill=Ink(dot),Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center});
            panel.Children.Add(PlanText(state,ink,13));
            return panel;
        }

        static WrapPanel PlanMetadata(WrapPanel meta,PlannedTask plan,Entry entry,string state)
        {
            if(plan.AssignmentLabel!=null)meta.Children.Add(PlanText(plan.AssignmentLabel+"  ","#395C88",12,true));
            var extra=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
            if(plan.Date!=DateTime.Today)
            {
                var date=PlanText(plan.Date.ToString("M/d ddd",CultureInfo.GetCultureInfo("zh-CN")),
                    plan.Date<DateTime.Today && state!="已完成"?"#B44230":"#5C7088",12);
                date.Margin=new Thickness(0,0,10,0);
                extra.Children.Add(date);
            }
            if(!String.IsNullOrWhiteSpace(plan.JiraStatus) && plan.JiraStatus!=state && plan.JiraStatus!="待办" && plan.Phase!=JiraStage.Verify)
                extra.Children.Add(PlanText("Jira "+plan.JiraStatus,"#5C7088",12));
            var stamp=PlanStamp(entry);
            if(stamp.HasValue)
            {
                string time=stamp.Value.ToString(stamp.Value.Date==DateTime.Today?"HH:mm":"M/d HH:mm")+(entry.Status=="inProgress"?" 开始":" 结束");
                var clock=new DockPanel{Margin=new Thickness(extra.Children.Count>0?12:0,0,0,0)};
                clock.Children.Add(new Path{Width=13,Height=13,Stroke=Ink("#6D8298"),StrokeThickness=1.3,StrokeLineJoin=PenLineJoin.Round,
                    VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,5,0),
                    Data=Geometry.Parse("M6.5,1 A5.5,5.5 0 1 1 6.5,12 A5.5,5.5 0 1 1 6.5,1 M6.5,3 V6.5 L9,8")});
                clock.Children.Add(PlanText(time,"#5C7088",12));extra.Children.Add(clock);
            }
            if(!String.IsNullOrWhiteSpace(plan.Goal))
            {
                var note=PlanText(plan.Goal.Replace("\r"," ").Replace("\n"," "),"#5C7088",12);
                note.MaxWidth=280;note.Margin=new Thickness(extra.Children.Count==0?0:12,0,0,0);
                extra.Children.Add(note);
            }
            return extra;
        }

        void PlanTools(StackPanel tools,Grid row,PlannedTask plan)
        {
            if(planTab!="PlanDay" && planTab!="PlanWeek")return;
            var edit=PlanIconButton("编辑任务、日期和验收标准",()=>EditPlan(plan));
            edit.Content=ActionIcons.Icon(ActionIcons.Edit,edit.Foreground);
            var remove=PlanIconButton("移出计划",()=>RemovePlan(plan));
            remove.Resources.Add("ActionHover",Ink("#FDECEE"));
            remove.Resources.Add("ActionPressed",Ink("#FADADD"));
            var trash=ActionIcons.Icon(ActionIcons.Delete,remove.Foreground);
            remove.Content=trash;
            remove.MouseEnter+=(s,e)=>trash.Fill=Ink("#B52A36");
            remove.MouseLeave+=(s,e)=>trash.Fill=remove.Foreground;
            ActionIcons.OnHover(edit,row);ActionIcons.OnHover(remove,row);
            tools.Children.Add(edit);tools.Children.Add(remove);
        }

        void PlanRow(StackPanel rows,PlannedTask plan,Entry entry,string state)
        {
            bool done=state=="已完成",pending=state=="待验证",active=state=="执行中";
            var row=(Grid)((DataTemplate)Root.FindResource("PlanListRow")).LoadContent();
            var body=(Button)row.FindName("Open");
            var marker=(ContentControl)row.FindName("Marker");
            var text=(StackPanel)row.FindName("Text");
            var title=(TextBlock)row.FindName("Title");
            var meta=(WrapPanel)row.FindName("Meta");
            var divider=(Border)row.FindName("Divider");
            var actions=(Grid)row.FindName("Actions");
            var tools=(StackPanel)row.FindName("Tools");
            var status=(ContentControl)row.FindName("State");
            divider.Visibility=rows.Children.Count>0?Visibility.Visible:Visibility.Collapsed;
            PlanHeadline(title,plan,done);
            Action open=()=>{
                if(done)ShowPlanDetail(plan);
                else if(!closed && (!Busy || Listing))OpenPlanned(plan,entry);
            };
            body.Click+=(s,e)=>open();
            AutomationProperties.SetName(body,plan.Title+"，"+state);
            if(!String.IsNullOrWhiteSpace(plan.Goal))body.ToolTip=plan.Goal;
            if(plan.Key!=null)
            {
                var project=PlanText(ProfileName(plan.Scope)+"  ·  "+plan.Key,"#5C7088",12);
                project.ToolTip=project.Text;meta.Children.Add(project);
            }
            var extra=PlanMetadata(meta,plan,entry,state);
            var details=new Border{Child=extra,BorderBrush=Ink("#D5DFEA")};
            var phase=done?null:PlanStatus(state);
            var inlineStatus=new Border{BorderBrush=Ink("#D5DFEA"),VerticalAlignment=VerticalAlignment.Center};
            if(meta.Children.Count>0)
            {
                inlineStatus.BorderThickness=new Thickness(0,0,1,0);
                inlineStatus.Margin=new Thickness(0,0,6,0);
            }
            Button go=null;
            if(done)
            {
                // 整行唯一的操作是打开详情，完成图标和行尾空白也命中同一个按钮。
                marker.Content=PlanCheck();marker.IsHitTestVisible=false;
                actions.Visibility=Visibility.Collapsed;
                Grid.SetColumnSpan(body,2);
            }
            else
            {
                var check=PlanButton("",()=>{if(pending)open();else CompletePlan(plan,entry,state);});
                var circle=new Grid{Width=17,Height=17};
                var ring=new Ellipse{Stroke=Ink("#879DB6"),StrokeThickness=1.25};
                var tick=ActionIcons.Icon(ActionIcons.Check,Ink("#0965BB"));
                tick.Visibility=Visibility.Hidden;
                circle.Children.Add(ring);circle.Children.Add(tick);
                check.Content=circle;
                check.MouseEnter+=(s,e)=>{
                    if(!check.IsEnabled)return;
                    ring.Stroke=tick.Fill;
                    if(!pending && !HasIssueReview(plan) && PlanPhase(plan)==JiraStage.Open)tick.Visibility=Visibility.Visible;
                };
                check.MouseLeave+=(s,e)=>{ring.Stroke=Ink("#879DB6");tick.Visibility=Visibility.Hidden;};
                check.Padding=new Thickness(0);check.Margin=new Thickness(0);check.Width=check.Height=30;
                check.ToolTip=pending?"去验证":PlanPhase(plan)!=JiraStage.Open?"查看工单":HasIssueReview(plan)?"打开工单验证":"标记完成";
                AutomationProperties.SetName(check,(string)check.ToolTip);
                check.IsEnabled=!active && (entry==null || entry.Request==null && entry.Status!="inProgress") && state!="待处理";
                marker.Content=check;
                PlanTools(tools,row,plan);
                bool jiraOnly=PlanPhase(plan)!=JiraStage.Open && !active && !HasIssueReview(plan) && (entry==null || !entry.PendingVerification && entry.Request==null);
                string label=jiraOnly?"查看工单":state=="待部署"?"去部署":pending?"去验证":active?"看进度":plan.AssignmentLabel!=null?"查看工单":entry==null?"用 AI 处理":"打开";
                go=PlanButton(label,open,pending?"#6040AE":"#0965BB",pending?"#F2EDFF":"#EDF5FF");
                go.Margin=new Thickness(0);go.Padding=new Thickness(0);
                go.Resources.Add("ActionHover",Ink(pending?"#E8DFFF":"#DCEBFF"));
                actions.Children.Add(go);
            }

            // 只有跨过断点时才移动状态和操作区，避免拖动窗口时不断重建任务行。
            int layout=-1;
            Action<double> arrange=width=>{
                int mode=width<320?2:width<=630?1:0;
                if(mode==layout)return;
                layout=mode;
                bool small=mode>0,below=mode==2 && !done;
                int left=small?37:46,right=small?8:14;
                text.Margin=new Thickness(left,12,10,below?4:12);
                divider.Margin=new Thickness(left,0,right,0);
                bool top=small && (!done || plan.Key!=null || extra.Children.Count>0);
                marker.Margin=new Thickness(small?1:6,top?(done?14:8):0,0,0);
                marker.VerticalAlignment=top?VerticalAlignment.Top:VerticalAlignment.Center;
                row.MinHeight=small && !done?84:68;
                bool stacked=small && (!done || mode==2);
                if(!done)
                {
                    status.Content=null;
                    inlineStatus.Child=null;
                    meta.Children.Remove(inlineStatus);
                    status.Visibility=small?Visibility.Collapsed:Visibility.Visible;
                    if(small){inlineStatus.Child=phase;meta.Children.Insert(0,inlineStatus);}
                    else status.Content=phase;
                    phase.Margin=new Thickness(0,0,small?6:0,0);
                    ((TextBlock)phase.Children[1]).FontSize=small?12:13;
                    phase.MaxWidth=small?130:86;
                    go.Width=small?78:86;go.Height=small?29:32;go.FontSize=small?12:13;
                    Grid.SetColumn(actions,below?0:1);Grid.SetRow(actions,below?1:0);
                    Grid.SetColumnSpan(actions,below?2:1);
                    Grid.SetColumnSpan(body,below?2:1);
                    actions.HorizontalAlignment=HorizontalAlignment.Right;
                    actions.VerticalAlignment=small?VerticalAlignment.Top:VerticalAlignment.Center;
                    actions.Margin=new Thickness(0,mode==1?12:0,right,below?10:0);
                    Grid.SetRow(tools,mode==1?1:0);Grid.SetColumn(go,mode==1?0:2);
                    tools.Margin=mode==1?new Thickness(0,2,7,0):new Thickness(0,0,small?8:16,0);
                }
                meta.Children.Remove(details);text.Children.Remove(details);
                bool separated=meta.Children.Count>0 && !stacked;
                details.BorderThickness=new Thickness(separated?1:0,0,0,0);
                details.Margin=new Thickness(separated?12:0,stacked?3:0,0,0);
                details.Padding=new Thickness(separated?12:0,0,0,0);
                if(extra.Children.Count>0)
                {
                    if(stacked)text.Children.Add(details);
                    else meta.Children.Add(details);
                }
                meta.Margin=new Thickness(0,meta.Children.Count==0?0:4,0,0);
            };
            arrange(rows.ActualWidth>0?rows.ActualWidth:UI<StackPanel>("PlanRows").ActualWidth);
            row.SizeChanged+=(s,e)=>arrange(e.NewSize.Width);
            rows.Children.Add(row);
        }
    }
}
