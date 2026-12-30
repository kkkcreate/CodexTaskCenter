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
        const string WorktreeMetric="独立工作树";
        static readonly string[] phases={"处理中","待验证","待回复","待部署","已完成",WorktreeMetric};
        sealed class MetricRow
        {
            internal string Id,Key,Summary;
            internal Entry Entry;
            internal Workspace Tree;
        }
        sealed class MetricTile
        {
            internal int Index;
            internal string Id,Key,Title,Info;
            internal Action Open;
        }
        List<MetricRow> metricRows=new List<MetricRow>();
        readonly List<MetricTile> metricTiles=new List<MetricTile>();
        string metricGroup;
        int metricColumns;

        void Counts(List<Entry> visible=null)
        {
            var bar=UI<WrapPanel>("MetricBar");
            var scroll=UI<ScrollViewer>("MetricScroll");
            if(bar.Children.Count==0)
            {
                Btn("ReturnMetric").Click+=(s,e)=>{activeMetric=null;Counts();};
                scroll.ScrollChanged+=(s,e)=>{
                    if(e.OriginalSource==scroll && metricRows.Count>0)RenderMetricRows(scroll,false);
                };
                foreach(var phase in phases)
                {
                    var button=new Button{Tag=phase,Margin=new Thickness(1,0,4,0),Padding=new Thickness(9,5,9,5)};
                    button.Click+=(s,e)=>{activeMetric=activeMetric==phase?null:phase;Counts();};
                    bar.Children.Add(button);
                }
            }
            // 所有分类只计数，当前分类保留轻量索引。工单对象、标题和操作到滚入视口时再构造。
            var counts=phases.ToDictionary(k=>k,k=>0);
            var rows=new List<MetricRow>();
            Func<string,bool> include=phase=>{
                if(phase==null || !counts.ContainsKey(phase))return false;
                counts[phase]++;
                return phase==activeMetric;
            };
            if(module=="Mine" && client!=null)
            {
                string prefix=client.Scope+"|";
                foreach(var id in prefs.IssueReviews.Keys.Concat(liveIssues.Keys).Where(k=>k.StartsWith(prefix,StringComparison.Ordinal)).Distinct())
                    if(include(ProgressLabel(id)))rows.Add(new MetricRow{Id=id,Key=id.Substring(prefix.Length)});
                if(rows.Count>0)
                {
                    var groups=latest.Where(e=>e.Id!=null).ToLookup(e=>e.Id);
                    var links=latest.Select(e=>new{Entry=e,Link=LinkedIssue(e)}).Where(x=>x.Link!=null && x.Link.Scope==client.Scope).ToLookup(x=>x.Link.Key);
                    foreach(var row in rows)
                    {
                        var review=ReviewFor(row.Id,null);
                        var candidates=links[row.Key];
                        var live=candidates.FirstOrDefault(x=>activeMetric=="待回复"?x.Entry.Request!=null:x.Entry.Status=="inProgress");
                        row.Entry=live!=null?live.Entry:review==null?null:groups[review.Thread].FirstOrDefault();
                        var match=candidates.FirstOrDefault(x=>x.Entry==row.Entry);
                        row.Summary=(match==null?null:match.Link.Summary)??candidates.Select(x=>x.Link.Summary).FirstOrDefault()??row.Key;
                    }
                }
            }
            if(module=="Local")
            {
                long now=Store.Now;
                foreach(var entry in visible??ScopedEntries().ToList())
                {
                    var group=entry.Category(now);
                    string phase=group==Group.Running?"处理中":group==Group.Verify?"待验证":group==Group.Deploy?"待部署":
                        group==Group.Done?"已完成":entry.Request!=null?"待回复":null;
                    if(include(phase))rows.Add(new MetricRow{Id=entry.Id,Entry=entry});
                }
                rows=rows.OrderByDescending(r=>LastActivity(r.Entry)).ToList();
            }
            foreach(var w in book.All.Where(x=>!x.Removed && (module=="Local" || module=="Mine" && client!=null && x.Scope==client.Scope)))
                if(include(WorktreeMetric))rows.Add(new MetricRow{Id=w.Tag,Tree=w});
            foreach(Button b in bar.Children)
            {
                var phase=(string)b.Tag;
                bool active=activeMetric==phase;
                string text=(phase=="处理中"?"AI 执行中":phase)+"  "+counts[phase];
                if(!Equals(b.Content,text))b.Content=text;
                b.Foreground=Ink(active?"#0868C0":"#49637E");
                b.Background=active?Ink("#E4EFFC"):Brushes.Transparent;
            }
            bool show=activeMetric!=null && module!="Chats";
            ShowMetricCards(show);
            if(!show)return;
            string groupId=module+"|"+(client==null?"":client.Scope)+"|"+activeMetric;
            bool reset=groupId!=metricGroup;
            metricGroup=groupId;
            metricRows=rows;
            Show("MetricEmpty",rows.Count==0);
            if(rows.Count==0)Label("MetricEmpty").Text="暂无"+(activeMetric==WorktreeMetric?activeMetric:activeMetric+"的任务");
            RenderMetricRows(scroll,true,reset);
        }

        void ShowMetricCards(bool visible)
        {
            Show("MetricDetails",visible);Show("ReturnMetric",visible);Show("Split",!visible);
            if(visible || metricGroup==null)return;
            metricGroup=null;
            metricRows.Clear();
            metricTiles.Clear();
            UI<WrapPanel>("MetricItems").Children.Clear();
        }

        void RenderMetricRows(ScrollViewer scroll,bool refresh,bool reset=false)
        {
            var items=UI<WrapPanel>("MetricItems");
            bool worktrees=activeMetric==WorktreeMetric;
            double viewport=Math.Max(1,Math.Floor(scroll.ViewportWidth)-1);
            int columns=Math.Max(1,(int)((worktrees?viewport:scroll.ViewportWidth)/(worktrees?322:214)));
            // 工作树卡片按可用宽度均分，仍按可见行加载。其余分类沿用原有规格。
            double width=worktrees?Math.Floor(viewport/columns):214;
            double height=worktrees?157:258;
            items.ItemWidth=width;items.ItemHeight=height;
            int lines=(metricRows.Count+columns-1)/columns;
            var surface=UI<Canvas>("MetricSurface");
            surface.Height=lines*height;
            // 只改变画布的总高度。窗口变窄或变宽时保留首个可见项目及行内偏移。
            double top=reset?0:scroll.VerticalOffset;
            if(!reset && metricColumns>0 && metricColumns!=columns)
            {
                int anchor=(int)(top/height)*metricColumns;
                top=(anchor/columns)*height+top%height;
            }
            top=Math.Min(top,Math.Max(0,surface.Height-scroll.ViewportHeight));
            if(reset || Math.Abs(scroll.VerticalOffset-top)>.5)scroll.ScrollToVerticalOffset(top);
            metricColumns=columns;
            int first=Math.Max(0,(int)(top/height)-1)*columns;
            int end=Math.Min(metricRows.Count,((int)Math.Ceiling((top+Math.Max(height,scroll.ViewportHeight))/height)+1)*columns);
            if(!refresh && metricTiles.Count==end-first && metricTiles.Count>0 && metricTiles[0].Index==first &&
                items.Width==columns*items.ItemWidth+1)return;
            // 上下各多保留一行，跨过行边界时只移除离开缓冲区的控件。额外一个像素避免非整数缩放导致提前换行。
            items.Width=columns*items.ItemWidth+1;
            Canvas.SetTop(items,(first/columns)*height);
            while(metricTiles.Count>0 && metricTiles[0].Index<first)
            {
                metricTiles.RemoveAt(0);items.Children.RemoveAt(0);
            }
            while(metricTiles.Count>0 && metricTiles[metricTiles.Count-1].Index>=end)
            {
                int last=metricTiles.Count-1;
                metricTiles.RemoveAt(last);items.Children.RemoveAt(last);
            }
            for(int index=first;index<end;index++)
            {
                int slot=index-first;
                var old=slot<metricTiles.Count && metricTiles[slot].Index==index?metricTiles[slot]:null;
                if(!refresh && old!=null)continue;
                var row=metricRows[index];
                var tile=new MetricTile{Index=index,Id=row.Id};
                Ticket ticket=null;
                var entry=row.Entry;
                var tree=row.Tree;
                if(tree!=null)
                {
                    tile.Key=tree.Key;
                    tile.Title=tree.Summary??Pretty(tree.BaseRef);
                    tile.Info=ProfileName(tree.Scope);
                    tile.Open=()=>OpenWorkspace(tree,null,true);
                }
                else if(module=="Local")
                {
                    tile.Key=ProjectCaption(entry);
                    tile.Title=IssueTitle(entry);
                    tile.Info=entry.Label(Store.Now);
                    tile.Open=()=>OpenEntry(entry,true);
                }
                else
                {
                    if(!details.TryGetValue(row.Key,out ticket))ticket=tickets.FirstOrDefault(t=>t.Key==row.Key)??
                        new Ticket{Key=row.Key,Project=row.Key.Split('-')[0],Summary=row.Summary};
                    tile.Key=row.Key;
                    tile.Title=ticket.Summary;
                    tile.Info=ProfileName(client.Scope);
                    if(entry!=null && LastActivity(entry)>0)tile.Info+="\n"+DateTimeOffset.FromUnixTimeSeconds(LastActivity(entry)).LocalDateTime.ToString("MM-dd HH:mm");
                    tile.Open=()=>{if(entry!=null)OpenEntry(entry,true);else OpenTicket(ticket,null,null,true);};
                }
                // 已完成的卡片只需更新打开目标。可操作状态刷新后必须重新核对工作流和对应轮次。
                if(!reset && activeMetric=="已完成" && old!=null && old.Id==tile.Id && old.Key==tile.Key && old.Title==tile.Title && old.Info==tile.Info)
                {
                    old.Open=tile.Open;
                    continue;
                }
                if(old!=null){metricTiles.RemoveAt(slot);items.Children.RemoveAt(slot);}
                metricTiles.Insert(slot,tile);
                items.Children.Insert(slot,MetricCard(activeMetric,tile.Key,tile.Title,tile.Info,ticket,()=>tile.Open(),module=="Local"?entry:null,tree));
            }
        }
        // 只有对应本轮工单的可执行步骤才放到卡片底部，点卡片本身即可打开详情。
        WorkflowStep MetricStep(string phase,ref Ticket ticket,Entry entry,Workspace tree)
        {
            if(phase!="待验证" && phase!="待部署" && phase!=WorktreeMetric)return null;
            string id;
            if(ticket!=null && client!=null)id=IssueId(ticket.Key);
            else
            {
                var link=entry==null?null:LinkedIssue(entry);
                if(link==null && (tree==null || tree.Removed || tree.Scope=="local"))return null;
                string scope=link==null?tree.Scope:link.Scope;
                string key=link==null?tree.Key:link.Key;
                if(String.IsNullOrEmpty(scope) || !JiraClient.ValidKey(key))return null;
                id=scope+"|"+key;
                var review=ReviewFor(id,null);
                if(review==null || !(entry!=null?review.Matches(entry.Id,entry.Turn):review.Matches(tree.ThreadId,tree.TurnId)))return null;
                if(client!=null && client.Scope==scope)
                {
                    Ticket full;
                    ticket=details.TryGetValue(key,out full)?full:tickets.FirstOrDefault(t=>t.Key==key);
                }
                if(ticket==null)ticket=new Ticket{Key=key,Project=key.Split('-')[0],Summary=link!=null?link.Summary:tree.Summary};
            }
            var state=ProgressLabel(id);
            if(phase!=WorktreeMetric && phase!=state)return null;
            var step=CurrentStep(id,state);
            return step.Action==WorkflowStep.Kind.Open?null:step;
        }
        Border WorktreeCard(Workspace tree,string title,string project,Button details,Button action)
        {
            var box=new Border{Margin=new Thickness(6),Background=Brushes.White,BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(6),BorderBrush=Ink("#DBE3ED")};
            box.MouseEnter+=(s,e)=>box.BorderBrush=Ink("#80B4E4");
            box.MouseLeave+=(s,e)=>box.BorderBrush=Ink("#DBE3ED");
            var layer=new Grid();
            box.Child=layer;
            layer.Children.Add(details);
            var body=new DockPanel{Margin=new Thickness(15,13,15,10)};
            System.Windows.Documents.TextElement.SetFontFamily(body,new FontFamily("Segoe UI, Microsoft YaHei UI"));
            layer.Children.Add(body);
            var top=new DockPanel{Height=20,IsHitTestVisible=false};
            var status=WorkflowBadge(tree.State);
            DockPanel.SetDock(status,Dock.Right);top.Children.Add(status);
            top.Children.Add(new TextBlock{Text=tree.Key,FontSize=12,Foreground=Ink("#095FAA"),FontWeight=FontWeights.SemiBold,
                TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
            top.Children.Add(new Border{Width=1,Height=12,Margin=new Thickness(9,0,9,0),Background=Ink("#D4DEE8")});
            top.Children.Add(new TextBlock{Text=project,FontSize=12,Foreground=Ink("#536B83"),Margin=new Thickness(0,0,8,0),
                TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
            DockPanel.SetDock(top,Dock.Top);body.Children.Add(top);
            var foot=new DockPanel{Height=26};
            var rule=new Border{Child=foot,BorderBrush=Ink("#EDF1F6"),BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(0,6,0,0)};
            DockPanel.SetDock(rule,Dock.Bottom);body.Children.Add(rule);
            if(action!=null)
            {
                action.Style=(Style)Root.FindResource("NoticeLink");
                if(Equals(action.Content,"本地验证并推送"))
                {
                    action.ToolTip=action.Content;
                    action.Content="验证并推送";
                }
                action.Background=Brushes.Transparent;action.Foreground=Ink("#0967BD");
                action.Height=26;action.Margin=new Thickness(8,0,0,0);action.Padding=new Thickness(0);
                DockPanel.SetDock(action,Dock.Right);foot.Children.Add(action);
            }
            foot.Children.Add(new System.Windows.Shapes.Path{Style=(Style)Root.FindResource("BranchMark"),
                IsHitTestVisible=false,Stroke=Ink("#506780"),Margin=new Thickness(0,0,6,0)});
            string branch=String.IsNullOrWhiteSpace(tree.Branch)?Pretty(tree.BaseRef):tree.Branch;
            foot.Children.Add(new TextBlock{Text=branch,FontSize=12,Foreground=Ink("#506780"),VerticalAlignment=VerticalAlignment.Center,
                IsHitTestVisible=false,TextTrimming=TextTrimming.CharacterEllipsis});
            var heading=new TextBlock{Text=title,TextWrapping=TextWrapping.Wrap,FontSize=15,LineHeight=22,MaxHeight=44,
                VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,10,0,0),Foreground=Ink("#182D45"),
                FontWeight=FontWeights.SemiBold,IsHitTestVisible=false,TextTrimming=TextTrimming.CharacterEllipsis};
            body.Children.Add(heading);
            details.ToolTip=tree.Key+" · "+project+"\n"+title+"\n"+branch;
            Action highlight=()=>{
                bool hover=details.IsMouseOver || details.IsKeyboardFocused;
                heading.Foreground=Ink(hover?"#0969C2":"#182D45");
                heading.TextDecorations=hover?TextDecorations.Underline:null;
            };
            details.MouseEnter+=(s,e)=>highlight();details.MouseLeave+=(s,e)=>highlight();
            details.IsKeyboardFocusedChanged+=(s,e)=>highlight();
            return box;
        }
        Border MetricCard(string phase,string key,string title,string info,Ticket ticket,Action open,Entry entry=null,Workspace tree=null)
        {
            Action leave=()=>{activeMetric=null;Counts();};
            var detailsButton=new Button{Background=Brushes.Transparent,Style=null,Opacity=0,Cursor=System.Windows.Input.Cursors.Hand};
            System.Windows.Automation.AutomationProperties.SetName(detailsButton,"查看详情 "+key+" "+title);
            detailsButton.Click+=(s,e)=>{leave();open();};
            var step=MetricStep(phase,ref ticket,entry,tree);
            Button action=null;
            if(step!=null)
            {
                action=new Button{Height=32,Content=step.Title,Name="MetricAction",FontSize=12,
                    Foreground=Brushes.White,Background=Ink("#0969C2"),IsEnabled=step.Enabled,
                    Margin=new Thickness(0,12,0,0),Padding=new Thickness(6,2,6,2)};
                action.Click+=async(s,e)=>{
                    e.Handled=true;
                    if(Busy || closed || !step.Enabled)return;
                    string scope=ScopeOf(step.Review);
                    if(client==null || client.Scope!=scope)
                    {
                        await Activate(scope,openList:false);
                        if(closed || client==null || client.Scope!=scope)return;
                    }
                    if(step.Action!=WorkflowStep.Kind.Deploy)leave();
                    await RunAction(()=>ExecuteStep(step,ticket),"Workflow");
                    if(!closed)Counts();
                };
            }
            if(tree!=null)return WorktreeCard(tree,title,info,detailsButton,action);
            string accent=phase=="处理中"?"#087963":phase=="待验证"?"#7951C0":phase=="待回复"?"#A05412":
                phase=="待部署"?"#1269BF":phase=="已完成"?"#20845D":"#5E7085";
            var color=Ink(accent);
            var box=new Border{Width=202,Height=246,Margin=new Thickness(6),Background=Brushes.White,
                BorderBrush=Ink("#DFE6EF"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(14)};
            box.MouseEnter+=(s,e)=>box.BorderBrush=Ink("#A5C5E6");
            box.MouseLeave+=(s,e)=>box.BorderBrush=Ink("#DFE6EF");
            var body=new DockPanel();
            box.Child=body;
            if(action!=null){DockPanel.SetDock(action,Dock.Bottom);body.Children.Add(action);}
            var hit=new Grid{Background=Brushes.Transparent,Cursor=System.Windows.Input.Cursors.Hand};
            body.Children.Add(hit);
            var stack=new DockPanel{IsHitTestVisible=false};
            hit.Children.Add(stack);
            var state=new StackPanel{Orientation=Orientation.Horizontal};
            state.Children.Add(new Border{Width=7,Height=7,Background=color,CornerRadius=new CornerRadius(4),Margin=new Thickness(0,0,6,0)});
            state.Children.Add(new TextBlock{Text=phase=="处理中"?"AI 执行中":phase,FontSize=12,Foreground=color,FontWeight=FontWeights.SemiBold});
            DockPanel.SetDock(state,Dock.Top);stack.Children.Add(state);
            var issue=new TextBlock{Text=key,FontSize=12,Foreground=Ink("#526982"),Margin=new Thickness(0,14,0,5),TextTrimming=TextTrimming.CharacterEllipsis};
            DockPanel.SetDock(issue,Dock.Top);stack.Children.Add(issue);
            var context=new TextBlock{Text=info,Foreground=Ink("#64758B"),FontSize=12,LineHeight=18,MaxHeight=36,
                TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Bottom};
            DockPanel.SetDock(context,Dock.Bottom);stack.Children.Add(context);
            stack.Children.Add(new TextBlock{Text=String.IsNullOrWhiteSpace(title) || key==title?"查看详情":title,Foreground=Ink("#182D45"),
                FontSize=15,FontWeight=FontWeights.SemiBold,LineHeight=22,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis});
            hit.Children.Add(detailsButton);
            return box;
        }
    }
}
