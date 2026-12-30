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
#if TEST
        internal Func<string,bool> ExitChoice;
#endif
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
            board.SaveBeforeExit();
            var tasks=board.CurrentJobs();
            bool pending=ChatView.HasUntrackedWork || tasks.Length==0 && (board.Busy || board.CheckingWorktrees || ChatView.AnyBusy);
            if(tasks.Length>0 || pending)
            {
                Expand();
                var answer=board.AskSaveAndExit(tasks,pending);
                if(answer=="minimize"){SavePanel();Window.WindowState=WindowState.Minimized;return false;}
                if(answer!="save")return false;
            }
            if(!ChatView.CanCloseEditors())return false;
            // 确认框显示期间仍可能收到会话回执。退出前再同步一次最新状态。
            if(!board.SaveBeforeExit() && !InlinePrompt.Ask("部分进度保存失败，仍要退出？",
                "已保存的工作流可以继续。最新未保存的进度可能丢失，请检查本地存储或返回重试。",null,"仍然退出","返回",danger:true))return false;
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
            // 结束会话通知可能先于窗口关闭。先落盘，再让用户决定是否继续关机。
            bool saved=board==null || board.SaveBeforeExit();
            bool untracked=ChatView.HasUntrackedWork || ChatView.UnsavedEditors;
            if(saved && !untracked && !ChatView.AnyBusy && (board==null ||
                board.CurrentJobs().Length==0 && !board.Busy && !board.CheckingWorktrees))return true;
            string message=(saved?"工作流进度已保存。":"部分进度保存失败，最新进度可能丢失。")+
                (untracked?"未保存的编辑或附件可能丢失。":"")+
                "\n下次启动可从「工作流」继续已保存的任务。是否退出任务中心并继续系统操作？";
#if TEST
            if(ExitChoice!=null)return ExitChoice(message);
#endif
            if(MessageBox.Show(Window,message,"Codex 任务中心 · 关机、重启或注销",MessageBoxButton.YesNo,
                MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return false;
            if(board!=null)board.SaveBeforeExit();
            return true;
        }
        void OnSessionEnding(object sender,SessionEndingCancelEventArgs args)
        {
            ClearExitReason();
            if(closed || CanEndSession())return;
            args.Cancel=true;
            const string reason="已选择保留任务中心。可在工作流中查看进度。";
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
