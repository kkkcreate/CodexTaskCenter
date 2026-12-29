using System;
using System.Collections.Generic;
using System.Linq;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        // 某些清理和创建失败没有已完成的会话行，仍可用原工作区或会话对象定位。
        void AddWorkflowFailures(Dictionary<string,FlowRow> rows,long now)
        {
            var threads=prefs.ThreadReviews.Values.Where(r=>r!=null &&
                (!String.IsNullOrWhiteSpace(r.DeliveryError) || !String.IsNullOrWhiteSpace(r.DeploymentError) ||
                r.AwaitDeployment && r.Deployment!=null && r.Deployment.Result!=null && r.Deployment.Result!="SUCCESS"))
                .Select(r=>r.Thread).Concat(failureReplies.Select(n=>n.Thread)).Where(id=>!String.IsNullOrEmpty(id)).Distinct().ToArray();
            var notes=threads.Select(CurrentFailureFor).Where(note=>note!=null).ToList();
            notes.AddRange(failureReplies.Where(n=>String.IsNullOrEmpty(n.Thread) && FailureAvailable(n)));
            foreach(var item in notes)
            {
                var review=NoticeReview(item);
                FlowRow row;
                if(!rows.TryGetValue(item.ReplyId,out row))
                {
                    var entry=latest.FirstOrDefault(x=>x.Id==item.Thread);
                    string key=review!=null?TicketOf(review):item.Work!=null?item.Work.Key:item.Target;
                    var ticket=String.IsNullOrEmpty(item.Issue)?null:KnownTicket(item.Issue);
                    string title=ticket==null?null:ticket.Summary;
                    if(String.IsNullOrWhiteSpace(title) && item.Work!=null)title=item.Work.Summary;
                    if(String.IsNullOrWhiteSpace(title) && entry!=null)title=entry.Title;
                    string folder=item.Work==null?item.Repository:item.Work.Repository;
                    long changed=review==null?0:Math.Max(review.ProgressAt,review.Started);
                    row=new FlowRow{Id=item.ReplyId,Issue=item.Issue,Entry=entry,Turn=item.Turn,Key=key,
                        Title=String.IsNullOrWhiteSpace(title)?item.Title:title,Project=String.IsNullOrWhiteSpace(key)?"本地会话":key.Split('-')[0],
                        Workspace=String.IsNullOrWhiteSpace(folder)?NoWorkspace:folder.TrimEnd('/','\\').Split('/','\\').Last(),
                        Time=changed,Updated=FlowTime(changed,now),Enabled=true};
                    rows.Add(row.Id,row);
                }
                if(row.External || row.Restored && item.Kind!="jenkins" ||
                    !String.IsNullOrEmpty(item.Turn) && row.Turn!=item.Turn)continue;
                row.Failure=item;row.MakeReply=()=>FailureReplyPanel(item,false);
                row.Failed=true;row.Mine=true;row.Detail=item.Reason;
                if(item.Work!=null || item.Kind=="create")
                {
                    row.Status="异常";row.Stage=item.Kind=="create"?"创建工作区失败":item.Kind=="remove"?"移除工作区失败":"清理工作区失败";
                    row.Phase=0;row.Since=0;
                }
                else if(item.Kind=="delivery")
                {
                    row.Status="待验证";row.Stage=review.DeliveryFailureStage??"交付失败";row.Phase=3;
                }
                else
                {
                    row.Status="待部署";row.Phase=4;row.Since=0;
                    if(item.Kind=="jenkins")row.Stage=item.Build!=null && item.Build.Pending?"同步暂停"+BuildNumber(item.Build):"提交部署失败";
                    else row.Stage=(item.Build.Result=="ABORTED"?"构建取消":"部署失败")+BuildNumber(item.Build);
                }
            }
        }
        async void RetryWorkflowFailure(FlowRow shown)
        {
            var row=flowSource.FirstOrDefault(x=>x.Id==shown.Id);
            var note=shown.Failure;
            if(row==null || row.Failure!=note || !FailureAvailable(note) || note.Sending || Busy)return;
            try
            {
                if(note.Kind=="build")await RetryTask(note,true);
                else await RetryNotice(note);
            }
            catch(Exception ex)
            {
                note.ReplyHint=TaskNotice.Clean(ErrorReason(ex));UpdateReplyActions(note);
            }
        }
    }
}
