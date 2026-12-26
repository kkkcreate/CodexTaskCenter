using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        string activeMetric;
        static readonly string[] phases={"处理中","待验证","待回复","待部署","待线上验证","已完成","工作区"};
        void Counts()
        {
            var bar=UI<WrapPanel>("MetricBar");
            var items=UI<StackPanel>("MetricItems");
            if(bar.Children.Count==0)
                foreach(var phase in phases)
                {
                    var button=new Button{Tag=phase,Margin=new Thickness(1,0,4,0),Padding=new Thickness(9,5,9,5)};
                    button.Click+=(s,e)=>{activeMetric=activeMetric==phase?null:phase;Counts();};
                    bar.Children.Add(button);
                }
            var rows=phases.ToDictionary(k=>k,k=>new List<Action>());
            Action<string,string,string,string,Action> add=(phase,id,title,line,open)=>{
                if(!rows.ContainsKey(phase))return;
                rows[phase].Add(()=>Link(items,id,title,line,()=>{
                    activeMetric=null;Counts();open();
                }));
            };
            if(module=="Mine" && client!=null)
            {
                string prefix=client.Scope+"|";
                var groups=latest.Where(e=>e.Id!=null).ToLookup(e=>e.Id);
                var links=latest.Select(e=>new{Entry=e,Link=LinkedIssue(e)}).Where(x=>x.Link!=null && x.Link.Scope==client.Scope).ToLookup(x=>x.Link.Key);
                foreach(var id in prefs.IssueReviews.Keys.Concat(liveIssues.Keys).Where(k=>k.StartsWith(prefix,StringComparison.Ordinal)).Distinct())
                {
                    string key=id.Substring(prefix.Length);
                    var review=ReviewFor(id,null);
                    string phase=ProgressLabel(id);
                    var live=links[key].FirstOrDefault(x=>phase=="待回复"?x.Entry.Request!=null:x.Entry.Status=="inProgress");
                    var entry=live!=null?live.Entry:review==null?null:groups[review.Thread].FirstOrDefault();
                    var match=links[key].FirstOrDefault(x=>x.Entry==entry);
                    var ticket=tickets.FirstOrDefault(t=>t.Key==key)??new Ticket{Key=key,Project=key.Split('-')[0],Summary=match==null?key:match.Link.Summary};
                    add(phase,entry==null?key:entry.Id,ticket.ChatTitle,ProfileName(client.Scope)+" · "+phase,
                        ()=>{if(entry!=null)OpenEntry(entry,true);else OpenTicket(ticket,null,null,true);});
                }
            }
            foreach(var w in book.All.Where(x=>!x.Removed && (module=="Local" || module=="Mine" && client!=null && x.Scope==client.Scope)))
            {
                string title=w.Key+"  "+(w.Summary??Pretty(w.BaseRef));
                string info=ProfileName(w.Scope)+" · "+w.Branch+" · "+w.State;
                Action open=()=>OpenWorkspace(w,null,true);
                add("工作区",w.Tag,title,info,open);
                if(module!="Local")continue;
                var task=latest.FirstOrDefault(e=>e.Id==w.ThreadId && e.Id!=null);
                string phase=task!=null && task.Request!=null?"待回复":IsRunning(w)?"处理中":w.State;
                add(phase,w.Tag,title,info,open);
            }
            items.Children.Clear();
            foreach(Button b in bar.Children)
            {
                var phase=(string)b.Tag;
                bool active=activeMetric==phase;
                b.Content=(phase=="处理中"?"AI 执行中":phase)+"  "+rows[phase].Count;
                b.Foreground=Ink(active?"#0868C0":"#49637E");
                b.Background=active?Ink("#E4EFFC"):Brushes.Transparent;
                if(!active)continue;
                if(rows[phase].Count==0)Caption(items,"暂无"+(phase=="工作区"?phase:phase+"的任务"),"#64758B");
                else foreach(var draw in rows[phase])draw();
            }
            Show("MetricDetails",activeMetric!=null);
        }
    }
}
