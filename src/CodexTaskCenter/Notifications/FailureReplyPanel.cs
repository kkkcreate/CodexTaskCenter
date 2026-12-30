using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        static string FailureExcerpt(string message)
        {
            string text=TaskNotice.Clean(message);
            var end=Regex.Match(text,@"\r?\n[ \t]*(?:\r?\n|目标分支\s|本地提交\s|Authorization\s*[:=])",RegexOptions.IgnoreCase);
            if(end.Success)text=text.Substring(0,end.Index);
            text=Regex.Replace(text,@"\s+"," ");
            if(text.Length<=126)return text;
            return text.Substring(0,Char.IsHighSurrogate(text[125])?125:126).TrimEnd()+"…";
        }
        static string FailureHeading(TaskNotice note)
        {
            var heading=TaskNotice.Clean(note.Title);
            string key=note.Issue==null?"":note.Issue.Substring(note.Issue.LastIndexOf('|')+1);
            return key.Length>0 && heading.StartsWith(key+" · ",StringComparison.Ordinal)?heading.Substring(key.Length+3):heading;
        }
        internal FrameworkElement FailureReplyPanel(TaskNotice note,bool inChat)
        {
            StackPanel pane;
            using(var stream=typeof(JiraBoard).Assembly.GetManifestResourceStream("FailureReply.xaml"))
                pane=(StackPanel)XamlReader.Load(stream);
            Func<string,TextBlock> label=id=>(TextBlock)pane.FindName(id);
            Func<string,Button> action=id=>(Button)pane.FindName(id);
            var input=(TextBox)pane.FindName("FailureInput");
            var frame=(Border)pane.FindName("FailureFrame");
            var include=(CheckBox)pane.FindName("FailureInclude");
            var resume=(CheckBox)pane.FindName("FailureContinue");
            var full=(TextBox)pane.FindName("FailureFull");
            var excerpt=label("FailureExcerpt");
            var open=action("FailureOpen");
            var send=action("FailureSend");
            var toggle=action("FailureToggle");
            label("FailureHeading").Text=FailureHeading(note);
            // 节选和完整文本均取自同一条失败记录，不改写出错原因。
            full.Text=TaskNotice.Clean(note.Reason);
            excerpt.Text=FailureExcerpt(full.Text);
            var issues=(ContentControl)pane.FindName("FailureIssues");
            if(note.HasFindings)
            {
                issues.Content=ReviewList(note,190);
                issues.Visibility=Visibility.Visible;
                excerpt.Visibility=Visibility.Collapsed;
                include.Content="附上全部问题";
                label("FailureToggleLabel").Text="查看完整记录";
                System.Windows.Automation.AutomationProperties.SetName(toggle,"查看完整记录");
            }
            var arrow=(Path)pane.FindName("FailureChevron");
            arrow.Data=UI<Path>("NoticeChevron").Data;
            toggle.Click+=(s,e)=>{
                bool show=full.Visibility!=Visibility.Visible;
                full.Visibility=show?Visibility.Visible:Visibility.Collapsed;
                excerpt.Visibility=show || note.HasFindings?Visibility.Collapsed:Visibility.Visible;
                issues.Visibility=!show && note.HasFindings?Visibility.Visible:Visibility.Collapsed;
                string caption=note.HasFindings?(show?"返回清单":"查看完整记录"):show?"收起完整错误":"查看完整错误";
                label("FailureToggleLabel").Text=caption;
                System.Windows.Automation.AutomationProperties.SetName(toggle,caption);
                arrow.RenderTransform=show?(Transform)new RotateTransform(180):Transform.Identity;
            };
            var target=label("FailureTarget");
            target.Text=String.IsNullOrWhiteSpace(note.DeliveryTarget)?"":"目标分支　"+TaskNotice.Clean(note.DeliveryTarget);
            target.Visibility=target.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
            var chatIcon=UI<Path>("FollowUpChatIcon").Data;
            ((Path)pane.FindName("FailureChatIcon")).Data=chatIcon;
            ((Path)pane.FindName("FailureOpenIcon")).Data=chatIcon;
            ((Path)pane.FindName("FailurePauseIcon")).Data=(Geometry)Root.FindResource("PauseMark");
            ((DockPanel)pane.FindName("FailureSafety")).Visibility=note.Work==null && note.Kind!="create"?Visibility.Visible:Visibility.Collapsed;
            bool hasDetails=note.HasFindings || excerpt.Text!=Regex.Replace(full.Text,@"\s+"," ");
            toggle.Visibility=hasDetails?Visibility.Visible:Visibility.Collapsed;
            var left=(Border)pane.FindName("FailureDetails");
            var right=(StackPanel)pane.FindName("FailureComposer");
            if(inChat)
            {
                open.Visibility=Visibility.Collapsed;
                ((Border)pane.FindName("FailureCard")).BorderThickness=new Thickness(0);
                ((DockPanel)pane.FindName("FailureEditorTitle")).Visibility=Visibility.Collapsed;
                ((DockPanel)pane.FindName("FailureTitleRow")).Visibility=Visibility.Collapsed;
                left.Padding=new Thickness(13,5,13,0);
                right.Margin=new Thickness(13,0,13,11);
                var actions=(DockPanel)pane.FindName("FailureActions");
                var safety=(DockPanel)pane.FindName("FailureSafety");
                pane.Children.Remove(safety);
                safety.Margin=new Thickness(0);safety.VerticalAlignment=VerticalAlignment.Center;
                actions.LastChildFill=true;
                actions.Children.Add(safety);
                var meta=(DockPanel)pane.FindName("FailureMeta");
                ((StackPanel)target.Parent).Children.Remove(target);
                target.Margin=new Thickness(8,5,0,0);
                target.HorizontalAlignment=HorizontalAlignment.Right;
                meta.Children.Add(target);
                left.BorderThickness=new Thickness(0);
            }
            pane.SizeChanged+=(s,e)=>{
                if(inChat)return;
                bool wide=e.NewSize.Width>=728;
                Grid.SetColumnSpan(left,wide?1:2);Grid.SetColumnSpan(right,wide?1:2);
                Grid.SetRow(right,wide?0:1);Grid.SetColumn(right,wide?1:0);
                left.BorderThickness=wide?new Thickness(0,0,1,0):new Thickness(0,0,0,1);
                label("FailureDestination").Visibility=e.NewSize.Width>=300?Visibility.Visible:Visibility.Collapsed;
            };
            input.IsKeyboardFocusWithinChanged+=(s,e)=>frame.BorderBrush=Ink(input.IsKeyboardFocusWithin?"#1782EC":"#C5D5E8");
            bool updating=false;
            Action sync=()=>{
                if(updating || closed)return;
                updating=true;
                try
                {
                    bool fork=NeedsReplyFork(note),draft=DraftOnly(note);
                    bool editable=!note.Sent && !note.Retired;
                    if(input.Text!=(note.Draft??""))input.Text=note.Draft??"";
                    include.IsChecked=note.IncludeReason;resume.IsChecked=note.ContinueAfterFix;
                    input.IsReadOnly=!editable || note.Sending;
                    open.IsEnabled=send.IsEnabled=resume.IsEnabled=include.IsEnabled=editable && !note.Sending;
                    resume.Visibility=note.NextAction==null || fork?Visibility.Collapsed:Visibility.Visible;
                    resume.Content="修复后继续"+note.NextAction;
                    string caption=fork?"创建分支":draft?"填入对话":note.ReplyCaption;
                    send.Content=note.Sending?"处理中…":caption;
                    send.ToolTip=fork?"创建分支并填入草稿":draft?"填入对话草稿，确认后再发送":"发送到原对话 (Enter)";
                    label("FailureDestination").Text=fork?"原对话只读":draft?"填入对话草稿":inChat?"发送到本对话":"发送到原对话";
                    var hint=label("FailureHint");
                    hint.Text=note.ReplyHint??(fork?"原会话只读，创建分支后可编辑并发送。":draft?"只填入草稿，确认后再发送。":"");
                    hint.Visibility=hint.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
                    var placeholder=label("FailurePlaceholder");
                    placeholder.Text="补充指令（选填）　Enter 发送，Shift+Enter 换行";
                    placeholder.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
                }
                finally{updating=false;}
            };
            Action change=()=>{
                if(updating || note.Sending || note.Sent || note.Retired)return;
                note.Draft=input.Text;note.IncludeReason=include.IsChecked==true;note.ContinueAfterFix=resume.IsChecked==true;
                if(note.ReplyHint==EmptyReplyHint)note.ReplyHint=null;
                if(note==lastFailure)PresentFollowUp(note);else note.RefreshReply();
                sync();
            };
            Action<bool> follow=submit=>{
                if(note.Sending || closed)return;
                if(!FailureAvailable(note))
                {
                    note.ReplyHint="任务状态已变化，请刷新并核对原会话。";
                    note.RefreshReply();sync();return;
                }
                FollowUp(note,submit);sync();
                if(note.ReplyHint==EmptyReplyHint)input.Focus();
            };
            input.TextChanged+=(s,e)=>change();
            include.Click+=(s,e)=>change();resume.Click+=(s,e)=>change();
            open.Click+=(s,e)=>follow(false);send.Click+=(s,e)=>follow(true);
            input.PreviewKeyDown+=(s,e)=>{
                if(!IsFollowUpSubmit(e.Key,Keyboard.Modifiers))return;
                e.Handled=true;
                if(!e.IsRepeat && send.IsEnabled)follow(true);
            };
            pane.Loaded+=(s,e)=>{note.ReplyChanged-=sync;note.ReplyChanged+=sync;sync();};
            pane.Unloaded+=(s,e)=>note.ReplyChanged-=sync;
            sync();
            return pane;
        }
    }
}
