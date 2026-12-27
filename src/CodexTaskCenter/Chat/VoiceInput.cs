using System;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        static bool microphoneAllowed;
        CancellationTokenSource voiceWork;
        byte[] voiceClip;
        SoundPlayer voicePlayer;
        bool capturing;

        void SetupVoice()
        {
            Btn("Mic").Click+=(s,e)=>Listen();
            Btn("Voice").Click+=(s,e)=>Listen();
            Btn("VoiceCancel").Click+=(s,e)=>{StopMic();input.Focus();};
            Btn("VoiceFinish").Click+=(s,e)=>{
                if(!capturing || voiceWork==null)return;
                Btn("VoiceFinish").IsEnabled=false;
                voiceWork.Cancel();
            };
            Btn("VoiceDismiss").Click+=(s,e)=>StopMic();
            Btn("VoiceRetry").Click+=async(s,e)=>{
                if(voiceClip==null)Listen();
                else await InsertRecording(voiceClip);
            };
            Btn("VoiceReplay").Click+=(s,e)=>{
                try
                {
                    if(voiceClip==null)
                    {
                        Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone"){UseShellExecute=true});
                        return;
                    }
                    StopReplay();
                    voicePlayer=new SoundPlayer(new MemoryStream(voiceClip,false));
                    voicePlayer.Play();
                }
                catch(Exception ex){ChatError(ex,"无法打开录音或麦克风设置");}
            };
            Root.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape && voiceWork!=null){e.Handled=true;StopMic();input.Focus();}
            };
        }

        void StopReplay()
        {
            if(voicePlayer==null)return;
            voicePlayer.Stop();voicePlayer.Dispose();voicePlayer=null;
        }
        void StopMic()
        {
            if(voiceWork!=null){voiceWork.Cancel();voiceWork=null;}
            StopReplay();
            voiceClip=null;
            capturing=false;
            Get<Border>("VoiceNotice").Visibility=Visibility.Collapsed;
            Get<DockPanel>("VoiceTools").Visibility=Visibility.Collapsed;
            Get<Grid>("ComposerTools").Visibility=Visibility.Visible;
            Get<Canvas>("Waveform").Children.Clear();
        }
        void VoiceFailed(string message,byte[] clip)
        {
            StopMic();
            voiceClip=clip;
            Get<TextBlock>("VoiceReason").Text=message;
            Btn("VoiceReplay").Content=clip==null?"麦克风设置":"查看录音";
            Get<Border>("VoiceNotice").Visibility=Visibility.Visible;
        }
        void StartVoice(CancellationTokenSource request,bool record)
        {
            StopMic();
            voiceWork=request;
            capturing=record;
            Get<Grid>("ComposerTools").Visibility=Visibility.Collapsed;
            Get<DockPanel>("VoiceTools").Visibility=Visibility.Visible;
            Btn("VoiceFinish").Visibility=record?Visibility.Visible:Visibility.Collapsed;
            Btn("VoiceFinish").IsEnabled=record;
            Get<TextBlock>("VoiceStatus").Text=record?"录音中  0:00":"正在转写…";
        }
        void RenderLevel(int peak,int seconds)
        {
            var graph=Get<Canvas>("Waveform");
            int count=Math.Max(1,(int)(graph.ActualWidth/5));
            while(graph.Children.Count>count)graph.Children.RemoveAt(0);
            while(graph.Children.Count<count)
            {
                var mark=new Border{Width=2,Height=2,CornerRadius=new CornerRadius(1),Background=Shade(215)};
                Canvas.SetLeft(mark,5*graph.Children.Count);
                graph.Children.Add(mark);
            }
            for(int i=0;i<count;i++)
            {
                var mark=(Border)graph.Children[i];
                mark.Height=i==count-1?2+Math.Min(20,Math.Sqrt(peak)*.16):((Border)graph.Children[i+1]).Height;
                mark.Opacity=mark.Height>3?1:.34;
                mark.Background=Brushes.Gray;
                Canvas.SetTop(mark,12-mark.Height/2);
            }
            Get<TextBlock>("VoiceStatus").Text="录音中  "+seconds/60+":"+(seconds%60).ToString("00");
        }
        static bool AllowVoice()
        {
            if(!microphoneAllowed)
                microphoneAllowed=InlinePrompt.Ask("允许任务中心使用麦克风？",
                    "录音仅用于本机语音识别，每次最多 2 分钟。停止后文字会插入草稿，需自行发送。取消录音或关闭提示会清除音频。",null,"允许录音","不允许");
            return microphoneAllowed;
        }
        async void Listen()
        {
            if(voiceWork!=null || input.IsReadOnly || closed)return;
            if(!AllowVoice() || closed || !Root.IsVisible || input.IsReadOnly)return;
            using(var request=new CancellationTokenSource())
            {
                StartVoice(request,true);
                var elapsed=Stopwatch.StartNew();
                var levels=new Progress<int>(peak=>{
                    if(voiceWork==request)RenderLevel(peak,(int)elapsed.Elapsed.TotalSeconds);
                });
                try
                {
                    var clip=await Task.Run(()=>VoiceRecording.Capture(request.Token,((IProgress<int>)levels).Report));
                    if(voiceWork==request)await InsertRecording(clip);
                }
                catch(Exception ex){if(voiceWork==request)VoiceFailed(ex.GetBaseException().Message,null);}
            }
        }
        async Task InsertRecording(byte[] clip)
        {
            using(var request=new CancellationTokenSource())
            {
                StartVoice(request,false);
                try
                {
                    string words=await Task.Run(()=>VoiceRecording.Transcribe(clip,request.Token));
                    if(voiceWork!=request || closed)return;
                    if(String.IsNullOrWhiteSpace(words)){VoiceFailed("未返回转写文本，请检查录音后重试。",clip);return;}
                    if(input.IsReadOnly){VoiceFailed("当前对话无法输入，请稍后重试。",clip);return;}
                    // 保留已有草稿和文件引用，即使录音期间用户改变了选区也不覆盖它。
                    var insert=new TextRange(input.Selection.End,input.Selection.End);
                    insert.Text=words;
                    input.CaretPosition=insert.End;
                    StopMic();
                    input.Focus();
                }
                catch(Exception ex){if(voiceWork==request)VoiceFailed("转写失败，"+ex.GetBaseException().Message,clip);}
            }
        }
    }
}
