using System;
using System.Linq;
using System.Threading.Tasks;

namespace TaskCenter
{
    // 点击时重新核对轮次和动作，防止列表更新后把一次部署点击解释为线上验证。
    sealed class WorkflowStep
    {
        internal enum Kind { Open, Deliver, Deploy, Confirm }
        internal string Id;
        internal IssueReview Review;
        internal Kind Action;
        public string Title {get;set;}
        public bool Enabled {get;set;}
        public bool Visible {get{return !String.IsNullOrEmpty(Title);}}
        internal bool Same(WorkflowStep other)
        {
            return other!=null && Id==other.Id && Review==other.Review && Action==other.Action && Title==other.Title && Enabled==other.Enabled;
        }
    }

    sealed partial class JiraBoard
    {
        void RefreshRowSteps()
        {
            foreach(var pair in progressRows)UpdateRowStep(pair.Key,pair.Value);
        }
        void UpdateRowStep(string id,IssueProgress cell)
        {
            string label=ProgressLabel(id);
            var review=ReviewFor(id,null);
            cell.Set(label=="待部署" && Deploying(review)?"处理中":label=="待验证" && LocalCheckWork(review)!=null?"待本地验证":label);
            cell.SetStep(CurrentStep(id,label));
        }
        WorkflowStep CurrentStep(string id,string label)
        {
            var review=ReviewFor(id,null);
            var step=new WorkflowStep{Id=id,Review=review,Enabled=true,Title=""};
            if(prefs.Transferred(id)){step.Enabled=false;return step;}
            if(label=="待回复")step.Title="去回复";
            else if(label=="处理中")step.Title="查看进度";
            else if(label=="执行失败" || label=="已中断")step.Title="继续处理";
            else if(label=="—")
            {
                var t=KnownTicket(id);
                var stage=t==null?JiraStage.Open:PlannedTask.Stage(t.Status,t.Done);
                if(stage==JiraStage.Verify)step.Title="去验证";
                else if(stage!=JiraStage.Paused)step.Title="开始处理";
            }
            else if(review!=null && CanFollowReview(review) && label==review.Label())
            {
                if(review.Pending)
                {
                    var w=book.All.FirstOrDefault(x=>!x.Removed && x.Match==id && review.Matches(x.ThreadId,x.TurnId));
                    step.Action=WorkflowStep.Kind.Deliver;
                    step.Enabled=w==null || !w.Checking;
                    step.Title=!step.Enabled?"交付中…":LocalCheckWork(review)!=null?"本地验证通过":review.DeliveryError==null?"本地验证并推送":"重新交付";
                }
                else if(review.AwaitDeployment)
                {
                    bool pending=DeployingRecord(review);
                    bool polling=pending && watching.Contains(review.Deployment);
                    var binding=BindingFor(review);
                    var server=binding==null?null:ServerFor(review,binding.Server);
                    step.Action=WorkflowStep.Kind.Deploy;
                    step.Enabled=!starting.Contains(review) && !polling;
                    step.Title=starting.Contains(review)?"提交中…":polling?(review.Deployment.Locating?"核对中…":review.Deployment.Number==0?"排队中…":"构建中…"):
                        pending?"继续同步":!review.RemoteConfirmed?"核对推送":server==null || String.IsNullOrEmpty(server.Secret)?"配置 Jenkins":
                        review.Deployment==null?"一键部署":"重新部署";
                    if(!review.RemoteConfirmed && !pending)step.Action=WorkflowStep.Kind.Open;
                }
                else if(review.AwaitOnline){step.Action=WorkflowStep.Kind.Confirm;step.Title="线上验证通过";}
            }
            if(!step.Visible)step.Enabled=false;
            return step;
        }
        async void RunWorkflow(WorkflowStep step)
        {
            await RunAction(()=>ExecuteStep(step),"Workflow");
        }
        async Task ExecuteStep(WorkflowStep step,Ticket card=null)
        {
            RefreshProgress();
            IssueProgress row;
            var ticket=client==null?null:card??tickets.FirstOrDefault(t=>IssueId(t.Key)==step.Id);
            var expected=card!=null?CurrentStep(step.Id,ProgressLabel(step.Id)):progressRows.TryGetValue(step.Id,out row)?row.Step:null;
            if(ticket==null || IssueId(ticket.Key)!=step.Id || !step.Enabled || !step.Same(expected))
                throw new InvalidOperationException("工单状态已变化，请核对当前操作。");
            var review=step.Review;
            if(step.Action==WorkflowStep.Kind.Deploy){await StartDeployment(review);return;}
            if(step.Action==WorkflowStep.Kind.Confirm)
            {
                if(ChatView.Handling(review.Thread))throw new InvalidOperationException("会话仍在运行。");
                ConfirmOnline(review);return;
            }
            var entry=review==null || liveIssues.ContainsKey(step.Id)?null:latest.FirstOrDefault(x=>x.Id==review.Thread);
            var work=review==null || liveIssues.ContainsKey(step.Id)?null:book.All.FirstOrDefault(w=>!w.Removed && w.Match==step.Id && review.Matches(w.ThreadId,w.TurnId));
            await SelectTicket(ticket,entry,work);
            if(closed || step.Action!=WorkflowStep.Kind.Deliver)return;
            RefreshProgress();
            if(client==null || selected==null || IssueId(selected.Key)!=step.Id || current==null || current.ThreadId!=review.Thread ||
                !review.Pending || prefs.Archived(review.Thread) || review!=Btn("VerifyAi").Tag || review!=ReviewFor(step.Id,null))
                throw new InvalidOperationException("未能定位到对应的待验证会话，未推送代码。");
            VerifyIssue();
        }
    }
}
