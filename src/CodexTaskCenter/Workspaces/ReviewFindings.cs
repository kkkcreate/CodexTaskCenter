using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TaskCenter
{
    sealed class ReviewRecord
    {
        public string Thread,Turn,Target,Base,Branch;
        public ReviewFinding[] Items;
        internal bool Matches(Workspace work,string target)
        {
            return !String.IsNullOrEmpty(Thread) && work.ThreadId==Thread && Branch==work.Branch && target==Target;
        }
    }

    sealed class ReviewFinding
    {
        public string title {get;set;}
        public string location {get;set;}
        public string impact {get;set;}
        public string fix {get;set;}
        internal string Describe()
        {
            return title+(String.IsNullOrEmpty(location)?"":"\n位置　"+location)+
                (String.IsNullOrEmpty(impact)?"":"\n影响　"+impact)+(String.IsNullOrEmpty(fix)?"":"\n建议　"+fix);
        }
        internal static ReviewFinding Clean(ReviewFinding item)
        {
            if(item==null || String.IsNullOrWhiteSpace(item.title))throw new IOException("审查问题缺少标题，未执行提交。");
            return new ReviewFinding{title=TaskNotice.Clean(item.title),location=TaskNotice.Clean(item.location),
                impact=TaskNotice.Clean(item.impact),fix=TaskNotice.Clean(item.fix)};
        }
        // 仅拆分旧版明确编号的审查记录，单个错误仍保留原文。
        internal static ReviewFinding[] Numbered(string report)
        {
            string text=Regex.Split(TaskNotice.Clean(report),@"\r?\n(?:目标分支 |本地提交 |检查说明　)")[0];
            var parts=Regex.Split(text,@"(?m)(?:[①-⑳]|^[ \t]*\d{1,3}[\.、)]\s+)").Skip(1)
                .Select(s=>s.Trim()).Where(s=>s.Length!=0).ToArray();
            if(parts.Length<2 && !(parts.Length==1 && text.Contains("项待处理问题")))return null;
            return parts.Select(p=>{
                var fields=Regex.Split(p,@"\r?\n(位置|影响|建议)[　:： \t]+");
                if(fields.Length>1)
                {
                    var issue=new ReviewFinding{title=fields[0].Trim()};
                    for(int i=1;i+1<fields.Length;i+=2)
                    {
                        string value=fields[i+1].Trim();
                        if(fields[i]=="位置")issue.location=value;
                        if(fields[i]=="影响")issue.impact=value;
                        if(fields[i]=="建议")issue.fix=value;
                    }
                    return issue;
                }
                int index=p.IndexOfAny(new[]{'。','\n','\r'});
                return index>0 && index<p.Length-1?new ReviewFinding{title=p.Substring(0,index),impact=p.Substring(index+1).Trim()}:
                    new ReviewFinding{title=p};
            }).ToArray();
        }
    }

    sealed class ReviewBlocked : IOException
    {
        internal readonly ReviewFinding[] Items;
        internal ReviewBlocked(ReviewFinding[] items,string checks)
            :this(items.Select(ReviewFinding.Clean).GroupBy(i=>i.Describe()).Select(g=>g.First()).ToArray(),checks,true){}
        ReviewBlocked(ReviewFinding[] items,string checks,bool cleaned)
            :base("AI 审查发现 "+items.Length+" 项待处理问题。\n\n"+
                String.Join("\n\n",items.Select((item,i)=>(i+1)+". "+item.Describe()))+
                (String.IsNullOrWhiteSpace(checks)?"":"\n\n检查说明　"+TaskNotice.Clean(checks)))
        {
            Items=items;
        }
    }
}
