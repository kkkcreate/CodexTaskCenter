using System;
using System.IO;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        bool DeliveryStopping(){return closed || ExitingForRecovery || Root.Dispatcher.HasShutdownStarted;}

        void SaveDeliveryStep(Workspace w,IssueReview review,string title,string target,string kind,DeliveryGit git=null,DeliveryGit.CommitIntent commit=null)
        {
            if(DeliveryStopping())throw new OperationCanceledException("正在退出，已暂停交付。");
            var item=DeliveryCheckpoint(review,w,kind,title,target);
            if(git!=null)
            {
                item.RemoteKey=git.RemoteKey;
                item.Head=git.Head;
                item.DeliveryHead=git.DeliveryHead;
            }
            if(commit!=null)
            {
                item.Head=commit.Parent;
                item.Tree=commit.Tree;
                item.Subject=commit.Subject;
            }
            SaveRecovery(item);
        }

        void CheckRecoveryOwner(WorkflowCheckpoint item,Workspace w,IssueReview review)
        {
            CheckOwner(w,review,false);
            if(item!=FindRecovery(item.Id) || !RecoveryCurrent(item) || w!=RecoveryWorkspace(review) || w.Tag!=item.WorkspaceTag ||
                w.Branch!=item.Branch || !String.Equals(item.Folder,w.Folder,StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(item.Repository,w.Repository,StringComparison.OrdinalIgnoreCase))
                throw new IOException("保存的工作区、会话或工单已变化，未继续交付。");
        }

        // 只有父提交、实际代码树和提交标题全部匹配，才接纳退出前已经完成的客户端提交。
        static bool MatchingCommit(Workspace w,WorkflowCheckpoint item,DeliverySnapshot currentVersion)
        {
            if(currentVersion==null || currentVersion.Changes.Length!=0 || String.IsNullOrEmpty(item.Tree) || item.Head==currentVersion.Head)return false;
            string[] row=Worktrees.Git(w.Folder,"log","-1","--format=%P%x00%T%x00%s",currentVersion.Head).Split('\0');
            return row.Length==3 && row[0]==item.Head && row[1]==item.Tree && row[2]==item.Subject;
        }

        enum RecoveryResult { Review,Local,Committed,NotPublished,Published }
        async Task<RecoveryResult> ReconcileDelivery(WorkflowCheckpoint item,Workspace w,IssueReview review,DeliveryOptions rule)
        {
            CheckRecoveryOwner(item,w,review);
            var expected=w.LocalSnapshot;
            var result=await CompareLocal(w,expected);
            CheckRecoveryOwner(item,w,review);
            bool committed=item.Kind=="commit" && result.Problem==null && await Task.Run(()=>MatchingCommit(w,item,result.Current));
            CheckRecoveryOwner(item,w,review);
            if(w.LocalSnapshot!=expected || !committed && (!result.Unchanged || !String.IsNullOrEmpty(item.Head) && item.Head!=result.Current.Head))
            {
                RequireLocalCheck(w,review,result,item.Target,null,"退出后工作区版本有变化，继续交付前请先验证最新代码。");
                return RecoveryResult.Local;
            }
            if(item.Kind=="push")
            {
                if(result.Current.Changes.Length!=0)throw new IOException("工作区仍有未提交改动，请重新核对本地版本。");
                bool published=await Task.Run(()=>DeliveryGit.ContainsPublication(w,rule,item));
                result=await CompareLocal(w,expected);
                CheckRecoveryOwner(item,w,review);
                if(!result.Unchanged || w.LocalSnapshot!=expected)
                {
                    RequireLocalCheck(w,review,result,item.Target,null,"核对远程分支期间工作区发生变化，请重新验证。");
                    return RecoveryResult.Local;
                }
                if(published)
                {
                    review.DeliveryHead=item.DeliveryHead;review.DeliveryTarget=item.Target;
                    review.DeliveryError=review.DeliveryFailureStage=review.DeploymentError=null;
                    review.CleanOnFinish=rule.Clean;review.ProgressAt=Store.Now;
                    review.DeliveryReport="已核对远程 "+item.Target+" 包含本次提交 "+item.DeliveryHead+"，未重复推送。";
                    w.ReviewedTurn=review.Turn;w.LocalCheckTarget=item.Target;
                    SetVerified(w.Match,review,true,false);
                    ForgetRecovery(item.Id);
                    return RecoveryResult.Published;
                }
            }
            else
            {
                await Task.Run(()=>DeliveryGit.RecoveryTarget(w,rule,item));
                CheckRecoveryOwner(item,w,review);
                if(item.Kind=="review")return RecoveryResult.Review;
            }
            if(committed)
            {
                w.LocalSnapshot=result.Current;
                book.Save();
            }
            // 核对提交或推送只确认事实。后续交付必须由用户另行选择，不能在核对时补发写请求。
            var next=DeliveryCheckpoint(review,w,"review",item.Title,item.Target);
            next.Restored=true;next.RemoteKey=item.RemoteKey;
            SaveRecovery(next);
            return committed?RecoveryResult.Committed:RecoveryResult.NotPublished;
        }

        async Task ResumeRecovery(WorkflowCheckpoint item)
        {
            if(item==null || DeliveryStopping() || !resuming.Add(item.Id))return;
            try
            {
                if(item!=FindRecovery(item.Id) || !RecoveryCurrent(item))throw new IOException("这项进度已更新，请刷新工作流。");
                if(ConversationRecovery(item)){await ResumeConversation(item);return;}
                var review=ReviewFor(item.Issue,item.Thread);
                var view=await OpenReviewConversation(review);
                if(DeliveryStopping() || item!=FindRecovery(item.Id) || !RecoveryCurrent(item) || review!=ReviewFor(item.Issue,item.Thread))
                    throw new IOException("原工单或会话状态已更新，请重新核对。");
                if(item.Kind=="jenkins")
                {
                    var d=review.Deployment;
                    if(!watching.Contains(d))WatchBuild(review);
                    if(d.Number>0)await ShowBuildLog(review);
                    return;
                }
                if(item.Kind=="deploy"){ForgetRecovery(item.Id);return;}
                var w=RecoveryWorkspace(review);
                if(w==null || w.Checking || !w.Contains(view.Folder))throw new IOException("原工作区不可用或正在处理其他操作。");
                if(item.Kind=="local"){UpdateActions();ShowLocalCheck(w,review);return;}
                var rule=DeliveryRule(w.Scope,DeliveryProject(w.Scope,w.Key));
                RecoveryResult status;
                w.Checking=true;
                try
                {
                    UpdateActions();
                    status=await ReconcileDelivery(item,w,review,rule);
                }
                finally
                {
                    w.Checking=false;
                    if(!closed){Rebuild();UpdateActions();RefreshRecoveryView();}
                }
                if(DeliveryStopping())return;
                if(status==RecoveryResult.Local){ShowLocalCheck(w,review);return;}
                if(status==RecoveryResult.Review)
                {
                    if(current!=view || !InlinePrompt.Ask("继续 "+w.Key+" 的审查？",
                        "工作区和上次验证的版本一致。将回到原对话重新审查，代码变化时会暂停并等待本地验证。\n\n目标分支　"+item.Target,
                        null,"继续审查","稍后"))return;
                    CheckRecoveryOwner(item,w,review);
                    if(current!=view || w.Checking)return;
                    BeginDelivery(review,view,null,item.Target,false,null,item);
                    return;
                }
                string text=status==RecoveryResult.Published?"目标分支 "+item.Target+" 已包含提交 "+item.DeliveryHead.Substring(0,9)+"，无需重复推送。可在工单中选择部署。":
                    status==RecoveryResult.Committed?"本地提交已完成，未重复提交。请从工作流继续审查后再推送。":
                    item.Kind=="push"?"目标分支尚未包含本次提交，没有重新推送。请从工作流继续审查。":"尚未创建本地提交。请从工作流继续审查。";
                InlinePrompt.Inform(status==RecoveryResult.Published?"已确认远程包含本次提交":"已核对交付进度",text);
            }
            finally{resuming.Remove(item.Id);}
        }
    }
}
