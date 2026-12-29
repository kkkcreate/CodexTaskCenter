using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        CancellationTokenSource treeScan;
        double? preferredTreeWidth;
        void SetupTreeGrip()
        {
            // 从外部编辑器或终端切回时读取该会话的真实工作树，隐藏的页签不发起查询。
            Window owner=null;
            EventHandler activated=(s,e)=>{
                if(!closed && Root.IsVisible && fileOpen && selectedTab!=null && selectedTab.Tree && treeScan!=null)
                    ReadTreeBranch(selectedTab,treeScan.Token,true);
            };
            Root.Loaded+=(s,e)=>{
                if(owner!=null)owner.Activated-=activated;
                owner=Window.GetWindow(Root);
                if(owner!=null)owner.Activated+=activated;
            };
            Root.Unloaded+=(s,e)=>{if(owner!=null)owner.Activated-=activated;owner=null;};
            var grip=Get<GridSplitter>("TreeGrip");
            var column=Get<Grid>("TreeArea").ColumnDefinitions[1];
            grip.DragCompleted+=(s,e)=>{
                if(!e.Canceled && grip.IsVisible)preferredTreeWidth=column.Width.Value;
            };
            grip.AddHandler(Keyboard.KeyUpEvent,new KeyEventHandler((s,e)=>{
                if(grip.IsVisible && (e.Key==Key.Left || e.Key==Key.Right))preferredTreeWidth=column.Width.Value;
            }),true);
            grip.PreviewMouseLeftButtonDown+=(s,e)=>{
                if(e.ClickCount!=2)return;
                e.Handled=true;preferredTreeWidth=null;TreeLayout();
            };
        }
        void TreeLayout()
        {
            if(selectedTab==null || selectedTab.Kind!=PageType.File)return;
            double width=Get<DockPanel>("CodeTools").ActualWidth;
            bool visible=selectedTab.Tree;
            var panel=Get<Border>("ProjectTree");
            // 仅在分栏时调整宽度。窗口临时缩窄或隐藏文件树时保留用户拖出的宽度。
            var area=Get<Grid>("TreeArea");
            var column=area.ColumnDefinitions[1];
            bool split=visible && width>=460;
            double available=area.ActualWidth;
            column.MinWidth=split?186:0;
            column.MaxWidth=split?Math.Max(186,available-220):Double.PositiveInfinity;
            double wanted=preferredTreeWidth??Math.Min(264,width*.32);
            column.Width=new GridLength(!visible?0:!split?available:Math.Max(column.MinWidth,Math.Min(column.MaxWidth,wanted)));
            Get<GridSplitter>("TreeGrip").Visibility=split?Visibility.Visible:Visibility.Collapsed;
            panel.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            Btn("TreeToggle").Background=visible?InkBrush("#E6F2FF"):Brushes.Transparent;
            Btn("TreeToggle").Foreground=visible?InkBrush("#0673D6"):Shade(60);
            bool file=selectedTab.Path!=null;
            bool work=EditorFolder()!=null,labels=width>=648 || !file && width>=318;
            Get<Border>("TreeEditorTools").Visibility=work?Visibility.Visible:Visibility.Collapsed;
            Get<TextBlock>("WorkspaceOpenLabel").Visibility=labels?Visibility.Visible:Visibility.Collapsed;
            Get<TextBlock>("FileOpenLabel").Visibility=labels?Visibility.Visible:Visibility.Collapsed;
            Btn("OpenTreeEditor").ToolTip="在默认编辑器中打开工作区";
            double tools=width-Math.Min(336,Math.Max(184,fileNameWidth+70))-12-(work?(labels?122:55):0);
            if(Get<StackPanel>("HtmlTools").Visibility==Visibility.Visible)
            {
                Get<TextBlock>("HtmlMode").Visibility=width<440?Visibility.Collapsed:Visibility.Visible;
                tools-=width<440?64:96;
            }
            double threshold=labels?260:209;
            Get<Border>("ChangeTools").Visibility=file && tools>=threshold?Visibility.Visible:Visibility.Collapsed;
            Get<Border>("OpenTools").Visibility=file && tools>=(labels?187:70)?Visibility.Visible:Visibility.Collapsed;
            Get<Border>("MoreTools").Visibility=file && tools<threshold?Visibility.Visible:Visibility.Collapsed;
            Btn("CopyCode").Visibility=file && tools>=threshold+42?Visibility.Visible:Visibility.Collapsed;
        }
        TreeViewItem activeGuide;
        void MarkLevel(TreeViewItem node)
        {
            if(activeGuide!=null)activeGuide.BorderBrush=Brushes.Transparent;
            activeGuide=node;
            if(node!=null)node.BorderBrush=InkBrush("#C2CAD2");
        }
        void TrackLevel(object sender,RoutedEventArgs e)
        {
            var node=e.OriginalSource as TreeViewItem;
            if(node==null || (node==unsavedGroup && !node.IsSelected))return;
            var parent=ItemsControl.ItemsControlFromItemContainer(node) as TreeViewItem;
            MarkLevel(node.IsExpanded && node.HasItems?node:parent);
        }
        static Brush InkBrush(string hex){return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));}
        static string[] ChangedPaths(string root)
        {
            string state=Worktrees.Git(root,"status","--porcelain=v1","-z","--no-renames","--untracked-files=all","--",".");
            if(state=="")return new string[0];
            string repo=Worktrees.Git(root,"rev-parse","--show-toplevel");
            var prefix=Path.GetFullPath(root).TrimEnd('\\')+"\\";
            return state.Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries).Where(t=>t.Length>3)
                .Select(t=>Path.GetFullPath(Path.Combine(repo,t.Substring(3)))).Where(t=>t.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) &&
                    !Directory.Exists(t) && VisibleTreePath(t,prefix)).ToArray();
        }
        static bool VisibleTreePath(string path,string prefix)
        {
            // 已从磁盘删除的文件仍要在 Git 更改列表中显示。
            for(string item=path;item!=null && item.Length>prefix.Length;item=Path.GetDirectoryName(item))
            {
                try{if(!VisibleEntry(File.GetAttributes(item)))return false;}
                catch(FileNotFoundException){}
                catch(DirectoryNotFoundException){}
                catch(UnauthorizedAccessException){return false;}
            }
            return true;
        }
        static TreeViewItem TreeEntry(string text,FrameworkElement icon=null)
        {
            var label=new DockPanel{Background=Brushes.Transparent,Margin=new Thickness(0,3,0,3)};
            if(icon!=null){icon.Margin=new Thickness(0);label.Children.Add(icon);}
            label.Children.Add(new TextBlock{Text=text,Foreground=Shade(48),VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,
                Margin=new Thickness(icon==null?0:5,0,0,0)});
            return new TreeViewItem{Header=label,Foreground=Shade(70),BorderBrush=Brushes.Transparent,Background=Brushes.Transparent};
        }
        TreeViewItem Leaf(SideTab tab,string path,bool diff,bool relative,bool pending=false)
        {
            string root=tab.TreeRoot;
            var name=Path.GetFileName(path);
            var row=TreeEntry(name,FileGlyph.For(path,15));
            if(relative)
            {
                string folder=Path.GetDirectoryName(path.Substring(tab.TreeRoot.TrimEnd('\\').Length+1));
                if(!String.IsNullOrEmpty(folder))
                {
                    var text=(TextBlock)((DockPanel)row.Header).Children[1];
                    text.Inlines.Add(new System.Windows.Documents.Run("   "+folder){Foreground=Shade(135),FontSize=11});
                }
            }
            row.Tag=path;row.Cursor=Cursors.Hand;row.ToolTip=path;
            if(!pending)AddFileDot(row,path);
            Action open=async()=>{
                if(closed || selectedTab!=tab || root!=dir || tab.TreeRoot!=root)return;
                if(tab==editedTab && tab.Changes==diff && String.Equals(tab.Path,path,StringComparison.OrdinalIgnoreCase))
                {
                    if(!diff && IsHtml(path) && PreviewVisible)ToggleDocumentPreview();
                    SourceText.Focus();return;
                }
                row.IsSelected=true;
                if(!diff && System.Text.RegularExpressions.Regex.IsMatch(path,@"(?i)\.(png|jpe?g|gif|bmp|webp|tiff?)$"))
                {await OpenFile(path,name,true);return;}
                tab.Path=path;tab.Rename(name);tab.Changes=diff;tab.Offset=tab.Horizontal=0;
                if(IsHtml(path))tab.SourceOnly=path;
                if(Get<DockPanel>("CodeTools").ActualWidth<460)tab.Tree=false;
                await LoadFile(tab,false);
            };
            row.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;open();};
            row.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;open();}};
            return row;
        }
        async Task Branch(SideTab tab,TreeViewItem parent,string folder,CancellationToken token)
        {
            try
            {
                var entries=await Task.Run(()=>new DirectoryInfo(folder).EnumerateFileSystemInfos()
                    .TakeWhile(x=>!token.IsCancellationRequested).Where(x=>VisibleEntry(x.Attributes))
                    .OrderByDescending(x=>x is DirectoryInfo).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray());
                if(token.IsCancellationRequested || selectedTab!=tab || closed)return;
                parent.Items.Clear();
                foreach(var entry in entries)
                {
                    if(token.IsCancellationRequested || selectedTab!=tab || closed)return;
                    if(entry is DirectoryInfo)
                    {
                        var node=TreeEntry(entry.Name);
                        node.Items.Add("正在读取…");
                        ((DockPanel)node.Header).MouseLeftButtonUp+=(s,e)=>{node.IsExpanded=!node.IsExpanded;e.Handled=true;};
                        node.Expanded+=async(s,e)=>{
                            if(e.OriginalSource!=node)return;
                            tab.ExpandedFolders.Add(entry.FullName);
                            if(node.Tag!=null)return;
                            node.Tag=entry.FullName;
                            await Branch(tab,node,entry.FullName,token);
                        };
                        node.Collapsed+=(s,e)=>{if(e.OriginalSource==node)tab.ExpandedFolders.Remove(entry.FullName);};
                        parent.Items.Add(node);
                        if((entry.Attributes&FileAttributes.ReparsePoint)==0 && tab.ExpandedFolders.Contains(entry.FullName))node.IsExpanded=true;
                    }
                    else
                    {
                        var leaf=Leaf(tab,entry.FullName,false,false);
                        parent.Items.Add(leaf);
                        if(!tab.Changes && String.Equals(tab.Path,entry.FullName,StringComparison.OrdinalIgnoreCase))leaf.IsSelected=true;
                    }
                    if(parent.Items.Count%100==0)await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                }
            }
            catch(Exception ex){parent.Items.Clear();parent.Items.Add(ex.Message);}
        }
        TreeViewItem unsavedGroup;
        void ListUnsaved(SideTab tab)
        {
            if(searchContents || tab==null || tab.TreeRoot==null || !tab.Tree || unsavedGroup==null)return;
            var root=tab.TreeRoot.TrimEnd('\\')+"\\";
            var query=Get<TextBox>("TreeFilter").Text.Trim();
            var paths=unsaved.Keys.Where(p=>p.StartsWith(root,StringComparison.OrdinalIgnoreCase) &&
                p.Substring(root.Length).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
            bool first=unsavedGroup.Items.OfType<TreeViewItem>().Count()==0;
            unsavedGroup.Items.Clear();
            ((TextBlock)((DockPanel)unsavedGroup.Header).Children[0]).Text="未保存的文件"+(paths.Length>0?"   "+paths.Length:"");
            foreach(string path in paths)unsavedGroup.Items.Add(Leaf(tab,path,false,true,true));
            if(paths.Length==0)
            {
                unsavedGroup.Items.Add("暂无未保存的文件");
                unsavedGroup.IsExpanded=false;
            }
            else if(first)unsavedGroup.IsExpanded=true;
        }
        async void RefreshProjectTree()
        {
            if(treeScan!=null)treeScan.Cancel();
            var tab=selectedTab;
            if(closed || tab==null || tab.Kind!=PageType.File || !tab.Tree || tab.TreeRoot!=dir)return;
            treeScan=new CancellationTokenSource();
            var token=treeScan.Token;
            ReadTreeBranch(tab,token);
            string query=Get<TextBox>("TreeFilter").Text;
            if(!searchContents)query=query.Trim();
            Get<TextBlock>("TreeHint").Visibility=query==""?Visibility.Visible:Visibility.Collapsed;
            var tree=Get<TreeView>("ProjectFiles");
            bool expanded=tree.Items.Count>0 && ((TreeViewItem)tree.Items[0]).IsExpanded;
            try
            {
                if(searchContents)
                {
                    unsavedGroup=null;
                    MarkLevel(null);fileDots.Clear();tree.Items.Clear();
                    await SearchWorkspace(tab,query,tree,token);return;
                }
                if(query!="")await Task.Delay(180,token);
                if(token.IsCancellationRequested || tab!=selectedTab || closed)return;
                MarkLevel(null);fileDots.Clear();tree.Items.Clear();
                var changed=TreeEntry("已更改的文件");
                var files=TreeEntry("所有文件");
                unsavedGroup=TreeEntry("未保存的文件");
                tree.Items.Add(changed);tree.Items.Add(unsavedGroup);tree.Items.Add(files);
                ListUnsaved(tab);
                changed.IsExpanded=expanded || query!="";
                files.IsExpanded=true;
                foreach(var section in new[]{changed,unsavedGroup,files})
                    ((DockPanel)section.Header).MouseLeftButtonUp+=(s,e)=>{section.IsExpanded=!section.IsExpanded;e.Handled=true;};
                string root=tab.TreeRoot;
                var git=Task.Run(()=>{try{return ChangedPaths(root);}catch(Exception){return null;}});
                if(query=="")await Branch(tab,files,root,token);
                else
                {
                    var matches=await Task.Run(()=>FindFiles(root,query,token,300,true));
                    if(token.IsCancellationRequested || tab!=selectedTab || closed)return;
                    foreach(string file in matches)files.Items.Add(Leaf(tab,file,false,true));
                    if(matches.Count==0)files.Items.Add("没有匹配的文件");
                }
                var paths=await git;
                if(token.IsCancellationRequested || tab!=selectedTab || closed)return;
                if(paths!=null)foreach(var file in paths.Where(x=>x.Substring(root.Length).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0))
                    changed.Items.Add(Leaf(tab,file,true,true));
                int count=changed.Items.Count;
                if(count==0)changed.Items.Add(paths==null?"无法读取 Git 状态":"暂无更改");
                else ((TextBlock)((DockPanel)changed.Header).Children[0]).Text+="   "+count;
            }
            catch(OperationCanceledException){}
            catch(Exception ex){if(!closed && !token.IsCancellationRequested)ChatError(ex,"无法读取目录");}
        }
    }
}
