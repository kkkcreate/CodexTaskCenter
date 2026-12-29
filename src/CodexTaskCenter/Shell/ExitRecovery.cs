using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TaskCenter
{
    sealed partial class Panel
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool ShutdownBlockReasonCreate(IntPtr window,string reason);
        [DllImport("user32.dll")]
        static extern bool ShutdownBlockReasonDestroy(IntPtr window);
        bool systemExit,postponed;
        HwndSource exitSource;
        internal void RequestQuit()
        {
            if(closed || exiting || InlinePrompt.Active)return;
            exiting=true;
            try{Window.Close();}finally{exiting=false;}
        }
        bool ApproveExit()
        {
            if(board==null)return ChatView.CanCloseEditors();
            var tasks=board.CurrentJobs();
            if(ChatView.HasUntrackedWork || (board.Busy || board.CheckingWorktrees || ChatView.AnyBusy) && tasks.Length==0)
            {
                Expand();board.ReportResult("仍有操作或附件尚未保存，请先等待完成或撤回排队消息。",true);
                return false;
            }
            if(tasks.Length>0)
            {
                Expand();
                var answer=board.AskSaveAndExit(tasks);
                if(answer=="minimize"){SavePanel();Window.WindowState=WindowState.Minimized;return false;}
                if(answer!="save")return false;
            }
            if(!ChatView.CanCloseEditors())return false;
            // 确认框显示期间仍可能收到会话回执。退出前再同步一次最新状态。
            if(ChatView.HasUntrackedWork || !board.SaveBeforeExit())
            {
                Expand();board.ReportResult("未能完整保存工作进度，已取消退出。请先检查未发送的附件和本地存储。",true);
                return false;
            }
            board.ExitingForRecovery=true;
            return true;
        }
        void TrackWindowsExit()
        {
            if(Application.Current==null || testBook!=null)return;
            Application.Current.SessionEnding+=OnSessionEnding;
            Window.SourceInitialized+=(s,e)=>AttachExitSource();
            AttachExitSource();
        }
        void AttachExitSource()
        {
            if(exitSource!=null)return;
            exitSource=PresentationSource.FromVisual(Window) as HwndSource;
            if(exitSource!=null)exitSource.AddHook(EndSession);
        }
        void ClearExitReason()
        {
            if(postponed && exitSource!=null && !exitSource.IsDisposed)ShutdownBlockReasonDestroy(exitSource.Handle);
            postponed=false;
        }
        void StopTrackingExit()
        {
            if(Application.Current!=null)Application.Current.SessionEnding-=OnSessionEnding;
            ClearExitReason();
            if(exitSource!=null && !exitSource.IsDisposed)exitSource.RemoveHook(EndSession);
        }
        internal bool CanEndSession()
        {
            // 已经在各个步骤保存过，关机时不连接网络，也不在系统回调里显示模态窗。
            bool saved=board==null || board.SaveBeforeExit();
            return saved && !ChatView.UnsavedEditors && !ChatView.HasUntrackedWork;
        }
        void OnSessionEnding(object sender,SessionEndingCancelEventArgs args)
        {
            ClearExitReason();
            if(closed || CanEndSession())return;
            args.Cancel=true;
            const string reason="任务中心还有未保存的进度、文件或附件。请先返回处理。";
            if(exitSource!=null && !exitSource.IsDisposed)postponed=ShutdownBlockReasonCreate(exitSource.Handle,reason);
            Window.Dispatcher.BeginInvoke(new Action(()=>{
                if(!closed && board!=null){Expand();board.ReportResult(reason,true);}
            }));
        }
        IntPtr EndSession(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            // 系统也可能被另一个程序取消关机。只有最终结束通知才停止后续操作。
            if(msg==0x0016)
            {
                systemExit=wParam!=IntPtr.Zero;
                if(board!=null)board.ExitingForRecovery=systemExit;
                ClearExitReason();
            }
            return IntPtr.Zero;
        }
    }
}
