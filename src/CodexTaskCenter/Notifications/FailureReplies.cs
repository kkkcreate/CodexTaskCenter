using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        // 关闭通知只改变弹窗队列。继续处理和打开原对话仍使用绑定到原轮次的对象。
        readonly List<TaskNotice> failureReplies=new List<TaskNotice>();
        internal event Action FailureRepliesChanged;
        bool updatingFailureReplies;

        void QueueFailureUpdate()
        {
            if(closed || updatingFailureReplies)return;
            updatingFailureReplies=true;
            Root.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                updatingFailureReplies=false;
                if(closed)return;
                if(FlowVisible)RefreshFlowRows();
                if(FailureRepliesChanged!=null)FailureRepliesChanged();
            }));
        }
        static bool FollowableError(TaskNotice note)
        {
            return note!=null && note.AllowsReply && (note.Kind=="delivery" || note.Kind=="build" ||
                note.Kind=="jenkins" || note.Kind=="create" || note.Kind=="remove" || note.Kind=="cleanup");
        }
        static string StoredFailure(IssueReview review,string kind)
        {
            if(review==null)return null;
            return kind=="delivery"?review.DeliveryError:kind=="jenkins"?review.DeploymentError:
                kind=="build" && review.Deployment!=null?review.Deployment.Result:null;
        }
        void RememberFailure(TaskNotice note,bool restored=false)
        {
            if(!FollowableError(note))return;
            // 清理已失效的引用，避免关闭过的会话和工作区被旧草稿长期持有。
            failureReplies.RemoveAll(x=>x!=note && !x.Sending && !failures.Contains(x) &&
                !FailureMatches(x,NoticeReview(x)));
            var old=failureReplies.FirstOrDefault(x=>x.Same(note));
            if(old==note)return;
            if(old!=null)
            {
                if(!old.Sent && !old.Retired && old.Build==note.Build && old.Work==note.Work)
                {
                    note.Draft=old.Draft;note.IncludeReason=old.IncludeReason;
                    note.ContinueAfterFix=old.ContinueAfterFix;
                }
                failureReplies.Remove(old);
            }
            note.ReplyId=String.IsNullOrEmpty(note.Thread)?"failure:"+Guid.NewGuid().ToString("N"):note.Thread;
            note.OriginalError=StoredFailure(NoticeReview(note),note.Kind);
            failureReplies.Insert(0,note);
            if(!restored)QueueFailureUpdate();
        }
        void RetireFailure(TaskNotice notice)
        {
            if(!FollowableError(notice))return;
            foreach(var item in failureReplies.Where(n=>!n.Retired && !n.Sent && n.Same(notice)).ToArray())
            {
                item.Retired=true;item.Retry=null;
                item.RefreshReply();
                QueueFailureUpdate();
            }
        }
        bool FailureMatches(TaskNotice note,IssueReview review)
        {
            if(note.Origin!=null)return chats.Values.Contains(note.Origin) && note.Origin.ThreadId==note.Thread;
            if(note.Work!=null)return !note.Work.Removed && book.All.Contains(note.Work) &&
                note.Work.ThreadId==note.Thread && note.Work.TurnId==note.Turn;
            if(review==null || !review.Matches(note.Thread,note.Turn) || review.Issue!=note.Issue ||
                review.Transferred || DevelopmentComplete(review.Issue) || note.OriginalError!=StoredFailure(review,note.Kind))return false;
            if(note.Kind=="delivery")return review.Pending && LocalCheckWork(review)==null;
            return review.AwaitDeployment && note.Build==review.Deployment &&
                (note.Kind=="jenkins" || note.Build!=null && !note.Build.Pending && String.IsNullOrWhiteSpace(review.DeploymentError));
        }
        bool FailureAvailable(TaskNotice note)
        {
            if(closed || note==null || note.Sent || note.Retired)return false;
            var review=NoticeReview(note);
            return failureReplies.Contains(note) && FailureMatches(note,review) && ReplyCurrent(note,review);
        }
        bool ReplyAttached(TaskNotice note)
        {
            return !closed && (failures.Contains(note) || FailureAvailable(note));
        }
        // 历史记录只从原轮次的交付和部署字段重建，不推测丢失的构建配置或分支。
        TaskNotice SavedFailure(IssueReview review)
        {
            if(review==null || String.IsNullOrEmpty(review.Thread) || String.IsNullOrEmpty(review.Turn) ||
                String.IsNullOrEmpty(review.Issue) || !review.Issue.Contains("|") || review.Transferred ||
                prefs.HistoryOnly(review.Thread,review.Turn) || DevelopmentComplete(review.Issue))return null;
            var work=RecoveryWorkspace(review);
            if(work!=null && (work.Checking || work.NeedsLocalCheck))return null;
            var build=review.Deployment;
            string key=TicketOf(review);
            TaskNotice note;
            if(review.Pending && !String.IsNullOrWhiteSpace(review.DeliveryError))
            {
                string stage=review.DeliveryFailureStage??"交付失败";
                note=new TaskNotice{Kind="delivery",Scope=ScopeOf(review),Target=work==null?null:work.Tag,
                    Title=key+" · "+stage,Reason=TaskNotice.Clean(review.DeliveryError),
                    RetryLabel=stage.Contains("审查")?"重新审查":stage.Contains("推送")?"重试推送":"重新交付",
                    ContinueAfterFix=!stage.Contains("停止")}.ForReview(review);
                if(String.IsNullOrWhiteSpace(note.DeliveryTarget) && work!=null)note.DeliveryTarget=work.LocalCheckTarget;
                if(stage.Contains("审查"))
                {
                    var prior=work==null?null:work.LastReview;
                    if(prior!=null && prior.Turn==review.Turn && prior.Thread==review.Thread && prior.Matches(work,note.DeliveryTarget) &&
                        prior.Items!=null && prior.Items.All(i=>i!=null && !String.IsNullOrEmpty(i.title) && note.Reason.Contains(i.title)))
                        note.Findings=prior.Items;
                    else note.Findings=ReviewFinding.Numbered(note.Reason);
                }
            }
            else if(review.AwaitDeployment && !String.IsNullOrWhiteSpace(review.DeploymentError))
            {
                note=new TaskNotice{Kind="jenkins",Title=key+" · "+(build!=null && build.Pending?"同步构建暂停":"提交部署失败"),
                    Reason=TaskNotice.Clean(review.DeploymentError)}.ForReview(review);
                if(build!=null && build.Pending)
                {
                    note.RetryLabel="继续同步";
                    note.Retry=()=>{if(review.Deployment==build && build.Pending && CurrentReview(review,true))WatchBuild(review);};
                }
            }
            else if(review.AwaitDeployment && build!=null && !String.IsNullOrEmpty(build.Result) && build.Result!="SUCCESS")
            {
                note=new TaskNotice{Kind="build",Title=key+" · "+(build.Result=="ABORTED"?"构建取消":"构建失败"),
                    Reason=TaskNotice.Clean(build.Job+"  #"+build.Number+" · "+build.Result+"，任务保留在待部署。"),
                    ContinueAfterFix=build.Result!="ABORTED",RetryLabel=build.Number>0?"查看日志":"打开 Jenkins"}.ForReview(review);
            }
            else return null;
            return note;
        }
        internal TaskNotice CurrentFailureFor(string thread)
        {
            if(closed)return null;
            if(String.IsNullOrEmpty(thread))
                return current==null?null:failureReplies.FirstOrDefault(n=>String.IsNullOrEmpty(n.Thread) &&
                    (n.Origin==current || n.Work!=null && n.Work==workspace) && FailureAvailable(n));
            IssueReview review;
            prefs.ThreadReviews.TryGetValue(thread,out review);
            foreach(var note in failureReplies.Where(x=>x.Thread==thread && FailureMatches(x,review)))
            {
                if(note.Sent || note.Retired)return null;
                if(ReplyCurrent(note,review))return note;
            }
            var restored=SavedFailure(review);
            if(restored==null || !ReplyCurrent(restored,review))return null;
            RememberFailure(restored,true);
            return restored;
        }
    }
}
