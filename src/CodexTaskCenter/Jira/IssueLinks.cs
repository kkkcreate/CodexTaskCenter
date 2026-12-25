using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed class RelatedIssue
    {
        public string Relation,Key,Summary,Priority,Status,Type;
    }

    sealed partial class JiraClient
    {
        static void ReadRelations(Ticket ticket,Map fields)
        {
            foreach(var link in Items(fields,"issuelinks"))
            {
                foreach(var direction in new[]{"outward","inward"})
                {
                    var issue=M(link,direction+"Issue");
                    if(issue==null)continue;
                    var key=S(issue,"key");
                    if(!ValidKey(key) || key==ticket.Key)continue;
                    var type=M(link,"type");
                    string relation=JiraRich.Field(S(type,direction));
                    if(String.IsNullOrWhiteSpace(relation))relation=JiraRich.Field(S(type,"name"));
                    if(String.IsNullOrWhiteSpace(relation))relation="关联问题";
                    if(ticket.Links.Any(i=>i.Key==key && i.Relation==relation))continue;
                    var f=M(issue,"fields");
                    ticket.Links.Add(new RelatedIssue{Key=key,Relation=relation,Summary=JiraRich.Field(S(f,"summary")),
                        Type=S(M(f,"issuetype"),"name"),Priority=S(M(f,"priority"),"name"),Status=S(M(f,"status"),"name")});
                }
            }
        }
    }

    sealed partial class JiraBoard
    {
        sealed class Visit
        {
            public Ticket Ticket;
            public string Scope;
            public Workspace Work;
            public ChatView Chat;
            public double Scroll;
            public bool Collapsed,Fresh;
            public string Chosen;
        }
        readonly Stack<Visit> issueBack=new Stack<Visit>();
        async void FollowIssue(string key)
        {
            if(Busy || selected==null || client==null || !JiraClient.ValidKey(key))return;
            if(key==selected.Key){UI<ScrollViewer>("DetailScroll").ScrollToTop();return;}
            issueBack.Push(new Visit{Scope=client.Scope,Ticket=selected,Work=workspace,Chat=current,Fresh=freshIssueChat,Chosen=chosen,
                Scroll=UI<ScrollViewer>("DetailScroll").VerticalOffset,Collapsed=Btn("ExpandChat").IsVisible});
            try
            {
                var next=tickets.FirstOrDefault(t=>t.Key==key)??new Ticket{Key=key,Project=key.Split('-')[0]};
                await SelectTicket(next,null,null,true);
            }
            catch(Exception ex){Fail(ex);}
        }
        async void BackIssue()
        {
            if(Busy || issueBack.Count==0 || client==null)return;
            var visit=issueBack.Pop();
            if(visit.Scope!=client.Scope){issueBack.Clear();Show("PreviousIssue",false);return;}
            try
            {
                var view=visit.Chat;
                var entry=view==null || view.ThreadId==null?null:view.ArchiveEntry();
                await SelectTicket(visit.Ticket,entry,visit.Work!=null && !visit.Work.Removed?visit.Work:null,true);
                if(selected!=visit.Ticket || client==null || visit.Scope!=client.Scope || !details.ContainsKey(selected.Key))return;
                if(view!=null)
                {
                    freshIssueChat=visit.Fresh;chosen=visit.Chosen;
                    workspace=visit.Work!=null && !visit.Work.Removed?visit.Work:null;
                    // 返回的可能是同工单的另一份草稿，让它同步当前详情并保留已编辑的附件。
                    if(!view.Archived)view.SetTicket(details[selected.Key],client);
                    Mount(view);UpdateActions();Rebuild();
                }
                Layout(true,visit.Collapsed);
                UI<ScrollViewer>("DetailScroll").ScrollToVerticalOffset(visit.Scroll);
            }
            catch(Exception ex){Fail(ex);}
        }
        void Crumb(string text,Action action,string tip)
        {
            var trail=Label("Trail");
            if(trail.Inlines.Count>0)trail.Inlines.Add(new Run("   /   "){Foreground=Ink("#77869B")});
            var link=new Hyperlink(new Run(text)){ToolTip=tip,Foreground=Ink("#0959BD"),TextDecorations=null};
            link.MouseEnter+=(s,e)=>link.TextDecorations=TextDecorations.Underline;
            link.MouseLeave+=(s,e)=>link.TextDecorations=null;
            link.Click+=(s,e)=>{if(!Busy)action();};
            trail.Inlines.Add(link);
        }
        void DrawRelations(Ticket t)
        {
            var trail=Label("Trail");
            trail.Inlines.Clear();
            string code=t.Key.Split('-')[0];
            var project=String.IsNullOrWhiteSpace(t.ProjectName)?code:t.ProjectName;
            Crumb(project,async()=>{
                if(client==null || selected==null || selected.Key!=t.Key)return;
                ResetFilters();
                controls["FilterProject"].Restore(new FilterOption(code,project));
                TableView();
                await RunAction(()=>LoadPage(new IssueFilter{Name=project,Jql="project = \""+code+"\" ORDER BY updated DESC"},0));
            },"查看 "+code+" 的所有工单");
            if(JiraClient.ValidKey(t.ParentKey))Crumb(t.Parent,()=>FollowIssue(t.ParentKey),"查看父工单 "+t.ParentKey);
            Crumb(t.Key,()=>{
                if(client==null || selected==null || selected.Key!=t.Key)return;
                try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(client.Url.TrimEnd('/')+"/browse/"+t.Key){UseShellExecute=true});}
                catch(Exception ex){Fail(ex);}
            },"在 Jira 网页中打开 "+t.Key);
            var rows=UI<StackPanel>("IssueLinkRows");
            rows.Children.Clear();
            Show("IssueLinks",t.Links.Count>0);
            foreach(var group in t.Links.GroupBy(link=>link.Relation))
            {
                rows.Children.Add(new TextBlock{Text=group.Key,FontWeight=FontWeights.SemiBold,Foreground=Ink("#374F6B"),Margin=new Thickness(0,5,0,3)});
                foreach(var link in group)
                {
                    var row=new DockPanel();
                    if(!String.IsNullOrEmpty(link.Status))
                    {
                        var status=new ContentControl{Content=link.Status,ContentTemplate=(DataTemplate)Root.FindResource("LinkStatus"),
                            VerticalAlignment=VerticalAlignment.Center,MaxWidth=152,Margin=new Thickness(5,0,0,0)};
                        DockPanel.SetDock(status,Dock.Right);row.Children.Add(status);
                    }
                    if(!String.IsNullOrEmpty(link.Priority))
                    {
                        var priority=new ContentControl{Content=new Choice{Name=link.Priority},ContentTemplate=(DataTemplate)Root.FindResource("PriorityIcon"),
                            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5,0,0,0),ToolTip=link.Priority};
                        DockPanel.SetDock(priority,Dock.Right);row.Children.Add(priority);
                    }
                    var label=new TextBlock{Foreground=Ink("#203757"),FontSize=12,TextWrapping=TextWrapping.Wrap};
                    var key=new Run(link.Key){Foreground=Ink("#0959BD")};
                    label.Inlines.Add(key);label.Inlines.Add(new Run("  "+link.Summary));
                    row.Children.Add(label);
                    var button=new Button{Content=row,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(6,6,4,6),
                        Margin=new Thickness(0),Background=Brushes.Transparent,ToolTip=(link.Type+"  "+link.Key+"  "+link.Summary).Trim()};
                    System.Windows.Automation.AutomationProperties.SetName(button,link.Key+" "+link.Summary);
                    button.MouseEnter+=(s,e)=>key.TextDecorations=TextDecorations.Underline;
                    button.MouseLeave+=(s,e)=>key.TextDecorations=null;
                    button.Click+=(s,e)=>FollowIssue(link.Key);
                    rows.Children.Add(new Border{BorderBrush=Ink("#DDE4ED"),BorderThickness=new Thickness(0,0,0,1),Child=button});
                }
            }
        }
    }
}
