using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TaskCenter
{
    // 以每个补丁应用后的行号记录新增区间。后续删除这些行时抵消新增，不重复计入删除。
    sealed class TurnFile
    {
        struct Span {public long Start,End;}
        readonly List<Span> additions=new List<Span>();
        public readonly List<FileStep> Patches=new List<FileStep>();
        public readonly string Path;
        public int Added,Deleted;

        internal TurnFile(string path){Path=path;}

        void Replace(long start,int remove,int add)
        {
            if(remove==0 && add==0)return;
            long end=start+remove;
            int cancelled=0;
            for(int i=additions.Count-1;i>=0;i--)
            {
                var span=additions[i];
                if(span.End<=start)break;
                if(span.Start>=end)
                {
                    span.Start+=add-remove;span.End+=add-remove;
                    additions[i]=span;
                    continue;
                }
                cancelled+=(int)(Math.Min(end,span.End)-Math.Max(start,span.Start));
                if(span.Start<start && span.End>end)
                {
                    span.End+=add-remove;
                    additions[i]=span;
                    add=0;
                    break;
                }
                if(span.Start<start)span.End=start;
                else if(span.End>end){span.Start=start+add;span.End+=add-remove;}
                else{additions.RemoveAt(i);continue;}
                additions[i]=span;
            }
            if(add>0)
            {
                int index=additions.Count;
                while(index>0 && additions[index-1].Start>=start)index--;
                additions.Insert(index,new Span{Start=start,End=start+add});
            }
            Deleted+=remove-cancelled;
        }

        static readonly Regex Hunk=new Regex(@"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@");
        internal void Apply(FileStep file)
        {
            Patches.Add(file);
            if(file.Kind=="add" || file.Kind=="delete")Replace(1,file.Deleted,file.Added);
            else
            {
                long start=1;
                int remove=0,add=0;
                bool hunk=false;
                using(var input=new StringReader(file.Diff))
                {
                    string line;
                    while((line=input.ReadLine())!=null)
                    {
                        if(line.StartsWith("@@"))
                        {
                            Replace(start,remove,add);remove=add=0;
                            var match=Hunk.Match(line);
                            int next;
                            if(match.Success && int.TryParse(match.Groups[1].Value,out next))
                                start=(long)next+(match.Groups[2].Value=="0"?1:0);
                            hunk=true;
                        }
                        else if(line.StartsWith("\\") || !hunk && (line.StartsWith("--- ") || line.StartsWith("+++ ")))continue;
                        else if(line.StartsWith("+"))add++;
                        else if(line.StartsWith("-"))remove++;
                        else if(line.Length==0 || line[0]==' ')
                        {
                            Replace(start,remove,add);start+=add+1;
                            remove=add=0;
                        }
                    }
                    Replace(start,remove,add);
                }
            }
            Added=additions.Sum(a=>(int)(a.End-a.Start));
        }
    }

    sealed class TurnPage
    {
        public Uri Address;
        public string Title;
        // 只接受预览工具输出的本机页面。云端分享链接、普通消息和任意命令中的网址均不用于自动打开。
        internal static Uri LocalAddress(string output)
        {
            var link=Regex.Match(output,@"(?im)^[ \t]*(?:Open|Local):[ \t]+(https?://(?:localhost|127\.0\.0\.1):[0-9]{1,5}/html/[a-z0-9_-]+/?(?:\?key=[a-z0-9._~-]+)?)[ \t]*\r?$");
            Uri uri;
            return link.Success && Uri.TryCreate(link.Groups[1].Value,UriKind.Absolute,out uri) && uri.IsLoopback && uri.Port>0?uri:null;
        }
        internal static TurnPage Parse(string output)
        {
            var slug=Regex.Match(output,@"(?m)^[ \t]*Artifact:[ \t]+html/([\w-]+)[ \t]*\r?$");
            var uri=LocalAddress(output);
            if(!slug.Success || uri==null)return null;
            string name=slug.Groups[1].Value;
            var page=new TurnPage{Address=uri,Title=name};
            var write=Regex.Match(output,@"(?m)^[ \t]*Write:[ \t]+([^\r\n]+)");
            var root=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".artideck","projects");
            string file=write.Groups[1].Value.Trim().Replace('/','\\');
            if(!Regex.IsMatch(file,@"^"+Regex.Escape(root)+@"\\[\w-]+\\artifacts\\html\\"+Regex.Escape(name)+@"\\index\.html$",RegexOptions.IgnoreCase))return page;
            try
            {
                var buffer=new char[16384];
                using(var reader=new StreamReader(file))
                {
                    string html=new string(buffer,0,reader.ReadBlock(buffer,0,buffer.Length));
                    var title=Regex.Match(html,@"(?is)<title\b[^>]*>([^<]{1,256})</title>");
                    if(title.Success && !String.IsNullOrWhiteSpace(title.Groups[1].Value))
                        page.Title=System.Net.WebUtility.HtmlDecode(title.Groups[1].Value.Trim());
                }
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            return page;
        }
    }

    sealed class TurnSummary
    {
        readonly List<FileStep> edits=new List<FileStep>();
        readonly List<string> previews=new List<string>();
        string finalText;
        readonly HashSet<string> received=new HashSet<string>();
        public readonly List<TurnFile> Files=new List<TurnFile>();
        public readonly List<TurnPage> Pages=new List<TurnPage>();
        public int Added,Deleted;
        internal bool HasData {get{return edits.Count!=0 || previews.Count!=0 || finalText!=null;}}
        internal void RecordAnswer(string text)
        {
            finalText=text!=null && (text.IndexOf("localhost",StringComparison.OrdinalIgnoreCase)>=0 ||
                text.Contains("127.") || text.Contains("[::1]"))?text:null;
        }

        internal Uri Record(string id,StepData data)
        {
            if(data==null || !received.Add(id))return null;
            if(data.Status=="completed")edits.AddRange(data.Files.Where(x=>x.Kind!="read"));
            if(data.Command.IndexOf("adeck",StringComparison.OrdinalIgnoreCase)<0)return null;
            RecordPreview(data.Output,data.Status);
            if(data.Status!="completed" || !Regex.IsMatch(data.Command,@"(?i)(?:^|[\s;""'&\\/])adeck(?:\.(?:exe|cmd|ps1))?[""']?\s+start\b") ||
                !Regex.IsMatch(data.Output,@"(?m)^[ \t]*Artifact:[ \t]+html/[\w-]+[ \t]*\r?$"))return null;
            return TurnPage.LocalAddress(data.Output);
        }

        void RecordPreview(string output,string status)
        {
            // 同一条命令可能先启动预览，再执行其他检查。后续检查失败也要保留已启动的页面。
            if(output.Contains("Artifact: html/") && (status=="completed" || output.Contains("Server · running")))
                previews.Add(output);
        }

        internal void Build()
        {
            var paths=new Dictionary<string,TurnFile>(StringComparer.OrdinalIgnoreCase);
            foreach(var change in edits)
            {
                var path=change.Path.Replace('\\','/');
                TurnFile file;
                if(!paths.TryGetValue(path,out file))
                {
                    paths[path]=file=new TurnFile(path);
                    Files.Add(file);
                }
                file.Apply(change);
            }
            Files.RemoveAll(x=>x.Added==0 && x.Deleted==0 && x.Patches[0].Kind=="add" && x.Patches.Last().Kind=="delete");
            Added=Files.Sum(f=>f.Added);Deleted=Files.Sum(f=>f.Deleted);
            foreach(var output in previews)
            {
                var page=TurnPage.Parse(output);
                if(page!=null && !Pages.Any(x=>x.Address.AbsoluteUri==page.Address.AbsoluteUri))Pages.Add(page);
            }
            // 本地服务也常直接写在回复或行内代码中。仅保留明确的回环地址，用户点击后才访问。
            if(finalText!=null)
            {
                var seen=new HashSet<string>(Pages.Select(x=>x.Address.AbsoluteUri));
                foreach(var link in ChatView.MessageLinks(finalText))
                {
                    var uri=link.Address;
                    if(!uri.IsLoopback || !seen.Add(uri.AbsoluteUri))continue;
                    Pages.Add(new TurnPage{Address=uri,Title="网页预览"});
                }
                finalText=null;
            }
            edits.Clear();previews.Clear();received.Clear();
        }

        // 一轮可能跨越多页，也可能包含多次用户补充。按轮次批量补齐，避免把上一页的编辑漏掉。
        internal static void Load(Reader db,string thread,List<FlowItem> rows,ISet<string> known,string home)
        {
            var finals=rows.Where(x=>x.Final && !known.Contains(x.Turn) && !String.IsNullOrEmpty(x.Turn))
                .GroupBy(x=>x.Turn).ToDictionary(x=>x.Key,x=>x.Last());
            if(finals.Count==0)return;
            var turns=String.Join(",",finals.Keys.Select(t=>"'"+t.Replace("'","''")+"'"));
            foreach(var row in finals.Values)
            {
                row.Summary=new TurnSummary();
                row.Summary.RecordAnswer(row.Text);
            }
            db.Query(@"SELECT turn_id,item_id,rollout_ordinal,item_type,
                json_extract(item_json,'$.status'),
                CASE item_type WHEN 'fileChange' THEN item_json ELSE substr(json_extract(item_json,'$.aggregatedOutput'),1,16384) END
                FROM thread_items WHERE thread_id='"+Guid.Parse(thread).ToString("D")+"' AND turn_id IN ("+turns+@")
                AND (item_type='fileChange' OR (item_type='commandExecution' AND instr(item_json,'Artifact: html/')>0
                    AND instr(lower(json_extract(item_json,'$.command')),'adeck')>0))
                ORDER BY rollout_ordinal",r=>{
                    var result=finals[r(0)].Summary;
                    if(r(3)=="fileChange")result.Record(r(1)==""?r(2):r(1),StepData.FromHistory(r(5),thread,long.Parse(r(2)),home));
                    else result.RecordPreview(r(5),r(4));
                });
            foreach(var row in finals.Values)row.Summary.Build();
        }
    }
}
