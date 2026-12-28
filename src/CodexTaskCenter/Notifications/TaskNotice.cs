using System;
using System.Text.RegularExpressions;

namespace TaskCenter
{
    // 仅在弹窗存续期间保留重试目标，不写入磁盘。
    sealed class TaskNotice
    {
        public string Kind,Scope,Target,Title,Reason,Thread,Turn,Query,Filter;
        public int Start,Size;
        public Action Retry;
        public bool Retired;
        internal string Draft,ReplyHint,Issue;
        internal string Repository,Branch;
        internal Workspace Work;
        internal ChatView Origin;
        internal DeploymentRecord Build;
        internal bool IncludeReason=true,Sending,Sent;
        // 每条通知保留操作发起时的归属，切换工单和聊天分支都不会改变发送目标。
        internal bool CanOpen {get{return Work!=null || Origin!=null || !String.IsNullOrEmpty(Thread) &&
            (Issue!=null || Kind=="build" || Kind=="jenkins" || Kind=="delivery");}}
        internal bool AllowsReply {get{return CanOpen && !IsResult;}}
        internal TaskNotice ForReview(IssueReview review)
        {
            if(review!=null){Issue=review.Issue;Thread=review.Thread;Turn=review.Turn;Build=review.Deployment;}
            return this;
        }
        internal TaskNotice ForWorkspace(Workspace w)
        {
            Work=w;Scope=w.Scope;Thread=w.ThreadId;Turn=w.TurnId;
            if(w.Scope!="local")Issue=w.Match;
            return this;
        }
        public string RetryLabel="重试";
        public bool IsResult {get{return Kind=="success" || Kind=="info";}}
        public bool Same(TaskNotice other)
        {
            return Kind==other.Kind && Scope==other.Scope && Target==other.Target && Origin==other.Origin &&
                Query==other.Query && Start==other.Start && Size==other.Size && Thread==other.Thread && Turn==other.Turn;
        }
        internal static TaskNotice Page(JiraClient api,IssueFilter filter,int start,int size)
        {
            return new TaskNotice{Kind="query",Scope=api.Scope,Query=filter.Jql,Filter=filter.Name,
                Title="Jira 查询失败 · "+filter.Name+" · 第 "+(start/Math.Max(1,size)+1)+" 页",Start=start,Size=size};
        }
        internal static TaskNotice Removal(Workspace w)
        {
            return new TaskNotice{Kind="remove",Target=w.Tag,Title=w.Key+" · 移除工作区失败",RetryLabel="重试移除"}.ForWorkspace(w);
        }
        internal static string Clean(string value)
        {
            string message=Regex.Replace(value??"", @"(?i)(https?://)[^/\s@]+@", "$1");
            message=Regex.Replace(message,@"(?im)(authorization\s*[:=]|(?:password|token|secret|api_key)\s*=)[^\r\n]*","$1 ***");
            return message.Trim();
        }
    }

}
