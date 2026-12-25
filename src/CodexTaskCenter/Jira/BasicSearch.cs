using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        internal static readonly string[] searchFields={"Project","Type","Status","User","Resolution"};
        readonly Dictionary<string,JiraMultiSelect> controls=new Dictionary<string,JiraMultiSelect>();
        static string FieldId(string prefix,string field){return prefix+(field=="Resolution"?"":"Filter")+field;}
        void SetupBasic(string prefix,Func<JiraClient> getApi)
        {
            var bar=UI<Grid>(prefix+"BasicBar");
            bar.SizeChanged+=(s,e)=>{
                bool compact=bar.ActualWidth<760;
                if(compact==(Grid.GetRow(bar.Children[3])==1))return;
                for(int i=0;i<bar.Children.Count;i++)
                {
                    var child=bar.Children[i];
                    Grid.SetRow(child,compact && i>=3?1:0);
                    Grid.SetColumn(child,compact && i<6?i%3*2:i);
                    Grid.SetColumnSpan(child,compact && i<6?2:1);
                }
            };
            var names=new[]{"项目","问题类型","状态","经办人","解决结果"};
            for(int i=0;i<searchFields.Length;i++)
            {
                string id=FieldId(prefix,searchFields[i]);
                controls[id]=new JiraMultiSelect(UI<ComboBox>(id),searchFields[i],names[i],getApi);
            }
        }
        void BasicPage(string prefix,IEnumerable<Ticket> page)
        {
            controls[prefix+"FilterProject"].Page(page.Select(t=>new FilterOption(t.Project,t.Project)));
            controls[prefix+"FilterType"].Page(page.Select(t=>new FilterOption(t.TypeId,t.Type)));
            controls[prefix+"FilterStatus"].Page(page.Select(t=>new FilterOption(t.StatusId,t.Status)));
            controls[prefix+"FilterUser"].Page(new[]{new FilterOption(FilterOption.Me,"我"),new FilterOption(FilterOption.Empty,"未分配")}
                .Concat(page.Select(t=>new FilterOption(t.AssigneeId,t.Assignee))));
            controls[prefix+"Resolution"].Page(new[]{new FilterOption(FilterOption.Empty,"未解决"),new FilterOption(FilterOption.Resolved,"已解决")}
                .Concat(page.Select(t=>new FilterOption(t.ResolutionId,t.Resolution))));
        }
        void ResetBasic(string prefix,FilterOption[][] terms=null)
        {
            for(int i=0;i<searchFields.Length;i++)
                controls[FieldId(prefix,searchFields[i])].Restore(terms==null?new FilterOption[0]:terms[i]);
            Box(prefix+"FilterText").Clear();
        }
        void ApplySavedFields(string prefix,IssueFilter saved)
        {
            var fields=saved.Fields;
            ResetBasic(prefix,fields==null?null:fields.Terms);
            if(fields!=null)Box(prefix+"FilterText").Text=fields.Keyword;
            if(prefix=="")RefreshFilterActions();
        }
        async Task SaveChanges()
        {
            var saved=filter.Saved;
            if(saved==null || client==null || (!saved.Owned && saved.Scope==null))return;
            var api=client;
            var next=BuildBasic("");
            if(next.Jql!=filter.Jql)await LoadPage(next,0);
            if(closed || api!=client || filter.Saved!=saved || saved==filter)return;
            string query=filter.Jql;
            var fields=await SavedSearch.Read(api,query);
            if(closed || client!=api || filter.Saved!=saved)return;
            if(saved.Favourite)
            {
                await Task.Run(()=>api.UpdateFavourite(saved,query));
                if(SuggestionFilter(api.Scope).Id==saved.RemoteId)suggestionTime=DateTime.MinValue;
            }
            else
            {
                if(saved.Scope!=api.Scope || !prefs.Filters.Contains(saved))throw new InvalidOperationException("该本机筛选器已更改，请重新选择。");
                var original=saved.Jql;
                saved.Jql=query;
                try{prefs.Save(prefsFile);}catch{saved.Jql=original;throw;}
            }
            saved.Jql=query;saved.Fields=fields;
            if(closed || api!=client || filter.Saved!=saved)return;
            filter=saved;UpdateFilters();ApplySavedFields("",saved);
            if(!Filters.IsVisible)ReportResult("已保存筛选器「"+saved.Name+"」");
        }
        // 每次从原收藏开始组合，避免改选时重复叠加旧条件。排序始终放在最外层。
        internal static IssueFilter Refine(IssueFilter current,string basic)
        {
            var saved=current==null?null:current.Saved;
            if(saved==null)return new IssueFilter{Name="自定义查询",Jql=basic};
            int at=OrderIndex(basic);
            string extra=basic.Substring(0,at).Trim();
            var fields=saved.Fields;
            string condition=fields==null?saved.Jql.Substring(0,OrderIndex(saved.Jql)).Trim():fields.Remaining;
            string order=current.Jql.Substring(OrderIndex(current.Jql));
            bool unchanged=fields==null?extra=="":basic==fields.OriginalBasic;
            if(unchanged && order==saved.Jql.Substring(OrderIndex(saved.Jql)))return saved;
            if(unchanged){condition=saved.Jql.Substring(0,OrderIndex(saved.Jql)).Trim();extra="";}
            if(extra!="")condition=condition==""?extra:"("+condition+") AND "+extra;
            return new IssueFilter{Name=saved.Name,Basis=saved,Jql=(condition+" "+order).Trim()};
        }
        IssueFilter BuildBasic(string prefix)
        {
            var terms=searchFields.Select(field=>controls[FieldId(prefix,field)].Values).ToArray();
            var basic=IssueFilter.Build(terms[0],terms[1],terms[2],terms[3],Box(prefix+"FilterText").Text.Trim(),terms[4]);
            return Refine(prefix==""?filter:pickQuery,basic);
        }
    }
}
