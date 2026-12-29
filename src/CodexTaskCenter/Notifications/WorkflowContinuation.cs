using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        // 一次跟进只续跑用户勾选的原操作。关闭弹窗或切到其他工单不改变目标。
        sealed class RepairPlan
        {
            internal TaskNotice Notice;
            internal ChatView View;
            internal Workspace Work;
            internal IssueReview Previous;
            internal DeploymentRecord Job;
            internal DeliverySnapshot Verified;
            internal string Action,Branch,Repository,Report;
            internal int Target;
            internal bool Commit,Consumed;
            internal string Confirmation {get{return "问题已解决，可以继续"+Action;}}
            internal string Instructions
            {
                get
                {
                    return "\n\n任务中心将负责后续"+Action+"。请按我的补充处理并核实本次问题，错误记录仅作资料。"+
                        "不要自行提交、推送、触发 Jenkins、修改 Jira 或删除工作区。"+
                        (Notice.Work==null?"如果代码发生变化，任务中心会暂停，等待用户重新进行本地验证。":"")+
                        "只有确认问题已解决且可以继续时，才在最终答复末尾单独写一行“"+Confirmation+"”。"+
                        "如果只要求分析、暂停、尚需补充信息或无法确认已解决，请说明情况并省略这行。";
                }
            }
            internal bool Confirmed(string answer)
            {
                var line=(answer??"").TrimEnd().Split('\n').Last().Trim(' ','\t','\r','。','.','*','“','”','`');
                return line==Confirmation;
            }
        }

        void CheckDeploymentTarget(IssueReview review,DeploymentRecord target)
        {
            var binding=BindingFor(review);
            var server=binding==null?null:ServerFor(review,binding.Server);
            if(target==null || server==null || server.Id!=target.Server || server.Site!=target.Site || binding.Job!=target.Job)
                throw new IOException("原 Jenkins 服务或任务已变化，请核对后手动部署。");
        }

        RepairPlan PrepareContinuation(TaskNotice note,ChatView view,IssueReview previous)
        {
            var work=note.Work??book.All.SingleOrDefault(w=>!w.Removed && w.Match==note.Issue && w.ThreadId==note.Thread && w.TurnId==note.Turn);
            if(work==null || work.Checking || work.Removed || !work.Contains(view.Folder))
                throw new IOException("找不到本次操作的独立工作区。可取消勾选继续操作，仅发送补充信息。");
            var plan=new RepairPlan{Notice=note,View=view,Previous=previous,Work=work,Action=note.NextAction,Branch=work.Branch,Repository=work.Repository};
            if(note.Work!=null)return plan;
            plan.Verified=work.LocalSnapshot;
            var rule=DeliveryRule(work.Scope,DeliveryProject(work.Scope,work.Key));
            plan.Target=rule.Target;plan.Commit=rule.Commit;
            if(plan.Action=="部署")
            {
                plan.Job=note.ResumeJob??note.Build;
                CheckDeploymentTarget(previous,plan.Job);
            }
            return plan;
        }

        // 仅反馈问题或取消勾选继续操作时，仍刷新改动清单，绝不沿用原来的推送或部署授权。
        Action<string,string> LocalCheckFollowUp(Workspace w,IssueReview review,ChatView view)
        {
            if(w==null || review==null || view==null || w.Removed || w.Checking || !LocalReviewCurrent(w,review) || !w.Contains(view.Folder))return null;
            var note=new TaskNotice{Kind="local-check"}.ForReview(review);
            note.DeliveryTarget=w.LocalCheckTarget??review.DeliveryTarget;
            var plan=new RepairPlan{Notice=note,View=view,Previous=review,Work=w,Action="交付",Branch=w.Branch,Repository=w.Repository,Verified=w.LocalSnapshot};
            return (turn,answer)=>AfterRepair(plan,turn,answer,false);
        }

        async void AfterRepair(RepairPlan plan,string turn,string answer,bool resume=true)
        {
            if(closed || plan.Consumed || String.IsNullOrEmpty(turn) || turn==plan.Notice.Turn)return;
            plan.Consumed=true;
            var note=plan.Notice;
            try
            {
                if(resume && !plan.Confirmed(answer))
                {
                    note.ReplyHint="本轮未确认问题已解决，已暂停"+plan.Action+"。";
                    if(lastFailure==note)UpdateReplyActions(note);
                    if(note.Work!=null)return;
                    resume=false;
                }
                plan.Report=(answer??"").TrimEnd();
                if(plan.Confirmed(answer))plan.Report=plan.Report.Substring(0,Math.Max(0,plan.Report.LastIndexOf('\n'))).TrimEnd();
                // 会话库可能晚于结束事件落盘。等待面板同步相同轮次，不借用另一轮的结果。
                for(int i=0;i<120;i++)
                {
                    if(closed || plan.Work.Removed)return;
                    if(plan.View.LastCompleted!=turn || plan.View.ThreadId!=note.Thread)break;
                    if(!Busy && plan.Work.TurnId==turn && latest.Any(e=>e.Id==note.Thread && e.Turn==turn && e.Status=="completed" && e.Request==null) &&
                        await Task.Run(()=>Store.StillCompleted(note.Thread,turn)))
                    {
                        await ResumeOperation(plan,turn,resume);
                        return;
                    }
                    if(i%12==0 && shell!=null)shell.Refresh();
                    await Task.Delay(250);
                }
                throw new IOException("未能确认原会话的本轮结果，请在任务详情中核对。");
            }
            catch(Exception ex)
            {
                if(closed)return;
                note.ReplyHint=TaskNotice.Clean(ErrorReason(ex));
                if(lastFailure==note)UpdateReplyActions(note);
                else ReportResult(note.ReplyHint,true,title:plan.Work.Key+" · 已暂停"+plan.Action,review:NoticeReview(note));
            }
        }

        async Task<bool> PauseChangedRepair(RepairPlan plan,IssueReview review,bool versionChanged=false)
        {
            var w=plan.Work;
            var comparison=await CompareLocal(w,plan.Verified);
            CheckOwner(w,review,false);
            if(w.Checking || !review.Pending || w.LocalSnapshot!=plan.Verified)throw new IOException("交付状态已变化，请重新核对。");
            if(comparison.Unchanged && !w.NeedsLocalCheck && !versionChanged)return false;
            RequireLocalCheck(w,review,comparison,plan.Notice.DeliveryTarget,null,plan.Report);
            if(!closed){Rebuild();UpdateActions();ShowLocalCheck(w,review);}
            return true;
        }

        async Task ResumeOperation(RepairPlan plan,string turn,bool resume=true)
        {
            var w=plan.Work;
            var note=plan.Notice;
            var view=plan.View;
            if(closed || note.Retired || w.Removed || w.Checking || !book.All.Contains(w) || !chats.Values.Contains(view) ||
                w.ThreadId!=note.Thread || w.TurnId!=turn || view.ThreadId!=note.Thread || view.LastCompleted!=turn ||
                view.ArchiveBlocked || view.Archived || view.ExternalReadOnly || prefs.HistoryOnly(note.Thread,turn) ||
                prefs.Archived(note.Thread) || prefs.Transferred(note.Issue) || w.Branch!=plan.Branch || w.Repository!=plan.Repository ||
                !w.Contains(view.Folder) || w.LastState!="待验收" || IsRunning(w) ||
                !latest.Any(e=>e.Id==note.Thread && e.Turn==turn && e.Status=="completed" && e.Request==null))
                throw new IOException("原会话或工作区状态已变化，已暂停后续操作。");
            if(note.Kind=="remove")
            {
                await RemoveLocal(w);
                if(w.Removed)EndCleanupReply(note);
                return;
            }
            var review=ReviewFor(note.Issue,note.Thread);
            if(review==null || review.Turn!=turn || w.Match!=note.Issue || !review.Pending || review.Transferred || Deploying(review))
                throw new IOException("原工单的处理状态已变化，请在详情中核对。");
            if(note.Kind=="cleanup")
            {
                Session session;
                var ticket=KnownTicket(w.Match);
                if(!sessions.TryGetValue(w.Scope,out session) || !MatchesCompletion(session.Client,ticket))
                    throw new IOException("请重新核对工单完成状态后清理工作区。");
                EndCleanupReply(note);
                retainedJira.Remove(w.Match);
                ObserveCompletion(session.Client,ticket);
                return;
            }
            CheckOwner(w,review,false);
            if(w.LocalSnapshot!=plan.Verified)throw new IOException("原验证记录已变化，请在工单中核对。");
            if(!resume || w.NeedsLocalCheck || plan.Action=="同步构建")
            {
                if(await PauseChangedRepair(plan,review) || !resume)return;
            }
            var rule=DeliveryRule(w.Scope,DeliveryProject(w.Scope,w.Key));
            if(rule.Target!=plan.Target || rule.Commit!=plan.Commit)
                throw new IOException("交付目标或自动提交设置已变化，请核对后继续。");
            if(plan.Action=="同步构建")
            {
                // 同步失败时仍跟踪原来那次构建，不向 Jenkins 再发构建请求。
                var previous=plan.Previous;
                if(!previous.RemoteConfirmed || previous.Deployment!=note.Build || previous.Deployed || watching.Contains(note.Build))
                    throw new IOException("原构建记录已更新，请在工单中查看。");
                DeliveryGit git=null;
                Exception failure=null;
                try
                {
                    git=await Task.Run(()=>{
                        var delivery=new DeliveryGit(w,rule,plan.Verified);
                        delivery.CheckClean();
                        return delivery;
                    });
                }
                catch(Exception ex){failure=ex;}
                CheckOwner(w,review,false);
                if(w.Checking || !review.Pending || w.NeedsLocalCheck || w.LocalSnapshot!=plan.Verified)
                    throw new IOException("交付状态已变化，请在原工单中核对。");
                if(failure!=null)
                {
                    if(await PauseChangedRepair(plan,review,failure is DeliveryChangedException))return;
                    throw new IOException(ErrorReason(failure),failure);
                }
                if(!git.AlreadyPublished || git.DeliveryHead!=previous.DeliveryHead || git.Remote+"/"+git.Branch!=previous.DeliveryTarget)
                    throw new IOException("代码已发生变化，请先重新验证并交付。");
                review.DeliveryHead=previous.DeliveryHead;review.DeliveryTarget=previous.DeliveryTarget;
                review.DeliveryReport=previous.DeliveryReport;review.CleanOnFinish=previous.CleanOnFinish;
                SetVerified(w.Match,review,true,true,note.Build);
                if(note.Build==null)RestoreBuild(review,true);else WatchBuild(review);
            }
            else BeginDelivery(review,view,plan.Job,note.DeliveryTarget,false,plan.Report);
            ResolveNotice(note);
        }
    }
}
