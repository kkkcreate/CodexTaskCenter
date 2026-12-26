using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal Action<ChatView,Entry> ForkOpened;
        string writerClient;
        bool WriterIsDesktop {get{return writerClient!=null?writerClient=="ChatGPT":source!=null && source.FromChatGPT;}}
        internal bool ExternalReadOnly {get{return !Archived && (writerClient!=null || (source!=null && !source.Owned));}}
        Task<string> writerCheck;
        async Task<bool> CheckWriter()
        {
            var id=thread;
            if(closed || Archived || conversation!=null || ExternalRunning || (source!=null && !source.Owned) || id==null)return false;
            var check=writerCheck??(writerCheck=Task.Run(()=>ThreadWriter.Client(id)));
            var client=await check;
            if(writerCheck==check)writerCheck=null;
            if(closed || Archived || thread!=id || conversation!=null || (source!=null && !source.Owned))return false;
            SetWriter(client);
            return client!=null;
        }
        void SetWriter(string client)
        {
            if(writerClient==client)return;
            writerClient=client;
            UpdateComposer();
            if(!ExternalReadOnly)
                foreach(var item in messages.Values)if(item.Edit!=null)item.Edit.Visibility=Visibility.Visible;
        }
        bool externalBusy;
        const string ViewOnly="此对话仅供查看。创建聊天分支后可在这里继续。";

        void SetupExternal()
        {
            var bar=Get<Border>("ExternalBar");
            bar.SizeChanged+=(s,e)=>{
                bool compact=bar.ActualWidth<615;
                var actions=Get<WrapPanel>("ExternalActions");
                Grid.SetRow(actions,compact?1:0);
                Grid.SetColumn(actions,compact?0:1);
                actions.Margin=new Thickness(0,compact?8:0,0,0);
                Get<Border>("ExternalDivider").Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            };
            Btn("ExternalOpen").Click+=(s,e)=>{if(ExternalReadOnly && WriterIsDesktop)OpenNative(false);};
            Root.IsVisibleChanged+=async(s,e)=>{if(Root.IsVisible && !sending)await CheckWriter();};
            Btn("ExternalRetry").Click+=(s,e)=>CheckExternal(false);
            Btn("ExternalFork").Click+=(s,e)=>CheckExternal(true);
        }
        void UpdateExternal()
        {
            var bar=Get<Border>("ExternalBar");
            if(Archived){bar.Visibility=Visibility.Collapsed;return;}
            bool locked=ExternalReadOnly;
            Get<StackPanel>("ComposerArea").Visibility=locked?Visibility.Collapsed:Visibility.Visible;
            bool wasLocked=bar.Visibility==Visibility.Visible;
            bar.Visibility=locked?Visibility.Visible:Visibility.Collapsed;
            if(!locked && !wasLocked)return;
            bool desktop=Conversation.Desktop;
            Btn("Open").Visibility=!locked && desktop && thread!=null?Visibility.Visible:Visibility.Collapsed;
            if(!locked)return;
            if(!wasLocked)
            {
                StopMic();CloseQuickFiles();
                if(cancelInline!=null)cancelInline();
                foreach(var item in messages.Values)if(item.Edit!=null)item.Edit.Visibility=Visibility.Collapsed;
                Get<TextBlock>("ExternalNote").Text=ViewOnly;
            }
            Get<TextBlock>("ExternalTitle").Text=writerClient!=null?writerClient+" 正在占用此会话":WriterIsDesktop?"已在 ChatGPT 打开":"已在另一个应用中打开";
            if(writerClient!=null && !externalBusy)Get<TextBlock>("ExternalNote").Text=WriterNote();
            Btn("ExternalOpen").Visibility=WriterIsDesktop && desktop?Visibility.Visible:Visibility.Collapsed;
        }
        string WriterNote()
        {
            string hint=writerClient=="ChatGPT"?"若持续占用，可等任务结束后退出 ChatGPT 再重试。":"占用解除后可继续原对话，或创建分支接着聊。";
            return (!String.IsNullOrEmpty(Draft) || HasFiles?"草稿已保留。":"")+hint;
        }
        async void CheckExternal(bool fork)
        {
            if(!ExternalReadOnly || externalBusy || closed)return;
            string parent=thread,folder=dir;
            var origin=source;
            var note=Get<TextBlock>("ExternalNote");
            externalBusy=true;
            Btn("ExternalFork").IsEnabled=Btn("ExternalRetry").IsEnabled=false;
            note.Text=fork?"正在创建聊天分支…":"正在重新检查会话…";
            try
            {
                if(!fork)
                {
                    if(writerClient!=null)
                    {
                        await CheckWriter();
                        if(closed || Archived || thread!=parent)return;
                        if(writerClient!=null)note.Text="仍在占用中。"+WriterNote();
                        else if(!ExternalReadOnly)input.Focus();
                        return;
                    }
                    // 空闲不代表来源发生变化。只有本机索引确认归属后才允许发送。
                    string client=await Task.Run(()=>Store.Originator(parent));
                    if(closed || Archived || thread!=parent || !ExternalReadOnly)return;
                    if(!String.IsNullOrEmpty(client))source.Originator=client;
                    source.Owned=client=="codex_task_center" || Store.IsOwned(parent);
                    historyKey=null;RefreshHistory();UpdateComposer();
                    note.Text="已重新检查，原对话仍为只读。";
                    return;
                }
                if(ForkOpened==null || !Directory.Exists(folder))throw new IOException("原工作目录不可用，无法创建聊天分支。");
                string id=await Task.Run(()=>SharedServer.Fork(parent,folder));
                if(closed || Archived)return;
                note.Text="已创建聊天分支，可在会话列表中继续。";
                ForkOpened(this,new Entry{Id=id,Title="分支 · "+(origin==null?Get<TextBlock>("Heading").Text:origin.Title),DirectoryPath=folder,
                    Project=origin==null?Path.GetFileName(folder):origin.Project,Owned=true,Status="completed",Updated=Store.Now,Issue=origin==null?null:origin.Issue});
            }
            catch(Exception ex){if(!closed){note.Text=writerClient!=null?WriterNote():ViewOnly;ChatError(ex,fork?"创建聊天分支失败":"检查会话失败");}}
            finally
            {
                externalBusy=false;
                if(!closed)Btn("ExternalFork").IsEnabled=Btn("ExternalRetry").IsEnabled=true;
            }
        }
    }

    sealed partial class JiraBoard
    {
        void OpenFork(ChatView original,Entry branch)
        {
            if(closed)return;
            if(!latest.Any(e=>e.Id==branch.Id))latest.Insert(0,branch);
            if(current!=original){Rebuild();return;}
            if(selected!=null && client!=null)
            {
                branch.Issue=new IssueLink{Scope=client.Scope,Key=selected.Key,Summary=selected.Summary};
                prefs.IssueChats[branch.Id]=branch.Issue;
                prefs.Save(prefsFile);
                workspace=null;
                MountWork(null,selected,branch);
                UpdateActions();Rebuild();
            }
            else{Reset();Module("Chats");ShowThread(branch);}
        }
    }
}
