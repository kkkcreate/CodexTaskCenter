using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        Action<string,SessionPause> saveSessionPause;
        SessionPause displayedPause;
        PausedInput pausedInput;
        string pausedApproval;
        Button savedQuestion;
        Border savedReply;
        DispatcherTimer pauseSave;

        internal void BindSessionPause(Action<string,SessionPause> save)
        {
            if(save==null || saveSessionPause!=null)return;
            saveSessionPause=save;
            input.TextChanged+=(s,e)=>QueuePauseSave();
            RestorePause();
        }
        void PauseConversation(string approval=null)
        {
            if(closed || !Busy || conversation.Stopping || Archived || ExternalReadOnly)return;
            pausedApproval=approval;
            conversation.Interrupt(true);
        }
        bool AskWithPause(string title,string message,Control editor,string accept,string decline,Action discard=null,bool danger=false)
        {
            if(saveSessionPause==null || !Busy || Archived || ExternalReadOnly || decline!="拒绝")
                return InlinePrompt.Ask(title,message,editor,accept,decline,discard,danger);
            // 暂停和批准是互斥的。旧轮次结束后，即便原对话框还在也不能批准另一轮的请求。
            var original=conversation;
            var turn=original.CurrentTurn;
            bool allowed=InlinePrompt.AskOrPause(title,message,editor,accept,decline,()=>{
                if(original!=conversation || turn!=original.CurrentTurn || !Busy)return;
                try{PauseConversation(title);}catch(Exception ex){ChatError(ex,"暂停失败");}
            });
            return allowed && original==conversation && Busy && !original.Stopping && turn==original.CurrentTurn;
        }
        SessionPause CapturePause(string turn,string request)
        {
            if(saveSessionPause==null || String.IsNullOrEmpty(thread) || String.IsNullOrEmpty(turn) ||
                Archived || ExternalReadOnly || source!=null && source.FromChatGPT)return null;
            var content=new PausedInput{Draft=queuedTurn!=null?queuedDraft:Draft};
            if(pendingQuestions.Count!=0)
            {
                var batch=pendingQuestions.Peek();
                request=Store.QuestionRequest(Conversation.Str(batch.Questions[batch.Index],"question"));
                var lines=new List<string>();
                foreach(var group in pendingQuestions)
                {
                    lines.AddRange(group.SavedAnswers);
                    foreach(var q in group.Questions.Skip(group.Index))
                    {
                        lines.Add(Conversation.Str(q,"question"));
                        foreach(var option in QuestionItems(q,"options"))lines.Add("· "+Conversation.Str(option,"label"));
                    }
                }
                content.Question=String.Join("\n",lines);
                var card=Get<ContentControl>("ReplyHost").Content as Border;
                if(card!=null)content.Reply=((TextBox)card.FindName("ReplyText")).Text;
            }
            else if(!String.IsNullOrEmpty(pausedApproval))
            {
                request="待批准权限";content.Question=pausedApproval;
            }
            var result=new SessionPause{Turn=turn,Request=SessionPause.NeedsReply(request)?request:null,Saved=Store.Now};
            result.Protect(thread,content);
            return result;
        }
        void TrackPause(bool running)
        {
            if(saveSessionPause==null || conversation==null || String.IsNullOrEmpty(thread))return;
            try
            {
                if(!running && conversation.PausedByUser)
                {
                    string turn=conversation.CompletedTurn;
                    var pause=CapturePause(turn,source!=null && source.Turn==turn?source.Request:null);
                    if(pause!=null){pause.Confirmed=true;WritePause(pause);}
                }
                else if(running && !String.IsNullOrEmpty(conversation.CurrentTurn))
                {
                    SessionPause previous;
                    if(permissionDefaults!=null && permissionDefaults.Pauses.TryGetValue(thread,out previous) && previous.Turn!=conversation.CurrentTurn)
                    {
                        DetachPause();
                        saveSessionPause(thread,null);
                    }
                }
            }
            catch(Exception ex){ChatError(ex,"保存暂停状态失败");}
            finally{if(!running)pausedApproval=null;}
        }
        void WritePause(SessionPause pause)
        {
            saveSessionPause(thread,pause);
            if(pause.Confirmed)ShowPause(pause);
        }
        void RestorePause()
        {
            if(closed || permissionDefaults==null || source==null || String.IsNullOrEmpty(source.Id) || saveSessionPause==null)return;
            SessionPause pause;
            if(!permissionDefaults.Pauses.TryGetValue(source.Id,out pause)){DetachPause();return;}
            if(permissionDefaults.Paused(source,true) && !Busy && !sending && !ExternalReadOnly)ShowPause(pause);
        }
        void ShowPause(SessionPause pause)
        {
            if(displayedPause==pause || String.IsNullOrEmpty(thread))return;
            DetachPause();
            try{pausedInput=pause.Read(thread);}
            catch(Exception ex){ChatError(ex,"无法恢复暂停前的输入");return;}
            if(String.IsNullOrWhiteSpace(Draft) && !String.IsNullOrWhiteSpace(pausedInput.Draft))Draft=pausedInput.Draft;
            displayedPause=pause;
            if(pause.Dismissed || !SessionPause.NeedsReply(pause.Request))return;
            savedQuestion=new Button{Content="已暂停 · 查看原问题",Style=(Style)Root.FindResource("fileRow"),
                Padding=new Thickness(8,5,8,5),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(3,0,0,6)};
            savedQuestion.Click+=(s,e)=>ShowSavedQuestion();
            Get<StackPanel>("ComposerArea").Children.Insert(0,savedQuestion);
        }
        internal void DetachPause()
        {
            if(pauseSave!=null)pauseSave.Stop();
            if(savedQuestion!=null)Get<StackPanel>("ComposerArea").Children.Remove(savedQuestion);
            if(savedReply!=null && Get<ContentControl>("ReplyHost").Content==savedReply)ClearQuestions();
            savedQuestion=null;savedReply=null;displayedPause=null;pausedInput=null;
        }
        void QueuePauseSave()
        {
            if(displayedPause==null || sending || closed)return;
            if(pauseSave==null)
            {
                pauseSave=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(400)};
                pauseSave.Tick+=(s,e)=>{try{FlushPausedDraft();}catch(Exception ex){ChatError(ex,"保存暂停草稿失败");}};
            }
            pauseSave.Stop();pauseSave.Start();
        }
        internal void FlushPausedDraft()
        {
            if(pauseSave!=null)pauseSave.Stop();
            SessionPause pause;
            if(displayedPause==null || permissionDefaults==null || thread==null || sending ||
               !permissionDefaults.Pauses.TryGetValue(thread,out pause) || pause!=displayedPause)return;
            pausedInput.Draft=Draft;
            pause.Protect(thread,pausedInput);
            if(savePermissionDefaults!=null)savePermissionDefaults();
        }
        void ShowSavedQuestion()
        {
            var pause=displayedPause;
            if(pause==null || closed || Archived || ExternalReadOnly || Busy || sending || pendingQuestions.Count>0)return;
            var host=Get<ContentControl>("ReplyHost");
            Border card;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("ReplyCard.xaml"))
                card=(Border)XamlReader.Load(stream);
            savedReply=card;
            bool approval=pause.Request=="待批准权限";
            string message=String.IsNullOrWhiteSpace(pausedInput.Question)?pause.Request:pausedInput.Question;
            ((TextBlock)card.FindName("ReplyTitle")).Text="已暂停 · 原请求已失效";
            ((TextBlock)card.FindName("ReplyQuestion")).Text=message+(approval?"\n原授权请求已失效，继续操作时需重新申请。":"");
            var box=(TextBox)card.FindName("ReplyText");
            var hint=(TextBlock)card.FindName("ReplyHint");
            box.Text=pausedInput.Reply??"";
            Action changed=()=>hint.Visibility=box.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            changed();
            box.TextChanged+=(s,e)=>{
                if(displayedPause!=pause || host.Content!=card)return;
                changed();pausedInput.Reply=box.Text;QueuePauseSave();
            };
            ((Button)card.FindName("ReplyMic")).Visibility=Visibility.Collapsed;
            ((Button)card.FindName("SkipReply")).Visibility=Visibility.Collapsed;
            var bring=(Button)card.FindName("SendReply");
            bring.Content="带入输入框";bring.Width=86;bring.IsEnabled=true;
            Action close=()=>{if(host.Content==card){savedReply=null;ClearQuestions();FocusPrompt();}};
            ((Button)card.FindName("CloseReply")).Click+=(s,e)=>close();
            card.PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape){e.Handled=true;close();}};
            // 旧问题只生成可编辑正文，绝不重放旧请求或沿用权限决定。
            bring.Click+=(s,e)=>{
                if(host.Content!=card || displayedPause!=pause || Busy || sending || closed || Archived || ExternalReadOnly ||
                    !permissionDefaults.Paused(thread,pause.Turn))return;
                string prompt=approval?"请重新说明需要的权限，并重新请求批准。此消息不代表授权。":"请继续处理上一轮的问题。\n"+message;
                if(!String.IsNullOrWhiteSpace(box.Text))prompt+="\n补充说明\n"+box.Text;
                if(!Draft.EndsWith(prompt,StringComparison.Ordinal))Draft=String.IsNullOrWhiteSpace(Draft)?prompt:Draft+"\n\n"+prompt;
                close();
            };
            Get<DockPanel>("MainChat").SizeChanged+=FitReplyCard;
            FitReplyCard(null,null);
            Get<StackPanel>("ComposerArea").Visibility=Visibility.Collapsed;
            host.Content=card;host.Visibility=Visibility.Visible;
        }
    }
}
