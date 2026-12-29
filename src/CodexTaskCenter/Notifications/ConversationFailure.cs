using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        void BindConversationFailure(ChatView view)
        {
            var host=(Border)view.Root.FindName("ConversationFailure");
            var toggle=(Button)view.Root.FindName("ConversationFailureToggle");
            var body=(ScrollViewer)view.Root.FindName("ConversationFailureBody");
            var main=(DockPanel)view.Root.FindName("MainChat");
            ((Path)view.Root.FindName("ConversationFailureArrow")).Data=UI<Path>("NoticeChevron").Data;
            main.SizeChanged+=(s,e)=>{
                if(e.HeightChanged)body.MaxHeight=Math.Max(78,Math.Min(430,e.NewSize.Height-162));
            };
            toggle.Click+=(s,e)=>{
                if(view!=current || closed)return;
                var note=host.Tag as TaskNotice;
                RefreshConversationFailure();
                if(note==null || host.Tag!=note || note.Sending)return;
                bool expand=body.Content==null;
                SetConversationFailure(view,note,expand);
                if(!expand)view.FocusPrompt();
            };
        }

        void RefreshConversationFailure()
        {
            if(closed || current==null)return;
            var host=(Border)current.Root.FindName("ConversationFailure");
            var note=current.Archived?null:CurrentFailureFor(current.ThreadId);
            // 普通状态刷新不能打断输入法、改写补充内容或重置阅读位置。
            if(host.Tag!=note)SetConversationFailure(current,note,false);
        }

        void SetConversationFailure(ChatView view,TaskNotice note,bool expand)
        {
            var frame=(Border)view.Root.FindName("ConversationFailure");
            var form=(StackPanel)view.Root.FindName("StandardComposer");
            var body=(ScrollViewer)view.Root.FindName("ConversationFailureBody");
            var toggle=(Button)view.Root.FindName("ConversationFailureToggle");
            var arrow=(Path)view.Root.FindName("ConversationFailureArrow");
            // 原输入框保留在可视树中，草稿、附件、项目和分支不会被跟进指令覆盖。
            var panel=expand && note!=null?FailureReplyPanel(note,true):null;
            frame.Tag=note;
            body.Content=panel;
            body.Visibility=panel==null?Visibility.Collapsed:Visibility.Visible;
            form.Visibility=panel==null?Visibility.Visible:Visibility.Collapsed;
            frame.Visibility=note==null?Visibility.Collapsed:Visibility.Visible;
            if(note==null)return;
            frame.Margin=new Thickness(0,0,0,expand?0:8);
            string title=FailureHeading(note);
            string hint=note.Kind=="delivery" && (note.Reason??"").Contains("尚未推送")?"  ·  尚未推送":"";
            ((Run)view.Root.FindName("ConversationFailureStage")).Text=title;
            ((Run)view.Root.FindName("ConversationFailureHint")).Text=hint;
            string label=expand?"收起":"让 AI 处理";
            ((TextBlock)view.Root.FindName("ConversationFailureAction")).Text=label;
            AutomationProperties.SetName(toggle,title+"，"+label);
            toggle.ToolTip=title+hint;
            arrow.RenderTransform=expand?(Transform)new RotateTransform(180):Transform.Identity;
            if(panel==null)return;
            body.ScrollToTop();
            var input=(TextBox)panel.FindName("FailureInput");
            panel.Loaded+=(s,e)=>{
                if(view!=current || body.Content!=panel || !input.IsVisible || !ChatVisible)return;
                input.CaretIndex=input.Text.Length;
                input.Focus();
            };
        }
    }
}
