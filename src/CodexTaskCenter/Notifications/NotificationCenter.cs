using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        NoticeLog log;
        TaskNotice expandedNotice,lastFailure;
        Button removalRetry;
        string inboxTab="InboxAll",reviewStamp;
        bool ViewingNotices {get{return UI<Border>("Inbox").Visibility==Visibility.Visible;}}
        readonly string[] inboxTabs={"InboxAll","InboxErrors","InboxReviews","InboxDone"};
        void SetupNotices(string file)
        {
            log=new NoticeLog(file==null?Path.Combine(Store.SettingsDir,"notifications.dat"):file+".notifications");
            Btn("Notifications").Click+=(s,e)=>OpenNotices(null);
            Btn("NoticeTip").Click+=(s,e)=>OpenNotices(lastFailure);
            Btn("InboxBack").Click+=(s,e)=>CloseNotices();
            foreach(var id in inboxTabs)Btn(id).Click+=(s,e)=>{
                inboxTab=id;expandedNotice=null;DrawNotices();
                UI<ScrollViewer>("InboxScroll").ScrollToTop();
            };
            UpdateNotices(true);
        }
        void CloseNotices()
        {
            Show("Inbox",false);
            Btn("Notifications").Background=Brushes.Transparent;
        }
        void OpenNotices(TaskNotice item)
        {
            inboxTab=item==null?"InboxAll":"InboxErrors";
            expandedNotice=item;lastFailure=null;
            Show("Inbox",true);
            Btn("Notifications").Background=Ink("#DFECFC");
            UpdateNotices(true);
            UI<ScrollViewer>("InboxScroll").ScrollToTop();
        }
        void RecordFailure(TaskNotice item,string reason)
        {
            if(closed || log==null)return;
            var row=log.Items.FirstOrDefault(n=>!n.Done && n.Same(item))??item;
            row.Reason=TaskNotice.Clean(reason);row.Time=Store.Now;row.Attempts++;
            log.Items.Remove(row);
            log.Items.Insert(0,row);
            lastFailure=row;
            log.Save();
            UpdateNotices(true);
        }
        void ResolveNotice(TaskNotice item)
        {
            var found=log.Items.FirstOrDefault(n=>!n.Done && n.Same(item));
            if(found==null)return;
            found.Done=true;
            if(lastFailure==found)lastFailure=null;
            if(expandedNotice==found)expandedNotice=null;
            log.Save();UpdateNotices(true);
        }
        void ResolveRemoval(Workspace w)
        {
            foreach(var n in log.Items.Where(x=>!x.Done && x.Kind=="remove" && x.Target==w.Tag && x.Scope==w.Scope).ToArray())ResolveNotice(n);
        }
        void RemovalFailed(Workspace w,string reason)
        {
            RecordFailure(TaskNotice.Removal(w),reason);
            if(workspace==w)Say(w.Key+" · "+w.Retained);
            if(shell!=null)shell.WorktreeWarning(new Entry{Id=w.ThreadId,Turn=w.TurnId,Project=w.Key},w);
        }
        void UpdateNotices(bool force=false)
        {
            if(closed || log==null)return;
            var pending=latest.Where(e=>e.PendingVerification).ToList();
            var stamp=String.Join("|",pending.Select(e=>e.Id+"/"+e.Turn+"/"+e.Title));
            if(!force && stamp==reviewStamp)return;
            reviewStamp=stamp;
            int errors=log.Items.Count(n=>!n.Done),count=errors+pending.Count;
            Show("NoticeBadge",count>0);
            UI<Border>("NoticeBadge").Background=Ink(errors==0?"#6450AE":"#B6342A");
            Label("NoticeCount").Text=count.ToString();
            Btn("Notifications").ToolTip=errors+" 条错误，"+pending.Count+" 项待验证";
            Show("NoticeTip",lastFailure!=null || log.Error!=null);
            Label("NoticeSummary").Text=log.Error??(lastFailure==null?"":lastFailure.Title);
            Btn("NoticeTip").ToolTip=log.Error??(lastFailure==null?"":lastFailure.Reason);
            if(ViewingNotices)DrawNotices();
        }
        Workspace NoticeWorkspace(TaskNotice n)
        {
            return book.All.FirstOrDefault(w=>w.Tag==n.Target && w.Scope==n.Scope);
        }
        string RetryBlock(TaskNotice n)
        {
            if(n.Kind!="remove")return null;
            var w=NoticeWorkspace(n);
            var block=RemovalBlock(w);
            if(block!=null)return block;
            if(w.ThreadId!=n.Thread || w.TurnId!=n.Turn)return "任务已变化，请到原工作区重新检查。";
            return null;
        }
        async Task RetryNotice(TaskNotice n)
        {
            if(closed || Busy || n.Done || !log.Items.Contains(n) || RetryBlock(n)!=null)return;
            if(n.Kind=="remove"){await RemoveLocal(NoticeWorkspace(n));return;}
            if(n.Kind!="query" && n.Kind!="detail" && n.Kind!="today")return;
            if(client==null || client.Scope!=n.Scope)await Activate(n.Scope);
            if(closed || client==null || client.Scope!=n.Scope || Busy)return;
            if(n.Kind=="today"){suggestionTime=DateTime.MinValue;OpenPlans();return;}
            if(n.Kind=="detail")
            {
                var entry=latest.FirstOrDefault(e=>e.Id==n.Thread);
                await SelectTicket(tickets.FirstOrDefault(t=>t.Key==n.Target)??new Ticket{Key=n.Target,Project=n.Target.Split('-')[0]},entry);
                return;
            }
            TableView();
            await RunAction(async()=>{
                await LoadPage(new IssueFilter{Name=n.Filter,Jql=n.Query},n.Start,n.Size);
                if(client!=null && client.Scope==n.Scope)TableView();
            });
        }

        void DrawNotices()
        {
            var list=UI<StackPanel>("InboxRows");
            removalRetry=null;
            list.Children.Clear();
            foreach(var id in inboxTabs)Btn(id).Tag=inboxTab==id?"Active":null;
            var reviews=latest.Where(e=>e.PendingVerification).OrderByDescending(e=>e.End).ToArray();
            Btn("InboxErrors").Content="错误  "+log.Items.Count(n=>!n.Done);
            Btn("InboxReviews").Content="待验证  "+reviews.Length;
            if(inboxTab!="InboxReviews")
                foreach(var n in log.Items.Where(n=>n.Done==(inboxTab=="InboxDone")))NoticeRow(list,n,null);
            if(inboxTab=="InboxAll" || inboxTab=="InboxReviews")
                foreach(var e in reviews)NoticeRow(list,null,e);
            if(list.Children.Count==0)
                list.Children.Add(new TextBlock{Text=inboxTab=="InboxDone"?"暂无已处理记录":"当前没有需要处理的通知",Foreground=Ink("#576A82"),HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,60,0,0)});
        }
        void NoticeRow(StackPanel list,TaskNotice n,Entry entry)
        {
            bool review=entry!=null;
            var tone=review?"#6346AD":n.Done?"#39755F":"#A92D23";
            var row=new StackPanel();
            list.Children.Add(new Border{Child=row,BorderBrush=Ink("#E4EAF2"),BorderThickness=new Thickness(0,0,0,1)});
            var line=new DockPanel();
            var time=review?entry.End:n.Time;
            var arrow=new TextBlock{Text=review?"\uE76C":expandedNotice==n?"\uE70D":"\uE76C",FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Margin=new Thickness(12,0,2,0),FontSize=11,VerticalAlignment=VerticalAlignment.Center,Foreground=Ink("#5D6B7C")};
            DockPanel.SetDock(arrow,Dock.Right);line.Children.Add(arrow);
            var date=new TextBlock{Text=time>0?DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime.ToString("MM-dd HH:mm"):"",
                VerticalAlignment=VerticalAlignment.Center,FontSize=12,Foreground=Ink("#576A82")};
            DockPanel.SetDock(date,Dock.Right);line.Children.Add(date);
            var title=review?IssueTitle(entry):n.Title;
            var label=new StackPanel{Margin=new Thickness(0,0,12,0)};
            var scope=review?LinkedIssue(entry):null;
            string source=review?(scope==null?entry.Project:ProfileName(scope.Scope)):ProfileName(n.Scope);
            label.Children.Add(new TextBlock{Text=(review?"待验证":n.Done?"已处理":"错误")+"   ·   "+source+(!review && n.Attempts>1?"   ·   "+n.Attempts+" 次":""),
                Foreground=Ink(tone),FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis});
            label.Children.Add(new TextBlock{Text=title,TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,4,0,0)});
            line.Children.Add(label);
            var open=new Button{Content=line,Padding=new Thickness(10,12,10,12),Margin=new Thickness(0,2,0,2),Background=Brushes.Transparent,
                HorizontalContentAlignment=HorizontalAlignment.Stretch};
            System.Windows.Automation.AutomationProperties.SetName(open,title);
            open.Click+=(s,e)=>{
                if(review)
                {
                    var target=latest.FirstOrDefault(x=>x.Id==entry.Id && x.Turn==entry.Turn && x.PendingVerification);
                    if(target!=null && !Busy){CloseNotices();OpenEntry(target);if(current!=null && current.ThreadId==target.Id)current.HideSide();}
                    else UpdateNotices(true);
                    return;
                }
                expandedNotice=expandedNotice==n?null:n;DrawNotices();
            };
            row.Children.Add(open);
            if(review || expandedNotice!=n)return;
            var w=n.Kind=="remove"?NoticeWorkspace(n):null;
            var info=n.Reason+(n.Kind=="query"?"\n\n"+n.Query+"\n每页 "+n.Size+" 条":w==null?"":"\n\n"+w.Branch+"\n"+w.Folder);
            row.Children.Add(new TextBlock{Text=info,TextWrapping=TextWrapping.Wrap,Foreground=Ink("#374B64"),Margin=new Thickness(10,0,10,12)});
            if(n.Done)return;
            var bar=new WrapPanel{Margin=new Thickness(8,0,0,14)};
            if(n.Kind!="other")
            {
                var retry=new Button{Content="重试",Style=(Style)Root.FindResource("primary"),MinWidth=70};
                if(n.Kind=="remove")removalRetry=retry;
                string why=RetryBlock(n);retry.IsEnabled=why==null;retry.ToolTip=why;
                ToolTipService.SetShowOnDisabled(retry,true);
                retry.Click+=async(s,e)=>{
                    retry.IsEnabled=false;retry.Content="重试中…";
                    try{await RetryNotice(n);}catch(Exception ex){RecordFailure(n,ex.Message);}
                    finally{if(!closed && ViewingNotices)DrawNotices();}
                };
                bar.Children.Add(retry);
            }
            if(w!=null && !w.Removed)
            {
                var locate=new Button{Content="打开工作区"};
                locate.Click+=(s,e)=>{CloseNotices();OpenWorkspace(w,latest.FirstOrDefault(t=>t.Id==w.ThreadId));};
                bar.Children.Add(locate);
            }
            var dismiss=new Button{Content="标为已处理",Background=Brushes.Transparent};
            dismiss.Click+=(s,e)=>ResolveNotice(n);bar.Children.Add(dismiss);
            row.Children.Add(bar);
        }
    }
}
