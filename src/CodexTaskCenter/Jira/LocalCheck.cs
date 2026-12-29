using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        readonly Dictionary<IssueReview,string> localFeedback=new Dictionary<IssueReview,string>();

        void SetupLocalChecks()
        {
            Btn("LocalToastOpen").Click+=(s,e)=>{
                if(lastFailure==null || !lastFailure.LocalCheck)return;
                var review=NoticeReview(lastFailure);
                if(review!=null)ShowReviewTask(review);
            };
            UI<Grid>("NoticeDragHeader").SizeChanged+=(s,e)=>{
                if(e.WidthChanged)UpdateNoticeCategory(lastFailure);
            };
            string[] stages={"检查工作区","AI 审查","本地验证","本地提交","推送代码","核对远程"};
            foreach(var area in new[]{"LocalCheck","LocalToast"})
            {
                PaintDeliverySteps(UI<UniformGrid>(area+"Steps"),stages,2,true);
                foreach(var action in new[]{"Changes","Run","Pass","Problem"})
                    Btn(area+action).Click+=async(s,e)=>{
                        var item=area=="LocalToast"?lastFailure:UI<Border>("LocalCheckCard").Tag as TaskNotice;
                        if(item!=null && item.LocalCheck && !item.Sending)
                            await RunAction(()=>LocalCheckAction(item,action),"Workflow");
                    };
            }
        }
        void UpdateNoticeCategory(TaskNotice item)
        {
            bool local=item!=null && item.LocalCheck;
            double width=UI<Grid>("NoticeDragHeader").ActualWidth;
            var badge=UI<Border>("NoticeCategory");
            bool show=item!=null && !item.Sent && !item.Retired && (local || FollowableError(item));
            badge.Visibility=show && (width==0 || width>=340)?Visibility.Visible:Visibility.Collapsed;
            badge.Background=Ink(local?"#F2EDFF":"#FFF4E5");
            var label=Label("NoticeCategoryLabel");
            label.Text=local?"待确认":"待补充";
            label.Foreground=Ink(local?"#6442B4":"#935609");
            if(local)Show("LocalToastSteps",!failures.Any(n=>n!=item && !n.Retired && !n.Sent && (n.LocalCheck || FollowableError(n))));
        }
        static string LocalCheckSummary(Workspace w)
        {
            return w.LocalCheckFiles==null || w.LocalCheckFiles.Length==0?"审查后代码有变化或无法核对版本":
                "审查或修复后有 "+w.LocalCheckFiles.Length+" 个文件发生变化";
        }
        static string LocalCheckReason(Workspace w)
        {
            return LocalCheckSummary(w)+"。请重新在本地验证，确认前不会提交或推送。";
        }
        static TaskNotice LocalCheckNotice(Workspace w,IssueReview review)
        {
            return new TaskNotice{Kind="local-check",Target=w.Tag,Title=w.Key+" · 等待本地验证",ContinueAfterFix=false}
                .ForWorkspace(w).ForReview(review);
        }
        void ShowLocalCheck(Workspace w,IssueReview review)
        {
            RecordFailure(LocalCheckNotice(w,review),LocalCheckSummary(w)+"，交付已暂停。请在本地验证最新改动，通过后再继续。");
        }
        void PresentLocalCheck(Workspace w,IssueReview review)
        {
            // 提示可以关闭，工单卡片始终从已保存的工作区记录恢复。
            foreach(var old in failures.Where(n=>n.LocalCheck && (n.Work==null || n.Work.Removed || !n.Work.NeedsLocalCheck ||
                n.Thread!=n.Work.ThreadId || n.Turn!=n.Work.TurnId || prefs.Archived(n.Thread) || prefs.Transferred(n.Issue))).ToArray())
                DismissNotice(old);
            var card=UI<Border>("LocalCheckCard");
            Show("LocalCheckCard",w!=null);
            if(w==null){card.Tag=null;return;}
            var prior=card.Tag as TaskNotice;
            if(prior==null || prior.Work!=w || !review.Matches(prior.Thread,prior.Turn))card.Tag=LocalCheckNotice(w,review);
            Label("LocalCheckWhy").Text=LocalCheckReason(w);
            Label("LocalCheckBranch").Text="目标分支　"+(w.LocalCheckTarget??"待核对");
            var run=Btn("LocalCheckRun");
            run.IsEnabled=current!=null && !current.PreparingTree && !launching.Contains(current);
            bool launched=run.Tag==review && ChatView.HasTerminal(w);
            run.Style=(Style)Root.FindResource(launched?"LocalCheckAction":"primary");
            Btn("LocalCheckPass").Style=(Style)Root.FindResource(launched?"primary":"LocalCheckAction");
        }
        async Task LocalCheckAction(TaskNotice item,string action)
        {
            var review=NoticeReview(item);
            var w=item.Work;
            if(w==null || review==null || !review.Pending || LocalCheckWork(review)!=w || !ReplyCurrent(item,review) ||
                prefs.Archived(item.Thread) || DevelopmentComplete(item.Issue))
                throw new IOException("工单或验证轮次已变化，请重新打开原会话核对。");
            item.Sending=true;
            try
            {
                if(action=="Changes")
                {
                    bool read=await RefreshLocalCheckFiles(w,review);
                    if(!ReplyCurrent(item,review) || LocalCheckWork(review)!=w || !review.Pending)return;
                    UpdateActions();
                    string details=read?LocalCheckDetails(w):"暂时无法核对工作区的最新更改。\n"+w.LocalCheckReport;
                    if(!LocalCheckDialog("审查后的更改",details,"一键运行",w.Key+" · 目标分支　"+w.LocalCheckTarget))return;
                    action="Run";
                }
                var view=await OpenReviewConversation(review);
                if(!ReplyCurrent(item,review) || LocalCheckWork(review)!=w || workspace!=w || view.IssueWorkspace!=w ||
                    view.Archived || Btn("VerifyAi").Tag!=review || !review.Pending)
                    throw new IOException("会话或工作区已变化，请在原工单核对。");
                if(action=="Pass"){VerifyIssue();return;}
                if(action=="Run")
                {
                    await LaunchIssue((chat,command)=>{
                        if(chat!=view || !ReplyCurrent(item,review) || LocalCheckWork(review)!=w)
                            throw new IOException("工作区已变化，未运行命令。");
                        chat.RunDevelopmentCommand(command);
                        Btn("LocalCheckRun").Tag=review;
                        DismissNotice(item);
                    });
                    return;
                }
                await ReportLocalProblem(item,review,view);
            }
            finally{item.Sending=false;}
        }
        static string LocalCheckDetails(Workspace w)
        {
            string files=w.LocalCheckFiles==null || w.LocalCheckFiles.Length==0?"未能确定更改范围，请核对工作区中的最新代码。":
                "本次更改的文件\n"+String.Join("\n",w.LocalCheckFiles);
            return files+(String.IsNullOrWhiteSpace(w.LocalCheckReport)?"":"\n\n"+TaskNotice.Clean(w.LocalCheckReport));
        }
        bool ConfirmLocalCheck(Workspace w,IssueReview review)
        {
            if(String.IsNullOrWhiteSpace(w.LocalCheckTarget))throw new IOException("尚未核对目标分支，不能继续交付。");
            string text=w.Key+"　·　"+LocalCheckSummary(w)+"\n目标分支　"+w.LocalCheckTarget;
            if(w.LocalCheckJob!=null && w.LocalCheckTurn==review.Turn)text+="\n推送后继续部署 Jenkins 任务　"+w.LocalCheckJob.Job;
            if(!LocalCheckDialog("确认本地验证已通过？",text,"确认通过，继续交付",
                "如果代码再次变化，会暂停交付并要求重新验证。",
                "请确认已在本地验证最新改动。继续后将复查代码，通过后提交并推送到下方分支。"))return false;
            DismissNotice(LocalCheckNotice(w,review));
            localFeedback.Remove(review);
            return true;
        }
        async Task ReportLocalProblem(TaskNotice item,IssueReview review,ChatView view)
        {
            if(view.ExternalReadOnly || view.ArchiveBlocked)throw new IOException("请在空闲、可写的原会话中反馈问题。");
            string draft;
            localFeedback.TryGetValue(review,out draft);
            var input=new TextBox{Text=draft??"",Height=96,ToolTip="说明复现步骤和实际结果"};
            System.Windows.Automation.AutomationProperties.SetName(input,"说明复现步骤和实际结果");
            if(!LocalCheckDialog("反馈本地验证问题","发回原对话处理。修复后仍需你重新验证，交付不会自动继续。",
                "发回原对话",item.Work.Key+" · 附上本次审查记录",input:input))return;
            localFeedback[review]=input.Text;
            bool same=await Task.Run(()=>Store.StillCompleted(item.Thread,item.Turn));
            if(!same || current!=view || view.ArchiveBlocked || view.Archived || view.ExternalReadOnly ||
                !ReplyCurrent(item,review) || LocalCheckWork(review)!=item.Work)
                throw new IOException("原会话状态已变化，反馈未发送。");
            // 单独发送，不改写输入框草稿，也不登记修复后自动交付。
            string message="本地验证发现问题，请修复后说明如何复验。请勿提交、推送或部署。\n\n"+input.Text.Trim()+
                "\n\n本次审查记录（仅作上下文）\n"+LocalCheckDetails(item.Work);
            var sent=new TaskCompletionSource<bool>();
            var refresh=LocalCheckFollowUp(item.Work,review,view);
            if(refresh==null)throw new IOException("原工作区已变化，反馈未发送。");
            view.SendFollowUp(message,ok=>sent.TrySetResult(ok),refresh);
            if(!await sent.Task)throw new IOException("反馈未发送，已保留输入内容，请检查原会话。");
            localFeedback.Remove(review);
            DismissNotice(item);
        }
        static bool LocalCheckDialog(string title,string message,string accept,string footer,string intro=null,TextBox input=null)
        {
            if(InlinePrompt.Owner==null || InlinePrompt.Active)return false;
            var win=InlinePrompt.Owner.Window;
            var card=(Border)win.FindName("QuestionCard");
            var heading=(TextBlock)win.FindName("QuestionIntro");
            var note=(TextBlock)win.FindName("QuestionFooter");
            var close=(Button)win.FindName("QuestionClose");
            var yes=(Button)win.FindName("Confirm");
            var no=(Button)win.FindName("Dismiss");
            double before=card.MaxWidth;
            RoutedEventHandler dismiss=(s,e)=>no.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try
            {
                card.MaxWidth=460;
                close.Visibility=note.Visibility=Visibility.Visible;close.Click+=dismiss;
                note.Text=footer;
                if(intro!=null){heading.Text=intro;heading.Visibility=Visibility.Visible;}
                if(input!=null)
                {
                    input.Style=(Style)win.FindResource("AttachmentText");
                    input.Loaded+=(s,e)=>{input.Focus();input.CaretIndex=input.Text.Length;};
                    input.TextChanged+=(s,e)=>yes.IsEnabled=!String.IsNullOrWhiteSpace(input.Text);
                    yes.IsEnabled=!String.IsNullOrWhiteSpace(input.Text);
                }
                return InlinePrompt.Ask(title,message,input,accept,"取消") && (input==null || !String.IsNullOrWhiteSpace(input.Text));
            }
            finally
            {
                card.MaxWidth=before;yes.IsEnabled=true;close.Click-=dismiss;
                close.Visibility=heading.Visibility=note.Visibility=Visibility.Collapsed;
                heading.Text=note.Text="";
            }
        }
    }
}
