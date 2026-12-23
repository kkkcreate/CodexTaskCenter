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
        static void In(List<string> parts,string key,string value)
        {
            var names=value.Split(',','，').Select(s=>s.Trim()).Where(s=>s!="").Select(Quote).ToArray();
            if(names.Length>0)parts.Add(key+" in ("+String.Join(", ",names)+")");
        }
        public static string Build(string project,string type,string statuses,string assignee,string text,int resolution)
        {
            var parts=new List<string>();
            In(parts,"project",project);In(parts,"issuetype",type);In(parts,"status",statuses);
            if(assignee=="我")parts.Add("assignee = currentUser()");
            else if(assignee=="未分配")parts.Add("assignee is EMPTY");
            else In(parts,"assignee",assignee);
            if(resolution>0)parts.Add(resolution==1?"resolution is EMPTY":"resolution is not EMPTY");
            if(text.Length>0)parts.Add(JiraClient.ValidKey(text.ToUpperInvariant())?"key = "+text.ToUpperInvariant():"text ~ "+Quote(text));
            return (parts.Count>0?String.Join(" AND ",parts)+" ":"")+"ORDER BY priority DESC, updated DESC";
        }
    }
}
