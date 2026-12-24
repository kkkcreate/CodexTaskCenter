using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace TaskCenter
{
    // 只拆分可由基础控件完整表达的条件，其他表达式保留原文，避免丢失收藏的限定范围。
    sealed class SavedSearch
    {
        internal readonly FilterOption[][] Terms=Enumerable.Range(0,5).Select(i=>new FilterOption[0]).ToArray();
        internal string Keyword="",Remaining="",OriginalBasic;
        static readonly string[] keys={"project","issuetype","status","assignee","resolution"};
        static readonly Dictionary<string,string> labels=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
            {"To Do","待办"},{"In Progress","处理中"},{"Reopened","重新打开"},{"Closed","关闭"},{"Resolved","已解决"},
            {"Done","完成"},{"Task","任务"},{"Bug","故障"},{"Story","故事"},{"Sub-task","子任务"},{"Fixed","已修复"}};
        static readonly Regex predicate=new Regex(@"^(project|issuetype|type|status|assignee|resolution|text|key|issuekey)\s*(=|~|in\b|is\s+not\b|is\b)\s*(.+)$",RegexOptions.IgnoreCase|RegexOptions.Singleline);
        static string[] Split(string text,string token)
        {
            int start=0,depth=0;
            char quote='\0';
            var parts=new List<string>();
            for(int i=0;i<text.Length;i++)
            {
                char c=text[i];
                if(c=='\\'){i++;continue;}
                if(quote!='\0'){if(c==quote)quote='\0';continue;}
                if(c=='"' || c=='\''){quote=c;continue;}
                if(c=='('){depth++;continue;}
                if(c==')'){depth--;continue;}
                if(depth!=0 || String.Compare(text,i,token,0,token.Length,StringComparison.OrdinalIgnoreCase)!=0)continue;
                if(token!="," && (i==0 || !Char.IsWhiteSpace(text[i-1]) || i+token.Length==text.Length || !Char.IsWhiteSpace(text[i+token.Length])))continue;
                parts.Add(text.Substring(start,i-start).Trim());
                start=i+token.Length;i=start-1;
            }
            parts.Add(text.Substring(start).Trim());
            return parts.ToArray();
        }
        static string Literal(string value)
        {
            if(value.Length>=2 && (value[0]=='"' || value[0]=='\'') && value.Last()==value[0])
                return Regex.Replace(value.Substring(1,value.Length-2),@"\\([\\'\""])", "$1");
            return Regex.IsMatch(value,@"^[\w.@-]+$")?value:null;
        }
        static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        static async Task<FilterOption> Option(JiraClient api,int index,string raw)
        {
            if(index==3 && Same(raw,"currentUser()"))return new FilterOption(FilterOption.Me,"我");
            if(index==3 && Same(raw,"EMPTY"))return new FilterOption(FilterOption.Empty,"未分配");
            if(index==4 && (Same(raw,"Unresolved") || Same(raw,"EMPTY")))return new FilterOption(FilterOption.Empty,"未解决");
            string value=Literal(raw);
            if(String.IsNullOrEmpty(value))return null;
            if(index==3)return new FilterOption(value,Same(value,api.User) || (api.Self!=null && Same(value,api.Self.Account))?api.Display:value);
            var options=await api.FilterOptions(JiraBoard.searchFields[index]);
            var option=options.FirstOrDefault(o=>Same(o.Value,value) || Same(o.Name,value) || Same(o.Value,FilterOption.Canonical+value));
            string translated;
            if(option==null && index!=0 && labels.TryGetValue(value,out translated))option=options.FirstOrDefault(o=>o.Name==translated);
            return option;
        }
        async Task<bool> ReadClause(JiraClient api,string clause)
        {
            // 基础筛选里的「我、未分配、指定人员」和「未解决、指定结果」会生成同一字段的并列条件。
            if(clause.StartsWith("(") && clause.EndsWith(")"))
            {
                var parts=Split(clause.Substring(1,clause.Length-2),"OR");
                if(parts.Length<2 || parts.Any(p=>!predicate.IsMatch(p)))return false;
                var options=new List<FilterOption>();
                int field=-1;
                foreach(var part in parts)
                {
                    var sub=new SavedSearch();
                    if(!await sub.ReadClause(api,part))return false;
                    int next=Array.FindIndex(sub.Terms,t=>t.Length>0);
                    if(next<3 || (field!=-1 && field!=next) || Terms[next].Length!=0)return false;
                    field=next;options.AddRange(sub.Terms[next]);
                }
                Terms[field]=options.GroupBy(o=>o.Value).Select(g=>g.First()).ToArray();
                return true;
            }
            var m=predicate.Match(clause);
            if(!m.Success)return false;
            string key=m.Groups[1].Value.ToLowerInvariant(),op=m.Groups[2].Value.ToLowerInvariant(),raw=m.Groups[3].Value.Trim();
            if((key=="text" && op=="~") || ((key=="key" || key=="issuekey") && op=="="))
            {
                var literal=Literal(raw);
                if(Keyword!="" || String.IsNullOrEmpty(literal) || (key=="text")==JiraClient.ValidKey(literal.ToUpperInvariant()))return false;
                Keyword=literal;return true;
            }
            int index=Array.IndexOf(keys,key=="type"?"issuetype":key);
            if(index<0 || Terms[index].Length>0 || op=="~")return false;
            if(op=="is not" && index==4 && Same(raw,"EMPTY"))
            {
                Terms[index]=new[]{new FilterOption(FilterOption.Resolved,"已解决")};return true;
            }
            if(op=="in" && (!raw.StartsWith("(") || !raw.EndsWith(")")))return false;
            if(op.StartsWith("is") && (op!="is" || !Same(raw,"EMPTY")))return false;
            string[] values=op=="in"?Split(raw.Substring(1,raw.Length-2),","):new[]{raw};
            var selected=new List<FilterOption>();
            foreach(var value in values)
            {
                var option=await Option(api,index,value);
                if(option==null)return false;
                selected.Add(option);
            }
            Terms[index]=selected.ToArray();
            return true;
        }
        internal static async Task<SavedSearch> Read(JiraClient api,string query)
        {
            var result=new SavedSearch();
            string where=query.Substring(0,JiraBoard.OrderIndex(query)).Trim();
            var rest=new List<string>();
            if(Split(where,"OR").Length>1 || where.Contains("||") || where.Contains("&&"))rest.Add(where);
            else foreach(string clause in Split(where,"AND"))
            {
                if(clause=="")continue;
                try{if(await result.ReadClause(api,clause))continue;}
                catch(System.IO.IOException){ /* 字段列表暂时不可用，保留原始查询。 */ }
                rest.Add(clause);
            }
            result.Remaining=String.Join(" AND ",rest);
            var terms=result.Terms.Select(list=>list.Select(o=>o.Value)).ToArray();
            result.OriginalBasic=IssueFilter.Build(terms[0],terms[1],terms[2],terms[3],result.Keyword,terms[4]);
            return result;
        }
    }
}
