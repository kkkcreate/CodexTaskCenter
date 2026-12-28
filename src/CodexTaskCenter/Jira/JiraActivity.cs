using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed partial class JiraClient
    {
        static string NameOf(object value)
        {
            if(value==null)return "";
            var obj=value as Map;
            if(obj!=null)
            {
                string label=new[]{"value","displayName","name","key","id"}.Select(k=>S(obj,k)).FirstOrDefault(x=>x!="")??"";
                string child=NameOf(Get(obj,"child"));
                return JiraRich.Field(label)+(child!=""?" / "+child:"");
            }
            if(value is bool)return (bool)value?"是":"否";
            if(!(value is string) && value is System.Collections.IEnumerable)
                return String.Join("、",((System.Collections.IEnumerable)value).Cast<object>().Select(NameOf).Where(x=>x!=""));
            return JiraRich.Field(Convert.ToString(value));
        }
        static string Custom(Map fields,Map names,string label)
        {
            if(names==null)return "未返回";
            var keys=names.Where(x=>Regex.Replace(Convert.ToString(x.Value),@"[\s：:]","")==label).Select(x=>x.Key).Where(fields.ContainsKey).ToList();
            if(keys.Count==0)return "未返回";
            var values=keys.Select(k=>NameOf(fields[k])).Where(x=>x!="").Distinct().ToArray();
            return values.Length==0?"无":String.Join("、",values);
        }
        // 详情首屏可能只返回部分评论和工时。按服务端实际返回的数量继续读取，缺少权限时保留可见记录。
        List<Map> AllEntries(Ticket t,Map data,string endpoint,string field,string label)
        {
            var rows=Items(data,field).ToList();
            int total=Convert.ToInt32(Get(data,"total"));
            if(data==null && endpoint=="changelog"){t.Warnings.Add("未返回改动记录");return rows;}
            if(data!=null && rows.Count>=total)return rows;
            var known=new HashSet<string>(rows.Select(x=>S(x,"id")));
            int offset=Convert.ToInt32(Get(data,"startAt"))>0?0:rows.Count;
            try
            {
                do
                {
                    var result=Fetch(Issue(t.Key)+"/"+endpoint+"?startAt="+offset+"&maxResults=100"+(endpoint=="comment"?"&expand=renderedBody":""));
                    var page=Items(result,field).ToList();
                    if(endpoint=="changelog" && page.Count==0)page=Items(result,"values").ToList();
                    total=Math.Max(total,Convert.ToInt32(Get(result,"total")));
                    int before=rows.Count;
                    foreach(var row in page)if(known.Add(S(row,"id")))rows.Add(row);
                    if(before==rows.Count || page.Count==0)break;
                    offset+=page.Count;
                }while(rows.Count<total);
            }
            catch(Exception){t.Warnings.Add(label+"未完整返回");return rows;}
            if(rows.Count<total)t.Warnings.Add(label+"仅返回 "+rows.Count+" / "+total);
            return rows;
        }
        static string Change(Map item)
        {
            string field=S(item,"field");
            switch(field.ToLowerInvariant())
            {
                case "status":field="状态";break;
                case "assignee":field="经办人";break;
                case "reporter":field="报告人";break;
                case "priority":field="优先级";break;
                case "resolution":field="解决结果";break;
                case "summary":field="概要";break;
                case "description":field="描述";break;
            }
            string a=S(item,"fromString"),b=S(item,"toString");
            if(a=="")a=S(item,"from");
            if(b=="")b=S(item,"to");
            return JiraRich.Field(field)+"    "+(a==""?"无":JiraRich.Field(a))+"  →  "+(b==""?"无":JiraRich.Field(b));
        }
        static string ValueChange(Map x,string name)
        {
            string value=JiraRich.Field(S(x,name+"String")),id=S(x,name);
            if(value=="")return id==""?"无":JiraRich.Field(id);
            return value+(id!="" && id!=value && id.Length<40 && !JiraRich.IsMarkup(id)?" [ "+id+" ]":"");
        }
        JiraNote Note(string kind,Map obj,string date,string body)
        {
            DateTimeOffset at;
            DateTimeOffset.TryParse(date,out at);
            var author=M(obj,"author");
            return new JiraNote{Kind=kind,At=at,Author=NameOf(author),Time=Date(date),Body=body,
                Person=Person(author)};
        }
        void Populate(Ticket t,Map obj)
        {
            var f=M(obj,"fields");
            var names=M(obj,"names");
            var rich=M(obj,"renderedFields");
            foreach(var pair in f.Where(x=>x.Key.StartsWith("customfield_") || x.Key=="issuetype" || x.Key=="components"))
            {
                var many=pair.Value as object[];
                t.OptionNames[pair.Key]=(many??new object[]{pair.Value}).Select(NameOf).Where(x=>!String.IsNullOrEmpty(x)).ToArray();
            }
            if(S(f,"created")!="")t.Creation=Note("创建问题",new Map{{"author",Get(f,"creator")??Get(f,"reporter")}},S(f,"created"),"");
            t.Product=Custom(f,names,"是否为产品功能");
            t.Release=Custom(f,names,"发布内容清单");
            t.Config=Custom(f,names,"配置更新说明");
            t.Components=NameOf(Get(f,"components"));t.Labels=NameOf(Get(f,"labels"));
            t.Category=S(M(M(f,"status"),"statusCategory"),"key");
            t.ParentKey=S(M(f,"parent"),"key");
            ReadRelations(t,f);
            ReadSubtasks(t,f);
            t.Parent=t.ParentKey+" "+JiraRich.Field(S(M(M(f,"parent"),"fields"),"summary"));
            t.ProjectName=NameOf(Get(f,"project"));
            t.RichDescription=JiraRich.Pick(t.Description,S(rich,"description"));
            t.Description=JiraRich.Plain(t.RichDescription);
            var rendered=Items(M(rich,"comment"),"comments").ToList();
            foreach(var c in AllEntries(t,M(f,"comment"),"comment","comments","注释"))
            {
                var rc=rendered.FirstOrDefault(x=>S(c,"id")!="" && S(c,"id")==S(x,"id"));
                string html=S(rc,"body");
                if(html=="")html=S(c,"renderedBody");
                t.Notes.Add(Note("注释",c,S(c,"created"),JiraRich.Pick(S(c,"body"),html)));
            }
            // 图片单独作为附件，空注释的作者与时间不能生成一份工单文本。
            t.Comments=String.Join("\n\n",t.Notes.Select(x=>new{Note=x,Text=JiraRich.Plain(x.Body)})
                .Where(x=>Ticket.HasText(x.Text)).Select(x=>x.Note.Author+"  ·  "+x.Note.Time+"\n"+x.Text));
            foreach(var w in AllEntries(t,M(f,"worklog"),"worklog","worklogs","工作日志"))
            {
                string duration=S(w,"timeSpent");
                if(duration=="")duration=S(w,"timeSpentSeconds")+" 秒";
                string html="<strong>用时 "+WebUtility.HtmlEncode(duration)+"</strong>　开始于 "+WebUtility.HtmlEncode(Date(S(w,"started")))+"<br/>"+
                    JiraRich.Pick(S(w,"comment"),S(w,"renderedComment"));
                t.Notes.Add(Note("工作日志",w,S(w,"created")==""?S(w,"started"):S(w,"created"),html));
            }
            foreach(var h in AllEntries(t,M(obj,"changelog"),"changelog","histories","改动记录"))
            {
                var body=String.Join("<br/>",Items(h,"items").Select(x=>WebUtility.HtmlEncode(Change(x))));
                var change=Note("改动记录",h,S(h,"created"),body);
                change.Changes=Items(h,"items").Select(x=>new[]{Change(x).Split(new[]{"    "},StringSplitOptions.None)[0],
                    ValueChange(x,"from"),ValueChange(x,"to")}).ToArray();
                t.Notes.Add(change);
            }
            t.Notes=t.Notes.OrderByDescending(x=>x.At).ToList();
        }
    }
}
