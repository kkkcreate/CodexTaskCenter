using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace TaskCenter
{
    // 每个一键运行的终端独立保存地址，仅接受启动信息中明确标出的本地或内网服务。
    sealed class RunAddresses
    {
        internal sealed class Link
        {
            internal Uri Url;
            internal string Printed;
            internal bool Local;
        }
        static readonly Regex banner=new Regex(
            @"^\s*(?:\d\d?:\d\d:\d\d(?:\.\d+)?\s*)?(?:<i>\s*)?(?:\[[\w. -]{1,48}\]\s*)?[-*➜➤→›✓✔│┃◆•\s]*"+
            @"(?:local|network|loopback|on your network(?: \(ipv[46]\))?|本机地址|本地(?:地址)?|局域网(?:地址)?|"+
            @"(?:app|project|(?:dev(?:elopment)? )?server) (?:is )?(?:running|available|listening|started) (?:at|on)|"+
            @"(?:now )?listening (?:on|at)|(?:ready|running) (?:on|at)|angular live development server .*?open your browser on)"+
            @"(?:\s*[:：]\s*|\s+)(?<url>https?://\S+)",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static readonly Regex host=new Regex(@"^https?://(?:localhost|\d{1,3}(?:\.\d{1,3}){3}|\[[a-f0-9:]+\])(?::[0-9]{1,5})?(?=[/?#]|$)",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        readonly Workspace work;
        readonly string issue;
        internal readonly List<Link> Links=new List<Link>();
        internal Link Selected;
        bool chosen;

        internal RunAddresses(Workspace work)
        {
            this.work=work;
            if(work!=null)issue=work.Match;
        }
        internal bool Matches(Workspace current,string folder,string thread)
        {
            return current==work && (work==null || !work.Removed && work.Match==issue &&
                String.Equals(work.Folder,folder,StringComparison.OrdinalIgnoreCase) &&
                (String.IsNullOrEmpty(thread) || String.IsNullOrEmpty(work.ThreadId) || work.ThreadId==thread));
        }
        internal void Select(Link link){Selected=link;chosen=true;}

        internal bool Read(string text)
        {
            if(text.Length>2048 || text.IndexOf('\\')>=0 || text.Any(Char.IsControl))return false;
            var match=banner.Match(text);
            if(!match.Success)return false;
            string printed=match.Groups["url"].Value.TrimEnd(',','.','。','，',';','*','│');
            Uri url;
            if(!host.IsMatch(printed) || !Uri.TryCreate(printed,UriKind.Absolute,out url) || url.Port<=0 || url.UserInfo!="")return false;
            bool local=url.IsLoopback;
            if(url.Host=="0.0.0.0" || url.Host=="[::]")
            {
                url=new UriBuilder(url){Host="localhost"}.Uri;
                local=true;
            }
            if(!local)
            {
                IPAddress address;
                if(!IPAddress.TryParse(url.DnsSafeHost,out address))return false;
                var b=address.GetAddressBytes();
                if(b.Length==4?!(b[0]==10 || b[0]==172 && b[1]>=16 && b[1]<=31 || b[0]==192 && b[1]==168 || b[0]==169 && b[1]==254):
                    !(address.IsIPv6LinkLocal || (b[0]&0xfe)==0xfc))return false;
            }
            if(Links.Count>=12 || Links.Any(a=>a.Url.AbsoluteUri==url.AbsoluteUri))return false;
            var link=new Link{Url=url,Printed=printed,Local=local};
            Links.Add(link);
            if(Selected==null || !chosen && local && !Selected.Local)Selected=link;
            return true;
        }
    }
}
