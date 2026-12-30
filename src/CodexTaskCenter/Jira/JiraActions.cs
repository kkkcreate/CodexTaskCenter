using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        string DraftId {get{return (client==null?"":client.Scope)+"|"+editKey;}}
        readonly Dictionary<string,string> remarks=new Dictionary<string,string>();
        readonly List<IssueFilter> favourites=new List<IssueFilter>();
        static readonly int[] PageSizes={10,20,50,100};
        int pageStep=50;
        int RequestedSize{get{return PageSizes.Contains(prefs.JiraPageSize)?prefs.JiraPageSize:50;}}
        void DrawPager(string prefix,int offset,int pageStep,int total,int count,int size,Action<int> navigate)
        {
            int currentPage=offset/pageStep+1;
            int pages=total==0?0:(total-1)/pageStep+1;
            Label(prefix+"PageTitle").Text=total==0?"共 0 个问题":(offset+1)+"–"+(offset+count)+" 个问题，共 "+total+" 个";
            Btn(prefix+"TableNext").IsEnabled=offset+count<total;
            Btn(prefix+"TablePrev").IsEnabled=offset>0;
            var buttons=UI<StackPanel>(prefix+"PageLinks");
            buttons.Children.Clear();
            int first=Math.Max(1,Math.Min(currentPage-2,pages-4));
            for(int n=first;n<=Math.Min(pages,first+4);n++)
            {
                int index=n;
                bool here=n==currentPage;
                var link=new Button{Content=n.ToString(),MinWidth=26,Padding=new Thickness(6,5,6,5),Margin=new Thickness(1,0,1,0),
                    FontWeight=here?FontWeights.SemiBold:FontWeights.Normal,Foreground=Ink(here?"#172B4D":"#095CCE"),
                    Background=Ink(here?"#E6F0FD":"#00FFFFFF")};
                System.Windows.Automation.AutomationProperties.SetName(link,"第 "+n+" 页");
                if(!here)link.Click+=(s,e)=>navigate((index-1)*pageStep);
                buttons.Children.Add(link);
            }
            UI<ComboBox>(prefix+"RowsPerPage").SelectedItem=size;
        }
        void SetupPager()
        {
            var rows=UI<ComboBox>("RowsPerPage");
            rows.ItemsSource=PageSizes;rows.SelectedItem=RequestedSize;
            rows.SelectionChanged+=async(s,e)=>{
                if(client==null || rows.SelectedItem==null)return;
                if(Busy){rows.SelectedItem=RequestedSize;return;}
                int size=(int)rows.SelectedItem;
                if(size==RequestedSize)return;
                await ChangePage(0,size);
                rows.SelectedItem=RequestedSize;
            };
            Btn("TablePrev").Click+=async(s,e)=>await ChangePage(Math.Max(0,offset-pageStep));
            Btn("TableNext").Click+=async(s,e)=>await ChangePage(offset+tickets.Count);
        }

        readonly Dictionary<ExtraField,Control> fieldInputs=new Dictionary<ExtraField,Control>();
        IssueFilter filter;
        int offset,total;
        bool updatingFilters;
        string editMode="",editKey="";
        ComboBox Filters {get{return UI<ComboBox>("FilterList");}}
        Choice editChoice;
        bool issueListPending;
        async void OpenResults(){await ShowResults();}
        async Task ShowResults()
        {
            TableView();
            // 从会话直达详情后，首次主动进入列表才读取收藏和当前页。
            if(issueListPending && client!=null && !Busy)await RunAction(Reload,"Reload");
        }
        void TableView()
        {
            if(client==null)
            {
                if(prefs.AutoLogin && !String.IsNullOrEmpty(prefs.Secret))ActivateDefault();
                else OpenLogin();
                return;
            }
            if(UI<DockPanel>("Results").Visibility!=Visibility.Visible)Settings(false);
            else {CloseArchives();}
            Show("Results",true);Show("Work",false);
            SelectRail("TableView");
            Btn("BackToIssue").IsEnabled=selected!=null;
            RefreshTable(true);
        }
        void RefreshTable(bool keepPosition)
        {
            BasicPage("",tickets);
            var table=UI<ListView>("IssueTable");
            int index=table.SelectedIndex;
            string key=keepPosition && index>=0 && index<rowPlans.Count?rowPlans[index].Ticket.Key:null;
            var viewer=keepPosition?FindTableScroll(table):null;
            double top=viewer==null?0:viewer.VerticalOffset,left=viewer==null?0:viewer.HorizontalOffset;
            MarkOrder(table);
            progressRows.Clear();rowPlans.Clear();RefreshProgress();
            table.ItemsSource=new System.Collections.ObjectModel.ObservableCollection<object>(tickets.Select(t=>IssueRow(t,BindProgress(t),PlanCell(t,client.Scope,false))));
            FitStatus(table,tickets);
            if(key!=null)table.SelectedIndex=tickets.FindIndex(t=>t.Key==key);
            if(viewer!=null){viewer.ScrollToVerticalOffset(top);viewer.ScrollToHorizontalOffset(left);}
            else if(table.Items.Count>0)table.ScrollIntoView(table.Items[0]);
            AccountLabel();
            Counts();
            DrawPager("",offset,pageStep,total,tickets.Count,RequestedSize,async start=>await ChangePage(start));
        }
        static ScrollViewer FindTableScroll(DependencyObject node)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            {
                var child=VisualTreeHelper.GetChild(node,i);
                var viewer=child as ScrollViewer??FindTableScroll(child);
                if(viewer!=null)return viewer;
            }
            return null;
        }
        void OpenLogin()
        {
            Settings(true);SelectSettingsPage("AccountPage");
        }
        void ResetFilters()
        {
            ResetBasic("");
            RefreshFilterActions();
        }
        void SetupDirectActions()
        {
            IssueJob("EditIssue",()=>Edit("Edit"));
            foreach(string name in new[]{"CopyIssueKey","CopyIssueTitle"})
            {
                var button=Btn(name);
                button.Content=ActionIcons.Copy(button.Foreground);
                ActionIcons.OnHover(button,(Grid)button.Parent);
                button.Click+=(s,e)=>{
                    if(selected==null)return;
                    try
                    {
                        CopyIssueText(name=="CopyIssueKey"?"复制工单号":"复制标题",Clipboard.SetText);
                        ActionIcons.Copied(button);
                    }
                    catch(Exception ex){ReportError("复制工单信息失败",ex);}
                };
            }
            var more=new ContextMenu{Style=(Style)Root.FindResource("workflowMenu")};
            foreach(string command in new[]{"复制工单号","复制标题","复制工单号和标题","复制链接","在浏览器打开"})
            {
                var item=new MenuItem{Header=command,Style=(Style)Root.FindResource("workflowItems")};
                item.Click+=(s,e)=>{
                    if(client==null || selected==null)return;
                    try
                    {
                        string link=client.Url+"/browse/"+selected.Key;
                        if(command=="在浏览器打开")System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link){UseShellExecute=true});
                        else {CopyIssueText(command,Clipboard.SetText);ReportResult("已"+command);}
                    }
                    catch(Exception ex){Fail(ex);}
                };
                more.Items.Add(item);
            }
            Btn("More").Click+=(s,e)=>{more.PlacementTarget=Btn("More");more.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;DropMenu.Toggle(more);};
        }
        internal void CopyIssueText(string command,Action<string> copy)
        {
            Ticket full;
            string key=selected.Key;
            string summary=details.TryGetValue(key,out full)?full.Summary:selected.Summary;
            copy(command=="复制链接"?client.Url.TrimEnd('/')+"/browse/"+key:command=="复制工单号"?key:
                command=="复制标题"?summary:(key+" "+summary).Trim());
        }
        readonly Dictionary<string,object> editable=new Dictionary<string,object>();
        async Task LoadEdit(Ticket ticket)
        {
            Label("EditTitle").Text="编辑问题 · "+ticket.Key;
            UI<ScrollViewer>("EditScroll").ScrollToTop();
            Label("EditHint").Text="";
            editable.Clear();
            var api=client;
            var meta=await Task.Run(()=>api.Editable(ticket.Key));
            if(closed || api!=client || editKey!=ticket.Key || selected==null || selected.Key!=ticket.Key)return;
            foreach(var pair in meta)editable[pair.Key]=pair.Value;
            bool summary=editable.ContainsKey("summary"),desc=editable.ContainsKey("description");
            bool priority=editable.ContainsKey("priority");
            Show("SummaryCaption",summary);Show("SummaryInput",summary);
            Show("DescriptionCaption",desc);Show("DescriptionInput",desc);
            Show("PriorityCaption",priority);Show("PriorityInput",priority);
            Box("SummaryInput").Text=ticket.Summary;
            if(desc)
            {
                rich=new RichEditor(ticket.Raw,ticket,client);
                UI<ContentControl>("DescriptionInput").Content=rich.View;
            }
            LoadOptions(ticket);
            var list=UI<ComboBox>("PriorityInput");
            list.Items.Clear();
            if(priority)
                foreach(var choice in (List<Choice>)editable["priority"])
                {
                    list.Items.Add(choice);
                    if(choice.Name==ticket.Priority)list.SelectedItem=choice;
                }
            Show("IssueFields",true);
            Btn("ReviewEdit").IsEnabled=editable.Count>0;
            Label("EditHint").Text=editable.Count==0?"此账号没有可编辑的常规字段。":"";
            if(summary)await Root.Dispatcher.InvokeAsync(()=>{Box("SummaryInput").Focus();Box("SummaryInput").SelectAll();}).Task;
        }
        string Changes(Ticket ticket,Map fields)
        {
            var changes=new List<string>();
            if(editable.ContainsKey("summary") && Box("SummaryInput").Text!=ticket.Summary)
            {
                var text=Box("SummaryInput").Text.Trim();
                if(text=="")throw new ArgumentException("概要不能为空。");
                fields.Add("summary",text);changes.Add("概要："+text);
            }
            if(editable.ContainsKey("description") && rich!=null && rich.Changed)
                fields.Add("description",rich.Value);
            foreach(var pair in optionInputs)
            {
                var picked=pair.Value();
                if(!picked.Select(x=>x.Name).OrderBy(x=>x).SequenceEqual(CurrentValues(ticket,pair.Key).OrderBy(x=>x)))
                    fields.Add(pair.Key.Key,Payload(pair.Key,picked));
            }
            var next=UI<ComboBox>("PriorityInput").SelectedItem as Choice;
            if(editable.ContainsKey("priority") && next!=null && next.Name!=ticket.Priority)
            {
                fields.Add("priority",new{id=next.Id});changes.Add("优先级："+ticket.Priority+" → "+next.Name);
            }
            if(fields.Count==0)throw new ArgumentException("还没有修改。");
            return String.Join("\n",changes);
        }
        void SetupJira()
        {
            SetupDirectActions();SetupEditors();
            Btn("TableView").Click+=(s,e)=>OpenResults();
            Btn("BackToIssue").Click+=(s,e)=>Settings(false);
            SetupPager();
            var table=UI<ListView>("IssueTable");
            SetupSorting(table);
            SetupIssueColumns(table,UI<Grid>("FixedHead"));
            SetupBasic("",()=>client);
            SetupTableDrag(table,(from,to)=>{
                MoveRow(tickets,from,to);
                MoveRow(rowPlans,from,to);
                mainOrder.Save(offset,tickets);
            });
            table.AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                var summary=e.OriginalSource as Button;
                if(summary==null || (Busy && !Listing) || table.Visibility!=Visibility.Visible)return;
                if(summary.Name=="RowWorkflow")
                {
                    e.Handled=true;
                    var step=summary.Tag as WorkflowStep;
                    if(step!=null && step.Enabled)RunWorkflow(step);
                    return;
                }
                if(summary.Name=="RowSchedule")
                {
                    e.Handled=true;
                    var ticket=summary.Tag as Ticket;
                    if(ticket!=null && tickets.Contains(ticket))PlanFromRow(ticket,summary);
                    return;
                }
                if(summary.Name!="IssueSummary")return;
                var issue=tickets.FirstOrDefault(t=>t.Key==(string)summary.Tag);
                if(issue==null)return;
                e.Handled=true;
                table.SelectedIndex=tickets.IndexOf(issue);
                OpenTicket(issue,null);
            }));
            Job("ClearFilter",async()=>{await LoadPage(IssueFilter.Defaults().Last(),0);ResetFilters();});
            Box("FilterText").KeyDown+=async(s,e)=>{
                if(e.Key!=System.Windows.Input.Key.Enter)return;
                e.Handled=true;await RunAction(()=>LoadPage(BuildBasic(""),0));
            };
            SetupSaveActions();
            Job("BasicSearch",()=>LoadPage(BuildBasic(""),0));
            Filters.SelectionChanged+=async(s,e)=>{
                var chosenFilter=Filters.SelectedItem as IssueFilter;
                if(updatingFilters || client==null || chosenFilter==null || chosenFilter==filter)return;
                if(Busy){UpdateFilters();return;}
                Busy=true;
                try{await LoadPage(chosenFilter,0,0,false,true);}
                catch(Exception ex){UpdateFilters();Fail(ex);}
                finally{Busy=false;}
            };
            IssueJob("Comment",()=>Edit("Comment"));
            SetupPickers();
            IssueJob("ReviewEdit",SubmitEdit);
            Btn("CancelEdit").Click+=(s,e)=>CloseEditor();
            filter=IssueFilter.Defaults().First();
            UpdateFilters();
        }
        void UpdateFilters()
        {
            updatingFilters=true;
            try
            {
                var choices=favourites.Where(f=>f.Owned).ToList();
                var saved=filter.Saved;
                var display=saved==null?null:choices.FirstOrDefault(f=>f.RemoteId==saved.RemoteId);
                if(filter==saved && display!=null && display.Jql==filter.Jql)filter=display;
                Filters.ItemsSource=choices;Filters.SelectedItem=display;
                Filters.ToolTip=filter.Name+"\n"+filter.Jql;
                System.Windows.Automation.AutomationProperties.SetHelpText(Filters,choices.Count==0?"暂无已保存的筛选器":"选择筛选器");
                Filters.IsEnabled=client!=null && choices.Count>0;
            }
            finally{updatingFilters=false;}
            RefreshFilterActions();
        }
        internal async Task Reload()
        {
            if(client==null)return;
            var api=client;
            if(UI<DockPanel>("Results").Visibility!=Visibility.Visible)return;
            api.RefreshOptions();
            Exception notice=null;
            using(Track("正在读取 Jira 筛选器"))
            try
            {
                var list=await Task.Run(()=>api.Favourites());
                if(closed || api!=client)return;
                favourites.Clear();favourites.AddRange(list);
            }
            catch(Exception ex){notice=ex;}
            if(closed || api!=client || UI<DockPanel>("Results").Visibility!=Visibility.Visible)return;
            var refreshed=filter.RemoteId==null?null:favourites.FirstOrDefault(x=>x.RemoteId==filter.RemoteId);
            await LoadPage(refreshed??filter,offset,0,false,refreshed!=null);
            if(notice!=null)ReportError("读取 Jira 收藏筛选器失败",notice);
        }
        async Task ChangePage(int start,int size=0)
        {
            if(Busy || closed || client==null)return;
            Busy=true;
            try{await LoadPage(filter,start,size,true);}
            catch(Exception ex){Fail(ex);}
            finally{Busy=false;}
        }
        async Task LoadPage(IssueFilter next,int start,int newSize=0,bool paging=false,bool restoreFields=false)
        {
            var api=client;
            if(api==null)return;
            if(closed || UI<DockPanel>("Results").Visibility!=Visibility.Visible)return;
            int size=newSize==0?RequestedSize:newSize;
            // 保留原有页码、滚动位置和行数据，直到目标页完整返回。重试沿用本次请求的参数。
            var request=TaskNotice.Page(api,next,start,size);
            IssuePage page;
            Show("PageLoading",true);
            try
            {
                var fields=restoreFields && next.Saved==next?SavedSearch.Read(api,next.Jql):null;
                page=await Task.Run(()=>api.Search(next.Jql,start,size));
                if(fields!=null)next.Fields=await fields;
                if(start>0 && page.Rows.Count==0)
                    page=await Task.Run(()=>api.Search(next.Jql,0,size));
            }
            catch(Exception ex)
            {
                if(closed || api!=client)return;
                RecordFailure(request,ErrorReason(ex));
                ex.Data["Notified"]=true;
                if(!paging)throw;
                UI<ComboBox>("RowsPerPage").SelectedItem=RequestedSize;
                return;
            }
            finally{Show("PageLoading",false);}
            if(client!=api || closed || UI<DockPanel>("Results").Visibility!=Visibility.Visible)return;
            bool keepPosition=filter.Jql==next.Jql && offset==page.Offset && size==RequestedSize;
            ResolveNotice(request);
            if(newSize!=0){prefs.JiraPageSize=size;prefs.Save(prefsFile);}
            issueListPending=false;
            pageStep=page.Limit;
            filter=next;offset=page.Offset;total=page.Total;
            Ticket open=null;
            if(selected!=null)details.TryGetValue(selected.Key,out open);
            UpdatePlanAssignees(api,page.Rows);
            mainOrder.Apply(api.Scope,next.Jql,size,page);
            tickets.Clear();tickets.AddRange(page.Rows);details.Clear();
            if(open!=null)details[open.Key]=open;
            UpdateFilters();
            if(restoreFields)ApplySavedFields("",next);
            RefreshTable(keepPosition);
        }
        void CloseEditor()
        {
            FinishRich();editMode="";editKey="";
            Show("IssueEdit",false);Show("IssueFields",false);
            editChoice=null;
            UI<StackPanel>("ExtraFields").Children.Clear();fieldInputs.Clear();
        }
        async Task Edit(string mode)
        {
            CloseEditor();
            if(client==null || selected==null || !details.ContainsKey(selected.Key))return;
            var t=details[selected.Key];
            editKey=t.Key;editMode=mode;
            if(mode=="Comment"){InlineRich(t,true);return;}
            if(mode=="Description")
            {
                var api=client;
                var meta=await Task.Run(()=>api.Editable(t.Key));
                if(client!=api || editKey!=t.Key)return;
                if(!meta.ContainsKey("description")){CloseEditor();throw new ArgumentException("当前工单的描述不可编辑。");}
                InlineRich(t,false);return;
            }
            Show("IssueEdit",true);Btn("ReviewEdit").IsEnabled=false;
            await LoadEdit(t);
        }
        void RenderFields(Choice x)
        {
            var panel=UI<StackPanel>("ExtraFields");
            panel.Children.Clear();fieldInputs.Clear();
            Btn("ReviewEdit").IsEnabled=x.Unsupported.Count==0;
            Label("EditHint").Text=x.Unsupported.Count>0?"此流转需要额外字段，请到 Jira 处理："+String.Join("、",x.Unsupported):"";
            foreach(var field in x.Fields)
            {
                panel.Children.Add(new TextBlock{Text=field.Label+(field.Required?" *":""),Margin=new Thickness(0,6,0,4)});
                Control control;
                if(field.Options.Count==0)control=new TextBox{TextWrapping=TextWrapping.Wrap,MaxHeight=85};
                else
                {
                    var list=new ComboBox();new SearchPicker(list);
                    if(!field.Required)list.Items.Add("不更改");
                    foreach(var item in field.Options)list.Items.Add(item);
                    control=list;
                }
                fieldInputs[field]=control;
                panel.Children.Add(control);
            }
        }
        async Task SubmitEdit()
        {
            if(client==null || selected==null || selected.Key!=editKey || !details.ContainsKey(editKey))return;
            string key=editKey,mode=editMode;
            var api=client;
            var t=details[key];
            var option=editChoice;
            string text=rich==null?"":rich.Value;
            var fields=new Map();
            if(mode=="Comment")
            {
                if(String.IsNullOrWhiteSpace(text))throw new ArgumentException("请填写备注。");
            }
            else if(mode=="Description")
            {
                if(!rich.Changed){CloseEditor();return;}
                fields["description"]=text;
            }
            else if(mode=="Edit")Changes(t,fields);
            else if(mode=="Move" || mode=="Assign")
            {
                if(option==null || option.Unsupported.Count>0)throw new ArgumentException("请选择可用选项。");
                if(mode=="Assign" && t.AssigneeId==(option.Unassign?"":option.Id))throw new ArgumentException("已经是当前经办人。");
                foreach(var pair in fieldInputs)
                {
                    var field=pair.Key;
                    var combo=pair.Value as ComboBox;
                    var choice=combo==null?null:combo.SelectedItem as Choice;
                    string value=combo==null?((TextBox)pair.Value).Text.Trim():choice==null?"":choice.Name;
                    if(value=="")
                    {
                        if(field.Required)throw new ArgumentException("请填写 "+field.Label);
                        continue;
                    }
                    object data=choice==null?(object)value:new{id=choice.Id};
                    fields[field.Key]=field.Multiple?new object[]{data}:data;
                }
            }
            else return;
            if(client!=api || editKey!=key || editMode!=mode)return;
            await Task.Run(()=>{
                if(mode=="Comment")api.Comment(key,text);
                else if(mode=="Edit" || mode=="Description")api.Update(key,fields);
                else if(mode=="Assign")api.Assign(key,option);
                else api.Move(key,option.Id,fields);
            });
            if(closed || api!=client)return;
            if(selected==null || selected.Key!=key){await AfterSubmit(api,t,mode);return;}
            if(mode=="Comment"){remarks.Remove(DraftId);rich=null;}
            if(editMode==mode && editKey==key)CloseEditor();
            await AfterSubmit(api,t,mode);
        }
        void IssueJob(string id,Func<Task> job)
        {
            Btn(id).Click+=async(s,e)=>await IssueAction(job);
        }
        async Task IssueAction(Func<Task> job)
        {
            if(Busy || closed)return;
            Busy=true;
            var dialog=UI<Border>("IssueEdit");
            var scope=UI<StackPanel>("IssueActions");
            var comment=UI<ContentControl>("InlineComment");
            var description=UI<ContentControl>("InlineDescription");
            using(Track(selected==null?"正在处理 Jira 工单":"正在处理 "+selected.Key))
            try
            {
                dialog.IsEnabled=scope.IsEnabled=comment.IsEnabled=description.IsEnabled=false;
                await job();
            }
            catch(Exception ex){if(!closed)Fail(ex);}
            finally
            {
                dialog.IsEnabled=scope.IsEnabled=comment.IsEnabled=description.IsEnabled=true;
                Busy=false;
            }
        }
        async Task AfterSubmit(JiraClient api,Ticket original,string mode)
        {
            string key=original.Key;
            if(closed || api!=client)return;
            var reading=new TaskNotice{Kind="detail",Scope=api.Scope,Title=key+" · 工单详情加载失败",Target=key,
                Thread=current==null?null:current.ThreadId};
            try
            {
                // 只回读已修改的工单，保留列表页码、草稿、工作区、滚动位置和右侧标签。
                var fresh=await Task.Run(()=>api.Details(key));
                if(closed || client!=api)return;
                ResolveNotice(reading);
                details[key]=fresh;
                UpdatePlanAssignees(api,new[]{fresh});
                int index=tickets.FindIndex(x=>x.Key==key);
                if(index>=0)tickets[index]=fresh;
                if(selected==null || selected.Key!=key)
                {
                    ReportResult(key+" 已保存修改");return;
                }
                selected=fresh;
                ShowFacts(fresh,false,mode=="Description" || mode=="Edit" || original.Raw!=fresh.Raw);
                if(current!=null)current.RefreshTicket(fresh,api);
                if(original.Summary!=fresh.Summary)Rebuild();
                if(mode=="Move" || original.Status!=fresh.Status)await QuickMoves(fresh);
                if(!closed && api==client && selected==fresh && !UI<StackPanel>("IssueActions").IsVisible)
                    ReportResult(key+(mode=="Comment"?" 已添加注释":mode=="Move"?" 已更新状态":mode=="Assign"?" 已更新经办人":" 已保存修改"));
            }
            catch(Exception ex)
            {
                if(closed || api!=client)return;
                details.Remove(key);
                string reason=key+" 已提交，读取最新详情失败。"+ex.GetBaseException().Message;
                RecordFailure(reading,reason);
            }
        }
    }
}
