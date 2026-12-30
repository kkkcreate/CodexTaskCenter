using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        Workspace LocalCheckWork(IssueReview review)
        {
            return review==null?null:book.All.FirstOrDefault(w=>!w.Removed && w.NeedsLocalCheck &&
                w.Match==review.Issue && review.Matches(w.ThreadId,w.TurnId));
        }

        // 比对和文件摘要都在后台计算。读取失败时不能把空结果解释为“没有修改”。
        sealed class LocalComparison
        {
            internal DeliverySnapshot Current;
            internal string[] Files;
            internal string Problem;
            internal bool Unchanged;
        }
        static Task<LocalComparison> CompareLocal(Workspace w,DeliverySnapshot expected)
        {
            return Task.Run(()=>{
                var result=new LocalComparison();
                try
                {
                    result.Current=DeliverySnapshot.Capture(w);
                    result.Files=result.Current.ChangedFiles(w,expected);
                    result.Current.EnsureDeliverable();
                    result.Unchanged=result.Current.Same(expected);
                }
                catch(Exception ex){result.Problem=TaskNotice.Clean(ErrorReason(ex));}
                return result;
            });
        }
        static string PlannedTarget(Workspace w,DeliveryOptions rule)
        {
            if(String.IsNullOrEmpty(w.RemoteName))return null;
            if(rule.Target==1)return w.RemoteName+"/"+w.Branch;
            return w.RemoteRef!=null && w.RemoteRef.StartsWith("refs/heads/",StringComparison.Ordinal)?
                w.RemoteName+"/"+w.RemoteRef.Substring(11):null;
        }
        bool LocalReviewCurrent(Workspace w,IssueReview review)
        {
            return !w.Removed && book.All.Contains(w) && w.Match==review.Issue && review.Matches(w.ThreadId,w.TurnId) &&
                review==ReviewFor(w.Match,w.ThreadId);
        }
        async Task<bool> RefreshLocalCheckFiles(Workspace w,IssueReview review)
        {
            if(w==null || review==null || closed || w.Checking || IsRunning(w) || !w.NeedsLocalCheck || !LocalReviewCurrent(w,review))return false;
            var expected=w.LocalSnapshot;
            var comparison=await CompareLocal(w,expected);
            if(closed || w.Checking || IsRunning(w) || w.LocalSnapshot!=expected || !w.NeedsLocalCheck || !LocalReviewCurrent(w,review))return false;
            bool sameTurn=w.LocalCheckTurn==review.Turn;
            RequireLocalCheck(w,review,comparison,w.LocalCheckTarget,sameTurn?w.LocalCheckJob:null,sameTurn?w.LocalCheckReport:null);
            return comparison.Problem==null;
        }
        void RequireLocalCheck(Workspace w,IssueReview review,LocalComparison comparison,string target,DeploymentRecord job,string report)
        {
            if(!LocalReviewCurrent(w,review))throw new IOException("工作区或会话已变化，已暂停交付。");
            w.NeedsLocalCheck=true;
            w.Accepted=w.AwaitDeployment=w.AwaitOnline=false;
            w.LocalCheckFiles=comparison.Files??w.LocalCheckFiles??new string[0];
            w.LocalCheckTarget=target??w.LocalCheckTarget??review.DeliveryTarget;
            // 只保存原任务标识和失败编号，不重复保存队列说明或构建环境地址。
            w.LocalCheckJob=job==null?null:new DeploymentRecord{Server=job.Server,Site=job.Site,Job=job.Job,Number=job.Number};
            w.LocalCheckTurn=review.Turn;
            var explanation=comparison.Problem==null?report:"无法核对最新版本。"+comparison.Problem;
            if(String.IsNullOrWhiteSpace(explanation))explanation="工作区版本与上次验证不一致，请在本地验证最新改动。";
            explanation=TaskNotice.Clean(explanation);
            w.LocalCheckReport=explanation.Length>2000?explanation.Substring(0,2000)+"…":explanation;
            review.DeliveryError=review.DeliveryFailureStage=review.DeploymentError=null;
            review.ProgressAt=Store.Now;
            // 先落盘失效标记。即使偏好设置稍后保存失败，下次启动也不会按原记录继续推送。
            book.Save();
            if(review.Verified)SetVerified(w.Match,review,false,false);
            else prefs.Save(prefsFile);
        }

        #if TEST
        Action beforeLocalRecheck;
#endif
        async Task<bool> VerifyDeliveryVersion(Workspace w,IssueReview review,ChatView view,string target,
            DeploymentRecord job,bool manual,string report)
        {
            var before=w.LocalSnapshot;
            var result=await CompareLocal(w,before);
            CheckOwner(w,review,false);
            if(!review.Pending || before!=w.LocalSnapshot || manual && current!=view)
                throw new IOException("验证时会话或交付状态发生变化，已暂停交付。");

            // 仅第一次从工单主动验证可建立初始版本。重试和自动续跑都必须有可追溯的验证记录。
            bool initial=manual && !w.NeedsLocalCheck && before==null && String.IsNullOrEmpty(review.DeliveryError);
            if(result.Problem!=null || !initial && !result.Unchanged && !w.NeedsLocalCheck)
            {
                RequireLocalCheck(w,review,result,target,job,report);
                return false;
            }
            if(w.NeedsLocalCheck)
            {
                if(!manual)return false;
                w.LocalCheckFiles=result.Files;
                w.LocalCheckTarget=target;
                if(String.IsNullOrWhiteSpace(target))throw new IOException("尚未核对目标分支，不能继续交付。");
#if TEST
                if(beforeLocalRecheck!=null)beforeLocalRecheck();
#endif
                var confirmed=await CompareLocal(w,result.Current);
                CheckOwner(w,review,false);
                if(current!=view || !review.Pending || !w.NeedsLocalCheck || w.LocalSnapshot!=before)
                    throw new IOException("确认期间会话或工作区已变化，请重新核对。");
                if(job!=null)CheckDeploymentTarget(review,job);
                if(!confirmed.Unchanged)
                {
                    RequireLocalCheck(w,review,confirmed,target,job,"确认期间代码再次变化，请重新验证最新版本。");
                    return false;
                }
            }
            // 用户点击验证通过即确认，仍须保证核对期间代码未变。提交和推送前还会重新检查。
            w.LocalSnapshot=result.Current;
            w.LocalCheckTarget=target;
            w.NeedsLocalCheck=false;
            w.LocalCheckJob=null;w.LocalCheckTurn=null;w.LocalCheckReport=null;w.LocalCheckFiles=null;
            try{book.Save();}
            catch
            {
                w.LocalSnapshot=before;w.NeedsLocalCheck=true;w.LocalCheckFiles=result.Files;
                w.LocalCheckJob=job;w.LocalCheckTurn=review.Turn;
                throw;
            }
            if(manual)localFeedback.Remove(review);
            return true;
        }

        // 部署前再读一次本地版本，覆盖直接部署、失败重试和修复后自动部署三个入口。
        async Task<bool> DeploymentVersionCurrent(IssueReview review)
        {
            var matching=book.All.Where(item=>item.Match==review.Issue && item.ThreadId==review.Thread).ToArray();
            var w=matching.SingleOrDefault(item=>!item.Removed && item.TurnId==review.Turn);
            if(w==null)
            {
                if(matching.Any(item=>item.NeedsLocalCheck || item.LocalSnapshot!=null))
                    throw new IOException("原工作区已移除或轮次发生变化，无法确认最新代码，已暂停部署。");
                return true;
            }
            if(w.Checking || IsRunning(w))throw new IOException("工作区正在使用，请稍后再部署。");
            var expected=w.LocalSnapshot??DeliverySnapshot.Clean(review.DeliveryHead);
            var result=await CompareLocal(w,expected);
            if(!CurrentReview(review) || !LocalReviewCurrent(w,review) || w.Checking || IsRunning(w))return false;
            if(!w.NeedsLocalCheck && result.Unchanged && expected.Changes.Length==0 &&
                (w.LocalSnapshot==null || w.LocalSnapshot==expected && w.LocalCheckTarget==review.DeliveryTarget))return true;
            RequireLocalCheck(w,review,result,review.DeliveryTarget,null,"推送后工作区版本发生变化，部署已暂停。请先验证并交付最新代码。");
            if(!closed)ShowLocalCheck(w,review);
            return false;
        }
    }
}
