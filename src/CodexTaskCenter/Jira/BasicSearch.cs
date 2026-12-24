using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        static readonly string[] searchFields={"Project","Type","Status","User","Resolution"};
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
        // 每次从原收藏开始组合，避免改选时重复叠加旧条件。排序始终放在最外层。
        internal static IssueFilter Refine(IssueFilter current,string basic)
        {
            var saved=current==null?null:current.Saved;
            if(saved==null)return new IssueFilter{Name="自定义查询",Jql=basic};
            int at=OrderIndex(basic);
            string extra=basic.Substring(0,at).Trim();
            string condition=saved.Jql.Substring(0,OrderIndex(saved.Jql)).Trim();
            string order=current.Jql.Substring(OrderIndex(current.Jql));
            if(extra=="" && order==saved.Jql.Substring(OrderIndex(saved.Jql)))return saved;
            if(order=="")order=basic.Substring(at);
            if(extra!="")condition=condition==""?extra:"("+condition+") AND "+extra;
            return new IssueFilter{Name=saved.Name+(extra==""?"":" · 筛选"),Basis=saved,Jql=(condition+" "+order).Trim()};
        }
        IssueFilter BuildBasic(string prefix)
        {
            var terms=searchFields.Select(field=>controls[FieldId(prefix,field)].Values).ToArray();
            var basic=IssueFilter.Build(terms[0],terms[1],terms[2],terms[3],Box(prefix+"FilterText").Text.Trim(),terms[4]);
            return Refine(prefix==""?filter:pickQuery,basic);
        }
    }
}
