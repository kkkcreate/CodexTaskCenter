using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        bool scanningTrees;
        string sweepSummary;
        readonly List<string> sweepReport=new List<string>();

        // 只在界面线程核对最新业务占用，磁盘、Git 和远程检查在后台完成。
        string SweepBlock(Workspace w,string root,Workspace mine,bool residual=false)
        {
            if(closed || ExitingForRecovery || prefs.WorktreeRoot!=root)return "工作区设置已变动或程序正在退出。";
            if(InlinePrompt.Active || w!=mine && (w.Checking || ChatView.Removing(w.Folder)) ||
                PreparingIssue(w.Match) || liveIssues.ContainsKey(w.Match) || releasingIssues.Contains(w.Match) ||
                cleanupReplies.ContainsKey(w.Match))return "有操作、对话或确认正在进行。";
            if(recoveryReadFailed || recovery.Values.Any(x=>w.Contains(x.Folder) ||
                !String.IsNullOrEmpty(w.ThreadId) && w.ThreadId==x.Thread || x.Issue==w.Match))
                return "工作流有待继续的步骤或进度尚未核实。";
            if(HasWorkspaceDraft(w) || chats.Values.Any(v=>!String.IsNullOrEmpty(w.ThreadId) && v.ThreadId==w.ThreadId &&
                (v.HasManualFiles || !String.IsNullOrWhiteSpace(v.Draft))))return "保留了未发送的内容。";
            var busy=Occupied(w);
            if(busy!=null)return busy;
            if(book.All.Any(o=>o.AddedTrees!=null && o.AddedTrees.Any(t=>!t.Removed && w.Contains(t.Folder))) ||
                w.AddedTrees!=null && w.AddedTrees.Any(t=>!t.Removed))return "还关联其他独立工作树。";
            if(OtherWorkspaceUsers(w,ignoreArchived:true))
                return "仍有其他会话关联这个目录。";
            if(prefs.ThreadReviews.Values.Any(r=>r!=null && (r.Issue==w.Match ||
                !String.IsNullOrEmpty(w.ThreadId) && r.Thread==w.ThreadId) && Deploying(r)))return "正在部署或等待同步部署结果。";
            var owner=latest.FirstOrDefault(e=>!String.IsNullOrEmpty(w.ThreadId) && e.Id==w.ThreadId);
            if(owner!=null && (owner.Turn!=w.TurnId || owner.Request!=null || owner.Unread ||
                owner.Status=="inProgress" || owner.Status=="ready"))return "会话有新进度、待处理请求或未读结果。";
            if(prefs.Paused(w.ThreadId,w.TurnId))return "会话已暂停，等待继续。";
            if(w.NeedsLocalCheck)return "正在等待本地复验。";
            bool known=book.All.Contains(w);
            bool ended=w.Removed || w.Accepted || prefs.Archived(w.ThreadId) || w.Scope!="local" && DevelopmentComplete(w.Match);
            if(!ended && (w.AwaitDeployment || w.AwaitOnline || owner!=null &&
                (owner.PendingDeployment || owner.AwaitingVerification)))return "尚未完成验证或部署。";
            if(!ended && known && !residual && String.IsNullOrEmpty(w.Retained) && w.LastState!="已完成")
                return "尚未完成或仍保留在工作区列表中。";
            if(!ended && owner!=null && owner.Status!="completed")return "会话仍可继续处理。";
            return null;
        }
        void SweepStatus(string message,bool details=false)
        {
            Label("SweepMessage").Text=message;
            Show("SweepResult",true);
            Show("SweepDetails",details);
        }
        void ShowSweepResult()
        {
            if(sweepSummary!=null)InlinePrompt.Inform(sweepSummary,String.Join("\n\n",sweepReport));
        }
        static string SweepCaption(WorkspaceSweep item)
        {
            return item.Work.Key+"  ·  "+(item.Kind??"工作区");
        }
        ScrollViewer SweepPreview(WorkspaceSweep[] items)
        {
            var list=new StackPanel();
            foreach(var section in items.GroupBy(x=>String.IsNullOrEmpty(x.Blocked)).OrderByDescending(g=>g.Key))
            {
                list.Children.Add(new TextBlock{Text=(section.Key?"可清理":"将保留")+"  "+section.Count(),FontWeight=FontWeights.SemiBold,
                    Foreground=Ink(section.Key?"#193A5B":"#536B84"),Margin=new Thickness(0,10,0,5)});
                foreach(var item in section)
                {
                    var body=new StackPanel();
                    body.Children.Add(new TextBlock{Text=SweepCaption(item),FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
                    if(!section.Key)body.Children.Add(new TextBlock{Text=item.Blocked,Foreground=Ink("#815311"),FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)});
                    body.Children.Add(new TextBlock{Text=item.Work.Folder,FontSize=12,TextWrapping=TextWrapping.Wrap,
                        Foreground=Ink("#516989"),Margin=new Thickness(0,3,0,0)});
                    list.Children.Add(new Border{Background=Ink(section.Key?"#F1F6FC":"#F6F7F9"),Padding=new Thickness(10,8,10,8),
                        Margin=new Thickness(0,0,6,5),Child=body,CornerRadius=new CornerRadius(6)});
                }
            }
            return new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                MaxHeight=Math.Max(90,Math.Min(300,Root.ActualHeight-282))};
        }
        bool ConfirmSweep(WorkspaceSweep[] items)
        {
            int count=items.Count(x=>String.IsNullOrEmpty(x.Blocked));
            if(count==0)return false;
            return InlinePrompt.Ask("清理 "+count+" 个闲置工作区？","将移除下列可清理的工作树目录或失效登记。保留 Git 分支、提交和对话记录。确认后会再次检查，状态变化的项目自动跳过。",
                SweepPreview(items),"确认清理 "+count+" 个","取消",danger:true);
        }
        async Task SweepWorkspaces()
        {
            if(scanningTrees || closed)return;
            scanningTrees=true;
            Btn("ScanTrees").IsEnabled=Btn("PickRoot").IsEnabled=Btn("DefaultRoot").IsEnabled=false;
            sweepReport.Clear();sweepSummary=null;
            SweepStatus("正在核对会话、工作区和远程提交…");
            string root=prefs.WorktreeRoot;
            Func<Workspace,Workspace,string> guard=(w,mine)=>{
                // 异常退出可能没来得及写入清理状态。缺少工作树时仍需经后台核对空目录、分支和登记。
                bool residual=!System.IO.File.Exists(System.IO.Path.Combine(w.Folder,".git"));
                return Root.Dispatcher.Invoke(()=>SweepBlock(w,root,mine,residual));
            };
            try
            {
                var registered=book.All.ToArray();
                var repos=prefs.Projects.Concat(repo.Items.Cast<Project>().Select(p=>p.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var items=await Task.Run(()=>WorkspaceSweep.Scan(root,registered,repos,w=>guard(w,null)));
                if(closed || ExitingForRecovery)return;
                if(prefs.WorktreeRoot!=root){SweepStatus("目录已更改，请重新扫描。");return;}
                var pending=items.Where(x=>String.IsNullOrEmpty(x.Blocked)).ToArray();
                foreach(var kept in items.Except(pending))
                    sweepReport.Add(kept.Work.Key+"  ·  已保留\n"+kept.Blocked+"\n"+kept.Work.Folder);
                if(pending.Length==0)
                {
                    sweepSummary=items.Length==0?"没有找到可清理的工作区。":"没有可安全清理的工作区，已保留 "+items.Length+" 个。";
                    SweepStatus(sweepSummary,items.Length>0);
                    if(settings && Btn("ScanTrees").IsVisible && items.Length>0)ShowSweepResult();
                    return;
                }
                if(!settings || !Btn("ScanTrees").IsVisible || InlinePrompt.Active || !ConfirmSweep(items))
                {
                    SweepStatus("未清理任何工作区。重新扫描后可再次确认。");return;
                }
                int cleaned=0,attempt=0;
                foreach(var item in pending)
                {
                    if(closed || ExitingForRecovery)return;
                    var w=item.Work;
                    SweepStatus("正在清理 "+(++attempt)+" / "+pending.Length+"  ·  "+w.Key);
                    string reason=SweepBlock(w,root,null,item.Kind!="工作树" && !item.Orphan);
                    if(reason==null && (!item.Orphan && !book.All.Contains(w) || item.Orphan && book.All.Any(x=>x.Contains(w.Folder))))
                        reason="工作区登记已变化。";
                    if(reason==null)
                    {
                        w.Checking=true;
                        ChatView.removing.Add(w);
                        try
                        {
                            await Task.Run(()=>item.Clean(x=>guard(x,w)));
                            if(!item.Orphan && !w.Removed)RecordRemoval(w,true);
                            cleaned++;
                        }
                        catch(Exception ex){reason=TaskNotice.Clean(ex.GetBaseException().Message);}
                        finally{ChatView.removing.Remove(w);w.Checking=false;}
                    }
                    sweepReport.Add(w.Key+(reason==null?"  ·  已清理":"  ·  未完成\n"+reason)+"\n"+w.Folder);
                }
                if(closed)return;
                sweepSummary="已清理 "+cleaned+" 个，保留 "+(items.Length-pending.Length)+" 个"+
                    (cleaned==pending.Length?"。":"，未完成 "+(pending.Length-cleaned)+" 个。");
                SweepStatus(sweepSummary,true);
                Rebuild();UpdateActions();
            }
            catch(Exception ex){if(!closed)SweepStatus("扫描未完成。"+TaskNotice.Clean(ex.GetBaseException().Message));}
            finally
            {
                scanningTrees=false;
                if(!closed){Btn("ScanTrees").IsEnabled=Btn("PickRoot").IsEnabled=true;DisplayTreeRoot();}
            }
        }
    }
}
