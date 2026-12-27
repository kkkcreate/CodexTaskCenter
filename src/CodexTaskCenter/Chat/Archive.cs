using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    // 仅保存索引，历史消息继续按原会话编号分页读取，与工作区路径无关。
    sealed class ArchivedChat
    {
        public string Thread,Turn,Title,Project,Folder,Status,Plan;
        public long Time,LastExchange;
        public IssueLink Issue;
        public bool Matches(string scope,string key){return Issue!=null && Issue.Scope==scope && Issue.Key==key;}
        public Entry History()
        {
            long activity=LastExchange>0?LastExchange:Time;
            return new Entry{Id=Thread,Turn=Turn,Title=Title,Project=Project,DirectoryPath=Folder,Status=Status,Issue=Issue,End=activity,Updated=activity};
        }
    }

    sealed partial class ChatView
    {
        internal Action CollapseIssue;
        internal Action<ChatView> ArchiveRequest;
        internal bool Archived {get;private set;}
        internal bool ArchiveBlocked {get{return Busy || Maintaining || sending || queuedTurn!=null || ExternalRunning;}}
        internal Entry ArchiveEntry()
        {
            return source??new Entry{Id=thread,Turn=LastCompleted,Title=Get<TextBlock>("Heading").Text,DirectoryPath=dir,Project=Path.GetFileName(dir),Status="completed"};
        }
        internal void RefreshArchiveButton()
        {
            Btn("ForkChat").Visibility=ForkOpened!=null && !String.IsNullOrEmpty(thread) && !ExternalReadOnly?Visibility.Visible:Visibility.Collapsed;
            Btn("ForkChat").IsEnabled=!externalBusy;
            var button=Btn("ArchiveChat");
            button.Visibility=!Archived && ArchiveRequest!=null && !String.IsNullOrEmpty(thread)?Visibility.Visible:Visibility.Collapsed;
            button.IsEnabled=!ArchiveBlocked;
            button.ToolTip=button.IsEnabled?"归档对话":"请先结束当前任务";
        }
        internal void SetupArchive()
        {
            Btn("ArchiveChat").Click+=(s,e)=>{if(!ArchiveBlocked && ArchiveRequest!=null)ArchiveRequest(this);};
            Btn("ForkChat").Click+=(s,e)=>CheckExternal(true);
        }
        internal void ReadArchive(ArchivedChat archive,Action next)
        {
            if(Archived)return;
            Archived=true;
            Get<Border>("ExternalBar").Visibility=Visibility.Collapsed;
            if(cancelInline!=null)cancelInline();
            foreach(var item in messages.Values)if(item.Edit!=null)item.Edit.Visibility=Visibility.Collapsed;
            timer.Stop();StopMic();CloseQuickFiles();ResetConnection();
            PrepareWorkspace=null;
            source=archive.History();
            input.IsReadOnly=true;
            Get<StackPanel>("ComposerArea").Visibility=Visibility.Collapsed;
            Get<Border>("ArchiveBar").Visibility=Visibility.Visible;
            Get<TextBlock>("Location").Text="已归档";
            Get<TextBlock>("Location").ToolTip=null;
            Btn("ArchiveNext").Visibility=archive.Issue==null?Visibility.Visible:Visibility.Collapsed;
            Btn("ArchiveNext").Click+=(s,e)=>next();
            Btn("VerifyPlan").Visibility=Visibility.Collapsed;
            RefreshArchiveButton();
            HideSide();
            Get<TextBlock>("Welcome").Text="正在读取归档对话…";
            if(Root.IsVisible)RefreshHistory();
        }
    }

    sealed partial class JiraBoard
    {
        string archiveScope,archiveKey,archivePlan;
        IEnumerable<ArchivedChat> ArchivedFor(string scope,string key)
        {
            return prefs.Archives.Values.Where(a=>a.Matches(scope,key)).OrderByDescending(a=>a.Time);
        }
        void SetupArchives()
        {
            Btn("Archives").Click+=(s,e)=>OpenArchives();
            Btn("ArchiveBack").Click+=(s,e)=>CloseArchives();
            Box("ArchiveSearch").TextChanged+=(s,e)=>DrawArchives();
            // 旧版只记录已移除的工作区。以登记的会话为准，不扫描或修改任何仓库。
            bool changed=false;
            foreach(var w in book.All.Where(x=>x.Removed && !x.AutoReleased && !String.IsNullOrEmpty(x.ThreadId)))
            {
                if(prefs.Archived(w.ThreadId) || book.All.Any(other=>!other.Removed && other.ThreadId==w.ThreadId))continue;
                var review=ReviewFor(w.Match,w.ThreadId);
                var e=WorkspaceEntry(w);
                if(review!=null){e.End=review.Started;e.Status=review.Status;}
                prefs.Archives[e.Id]=ArchiveIndex(e);
                changed=true;
            }
            if(prefs.Archives.Count>0)AggregateReviews();
            if(changed)try{prefs.Save(prefsFile);}catch(Exception ex){Fail(ex);}
        }
        Entry WorkspaceEntry(Workspace w)
        {
            return latest.FirstOrDefault(x=>x.Id==w.ThreadId)??new Entry{Id=w.ThreadId,Turn=w.TurnId,DirectoryPath=w.Folder,
                Title=w.Summary??w.Key,Project=Path.GetFileName(w.Repository??""),Status="completed",Owned=true};
        }
        ArchivedChat ArchiveIndex(Entry entry)
        {
            var plan=prefs.Plans.FirstOrDefault(p=>p.Key==null && p.Thread==entry.Id);
            var link=LinkedIssue(entry);
            return new ArchivedChat{Thread=entry.Id,Turn=entry.Turn,Title=link==null?entry.Title:IssueTitle(entry),Issue=link,
                Plan=plan==null?null:plan.Id,Project=entry.Project,Folder=entry.DirectoryPath,Status=entry.Status,Time=entry.End,LastExchange=LastActivity(entry)};
        }
        void ArchiveView(ChatView view)
        {
            if(view.ArchiveBlocked || view.Archived)return;
            ArchiveThread(latest.FirstOrDefault(e=>e.Id==view.ThreadId)??view.ArchiveEntry(),view);
        }
        void ArchiveThread(Entry entry,ChatView origin=null,bool released=false)
        {
            if(entry==null || String.IsNullOrEmpty(entry.Id))return;
            var id=entry.Id;
            var active=latest.FirstOrDefault(x=>x.Id==id)??entry;
            var views=chats.Values.Concat(new[]{origin}).Where(v=>v!=null && v.ThreadId==id).Distinct().ToList();
            if(!released && (Busy || active.Status=="inProgress" || views.Any(v=>v.ArchiveBlocked) ||
                book.All.Any(w=>w.ThreadId==id && w.Checking)))return;
            ArchivedChat archive;
            if(!prefs.Archives.TryGetValue(id,out archive))
            {
                archive=ArchiveIndex(active);
                archive.Time=Store.Now;
                prefs.Archives.Add(id,archive);
                try{prefs.Save(prefsFile);}
                catch(Exception ex){if(!released){prefs.Archives.Remove(id);Fail(ex);return;}Fail(ex);}
            }
            foreach(var v in views)ShowArchived(v,archive);
            latest=latest.Where(x=>x.Id!=id).ToList();
            signature=null;
            AggregateReviews();RefreshProgress();
            Rebuild();UpdateActions();
            if(shell!=null)shell.RefreshCards();
            if(UI<Border>("ArchivePage").IsVisible)DrawArchives();
            // 归档只改变会话的可见性，保留本地工作区。
        }
        void ArchiveRemoved(Workspace w)
        {
            if(!String.IsNullOrEmpty(w.ThreadId) && !prefs.Archived(w.ThreadId))ArchiveThread(WorkspaceEntry(w),null,true);
            if(workspace!=w)return;
            workspace=null;
            if(selected!=null && details.ContainsKey(selected.Key) && (current==null || current.ThreadId!=w.ThreadId || w.ThreadId==null))
                MountWork(null,details[selected.Key],null);
            else if(selected==null && !Planning && !settings)
            {
                if(current!=null && current.Archived){Layout(false);Show("Metrics",false);}
                else NewChat();
            }
        }
        void ShowArchived(ChatView view,ArchivedChat item)
        {
            view.ReadArchive(item,()=>{if(!Busy)NewChat();});
        }
        void ArchiveMenu(Button row,Entry e)
        {
            var menu=new ContextMenu{Style=(Style)Root.FindResource("workflowMenu")};
            var command=new MenuItem{Header="归档对话",Style=(Style)Root.FindResource("workflowItems")};
            command.Click+=(s,a)=>ArchiveThread(e);
            menu.Opened+=(s,a)=>command.IsEnabled=!Busy && e.Status!="inProgress" &&
                !book.All.Any(w=>w.ThreadId==e.Id && w.Checking) &&
                !chats.Values.Any(v=>v.ThreadId==e.Id && v.ArchiveBlocked);
            menu.Items.Add(command);
            row.ContextMenu=menu;
        }
        void CloseArchives()
        {
            if(UI<Border>("ArchivePage").Visibility!=Visibility.Visible)return;
            Show("ArchivePage",false);
            SelectRail(settings?"Settings":Planning?"Planner":FlowVisible?"Workflow":UI<DockPanel>("Results").Visibility==Visibility.Visible?"TableView":module);
        }
        void OpenArchives(string scope=null,string key=null,PlannedTask plan=null)
        {
            archiveScope=scope;archiveKey=key;archivePlan=plan==null?null:plan.Id;
            Label("ArchiveTitle").Text=key!=null?key+"  /  已归档":plan!=null?plan.Title+"  /  已归档":"已归档";
            Show("ArchivePage",true);
            SelectRail("Archives");
            Box("ArchiveSearch").Clear();
            DrawArchives();
            Box("ArchiveSearch").Focus();
        }
        void DrawArchives()
        {
            var rows=UI<StackPanel>("ArchiveRows");
            rows.Children.Clear();
            string query=Box("ArchiveSearch").Text.Trim();
            Show("ArchiveHint",query=="");
            foreach(var record in prefs.Archives.Values.OrderByDescending(a=>a.Time))
            {
                if(archiveKey!=null && !record.Matches(archiveScope,archiveKey) || archivePlan!=null && record.Plan!=archivePlan)continue;
                var time=record.Time>0?DateTimeOffset.FromUnixTimeSeconds(record.Time).LocalDateTime.ToString("yyyy-MM-dd HH:mm"):"";
                var project=record.Issue==null?record.Project:ProfileName(record.Issue.Scope);
                string folder=record.Issue==null?"":Path.GetFileName(record.Folder??"");
                var meta=String.Join("    ",new[]{time,project,folder}.Where(p=>!String.IsNullOrWhiteSpace(p)));
                if((record.Title+" "+record.Project+" "+meta).IndexOf(query,StringComparison.OrdinalIgnoreCase)<0)continue;
                Link(rows,"archive:"+record.Thread,record.Title,meta,()=>OpenArchived(record),record.Issue!=null);
            }
            if(rows.Children.Count==0)Caption(rows,query==""?"暂无归档对话":"没有匹配的归档对话","#52647B");
            UI<ScrollViewer>("ArchiveScroll").ScrollToTop();
        }
        void OpenArchived(ArchivedChat item)
        {
            CloseArchives();
            if(item.Issue!=null && client!=null && item.Issue.Scope==client.Scope)
            {
                OpenTicket(tickets.FirstOrDefault(t=>t.Key==item.Issue.Key)??new Ticket{Key=item.Issue.Key,Project=item.Issue.Key.Split('-')[0],Summary=item.Issue.Summary},item.History());
                return;
            }
            // 离线或切到其他账号后仍能读取本地记录，不切换登录身份。
            Reset();Module("Chats");ShowThread(item.History());
        }
    }
}
