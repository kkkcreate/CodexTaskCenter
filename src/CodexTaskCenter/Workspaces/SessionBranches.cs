using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal string ConversationBranch;
        internal void RememberBranch(string name)
        {
            ConversationBranch=name;
            if(thread==null || permissionDefaults==null || workspace!=null || String.IsNullOrWhiteSpace(name))return;
            string previous;
            if(permissionDefaults.ThreadBranches.TryGetValue(thread,out previous) && previous==name)return;
            permissionDefaults.ThreadBranches[thread]=name;
            try{if(savePermissionDefaults!=null)savePermissionDefaults();}
            catch(Exception ex){ChatError(ex,"未能记住本次会话的分支");}
        }
        async void ReadTreeBranch(SideTab tab,CancellationToken token)
        {
            var root=tab.TreeRoot;
            var bar=Get<DockPanel>("TreeBranchBar");
            var caption=Get<TextBlock>("TreeBranch");
            if(!Worktrees.HasRepository(root)){bar.Visibility=Visibility.Collapsed;return;}
            if(!Equals(bar.Tag,root))caption.Text="读取分支…";
            bar.Visibility=Visibility.Visible;bar.Tag=root;
            string name;
            try
            {
                name=await Task.Run(()=>{
                    var branch=Worktrees.Git(root,"branch","--show-current");
                    return branch.Length>0?branch:"HEAD · "+Worktrees.Git(root,"rev-parse","--short","HEAD");
                },token);
            }
            catch(OperationCanceledException){return;}
            catch(Exception){name="分支读取失败";}
            if(closed || token.IsCancellationRequested || selectedTab!=tab || tab.TreeRoot!=root)return;
            caption.Text=name;
            bar.ToolTip=(workspace==null?"当前分支":"独立工作区")+" · "+name+"\n"+root;
        }
        void ChangeTreeRoot(string next)
        {
            if(String.Equals(dir,next,StringComparison.OrdinalIgnoreCase))return;
            var previous=dir;
            dir=next;ConversationBranch=null;
            if(fileSearch!=null)fileSearch.Cancel();
            if(treeScan!=null)treeScan.Cancel();
            recentFiles.Clear();
            foreach(var tab in sideTabs.Where(t=>t.Kind==PageType.File))
            {
                string root=tab.TreeRoot??previous;
                tab.TreeRoot=next;tab.ExpandedFolders.Clear();
                if(tab.Path==null || String.IsNullOrEmpty(root) || unsaved.ContainsKey(tab.Path))continue;
                string prefix=root.TrimEnd('\\')+"\\";
                if(!tab.Path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
                string target=Path.Combine(next,tab.Path.Substring(prefix.Length));
                tab.Path=File.Exists(target)?target:null;
                tab.Rename(tab.Path==null?"查看工作区":Path.GetFileName(tab.Path));
                if(tab.Path==null){tab.Tree=true;tab.Changes=false;}
            }
            RefreshBranchFiles();
        }
        internal async void RefreshBranchFiles()
        {
            if(closed || selectedTab==null || selectedTab.Kind!=PageType.File)return;
            var tab=selectedTab;
            if(treeScan!=null)treeScan.Cancel();
            if(tab.Path!=null && !unsaved.ContainsKey(tab.Path) && !File.Exists(tab.Path))
            {
                tab.Path=null;tab.Tree=true;tab.Changes=false;tab.Rename("查看工作区");
            }
            await LoadFile(tab);
        }
    }

    sealed partial class JiraBoard
    {
        readonly SemaphoreSlim switchingBranch=new SemaphoreSlim(1,1);
        async void RestoreChatBranch(ChatView view)
        {
            if(view.PreparingTree)return;
            var folder=view.Folder;
            if(view.IssueWorkspace!=null || Active || !Worktrees.HasRepository(folder) || view.Archived)
            {
                view.RefreshBranchFiles();return;
            }
            try
            {
                string name=view.ConversationBranch;
                if(!String.IsNullOrEmpty(name))await SelectChatBranch(view,folder,name);
                else
                {
                    string visible=await Task.Run(()=>Worktrees.Git(folder,"branch","--show-current"));
                    if(!closed && view==current && folder==view.Folder && view.IssueWorkspace==null && String.IsNullOrEmpty(view.ConversationBranch))
                    {
                        if(!String.IsNullOrEmpty(visible) && (view.HasSession || selected==null))view.RememberBranch(visible);
                        view.RefreshBranchFiles();
                    }
                }
            }
            catch(Exception ex){if(!closed && current==view)ReportError("未能恢复会话分支",ex);}
        }
        internal static string CheckoutSession(string folder,string name)
        {
            if(String.IsNullOrWhiteSpace(name) || name.StartsWith("-") || name=="HEAD" || File.Exists(Path.Combine(folder,".git")))
                throw new IOException("当前目录不是可自动切换的主仓库。");
            Worktrees.Root(folder);
            Worktrees.Git(folder,"check-ref-format","--branch",name);
            string currentName=Worktrees.Git(folder,"branch","--show-current");
            if(currentName==name)return currentName;
            if(String.IsNullOrEmpty(currentName) || Worktrees.Git(folder,"status","--porcelain","--untracked-files=normal","--ignore-submodules=none")!="")
                throw new IOException("项目有本地改动或处于分离状态，已保留当前分支。请处理后再切换。");
            string reference=name.StartsWith("remotes/",StringComparison.Ordinal)?"refs/"+name:"refs/heads/"+name;
            if(!Worktrees.Branches(folder).Contains(reference))
                throw new IOException("项目中找不到会话分支 "+name+"，已保留当前分支 "+currentName+"。");
            if(name.StartsWith("remotes/",StringComparison.Ordinal))
            {
                string remote="refs/"+name;
                var local=Worktrees.Git(folder,"for-each-ref","--format=%(refname:short)","--points-at="+remote,"refs/heads").Split('\n');
                string branch=name.Substring(8);
                int slash=branch.IndexOf('/');
                if(slash<1 || slash==branch.Length-1)throw new IOException("远程分支无效。");
                branch=branch.Substring(slash+1);
                if(local.Contains(branch))name=branch;
                else
                {
                    Worktrees.Git(folder,"switch","--no-overwrite-ignore","--track",remote);
                    return Worktrees.Git(folder,"branch","--show-current");
                }
            }
            Worktrees.Git(folder,"switch","--no-overwrite-ignore","--no-guess",name);
            return Worktrees.Git(folder,"branch","--show-current");
        }
        async Task<bool> SelectChatBranch(ChatView view,string folder,string name)
        {
            if(name.StartsWith("refs/heads/",StringComparison.Ordinal))name=name.Substring(11);
            Func<bool> same=()=>!closed && current==view && view.IssueWorkspace==null && !Active && !view.PreparingTree &&
                String.Equals(view.Folder,folder,StringComparison.OrdinalIgnoreCase);
            await switchingBranch.WaitAsync();
            try
            {
                if(!same())return false;
                var repoView=new Workspace{Folder=folder};
                string head=await Task.Run(()=>Worktrees.Git(folder,"branch","--show-current"));
                if(!same())return false;
                if(head!=name)
                {
                    if(IsRunning(repoView) || ChatView.UnsavedIn(repoView) || ChatView.HasTerminal(repoView) || view.Archived ||
                        treeTasks.Values.Any(task=>task.Running && repoView.Contains(task.Entry.DirectoryPath)))
                        throw new IOException("项目有会话、终端正在使用或有未保存编辑，已保留当前分支 "+head+"。");
                    head=await Task.Run(()=>CheckoutSession(folder,name));
                    if(!same())return false;
                }
                view.RememberBranch(head);
                if(String.Equals(Repo,folder,StringComparison.OrdinalIgnoreCase))
                {
                    actualBranch=head;
                    if(!basis.IsDropDownOpen && basis.Items.Contains(head) && basis.Text!=head)
                    {
                        changing=true;basis.SelectedItem=head;changing=false;
                    }
                }
                return true;
            }
            finally
            {
                switchingBranch.Release();
                if(same())view.RefreshBranchFiles();
            }
        }
    }
}
