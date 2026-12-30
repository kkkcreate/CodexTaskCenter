using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace TaskCenter
{
    // 弹窗、工作流和原会话共用同一份跟进状态。重试目标和补充草稿只保留在内存中。
    sealed class TaskNotice
    {
        public string Kind,Scope,Target,Title,Reason,Thread,Turn,Query,Filter;
        public int Start,Size;
        public Action Retry;
        public bool Retired;
        internal string Receipt;
        // 仅保存通知指纹，不把日志、补充内容或工作区路径另存进设置。
        // Jira 完成和线上验证共用主工作区的提醒。附属工作树单独按目录跟踪。
        internal bool MainRemoval {get{return (Kind=="remove" || Kind=="cleanup") && Work!=null && Target==Work.Tag;}}
        internal string ReceiptKey(bool jiraTitle=false)
        {
            var build=Build==null?"":Build.Server+"|"+Build.Job+"|"+Build.Queue+"|"+Build.Number+"|"+Build.SubmittedAt;
            string kind=Kind,title=Title,reason=Reason;
            if(MainRemoval)
            {
                kind=jiraTitle?"cleanup":"remove";
                title=Work.Key+(jiraTitle?" · Jira 已完成，工作区已保留":" · 移除工作区失败");
                reason=Regex.Replace(reason??""," 请确认后再清理。$","")+(jiraTitle?" 请确认后再清理。":"");
            }
            string value=String.Join("\0",kind,Scope,Target,Issue,Thread,Turn,title,reason,build);
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value)));
        }
        internal string Draft,ReplyHint,Issue;
        // 只在通知队列内保留每条的阅读位置和输入选区，不能把这些界面状态写进业务记录。
        internal bool Zoomed,DetailsOpen,ReviewEditing;
        internal int ReadAt,InputStart,InputLength;
        internal double ReadTop,InputTop;
        internal object ConversationKey
        {
            get{return !String.IsNullOrEmpty(Thread)?(object)Thread:(object)Origin??Work;}
        }
        internal string OriginalError,ReplyId;
        internal event Action ReplyChanged;
        internal void RefreshReply(){if(ReplyChanged!=null)ReplyChanged();}
        internal string Repository,Branch,DeliveryTarget;
        internal Workspace Work;
        internal ChatView Origin;
        internal DeploymentRecord Build;
        // 续跑中再次交付失败时，保留用户最初选择的 Jenkins 任务。
        internal DeploymentRecord ResumeJob;
        internal bool ContinueAfterFix=true;
        internal string NextAction
        {
            get
            {
                if(String.IsNullOrEmpty(Thread) || String.IsNullOrEmpty(Turn))return null;
                if(Kind=="remove" && Work!=null)return "移除工作区";
                if(Kind=="cleanup" && Work!=null)return "清理工作区";
                if(String.IsNullOrEmpty(Issue))return null;
                if(Kind=="jenkins" && (Retry!=null || Build!=null && Build.Pending))return "同步构建";
                if(Kind=="jenkins" && ResumeJob==null && Build==null)return null;
                if(Kind=="jenkins" || Kind=="build" || ResumeJob!=null)return "部署";
                return Kind=="delivery"?"交付":null;
            }
        }
        internal bool IncludeReason=true,Sending,Sent;
        internal ReviewFinding[] Findings;
        internal bool HasFindings {get{return Findings!=null && Findings.Length>0;}}
        internal readonly HashSet<int> SelectedFindings=new HashSet<int>();
        internal string ReplyCaption {get{return HasFindings && SelectedFindings.Count>0 && String.IsNullOrWhiteSpace(Draft)?
            "处理 "+SelectedFindings.Count+" 项":"发送";}}
        // 每条通知保留操作发起时的归属，切换工单和聊天分支都不会改变发送目标。
        internal bool CanOpen {get{return Work!=null || Origin!=null || !String.IsNullOrEmpty(Thread) &&
            (Issue!=null || Kind=="build" || Kind=="jenkins" || Kind=="delivery");}}
        internal bool LocalCheck {get{return Kind=="local-check";}}
        internal bool AllowsReply {get{return CanOpen && !IsResult && !LocalCheck;}}
        internal TaskNotice ForReview(IssueReview review)
        {
            if(review!=null){Issue=review.Issue;Thread=review.Thread;Turn=review.Turn;Build=review.Deployment;DeliveryTarget=review.DeliveryTarget;}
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
            return (Kind==other.Kind || MainRemoval && other.MainRemoval && Issue==other.Issue) && Scope==other.Scope && Target==other.Target && Origin==other.Origin &&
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
