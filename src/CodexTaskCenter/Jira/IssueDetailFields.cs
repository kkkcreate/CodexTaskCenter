using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed class IssueDetailField
    {
        internal string Label,Id,Text;
        internal bool Right;

        // 状态和优先级可在详情中直接修改，重绘时始终使用当前工单的值。
        internal string Value(Ticket issue)
        {
            switch(Id)
            {
                case "type":case "issuetype":return issue.Type;
                case "priority":return issue.Priority;
                case "components":return issue.Components;
                case "labels":return issue.Labels;
                case "status":return issue.Status;
                case "resolution":return String.IsNullOrEmpty(issue.Resolution)?"未解决":issue.Resolution;
                default:return Text;
            }
        }

        // 网页不可用时只用接口已提供的字段，不为缺失的字段补占位行。
        internal static IEnumerable<IssueDetailField> Fallback(Ticket issue)
        {
            var fields=new[]{
                new IssueDetailField{Label="类型",Id="type"},
                new IssueDetailField{Label="优先级",Id="priority"},
                new IssueDetailField{Label="模块",Id="components"},
                new IssueDetailField{Label="标签",Id="labels"},
                new IssueDetailField{Label="是否为产品功能",Text=issue.Product},
                new IssueDetailField{Label="发布内容清单",Text=issue.Release},
                new IssueDetailField{Label="配置更新说明",Text=issue.Config},
                new IssueDetailField{Label="状态",Id="status",Right=true},
                new IssueDetailField{Label="解决结果",Id="resolution",Right=true}
            };
            return fields.Where(x=>{
                string value=x.Value(issue);
                return !String.IsNullOrWhiteSpace(value) && value!="未返回" && value!="无";
            });
        }
    }

    static partial class JiraRich
    {
        // 只读取 Jira 详情列表的直接子项。标签、版本等字段内部也可能包含多层列表。
        internal static List<IssueDetailField> DetailFields(string html)
        {
            html=hidden.Replace(html,"");
            var root=Regex.Match(html,@"(?is)<[ou]l\b[^>]*\sid\s*=\s*['""]issuedetails['""][^>]*>");
            if(!root.Success)return null;
            var list=new List<IssueDetailField>();
            int depth=1,start=-1;
            string[] classes=null;
            var tag=new Regex(@"(?is)<(/?)([ou]l|li)\b[^>]*>");
            for(var m=tag.Match(html,root.Index+root.Length);m.Success;m=m.NextMatch())
            {
                bool closing=m.Groups[1].Length!=0;
                if(!m.Groups[2].Value.Equals("li",StringComparison.OrdinalIgnoreCase))
                {
                    depth+=closing?-1:1;
                    if(depth==0)return list.Count>0?list:null;
                    continue;
                }
                if(depth!=1)continue;
                if(!closing)
                {
                    classes=Regex.Split(Attribute(m.Value,"class"),@"\s+");
                    start=classes.Contains("item") && !classes.Contains("hidden") && Attribute(m.Value,"aria-hidden")!="true"?
                        m.Index+m.Length:-1;
                    continue;
                }
                if(start<0)continue;
                string row=html.Substring(start,m.Index-start);
                start=-1;
                var caption=Regex.Match(row,@"(?is)<strong\b[^>]*>(.*?)</strong\s*>");
                if(!caption.Success)continue;
                string label=Plain(caption.Groups[1].Value).Trim().TrimEnd(':','：').Trim();
                if(label=="")continue;
                string id="";
                foreach(Match part in Regex.Matches(row,@"(?is)<(?:span|div)\b[^>]*>"))
                {
                    string key=Attribute(part.Value,"id");
                    if(key.StartsWith("wrap-"))id=key.Substring(5);
                    if(!Regex.Split(Attribute(part.Value,"class"),@"\s+").Contains("value"))continue;
                    if(key!="")id=Regex.Replace(key,@"-val$","");
                    break;
                }
                list.Add(new IssueDetailField{Id=id,Label=label,Right=classes.Contains("item-right"),
                    Text=Plain(row.Substring(caption.Index+caption.Length)).Trim()});
            }
            return null;
        }
    }

    sealed partial class JiraClient
    {
        // REST 的 fields=*all 包括当前查看界面没有使用的默认值，不能据此判断哪些行可见。
        List<IssueDetailField> ReadDetailFields(string key,Map obj)
        {
            var req=(HttpWebRequest)WebRequest.Create(Url+"/browse/"+key);
            req.AllowAutoRedirect=false;
            req.Timeout=req.ReadWriteTimeout=3500;
            req.Accept="text/html";
            req.Headers[HttpRequestHeader.Authorization]=authorization;
            req.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
            try
            {
                using(var res=(HttpWebResponse)req.GetResponse())
                {
                    if(res.StatusCode!=HttpStatusCode.OK || !res.ContentType.StartsWith("text/html",StringComparison.OrdinalIgnoreCase))return null;
                    using(var reader=new StreamReader(res.GetResponseStream(),Encoding.UTF8))
                    {
                        var buffer=new char[8192];
                        var page=new StringBuilder();
                        while(page.Length<1024*1024)
                        {
                            int length=reader.ReadBlock(buffer,0,buffer.Length);
                            if(length==0)break;
                            page.Append(buffer,0,length);
                            // 详情位于描述和活动日志之前，无需解析整页历史。
                            int tail=Math.Min(page.Length,length+64);
                            string chunk=page.ToString(page.Length-tail,tail);
                            if(chunk.Contains("id=\"descriptionmodule\"") || chunk.Contains("id=\"activitymodule\""))break;
                        }
                        var rows=JiraRich.DetailFields(page.ToString());
                        if(rows==null)return null;
                        var fields=M(obj,"fields");
                        var names=M(obj,"names");
                        foreach(var row in rows)
                        {
                            if(row.Id=="" && names!=null)
                                row.Id=names.FirstOrDefault(x=>Convert.ToString(x.Value)==row.Label).Key;
                            if(String.IsNullOrEmpty(row.Id) || !fields.ContainsKey(row.Id))continue;
                            var value=NameOf(fields[row.Id]);
                            if(value!="")row.Text=value;
                        }
                        return rows;
                    }
                }
            }
            catch(WebException ex){if(ex.Response!=null)ex.Response.Dispose();}
            catch(IOException){}
            catch(RegexMatchTimeoutException){}
            return null;
        }
    }
}
