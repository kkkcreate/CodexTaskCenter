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
        internal Action WorkspaceBranchChanged;
        internal bool ShowingFileTree {get{return selectedTab!=null && selectedTab.Kind==PageType.File && selectedTab.Tree;}}
        internal void RememberBranch(string name,bool save=true)
        {
            ConversationBranch=name;
            if(thread==null || permissionDefaults==null || workspace!=null || String.IsNullOrWhiteSpace(name))return;
            string previous;
            if(permissionDefaults.ThreadBranches.TryGetValue(thread,out previous) && previous==name)return;
            permissionDefaults.ThreadBranches[thread]=name;
            try{if(save && savePermissionDefaults!=null)savePermissionDefaults();}
            catch(Exception ex){ChatError(ex,"未能记住本次会话的分支");}
        }
        async void ReadTreeBranch(SideTab tab,CancellationToken token,bool onActivation=false)
        {
            var root=tab.TreeRoot;
            var bar=Get<DockPanel>("TreeBranchBar");
            var caption=Get<TextBlock>("TreeBranch");
            if(!Worktrees.HasRepository(root)){bar.Visibility=Visibility.Collapsed;bar.Tag=bar.ToolTip=null;caption.Text="";return;}
            if(!Equals(bar.Tag,root)){caption.Text="读取分支…";bar.ToolTip=root;}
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
            if(closed || token.IsCancellationRequested || selectedTab!=tab || tab.TreeRoot!=root || dir!=root)return;
            bool changed=caption.Text!=name && caption.Text!="读取分支…" && name!="分支读取失败";
            caption.Text=name;
            bar.ToolTip=(workspace==null?"当前分支":"独立工作区")+" · "+name+"\n"+root;
            if(IssueWorkspace!=null && CheckedOutBranch!=name)
            {
                CheckedOutBranch=name;
                if(WorkspaceBranchChanged!=null)WorkspaceBranchChanged();
            }
            if(changed && tab.Path!=null && !unsaved.ContainsKey(tab.Path))RefreshBranchFiles();
            else if(changed && onActivation)RefreshProjectTree();
        }
        static bool UnderTree(string root,string path)
        {
            return !String.IsNullOrEmpty(root) && !String.IsNullOrEmpty(path) &&
                path.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
        }
        void ChangeTreeRoot(string next)
        {
            if(String.Equals(dir,next,StringComparison.OrdinalIgnoreCase)){RefreshBranchFiles();return;}
            var previous=dir;
            dir=next;ConversationBranch=null;
            if(fileSearch!=null)fileSearch.Cancel();
            if(treeScan!=null)treeScan.Cancel();
            // 失效旧文件读取和搜索结果。当前页可能不是文件页，返回旧页时也必须重新载入。
            fileSequence++;
            CloseSuggestions();recentFiles.Clear();
            Get<StackPanel>("SideResults").Children.Clear();
            Get<TreeView>("ProjectFiles").Items.Clear();
            var bar=Get<DockPanel>("TreeBranchBar");
            bar.Visibility=Visibility.Collapsed;bar.Tag=bar.ToolTip=null;Get<TextBlock>("TreeBranch").Text="";
            unsavedGroup=null;MarkLevel(null);fileDots.Clear();
            if(activeSource!=null)activeSource.Caret=SourceText.CaretOffset;
            editedTab=null;activeSource=null;currentRevision=null;
            var tabs=sideTabs.Where(t=>t.Kind==PageType.File).ToArray();
            // 原文件的缓冲区与撤销记录单独保留。工作树页只加载新目录内的文件，不把旧编辑套到同名文件上。
            foreach(var file in unsaved.Values.Where(f=>UnderTree(previous,f.Path)).ToArray())
            {
                var original=AddSideTab(PageType.File,"原目录 · "+Path.GetFileName(file.Path),file.Path,false);
                original.TreeRoot=next;
                file.Owner=original;
            }
            foreach(var tab in tabs)
            {
                string root=tab.TreeRoot??previous;
                tab.TreeRoot=next;tab.ExpandedFolders.Clear();
                if(!UnderTree(root,tab.Path))continue;
                string target=Path.Combine(next,tab.Path.Substring(root.TrimEnd('\\').Length+1));
                tab.Path=File.Exists(target)?target:null;
                tab.Offset=tab.Horizontal=0;
                tab.SourceOnly=tab.SplitPreview=null;
                tab.Rename(tab.Path==null?"查看工作区":Path.GetFileName(tab.Path));
                if(tab.Path==null){tab.Tree=true;tab.Changes=false;}
            }
            if(fileOpen && selectedTab!=null && selectedTab.Kind==PageType.Start)SearchFiles();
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
        async void RestoreChatBranch(ChatView view)
        {
            if(view.PreparingTree)return;
            var folder=view.Folder;
            var work=view.IssueWorkspace;
            if(work!=null && work.Scope!="local" && Worktrees.HasRepository(folder))
            {
                view.RefreshBranchFiles();
                if(view.ShowingFileTree)return;
                // 只读展示实际检出的分支，不覆盖登记值。运行和发送仍会单独校验工作树。
                string actual;
                try{actual=await Task.Run(()=>Worktrees.Git(folder,"branch","--show-current"));}
                catch(IOException){return;}
                catch(System.ComponentModel.Win32Exception){return;}
                if(closed || current!=view || view.IssueWorkspace!=work || view.Folder!=folder || view.ShowingFileTree)return;
                view.CheckedOutBranch=actual.Length==0?"HEAD（已分离）":actual;
                UpdateActions();
                return;
            }
            if(view.IssueWorkspace!=null || Active || !Worktrees.HasRepository(folder) || view.Archived)
            {
                view.RefreshBranchFiles();return;
            }
            try
            {
                string name=view.ConversationBranch;
                if(!String.IsNullOrEmpty(name))
                {
                    if(String.Equals(Repo,folder,StringComparison.OrdinalIgnoreCase) && !basis.IsDropDownOpen &&
                        branchMenus[basis].Refs.Contains(name))
                    {
                        RevealPreset(basis,name);
                        if(!basis.Items.Contains(name))BranchList(basis);
                        basis.SelectedItem=name;
                    }
                    view.RefreshBranchFiles();
                }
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

    }
}
