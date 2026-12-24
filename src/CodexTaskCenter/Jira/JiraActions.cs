using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
        void DrawPager()
        {
            int currentPage=offset/pageStep+1;
            int pages=total==0?0:(total-1)/pageStep+1;
            Label("PageTitle").Text=total==0?"共 0 个问题":(offset+1)+"–"+(offset+tickets.Count)+" 个问题，共 "+total+" 个";
            Btn("TableNext").IsEnabled=Btn("Next").IsEnabled;
            Btn("TablePrev").IsEnabled=Btn("Prev").IsEnabled;
            var buttons=UI<StackPanel>("PageLinks");
            buttons.Children.Clear();
            int first=Math.Max(1,Math.Min(currentPage-2,pages-4));
            for(int n=first;n<=Math.Min(pages,first+4);n++)
            {
                int index=n;
                bool here=n==currentPage;
                var link=new Button{Content=n.ToString(),MinWidth=26,Padding=new Thickness(6,5,6,5),Margin=new Thickness(1,0,1,0),
                    FontWeight=here?FontWeights.SemiBold:FontWeights.Normal,Foreground=Ink(here?"#172B4D":"#095CCE"),
                    Background=Ink(here?"#E6F0FD":"#00FFFFFF"),ToolTip="第 "+n+" 页"};
                if(!here)link.Click+=async(s,e)=>await ChangePage((index-1)*pageStep);
                buttons.Children.Add(link);
            }
            UI<ComboBox>("RowsPerPage").SelectedItem=RequestedSize;
        }
        void SetupPager()
        {
            var rows=UI<ComboBox>("RowsPerPage");
            rows.ItemsSource=PageSizes;rows.SelectedItem=RequestedSize;
            rows.SelectionChanged+=async(s,e)=>{
                if(Busy || client==null || rows.SelectedItem==null)return;
                int size=(int)rows.SelectedItem;
                if(size==RequestedSize)return;
                await ChangePage(0,size);
                rows.SelectedItem=RequestedSize;
            };
            foreach(string id in new[]{"Prev","TablePrev"})Btn(id).Click+=async(s,e)=>await ChangePage(Math.Max(0,offset-pageStep));
            foreach(string id in new[]{"Next","TableNext"})Btn(id).Click+=async(s,e)=>await ChangePage(offset+tickets.Count);
        }

        readonly Dictionary<ExtraField,Control> fieldInputs=new Dictionary<ExtraField,Control>();
        IssueFilter filter;
        int offset,total;
        bool updatingFilters;
        string editMode="",editKey="";
        ComboBox Filters {get{return UI<ComboBox>("FilterList");}}
        Choice editChoice;
        void TableView()
        {
            if(client==null){OpenLogin();return;}
            Settings(false);Show("Results",true);Show("Work",false);
            Suggest("FilterProject",tickets.Select(x=>x.Project));Suggest("FilterType",tickets.Select(x=>x.Type));
            Suggest("FilterStatus",tickets.Select(x=>x.Status));Suggest("FilterUser",new[]{"我","未分配"}.Concat(tickets.Select(x=>x.AssigneeId)));
            UI<ComboBox>("FilterUser").ToolTip=FilterPerson();
            CurrentQuery();
            Show("SaveBar",false);
            var table=UI<ListView>("IssueTable");
            MarkOrder(table);
            progressRows.Clear();RefreshProgress();
            table.ItemsSource=tickets.Select(t=>new{t.Key,Progress=BindProgress(t),Priority=new Choice{Name=t.Priority},t.Summary,t.Components,t.LabelNames,t.Status,t.Assigned,t.Reported,Assignee=t.Assignee==""?"未分配":t.Assignee,
                Created=t.Created.Split(' ')[0],t.Due,t.Reporter}).ToList();
            Label("ResultTitle").Text=ProfileName(client.Scope)+"  /  "+filter.Name;
            Label("ResultTitle").ToolTip=client.Url+"   ·   "+client.User+"   ·   "+filter.Name;
            DrawPager();
            Say("");
        }
        void OpenLogin()
        {
            Settings(false);
            Show("Preferences",true);Show("Work",false);
            Show("General",false);
            Label("PageHeading").Text="Jira";
            UI<ScrollViewer>("Preferences").ScrollToTop();
            Say("");
        }
        void ResetFilters(bool clear)
        {
            if(clear)ClearQuery();
            Show("AdvancedBar",false);Show("BasicBar",true);Show("SaveBar",false);
        }
        void Suggest(string id,IEnumerable<string> values)
        {
            var combo=UI<ComboBox>(id);
            string value=combo.Text;
            combo.ItemsSource=values.Where(x=>!String.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x=>x).ToList();
            combo.Text=value;
        }
        void SetupDirectActions()
        {
            IssueJob("EditIssue",()=>Edit("Edit"));
            var more=new ContextMenu{Style=(Style)Root.FindResource("workflowMenu")};
            foreach(string command in new[]{"复制工单号","复制链接","在浏览器打开"})
            {
                var item=new MenuItem{Header=command,Style=(Style)Root.FindResource("workflowItems")};
                item.Click+=(s,e)=>{
                    if(client==null || selected==null)return;
                    try
                    {
                        string link=client.Url+"/browse/"+selected.Key;
                        if(command=="在浏览器打开")System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link){UseShellExecute=true});
                        else {Clipboard.SetText(command=="复制链接"?link:selected.Key);Say("已复制。");}
                    }
                    catch(Exception ex){Fail(ex);}
                };
                more.Items.Add(item);
            }
            Btn("More").Click+=(s,e)=>{more.PlacementTarget=Btn("More");more.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;more.IsOpen=true;};
        }
        readonly Dictionary<string,object> editable=new Dictionary<string,object>();
        async Task LoadEdit(Ticket ticket)
        {
            Label("EditTitle").Text="编辑问题 · "+ticket.Key;
            UI<ScrollViewer>("EditScroll").ScrollToTop();
            Label("EditHint").Text="正在检查可编辑字段…";
            editable.Clear();
            var meta=await Task.Run(()=>client.Editable(ticket.Key));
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
            Btn("TableView").Click+=(s,e)=>TableView();
            Btn("BackToIssue").Click+=(s,e)=>Settings(false);
            Btn("FilterTable").Click+=(s,e)=>{
                Show("SaveBar",UI<DockPanel>("SaveBar").Visibility!=Visibility.Visible);
                Box("FilterName").Focus();
            };
            SetupPager();
            var table=UI<ListView>("IssueTable");
            SetupSorting(table);
            UI<ComboBox>("FilterUser").DropDownOpened+=(s,e)=>UserItems((ComboBox)s,x=>FilterAccount(x.ToString()));
            UI<ComboBox>("FilterUser").AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((s,e)=>{
                UI<ComboBox>("FilterUser").ToolTip=FilterPerson();
            }));
            SetupTableDrag(table);
            table.AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                var summary=e.OriginalSource as Button;
                if(summary==null || summary.Name!="IssueSummary" || Busy || table.Visibility!=Visibility.Visible)return;
                var issue=tickets.FirstOrDefault(t=>t.Key==(string)summary.Tag);
                if(issue==null)return;
                e.Handled=true;
                table.SelectedIndex=tickets.IndexOf(issue);
                OpenTicket(issue,null);
            }));
            Btn("ClearFilter").Click+=(s,e)=>ResetFilters(true);
            Btn("Simple").Click+=(s,e)=>ResetFilters(false);
            Btn("BuildQuery").Click+=(s,e)=>{
                try
                {
                    string draft=BuildQuery();
                    Box("Query").Text=draft.StartsWith("ORDER BY")?filter.Jql:draft;
                    Show("BasicBar",false);Show("AdvancedBar",true);
                }
                catch(Exception ex){Fail(ex);}
            };
            Btn("SaveFilter").Click+=(s,e)=>{try{StoreQuery(false);}catch(Exception ex){Fail(ex);}};
            Btn("RemoveFilter").Click+=(s,e)=>{try{StoreQuery(true);}catch(Exception ex){Fail(ex);}};
            Job("BasicSearch",()=>SearchQuery(BuildQuery()));
            Job("QuerySearch",()=>SearchQuery(Box("Query").Text.Trim()));
            Filters.SelectionChanged+=async(s,e)=>{
                var chosenFilter=Filters.SelectedItem as IssueFilter;
                if(updatingFilters || Busy || client==null || chosenFilter==null || chosenFilter==filter)return;
                Busy=true;Root.IsEnabled=false;
                try{ResetFilters(true);await LoadPage(chosenFilter,0,0);TableView();}
                catch(Exception ex){UpdateFilters();Fail(ex);}
                finally{Busy=false;Root.IsEnabled=true;}
            };
            IssueJob("Comment",()=>Edit("Comment"));
            SetupPickers();
            IssueJob("ReviewEdit",SubmitEdit);
            Btn("CancelEdit").Click+=(s,e)=>CloseEditor();
            filter=IssueFilter.Defaults().First();
            UpdateFilters();
        }
        void CurrentQuery()
        {
            Box("Query").Text=filter.Jql;
            Box("FilterName").Text=filter.Scope!=null?filter.Name:"";
        }
        void ClearQuery()
        {
            foreach(string id in new[]{"FilterProject","FilterType","FilterStatus","FilterUser"})UI<ComboBox>(id).Text="";
            foreach(string id in new[]{"FilterText","Query","FilterName"})Box(id).Clear();
            UI<ComboBox>("Resolution").SelectedIndex=0;
        }
        string BuildQuery()
        {
            return IssueFilter.Build(UI<ComboBox>("FilterProject").Text,UI<ComboBox>("FilterType").Text,UI<ComboBox>("FilterStatus").Text,
                UI<ComboBox>("FilterUser").Text.Trim(),Box("FilterText").Text.Trim(),UI<ComboBox>("Resolution").SelectedIndex);
        }
        Task SearchQuery(string jql)
        {
            return LoadPage(new IssueFilter{Name="自定义查询",Jql=jql},0,0);
        }
        void StoreQuery(bool remove)
        {
            if(client==null)return;
            string name=Box("FilterName").Text.Trim(),query=Box("Query").Text.Trim();
            if(UI<WrapPanel>("BasicBar").Visibility==Visibility.Visible)
            {
                string built=BuildQuery();
                if(!built.StartsWith("ORDER BY"))query=built;
            }
            if(name.Length==0 || name.Length>60 || (!remove && (query.Length==0 || query.Length>4000)))
                throw new ArgumentException("请填写筛选器名称（不超过 60 字）及有效的 JQL。");
            var prev=prefs.Filters.FirstOrDefault(x=>x.Scope==client.Scope && x.Name==name);
            if(remove && prev==null)throw new ArgumentException("未找到同名本机筛选器。");
            if(prev!=null && !Ask(name+"\n仅影响当前账号在本机保存的查询。",remove?"移除本机筛选器":"覆盖本机筛选器"))return;
            var list=prefs.Filters.ToList();
            if(prev!=null)list.Remove(prev);
            if(!remove)list.Add(new IssueFilter{Name=name,Jql=query,Scope=client.Scope});
            var old=prefs.Filters;
            try{prefs.Filters=list;prefs.Save(prefsFile);}
            catch{prefs.Filters=old;throw;}
            if(prev==filter)filter=new IssueFilter{Name="自定义查询",Jql=filter.Jql};
            UpdateFilters();Say(remove?"已移除本机筛选器。":"已保存，可在左侧筛选列表选择「本机 · "+name+"」。");
        }
        void UpdateFilters()
        {
            updatingFilters=true;
            try
            {
                var choices=IssueFilter.Defaults().Concat(favourites).ToList();
                if(client!=null)choices.AddRange(prefs.Filters.Where(x=>x.Scope==client.Scope));
                var item=choices.FirstOrDefault(x=>x.Jql==filter.Jql && x.Name==filter.Name);
                if(item==null){item=filter;choices.Add(filter);}
                filter=item;
                Filters.ItemsSource=choices;Filters.SelectedItem=item;Filters.ToolTip=item.Name+"\n"+item.Jql;
                Filters.IsEnabled=client!=null;
                Btn("Next").IsEnabled=client!=null && offset+tickets.Count<total;
                Btn("Prev").IsEnabled=client!=null && offset>0;
                Label("Who").Text=client==null?"未连接":(tickets.Count==0?"0":(offset+1)+"–"+(offset+tickets.Count))+" / "+total;
                Label("Who").ToolTip=client==null?"请先登录":client.Display+" · "+filter.Name+" · 共 "+total+" 项";
            }
            finally{updatingFilters=false;}
        }
        internal async Task Reload()
        {
            if(client==null)return;
            Say("正在同步 Jira 和账号收藏…");
            string notice="";
            try
            {
                var list=await Task.Run(()=>client.Favourites());
                favourites.Clear();favourites.AddRange(list);
            }
            catch(Exception){notice="收藏筛选器暂时不可用。";}
            var refreshed=favourites.FirstOrDefault(x=>x.Name==filter.Name);
            await LoadPage(refreshed??filter,offset);
            if(notice!="")Say(notice+"已同步任务。");
        }
        async Task ChangePage(int start,int size=0)
        {
            if(Busy || closed || client==null)return;
            Busy=true;
            // 翻页时仅拦截工作台输入，保留原表格、按钮颜色和滚动位置。
            System.Windows.Input.KeyEventHandler block=(s,e)=>e.Handled=true;
            Root.PreviewKeyDown+=block;
            Root.IsHitTestVisible=false;
            try{await LoadPage(filter,start,size,true);}
            catch(Exception ex){Fail(ex);}
            finally{Root.IsHitTestVisible=true;Root.PreviewKeyDown-=block;Busy=false;}
        }
        async Task LoadPage(IssueFilter next,int start,int newSize=0,bool paging=false)
        {
            var api=client;
            if(api==null)return;
            Say("");
            bool tableVisible=UI<DockPanel>("Results").Visibility==Visibility.Visible;
            int size=newSize==0?RequestedSize:newSize;
            // 保留原有页码、滚动位置和行数据，直到目标页完整返回。重试沿用本次请求的参数。
            var request=TaskNotice.Page(api,next,start,size);
            IssuePage page=null;
            while(!closed && api==client)
            {
                if(paging || tableVisible)Show("PageLoading",true);
                string error=null;
                try
                {
                    page=await Task.Run(()=>api.Search(next.Jql,start,size));
                    if(start>0 && page.Rows.Count==0)
                        page=await Task.Run(()=>api.Search(next.Jql,0,size));
                    break;
                }
                catch(Exception ex)
                {
                    RecordFailure(request,ex.Message);
                    ex.Data["Notified"]=true;
                    if(!paging)throw;
                    error=ex.Message;
                }
                finally{Show("PageLoading",false);}
                UI<ComboBox>("RowsPerPage").SelectedItem=RequestedSize;
                while(InlinePrompt.Active && !closed && api==client)await Task.Delay(100);
                if(closed || api!=client || !InlinePrompt.Ask("Jira 列表加载失败",error,null,"重试","取消"))return;
            }
            if(client!=api || closed)return;
            ResolveNotice(request);
            if(newSize!=0){prefs.JiraPageSize=size;prefs.Save(prefsFile);}
            pageStep=page.Limit;
            filter=next;offset=page.Offset;total=page.Total;
            Ticket open=null;
            if(tableVisible && selected!=null)details.TryGetValue(selected.Key,out open);
            tickets.Clear();tickets.AddRange(page.Rows);details.Clear();
            if(open!=null)details[open.Key]=open;
            UpdateFilters();Module("Mine");
            UI<ScrollViewer>("NavScroll").ScrollToTop();
            if(tableVisible && (paging || (open!=null && page.Rows.Count>0)))
            {
                TableView();
                var table=UI<ListView>("IssueTable");
                if(table.Items.Count>0)table.ScrollIntoView(table.Items[0]);
                return;
            }
            var t=tickets.FirstOrDefault(x=>x.Key==jiraKey)??tickets.FirstOrDefault();
            if(t==null){Reset();Module("Mine");Mount(null);Say("没有符合筛选条件的 Jira 任务，可点击左侧「筛选」修改条件。");}
            else
            {
                var w=Active && workspace.Scope==client.Scope && workspace.Key==t.Key ? workspace:null;
                await SelectTicket(t,null,w);
            }
            if(tableVisible)TableView();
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
            Say("正在提交 "+key+"…");
            await Task.Run(()=>{
                if(mode=="Comment")api.Comment(key,text);
                else if(mode=="Edit" || mode=="Description")api.Update(key,fields);
                else if(mode=="Assign")api.Assign(key,option);
                else api.Move(key,option.Id,fields);
            });
            if(closed || api!=client || selected==null || selected.Key!=key)return;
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
                int index=tickets.FindIndex(x=>x.Key==key);
                if(index>=0)tickets[index]=fresh;
                if(selected==null || selected.Key!=key)return;
                selected=fresh;
                ShowFacts(fresh,false,mode=="Description" || mode=="Edit" || original.Raw!=fresh.Raw);
                if(current!=null)current.RefreshTicket(fresh,api);
                if(original.Summary!=fresh.Summary || original.Status!=fresh.Status || original.AssigneeId!=fresh.AssigneeId || original.Priority!=fresh.Priority)
                    UpdateIssueLink(fresh);
                if(mode=="Move" || original.Status!=fresh.Status)await QuickMoves(fresh);
                if(!closed && api==client && selected==fresh)Say(key+" 已更新。");
            }
            catch(Exception ex)
            {
                if(closed || api!=client)return;
                details.Remove(key);
                string reason=key+" 已提交，读取最新详情失败。"+ex.GetBaseException().Message;
                RecordFailure(reading,reason);
                Say(reason);
            }
        }
    }
}
