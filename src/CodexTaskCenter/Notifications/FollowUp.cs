using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        bool presentingReply;
        void FitNotice(double height)
        {
            if(height>0)Box("ToastDetails").MaxHeight=Math.Max(48,Math.Min(230,height-
                (lastFailure!=null && lastFailure.AllowsReply?370:260)));
        }
        void SetupFollowUp()
        {
            Box("FollowUpText").TextChanged+=(s,e)=>{
                if(presentingReply || lastFailure==null || !lastFailure.AllowsReply)return;
                lastFailure.Draft=Box("FollowUpText").Text;
                UpdateReplyActions(lastFailure);
            };
            Flag("FollowUpInclude").Click+=(s,e)=>{
                if(lastFailure!=null)lastFailure.IncludeReason=Flag("FollowUpInclude").IsChecked==true;
            };
            Box("FollowUpText").PreviewKeyDown+=(s,e)=>{
                if(e.Key!=Key.Enter || Keyboard.Modifiers!=ModifierKeys.Control)return;
                e.Handled=true;
                if(!e.IsRepeat && Btn("FollowUpSend").IsEnabled)FollowUp(lastFailure,true);
            };
            Btn("FollowUpOpen").Click+=(s,e)=>FollowUp(lastFailure,false);
            Btn("FollowUpSend").Click+=(s,e)=>FollowUp(lastFailure,true);
        }
        void PresentFollowUp(TaskNotice item)
        {
            bool show=item!=null && item.AllowsReply;
            Show("FollowUp",show);
            presentingReply=true;
            Box("FollowUpText").Text=show?item.Draft??"":"";
            Flag("FollowUpInclude").IsChecked=show && item.IncludeReason;
            presentingReply=false;
            var host=UI<StackPanel>("NoticeStack").Parent as FrameworkElement;
            if(host!=null)FitNotice(host.ActualHeight);
            if(show)UpdateReplyActions(item);
        }
        bool NeedsReplyFork(TaskNotice item)
        {
            var view=chats.Values.FirstOrDefault(c=>c.ThreadId==item.Thread);
            return prefs.Archived(item.Thread) || view!=null && view.ExternalReadOnly;
        }
        void UpdateReplyActions(TaskNotice item)
        {
            if(closed || item!=lastFailure)return;
            bool fork=NeedsReplyFork(item);
            bool editable=!item.Retired && !item.Sent;
            Show("ReplyArea",editable);Show("FollowUpHint",String.IsNullOrEmpty(item.Draft));
            Show("FollowUpInclude",editable);Show("FollowUpSend",editable);
            Box("FollowUpText").IsReadOnly=item.Sending;
            Flag("FollowUpInclude").IsEnabled=!item.Sending;
            Btn("FollowUpOpen").IsEnabled=!item.Sending;
            Btn("FollowUpSend").IsEnabled=editable && !item.Sending && !String.IsNullOrWhiteSpace(item.Draft);
            Btn("FollowUpSend").Content=item.Sending?"处理中…":fork?"创建分支":"发送";
            Btn("FollowUpSend").ToolTip=fork?"在新分支中填入草稿，确认后再发送":"发送到原会话 (Ctrl+Enter)";
            string hint=item.ReplyHint??(fork && editable?"原会话只读，创建分支后可编辑并发送。":null);
            Label("FollowUpStatus").Text=hint??"";
            Show("FollowUpStatus",!String.IsNullOrEmpty(hint));
        }
        async Task<ChatView> OpenReviewConversation(IssueReview review)
        {
            string scope=ScopeOf(review),key=TicketOf(review);
            if(shell!=null)shell.Expand();
            if(client==null || client.Scope!=scope)await Activate(scope);
            if(closed || client==null || client.Scope!=scope)throw new IOException("请先登录原工单所属的 Jira 账号。");
            if(!ChatVisible || current.ThreadId!=review.Thread || selected==null || selected.Key!=key)
            {
                var entry=latest.FirstOrDefault(x=>x.Id==review.Thread)??workspaceHistory.FirstOrDefault(x=>x.Id==review.Thread);
                if(prefs.Archived(review.Thread))entry=prefs.Archives[review.Thread].History();
                if(entry==null)
                {
                    var w=book.All.LastOrDefault(x=>x.Match==review.Issue && x.ThreadId==review.Thread);
                    if(w!=null)entry=WorkspaceEntry(w);
                }
                if(entry==null)throw new IOException("未找到原会话，请刷新工作流。");
                var ticket=KnownTicket(review.Issue)??new Ticket{Key=key,Project=key.Split('-')[0],Summary=entry.Title};
                await SelectTicket(ticket,entry);
            }
            if(closed || !ChatVisible || current.ThreadId!=review.Thread || selected==null || selected.Key!=key || client==null || client.Scope!=scope)
                throw new IOException("未能定位到原工单会话。");
            current.ReopenIssue();
            return current;
        }
        bool ReplyCurrent(TaskNotice item,IssueReview review)
        {
            return !closed && !item.Retired && !item.Sent && review!=null && review.Matches(item.Thread,item.Turn) &&
                review==ReviewFor(review.Issue,item.Thread) && !prefs.Transferred(review.Issue) &&
                !prefs.HistoryOnly(item.Thread,item.Turn) && !Deploying(review) &&
                !book.All.Any(w=>w.ThreadId==item.Thread && w.Checking) &&
                !latest.Any(x=>x.Id==item.Thread && (x.Request!=null || x.Status!="completed" || x.Turn!=item.Turn)) &&
                (item.Kind=="delivery"?review.Pending:review.AwaitDeployment);
        }
        static string FollowUpMessage(TaskNotice item)
        {
            return item.Draft.Trim()+(item.IncludeReason?"\n\n附带的失败记录（仅作上下文）\n"+item.Title+"\n"+item.Reason:"");
        }
        async void FollowUp(TaskNotice item,bool submit)
        {
            if(closed || item==null || !item.AllowsReply || item.Sending || submit && String.IsNullOrWhiteSpace(item.Draft))return;
            if(Busy){item.ReplyHint="请等待当前操作结束。";UpdateReplyActions(item);return;}
            bool fork=NeedsReplyFork(item);
            item.Sending=true;item.ReplyHint=null;UpdateReplyActions(item);
            try
            {
                IssueReview review;
                if(!prefs.ThreadReviews.TryGetValue(item.Thread,out review) || review==null || String.IsNullOrEmpty(review.Issue))
                    throw new IOException("原工单会话关联已变化，请刷新工作流。");
                if(!submit){await OpenReviewConversation(review);return;}
                if(!ReplyCurrent(item,review))throw new IOException("任务状态已变化，请在对话详情中核对后继续。");
                var view=chats.Values.FirstOrDefault(v=>v.ThreadId==item.Thread);
                if(view==null || fork)view=await OpenReviewConversation(review);
                if(!failures.Contains(item) || closed)return;
                string message=FollowUpMessage(item);
                if(view.Archived || view.ExternalReadOnly)
                {
                    if(!fork)throw new IOException("原会话只读，可创建分支继续。");
                    var created=new TaskCompletionSource<Entry>();
                    view.CheckExternal(true,e=>created.TrySetResult(e));
                    var branch=await created.Task;
                    var chat=branch==null?null:chats.Values.FirstOrDefault(c=>c.ThreadId==branch.Id);
                    if(chat==null || chat.Draft.Length>0)throw new IOException("未能填入分支草稿，输入内容已保留。");
                    chat.Draft=message;chat.FocusPrompt();
                    item.ReplyHint="已填入新分支，请确认后发送。";
                }
                else
                {
                    bool same=await Task.Run(()=>Store.StillCompleted(item.Thread,item.Turn));
                    if(closed || !failures.Contains(item))return;
                    if(!same || !ReplyCurrent(item,review) || view.ThreadId!=item.Thread || view.ArchiveBlocked)
                        throw new IOException("会话状态已变化，未发送。请在详情中核对。");
                    var sent=new TaskCompletionSource<bool>();
                    view.SendFollowUp(message,ok=>sent.TrySetResult(ok));
                    if(!await sent.Task)throw new IOException("未发送，输入内容已保留，请检查原会话。");
                    item.ReplyHint="已发送到原会话。";
                }
                item.Sent=true;item.Draft=null;
            }
            catch(Exception ex){item.ReplyHint=TaskNotice.Clean(ErrorReason(ex));}
            finally
            {
                item.Sending=false;
                if(!closed && lastFailure==item)PresentFollowUp(item);
            }
        }
    }
}
