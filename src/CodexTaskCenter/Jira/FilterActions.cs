using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        bool namingFilter;
        void SetupSaveActions()
        {
            Btn("FilterTable").Click+=(s,e)=>NameFilter();
            Btn("FilterMore").Click+=(s,e)=>MoreFilters();
            Btn("CancelFilter").Click+=(s,e)=>DismissFilter();
            Btn("SaveFilter").Click+=async(s,e)=>await SaveAs();
            Box("FilterName").TextChanged+=(s,e)=>Btn("SaveFilter").IsEnabled=!Busy && !String.IsNullOrWhiteSpace(Box("FilterName").Text);
            UI<Border>("SaveBar").PreviewKeyDown+=async(s,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;DismissFilter();}
                if(e.Key==Key.Enter && Btn("SaveFilter").IsEnabled && !e.IsRepeat){e.Handled=true;await SaveAs();}
            };
            Job("SaveChanges",SaveChanges);
            foreach(string field in searchFields)controls[FieldId("",field)].Changed+=RefreshFilterActions;
            Box("FilterText").TextChanged+=(s,e)=>RefreshFilterActions();
        }
        void RefreshFilterActions()
        {
            if(filter==null || updatingFilters)return;
            var saved=filter.Saved;
            bool edited=false;
            try{edited=saved!=null && BuildBasic("").Jql!=saved.Jql;}
            catch(ArgumentException){edited=saved!=null;}
            bool overwrite=edited && (saved.Owned || saved.Scope!=null);
            Show("Modified",edited);Show("SaveChanges",overwrite);Show("FilterTable",!overwrite);
            Show("FilterMore",edited || (saved!=null && saved.Scope!=null));
            Btn("FilterTable").Content=saved==null?"保存":"保存为";
            Btn("FilterTable").ToolTip="保存为新的 Jira 收藏筛选器";
            Btn("SaveChanges").ToolTip=saved!=null && saved.Favourite?"更新 Jira 上的 "+saved.Name:"更新当前本机筛选器";
        }
        void MoreFilters()
        {
            var saved=filter.Saved;
            if(saved==null || Busy)return;
            var button=Btn("FilterMore");
            var menu=new ContextMenu{PlacementTarget=button,Placement=PlacementMode.Bottom,
                Style=(Style)Root.FindResource("workflowMenu")};
            Action<string,Action> add=(label,action)=>{
                var item=new MenuItem{Header=label,Style=(Style)Root.FindResource("workflowItems")};
                item.Click+=(s,e)=>{menu.IsOpen=false;action();};
                menu.Items.Add(item);
            };
            if(Btn("SaveChanges").Visibility==Visibility.Visible)add("保存为",NameFilter);
            if(UI<Border>("Modified").Visibility==Visibility.Visible)
                add("放弃修改",async()=>await RunAction(()=>LoadPage(saved,0,0,false,true)));
            if(saved.Scope!=null)add("移除本机筛选器",()=>RemoveLocal(saved));
            menu.Closed+=(s,e)=>{button.ClearValue(Control.BackgroundProperty);button.ClearValue(Control.ForegroundProperty);};
            button.Background=Ink("#354969");button.Foreground=Ink("#FFFFFF");
            DropMenu.Toggle(menu);
        }
        void RemoveLocal(IssueFilter saved)
        {
            if(client==null || saved.Scope!=client.Scope || !prefs.Filters.Contains(saved))return;
            if(!InlinePrompt.ConfirmRemoval("确认删除本机筛选器？","「"+saved.Name+"」将从当前账号的本机筛选器中删除，Jira 上的筛选器会保留。"))return;
            var old=prefs.Filters;
            prefs.Filters=old.Where(f=>f!=saved).ToList();
            try{prefs.Save(prefsFile);}catch(Exception ex){prefs.Filters=old;Fail(ex);return;}
            filter=new IssueFilter{Name="自定义查询",Jql=filter.Jql};
            UpdateFilters();
        }
        void NameFilter()
        {
            if(client==null || Busy || namingFilter)return;
            namingFilter=true;
            Box("FilterName").Clear();
            Label("FilterHint").Text="为此筛选器输入一个名称，将保存到当前 Jira 账号。";
            Label("FilterHint").Foreground=Ink("#64758B");
            Show("SaveBar",true);
            Box("FilterName").Focus();
        }
        void DismissFilter()
        {
            if(Busy || !namingFilter)return;
            namingFilter=false;Show("SaveBar",false);
            Btn("FilterTable").Focus();
        }
        async Task SaveAs()
        {
            string name=Box("FilterName").Text.Trim();
            if(!namingFilter || client==null || Busy || name=="")return;
            var api=client;
            Busy=true;Btn("SaveFilter").IsEnabled=Btn("CancelFilter").IsEnabled=Box("FilterName").IsEnabled=false;
            using(Track("正在保存筛选器"))
            try
            {
                if(favourites.Any(f=>f.Owned && f.Name=="★  "+name))throw new ArgumentException("已有同名筛选器，请换一个名称。");
                var query=BuildBasic("");
                if(filter.Saved==null)
                {
                    var terms=query.Jql.Substring(0,OrderIndex(query.Jql)).Trim();
                    if(terms=="" || terms==filter.Jql.Substring(0,OrderIndex(filter.Jql)).Trim())query=filter;
                }
                if(query.Jql!=filter.Jql)await LoadPage(query,0);
                if(closed || api!=client)return;
                var fields=await SavedSearch.Read(api,query.Jql);
                if(closed || api!=client)return;
                var created=await Task.Run(()=>api.CreateFavourite(name,query.Jql));
                if(closed || api!=client)return;
                created.Fields=fields;
                favourites.Add(created);filter=created;UpdateFilters();ApplySavedFields("",created);
                namingFilter=false;Show("SaveBar",false);
                if(!Filters.IsVisible)ReportResult("已保存筛选器「"+name+"」");
            }
            catch(Exception ex)
            {
                ReportError("保存筛选器失败",ex);
            }
            finally
            {
                Busy=false;
                Btn("CancelFilter").IsEnabled=Box("FilterName").IsEnabled=true;
                Btn("SaveFilter").IsEnabled=Box("FilterName").Text.Trim()!="";
                if(namingFilter)Box("FilterName").Focus();else Filters.Focus();
            }
        }
    }
}
