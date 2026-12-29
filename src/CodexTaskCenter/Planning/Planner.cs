using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class PlannedTask
    {
        public string Id=Guid.NewGuid().ToString("N");
        public string Title,Goal,Day,Scope,Key,Thread,DoneTurn,Directory;
        public bool Star,Done;
        internal DateTime Date
        {
            get
            {
                DateTime day;
                return DateTime.TryParseExact(Day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out day)?day:DateTime.Today;
            }
            set{Day=value.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);}
        }
        internal string Issue {get{return Key==null?null:Scope+"|"+Key;}}
    }

    sealed partial class JiraBoard
    {
        readonly string[] planTabs={"PlanDay","PlanWeek","PlanRun","PlanReply","PlanVerify","PlanDeploy"};
        string planTab="PlanDay";
        DateTime planToday=DateTime.Today;
        DateTime week=Monday(DateTime.Today);
        DateTime? dayFilter;
        PlannedTask editing;
        bool Planning {get{return UI<Grid>("PlanHome").Visibility==Visibility.Visible;}}
        static DateTime Monday(DateTime day){return day.Date.AddDays(-(((int)day.DayOfWeek+6)%7));}
        DatePicker PlanDate {get{return UI<DatePicker>("PlanDate");}}
        DatePicker EditDate {get{return UI<DatePicker>("EditPlanDate");}}
        static DateTime Upcoming(DateTime date)
        {
            return date.Date<DateTime.Today?DateTime.Today:date.Date;
        }
        // 日历保留过去日期的数字，鼠标和键盘都不能再选这些日期。
        static void LimitDates(CalendarBlackoutDatesCollection dates)
        {
            var yesterday=DateTime.Today.AddDays(-1);
            if(dates.Count==1 && dates[0].End==yesterday)return;
            dates.Clear();
            dates.Add(new CalendarDateRange(DateTime.MinValue,yesterday));
        }
        void UpdateDateLimit(DatePicker picker)
        {
            if(picker.SelectedDate<DateTime.Today)
                picker.SelectedDate=picker==EditDate && editing!=null && editing.Date<DateTime.Today?(DateTime?)null:DateTime.Today;
            LimitDates(picker.BlackoutDates);
            if(picker.DisplayDate<DateTime.Today)picker.DisplayDate=picker.SelectedDate??DateTime.Today;
        }
        DateTime DefaultDate()
        {
            if(planTab!="PlanWeek")return DateTime.Today;
            return Upcoming(dayFilter??week);
        }
        void SetupPlanner()
        {
            Btn("Planner").Click+=(s,e)=>OpenPlans();
            SetupPlanPicker();
            Btn("RecommendationFilter").Click+=(s,e)=>ChooseSuggestionFilter(Btn("RecommendationFilter"),presetScope);
            foreach(string name in planTabs)Btn(name).Click+=(s,e)=>SwitchPlan(name);
            Btn("WeekNext").Click+=(s,e)=>ChangeWeek(week.AddDays(7));
            Btn("WeekPrev").Click+=(s,e)=>ChangeWeek(week.AddDays(-7));
            Btn("WeekToday").Click+=(s,e)=>ChangeWeek(Monday(DateTime.Today));
            PlanDate.SelectedDate=DateTime.Today;
            foreach(var picker in new[]{PlanDate,PickDate,EditDate})
            {
                UpdateDateLimit(picker);
                picker.CalendarOpened+=(s,e)=>UpdateDateLimit(picker);
                picker.DateValidationError+=(s,e)=>{e.ThrowException=false;};
            }
            Box("PlanTitle").TextChanged+=(s,e)=>{
                Show("PlanHint",Box("PlanTitle").Text=="");
                Btn("PlanAdd").IsEnabled=!String.IsNullOrWhiteSpace(Box("PlanTitle").Text);
            };
            Box("PlanTitle").PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Enter){e.Handled=true;SavePlan();}
                if(e.Key==Key.Escape){e.Handled=true;ClearQuickPlan();}
            };
            Btn("PlanAdd").Click+=(s,e)=>SavePlan();
            Btn("PlanMore").Click+=(s,e)=>ShowFields(UI<StackPanel>("PlanFields").Visibility!=Visibility.Visible);
            Btn("PlanCancel").Click+=(s,e)=>ClearQuickPlan();
            Btn("EditPlanCancel").Click+=(s,e)=>ClosePlanEditor();
            Btn("EditPlanSave").Click+=(s,e)=>SavePlan();
            Box("EditPlanTitle").TextChanged+=(s,e)=>Btn("EditPlanSave").IsEnabled=!String.IsNullOrWhiteSpace(Box("EditPlanTitle").Text);
            UI<Grid>("PlanEditLayer").KeyDown+=(s,e)=>{
                if(e.Key==Key.Escape && !EditDate.IsDropDownOpen){e.Handled=true;ClosePlanEditor();}
                if(e.Key==Key.Enter && (Box("EditPlanTitle").IsKeyboardFocused || Keyboard.Modifiers==ModifierKeys.Control))
                {e.Handled=true;SavePlan();}
            };
            Root.PreviewKeyDown+=(s,e)=>{
                if(Planning && !Picking && editing==null && e.Key==Key.N && Keyboard.Modifiers==ModifierKeys.Control)
                {
                    e.Handled=true;
                    if(planTab!="PlanDay" && planTab!="PlanWeek")SwitchPlan("PlanDay");
                    Box("PlanTitle").Focus();
                }
            };
        }
        internal void OpenPlans()
        {
            if(!CanBrowseTasks)return;
            Settings(false);Show("Work",false);Show("PlanHome",true);
            SelectRail("Planner");
            SwitchPlan("PlanDay");
        }
        void SwitchPlan(string name)
        {
            planTab=name;
            if(name=="PlanWeek"){week=Monday(DateTime.Today);dayFilter=null;}
            if(editing==null && Box("PlanTitle").Text=="")PlanDate.SelectedDate=DefaultDate();
            UI<ScrollViewer>("PlanScroll").ScrollToTop();
            if(name=="PlanDay")LoadSuggestions();
            if(name=="PlanDay" || name=="PlanWeek")SyncPlanAssignees(true);
            RefreshPlans();
        }
        void ChangeWeek(DateTime value)
        {
            week=value;dayFilter=null;
            if(editing==null)PlanDate.SelectedDate=DefaultDate();
            RefreshPlans();
        }
        void ShowFields(bool visible)
        {
            Show("PlanFields",visible);
            UI<FrameworkElement>("PlanMoreArrow").RenderTransform=new System.Windows.Media.RotateTransform(visible?-90:90);
        }
        void ClearQuickPlan()
        {
            Box("PlanTitle").Clear();Box("PlanNotes").Clear();Flag("PlanStar").IsChecked=false;
            PlanDate.SelectedDate=DefaultDate();ShowFields(false);Box("PlanTitle").Focus();
        }
        void EditPlan(PlannedTask task)
        {
            editing=task;
            Box("EditPlanTitle").Text=task.Title;
            Box("EditPlanNotes").Text=task.Goal??"";
            Flag("EditPlanStar").IsChecked=task.Star;
            // 逾期任务只改标题或备注时保留原日期，日期选择器从今天打开。
            EditDate.SelectedDate=task.Date<DateTime.Today?(DateTime?)null:task.Date;
            EditDate.DisplayDate=EditDate.SelectedDate??DateTime.Today;
            Show("PlanEditLayer",true);UI<ScrollViewer>("EditPlanScroll").ScrollToTop();
            Box("EditPlanTitle").Focus();Box("EditPlanTitle").SelectAll();
        }
        void ClosePlanEditor()
        {
            EditDate.IsDropDownOpen=false;
            editing=null;Show("PlanEditLayer",false);
            if(Box("PlanTitle").Text=="")PlanDate.SelectedDate=DefaultDate();
            UI<ScrollViewer>("PlanScroll").Focus();
        }
        void RemovePlan(PlannedTask removed)
        {
            if(!InlinePrompt.ConfirmRemoval("确认移出计划？","「"+removed.Title+"」将从计划中移除，关联工单和对话会保留。","确认移出"))return;
            int index=prefs.Plans.IndexOf(removed);
            if(index<0)return;
            prefs.Plans.RemoveAt(index);
            if(!PersistPlan()){prefs.Plans.Insert(index,removed);return;}
            ReportResult("已从计划移除「"+removed.Title+"」",false,()=>{
                if(removed.Key!=null && prefs.Plans.Any(p=>p.Issue==removed.Issue)){ReportResult("该工单已在计划中",true);return;}
                prefs.Plans.Insert(Math.Min(index,prefs.Plans.Count),removed);
                if(!PersistPlan())prefs.Plans.Remove(removed);
            });
        }
        void SavePlan()
        {
            string prefix=editing==null?"Plan":"EditPlan";
            var title=Box(prefix+"Title").Text.Trim();
            if(title=="")return;
            var picker=editing==null?PlanDate:EditDate;
            if(picker.SelectedDate<DateTime.Today){UpdateDateLimit(picker);ReportResult("请选择今天或以后的日期",true);return;}
            if(!picker.SelectedDate.HasValue && (editing==null || editing.Date>=DateTime.Today))return;
            if(editing!=null && !prefs.Plans.Contains(editing)){ClosePlanEditor();return;}
            var task=editing??new PlannedTask();
            var previous=new{task.Title,task.Goal,task.Day,task.Star,planTab,week,dayFilter};
            task.Title=title;task.Goal=Box(prefix+"Notes").Text.Trim();task.Date=picker.SelectedDate??task.Date;
            task.Star=Flag(prefix+"Star").IsChecked==true;
            if(editing==null)prefs.Plans.Add(task);
            if(task.Date>DateTime.Today || planTab=="PlanWeek")
            {
                planTab="PlanWeek";week=Monday(task.Date);
                if(dayFilter.HasValue)dayFilter=task.Date;
            }
            if(!PersistPlan())
            {
                if(editing==null)prefs.Plans.Remove(task);
                task.Title=previous.Title;task.Goal=previous.Goal;task.Day=previous.Day;task.Star=previous.Star;
                planTab=previous.planTab;week=previous.week;dayFilter=previous.dayFilter;
                return;
            }
            if(editing==null)ClearQuickPlan();else ClosePlanEditor();
        }
        bool PersistPlan()
        {
            try{prefs.Save(prefsFile);}
            catch(Exception ex){Fail(ex);return false;}
            PlansSaved();return true;
        }
        void PlansSaved()
        {
            signature=null;
            Rebuild();RefreshRowPlans();
            if(shell!=null)shell.RefreshCards();
        }
        PlannedTask FindPlan(Ticket ticket)
        {
            return client==null || ticket==null?null:prefs.Plans.FirstOrDefault(p=>p.Key==ticket.Key && p.Scope==client.Scope);
        }
        Entry PlanEntry(PlannedTask plan)
        {
            if(plan.Key==null)return plan.Thread==null?null:latest.FirstOrDefault(e=>e.Id==plan.Thread);
            return latest.Where(e=>{
                var link=LinkedIssue(e);
                return link!=null && link.Key==plan.Key && link.Scope==plan.Scope && !prefs.HistoryOnly(e.Id,e.Turn);
            }).OrderByDescending(e=>e.Request!=null?3:e.Status=="inProgress"?2:e.PendingVerification || e.PendingDeployment || e.PendingOnline?1:0).ThenByDescending(e=>e.Start).FirstOrDefault();
        }
        JiraStage PlanPhase(PlannedTask task)
        {
            if(task.Key==null)return JiraStage.Open;
            if(prefs.DevelopmentComplete(task.Scope,task.JiraStatusId,task.JiraStatus,task.JiraDone))return JiraStage.Closed;
            return task.Phase==JiraStage.Closed?JiraStage.Open:task.Phase;
        }
        string PlanState(PlannedTask task,Entry entry)
        {
            if(task.Transferred)return "已转交";
            if(entry!=null && entry.Request!=null)return "待回复";
            if(entry!=null && entry.Status=="inProgress")return entry.Label(Store.Now);
            if(PlanPhase(task)==JiraStage.Closed || task.Issue!=null && DevelopmentComplete(task.Issue))return "已完成";
            if(entry!=null)
            {
                if(entry.AwaitingVerification)return "待验证";
                if(entry.PendingDeployment)return "待部署";

                if(entry.Status=="failed" || entry.Status=="interrupted")return "待处理";
            }
            if(task.Issue!=null)
            {
                string label=ProgressLabel(task.Issue);
                if(label=="执行失败" || label=="已中断")return "待处理";
                if(label!="—" && label!="已归档" && label!="已完成")return label=="处理中"?"执行中":label;
                if(task.Phase==JiraStage.Verify)return "待验证";
                if(task.Phase==JiraStage.Paused)return "暂缓";
                if(label=="已完成")return label;
            }
            if(task.Done && (entry==null || task.DoneTurn==entry.Turn))return "已完成";
            if(task.Key!=null && !String.IsNullOrWhiteSpace(task.JiraStatus))return task.JiraStatus;
            return "待办";
        }
        async void OpenPlanned(PlannedTask task,Entry entry)
        {
            try
            {
                if(Busy)return;
                string scope=task==null?null:task.Scope;
                var link=entry==null?null:LinkedIssue(entry);
                if(link!=null)scope=link.Scope;
                if(!String.IsNullOrEmpty(scope) && (client==null || client.Scope!=scope))
                {
                    await Activate(scope);
                    if(client==null || client.Scope!=scope)return;
                }
                if(entry!=null){OpenEntry(entry);return;}
                if(task==null)return;
                if(task.Key!=null)
                {
                    var t=tickets.FirstOrDefault(x=>x.Key==task.Key)??new Ticket{Key=task.Key,Summary=task.Title,Project=task.Key.Split('-')[0]};
                    await SelectTicket(t,null);
                    if(selected!=t || current==null || !details.ContainsKey(t.Key))return;
                }
                else if(task.Thread!=null && !prefs.Archived(task.Thread))
                {
                    var w=book.All.LastOrDefault(x=>x.ThreadId==task.Thread && (!x.Removed || x.AutoReleased));
                    OpenEntry(new Entry{Id=task.Thread,Turn=task.DoneTurn,Title=task.Title,DirectoryPath=w==null?task.Directory:w.Folder,Status="completed",Owned=true});
                    return;
                }
                else
                {
                    var id="new:plan-"+task.Id+(prefs.Archived(task.Thread)?":"+task.Thread:"");
                    Reset();Module("Chats");chosen=id;
                    var view=FindChat(id,null,null,Directory.Exists(Repo)?Repo:null);
                    Mount(view);
                    ((TextBlock)view.Root.FindName("Heading")).Text=task.Title;
                    view.LinkPlan=thread=>{
                        task.Thread=thread;task.Directory=view.Folder;prefs.Save(prefsFile);signature=null;
                    };
                    Rebuild();
                }
                if(!current.HasSession && String.IsNullOrWhiteSpace(current.Draft))
                    current.SetSuggestedDraft("请帮我完成这项任务。\n"+task.Title+(String.IsNullOrWhiteSpace(task.Goal)?"":"\n\n验收标准\n"+task.Goal)+"\n\n请说明验证方法和实际结果。");
                current.FocusPrompt();
            }
            catch(Exception ex){Fail(ex);}
        }
        void BindPlanReview()
        {
            if(current==null)return;
            var button=(Button)current.Root.FindName("VerifyPlan");
            var entry=latest.FirstOrDefault(e=>e.Id==current.ThreadId && e.PendingVerification);
            button.Visibility=entry!=null && prefs.Plans.Any(p=>p.Key==null && p.Thread==entry.Id)?Visibility.Visible:Visibility.Collapsed;
            button.Tag=entry;
            button.Click-=VerifyLocalPlan;
            button.Click+=VerifyLocalPlan;
        }
        void VerifyLocalPlan(object sender,RoutedEventArgs args)
        {
            var expected=((Button)sender).Tag as Entry;
            if(expected==null || current==null || current.ThreadId!=expected.Id || Busy || ChatView.Handling(expected.Id))return;
            var entry=latest.FirstOrDefault(e=>e.Id==expected.Id && e.Turn==expected.Turn && e.PendingVerification);
            var task=prefs.Plans.FirstOrDefault(p=>p.Key==null && p.Thread==expected.Id);
            if(task!=null && entry!=null)ToggleDone(task,entry,"待验证");
        }
        bool HasIssueReview(PlannedTask plan)
        {
            string state=plan.Issue==null?"—":ProgressLabel(plan.Issue);
            return state!="—" && state!="已归档";
        }
        void ToggleDone(PlannedTask plan,Entry entry,string state)
        {
            if(state=="执行中" || state=="待处理" || entry!=null && (entry.Request!=null || entry.Status=="inProgress" || ChatView.Handling(entry.Id)))return;
            if(HasIssueReview(plan) || PlanPhase(plan)!=JiraStage.Open){OpenPlanned(plan,entry);return;}
            plan.Done=state!="已完成";
            plan.DoneTurn=plan.Done && entry!=null?entry.Turn:null;
            PersistPlan();
        }
        Button PlanButton(string label,Action action,string ink="#40536B",string fill="Transparent")
        {
            var item=new Button{Content=label,Background=Ink(fill),Foreground=Ink(ink),FontSize=12,
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,1,0,1),Padding=new Thickness(8,6,8,6)};
            item.Click+=(s,e)=>{if(!closed && (!Busy || Listing))action();};
            return item;
        }
        Button PlanIconButton(string label,Action action,bool marked=false)
        {
            var item=PlanButton("",action,marked?"#C08215":"#59708B");
            item.ClearValue(Control.PaddingProperty);
            item.Style=(Style)Root.FindResource(marked?"PlanMarkedAction":"PlanIconAction");
            item.ToolTip=new ToolTip{Content=label,Style=(Style)Root.FindResource("PlanActionTip")};
            System.Windows.Automation.AutomationProperties.SetName(item,label);
            return item;
        }
        static TextBlock PlanText(string value,string color,int size,bool bold=false)
        {
            return new TextBlock{Text=value,Foreground=Ink(color),FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
                TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        }
        void PlanRow(PlannedTask plan,Entry entry,string state)
        {
            bool done=state=="已完成",pending=state=="待验证",active=state=="执行中";
            var ink=pending?"#6444AF":active?"#00765E":done?"#677586":state=="待办"?"#456185":"#A15A09";
            string title=plan==null?IssueTitle(entry):plan.Title;
            var row=new DockPanel{Margin=new Thickness(0,8,0,8)};
            Action open=()=>OpenPlanned(plan,entry);
            if(plan!=null)
            {
                var check=PlanButton("\uECCA",()=>ToggleDone(plan,entry,state),done?"#148569":"#7588A0");
                if(done)check.Content=ActionIcons.Icon(ActionIcons.Check,check.Foreground);
                check.FontFamily=new FontFamily("Segoe MDL2 Assets");check.FontSize=16;
                check.ToolTip=PlanPhase(plan)!=JiraStage.Open?"查看工单":HasIssueReview(plan)?"打开工单验证":done?"重新打开":pending?"验证完成":"标记完成";
                check.IsEnabled=!active && (entry==null || entry.Request==null && entry.Status!="inProgress") && state!="待处理";
                row.Children.Add(check);
            }
            else
            {
                var icon=PlanText(pending?"\uE9D9":active?"\uE768":"\uE7BA",ink,14);
                icon.FontFamily=new FontFamily("Segoe MDL2 Assets");icon.Margin=new Thickness(10,0,12,0);row.Children.Add(icon);
            }
            Button archive=null;
            if(plan!=null && (planTab=="PlanDay" || planTab=="PlanWeek"))
            {
                if(prefs.Archives.Values.Any(a=>plan.Key!=null?a.Matches(plan.Scope,plan.Key):a.Plan==plan.Id))
                {
                    archive=PlanButton("",()=>OpenArchives(plan.Scope,plan.Key,plan.Key==null?plan:null),"#526982");
                    archive.Content=new System.Windows.Shapes.Path{Data=(Geometry)Root.FindResource("ArchiveGlyph"),
                        Width=14,Height=14,Stretch=Stretch.Uniform,Stroke=archive.Foreground,StrokeThickness=1.6,StrokeLineJoin=PenLineJoin.Round};
                    archive.Width=archive.Height=22;archive.Padding=new Thickness(3);archive.Margin=new Thickness(10,3,0,0);
                    archive.HorizontalAlignment=HorizontalAlignment.Left;archive.VerticalAlignment=VerticalAlignment.Top;
                    archive.ToolTip="已归档 · 查看归档对话";
                    System.Windows.Automation.AutomationProperties.SetName(archive,"查看已归档对话");
                }
                var remove=PlanIconButton("移出计划",()=>RemovePlan(plan));
                remove.Resources.Add("ActionHover",Ink("#FDECEE"));
                remove.Resources.Add("ActionPressed",Ink("#FADADD"));
                var trash=ActionIcons.Icon(ActionIcons.Delete,remove.Foreground);
                remove.Content=trash;
                remove.MouseEnter+=(s,e)=>trash.Fill=Ink("#B52A36");
                remove.MouseLeave+=(s,e)=>trash.Fill=remove.Foreground;
                ActionIcons.OnHover(remove,row);
                DockPanel.SetDock(remove,Dock.Right);row.Children.Add(remove);
                var edit=PlanIconButton("编辑任务、日期和验收标准",()=>EditPlan(plan));
                edit.Content=ActionIcons.Icon(ActionIcons.Edit,edit.Foreground);
                row.Background=System.Windows.Media.Brushes.Transparent;
                ActionIcons.OnHover(edit,row);
                DockPanel.SetDock(edit,Dock.Right);row.Children.Add(edit);
                var star=PlanIconButton(plan.Star?"取消重点":"标为重点",()=>{plan.Star=!plan.Star;PersistPlan();},plan.Star);
                star.Content=ActionIcons.Star(star.Foreground,plan.Star);
                DockPanel.SetDock(star,Dock.Right);row.Children.Add(star);
            }
            string handoff=plan==null?null:plan.AssignmentLabel;
            bool jiraOnly=plan!=null && PlanPhase(plan)!=JiraStage.Open && !active && !HasIssueReview(plan) && (entry==null || !entry.PendingVerification && entry.Request==null);
            var go=PlanButton(jiraOnly?"查看工单":state=="待部署"?"去部署":pending?"去验证":active?"看进度":handoff!=null?"查看工单":entry==null && !done?"用 AI 处理":done?"查看":"打开",open,pending?"#6243AB":"#1163AC",pending?"#F0ECFB":"#EFF5FB");
            if(done && entry==null && plan!=null && plan.Key==null && plan.Thread==null)go.Visibility=Visibility.Collapsed;
            DockPanel.SetDock(go,Dock.Right);row.Children.Add(go);
            var words=new StackPanel();
            var headline=PlanText(title,done?"#788497":"#1B2E45",14,!done);
            if(done)headline.TextDecorations=TextDecorations.Strikethrough;
            words.Children.Add(headline);
            var meta=new DockPanel{Margin=new Thickness(0,4,0,0)};
            if(handoff!=null)
            {
                var text=PlanText(handoff,"#395C88",11,true);
                text.MaxWidth=174;
                meta.Children.Add(new Border{Background=Ink("#EDF3FB"),CornerRadius=new CornerRadius(4),
                    Padding=new Thickness(6,2,6,2),Margin=new Thickness(0,0,8,0),ToolTip=handoff,Child=text});
            }
            if(handoff==null || state!="待办")meta.Children.Add(PlanText(state,ink,11,true));
            if(plan!=null && !String.IsNullOrWhiteSpace(plan.JiraStatus) && plan.JiraStatus!=state && plan.JiraStatus!="待办" && plan.Phase!=JiraStage.Verify)
                meta.Children.Add(PlanText("    Jira · "+plan.JiraStatus,"#60758F",11));
            string info=plan==null?entry.Project:plan.Key!=null?ProfileName(plan.Scope)+"  ·  "+plan.Key:"";
            if(plan!=null)
            {
                var day=plan.Date;
                string label=day==DateTime.Today?"今天":day.ToString("M/d ddd",CultureInfo.GetCultureInfo("zh-CN"));
                var time=PlanText("    "+label,day<DateTime.Today && !done?"#BB4934":"#67788E",11);
                meta.Children.Add(time);
                if(plan.Goal!="" && !String.IsNullOrWhiteSpace(plan.Goal))info+=(info==""?"":"  ·  ")+plan.Goal.Replace("\r"," ").Replace("\n"," ");
            }
            if(entry!=null && plan==null && LinkedIssue(entry)!=null)info=ProfileName(LinkedIssue(entry).Scope)+"   ·   "+info;
            if(entry!=null && entry.Start>0 && (entry.Status=="inProgress" || entry.End>0))
            {
                var stamp=DateTimeOffset.FromUnixTimeSeconds(entry.Status=="inProgress"?entry.Start:entry.End).LocalDateTime;
                string time=stamp.ToString(stamp.Date==DateTime.Today?"HH:mm":"M/d HH:mm")+(entry.Status=="inProgress"?" 开始":" 结束");
                info=time+(String.IsNullOrEmpty(info)?"":"   ·   "+info);
            }
            meta.Children.Add(PlanText("    "+info,"#63768C",11));
            words.Children.Add(meta);
            Button body=PlanButton("",open);
            body.Content=words;body.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            body.Padding=new Thickness(4,3,6,3);body.ToolTip=title+(plan!=null && !String.IsNullOrWhiteSpace(plan.Goal)?"\n"+plan.Goal:"");
            body.ToolTipOpening+=(s,e)=>{if((string)body.ToolTip==title && FitsLabel(headline))e.Handled=true;};
            if(archive==null)row.Children.Add(body);
            else
            {
                headline.HorizontalAlignment=HorizontalAlignment.Left;
                headline.Margin=new Thickness(0,0,24,0);
                var marker=new Canvas();
                archive.SetBinding(Canvas.LeftProperty,new System.Windows.Data.Binding("ActualWidth"){Source=headline});
                marker.Children.Add(archive);
                var cell=new Grid();
                cell.Children.Add(body);cell.Children.Add(marker);row.Children.Add(cell);
            }
            UI<StackPanel>("PlanRows").Children.Add(new Border{Child=row,BorderBrush=Ink("#E9EDF1"),BorderThickness=new Thickness(0,0,0,1)});
        }
        JiraClient PlanAccount()
        {
            Session session;
            return client??(sessions.TryGetValue(Scope(prefs),out session)?session.Client:null);
        }
        void PlanBadge(int remaining)
        {
            Label("PlannerCount").Text=remaining>99?"99+":remaining.ToString();
            Show("PlanBadge",remaining>0);
            Btn("Planner").ToolTip="我的计划，今天 "+remaining+" 项未完成";
        }
        void RefreshPlans()
        {
            BindPlanReview();
            var today=DateTime.Today;
            if(planToday!=today)
            {
                if(week==Monday(planToday)){week=Monday(today);dayFilter=null;}
                planToday=today;
                UpdateDateLimit(PlanDate);UpdateDateLimit(PickDate);
                LoadSuggestions();
                if(editing==null && Box("PlanTitle").Text=="")PlanDate.SelectedDate=DefaultDate();
            }
            // 保留原计划和日期以便转回时恢复，个人列表、各页签和角标共用同一份过滤结果。
            var plans=prefs.Plans.Where(p=>!p.Transferred).Select(p=>new{Task=p,Entry=PlanEntry(p)})
                .Select(p=>new{Task=p.Task,Entry=p.Entry,State=PlanState(p.Task,p.Entry)}).ToList();
            var day=plans.Where(p=>p.Task.Date==today || p.Task.Date<today && p.State!="已完成").ToList();
            int remaining=day.Count(p=>p.State!="已完成");
            PlanBadge(remaining);
            if(!Planning)return;
            bool weekly=planTab=="PlanWeek",scheduled=weekly || planTab=="PlanDay";
            var weekPlans=plans.Where(p=>p.Task.Date>=week && p.Task.Date<week.AddDays(7)).ToList();
            var visible=weekly?weekPlans.Where(p=>dayFilter==null || p.Task.Date==dayFilter).ToList():day;
            // 页签计数和下方任务列表共用同一组计划，多个并行会话也只计一次。
            var running=plans.Where(p=>p.State=="执行中").ToList();
            var waiting=plans.Where(p=>p.State=="待回复" || p.State=="待处理" || p.State=="状态待核实").ToList();
            var pending=plans.Where(p=>p.State=="待验证").ToList();

            var deploy=plans.Where(p=>p.State=="待部署").ToList();
            var names=new[]{"今天  "+remaining,"周计划", "执行中  "+running.Count,"待处理  "+waiting.Count,"待验证  "+pending.Count,"待部署  "+deploy.Count};
            for(int i=0;i<planTabs.Length;i++)
            {
                var button=Btn(planTabs[i]);button.Content=names[i];button.Tag=planTabs[i]==planTab?"Active":null;
            }
            Label("PlanHeading").Text=weekly?"每周计划":scheduled?"今天":planTab=="PlanRun"?"正在执行":planTab=="PlanReply"?"需要我处理":planTab=="PlanDeploy"?"待部署":"待验证";
            Label("PlanSummary").Text=today.ToString("M 月 d 日  dddd",CultureInfo.GetCultureInfo("zh-CN"))+
                (scheduled?(visible.Count==0?"":"     ·     已完成 "+visible.Count(p=>p.State=="已完成")+" / "+visible.Count):"     ·     计划内任务");
            Show("PlanQuick",scheduled);Show("WeekBar",weekly);Show("PlanJira",scheduled);
            var box=UI<StackPanel>("PlanRows");box.Children.Clear();
            if(weekly)
            {
                Label("WeekRange").Text=week.ToString("yyyy 年 M 月 d 日")+" — "+week.AddDays(6).ToString("M 月 d 日");
                var days=UI<System.Windows.Controls.Primitives.UniformGrid>("WeekDays");days.Children.Clear();
                for(int i=-1;i<7;i++)
                {
                    DateTime? date=i<0?(DateTime?)null:week.AddDays(i);
                    int count=weekPlans.Count(p=>(date==null || p.Task.Date==date) && p.State!="已完成");
                    var name=i<0?"整周":"周"+"一二三四五六日"[i]+" "+date.Value.Day;
                    var pick=PlanButton(name+"\n"+count+" 项",()=>{dayFilter=date;if(editing==null)PlanDate.SelectedDate=DefaultDate();RefreshPlans();},
                        date==dayFilter?"#075AB6":"#526782",date==dayFilter?"#E4F0FF":"#F6F8FB");
                    pick.Padding=new Thickness(1,6,1,6);TextBlock.SetTextAlignment(pick,TextAlignment.Center);
                    days.Children.Add(pick);
                }
            }
            if(scheduled)
            {
                var groups=visible.OrderBy(p=>p.State=="已完成"?4:p.Task.Date<today?0:p.Task.Star?1:2)
                    .ThenBy(p=>p.Task.Date).GroupBy(p=>p.State=="已完成"?"已完成":p.Task.Date<today?"逾期未完成":p.Task.Star?"重点":weekly?"本周安排":"今天要做");
                foreach(var group in groups)
                {
                    Caption(box,group.Key+"    "+group.Count(),group.Key=="逾期未完成"?"#AE493A":"#506783");
                    foreach(var row in group)PlanRow(row.Task,row.Entry,row.State);
                }
            }
            else
            {
                foreach(var row in planTab=="PlanRun"?running:planTab=="PlanReply"?waiting:planTab=="PlanDeploy"?deploy:pending)
                    PlanRow(row.Task,row.Entry,row.State);
            }
            suggestionRows=null;
            if(planTab=="PlanDay")
            {
                suggestionRows=new StackPanel();
                box.Children.Add(suggestionRows);
                RefreshSuggestions();
            }
            if(box.Children.Count==0)
            {
                var hint=PlanText(scheduled?"暂无安排，可直接添加任务或从 Jira 选择。":"当前没有这类任务", "#71839A",13);
                hint.Margin=new Thickness(4,32,0,0);hint.HorizontalAlignment=HorizontalAlignment.Center;
                box.Children.Add(hint);
            }
        }
    }
}
