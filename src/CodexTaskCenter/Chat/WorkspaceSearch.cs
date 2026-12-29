using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        bool searchContents;
        string nameQuery="",contentQuery="";
        readonly bool[] searchFlags=new bool[3];
        readonly List<Button> searchSwitches=new List<Button>();
        void WireWorkspaceSearch()
        {
            Btn("BrowseFiles").Click+=(s,e)=>SearchMode(false);
            Btn("SearchFilesText").Click+=(s,e)=>SearchMode(true);
            var bar=Get<StackPanel>("TreeOptions");
            var labels=new[]{"区分大小写 (Alt+C)","全词匹配 (Alt+W)","正则表达式 (Alt+R)"};
            foreach(string symbol in new[]{"case-sensitive","whole-word","regex"})
            {
                int pos=searchSwitches.Count;
                var icon=ActionIcons.Icon(FindIcons.Get(symbol),Shade(79));
                var button=new Button{Style=(Style)Root.FindResource("TreeAction"),Content=icon,Width=22,Height=22,Padding=new Thickness(0),ToolTip=labels[pos],Focusable=false,Background=Brushes.Transparent};
                System.Windows.Automation.AutomationProperties.SetName(button,labels[pos]);
                button.Click+=(s,e)=>{
                    bool active=searchFlags[pos]=!searchFlags[pos];
                    icon.Fill=active?InkBrush("#0969BD"):Shade(79);
                    button.Background=active?InkBrush("#E6F2FF"):Brushes.Transparent;
                    RefreshProjectTree();
                };
                bar.Children.Add(button);searchSwitches.Add(button);
            }
            var input=Get<TextBox>("TreeFilter");
            input.TextChanged+=(s,e)=>RefreshProjectTree();
            input.PreviewKeyDown+=(s,e)=>{
                if(!searchContents)return;
                var key=e.Key==Key.System?e.SystemKey:e.Key;
                if(Keyboard.Modifiers==ModifierKeys.Alt)
                {
                    int i=Array.IndexOf(new[]{Key.C,Key.W,Key.R},key);
                    if(i>=0){e.Handled=true;searchSwitches[i].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                }
                else if(key==Key.Enter){e.Handled=true;RefreshProjectTree();}
            };
        }
        void SearchMode(bool contents)
        {
            var tab=selectedTab;
            if(tab==null || tab.Kind!=PageType.File)return;
            var input=Get<TextBox>("TreeFilter");
            if(contents!=searchContents)
            {
                if(contents)nameQuery=input.Text;else contentQuery=input.Text;
                searchContents=contents;
                input.Text=contents?contentQuery:nameQuery;
            }
            tab.Tree=true;TreeLayout();
            foreach(var b in new[]{Btn("BrowseFiles"),Btn("SearchFilesText")})
            {
                bool on=(b==Btn("SearchFilesText"))==contents;
                b.Background=on?InkBrush("#E6F2FF"):Brushes.Transparent;
                b.Foreground=on?InkBrush("#0969BD"):Shade(80);
            }
            var hint=Get<TextBlock>("TreeHint");
            hint.Text=contents?"搜索内容":"筛选文件...";
            System.Windows.Automation.AutomationProperties.SetName(input,hint.Text);
            Get<StackPanel>("TreeOptions").Visibility=Get<TextBlock>("TreeStatus").Visibility=contents?Visibility.Visible:Visibility.Collapsed;
            RefreshProjectTree();input.Focus();input.SelectAll();
        }
        sealed class SearchLine
        {
            internal string Path,Before,Value,After;
            internal int Line,Offset;
        }
        const int HitLimit=500;
        static List<SearchLine> ScanWorkspace(string root,Regex regex,Dictionary<string,string> buffers,CancellationToken token)
        {
            var result=new List<SearchLine>();
            foreach(var path in EnumerateFiles(root,token))
            {
                token.ThrowIfCancellationRequested();
                string text;
                if(!buffers.TryGetValue(path,out text))
                {
                    try
                    {
                        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                        {
                            if(stream.Length>FileRevision.EditLimit)continue;
                            using(var reader=new StreamReader(stream,new UTF8Encoding(false,true),true))
                                text=reader.ReadToEnd();
                        }
                    }
                    catch(IOException){continue;}
                    catch(UnauthorizedAccessException){continue;}
                    catch(DecoderFallbackException){continue;}
                    if(text.IndexOf('\0')>=0)continue;
                }
                int line=1,lineStart=0,scanned=0;
                for(var m=regex.Match(text);m.Success;m=m.NextMatch())
                {
                    token.ThrowIfCancellationRequested();
                    for(int p=scanned;p<m.Index;p++)
                        if(text[p]=='\n' || text[p]=='\r' && (p+1==text.Length || text[p+1]!='\n')){line++;lineStart=p+1;}
                    scanned=m.Index;
                    int end=m.Index+m.Length,tail=end;
                    while(tail<text.Length && tail<end+85 && text[tail]!='\n' && text[tail]!='\r')tail++;
                    int left=Math.Max(lineStart,m.Index-14);
                    result.Add(new SearchLine{Path=path,Line=line,Offset=m.Index,
                        Before=(left>lineStart?"…":"")+text.Substring(left,m.Index-left).TrimStart(),
                        Value=m.Value,After=text.Substring(end,tail-end)});
                    if(result.Count>=HitLimit)return result;
                }
            }
            return result;
        }
        async Task SearchWorkspace(SideTab tab,string query,TreeView tree,CancellationToken token)
        {
            var status=Get<TextBlock>("TreeStatus");
            status.Text="";
            if(query.Length==0)return;
            await Task.Delay(220,token);
            Regex regex;
            try
            {
                string expr=searchFlags[2]?query:Regex.Escape(query);
                if(searchFlags[1])expr=@"(?<!\w)(?:"+expr+@")(?!\w)";
                regex=new Regex(expr,RegexOptions.Multiline|RegexOptions.CultureInvariant|
                    (searchFlags[0]?RegexOptions.None:RegexOptions.IgnoreCase),TimeSpan.FromMilliseconds(100));
            }
            catch(ArgumentException){status.Text="正则表达式无效";return;}
            status.Text="正在搜索…";
            // 在界面线程快照未保存内容。后台扫描不能直接操作编辑器或访问其他工作区。
            string root=tab.TreeRoot;
            var buffers=unsaved.Where(e=>e.Key.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                .ToDictionary(e=>e.Key,e=>e.Value.Document.Text,StringComparer.OrdinalIgnoreCase);
            List<SearchLine> hits;
            try{hits=await Task.Run(()=>ScanWorkspace(root,regex,buffers,token),token);}
            catch(RegexMatchTimeoutException){if(!token.IsCancellationRequested)status.Text="正则表达式超时，请缩小范围";return;}
            if(closed || token.IsCancellationRequested || tab!=selectedTab || !tab.Tree)return;
            var groups=hits.GroupBy(h=>h.Path).ToList();
            status.Text=hits.Count==0?"没有匹配的结果":(hits.Count==HitLimit?"仅显示前 ":"")+hits.Count+" 个结果，"+groups.Count+" 个文件";
            foreach(var group in groups)
            {
                var node=TreeEntry(Path.GetFileName(group.Key),FileGlyph.For(group.Key,15));
                var label=(DockPanel)node.Header;
                var name=(TextBlock)label.Children[1];
                string parent=Path.GetDirectoryName(group.Key.Substring(root.TrimEnd('\\').Length+1));
                name.Inlines.Add(new Run("  "+parent){Foreground=Shade(135),FontSize=11});
                var badge=new TextBlock{Text=group.Count().ToString(),Foreground=Shade(104),Margin=new Thickness(5,0,2,0),VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(badge,Dock.Right);label.Children.Insert(0,badge);
                label.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;node.IsExpanded=!node.IsExpanded;};
                node.IsExpanded=groups.Count<10 || tree.Items.Count==0;
                tree.Items.Add(node);
                foreach(var hit in group)
                {
                    var row=TreeEntry("");
                    var snippet=(TextBlock)((DockPanel)row.Header).Children[0];
                    snippet.Inlines.Add(new Run(hit.Line+"  "){Foreground=Shade(130)});
                    snippet.Inlines.Add(new Run(hit.Before));
                    snippet.Inlines.Add(new Run(hit.Value.Length>85?hit.Value.Substring(0,85)+"…":hit.Value){Background=InkBrush("#BCEBD9")});
                    snippet.Inlines.Add(new Run(hit.After));
                    row.Tag=hit;row.Cursor=Cursors.Hand;
                    row.MouseLeftButtonUp+=async(s,e)=>{e.Handled=true;await OpenSearchResult(tab,hit);};
                    row.KeyDown+=async(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;await OpenSearchResult(tab,hit);}};
                    node.Items.Add(row);
                }
            }
        }
        async Task OpenSearchResult(SideTab tab,SearchLine hit)
        {
            if(closed || selectedTab!=tab || dir!=tab.TreeRoot || !UnderTree(dir,hit.Path))return;
            if(Get<DockPanel>("CodeTools").ActualWidth<460)tab.Tree=false;
            bool load=tab!=editedTab || tab.Changes || tab.Path!=hit.Path || PreviewVisible || currentRevision==null;
            tab.Path=hit.Path;tab.SourceOnly=hit.Path;tab.SplitPreview=null;tab.Changes=false;
            tab.Rename(Path.GetFileName(hit.Path));
            if(load)await LoadFile(tab,false);
            else TreeLayout();
            if(closed || tab!=selectedTab || editedTab!=tab || tab.Path!=hit.Path)return;
            var editor=SourceText;
            if(hit.Offset+hit.Value.Length>editor.Document.TextLength || editor.Document.GetText(hit.Offset,hit.Value.Length)!=hit.Value)
            {RefreshProjectTree();return;}
            editor.Select(hit.Offset,hit.Value.Length);
            editor.ScrollToLine(hit.Line);editor.TextArea.Caret.BringCaretToView();editor.Focus();
        }
    }
}
