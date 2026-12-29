using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        bool fileOpen,fileWide;
        int fileSequence;
        GridLength chatSize=new GridLength(1,GridUnitType.Star),fileSize=new GridLength(1.2,GridUnitType.Star);
        internal static string LocalFile(string name,string baseDir)
        {
            try
            {
                if(String.IsNullOrWhiteSpace(name))return null;
                name=Store.Normalize(name);
                if(!Path.IsPathRooted(name))name=Path.Combine(baseDir,name);
                if(!Regex.IsMatch(name,@"^[a-zA-Z]:[\\/][^:""\x00-\x1F]+$"))return null;
                name=Path.GetFullPath(name);
                if(new DriveInfo(name.Substring(0,1)).DriveType!=DriveType.Fixed)return null;
                return name;
            }
            catch(Exception){return null;}
        }
        internal static void Locate(string path)
        {
            if(path==null || LocalFile(path,null)==null || !File.Exists(path))throw new IOException("找不到本地文件。");
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"/select,\""+path+"\""){UseShellExecute=false});
        }
        void CopyText(string text,Button button)
        {
            try{Clipboard.SetText(text);ActionIcons.Copied(button);}
            catch(Exception ex){ChatError(ex);}
        }
        TextEditor SourceText
        {
            get
            {
                var host=Get<Border>("SourceView");
                if(host.Child==null)
                {
                    var editor=CodePreview.Create();
                    host.Child=editor;
                    ConfigureEditor(editor);
                }
                return (TextEditor)host.Child;
            }
        }
        async void OpenReference(string reference)
        {
            if(closed)return;
            CloseQuickFiles();
            string path=LocalFile(reference,dir);
            if(path==null || !File.Exists(path)){ChatError(new IOException("找不到本地文件 "+reference),"无法打开引用");return;}
            await OpenFile(path,Path.GetFileName(path),true);
        }
        void SetupFiles()
        {
            SetupCodeActions();
            Btn("PreviewToggle").Click+=(s,e)=>ToggleDocumentPreview();
            Get<System.Windows.Shapes.Path>("SplitMark").Data=FindIcons.Get("open-preview");
            Btn("PreviewSplit").Click+=(s,e)=>OpenSplitPreview();
            Btn("HtmlToggle").Click+=(s,e)=>ToggleDocumentPreview();
            Btn("HtmlRefresh").Click+=(s,e)=>RefreshHtml();
            Btn("CopyCode").Click+=(s,e)=>CopyText(SourceText.Text,Btn("CopyCode"));
            Btn("LocateCode").Click+=(s,e)=>{try{Locate(SourceText.Tag as string);}catch(Exception ex){ChatError(ex);}};
            SetupTabs();
            Btn("SourceExpand").Click+=(s,e)=>{fileWide=!fileWide;LayoutFiles();};
            Get<GridSplitter>("SourceGrip").DragStarted+=(s,e)=>StartSplit();
            Get<GridSplitter>("SourceGrip").DragCompleted+=(s,e)=>{
                EndSplit();
                var cols=Get<Grid>("Split").ColumnDefinitions;chatSize=cols[0].Width;fileSize=cols[2].Width;
            };
            Root.SizeChanged+=(s,e)=>{if(fileOpen && (e.PreviousSize.Width<665)!=(e.NewSize.Width<665))LayoutFiles();};
            Root.PreviewKeyDown+=(s,e)=>{
                if(!TerminalFocused && e.Key==Key.F && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift))
                {
                    e.Handled=true;
                    if(!fileOpen || selectedTab==null || selectedTab.Kind!=PageType.File)BrowseFile();
                    if(selectedTab!=null && selectedTab.Kind==PageType.File)SearchMode(true);
                    return;
                }
                if(fileOpen && selectedTab!=null && selectedTab.Kind==PageType.File && PreviewShortcut(e.Key,Keyboard.Modifiers))
                {e.Handled=true;return;}
                if(fileOpen && e.Key==Key.Escape)
                {
                    e.Handled=true;
                    if(SuggestionsVisible)
                    {
                        Get<TextBox>("SideQuery").Focus();
                        CloseSuggestions();
                        return;
                    }
                    if(searchContents && Get<TextBox>("TreeFilter").IsKeyboardFocused){SearchMode(false);return;}
                    if(fileSearchPanel!=null && !fileSearchPanel.IsClosed)fileSearchPanel.Close();
                    else if(selectedTab!=null && selectedTab.Kind==PageType.File && SourceText.SelectionLength>0)
                        SourceText.Select(SourceText.CaretOffset,0);
                    else HideSide();
                }
            };
        }
        void LayoutFiles()
        {
            // 工单详情已占左侧，右侧所有工具与对话共用同一块区域。
            bool jira=ConversationTabs;
            bool wide=fileOpen && (jira || isSideChat || fileWide || Root.ActualWidth<665);
            var tabBar=Get<Border>("TabBar");
            tabBar.Visibility=jira || fileOpen?Visibility.Visible:Visibility.Collapsed;
            Grid.SetColumn(tabBar,jira?0:2);
            Grid.SetColumnSpan(tabBar,jira?3:1);
            var main=Get<DockPanel>("MainChat");
            Grid.SetRow(main,jira?1:0);
            Grid.SetRowSpan(main,jira?1:2);
            Btn("IssueHistory").Visibility=jira && IssueHistoryMenu!=null?Visibility.Visible:Visibility.Collapsed;
            Btn("IssueTab").Visibility=jira && !IssueTabClosed?Visibility.Visible:Visibility.Collapsed;
            Btn("IssueTab").Background=fileOpen?System.Windows.Media.Brushes.Transparent:TabActive;
            Btn("IssueTab").Foreground=fileOpen?TabMuted:Shade(35);
            Btn("SourceClose").Visibility=Visibility.Visible;
            var cols=Get<Grid>("Split").ColumnDefinitions;
            cols[0].MinWidth=fileOpen && !wide?315:0;
            cols[2].MinWidth=fileOpen && !wide?326:0;
            cols[0].Width=wide?new GridLength(0):chatSize;
            cols[2].Width=fileOpen?fileSize:new GridLength(0);
            Get<DockPanel>("MainChat").Visibility=wide?Visibility.Collapsed:Visibility.Visible;
            Get<DockPanel>("SourcePane").Visibility=fileOpen?Visibility.Visible:Visibility.Collapsed;
            Get<GridSplitter>("SourceGrip").Visibility=fileOpen && !wide?Visibility.Visible:Visibility.Collapsed;
            Btn("SourceExpand").Visibility=jira || isSideChat || Root.ActualWidth<665?Visibility.Collapsed:Visibility.Visible;
            SizeTabs();
            Get<System.Windows.Shapes.Path>("ExpandIcon").Data=System.Windows.Media.Geometry.Parse(wide?"M2,7 H7 V2 M10,15 V10 H15":"M2,7 V2 H7 M10,15 H15 V10");
            System.Windows.Automation.AutomationProperties.SetName(Btn("SourceExpand"),wide?"还原分栏":"展开右侧区域");
            Btn("PaneToggle").Visibility=jira || fileOpen || isSideChat?Visibility.Collapsed:Visibility.Visible;
        }
        internal async Task OpenFile(string path,string name,bool inTab=false)
        {
            if(path!=null && Regex.IsMatch(path,@"(?i)\.(png|jpe?g|gif|bmp|webp|tiff?)$"))
            {
                try
                {
                    var image=await Task.Run(()=>ChatImages.Decode(path,int.MaxValue));
                    if(closed)return;
                    if(inTab)ChatImages.OpenTab(this,image,path,name);
                    else ChatImages.Open(image,null,name,path,to=>File.Copy(path,to,true),this);
                }
                catch(Exception ex){if(!closed)ChatError(ex,"无法预览图片");}
                return;
            }
            if(editedTab!=null && String.Equals(editedTab.Path,path,StringComparison.OrdinalIgnoreCase)){SelectPage(editedTab);return;}
            var tab=sideTabs.FirstOrDefault(t=>t.Kind==PageType.File && String.Equals(t.Path,path,StringComparison.OrdinalIgnoreCase));
            if(tab==null)tab=AddSideTab(PageType.File,name,path);
            ShowSideTab(tab);
            await LoadFile(tab);
        }
        async Task LoadFile(SideTab tab,bool refresh=true)
        {
            int seq=++fileSequence;
            var path=tab.Path;
            Get<StackPanel>("HtmlTools").Visibility=Visibility.Collapsed;
            CodeAddress(tab,refresh);
            var content=SourceText;
            if(activeSource!=null)activeSource.Caret=content.CaretOffset;
            activeSource=null;
            editedTab=null;
            currentRevision=null;
            content.IsReadOnly=true;
            CloseDocumentPreview();
            Btn("PreviewToggle").Visibility=Visibility.Collapsed;
            Btn("PreviewSplit").Visibility=Visibility.Collapsed;
            if(fileSearchPanel==null)fileSearchPanel=new EditorFind(content,Get<Border>("FindLayer"));
            var loading=Get<Border>("FileLoading");
            bool quickSvg=path!=null && !tab.Changes && path.EndsWith(".svg",StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(content.Tag as string,path,StringComparison.OrdinalIgnoreCase);
            loading.Visibility=path==null || quickSvg?Visibility.Collapsed:Visibility.Visible;
            // 切换差异时保留原文作为遮罩底图。不同文件之间不沿用旧内容。
            if(!String.Equals(content.Tag as string,path,StringComparison.OrdinalIgnoreCase))
            {
                content.SyntaxHighlighting=null;
                content.Document=new ICSharpCode.AvalonEdit.Document.TextDocument();
            }
            content.Tag=path;
            Btn("CopyCode").IsEnabled=Btn("LocateCode").IsEnabled=Btn("CodeChanges").IsEnabled=false;
            Btn("OpenCode").IsEnabled=Btn("CodeMenu").IsEnabled=path!=null && File.Exists(path);
            bool changes=tab.Changes;
            fileSearchPanel.Close();
            if(path==null)return;
            try
            {
                SourceBuffer buffer;
                unsaved.TryGetValue(path,out buffer);
                string root=tab.TreeRoot;
                var revision=buffer!=null && !changes?buffer.Revision:await Task.Run(()=>FileRevision.Read(root,path,changes));
                if(seq!=fileSequence || closed || root!=tab.TreeRoot || tab!=selectedTab)return;
                currentRevision=revision;
                var value=changes?revision.Diff:revision.Text;
                bool large=revision.ReadOnlyReason!=null;
                bool original=buffer!=null && !changes && !UnderTree(dir,path);
                Get<Border>("FileActions").Visibility=large || changes || !revision.InWorkspace || original?Visibility.Visible:Visibility.Collapsed;
                Btn("ExternalEditor").Visibility=large?Visibility.Visible:Visibility.Collapsed;
                Get<TextBlock>("RevisionHint").Text=revision.ReadOnlyReason??(changes?revision.Hint:"工作区外文件 · 只读");
                if(original)Get<TextBlock>("RevisionHint").Text="原目录的编辑 · 保存前需确认原路径";
                Btn("RevertSource").Visibility=changes && revision.CanRevert && buffer==null?Visibility.Visible:Visibility.Collapsed;
                if(changes && buffer!=null)Get<TextBlock>("RevisionHint").Text="磁盘更改 · 不含未保存编辑";
                if(!large && !changes && revision.InWorkspace)
                {
                    activeSource=buffer??CreateSource(tab,path,revision);
                    content.Document=activeSource.Document;
                    content.CaretOffset=Math.Min(content.Document.TextLength,activeSource.Caret);
                }
                else content.Document=new ICSharpCode.AvalonEdit.Document.TextDocument(value);
                content.Options.IndentationSize=CodePreview.TabWidth(path,value);
                content.SyntaxHighlighting=large?null:changes?CodePreview.Diff():CodePreview.Language(path,value);
                content.IsReadOnly=large || changes || !revision.InWorkspace || Removing(path);
                editedTab=tab;
                if(fileOpen && Root.IsVisible && Window.GetWindow(Root).IsActive && !Get<TextBox>("TreeFilter").IsKeyboardFocused)content.Focus();
                content.ScrollToVerticalOffset(tab.Offset);content.ScrollToHorizontalOffset(tab.Horizontal);
                Btn("CopyCode").IsEnabled=true;
                bool html=IsHtml(path);
                if(!changes && Previewable(path) && (!large || html && new FileInfo(path).Length<=HtmlPreviewLimit))
                {
                    if(html)Get<StackPanel>("HtmlTools").Visibility=Visibility.Visible;
                    else Btn("PreviewToggle").Visibility=Visibility.Visible;
                    bool svg=path.EndsWith(".svg",StringComparison.OrdinalIgnoreCase);
                    TreeLayout();
                    if(tab.SourceOnly!=path)PreviewDocument(svg && tab.SplitPreview==path);
                    else UpdatePreviewActions();
                }
            }
            catch(Exception ex){if(seq==fileSequence){content.Document=new ICSharpCode.AvalonEdit.Document.TextDocument();ChatError(ex,changes?"读取更改失败":"读取文件失败");}}
            finally{if(seq==fileSequence)loading.Visibility=Visibility.Collapsed;}
            if(seq==fileSequence)Btn("CodeChanges").IsEnabled=changes || Btn("CopyCode").IsEnabled && currentRevision!=null && currentRevision.ReadOnlyReason==null;
            if(seq==fileSequence)Btn("LocateCode").IsEnabled=path!=null && File.Exists(path);
        }
    }
}
