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
        public bool Done;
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
            Btn("PlanDetailClose").Click+=(s,e)=>ClosePlanDetail();
            var detail=UI<Grid>("PlanDetailLayer");
            detail.MouseLeftButtonUp+=(s,e)=>{
                if(e.OriginalSource!=detail)return;
                e.Handled=true;ClosePlanDetail();
            };
            Btn("EditPlanCancel").Click+=(s,e)=>ClosePlanEditor();
            Btn("EditPlanSave").Click+=(s,e)=>SavePlan();
            Box("EditPlanTitle").TextChanged+=(s,e)=>Btn("EditPlanSave").IsEnabled=!String.IsNullOrWhiteSpace(Box("EditPlanTitle").Text);
            UI<Grid>("PlanEditLayer").KeyDown+=(s,e)=>{
                if(e.Key==Key.Escape && !EditDate.IsDropDownOpen){e.Handled=true;ClosePlanEditor();}
                if(e.Key==Key.Enter && (Box("EditPlanTitle").IsKeyboardFocused || Keyboard.Modifiers==ModifierKeys.Control))
                {e.Handled=true;SavePlan();}
            };
            Root.PreviewKeyDown+=(s,e)=>{
                if(detail.Visibility==Visibility.Visible)
                {
                    if(e.Key==Key.Escape){e.Handled=true;ClosePlanDetail();}
                    return;
                }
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
            Box("PlanTitle").Clear();Box("PlanNotes").Clear();
            PlanDate.SelectedDate=DefaultDate();ShowFields(false);Box("PlanTitle").Focus();
        }
        void EditPlan(PlannedTask task)
        {
            if(CompletedPlan(task)){ShowPlanDetail(task);return;}
            editing=task;
            Box("EditPlanTitle").Text=task.Title;
            Box("EditPlanNotes").Text=task.Goal??"";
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
            if(CompletedPlan(removed))return;
            if(!InlinePrompt.ConfirmRemoval("确认移出计划？","「"+removed.Title+"」将从计划中移除，关联工单和对话会保留。","确认移出"))return;
            int index=prefs.Plans.IndexOf(removed);
            if(index<0 || CompletedPlan(removed))return;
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
            if(editing!=null && (!prefs.Plans.Contains(editing) || CompletedPlan(editing)))
            {
                var previousTask=editing;
                ClosePlanEditor();
                if(prefs.Plans.Contains(previousTask))ShowPlanDetail(previousTask);
                return;
            }
            var task=editing??new PlannedTask();
            var previous=new{task.Title,task.Goal,task.Day,planTab,week,dayFilter};
            task.Title=title;task.Goal=Box(prefix+"Notes").Text.Trim();task.Date=picker.SelectedDate??task.Date;
            if(editing==null)prefs.Plans.Add(task);
            if(task.Date>DateTime.Today || planTab=="PlanWeek")
            {
                planTab="PlanWeek";week=Monday(task.Date);
                if(dayFilter.HasValue)dayFilter=task.Date;
            }
            if(!PersistPlan())
            {
                if(editing==null)prefs.Plans.Remove(task);
                task.Title=previous.Title;task.Goal=previous.Goal;task.Day=previous.Day;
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
        bool CompletedPlan(PlannedTask task)
        {
            return PlanState(task,PlanEntry(task))=="已完成";
        }
        async void OpenPlanned(PlannedTask task,Entry entry)
        {
            try
            {
                if(task!=null && CompletedPlan(task)){ShowPlanDetail(task);return;}
                if(Busy)return;
                string scope=task==null?null:task.Scope;
                var link=entry==null?null:LinkedIssue(entry);
                if(link!=null)scope=link.Scope;
                if(!String.IsNullOrEmpty(scope) && (client==null || client.Scope!=scope))
                {
                    await Activate(scope,openList:false);
                    if(client==null || client.Scope!=scope)return;
                    if(task!=null && CompletedPlan(task)){ShowPlanDetail(task);return;}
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
            if(task!=null && entry!=null)CompletePlan(task,entry,"待验证");
        }
        bool HasIssueReview(PlannedTask plan)
        {
            string state=plan.Issue==null?"—":ProgressLabel(plan.Issue);
            return state!="—" && state!="已归档";
        }
        void CompletePlan(PlannedTask plan,Entry entry,string state)
        {
            if(state=="已完成" || state=="执行中" || state=="待处理" || entry!=null && (entry.Request!=null || entry.Status=="inProgress" || ChatView.Handling(entry.Id)))return;
            if(HasIssueReview(plan) || PlanPhase(plan)!=JiraStage.Open){OpenPlanned(plan,entry);return;}
            if(state!="待验证" && !InlinePrompt.Ask("确认完成任务？","「"+plan.Title+"」完成后仅能查看详情。",null,"确认完成","取消"))return;
            // 确认期间后台可能已刷新会话或工单，不能把新一轮任务一起标为完成。
            var latestEntry=PlanEntry(plan);
            if(!prefs.Plans.Contains(plan) || PlanState(plan,latestEntry)!=state || HasIssueReview(plan) ||
               PlanPhase(plan)!=JiraStage.Open || (latestEntry==null)!=(entry==null) ||
               entry!=null && (entry.Id!=latestEntry.Id || entry.Turn!=latestEntry.Turn || ChatView.Handling(entry.Id)))return;
            bool oldDone=plan.Done;
            string oldTurn=plan.DoneTurn;
            plan.Done=true;
            plan.DoneTurn=entry==null?null:entry.Turn;
            if(!PersistPlan()){plan.Done=oldDone;plan.DoneTurn=oldTurn;}
        }
        Button PlanButton(string label,Action action,string ink="#40536B",string fill="Transparent")
        {
            var item=new Button{Content=label,Background=Ink(fill),Foreground=Ink(ink),FontSize=12,
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,1,0,1),Padding=new Thickness(8,6,8,6)};
            item.Click+=(s,e)=>{if(!closed && (!Busy || Listing))action();};
            return item;
        }
        Button PlanIconButton(string label,Action action)
        {
            var item=PlanButton("",action,"#59708B");
            item.ClearValue(Control.PaddingProperty);
            item.Style=(Style)Root.FindResource("PlanIconAction");
            item.ToolTip=new ToolTip{Content=label,Style=(Style)Root.FindResource("PlanActionTip")};
            System.Windows.Automation.AutomationProperties.SetName(item,label);
            return item;
        }
        static TextBlock PlanText(string value,string color,int size,bool bold=false)
        {
            return new TextBlock{Text=value,Foreground=Ink(color),FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
                TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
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
                var groups=visible.OrderBy(p=>p.State=="已完成"?2:p.Task.Date<today?0:1)
                    .ThenBy(p=>p.Task.Date).GroupBy(p=>p.State=="已完成"?"已完成":p.Task.Date<today?"逾期未完成":weekly?"本周安排":"今天要做");
                foreach(var group in groups)
                {
                    var rows=PlanGroup(box,group.Key,group.Count());
                    foreach(var row in group)PlanRow(rows,row.Task,row.Entry,row.State);
                }
            }
            else
            {
                foreach(var row in planTab=="PlanRun"?running:planTab=="PlanReply"?waiting:planTab=="PlanDeploy"?deploy:pending)
                    PlanRow(box,row.Task,row.Entry,row.State);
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
