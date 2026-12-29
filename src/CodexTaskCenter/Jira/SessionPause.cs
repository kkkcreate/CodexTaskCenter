using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    // 只以原线程和轮次定位暂停。问题与草稿绑定当前 Windows 用户，不保存请求句柄或任何授权结果。
    sealed class PausedInput
    {
        public string Draft,Question,Reply;
    }

    sealed class SessionPause
    {
        public string Turn,Request,ProtectedInput;
        public long Saved;
        public bool Confirmed,Dismissed;
        byte[] Context(string thread){return Encoding.UTF8.GetBytes("TaskCenter/Pause/"+thread+"/"+Turn);}
        internal void Protect(string thread,PausedInput input)
        {
            var text=new JavaScriptSerializer().Serialize(input);
            ProtectedInput=Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text),Context(thread),DataProtectionScope.CurrentUser));
        }
        internal PausedInput Read(string thread)
        {
            if(String.IsNullOrEmpty(ProtectedInput))return new PausedInput();
            var bytes=ProtectedData.Unprotect(Convert.FromBase64String(ProtectedInput),Context(thread),DataProtectionScope.CurrentUser);
            return new JavaScriptSerializer().Deserialize<PausedInput>(Encoding.UTF8.GetString(bytes));
        }
        internal static bool NeedsReply(string request)
        {
            return !String.IsNullOrWhiteSpace(request) && request!="可能需要回复";
        }
    }

    sealed partial class JiraBoard
    {
        void SaveSessionPause(string thread,SessionPause pause)
        {
            if(closed || String.IsNullOrEmpty(thread))return;
            if(pause==null)prefs.Pauses.Remove(thread);
            else prefs.Pauses[thread]=pause;
            signature=null;
            prefs.Save(prefsFile);
            if(!ExitingForRecovery)RefreshSessions();
        }
        internal void SyncPauses(IEnumerable<Entry> entries)
        {
            if(closed || ExitingForRecovery || prefs.Pauses.Count==0)return;
            bool changed=false;
            foreach(var entry in entries)
            {
                SessionPause pause;
                if(String.IsNullOrEmpty(entry.Id) || !prefs.Pauses.TryGetValue(entry.Id,out pause))continue;
                if(entry.Turn!=pause.Turn)
                {
                    // 上次轮询可能晚于停止回执返回，不能用旧轮次抹掉刚保存的暂停。
                    if(String.IsNullOrEmpty(entry.Turn) || entry.Start<pause.Saved)continue;
                }
                else if(entry.Status=="interrupted")
                {
                    if(!pause.Confirmed && entry.Owned && !entry.FromChatGPT){pause.Confirmed=true;changed=true;}
                    continue;
                }
                else if(entry.Status!="failed" && entry.Status!="completed")continue;
                prefs.Pauses.Remove(entry.Id);changed=true;
            }
            if(!changed)return;
            signature=null;
            try{prefs.Save(prefsFile);}catch(Exception ex){ReportError("更新暂停状态失败",ex);}
        }
        SessionPause SessionPauseFor(Entry entry)
        {
            if(!prefs.Paused(entry))return null;
            IssueReview review;
            if(prefs.ThreadReviews.TryGetValue(entry.Id,out review) && review!=null && review.Matches(entry.Id,entry.Turn) &&
                (review.Pending || review.AwaitDeployment || review.AwaitOnline || Deploying(review)))return null;
            return prefs.Pauses[entry.Id];
        }
        FrameworkElement PauseBadge(bool secondary,bool compact)
        {
            var ink=Ink("#536E90");
            var row=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,UseLayoutRounding=false};
            row.Children.Add(new System.Windows.Shapes.Path{Data=ActionIcons.Resume,Fill=ink,Width=16,Height=16,Stretch=Stretch.None,
                VerticalAlignment=VerticalAlignment.Center});
            var text=new TextBlock{Text="已暂停",FontSize=secondary?11:12,Foreground=ink,Margin=new Thickness(3,0,0,0),VerticalAlignment=VerticalAlignment.Center};
            if(!compact)row.Children.Add(text);
            var badge=new Border{Child=row,CornerRadius=new CornerRadius(5),Height=18,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5,0,0,0),
                Background=secondary?Brushes.Transparent:Ink("#E9EFF6"),Padding=new Thickness(secondary || compact?0:6,0,secondary || compact?0:6,0),
                ToolTip=secondary?"已暂停，原请求仍需你处理":"已暂停，打开原对话可继续"};
            System.Windows.Automation.AutomationProperties.SetName(badge,"已暂停");
            if(secondary && !compact)
            {
                // 同一帧先调整列宽再重建列表时，边栏的实际宽度仍是旧值。首次布局直接取新列宽。
                var side=UI<FrameworkElement>("Sidebar");
                var column=UI<ColumnDefinition>("SideWidth");
                Action<double> update=width=>text.Visibility=width>254?Visibility.Visible:Visibility.Collapsed;
                SizeChangedEventHandler resize=(s,e)=>update(e.NewSize.Width);
                badge.Loaded+=(s,e)=>{side.SizeChanged+=resize;update(side.ActualWidth);};
                badge.Unloaded+=(s,e)=>side.SizeChanged-=resize;
                update(column.Width.IsAbsolute?column.Width.Value:side.ActualWidth);
            }
            return badge;
        }
        FrameworkElement PausedRequestBadge(Border original,bool compact)
        {
            var row=new StackPanel{Orientation=Orientation.Horizontal};
            row.Children.Add(PauseBadge(true,compact));row.Children.Add(original);
            return row;
        }
        void RemovePaused(Entry entry,SessionPause pause)
        {
            if(closed || SessionPauseFor(entry)!=pause || !InlinePrompt.ConfirmRemoval("将已暂停的会话移出草稿？",
                "仅移除暂停标记。原对话、已发送的消息和正在编辑的内容都会保留。","移出草稿"))return;
            if(closed || SessionPauseFor(entry)!=pause || !latest.Any(e=>e.Id==entry.Id && SessionPauseFor(e)==pause))return;
            try
            {
                var views=chats.Values.Distinct().SelectMany(v=>v.RecoveryViews()).Where(v=>v.ThreadId==entry.Id).ToArray();
                foreach(var view in views)view.FlushPausedDraft();
                // 移出只取消标记。尚未发送的正文仍与原会话关联，重启后也可从历史找回。
                pause.Dismissed=!String.IsNullOrWhiteSpace(pause.Read(entry.Id).Draft);
                SaveSessionPause(entry.Id,pause.Dismissed?pause:null);
                if(!pause.Dismissed)foreach(var view in views)view.DetachPause();
            }
            catch(Exception ex)
            {
                pause.Dismissed=false;prefs.Pauses[entry.Id]=pause;
                ReportError("移出草稿失败",ex);
            }
        }
    }
}
