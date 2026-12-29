using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;

namespace TaskCenter
{
    // 按站点、账号、工单和对话保留最近一次终态。验证只对应当次会话及轮次，与是否已读无关。
    sealed class IssueReview
    {
        public string Thread,Turn,Status,Issue;
        public string JiraStatus,JiraStatusId;
        public bool JiraDone;
        public bool Transferred;
        internal bool ReadJira(Ticket ticket,JiraClient api=null)
        {
            bool changed=false;
            if(api!=null && ticket!=null && ticket.AssignmentKnown && Issue==api.Scope+"|"+ticket.Key)
            {
                bool other=PlannedTask.AssignedElsewhere(api,ticket);
                changed=Transferred!=other;Transferred=other;
            }
            if(ticket==null || String.IsNullOrWhiteSpace(ticket.Status) ||
                JiraStatus==ticket.Status && JiraStatusId==ticket.StatusId && JiraDone==ticket.Done)return changed;
            JiraStatus=ticket.Status;JiraStatusId=ticket.StatusId;JiraDone=ticket.Done;
            return true;
        }
        [System.Web.Script.Serialization.ScriptIgnore] public bool Pending {get{return Status=="completed" && !Verified;}}
        public long Started;
        public bool Verified;
        public bool Deployed,OnlineVerified,CleanOnFinish;
        [System.Web.Script.Serialization.ScriptIgnore] public bool AwaitOnline {get{return Status=="completed" && Verified && Deployed && !OnlineVerified;}}
        public string DeliveryError,DeliveryReport,DeliveryHead,DeliveryTarget;
        public string DeliveryFailureStage,DeploymentError;
        public long ProgressAt;
        internal bool RemoteConfirmed {get{return !String.IsNullOrEmpty(DeliveryHead) && !String.IsNullOrEmpty(DeliveryTarget);}}
        public DeploymentRecord Deployment;
        // 修复后可能仍交付同一个提交，定位构建时只接续原失败编号之后的新构建。
        internal DeploymentRecord RetryFrom;
        internal int PreviousFailure(JenkinsServer server,string job)
        {
            var previous=RetryFrom;
            return previous!=null && previous.Site==server.Site && previous.Job==job?previous.Number:0;
        }
        [System.Web.Script.Serialization.ScriptIgnore] public bool AwaitDeployment {get{return Status=="completed" && Verified && !Deployed;}}
        public bool Matches(string thread,string turn){return Thread==thread && Turn==turn;}
        public string Label()
        {
            if(Status=="completed")return !Verified || AwaitOnline?"待验证":Deployed?"已完成":"待部署";
            return Status=="failed"?"执行失败":"已中断";
        }
    }

    sealed class IssueProgress : INotifyPropertyChanged
    {
        internal Ticket Ticket;
        public WorkflowStep Step {get;private set;}
        public void SetStep(WorkflowStep next)
        {
            if(Step!=null && Step.Same(next))return;
            Step=next;
            var notify=PropertyChanged;
            if(notify!=null)notify(this,new PropertyChangedEventArgs("Step"));
        }
        string label="—";
        public string Label {get{return label;}}
        public FrameworkElement Badge {get{return JiraBoard.WorkflowBadge(label=="处理中"?"进行中":label);}}
        public event PropertyChangedEventHandler PropertyChanged;
        public void Set(string value)
        {
            if(value==label)return;
            label=value;
            var notify=PropertyChanged;
            if(notify!=null)
            {
                notify(this,new PropertyChangedEventArgs("Label"));
                notify(this,new PropertyChangedEventArgs("Badge"));
            }
        }
    }

    sealed partial class JiraBoard
    {
        readonly Dictionary<string,IssueProgress> progressRows=new Dictionary<string,IssueProgress>();
        readonly Dictionary<string,string> liveIssues=new Dictionary<string,string>();
        string IssueId(string key){return client.Scope+"|"+key;}
        IssueProgress BindProgress(Ticket ticket)
        {
            var cell=new IssueProgress{Ticket=ticket};
            progressRows[IssueId(ticket.Key)]=cell;
            UpdateRowStep(IssueId(ticket.Key),cell);
            return cell;
        }
        Ticket KnownTicket(string id)
        {
            if(String.IsNullOrEmpty(id))return null;
            IssueProgress cell;
            if(progressRows.TryGetValue(id,out cell) && cell.Ticket!=null && !String.IsNullOrWhiteSpace(cell.Ticket.Status))return cell.Ticket;
            Ticket fresh;
            if(FlowVisible && flowTickets.TryGetValue(id,out fresh))return fresh;
            if(client==null || !id.StartsWith(client.Scope+"|",StringComparison.Ordinal))return null;
            string key=id.Substring(client.Scope.Length+1);
            Ticket full;
            return details.TryGetValue(key,out full)?full:selected!=null && selected.Key==key?selected:null;
        }
        bool DevelopmentComplete(string id)
        {
            var ticket=KnownTicket(id);
            if(ticket!=null && !String.IsNullOrEmpty(ticket.Status))
                return prefs.DevelopmentComplete(id.Substring(0,id.LastIndexOf('|')),ticket.StatusId,ticket.Status,ticket.Done);
            return id!=null && prefs.DevelopmentComplete(ReviewFor(id,null));
        }
        void DevelopmentRulesChanged()
        {
            Rebuild();UpdateActions();
            if(shell!=null)shell.RefreshCards();
        }
        string ProgressLabel(string id)
        {
            if(prefs.Transferred(id))return "—";
            string current;
            if(liveIssues.TryGetValue(id,out current))return current;
            if(DevelopmentComplete(id))return "已完成";
            IssueReview review;
            return prefs.IssueReviews.TryGetValue(id,out review)?ReviewLabel(review):"—";
        }
        string ReviewLabel(IssueReview review)
        {
            if(review==null || review.Transferred || prefs.Transferred(review.Issue))return "—";
            if(prefs.DevelopmentComplete(review))return "已完成";
            return !review.Verified && prefs.Archived(review.Thread)?"已归档":review.Label();
        }
        string JiraConversationLabel(Entry entry)
        {
            if(entry.Request!=null || entry.Status!="completed")return entry.Label(Store.Now);
            var link=LinkedIssue(entry);
            var review=link==null?null:ReviewFor(link.Scope+"|"+link.Key,entry.Id);
            if(review!=null && review.Matches(entry.Id,entry.Turn))
                return ReviewLabel(review)+(entry.Unread?" · 未查看":"");
            return "历史会话";
        }
        IssueReview ReviewFor(string key,string thread)
        {
            IssueReview review;
            if(!String.IsNullOrEmpty(thread))
                return prefs.ThreadReviews.TryGetValue(thread,out review) && review.Issue==key?review:null;
            return prefs.IssueReviews.TryGetValue(key,out review)?review:null;
        }
        void AggregateReviews()
        {
            // 同一工单有多轮独立对话时，先展示还需要人工验证的那一条。
            foreach(var group in prefs.ThreadReviews.Values.Where(r=>r!=null && r.Issue!=null).GroupBy(r=>r.Issue))
            {
                var review=group.Where(r=>!prefs.HistoryOnly(r.Thread,r.Turn)).OrderByDescending(r=>!prefs.Archived(r.Thread))
                    .ThenByDescending(r=>r.Pending).ThenByDescending(r=>r.AwaitDeployment).ThenByDescending(r=>r.AwaitOnline)
                    .ThenByDescending(r=>r.Status=="failed" || r.Status=="interrupted").ThenByDescending(r=>r.Started).FirstOrDefault();
                if(review==null)prefs.IssueReviews.Remove(group.Key);else prefs.IssueReviews[group.Key]=review;
            }
        }
        void RefreshProgress()
        {
            liveIssues.Clear();
            bool changed=false;
            foreach(var entry in latest)
            {
                // 外部对话可能和工单共用目录，不据此生成待验证、待部署等工单记录。
                if(!OwnsFlowEntry(entry) && (entry.Issue==null || String.IsNullOrWhiteSpace(entry.Issue.Scope)))continue;
                var link=LinkedIssue(entry);
                if(link==null || String.IsNullOrEmpty(link.Scope) || !JiraClient.ValidKey(link.Key) || String.IsNullOrEmpty(entry.Id))continue;
                string key=link.Scope+"|"+link.Key;
                if(entry.Request!=null){liveIssues[key]="待回复";continue;}
                if(entry.Status=="inProgress"){if(!liveIssues.ContainsKey(key))liveIssues[key]="处理中";continue;}
                if(prefs.HistoryOnly(entry.Id,entry.Turn))continue;
                if(entry.Status!="completed" && entry.Status!="failed" && entry.Status!="interrupted")continue;
                var previous=ReviewFor(key,entry.Id);
                if(previous!=null && (previous.Started>entry.Start || previous.Matches(entry.Id,entry.Turn) && previous.Status==entry.Status))continue;
                var last=previous??ReviewFor(key,null);
                var next=new IssueReview{Issue=key,Thread=entry.Id,Turn=entry.Turn,Status=entry.Status,Started=entry.Start,
                    Verified=entry.Status=="completed" && book.All.Any(w=>w.Accepted && w.ThreadId==entry.Id && w.TurnId==entry.Turn && w.Match==key)};
                if(last!=null){next.JiraStatus=last.JiraStatus;next.JiraStatusId=last.JiraStatusId;next.JiraDone=last.JiraDone;}
                next.Transferred=last!=null && last.Transferred;
                next.ReadJira(KnownTicket(key),client);
                prefs.ThreadReviews[entry.Id]=next;
                changed=true;
            }
            foreach(var item in treeTasks.Values.Where(task=>task.Running && task.Issue!=null))
                if(!liveIssues.ContainsKey(item.Issue))liveIssues[item.Issue]="处理中";
            foreach(var work in book.All.AsEnumerable().Reverse())
            {
                if(work.Scope=="local" || String.IsNullOrEmpty(work.ThreadId) || String.IsNullOrEmpty(work.TurnId) || work.LastState!="待验收" ||
                    prefs.ThreadReviews.ContainsKey(work.ThreadId))continue;
                prefs.ThreadReviews[work.ThreadId]=new IssueReview{Issue=work.Match,Thread=work.ThreadId,Turn=work.TurnId,Status="completed",Verified=work.Accepted};
                prefs.ThreadReviews[work.ThreadId].ReadJira(KnownTicket(work.Match),client);
                changed=true;
            }
            if(changed)
            {
                AggregateReviews();
                try{prefs.Save(prefsFile);}catch(Exception ex){Fail(ex);}
            }
            foreach(var entry in latest)prefs.ApplyReview(entry);
            RefreshRowSteps();
        }
        string SelectedThread()
        {
            return current!=null && current.ThreadId!=null?current.ThreadId:workspace==null?null:workspace.ThreadId;
        }
        void ShowReview(bool ready)
        {
            string id=ready && client!=null?IssueId(selected.Key):null;
            string thread=SelectedThread();
            var review=id==null || freshIssueChat && thread==null?null:ReviewFor(id,thread);
            var entry=thread==null?null:latest.FirstOrDefault(e=>e.Id==thread);
            string state=id==null || freshIssueChat && thread==null?"—":thread==null?ProgressLabel(id):
                entry!=null && entry.Request!=null?"待回复":entry!=null && entry.Status=="inProgress"?"处理中":ReviewLabel(review);
            if(PreparingIssue(id))state="处理中";
            if(id!=null && ForkRoot(thread)!=null)
            {
                state=ProgressLabel(id);
                if(review!=ReviewFor(id,null) || prefs.HistoryOnly(thread,entry==null?null:entry.Turn))review=null;
            }
            var button=Btn("VerifyAi");
            bool finished=id!=null && DevelopmentComplete(id);
            if(finished && state!="待回复" && state!="处理中")state="已完成";
            if(prefs.Transferred(id))state="—";
            bool actionable=!finished && review!=null && !prefs.Archived(review.Thread) && (state=="待验证" || state=="待部署" || state=="已完成");
            var pending=actionable && review.Pending?LocalCheckWork(review):null;
            bool paused=pending!=null && !pending.Checking;
            PresentLocalCheck(paused?pending:null,review);
            Show("VerifyAi",actionable && !paused);
            var work=review==null?null:book.All.LastOrDefault(w=>w.Match==id && review.Matches(w.ThreadId,w.TurnId));
            button.Content=work!=null && work.DeliveryStage!=null?work.DeliveryStage:review!=null && review.AwaitOnline?"线上验证通过":review!=null && review.OnlineVerified?"撤销线上验证":review!=null && review.Verified?"撤销本地验证":review!=null && review.DeliveryError!=null?"重新交付":"本地验证通过并推送";
            button.Tag=actionable?review:null;
            button.IsEnabled=actionable && (work==null || !work.Checking) && !Deploying(review);
            bool verify=actionable && !paused && state=="待验证" && button.IsEnabled;
            string hint=!verify?null:review.AwaitOnline?"部署成功，请在开发环境验证功能。验证通过后，工单才会标记为已完成。":
                review.DeliveryError!=null?"上次交付未完成，请检查错误信息后重新交付。":"请先在本地验证功能。验证通过后提交并推送代码，再手动部署。";
            button.ToolTip=hint;
            Show("VerifyHint",verify);
            Label("VerifyHint").Text=hint;
            bool tracking=review!=null && Deploying(review);
            ShowDeployment(actionable || tracking?review:null);
            Show("AiState",state!="—");
            Label("AiState").Foreground=Ink(paused?"#6941B7":"#31577E");
            Label("AiState").Text=paused?"待本地验证":tracking ? starting.Contains(review)?"提交部署中":
                !watching.Contains(review.Deployment)?"同步暂停":review.Deployment.Locating?"核对队列中":
                review.Deployment.Number==0?"部署排队中":"部署中" : state;
        }
        void VerifyIssue()
        {
            if(client==null || selected==null)return;
            string key=IssueId(selected.Key);
            var expected=Btn("VerifyAi").Tag as IssueReview;
            RefreshProgress();
            var review=ReviewFor(key,SelectedThread());
            if(expected!=review || review==null || DevelopmentComplete(key) || review.Status!="completed" || ChatView.Handling(review.Thread) ||
                (ForkRoot(review.Thread)!=null && (liveIssues.ContainsKey(key) || review!=ReviewFor(key,null))) ||
                latest.Any(e=>e.Id==review.Thread && (e.Turn!=review.Turn || e.Request!=null || e.Status!="completed")))
                throw new InvalidOperationException("AI 任务已变化，请在本轮结束后验证。");
            CompleteReview(key,review);
        }
        void ConfirmOnline(IssueReview review)
        {
            if(!review.Verified || !review.Deployed || review.Deployment==null || review.Deployment.Number<=0 || review.Deployment.Result!="SUCCESS" ||
               review!=ReviewFor(review.Issue,review.Thread) || DevelopmentComplete(review.Issue) || !CanFollowReview(review))
                throw new InvalidOperationException("请先确认当前工单已成功部署。");
            var matching=book.All.Where(w=>w.Match==review.Issue && review.Matches(w.ThreadId,w.TurnId) && !w.Removed).ToArray();
            if(matching.Any(w=>w.Checking || IsRunning(w)))throw new InvalidOperationException("工作区仍在使用。");
            review.OnlineVerified=!review.OnlineVerified;
            AggregateReviews();
            try{prefs.Save(prefsFile);}catch{review.OnlineVerified=!review.OnlineVerified;AggregateReviews();throw;}
            foreach(var w in matching)w.AwaitOnline=review.AwaitOnline;
            if(matching.Length>0)book.Save();
            Rebuild();UpdateActions();if(shell!=null)shell.RefreshCards();
            if(review.OnlineVerified && review.CleanOnFinish)
                StartRelease(review);
        }
        void SetVerified(string key,IssueReview review,bool value,bool release=true,DeploymentRecord existingBuild=null)
        {
            if(value && !review.RemoteConfirmed)throw new InvalidOperationException("尚未确认远程分支包含本次提交。");
            var matching=book.All.Where(w=>w.Match==key && review.Matches(w.ThreadId,w.TurnId) && !w.Removed).ToArray();
            if(matching.Any(w=>release && w.Checking || IsRunning(w)))throw new InvalidOperationException("工作区仍有任务在运行。");
            bool before=review.Verified;
            bool deployed=review.Deployed,online=review.OnlineVerified;
            var record=review.Deployment;
            review.Verified=value;review.OnlineVerified=false;review.Deployed=false;review.Deployment=existingBuild;
            AggregateReviews();
            try{prefs.Save(prefsFile);}catch{review.Verified=before;review.OnlineVerified=online;review.Deployed=deployed;review.Deployment=record;AggregateReviews();throw;}
            foreach(var w in matching){w.Accepted=value;w.AwaitDeployment=value;w.AwaitOnline=false;}
            if(matching.Length>0)book.Save();
            RefreshProgress();
            Rebuild();UpdateActions();
            if(shell!=null)shell.RefreshCards();
        }
    }
}
