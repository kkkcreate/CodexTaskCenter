using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;

namespace TaskCenter
{
    // 按站点、账号和工单保留最近一次终态。验证只对应当次会话及轮次，与是否已读无关。
    sealed class IssueReview
    {
        public string Thread,Turn,Status;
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
            return prefs.IssueReviews.TryGetValue(id,out review) && review!=null?review.Label():"—";
        }
        string JiraConversationLabel(Entry entry)
        {
            if(entry.Request!=null || entry.Status!="completed")return entry.Label(Store.Now);
            var link=LinkedIssue(entry);
            IssueReview review;
            if(link!=null && prefs.IssueReviews.TryGetValue(link.Scope+"|"+link.Key,out review) && review.Matches(entry.Id,entry.Turn))
                return review.Label()+(entry.Unread?" · 未查看":"");
            return "历史会话";
        }
        void RefreshProgress()
        {
            liveIssues.Clear();
            bool changed=false;
            var groups=latest.Select(e=>new{Entry=e,Link=LinkedIssue(e)})
                .Where(x=>x.Link!=null && !String.IsNullOrEmpty(x.Link.Scope) && JiraClient.ValidKey(x.Link.Key))
                .GroupBy(x=>x.Link.Scope+"|"+x.Link.Key,x=>x.Entry);
            foreach(var group in groups)
            {
                if(group.Any(e=>e.Request!=null))liveIssues[group.Key]="待回复";
                else if(group.Any(e=>e.Status=="inProgress"))liveIssues[group.Key]="处理中";
                var last=group.Where(e=>e.Request==null && (e.Status=="completed" || e.Status=="failed" || e.Status=="interrupted"))
                    .OrderByDescending(e=>e.Start).ThenByDescending(e=>e.End).FirstOrDefault();
                if(last==null)continue;
                IssueReview previous;
                prefs.IssueReviews.TryGetValue(group.Key,out previous);
                if(previous!=null && (previous.Started>last.Start || previous.Matches(last.Id,last.Turn) && previous.Status==last.Status))continue;
                prefs.IssueReviews[group.Key]=new IssueReview{Thread=last.Id,Turn=last.Turn,Status=last.Status,Started=last.Start,
                    Verified=last.Status=="completed" && book.All.Any(w=>w.Accepted && w.ThreadId==last.Id && w.TurnId==last.Turn && w.Scope+"|"+w.Key==group.Key)};
                changed=true;
            }
            // 兼容旧版本的工作区登记，包括自动清理后仍待验证的任务。
            foreach(var work in book.All.AsEnumerable().Reverse())
            {
                if(work.Scope=="local" || String.IsNullOrEmpty(work.TurnId) || work.LastState!="待验收")continue;
                string key=work.Scope+"|"+work.Key;
                if(prefs.IssueReviews.ContainsKey(key))continue;
                prefs.IssueReviews[key]=new IssueReview{Thread=work.ThreadId,Turn=work.TurnId,Status="completed",Verified=work.Accepted};
                changed=true;
            }
            if(changed)try{prefs.Save(prefsFile);}catch(Exception ex){Fail(ex);}
            foreach(var pair in progressRows)pair.Value.Set(ProgressLabel(pair.Key));
        }
        void ShowReview(bool ready)
        {
            string id=ready && client!=null?IssueId(selected.Key):null;
            string state=id==null?"—":ProgressLabel(id);
            var button=Btn("VerifyAi");
            bool actionable=state=="待验证" || state=="已完成";
            Show("VerifyAi",actionable);
            button.Content=state=="已完成"?"撤销验证":"验证完成";
            button.Tag=actionable?prefs.IssueReviews[id]:null;
            button.ToolTip=state=="已完成"?"恢复为待验证，保留 Jira 工作流状态":"将本轮 AI 处理标记为已完成，保留 Jira 工作流状态";
            Show("AiState",state!="—");
            Label("AiState").Text="AI "+state;
        }
        void VerifyIssue()
        {
            if(client==null || selected==null)return;
            string key=IssueId(selected.Key);
            var expected=Btn("VerifyAi").Tag as IssueReview;
            RefreshProgress();
            IssueReview review;
            if(liveIssues.ContainsKey(key) || !prefs.IssueReviews.TryGetValue(key,out review) || expected!=review || review==null || review.Status!="completed" || ChatView.Handling(review.Thread))
                throw new InvalidOperationException("AI 任务已变化，请在本轮结束后验证。");
            SetVerified(key,review,!review.Verified);
            Rebuild();UpdateActions();
        }
        void SetVerified(string key,IssueReview review,bool value)
        {
            var matching=book.All.Where(w=>w.Match==key && review.Matches(w.ThreadId,w.TurnId)).ToArray();
            bool before=review.Verified;
            review.Verified=value;
            try{prefs.Save(prefsFile);}catch{review.Verified=before;throw;}
            if(value)
            {
                foreach(var w in book.All.Where(w=>w.Match==key))ChatView.CloseWorkspaceTerminals(w);
                foreach(var view in chats.Values.Distinct().Where(v=>v.ThreadId==review.Thread))view.CloseTerminals();
            }
            if(matching.Length>0)
            {
                foreach(var w in matching)w.Accepted=value;
                book.Save();
            }
        }
    }
}
