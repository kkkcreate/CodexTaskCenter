using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        sealed class QuestionBatch
        {
            public Map[] Questions;
            public int Index;
            public readonly Map Answers=new Map();
            public readonly List<object> History=new List<object>();
            public readonly List<string> SavedAnswers=new List<string>();
            public Action<object> Send;
        }

        readonly Queue<QuestionBatch> pendingQuestions=new Queue<QuestionBatch>();
        string questionThread;
        CancellationTokenSource replyVoice;

        static IEnumerable<Map> QuestionItems(Map map,string name)
        {
            object items;
            if(map==null || !map.TryGetValue(name,out items))return Enumerable.Empty<Map>();
            return (items as System.Collections.IEnumerable ?? new object[0]).OfType<Map>();
        }
        void AskQuestions(Map args,Action<object> submit)
        {
            var questions=QuestionItems(args,"questions").Where(q=>
                !String.Equals(Conversation.Str(q,"isSecret"),"true",StringComparison.OrdinalIgnoreCase) &&
                !String.IsNullOrWhiteSpace(Conversation.Str(q,"id"))).ToArray();
            if(questions.Length==0){submit(new {answers=new Map()});return;}
            pendingQuestions.Enqueue(new QuestionBatch{Questions=questions,Send=submit});
            if(pendingQuestions.Count>1)return;
            CloseQuickFiles();
            StopMic();
            questionThread=thread;
            Get<DockPanel>("MainChat").SizeChanged+=FitReplyCard;
            ShowQuestion();
        }
        void FitReplyCard(object sender,SizeChangedEventArgs e)
        {
            Get<ContentControl>("ReplyHost").MaxHeight=Math.Max(166,Get<DockPanel>("MainChat").ActualHeight-85);
        }
        void ClearQuestions()
        {
            if(pendingQuestions.Count==0 && questionThread==null && Get<ContentControl>("ReplyHost").Content==null)return;
            CancelReplyVoice();
            pendingQuestions.Clear();
            Get<DockPanel>("MainChat").SizeChanged-=FitReplyCard;
            var host=Get<ContentControl>("ReplyHost");
            host.Visibility=Visibility.Collapsed;
            host.Content=null;
            if(InlinePrompt.Owner!=null && !String.IsNullOrEmpty(questionThread))
                InlinePrompt.Owner.LocalRequest(questionThread,null,null);
            questionThread=null;
            if(!closed && !Archived)UpdateExternal();
        }
        void ShowQuestion()
        {
            var batch=pendingQuestions.Peek();
            var q=batch.Questions[batch.Index];
            var host=Get<ContentControl>("ReplyHost");
            Border card;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("ReplyCard.xaml"))
                card=(Border)XamlReader.Load(stream);
            if(batch.Questions.Length>1)
                ((TextBlock)card.FindName("ReplyTitle")).Text="问题  "+(batch.Index+1)+" / "+batch.Questions.Length;
            string question=Conversation.Str(q,"question");
            if(InlinePrompt.Owner!=null && !String.IsNullOrEmpty(questionThread))
                InlinePrompt.Owner.LocalRequest(questionThread,Store.QuestionRequest(question),Get<TextBlock>("Heading").Text,dir);
            ((TextBlock)card.FindName("ReplyQuestion")).Text=question;
            var box=(TextBox)card.FindName("ReplyText");
            var pause=(Button)card.FindName("PauseReply");
            if(Busy && saveSessionPause!=null && !ExternalReadOnly && !Archived)
            {
                pause.Visibility=Visibility.Visible;
                pause.Click+=(s,e)=>{
                    if(host.Content!=card || !Busy)return;
                    try{PauseConversation();}catch(Exception ex){ChatError(ex,"暂停失败");}
                };
            }
            var send=(Button)card.FindName("SendReply");
            var hint=(TextBlock)card.FindName("ReplyHint");
            Action<string,bool> respond=(value,close)=>{
                if(host.Content!=card || conversation!=null && conversation.Stopping)return;
                CancelReplyVoice();
                if(!String.IsNullOrWhiteSpace(value))
                {
                    batch.Answers[Conversation.Str(q,"id")]=new {answers=new[]{value}};
                    batch.History.Add(new {question=question,answer=value});
                    batch.SavedAnswers.Add(question+"\n已填写　"+value);
                }
                if(!close && ++batch.Index<batch.Questions.Length){ShowQuestion();return;}
                pendingQuestions.Dequeue();
                if(pendingQuestions.Count==0)ClearQuestions();
                else ShowQuestion();
                batch.Send(new {answers=batch.Answers});
                if(!closed && batch.History.Count>0)
                    Add("你","reply/"+Guid.NewGuid().ToString("N"),"<send_user_message_question_reply>"+
                        new JavaScriptSerializer().Serialize(batch.History)+"</send_user_message_question_reply>");
            };
            var choices=(StackPanel)card.FindName("ReplyOptions");
            foreach(var opt in QuestionItems(q,"options"))
            {
                string label=Conversation.Str(opt,"label");
                if(String.IsNullOrWhiteSpace(label))continue;
                var row=new DockPanel();
                row.Children.Add(new Border{Width=20,Height=20,CornerRadius=new CornerRadius(4),BorderThickness=new Thickness(1),
                    BorderBrush=InkBrush("#E1E2E3"),Background=InkBrush("#F2F3F4"),Margin=new Thickness(0,0,8,0),
                    Child=new TextBlock{Text=(choices.Children.Count+1).ToString(),FontSize=12,FontWeight=FontWeights.SemiBold,
                        Foreground=InkBrush("#888A8B"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}});
                var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,-1.75,0,1.75)};
                text.Children.Add(new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,LineHeight=20,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,FontWeight=FontWeights.Medium});
                string description=Conversation.Str(opt,"description");
                if(!String.IsNullOrWhiteSpace(description) && description!=label)
                    text.Children.Add(new TextBlock{Text=description,FontSize=12,Foreground=InkBrush("#6A6B6D"),TextWrapping=TextWrapping.Wrap});
                row.Children.Add(text);
                var option=new Button{Content=row,Style=(Style)card.FindResource("ReplyOption")};
                System.Windows.Automation.AutomationProperties.SetName(option,label);
                option.Click+=(s,e)=>respond(label,false);
                choices.Children.Add(option);
            }
            box.TextChanged+=(s,e)=>{
                hint.Visibility=box.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
                send.IsEnabled=!String.IsNullOrWhiteSpace(box.Text);
            };
            send.Click+=(s,e)=>respond(box.Text.Trim(),false);
            ((Button)card.FindName("SkipReply")).Click+=(s,e)=>respond(null,false);
            ((Button)card.FindName("CloseReply")).Click+=(s,e)=>respond(null,true);
            ((Button)card.FindName("ReplyMic")).Click+=(s,e)=>ListenForReply(card,box);
            card.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;respond(null,true);}
                if(box.IsKeyboardFocused && e.Key==Key.Enter && (Keyboard.Modifiers&ModifierKeys.Shift)==0)
                {
                    e.Handled=true;
                    if(send.IsEnabled)respond(box.Text.Trim(),false);
                }
            };
            FitReplyCard(null,null);
            Get<StackPanel>("ComposerArea").Visibility=Visibility.Collapsed;
            host.Content=card;
            host.Visibility=Visibility.Visible;
            card.Loaded+=(s,e)=>{if(card.IsVisible && host.Content==card && Root.IsKeyboardFocusWithin)box.Focus();};
        }

        void CancelReplyVoice()
        {
            var current=replyVoice;
            replyVoice=null;
            if(current!=null)current.Cancel();
        }
        async void ListenForReply(Border card,TextBox box)
        {
            if(replyVoice!=null){replyVoice.Cancel();return;}
            if(!AllowVoice() || !card.IsVisible || closed)return;
            var mic=(Button)card.FindName("ReplyMic");
            var icon=(FrameworkElement)card.FindName("ReplyMicShape");
            var stop=(Border)card.FindName("ReplyStop");
            using(var capture=new CancellationTokenSource())
            using(var recognize=new CancellationTokenSource())
            {
                try
                {
                    replyVoice=capture;
                    icon.Visibility=Visibility.Collapsed;
                    stop.Visibility=Visibility.Visible;
                    mic.ToolTip="停止录音并转写";
                    var clip=await Task.Run(()=>VoiceRecording.Capture(capture.Token,level=>{}));
                    if(replyVoice!=capture)return;
                    replyVoice=recognize;
                    mic.IsEnabled=false;
                    string words=await Task.Run(()=>VoiceRecording.Transcribe(clip,recognize.Token));
                    if(replyVoice!=recognize)return;
                    if(String.IsNullOrWhiteSpace(words))throw new InvalidOperationException("未返回转写文本，请重试。");
                    box.SelectedText=words;
                    box.CaretIndex=box.SelectionStart+box.SelectionLength;
                    box.Focus();
                }
                catch(Exception ex)
                {
                    if(replyVoice==capture || replyVoice==recognize)ChatError(ex,"语音输入失败");
                }
                finally
                {
                    if(replyVoice==capture || replyVoice==recognize)replyVoice=null;
                    mic.IsEnabled=true;
                    mic.ToolTip="语音输入";
                    icon.Visibility=Visibility.Visible;
                    stop.Visibility=Visibility.Collapsed;
                }
            }
        }
    }
}
