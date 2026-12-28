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
        internal string Draft,ReplyHint;
        internal bool IncludeReason=true,Sending,Sent;
        internal bool AllowsReply {get{return !String.IsNullOrEmpty(Thread) && !String.IsNullOrEmpty(Turn) &&
            (Kind=="build" || Kind=="jenkins" || Kind=="delivery");}}
        public string RetryLabel="重试";
        public bool IsResult {get{return Kind=="success" || Kind=="info";}}
        public bool Same(TaskNotice other)
        {
            return Kind==other.Kind && Scope==other.Scope && Target==other.Target &&
                Query==other.Query && Start==other.Start && Size==other.Size && Thread==other.Thread && Turn==other.Turn;
        }
        internal static TaskNotice Page(JiraClient api,IssueFilter filter,int start,int size)
        {
            return new TaskNotice{Kind="query",Scope=api.Scope,Query=filter.Jql,Filter=filter.Name,
                Title="Jira 查询失败 · "+filter.Name+" · 第 "+(start/Math.Max(1,size)+1)+" 页",Start=start,Size=size};
        }
        internal static TaskNotice Removal(Workspace w)
        {
            return new TaskNotice{Kind="remove",Scope=w.Scope,Target=w.Tag,Title=w.Key+" · 移除工作区失败",Thread=w.ThreadId,Turn=w.TurnId};
        }
        internal static string Clean(string value)
        {
            string message=Regex.Replace(value??"", @"(?i)(https?://)[^/\s@]+@", "$1");
            message=Regex.Replace(message,@"(?im)(authorization\s*[:=]|(?:password|token|secret|api_key)\s*=)[^\r\n]*","$1 ***");
            return message.Trim();
        }
    }

}
