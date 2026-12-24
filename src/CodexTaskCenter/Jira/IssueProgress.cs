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
        [System.Web.Script.Serialization.ScriptIgnore] public bool Pending {get{return Status=="completed" && !Verified;}}
        public long Started;
        public bool Verified;
        public bool Matches(string thread,string turn){return Thread==thread && Turn==turn;}
        public string Label()
        {
            if(Status=="completed")return Verified?"已完成":"待验证";
            return Status=="failed"?"执行失败":"已中断";
        }
    }

    sealed class IssueProgress : INotifyPropertyChanged
    {
        string label="—";
        public string Label {get{return label;}}
        public event PropertyChangedEventHandler PropertyChanged;
        public void Set(string value)
        {
            if(value==label)return;
            label=value;
            var notify=PropertyChanged;
            if(notify!=null)notify(this,new PropertyChangedEventArgs("Label"));
        }
    }

    sealed partial class JiraBoard
    {
        readonly Dictionary<string,IssueProgress> progressRows=new Dictionary<string,IssueProgress>();
        readonly Dictionary<string,string> liveIssues=new Dictionary<string,string>();
        string IssueId(string key){return client.Scope+"|"+key;}
        IssueProgress BindProgress(Ticket ticket)
        {
            var cell=new IssueProgress();
            progressRows[IssueId(ticket.Key)]=cell;
            cell.Set(ProgressLabel(IssueId(ticket.Key)));
            return cell;
        }
        string ProgressLabel(string id)
        {
            string current;
            if(liveIssues.TryGetValue(id,out current))return current;
            IssueReview review;
            return prefs.IssueReviews.TryGetValue(id,out review)?ReviewLabel(review):"—";
        }
        string ReviewLabel(IssueReview review)
        {
            if(review==null)return "—";
            return !review.Verified && prefs.Archived(review.Thread)?"已归档":review.Label();
        }
        string JiraConversationLabel(Entry entry)
        {
            if(entry.Request!=null || entry.Status!="completed")return entry.Label(Store.Now);
            var link=LinkedIssue(entry);
            var review=link==null?null:ReviewFor(link.Scope+"|"+link.Key,entry.Id);
            if(review!=null && review.Matches(entry.Id,entry.Turn))
                return review.Label()+(entry.Unread?" · 未查看":"");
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
                prefs.IssueReviews[group.Key]=group.OrderByDescending(r=>!prefs.Archived(r.Thread)).ThenByDescending(r=>r.Pending).ThenByDescending(r=>r.Started).First();
        }
        void RefreshProgress()
        {
            liveIssues.Clear();
            bool changed=false;
            foreach(var entry in latest)
            {
                var link=LinkedIssue(entry);
                if(link==null || String.IsNullOrEmpty(link.Scope) || !JiraClient.ValidKey(link.Key) || String.IsNullOrEmpty(entry.Id))continue;
                string key=link.Scope+"|"+link.Key;
                if(entry.Request!=null){liveIssues[key]="待回复";continue;}
                if(entry.Status=="inProgress"){if(!liveIssues.ContainsKey(key))liveIssues[key]="处理中";continue;}
                if(entry.Status!="completed" && entry.Status!="failed" && entry.Status!="interrupted")continue;
                var previous=ReviewFor(key,entry.Id);
                if(previous!=null && (previous.Started>entry.Start || previous.Matches(entry.Id,entry.Turn) && previous.Status==entry.Status))continue;
                prefs.ThreadReviews[entry.Id]=new IssueReview{Issue=key,Thread=entry.Id,Turn=entry.Turn,Status=entry.Status,Started=entry.Start,
                    Verified=entry.Status=="completed" && book.All.Any(w=>w.Accepted && w.ThreadId==entry.Id && w.TurnId==entry.Turn && w.Match==key)};
                changed=true;
            }
            foreach(var work in book.All.AsEnumerable().Reverse())
            {
                if(work.Scope=="local" || String.IsNullOrEmpty(work.ThreadId) || String.IsNullOrEmpty(work.TurnId) || work.LastState!="待验收" ||
                    prefs.ThreadReviews.ContainsKey(work.ThreadId))continue;
                prefs.ThreadReviews[work.ThreadId]=new IssueReview{Issue=work.Match,Thread=work.ThreadId,Turn=work.TurnId,Status="completed",Verified=work.Accepted};
                changed=true;
            }
            if(changed)
            {
                AggregateReviews();
                try{prefs.Save(prefsFile);}catch(Exception ex){Fail(ex);}
            }
            foreach(var entry in latest)entry.PendingVerification=prefs.Pending(entry);
            foreach(var pair in progressRows)pair.Value.Set(ProgressLabel(pair.Key));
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
            var button=Btn("VerifyAi");
            bool actionable=review!=null && !prefs.Archived(review.Thread) && (state=="待验证" || state=="已完成");
            Show("VerifyAi",actionable);
            button.Content=state=="已完成"?"撤销验证":"验证完成";
            button.Tag=actionable?review:null;
            button.IsEnabled=actionable && (workspace==null || !workspace.Checking);
            button.ToolTip=state=="已完成"?"恢复为待验证，保留 Jira 工作流状态":"关闭本会话终端，确认提交已推送后移除工作区。保留分支和 Jira 工作流状态。";
            Show("AiState",state!="—");
            Label("AiState").Text="AI "+state;
        }
        void VerifyIssue()
        {
            if(client==null || selected==null)return;
            string key=IssueId(selected.Key);
            var expected=Btn("VerifyAi").Tag as IssueReview;
            RefreshProgress();
            var review=ReviewFor(key,SelectedThread());
            if(expected!=review || review==null || review.Status!="completed" || ChatView.Handling(review.Thread) ||
                latest.Any(e=>e.Id==review.Thread && (e.Turn!=review.Turn || e.Request!=null || e.Status!="completed")))
                throw new InvalidOperationException("AI 任务已变化，请在本轮结束后验证。");
            SetVerified(key,review,!review.Verified);
        }
        void SetVerified(string key,IssueReview review,bool value)
        {
            var matching=book.All.Where(w=>w.Match==key && review.Matches(w.ThreadId,w.TurnId) && !w.Removed).ToArray();
            if(matching.Any(w=>w.Checking || IsRunning(w)))throw new InvalidOperationException("工作区仍有任务在运行。");
            bool before=review.Verified;
            review.Verified=value;
            AggregateReviews();
            try{prefs.Save(prefsFile);}catch{review.Verified=before;AggregateReviews();throw;}
            foreach(var w in matching)w.Accepted=value;
            if(matching.Length>0)book.Save();
            if(value)
            {
                foreach(var view in chats.Values.Distinct().Where(v=>v.ThreadId==review.Thread && !matching.Any(w=>w.Contains(v.Folder))))view.CloseTerminals();
                foreach(var w in matching)StartRelease(w);
            }
            Rebuild();UpdateActions();
            if(shell!=null)shell.RefreshCards();
        }
    }
}
