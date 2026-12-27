using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Speech.Recognition;
using System.Text;
using System.Threading;

namespace TaskCenter
{
    // 每次录音独占一个波形输入设备。驱动只写入已准备的缓冲区，录音和转写均不落盘。
    static class VoiceRecording
    {
        const int Rate=16000, BufferBytes=1600, HeaderDone=1;
        const int MaxBytes=Rate*2*120;
        [StructLayout(LayoutKind.Sequential,Pack=2)]
        struct Format
        {
            public ushort Type,Channels;
            public uint SamplesPerSecond,BytesPerSecond;
            public ushort Align,Bits,Extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Header
        {
            public IntPtr Data;
            public int Length,Recorded;
            public IntPtr User;
            public int Flags,Loops;
            public IntPtr Next,Reserved;
        }
        [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr device,uint id,ref Format format,IntPtr notify,IntPtr context,uint flags);
        [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern int waveInStart(IntPtr device);
        [DllImport("winmm.dll")] static extern int waveInReset(IntPtr device);
        [DllImport("winmm.dll")] static extern int waveInClose(IntPtr device);
        [DllImport("winmm.dll",CharSet=CharSet.Unicode)] static extern int waveInGetErrorText(int code,StringBuilder message,int size);

        static void Ensure(int code)
        {
            if(code==0)return;
            var text=new StringBuilder(256);
            waveInGetErrorText(code,text,text.Capacity);
            throw new IOException("无法使用麦克风。"+text+" ("+code+") 请检查默认输入设备及 Windows 麦克风隐私设置。");
        }

        internal static byte[] Capture(CancellationToken stop,Action<int> level)
        {
            var format=new Format{Type=1,Channels=1,SamplesPerSecond=Rate,BytesPerSecond=Rate*2,Align=2,Bits=16};
            var slots=new IntPtr[6];
            int size=Marshal.SizeOf(typeof(Header)),prepared=0;
            var data=new byte[BufferBytes];
            using(var ready=new AutoResetEvent(false))
            using(var audio=new MemoryStream())
            {
                IntPtr device;
                stop.ThrowIfCancellationRequested();
                Ensure(waveInOpen(out device,UInt32.MaxValue,ref format,ready.SafeWaitHandle.DangerousGetHandle(),IntPtr.Zero,0x50000));
                try
                {
                    for(int i=0;i<slots.Length;i++)
                    {
                        slots[i]=Marshal.AllocHGlobal(size+BufferBytes);
                        Marshal.StructureToPtr(new Header{Data=IntPtr.Add(slots[i],size),Length=BufferBytes},slots[i],false);
                        Ensure(waveInPrepareHeader(device,slots[i],size));
                        prepared++;
                        Ensure(waveInAddBuffer(device,slots[i],size));
                    }
                    Ensure(waveInStart(device));
                    var handles=new WaitHandle[]{stop.WaitHandle,ready};
                    int next=0,pending=slots.Length;
                    bool ending=false;
                    while(audio.Length<MaxBytes)
                    {
                        if(!ending && stop.IsCancellationRequested)
                        {
                            Ensure(waveInReset(device));
                            ending=true;
                        }
                        var ptr=slots[next];
                        var head=(Header)Marshal.PtrToStructure(ptr,typeof(Header));
                        if((head.Flags&HeaderDone)==0)
                        {
                            if(ending)break;
                            if(WaitHandle.WaitAny(handles,4000)==WaitHandle.WaitTimeout)
                                throw new IOException("麦克风没有返回音频，请检查输入设备和录音权限。");
                            continue;
                        }
                        if(head.Recorded>0)
                        {
                            Marshal.Copy(head.Data,data,0,head.Recorded);
                            audio.Write(data,0,head.Recorded);
                            int peak=0;
                            for(int j=0;j+1<head.Recorded;j+=2)peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(data,j)));
                            level(peak);
                        }
                        if(ending)
                        {
                            if(--pending==0)break;
                        }
                        else Ensure(waveInAddBuffer(device,ptr,size));
                        next=(next+1)%slots.Length;
                    }
                    return Wave(audio.ToArray());
                }
                finally
                {
                    waveInReset(device);
                    for(int i=0;i<slots.Length;i++)
                    {
                        if(i<prepared)waveInUnprepareHeader(device,slots[i],size);
                        if(slots[i]!=IntPtr.Zero)Marshal.FreeHGlobal(slots[i]);
                    }
                    waveInClose(device);
                }
            }
        }

        internal static byte[] Wave(byte[] pcm)
        {
            using(var buffer=new MemoryStream())
            using(var writer=new BinaryWriter(buffer))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36+pcm.Length);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);writer.Write((short)1);writer.Write((short)1);
                writer.Write(Rate);writer.Write(Rate*2);writer.Write((short)2);writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(pcm.Length);writer.Write(pcm);
                return buffer.ToArray();
            }
        }

        internal static string Transcribe(byte[] wave,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(wave.Length<44+Rate/2)return "";
            var installed=SpeechRecognitionEngine.InstalledRecognizers();
            var recognizer=installed.FirstOrDefault(x=>x.Culture.Name=="zh-CN") ??
                installed.FirstOrDefault(x=>x.Culture.Name.StartsWith("zh")) ??
                installed.FirstOrDefault(x=>x.Culture.Equals(System.Globalization.CultureInfo.CurrentUICulture));
            if(recognizer==null)throw new InvalidOperationException("未安装本地语音识别组件，请在 Windows 语言设置中安装中文语音识别。");
            using(var stream=new MemoryStream(wave,false))
            using(var engine=new SpeechRecognitionEngine(recognizer))
            {
                var result=new StringBuilder();
                var done=new System.Threading.Tasks.TaskCompletionSource<string>();
                engine.LoadGrammar(new DictationGrammar());
                engine.SetInputToWaveStream(stream);
                engine.SpeechRecognized+=(s,e)=>{
                    string phrase=e.Result.Text.Trim();
                    if(phrase.Length==0)return;
                    if(result.Length>0 && !recognizer.Culture.Name.StartsWith("zh"))result.Append(' ');
                    result.Append(phrase);
                };
                engine.RecognizeCompleted+=(s,e)=>{
                    if(e.Error!=null)done.TrySetException(e.Error);
                    else done.TrySetResult(result.ToString());
                };
                engine.RecognizeAsync(RecognizeMode.Multiple);
                try
                {
                    if(!done.Task.Wait(90000,token))throw new TimeoutException("语音识别超时，请重试。");
                    return done.Task.Result;
                }
                finally{if(!done.Task.IsCompleted)engine.RecognizeAsyncCancel();}
            }
        }
    }
}
