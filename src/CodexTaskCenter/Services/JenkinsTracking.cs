using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed partial class JenkinsClient
    {
        internal int PreviousNumber;
        static long Long(Map data,string key)
        {
            long value;
            return long.TryParse(Read(data,key),out value)?value:0;
        }
        // 代理可能改写路径前缀或增加查询参数。只取编号，后续仍从配置好的站点读取。
        long Receipt(string location,string header)
        {
            Uri item;
            long id;
            if(Uri.TryCreate(new Uri(root),location,out item) && item.UserInfo=="" && item.Authority==new Uri(root).Authority)
            {
                var match=Regex.Match(item.AbsolutePath,@"/queue/item/([1-9][0-9]*)/?\z");
                if(match.Success && long.TryParse(match.Groups[1].Value,out id))return id;
            }
            return long.TryParse(header,out id) && id>0?id:0;
        }
        internal sealed class FoundBuild
        {
            internal long Queue;
            internal int Number;
            internal string Reason;
        }
        // 遗失回执时只读查找。不能用同名任务的上次成功构建或最后一次构建代替本次交付。
        internal FoundBuild Locate(string head,long after,int previous,bool submitted)
        {
            if(String.IsNullOrWhiteSpace(head))return null;
            var data=Query(JobUrl,"inQueue,queueItem[id,inQueueSince,why,actions[causes[userId]]],builds[number,queueId,timestamp,actions[lastBuiltRevision[SHA1]]]{0,12}");
            var queued=Conversation.Obj(data,"queueItem");
            if(submitted && queued!=null && Long(queued,"id")>0 && Long(queued,"inQueueSince")/1000>=after-5 &&
                Rows(queued,"actions").SelectMany(x=>Rows(x,"causes")).Any(c=>String.Equals(Read(c,"userId"),session.User,StringComparison.OrdinalIgnoreCase)))
                return new FoundBuild{Queue=Long(queued,"id"),Reason=Read(queued,"why")};
            var candidates=Rows(data,"builds").Where(row=>Long(row,"number")>previous && Long(row,"number")<=Int32.MaxValue &&
                Long(row,"queueId")>0 && Long(row,"timestamp")/1000>=after-5 &&
                Rows(row,"actions").Any(a=>String.Equals(Read(Conversation.Obj(a,"lastBuiltRevision"),"SHA1"),head,StringComparison.OrdinalIgnoreCase))).ToArray();
            if(candidates.Length!=1)return null;
            return new FoundBuild{Number=(int)Long(candidates[0],"number"),Queue=Long(candidates[0],"queueId")};
        }

        internal sealed class LogBuffer
        {
            internal long Position;
            internal string Raw="";
            internal bool Fallback;
        }
        internal string ReadConsole(int number,LogBuffer state)
        {
            if(number<=0)throw new IOException("尚未分配构建编号。");
            if(state.Fallback)return ConsoleTail(number);
            long offset=-1;
            CookieContainer cookies;
            string part=Get(JobUrl+number+"/logText/progressiveText?start="+state.Position,out cookies,true,true,
                response=>{long value;if(long.TryParse(response.Headers["X-Text-Size"],out value))offset=value;});
            if(part==null || offset<state.Position || offset==state.Position && part.Length!=0)
            {
                state.Fallback=true;
                return ConsoleTail(number);
            }
            // Jenkins 给出的是字节偏移，不能用已显示的中文字符数作为下次起点。
            state.Position=offset;
            state.Raw+=part;
            if(state.Raw.Length>150000)state.Raw=state.Raw.Substring(state.Raw.Length-140000);
            return CleanConsole(state.Raw);
        }
        static string CleanConsole(string value)
        {
            value=Regex.Replace(value,@"\x1b\[[0-9;?]*[A-Za-z]","");
            value=Regex.Replace(value,@"(?im)\b(password|authorization|token|secret|api[_-]?key|cookie|credentials?)(\s*[:=]\s*).+$","$1$2***");
            value=Regex.Replace(value,@"(?i)(https?://)[^/\s@]+@","$1***@");
            return value.Length>120000?"… 仅显示日志末尾 …\n"+value.Substring(value.Length-120000):value;
        }
    }
}
