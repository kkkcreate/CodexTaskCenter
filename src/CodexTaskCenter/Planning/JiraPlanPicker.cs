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
        IssuePage pickPage;
        int pickSize,pickVersion;
        bool pickLoading,pickUpdating;
        Action retryPick;
        bool Picking {get{return UI<Grid>("PlanPickerLayer").Visibility==Visibility.Visible;}}
        ListView PickTable {get{return UI<ListView>("PickTable");}}
        ComboBox PickFilter {get{return UI<ComboBox>("PickFilter");}}
        DatePicker PickDate {get{return UI<DatePicker>("PickDate");}}
        static readonly string[] pickFields={"PickFilterProject","PickFilterType","PickFilterStatus","PickFilterUser"};

        void SetupPlanPicker()
        {
            Btn("PlanJira").Click+=async(s,e)=>await OpenPlanPicker();
            Btn("PickCancel").Click+=(s,e)=>ClosePlanPicker();
            Btn("PickClose").Click+=(s,e)=>ClosePlanPicker();
            Btn("PickAdd").Click+=(s,e)=>AddPicked();
            Btn("PickRetry").Click+=(s,e)=>{if(retryPick!=null)retryPick();};
            Btn("PickClear").Click+=(s,e)=>{picked.Clear();SelectPage(false);};
            pickAll.Click+=(s,e)=>SelectPage(pickAll.IsChecked==true);
            UI<Grid>("PlanPickerLayer").KeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;ClosePlanPicker();}
                if(e.Key==Key.N && Keyboard.Modifiers==ModifierKeys.Control)e.Handled=true;
            };
            foreach(string id in pickFields)new SearchPicker(UI<ComboBox>(id));
            PickFilter.SelectionChanged+=async(s,e)=>{
                var next=PickFilter.SelectedItem as IssueFilter;
                if(!Picking || pickUpdating || next==null || pickApi==null)return;
                ResetPickFields();
                await LoadPickPage(next,0,pickSize);
            };
            Btn("PickReset").Click+=async(s,e)=>{
                ResetPickFields();
                if(pickApi!=null)await LoadPickPage(IssueFilter.Defaults().Last(),0,pickSize);
            };
            Btn("PickBuildQuery").Click+=(s,e)=>{
                try
                {
                    if(PickFilter.SelectedItem==null || pickFields.Any(id=>UI<ComboBox>(id).Text!="") ||
                        Box("PickFilterText").Text!="" || UI<ComboBox>("PickResolution").SelectedIndex>0)
                        Box("PickQuery").Text=BuildPickQuery();
                    Show("PickBasicBar",false);Show("PickAdvancedBar",true);Box("PickQuery").Focus();
                }
                catch(Exception ex){PickFailure(ex.Message,null);}
            };
            Btn("PickSimple").Click+=(s,e)=>{Show("PickBasicBar",true);Show("PickAdvancedBar",false);};
            Btn("PickBasicSearch").Click+=async(s,e)=>await SearchPick(false);
            Box("PickFilterText").KeyDown+=async(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;await SearchPick(false);}};
            Btn("PickQuerySearch").Click+=async(s,e)=>await SearchPick(true);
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
                await LoadPickPage(new IssueFilter{Name=pickQuery.Name,Jql=Sorted(pickQuery.Jql,field)},0,pickSize);
            });
            SetupIssueColumns(table);
            SetupTableDrag(table,index=>{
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
        void ResetPickFields()
        {
            foreach(string id in pickFields)UI<ComboBox>(id).Text="";
            UI<ComboBox>("PickResolution").SelectedIndex=0;
            Box("PickFilterText").Clear();
            Show("PickBasicBar",true);Show("PickAdvancedBar",false);
        }
        string BuildPickQuery()
        {
            var fields=pickFields.Select(id=>UI<ComboBox>(id).Text.Trim()).ToArray();
            return IssueFilter.Build(fields[0],fields[1],fields[2],fields[3],Box("PickFilterText").Text.Trim(),UI<ComboBox>("PickResolution").SelectedIndex);
        }
        async Task SearchPick(bool advanced)
        {
            if(pickApi==null)return;
            try
            {
                string query=advanced?Box("PickQuery").Text.Trim():BuildPickQuery();
                if(query=="")throw new ArgumentException("请填写查询条件。");
                await LoadPickPage(new IssueFilter{Name="自定义查询",Jql=query},0,pickSize);
            }
            catch(Exception ex){PickFailure(ex.Message,null);}
        }
        void ClosePlanPicker()
        {
            pickVersion++;pickLoading=false;retryPick=null;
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
                ResetPickFields();
                foreach(string id in pickFields)UI<ComboBox>(id).ItemsSource=null;
                PickFilter.ItemsSource=null;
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
                var filters=IssueFilter.Defaults().ToList();
                if(pickApi==client)filters.AddRange(favourites);
                filters.AddRange(prefs.Filters.Where(f=>f.Scope==pickApi.Scope));
                PickFilter.ItemsSource=filters;
                pickSize=RequestedSize;
                await LoadPickPage(filters.First(),0,pickSize);
            }
            catch(Exception ex)
            {
                if(version==pickVersion && !closed)PickFailure(ex.Message,async()=>await OpenPlanPicker());
            }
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
            Label("PickReason").Text=reason;Btn("PickRetry").Content=retry==null?"返回修改":button;
            retryPick=retry??(()=>Show("PickError",false));
            Show("PickError",true);
        }
        async Task LoadPickPage(IssueFilter query,int start,int size)
        {
            int version=++pickVersion;
            var api=pickApi;
            if(api==null)return;
            SetPickLoading(true);
            try
            {
                var page=await Task.Run(()=>api.Search(query.Jql,start,size));
                if(version!=pickVersion || closed)return;
                pickPage=page;pickSize=size;pickQuery=query;
                var table=PickTable;
                MarkOrder(table,query);pickRows.Clear();
                table.ItemsSource=page.Rows.Select(ticket=>{
                    var progress=new IssueProgress();
                    progress.Set(ProgressLabel(api.Scope+"|"+ticket.Key));
                    return IssueRow(ticket,progress,PlanCell(ticket,api.Scope,true));
                }).ToList();
                FitStatus(table,page.Rows);
                if(table.Items.Count>0)table.ScrollIntoView(table.Items[0]);
                Suggest("PickFilterProject",page.Rows.Select(t=>t.Project));
                Suggest("PickFilterType",page.Rows.Select(t=>t.Type));
                Suggest("PickFilterStatus",page.Rows.Select(t=>t.Status));
                Suggest("PickFilterUser",new[]{"我","未分配"}.Concat(page.Rows.Select(t=>t.AssigneeId)));
                Box("PickQuery").Text=query.Jql;
                pickUpdating=true;
                try
                {
                    PickFilter.SelectedItem=PickFilter.Items.OfType<IssueFilter>().FirstOrDefault(f=>f.Name==query.Name);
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
                    PickFilter.SelectedItem=pickQuery==null?null:PickFilter.Items.OfType<IssueFilter>().FirstOrDefault(f=>f.Name==pickQuery.Name);
                }
                finally{pickUpdating=false;}
                PickFailure(ex.Message,async()=>await LoadPickPage(query,start,size));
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
            Btn("PickAdd").IsEnabled=!pickLoading && picked.Count>0;
        }
        void AddPicked()
        {
            if(!Picking || pickApi==null || pickLoading || !PickDate.SelectedDate.HasValue || picked.Count==0)return;
            DateTime date=PickDate.SelectedDate.Value;
            var plans=picked.Values.Where(t=>!prefs.Plans.Any(p=>p.Key==t.Key && p.Scope==pickApi.Scope))
                .Select(t=>new PlannedTask{Scope=pickApi.Scope,Key=t.Key,Title=t.Summary,Date=date}).ToList();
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
