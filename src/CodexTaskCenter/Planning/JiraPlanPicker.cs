using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        // 弹窗独立保存查询、分页和跨页选择，不改动工作台上正在查看的工单。
        readonly Dictionary<string,Ticket> picked=new Dictionary<string,Ticket>();
        readonly List<IssuePlanCell> pickRows=new List<IssuePlanCell>();
        readonly CheckBox pickAll=new CheckBox{ToolTip="选择当前页",VerticalAlignment=VerticalAlignment.Center};
        JiraClient pickApi;
        IssueFilter pickQuery;
        readonly List<IssueFilter> pickPresets=new List<IssueFilter>();
        IssuePage pickPage;
        int pickSize,pickVersion;
        bool pickLoading,pickUpdating;
        Action retryPick;
        bool Picking {get{return UI<Grid>("PlanPickerLayer").Visibility==Visibility.Visible;}}
        ListView PickTable {get{return UI<ListView>("PickTable");}}
        ComboBox PickFilter {get{return UI<ComboBox>("PickFilter");}}
        DatePicker PickDate {get{return UI<DatePicker>("PickDate");}}
        bool PickErrorVisible {get{return UI<Border>("PickError").Visibility==Visibility.Visible;}}
        int savedVersion;

        void SetupPlanPicker()
        {
            Btn("PlanJira").Click+=async(s,e)=>await OpenPlanPicker();
            Btn("PickCancel").Click+=(s,e)=>ClosePlanPicker();
            Btn("PickClose").Click+=(s,e)=>ClosePlanPicker();
            Btn("PickAdd").Click+=(s,e)=>AddPicked();
            Btn("PickRetry").Click+=(s,e)=>{if(retryPick!=null)retryPick();};
            Btn("PickDismiss").Click+=(s,e)=>DismissPickError();
            Btn("PickClear").Click+=(s,e)=>{picked.Clear();SelectPage(false);};
            pickAll.Click+=(s,e)=>SelectPage(pickAll.IsChecked==true);
            UI<Grid>("PlanPickerLayer").KeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;if(PickErrorVisible)DismissPickError();else ClosePlanPicker();}
                if(e.Key==Key.N && Keyboard.Modifiers==ModifierKeys.Control)e.Handled=true;
            };
            SetupBasic("Pick",()=>pickApi);
            PickFilter.SelectionChanged+=async(s,e)=>{
                var next=PickFilter.SelectedItem as IssueFilter;
                if(!Picking || pickUpdating || next==null || pickApi==null)return;
                await LoadPickPage(next,0,pickSize,true);
            };
            Btn("PickReset").Click+=async(s,e)=>{
                if(pickApi!=null)await LoadPickPage(IssueFilter.Defaults().Last(),0,pickSize,true);
            };
            Btn("PickBasicSearch").Click+=async(s,e)=>await SearchPick();
            Box("PickFilterText").KeyDown+=async(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;await SearchPick();}};
            var size=UI<ComboBox>("PickRowsPerPage");
            size.ItemsSource=PageSizes;
            size.SelectionChanged+=async(s,e)=>{
                if(!pickUpdating && Picking && pickQuery!=null && size.SelectedItem!=null)
                    await LoadPickPage(pickQuery,0,(int)size.SelectedItem);
            };
            Btn("PickTablePrev").Click+=async(s,e)=>{if(pickPage!=null)await LoadPickPage(pickQuery,Math.Max(0,pickPage.Offset-pickPage.Limit),pickSize);};
            Btn("PickTableNext").Click+=async(s,e)=>{if(pickPage!=null)await LoadPickPage(pickQuery,pickPage.Offset+pickPage.Rows.Count,pickSize);};
        }
        void SetupPickTable()
        {
            var table=PickTable;
            var source=UI<ListView>("IssueTable");
            table.Background=source.Background;
            pickAll.Style=(Style)Root.FindResource("PickCheck");
            var rows=new Style(typeof(ListViewItem),source.ItemContainerStyle);
            var marked=new MultiDataTrigger();
            marked.Conditions.Add(new Condition(new System.Windows.Data.Binding("Plan.Selected"),true));
            marked.Conditions.Add(new Condition(new System.Windows.Data.Binding("Plan.Available"),true));
            marked.Setters.Add(new Setter(Control.BackgroundProperty,Ink("#EAF3FE")));
            rows.Triggers.Add(marked);table.ItemContainerStyle=rows;
            table.Resources[typeof(GridViewColumnHeader)]=source.Resources[typeof(GridViewColumnHeader)];
            var grid=new GridView{AllowsColumnReorder=true};
            grid.Columns.Add(new GridViewColumn{Header=pickAll,CellTemplate=(DataTemplate)Root.FindResource("PickBox"),Width=42});
            foreach(var c in ((GridView)source.View).Columns)
            {
                string title=ColumnName(c);
                if(title=="操作")continue;
                grid.Columns.Add(new GridViewColumn{Header=title,Width=c.Width,DisplayMemberBinding=c.DisplayMemberBinding,CellTemplate=c.CellTemplate});
            }
            table.View=grid;
            SetSortHeaders(table,async field=>{
                if(pickQuery==null)return;
                await LoadPickPage(pickQuery.SortBy(field),0,pickSize);
            });
            SetupIssueColumns(table);
            SetupTableDrag(table,(from,to)=>{
                MoveRow(pickPage.Rows,from,to);
                MoveRow(pickRows,from,to);
                pickerOrder.Save(pickPage.Offset,pickPage.Rows);
            },index=>{
                if(index<0 || index>=pickRows.Count)return;
                var cell=pickRows[index];cell.Selected=!cell.Selected;
                table.SelectedIndex=-1;
            });
            table.AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                var button=e.OriginalSource as Button;
                if(button==null || button.Name!="IssueSummary")return;
                var row=pickRows.FirstOrDefault(c=>c.Ticket.Key==(string)button.Tag);
                if(row!=null)row.Selected=!row.Selected;
                table.SelectedIndex=-1;
                e.Handled=true;
            }));
        }
        async Task SearchPick()
        {
            if(pickApi==null)return;
            try{await LoadPickPage(BuildBasic("Pick"),0,pickSize);}
            catch(Exception ex){PickFailure(ex.Message,null);}
        }
        void ClosePlanPicker()
        {
            pickVersion++;savedVersion++;pickLoading=false;retryPick=null;
            Show("PlanPickerLayer",false);
            UI<DockPanel>("MainArea").IsEnabled=true;UI<Border>("Sidebar").IsEnabled=true;
            PickTable.ItemsSource=null;pickRows.Clear();picked.Clear();
            pickPage=null;pickQuery=null;pickApi=null;
            Btn("PlanJira").Focus();
        }
        async Task OpenPlanPicker()
        {
            if(PickTable.View==null)SetupPickTable();
            if(!Picking)
            {
                Show("PlanPickerLayer",true);
                UI<DockPanel>("MainArea").IsEnabled=false;UI<Border>("Sidebar").IsEnabled=false;
                PickDate.SelectedDate=editing==null?PlanDate.SelectedDate??DefaultDate():DefaultDate();
                ResetBasic("Pick");
                BasicPage("Pick",new Ticket[0]);
                Show("PickSavedBar",false);
                UI<WrapPanel>("PickSaved").Children.Clear();
                pickPresets.Clear();PickFilter.ItemsSource=null;
                Label("PickAccount").Text="";
                DrawPager("Pick",0,RequestedSize,0,0,RequestedSize,start=>{});
                Box("PickFilterText").Focus();
            }
            int version=++pickVersion;
            SetPickLoading(true);
            try
            {
                pickApi=PlanAccount();
                if(pickApi==null)
                {
                    if(!prefs.AutoLogin || String.IsNullOrEmpty(prefs.Secret))
                    {
                        PickFailure("请先登录 Jira 账号。",()=>{ClosePlanPicker();OpenLogin();},"登录 Jira");
                        return;
                    }
                    var api=new JiraClient(prefs.Site,prefs.User,prefs.Password());
                    await Task.Run(()=>api.Login());
                    if(version!=pickVersion || closed)return;
                    if(!sessions.ContainsKey(api.Scope))sessions[api.Scope]=new Session{Client=api};
                    pickApi=sessions[api.Scope].Client;
                }
                Label("PickAccount").Text=ProfileName(pickApi.Scope);
                pickSize=RequestedSize;
                await Task.WhenAll(LoadSavedFilters(),LoadPickPage(IssueFilter.Defaults().First(),0,pickSize));
            }
            catch(Exception ex)
            {
                if(version==pickVersion && !closed)PickFailure(ex.Message,async()=>await OpenPlanPicker());
            }
        }
        async Task LoadSavedFilters()
        {
            int version=++savedVersion;
            var api=pickApi;
            var saved=api==client?favourites.ToList():new List<IssueFilter>();
            string error=null;
            try{saved=await Task.Run(()=>api.Favourites());}
            catch(Exception ex){error=ex.Message;}
            if(closed || version!=savedVersion || api!=pickApi || !Picking)return;
            saved.RemoveAll(f=>!f.Owned);
            var strip=UI<WrapPanel>("PickSaved");
            strip.Children.Clear();
            foreach(var f in saved)
            {
                var button=new Button{Content=new TextBlock{Text=f.Name.Replace("★  ",""),TextTrimming=TextTrimming.CharacterEllipsis},
                    MaxWidth=164,ToolTip=f.ToString(),Tag=f,Padding=new Thickness(10,4,10,4),FontSize=12};
                button.Click+=async(s,e)=>await LoadPickPage(f,0,pickSize,true);
                strip.Children.Add(button);
            }
            if(error!=null)
            {
                var retry=new Button{Content="重新获取筛选器",ToolTip=error,Foreground=Ink("#AD421E")};
                retry.Click+=async(s,e)=>{retry.IsEnabled=false;await LoadSavedFilters();};
                strip.Children.Add(retry);
            }
            Show("PickSavedBar",strip.Children.Count>0);
            pickUpdating=true;
            try
            {
                pickPresets.Clear();pickPresets.AddRange(saved);
                SelectPickFilter();
            }
            finally{pickUpdating=false;}
        }
        void SelectPickFilter()
        {
            var list=pickPresets.ToList();
            var basis=pickQuery==null?null:pickQuery.Saved;
            var selectedFilter=basis==null?null:list.FirstOrDefault(f=>f.RemoteId==basis.RemoteId);
            System.Windows.Automation.AutomationProperties.SetHelpText(PickFilter,list.Count==0?"暂无已保存的筛选器":"选择筛选器");
            PickFilter.IsEnabled=list.Count>0;
            PickFilter.ItemsSource=list;
            PickFilter.SelectedItem=selectedFilter;
            foreach(var b in UI<WrapPanel>("PickSaved").Children.OfType<Button>().Where(b=>b.Tag!=null))
            {
                var saved=selectedFilter==null?null:selectedFilter.Saved;
                var preset=(IssueFilter)b.Tag;
                bool active=saved!=null && saved.Name==preset.Name && saved.Scope==preset.Scope && saved.Jql==preset.Jql;
                b.Background=Ink(active?"#DDEEFF":"#F1F4F8");
                b.Foreground=Ink(active?"#055DB1":"#334964");
                b.FontWeight=active?FontWeights.SemiBold:FontWeights.Normal;
            }
        }
        void DismissPickError()
        {
            retryPick=null;Show("PickError",false);
            Show("PickEmpty",pickPage!=null && pickRows.Count==0);
            if(pickApi==null){ClosePlanPicker();return;}
            UpdatePickCount();
            Box("PickFilterText").Focus();
        }
        void SetPickLoading(bool loading)
        {
            pickLoading=loading;
            Show("PickLoading",loading);Show("PickError",false);Show("PickEmpty",false);
            if(loading)retryPick=null;
            UpdatePickCount();
        }
        void PickFailure(string reason,Action retry,string button="重试")
        {
            SetPickLoading(false);
            Label("PickReason").Text=reason;Btn("PickRetry").Content=button;
            Show("PickRetry",retry!=null);retryPick=retry;
            Show("PickError",true);
            Btn("PickAdd").IsEnabled=false;
            Btn("PickDismiss").Focus();
        }
        async Task LoadPickPage(IssueFilter query,int start,int size,bool reset=false)
        {
            int version=++pickVersion;
            var api=pickApi;
            if(api==null)return;
            SetPickLoading(true);
            try
            {
                var fields=reset && query.Saved==query?SavedSearch.Read(api,query.Jql):null;
                var page=await Task.Run(()=>api.Search(query.Jql,start,size));
                if(fields!=null)query.Fields=await fields;
                if(version!=pickVersion || closed)return;
                UpdatePlanAssignees(api,page.Rows);
                pickerOrder.Apply(api.Scope,query.Jql,size,page);
                pickPage=page;pickSize=size;pickQuery=query;
                if(reset)ApplySavedFields("Pick",query);
                var table=PickTable;
                // 小页直接测量全部行，避免显示收藏栏后虚拟化面板沿用旧的滚动宽度。
                ScrollViewer.SetCanContentScroll(table,page.Rows.Count>10);
                MarkOrder(table,query);pickRows.Clear();
                table.ItemsSource=new System.Collections.ObjectModel.ObservableCollection<object>(page.Rows.Select(ticket=>{
                    var progress=new IssueProgress();
                    progress.Set(ProgressLabel(api.Scope+"|"+ticket.Key));
                    return IssueRow(ticket,progress,PlanCell(ticket,api.Scope,true));
                }));
                FitStatus(table,page.Rows);
                if(table.Items.Count>0)table.ScrollIntoView(table.Items[0]);
                BasicPage("Pick",page.Rows);
                pickUpdating=true;
                try
                {
                    SelectPickFilter();
                    DrawPager("Pick",page.Offset,Math.Max(1,page.Limit),page.Total,page.Rows.Count,size,async index=>await LoadPickPage(query,index,size));
                }
                finally{pickUpdating=false;}
                SetPickLoading(false);Show("PickEmpty",page.Rows.Count==0);
            }
            catch(Exception ex)
            {
                if(version!=pickVersion || closed)return;
                pickUpdating=true;
                try
                {
                    UI<ComboBox>("PickRowsPerPage").SelectedItem=pickSize;
                    SelectPickFilter();
                }
                finally{pickUpdating=false;}
                PickFailure(ex.Message,async()=>await LoadPickPage(query,start,size,reset));
            }
        }
        void SelectPage(bool value)
        {
            pickUpdating=true;
            try{foreach(var cell in pickRows)cell.Selected=value;}
            finally{pickUpdating=false;}
            UpdatePickCount();
        }
        void ChangePick(IssuePlanCell cell)
        {
            if(cell.Selected)picked[cell.Ticket.Key]=cell.Ticket;
            else picked.Remove(cell.Ticket.Key);
            if(!pickUpdating)UpdatePickCount();
        }
        void UpdatePickCount()
        {
            int count=pickRows.Count(c=>c.Available);
            int marked=pickRows.Count(c=>c.Available && c.Selected);
            pickAll.IsEnabled=count>0;
            pickAll.IsChecked=marked==0?false:marked==count?true:(bool?)null;
            Label("PickCount").Text="已选 "+picked.Count+" 项";
            Show("PickClear",picked.Count>0);
            Btn("PickAdd").IsEnabled=!pickLoading && !PickErrorVisible && picked.Count>0;
        }
        void AddPicked()
        {
            if(!Picking || pickApi==null || pickLoading || !PickDate.SelectedDate.HasValue || picked.Count==0)return;
            DateTime date=PickDate.SelectedDate.Value;
            var plans=picked.Values.Where(t=>!prefs.Plans.Any(p=>p.Key==t.Key && p.Scope==pickApi.Scope))
                .Select(t=>PlannedTask.ForTicket(pickApi,t,date)).ToList();
            prefs.Plans.AddRange(plans);
            try{prefs.Save(prefsFile);}
            catch(Exception ex)
            {
                foreach(var plan in plans)prefs.Plans.Remove(plan);
                PickFailure(ex.Message,AddPicked);return;
            }
            ClosePlanPicker();
            if(planTab=="PlanWeek" || date!=DateTime.Today)
            {
                planTab="PlanWeek";week=Monday(date);
                if(dayFilter.HasValue)dayFilter=date;
            }
            if(editing==null && Box("PlanTitle").Text=="")PlanDate.SelectedDate=DefaultDate();
            PlansSaved();
        }
    }
}
