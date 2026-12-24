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
    sealed class PlannedTask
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
        readonly string[] planTabs={"PlanDay","PlanWeek","PlanRun","PlanReply","PlanVerify"};
        string planTab="PlanDay";
        DateTime planToday=DateTime.Today;
        DateTime week=Monday(DateTime.Today);
        DateTime? dayFilter;
        PlannedTask editing,removedPlan;
        bool Planning {get{return UI<Grid>("PlanHome").Visibility==Visibility.Visible;}}
        static DateTime Monday(DateTime day){return day.Date.AddDays(-(((int)day.DayOfWeek+6)%7));}
        DatePicker PlanDate {get{return UI<DatePicker>("PlanDate");}}
        DateTime DefaultDate()
        {
            if(planTab!="PlanWeek")return DateTime.Today;
            return dayFilter??(week==Monday(DateTime.Today)?DateTime.Today:week);
        }
        void SetupPlanner()
        {
            Btn("Planner").Click+=(s,e)=>OpenPlans();
            Btn("PlanJira").Click+=(s,e)=>Jira();
            foreach(string name in planTabs)Btn(name).Click+=(s,e)=>SwitchPlan(name);
            Btn("WeekNext").Click+=(s,e)=>ChangeWeek(week.AddDays(7));
            Btn("WeekPrev").Click+=(s,e)=>ChangeWeek(week.AddDays(-7));
            Btn("WeekToday").Click+=(s,e)=>ChangeWeek(Monday(DateTime.Today));
            PlanDate.SelectedDate=DateTime.Today;
            PlanDate.DateValidationError+=(s,e)=>{e.ThrowException=false;};
            Box("PlanTitle").TextChanged+=(s,e)=>{
                Show("PlanHint",Box("PlanTitle").Text=="");
                Btn("PlanAdd").IsEnabled=!String.IsNullOrWhiteSpace(Box("PlanTitle").Text);
            };
            Box("PlanTitle").PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Enter){e.Handled=true;SavePlan();}
                if(e.Key==Key.Escape){e.Handled=true;EditPlan(null);}
            };
            Btn("PlanAdd").Click+=(s,e)=>SavePlan();
            Btn("PlanMore").Click+=(s,e)=>ShowFields(UI<StackPanel>("PlanFields").Visibility!=Visibility.Visible);
            Btn("PlanCancel").Click+=(s,e)=>EditPlan(null);
            Btn("PlanDelete").Click+=(s,e)=>{
                if(editing==null || !prefs.Plans.Remove(editing))return;
                removedPlan=editing;EditPlan(null);PersistPlan();
                Label("PlanNotice").Text="已从本机计划移除  "+removedPlan.Title;Show("PlanFeedback",true);
            };
            Btn("PlanUndo").Click+=(s,e)=>{
                if(removedPlan!=null && (removedPlan.Key==null || !prefs.Plans.Any(p=>p.Issue==removedPlan.Issue)))prefs.Plans.Add(removedPlan);
                removedPlan=null;Show("PlanFeedback",false);PersistPlan();
            };
            Btn("PlanSelected").Click+=(s,e)=>ScheduleIssue(TableIssue(),false);
            Btn("PlanSchedule").Click+=(s,e)=>ScheduleIssue(TableIssue(),true);
            Btn("PlanIssue").Click+=(s,e)=>ScheduleIssue(selected,FindPlan(selected)!=null);
            UI<ListView>("IssueTable").SelectionChanged+=(s,e)=>RefreshPlanSelection();
            Root.PreviewKeyDown+=(s,e)=>{
                if(Planning && e.Key==Key.N && Keyboard.Modifiers==ModifierKeys.Control)
                {
                    e.Handled=true;
                    if(planTab!="PlanDay" && planTab!="PlanWeek")SwitchPlan("PlanDay");
                    Box("PlanTitle").Focus();
                }
            };
        }
        internal void OpenPlans()
        {
            if(closed || Busy)return;
            Settings(false);Show("Work",false);Show("PlanHome",true);
            Btn("Planner").Background=Ink("#DFECFC");
            SwitchPlan("PlanDay");
        }
        void SwitchPlan(string name)
        {
            planTab=name;
            if(name=="PlanWeek"){week=Monday(DateTime.Today);dayFilter=null;}
            if(editing==null && Box("PlanTitle").Text=="")PlanDate.SelectedDate=DefaultDate();
            UI<ScrollViewer>("PlanScroll").ScrollToTop();
            if(name=="PlanDay")LoadSuggestions();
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
            Show("PlanDelete",editing!=null && prefs.Plans.Contains(editing));
            Btn("PlanMore").Content=visible?"\uE70E":"\uE70D";
        }
        void EditPlan(PlannedTask task)
        {
            editing=task;
            Box("PlanTitle").Text=task==null?"":task.Title;
            Box("PlanNotes").Text=task==null?"":task.Goal??"";
            Flag("PlanStar").IsChecked=task!=null && task.Star;
            PlanDate.SelectedDate=task==null?DefaultDate():task.Date;
            Btn("PlanAdd").Content=task==null?"添加":"保存";
            ShowFields(task!=null);
            Box("PlanTitle").Focus();
            if(task!=null)Box("PlanTitle").SelectAll();
        }
        void SavePlan()
        {
            var title=Box("PlanTitle").Text.Trim();
            if(title=="" || !PlanDate.SelectedDate.HasValue)return;
            var task=editing??new PlannedTask();
            task.Title=title;task.Goal=Box("PlanNotes").Text.Trim();task.Date=PlanDate.SelectedDate.Value;
            task.Star=Flag("PlanStar").IsChecked==true;
            if(!prefs.Plans.Contains(task))prefs.Plans.Add(task);
            Show("PlanFeedback",false);
            if(task.Date>DateTime.Today || planTab=="PlanWeek")
            {
                planTab="PlanWeek";week=Monday(task.Date);
                if(dayFilter.HasValue)dayFilter=task.Date;
            }
            EditPlan(null);PersistPlan();
        }
        void PersistPlan()
        {
            try{prefs.Save(prefsFile);Say("");}
            catch(Exception ex){Fail(ex);}
            signature=null;
            Rebuild();RefreshPlanSelection();
            if(shell!=null)shell.RefreshCards();
        }
        Ticket TableIssue()
        {
            int index=UI<ListView>("IssueTable").SelectedIndex;
            return index>=0 && index<tickets.Count?tickets[index]:null;
        }
        PlannedTask FindPlan(Ticket ticket)
        {
            return client==null || ticket==null?null:prefs.Plans.FirstOrDefault(p=>p.Key==ticket.Key && p.Scope==client.Scope);
        }
        void RefreshPlanSelection()
        {
            var issue=TableIssue();
            var plan=FindPlan(issue);
            Btn("PlanSchedule").IsEnabled=issue!=null;
            Btn("PlanSelected").IsEnabled=issue!=null && (plan==null || plan.Date!=DateTime.Today);
            Btn("PlanSelected").Content=plan!=null && plan.Date==DateTime.Today?"已加入今天":"加入今天";
            Label("PlanSelection").Text=issue==null?"":issue.Key+(plan==null?"":"   ·   计划 "+plan.Date.ToString("M 月 d 日"));
            Btn("PlanIssue").Content=FindPlan(selected)==null?"加入今天":"调整计划";
        }
        void ScheduleIssue(Ticket ticket,bool edit)
        {
            if(ticket==null || client==null)return;
            var plan=FindPlan(ticket)??new PlannedTask{Title=ticket.Summary,Scope=client.Scope,Key=ticket.Key,Date=DateTime.Today};
            if(edit)
            {
                OpenPlans();EditPlan(plan);
                PlanDate.Focus();PlanDate.IsDropDownOpen=true;
                return;
            }
            plan.Date=DateTime.Today;
            if(!prefs.Plans.Contains(plan))prefs.Plans.Add(plan);
            PersistPlan();
        }
        Entry PlanEntry(PlannedTask plan)
        {
            if(plan.Key==null)return plan.Thread==null?null:latest.FirstOrDefault(e=>e.Id==plan.Thread);
            return latest.Where(e=>{
                var link=LinkedIssue(e);
                return link!=null && link.Key==plan.Key && link.Scope==plan.Scope;
            }).OrderByDescending(e=>e.Request!=null?3:e.Status=="inProgress"?2:e.PendingVerification?1:0).ThenByDescending(e=>e.Start).FirstOrDefault();
        }
        string PlanState(PlannedTask task,Entry entry)
        {
            if(entry!=null)
            {
                if(entry.Request!=null)return "待回复";
                if(entry.Status=="inProgress")return entry.Label(Store.Now);
                if(entry.PendingVerification)return "待验证";
                if(entry.Status=="failed" || entry.Status=="interrupted")return "待处理";
            }
            if(task.Issue!=null)
            {
                string label=ProgressLabel(task.Issue);
                if(label!="—" && label!="已归档")return label=="处理中"?"执行中":label;
            }
            if(task.Done && (entry==null || task.DoneTurn==entry.Turn))return "已完成";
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
                    current.Draft="请帮我完成这项任务。\n"+task.Title+(String.IsNullOrWhiteSpace(task.Goal)?"":"\n\n验收标准\n"+task.Goal)+"\n\n请说明验证方法和实际结果。";
                ((TextBox)current.Root.FindName("Prompt")).Focus();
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
            if(HasIssueReview(plan)){OpenPlanned(plan,entry);return;}
            plan.Done=state!="已完成";
            plan.DoneTurn=plan.Done && entry!=null?entry.Turn:null;
            PersistPlan();
        }
        Button PlanButton(string label,Action action,string ink="#40536B",string fill="Transparent")
        {
            var item=new Button{Content=label,Background=Ink(fill),Foreground=Ink(ink),FontSize=12,
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,1,0,1),Padding=new Thickness(8,6,8,6)};
            item.Click+=(s,e)=>{if(!closed && !Busy)action();};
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
                var check=PlanButton(done?"\uE73E":"\uECCA",()=>ToggleDone(plan,entry,state),done?"#148569":"#7588A0");
                check.FontFamily=new FontFamily("Segoe MDL2 Assets");check.FontSize=16;
                check.ToolTip=HasIssueReview(plan)?"打开工单验证":done?"重新打开":pending?"验证完成":"标记完成";
                check.IsEnabled=!active && (entry==null || entry.Request==null && entry.Status!="inProgress") && state!="待处理";
                row.Children.Add(check);
            }
            else
            {
                var icon=PlanText(pending?"\uE9D9":active?"\uE768":"\uE7BA",ink,14);
                icon.FontFamily=new FontFamily("Segoe MDL2 Assets");icon.Margin=new Thickness(10,0,12,0);row.Children.Add(icon);
            }
            if(plan!=null && (planTab=="PlanDay" || planTab=="PlanWeek"))
            {
                if(prefs.Archives.Values.Any(a=>plan.Key!=null?a.Matches(plan.Scope,plan.Key):a.Plan==plan.Id))
                {
                    var archive=PlanButton("已归档",()=>OpenArchives(plan.Scope,plan.Key,plan.Key==null?plan:null));
                    DockPanel.SetDock(archive,Dock.Right);row.Children.Add(archive);
                }
                var edit=PlanButton("\uE70F",()=>EditPlan(plan));
                edit.FontFamily=new FontFamily("Segoe MDL2 Assets");edit.ToolTip="编辑任务、日期和验收标准";
                DockPanel.SetDock(edit,Dock.Right);row.Children.Add(edit);
                var star=PlanButton(plan.Star?"\uE735":"\uE734",()=>{plan.Star=!plan.Star;PersistPlan();},plan.Star?"#C08215":"#8090A0");
                star.FontFamily=edit.FontFamily;star.ToolTip=plan.Star?"取消重点":"标为重点";
                DockPanel.SetDock(star,Dock.Right);row.Children.Add(star);
            }
            var go=PlanButton(pending?"去验证":active?"看进度":entry==null && !done?"用 AI 处理":done?"查看":"打开",open,pending?"#6243AB":"#1163AC",pending?"#F0ECFB":"#EFF5FB");
            if(done && entry==null && plan!=null && plan.Key==null && plan.Thread==null)go.Visibility=Visibility.Collapsed;
            DockPanel.SetDock(go,Dock.Right);row.Children.Add(go);
            var words=new StackPanel();
            var headline=PlanText(title,done?"#788497":"#1B2E45",14,!done);
            if(done)headline.TextDecorations=TextDecorations.Strikethrough;
            words.Children.Add(headline);
            var meta=new DockPanel{Margin=new Thickness(0,4,0,0)};
            meta.Children.Add(PlanText(state,ink,11,true));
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
            row.Children.Add(body);
            UI<StackPanel>("PlanRows").Children.Add(new Border{Child=row,BorderBrush=Ink("#E9EDF1"),BorderThickness=new Thickness(0,0,0,1)});
        }
        JiraClient suggestionSource;
        DateTime suggestionTime;
        List<Ticket> suggestions=new List<Ticket>();
        JiraClient PlanAccount()
        {
            Session session;
            return client??(sessions.TryGetValue(Scope(prefs),out session)?session.Client:null);
        }
        static List<Ticket> SuggestForDay(Func<string,IssuePage> search,DateTime day)
        {
            const string mine="assignee = currentUser() AND resolution = Unresolved AND ";
            const string order=" ORDER BY priority DESC, updated DESC";
            var today=day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            var recent=day.AddDays(-13).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            // 两次查询分别取候选，避免高优先级积压项把今天到期的任务挤出第一页。
            var due=search(mine+"duedate = \""+today+"\""+order).Rows;
            var updated=search(mine+"updated >= \""+recent+"\""+order).Rows;
            return due.Concat(updated).Where(t=>!t.Done && (t.Due==today || String.CompareOrdinal(t.Updated,recent)>=0))
                .GroupBy(t=>t.Key).Select(g=>g.First()).ToList();
        }
        async void LoadSuggestions()
        {
            var api=PlanAccount();
            if(!Planning || api==null || closed)return;
            if(suggestionSource==api && suggestionTime.Date==DateTime.Today && DateTime.Now<suggestionTime.AddMinutes(5))return;
            suggestionSource=api;suggestionTime=DateTime.Now;
            suggestions.Clear();
            var notice=new TaskNotice{Kind="today",Scope=api.Scope,Title="Jira 今日任务查询失败"};
            try
            {
                var requested=suggestionTime;
                var page=await System.Threading.Tasks.Task.Run(()=>SuggestForDay(query=>api.Search(query,0,20),requested.Date));
                if(requested!=suggestionTime)return;
                if(closed || api!=suggestionSource || api!=PlanAccount())return;
                ResolveNotice(notice);
                suggestions=page;
                if(Planning && planTab=="PlanDay")RefreshPlans();
            }
            catch(Exception ex)
            {
                if(suggestionSource!=api || closed)return;
                RecordFailure(notice,ex.Message);
            }
        }
        void SuggestedTasks(StackPanel box)
        {
            if(suggestionSource==null || suggestionSource!=PlanAccount() || planTab!="PlanDay")return;
            string scope=suggestionSource.Scope;
            var available=suggestions.Where(t=>!t.Done && !prefs.Plans.Any(p=>p.Scope==scope && p.Key==t.Key)
                && ProgressLabel(scope+"|"+t.Key)=="—").Take(3).ToList();
            if(available.Count==0)return;
            Caption(box,"指派给我    ·    "+ProfileName(scope),"#506783");
            foreach(var ticket in available)
            {
                var row=new DockPanel{Margin=new Thickness(0,4,0,4)};
                var add=PlanButton("加入今天",()=>{
                    if(!prefs.Plans.Any(p=>p.Scope==scope && p.Key==ticket.Key))
                        prefs.Plans.Add(new PlannedTask{Title=ticket.Summary,Key=ticket.Key,Scope=scope,Date=DateTime.Today});
                    PersistPlan();
                },"#1163AC","#EFF5FB");
                DockPanel.SetDock(add,Dock.Right);row.Children.Add(add);
                var read=PlanButton(ticket.Key+"    "+ticket.Summary,()=>OpenPlanned(new PlannedTask{Title=ticket.Summary,Scope=scope,Key=ticket.Key},null));
                var details=new StackPanel();
                details.Children.Add(PlanText(ticket.Summary,"#20334C",13,true));
                bool today=ticket.Due==DateTime.Today.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
                string reason=today?"今天到期":String.IsNullOrEmpty(ticket.Updated)?"":ticket.Updated.Split(' ')[0]+" 更新";
                details.Children.Add(PlanText(ticket.Key+"     ·     "+ticket.Priority+"     ·     "+reason,today?"#A35212":"#657891",11));
                read.Content=details;read.HorizontalContentAlignment=HorizontalAlignment.Stretch;read.ToolTip=ticket.Summary;
                row.Children.Add(read);box.Children.Add(row);
            }
        }
        void RefreshPlans()
        {
            BindPlanReview();
            var today=DateTime.Today;
            if(planToday!=today)
            {
                if(week==Monday(planToday)){week=Monday(today);dayFilter=null;}
                planToday=today;
                LoadSuggestions();
                if(editing==null && Box("PlanTitle").Text=="")PlanDate.SelectedDate=DefaultDate();
            }
            var plans=prefs.Plans.Select(p=>new{Task=p,Entry=PlanEntry(p)})
                .Select(p=>new{Task=p.Task,Entry=p.Entry,State=PlanState(p.Task,p.Entry)}).ToList();
            var day=plans.Where(p=>p.Task.Date==today || p.Task.Date<today && p.State!="已完成").ToList();
            Label("PlannerCount").Text="今天 "+day.Count(p=>p.State!="已完成");
            if(!Planning)return;
            bool weekly=planTab=="PlanWeek",scheduled=weekly || planTab=="PlanDay";
            var weekPlans=plans.Where(p=>p.Task.Date>=week && p.Task.Date<week.AddDays(7)).ToList();
            var visible=weekly?weekPlans.Where(p=>dayFilter==null || p.Task.Date==dayFilter).ToList():day;
            long now=Store.Now;
            var running=latest.Where(e=>e.Category(now)==Group.Running).ToList();
            var waiting=latest.Where(e=>e.Category(now)==Group.Review).ToList();
            var pending=latest.Where(e=>e.PendingVerification).ToList();
            var names=new[]{"今天  "+day.Count(p=>p.State!="已完成"),"周计划", "执行中  "+running.Count,"待处理  "+waiting.Count,"待验证  "+pending.Count};
            for(int i=0;i<planTabs.Length;i++)
            {
                var button=Btn(planTabs[i]);button.Content=names[i];button.Tag=planTabs[i]==planTab?"Active":null;
            }
            Label("PlanHeading").Text=weekly?"每周计划":scheduled?"今天":planTab=="PlanRun"?"正在执行":planTab=="PlanReply"?"需要我处理":"等待验证";
            Label("PlanSummary").Text=today.ToString("M 月 d 日  dddd",CultureInfo.GetCultureInfo("zh-CN"))+
                (scheduled?(visible.Count==0?"":"     ·     已完成 "+visible.Count(p=>p.State=="已完成")+" / "+visible.Count):"     ·     全部项目");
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
                foreach(var e in planTab=="PlanRun"?running:planTab=="PlanReply"?waiting:pending)
                    PlanRow(prefs.Plans.FirstOrDefault(p=>p.Key==null && p.Thread==e.Id),e,e.PendingVerification?"待验证":e.Request??e.Label(now));
            }
            SuggestedTasks(box);
            if(box.Children.Count==0)
            {
                var hint=PlanText(scheduled?"暂无安排，可直接添加任务或从 Jira 选择。":"当前没有这类任务", "#71839A",13);
                hint.Margin=new Thickness(4,32,0,0);hint.HorizontalAlignment=HorizontalAlignment.Center;
                box.Children.Add(hint);
            }
        }
    }
}
