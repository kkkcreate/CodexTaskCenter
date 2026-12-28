using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        readonly Dictionary<string,long> nextBuildLookup=new Dictionary<string,long>();
        readonly HashSet<IssueReview> findingBuild=new HashSet<IssueReview>();
        static string BuildTime(long ms)
        {
            var span=TimeSpan.FromMilliseconds(Math.Min(Math.Max(0,ms),31536000000L));
            return ((int)span.TotalMinutes).ToString("00")+":"+span.Seconds.ToString("00");
        }
        internal static string BuildDetail(DeploymentRecord d)
        {
            if(d==null)return "";
            if(d.Locating)return "已发出请求，正在核对 Jenkins 队列及提交。";
            if(d.Number<=0)return "队列 #"+d.Queue+(String.IsNullOrWhiteSpace(d.QueueReason)?"":" · "+d.QueueReason);
            if(!d.Pending)return d.DurationMs>0?"耗时 "+BuildTime(d.DurationMs):"";
            if(d.StartedAt<=0)return "队列 #"+d.Queue;
            return "已用 "+BuildTime(Store.Now*1000-d.StartedAt)+(d.EstimatedMs>0?" · 预计总时长 "+BuildTime(d.EstimatedMs):"");
        }
        DeploymentRecord NewBuild(IssueReview r,JenkinsServer server,JenkinsBinding b)
        {
            return new DeploymentRecord{Server=server.Id,Site=server.Site,Job=b.Job,EnvironmentUrl=ProjectAddress(ScopeOf(r),TicketOf(r).Split('-')[0])};
        }
        bool AttachBuild(IssueReview r,DeploymentRecord record,JenkinsClient.FoundBuild found)
        {
            if(found==null || !CurrentReview(r,true))return false;
            if(prefs.ThreadReviews.Values.Any(other=>other!=r && other.Deployment!=null &&
                other.Deployment.Site==record.Site && other.Deployment.Job==record.Job && other.Deployment.Queue==found.Queue))return false;
            record.Queue=found.Queue;record.Number=found.Number;record.QueueReason=found.Reason;
            r.Deployment=record;r.ProgressAt=Store.Now;r.DeploymentError=null;
            prefs.Save(prefsFile);
            return true;
        }
        // 兼容旧版发起构建后未保存队列号的工单。只核对原站点、项目任务和完整交付提交。
        async void RestoreBuild(IssueReview r,bool manual=false)
        {
            if(r==null || !r.RemoteConfirmed || !r.AwaitDeployment || r.Deployment!=null || !CurrentReview(r) ||
                starting.Contains(r) || findingBuild.Contains(r) || r.Started<=0)return;
            var b=BindingFor(r);
            var server=b==null?null:ServerFor(r,b.Server);
            if(server==null || String.IsNullOrEmpty(server.Secret))return;
            long next;
            if(!manual && nextBuildLookup.TryGetValue(r.Thread,out next) && next>Store.Now)return;
            nextBuildLookup[r.Thread]=Store.Now+60;
            findingBuild.Add(r);
            try
            {
                var api=new JenkinsClient(server,b.Job);
                var head=r.DeliveryHead;
                int previous=r.PreviousFailure(server,b.Job);
                var found=await Task.Run(()=>api.Locate(head,r.Started,previous,false));
                if(!CurrentReview(r) || r.Deployment!=null || head!=r.DeliveryHead || b!=BindingFor(r) ||
                    server!=ServerFor(r,b.Server) || starting.Contains(r))return;
                if(AttachBuild(r,NewBuild(r,server,b),found))WatchBuild(r);
                else if(manual)ReportResult("未找到能唯一匹配交付提交的构建，请先核对 Jenkins。",true,title:TicketOf(r)+" · 同步 Jenkins",review:r);
            }
            catch(Exception ex){if(manual && !closed)RecordFailure(new TaskNotice{Kind="jenkins",Title=TicketOf(r)+" · 同步 Jenkins 失败",
                RetryLabel="继续同步",Retry=()=>RestoreBuild(r,true)}.ForReview(r),ErrorReason(ex));}
            finally{findingBuild.Remove(r);if(!closed && manual)RefreshDeployment();}
        }
        void RefreshBuildTracking()
        {
            if(closed)return;
            var currentReview=Btn("DeployJob").Tag as IssueReview;
            if(currentReview!=null && Btn("DeployJob").IsVisible)RestoreBuild(currentReview);
            if(FlowVisible)foreach(var r in prefs.IssueReviews.Values.Where(x=>x.AwaitDeployment && x.Deployment==null)
                .OrderByDescending(x=>x.Started).ToArray())
            {
                if(findingBuild.Count>=3)break;
                RestoreBuild(r);
            }
        }
    }
}
