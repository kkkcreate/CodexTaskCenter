using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TaskCenter
{
    sealed class PlanSource
    {
        public string Id,Name;
        internal string Title {get{return String.IsNullOrEmpty(Id)?"我的未完成":Name;}}
    }

    sealed partial class JiraBoard
    {
        sealed class SuggestionGroup
        {
            internal string Title,Ink,Query;
            internal int Offset,Total;
            internal bool Expanded,Loading,AssignedThisWeek;
            internal readonly List<Ticket> Tickets=new List<Ticket>();
            internal bool More {get{return Offset<Total;}}
            internal void Append(IssuePage page)
            {
                Offset=page.Offset+page.Rows.Count;
                Total=page.Total;
                Tickets.AddRange(page.Rows);
            }
        }

        JiraClient suggestionSource;
        DateTime suggestionTime;
        string suggestionId;
        int suggestionGeneration;
        SuggestionGroup[] suggestions;
        bool suggestionLoading,suggestionFailed;
        PlanSource SuggestionFilter(string scope)
        {
            PlanSource rule;
            return scope!=null && prefs.PlanSources.TryGetValue(scope,out rule) && rule!=null?rule:new PlanSource();
        }
        static SuggestionGroup[] DailyGroups(PlanSource source,DateTime day)
        {
            // 使用收藏编号引用服务器当前条件，避免将收藏中的排序和嵌套条件拼进日期表达式。
            const string mine="assignee = currentUser()";
            string condition=mine;
            if(!String.IsNullOrEmpty(source.Id))
            {
                if(!source.Id.All(c=>c>='0' && c<='9'))throw new ArgumentException("请重新选择 Jira 收藏。");
                condition="filter = "+source.Id;
            }
            string common=condition+" AND resolution = Unresolved AND statusCategory != Done AND ";
            string date="\""+day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+"\"";
            string monday="\""+Monday(day).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+" 00:00\"";
            // 新建时直接指派可能没有变更记录。历史条件只查经办人变化，与当前本人取交集，兼容不允许在 TO 后写函数的 Jira。
            string assigned=(condition==mine?"":mine+" AND ")+"((created >= "+monday+" AND created <= now()) OR assignee CHANGED DURING ("+monday+", now()))";
            return new[]{
                new SuggestionGroup{Title="已逾期",Ink="#B93428",Query=common+"duedate < "+date+" ORDER BY duedate ASC, priority DESC, key DESC"},
                new SuggestionGroup{Title="今天到期",Ink="#AB5700",Query=common+"duedate = "+date+" ORDER BY priority DESC, updated DESC, key DESC"},
                new SuggestionGroup{Title="推荐处理",Ink="#185EA9",AssignedThisWeek=true,
                    Query=common+assigned+" AND (duedate IS EMPTY OR duedate > "+date+") ORDER BY priority DESC, key DESC"}
            };
        }
        void UpdateSuggestionButton(Button button,string scope)
        {
            var source=SuggestionFilter(scope);
            var content=new DockPanel();
            var arrow=new System.Windows.Shapes.Path{Style=(Style)Root.FindResource("DropArrow"),Margin=new Thickness(8,0,0,0)};
            DockPanel.SetDock(arrow,Dock.Right);content.Children.Add(arrow);
            content.Children.Add(PlanText(source.Title,"#254875",13));
            button.Content=content;
            button.ToolTip=ProfileName(scope)+" · "+source.Title+"\n切换今日推荐来源，仅影响本机计划";
        }
        void SetSuggestionFilter(string scope,PlanSource source)
        {
            var previous=SuggestionFilter(scope);
            if(previous.Id==source.Id && previous.Title==source.Title)return;
            if(source.Id==null)prefs.PlanSources.Remove(scope);else prefs.PlanSources[scope]=source;
            try{prefs.Save(prefsFile);}
            catch(Exception ex)
            {
                if(previous.Id==null)prefs.PlanSources.Remove(scope);else prefs.PlanSources[scope]=previous;
                Fail(ex);return;
            }
            if(scope==presetScope)UpdateSuggestionButton(Btn("RecommendationFilter"),scope);
            if(suggestionSource!=null && suggestionSource.Scope==scope)suggestionTime=DateTime.MinValue;
            if(Planning && planTab=="PlanDay"){LoadSuggestions();RefreshSuggestions();}
        }
        async void ChooseSuggestionFilter(Button button,string scope)
        {
            if(scope==null || closed)return;
            Session session;
            var api=client!=null && client.Scope==scope?client:sessions.TryGetValue(scope,out session)?session.Client:null;
            var selectedId=SuggestionFilter(scope).Id;
            var menu=new ContextMenu{PlacementTarget=button,Placement=PlacementMode.Bottom,VerticalOffset=4,
                MinWidth=Math.Max(button.ActualWidth,218),Style=(Style)Root.FindResource("workflowMenu")};
            Action<PlanSource> add=option=>{
                var item=new MenuItem{Header=PlanText(option.Title,"#203652",13),IsChecked=selectedId==option.Id,
                    Style=(Style)Root.FindResource("fieldChoice")};
                item.Click+=(sender,args)=>{
                    menu.IsOpen=false;
                    if(!closed && (settings?presetScope:PlanAccount()==null?null:PlanAccount().Scope)==scope)
                        SetSuggestionFilter(scope,option);
                };
                menu.Items.Add(item);
            };
            add(new PlanSource());
            var state=PlanText(api==null?"登录此账号后可选择 Jira 收藏":"正在读取 Jira 收藏…","#64768A",12);
            state.Margin=new Thickness(0,2,0,2);
            var label=new MenuItem{Header=state,IsEnabled=false,Style=(Style)Root.FindResource("workflowItems")};
            menu.Items.Add(label);
            DropMenu.Toggle(menu);
            if(api==null || !menu.IsOpen)return;
            try
            {
                var list=await Task.Run(()=>api.Favourites().Where(f=>f.Owned).ToList());
                if(closed || !menu.IsOpen)return;
                if(list.Count==0){state.Text="暂无个人筛选器";return;}
                menu.Items.Remove(label);
                menu.Items.Add(new Separator());
                foreach(var filter in list)add(new PlanSource{Id=filter.RemoteId,Name=filter.Name.TrimStart('★',' ')});
            }
            catch(Exception ex){state.Text="重新展开可重试";ReportError("加载收藏筛选器失败",ex);}
        }
        async void LoadSuggestions(bool refresh=false)
        {
            var api=PlanAccount();
            if(!Planning || api==null || closed || planTab!="PlanDay")return;
            var source=SuggestionFilter(api.Scope);
            var now=DateTime.Now;
            if(!refresh && api==suggestionSource && source.Id==suggestionId &&
                suggestionTime.Date==now.Date && now<suggestionTime.AddMinutes(5))return;
            bool retain=suggestionSource==api && suggestionId==source.Id && suggestionTime.Date==now.Date;
            if(!retain)suggestions=null;
            suggestionSource=api;suggestionTime=now;suggestionId=source.Id;
            int version=++suggestionGeneration;
            suggestionFailed=false;suggestionLoading=true;
            var notice=new TaskNotice{Kind="today",Scope=api.Scope,Title="Jira 今日推荐查询失败"};
            using(refresh?Track("正在刷新今日推荐"):null)
            try
            {
                var groups=DailyGroups(source,now.Date);
                var pages=await Task.WhenAll(groups.Select(group=>Task.Run(()=>api.Search(group.Query,0,50))));
                if(closed || version!=suggestionGeneration || api!=PlanAccount())return;
                if(now.Date!=DateTime.Today){LoadSuggestions();return;}
                for(int i=0;i<groups.Length;i++)
                {
                    groups[i].Append(pages[i]);
                    groups[i].Expanded=retain && suggestions!=null && suggestions[i].Expanded;
                }
                suggestions=groups;
                ResolveNotice(notice);
                if(refresh && (!Planning || planTab!="PlanDay"))ReportResult("今日推荐已更新");
            }
            catch(Exception ex)
            {
                if(closed || version!=suggestionGeneration || api!=PlanAccount())return;
                suggestionFailed=true;RecordFailure(notice,ErrorReason(ex));
            }
            finally
            {
                if(version==suggestionGeneration)
                {
                    suggestionLoading=false;
                    RefreshSuggestions();
                }
            }
        }
        async void MoreSuggestions(SuggestionGroup group)
        {
            if(group.Loading || !group.More || suggestionLoading)return;
            var api=suggestionSource;
            if(api==null || api!=PlanAccount() || suggestions==null || !suggestions.Contains(group))return;
            if(suggestionTime.Date!=DateTime.Today){LoadSuggestions();RefreshSuggestions();return;}
            var notice=new TaskNotice{Kind="today",Scope=api.Scope,Title="加载更多推荐失败"};
            group.Loading=true;RefreshSuggestions();
            using(Track("正在加载更多推荐"))
            try
            {
                var page=await Task.Run(()=>api.Search(group.Query,group.Offset,50));
                if(closed || api!=PlanAccount() || suggestions==null || !suggestions.Contains(group))return;
                if(suggestionTime.Date!=DateTime.Today){LoadSuggestions();return;}
                group.Append(page);group.Expanded=true;ResolveNotice(notice);
            }
            catch(Exception ex)
            {
                if(!closed && api==PlanAccount() && suggestions!=null && suggestions.Contains(group))RecordFailure(notice,ErrorReason(ex));
            }
            finally
            {
                group.Loading=false;
                RefreshSuggestions();
            }
        }
        static bool StaleLowPriority(Ticket ticket,DateTime day)
        {
            int level=PriorityLevel(ticket.Priority);
            if(level!=3 && level!=4)return false;
            // 仅收起久远的低优先级推荐。已安排的任务和工单列表仍保留原记录。
            string value=!String.IsNullOrWhiteSpace(ticket.Due)?ticket.Due:
                !String.IsNullOrWhiteSpace(ticket.Updated)?ticket.Updated:ticket.Created;
            DateTime date;
            return !String.IsNullOrWhiteSpace(value) && DateTime.TryParseExact(value.Split(' ')[0],"yyyy-MM-dd",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out date) && date<day.Date.AddDays(-30);
        }
        bool CanSuggest(SuggestionGroup group,Ticket ticket)
        {
            string scope=suggestionSource.Scope;
            if(String.IsNullOrEmpty(ticket.Key) || ticket.Done || PlannedTask.AssignedElsewhere(suggestionSource,ticket) ||
               prefs.DevelopmentComplete(scope,ticket.StatusId,ticket.Status,ticket.Done))return false;
            string id=scope+"|"+ticket.Key;
            if(!group.AssignedThisWeek)return !StaleLowPriority(ticket,DateTime.Today) && ProgressLabel(id)=="—";
            // 服务器按当前用户筛选。明确未分配的不能推荐，重新指派给本人的新结果优先于缓存的转交记录。
            if(ticket.AssignmentKnown?String.IsNullOrWhiteSpace(ticket.AssigneeId):prefs.Transferred(id))return false;
            return String.IsNullOrEmpty(ticket.ResolutionId) && String.IsNullOrEmpty(ticket.Resolution) &&
                PlannedTask.Stage(ticket.Status,ticket.Done)!=JiraStage.Closed && ProgressLabel(id)!="已完成";
        }
        List<Ticket> SuggestionTickets(SuggestionGroup group,HashSet<string> seen)
        {
            var rows=group.Tickets.Where(t=>CanSuggest(group,t) && seen.Add(t.Key)).ToList();
            // 服务端已按站点的优先级分页。已知等级在合并多页后稳定排序，自定义等级保留 Jira 的顺序。
            if(group.AssignedThisWeek && rows.All(t=>String.IsNullOrWhiteSpace(t.Priority) || PriorityLevel(t.Priority)<5))
                return rows.OrderBy(t=>PriorityLevel(t.Priority)).ToList();
            return rows;
        }
        StackPanel suggestionRows;
        void RefreshSuggestions()
        {
            var box=suggestionRows;
            if(closed || !Planning || planTab!="PlanDay" || box==null)return;
            box.Children.Clear();
            if(suggestionSource==null || suggestionSource!=PlanAccount())
            {
                if(UI<StackPanel>("PlanRows").Children.Count==1)
                {
                    var hint=PlanText("暂无安排，可直接添加任务或从 Jira 选择。","#71839A",13);
                    hint.Margin=new Thickness(4,32,0,0);hint.HorizontalAlignment=HorizontalAlignment.Center;
                    box.Children.Add(hint);
                }
                return;
            }
            if(suggestionTime.Date!=DateTime.Today)LoadSuggestions();
            string scope=suggestionSource.Scope;
            var header=new DockPanel{Margin=new Thickness(4,0,0,4)};
            var reload=PlanButton("",()=>{SyncPlanAssignees(true);LoadSuggestions(true);RefreshSuggestions();});
            reload.IsEnabled=!suggestionLoading;reload.Content=ActionIcons.Icon(ActionIcons.Refresh,reload.Foreground);reload.Padding=new Thickness(0);
            reload.ToolTip="刷新推荐";reload.Width=30;reload.Height=30;
            System.Windows.Automation.AutomationProperties.SetName(reload,"刷新推荐");
            DockPanel.SetDock(reload,Dock.Right);header.Children.Add(reload);
            Button source=null;
            source=PlanButton("",()=>ChooseSuggestionFilter(source,scope),"#254875","#F2F6FC");
            source.MaxWidth=230;source.Height=30;
            UpdateSuggestionButton(source,scope);
            System.Windows.Automation.AutomationProperties.SetName(source,"切换今日推荐来源");
            DockPanel.SetDock(source,Dock.Right);header.Children.Add(source);
            var title=PlanText("今日推荐","#162C45",16,true);
            DockPanel.SetDock(title,Dock.Left);header.Children.Add(title);
            var account=PlanText(ProfileName(scope),"#63758C",12);
            account.Margin=new Thickness(10,1,8,0);header.Children.Add(account);
            box.Children.Add(new Border{BorderThickness=new Thickness(0,1,0,0),BorderBrush=Ink("#E2E9F1"),
                Padding=new Thickness(0,15,0,0),Margin=new Thickness(0,14,0,0),Child=header});
            if(suggestions==null)return;
            var seen=new HashSet<string>(prefs.Plans.Where(p=>p.Scope==scope).Select(p=>p.Key),StringComparer.OrdinalIgnoreCase);
            bool any=false;
            foreach(var group in suggestions)
            {
                var rows=SuggestionTickets(group,seen);
                if(rows.Count==0 && !group.More)continue;
                any=true;
                var sub=new DockPanel{Margin=new Thickness(5,9,0,2),MinHeight=26};
                if(rows.Count>3)
                {
                    var toggle=PlanButton(group.Expanded?"收起":"展开其余 "+(rows.Count-3)+" 条",()=>{
                        group.Expanded=!group.Expanded;RefreshSuggestions();
                    },"#406385");
                    toggle.Padding=new Thickness(9,4,9,4);
                    DockPanel.SetDock(toggle,Dock.Right);sub.Children.Add(toggle);
                }
                var label=PlanText(group.Title+"   "+(group.More?"已加载 ":"")+rows.Count,group.Ink,13,true);
                if(group.AssignedThisWeek)label.ToolTip="本周一以来指派给我、未完成且未加入计划的工单，按优先级从高到低排列。";
                sub.Children.Add(label);box.Children.Add(sub);
                foreach(var ticket in rows.Take(group.Expanded?rows.Count:3))SuggestionRow(box,scope,ticket,group);
                if(group.More && (group.Expanded || rows.Count<=3))
                {
                    var more=PlanButton("加载更多"+group.Title,()=>MoreSuggestions(group),"#0866B9");
                    more.HorizontalAlignment=HorizontalAlignment.Left;more.IsEnabled=!group.Loading && !suggestionLoading;
                    box.Children.Add(more);
                }
            }
            if(!any && !suggestionFailed && !suggestionLoading)
            {
                var empty=PlanText("当前来源没有可加入计划的工单","#64768A",13);
                empty.Margin=new Thickness(5,10,0,6);box.Children.Add(empty);
            }
        }
        void SuggestionRow(StackPanel box,string scope,Ticket ticket,SuggestionGroup group)
        {
            var row=new DockPanel{Margin=new Thickness(0,1,0,1)};
            var add=PlanButton("加入今天",()=>{
                if(suggestionSource==null || suggestionSource!=PlanAccount() || scope!=suggestionSource.Scope ||
                   suggestions==null || !suggestions.Contains(group) || suggestionTime.Date!=DateTime.Today ||
                   !CanSuggest(group,ticket) || prefs.Plans.Any(p=>p.Scope==scope && p.Key==ticket.Key))return;
                prefs.Plans.Add(PlannedTask.ForTicket(suggestionSource,ticket,DateTime.Today));
                PersistPlan();
            },"#075EAF","#EFF5FB");
            DockPanel.SetDock(add,Dock.Right);row.Children.Add(add);
            var read=PlanButton(ticket.Key,()=>OpenPlanned(new PlannedTask{Title=ticket.Summary,Scope=scope,Key=ticket.Key},null));
            var details=new StackPanel();
            details.Children.Add(PlanText(ticket.Summary,"#20334C",13,true));
            var meta=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,4,0,0)};
            meta.Children.Add(PlanText(ticket.Key+"     ","#657891",11));
            if(!String.IsNullOrEmpty(ticket.Priority))
            {
                meta.Children.Add(new ContentPresenter{Content=new Choice{Name=ticket.Priority},ContentTemplate=(DataTemplate)Root.FindResource("PriorityIcon"),VerticalAlignment=VerticalAlignment.Center});
                meta.Children.Add(PlanText("  "+ticket.Priority+"     ","#657891",11));
            }
            if(group.AssignedThisWeek)
            {
                // 窄窗口按字段换行，优先级图标和文字始终放在一起。
                var line=new WrapPanel{Margin=meta.Margin};
                meta.Margin=new Thickness();
                line.Children.Add(meta);
                line.Children.Add(PlanText("本周指派给我",group.Ink,11));
                if(!String.IsNullOrEmpty(ticket.Due))line.Children.Add(PlanText("   "+ticket.Due+" 到期",group.Ink,11));
                details.Children.Add(line);
            }
            else
            {
                string reason=ticket.Due==DateTime.Today.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)?"今天到期":ticket.Due+" 到期";
                meta.Children.Add(PlanText(reason,group.Ink,11));
                details.Children.Add(meta);
            }
            read.Content=details;read.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            read.ToolTip=ticket.Key+"  "+ticket.Summary;
            row.Children.Add(read);box.Children.Add(row);
        }
    }
}
