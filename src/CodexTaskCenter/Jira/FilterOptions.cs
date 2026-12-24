using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed class FilterOption
    {
        public const string Me="\0me",Empty="\0empty",Resolved="\0resolved",Canonical="\0status:";
        public readonly string Value,Name,Group;
        public FilterOption(string value,string name,string group="")
        {
            Value=value; Name=name; Group=group;
        }
    }
    sealed partial class JiraClient
    {
        // 同一登录会话复用字段列表。失败不缓存，重新打开下拉框时可再次加载。
        readonly Dictionary<string,Task<FilterOption[]>> options=new Dictionary<string,Task<FilterOption[]>>();
        internal Task<FilterOption[]> FilterOptions(string field,string term="")
        {
            if(field=="User")return Task.Run(()=>ListAt("user/search?username="+Uri.EscapeDataString(term)+"&maxResults=40")
                .Where(x=>S(x,"name")!="").Select(x=>new FilterOption(S(x,"name"),S(x,"displayName"))).ToArray());
            lock(options)
            {
                Task<FilterOption[]> cached;
                if(options.TryGetValue(field,out cached) && !cached.IsFaulted && !cached.IsCanceled)return cached;
                return options[field]=Task.Run(()=>{
                    string endpoint=field=="Type"?"issuetype":field.ToLowerInvariant();
                    var result=ListAt(endpoint).Select(x=>new FilterOption(S(x,field=="Project"?"key":"id"),S(x,"name"),
                        field!="Type"?"":S(x,"subtask")=="True"?"子任务问题类型":"标准问题类型"))
                        .Where(v=>v.Value!="" && v.Name!="").ToList();
                    // 部分站点的工作流列表不含旧状态，但保存的查询仍可使用这些名称。
                    if(field=="Status" && !result.Any(v=>v.Name=="重新打开" || v.Name=="Reopened"))
                    {
                        try
                        {
                            var hints=Items(Fetch("jql/autocompletedata/suggestions?fieldName=status&fieldValue=Reopened"),"results");
                            if(hints.Any(h=>S(h,"value").Trim('"')=="Reopened"))
                                result.Add(new FilterOption(FilterOption.Canonical+"Reopened","重新打开"));
                        }
                        catch(System.IO.IOException){ /* 补全接口不可用时仍展示已取得的工作流状态。 */ }
                    }
                    return result.ToArray();
                });
            }
        }
        internal void RefreshOptions(){lock(options)options.Clear();}
    }
}
