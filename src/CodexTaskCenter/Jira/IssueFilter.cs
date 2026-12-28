using System;
using System.Collections.Generic;
using System.Linq;

namespace TaskCenter
{
    sealed class IssuePage
    {
        public int Total,Offset,Limit;
        public List<Ticket> Rows;
    }
    sealed class Choice
    {
        public string Id,Name;
        // Jira 流转的动作名和目标状态名可能不同，详情中的状态下拉只展示后者。
        internal string TargetStatus;
        internal string TransitionHint {get{return String.IsNullOrWhiteSpace(TargetStatus) || TargetStatus==Name?null:TargetStatus;}}
        public string DisplayName {get{return String.IsNullOrEmpty(Name)?"无":Name;}}
        public System.Windows.Media.Geometry Mark {get{return JiraBoard.PriorityMark(Name);}}
        public string Tone {get{return JiraBoard.PriorityInk(Name);}}
        public JiraPerson Person;
        public bool Unassign;
        public List<ExtraField> Fields=new List<ExtraField>();
        public List<string> Unsupported=new List<string>();
        public override string ToString(){return Name;}
    }
    sealed class ExtraField
    {
        public string Key,Label;
        public bool Required,Multiple;
        public List<Choice> Options;
    }
    sealed class IssueFilter
    {
        public string Name {get;set;}
        public string Jql {get;set;}
        public string Scope {get;set;}
        internal bool Favourite,Owned;
        internal string RemoteId;
        internal SavedSearch Fields;
        internal IssueFilter Basis;
        internal IssueFilter Saved {get{return Basis??(Favourite || Scope!=null?this:null);}}
        internal IssueFilter SortBy(string field)
        {
            return new IssueFilter{Name=Name,Jql=JiraBoard.Sorted(Jql,field),Scope=Scope,Basis=Saved};
        }
        public override string ToString(){return (Scope==null?"":"本机 · ")+Name;}
        public static IEnumerable<IssueFilter> Defaults()
        {
            string order=" ORDER BY priority DESC, updated DESC";
            yield return new IssueFilter{Name="我的未完成",Jql="assignee = currentUser() AND statusCategory != Done"+order};
            yield return new IssueFilter{Name="我的任务 · 含近期完成",Jql="assignee = currentUser() AND (statusCategory != Done OR updated >= -30d)"+order};
            yield return new IssueFilter{Name="我报告的问题",Jql="reporter = currentUser()"+order};
            yield return new IssueFilter{Name="所有未解决",Jql="resolution = Unresolved"+order};
            yield return new IssueFilter{Name="最近创建",Jql="created >= -7d ORDER BY created DESC"};
            yield return new IssueFilter{Name="最近解决",Jql="resolved >= -7d ORDER BY resolved DESC"};
            yield return new IssueFilter{Name="最近更新",Jql="updated >= -7d ORDER BY updated DESC, key DESC"};
            yield return new IssueFilter{Name="全部问题",Jql="ORDER BY updated DESC, key DESC"};
        }
        static string Quote(string value)
        {
            if(value.Any(Char.IsControl))throw new ArgumentException("筛选条件不能包含控制字符。");
            return "\""+value.Replace("\\","\\\\").Replace("\"","\\\"")+"\"";
        }
        static string In(string field,IEnumerable<string> values,bool byId)
        {
            var items=values.Distinct().Select(v=>{
                if(!byId)return Quote(v);
                if(field=="status" && v.StartsWith(FilterOption.Canonical,StringComparison.Ordinal))
                    return Quote(v.Substring(FilterOption.Canonical.Length));
                if(String.IsNullOrEmpty(v) || !v.All(c=>c>='0' && c<='9'))
                    throw new ArgumentException("请从 Jira 列表重新选择筛选项。");
                return v;
            }).ToArray();
            return items.Length==0?null:field+" in ("+String.Join(", ",items)+")";
        }
        static string Either(params string[] terms)
        {
            var parts=terms.Where(t=>t!=null).ToArray();
            return parts.Length<2?parts.FirstOrDefault():"("+String.Join(" OR ",parts)+")";
        }
        // 中文翻译只用于显示，工作流、类型和解决结果按当前站点提供的编号查询。
        public static string Build(IEnumerable<string> projects,IEnumerable<string> types,IEnumerable<string> statuses,
            IEnumerable<string> users,string text,IEnumerable<string> resolutions)
        {
            var parts=new List<string>{In("project",projects,false),In("issuetype",types,true),In("status",statuses,true)};
            parts.Add(Either(users.Contains(FilterOption.Me)?"assignee = currentUser()":null,
                users.Contains(FilterOption.Empty)?"assignee is EMPTY":null,
                In("assignee",users.Where(u=>u!=FilterOption.Me && u!=FilterOption.Empty),false)));
            bool empty=resolutions.Contains(FilterOption.Empty),resolved=resolutions.Contains(FilterOption.Resolved);
            if(!empty || !resolved)parts.Add(Either(empty?"resolution is EMPTY":null,
                resolved?"resolution is not EMPTY":In("resolution",resolutions.Where(v=>v!=FilterOption.Empty),true)));
            if(text.Length>0)parts.Add(JiraClient.ValidKey(text.ToUpperInvariant())?"key = "+text.ToUpperInvariant():"text ~ "+Quote(text));
            return (String.Join(" AND ",parts.Where(t=>t!=null))+" ORDER BY priority DESC, updated DESC").TrimStart();
        }
    }
}
