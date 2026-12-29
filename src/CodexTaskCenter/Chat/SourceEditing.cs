using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        sealed class SourceBuffer
        {
            internal string Path;
            internal SideTab Owner;
            internal TextDocument Document;
            internal FileRevision Revision;
            internal int Caret;
            internal bool Saving;
        }

        // 文件树共用一个编辑控件。只在内存里保留未保存的文档和撤销栈。
        readonly Dictionary<string,SourceBuffer> unsaved=new Dictionary<string,SourceBuffer>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,List<FrameworkElement>> fileDots=new Dictionary<string,List<FrameworkElement>>(StringComparer.OrdinalIgnoreCase);
        SourceBuffer activeSource;
        SideTab editedTab;

        void AddFileDot(TreeViewItem row,string path)
        {
            var dot=new System.Windows.Shapes.Ellipse{Width=6,Height=6,Fill=Shade(151),VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(6,0,5,0),Visibility=unsaved.ContainsKey(path)?Visibility.Visible:Visibility.Collapsed};
            System.Windows.Automation.AutomationProperties.SetName(dot,"未保存");
            DockPanel.SetDock(dot,Dock.Right);
            ((DockPanel)row.Header).Children.Insert(0,dot);
            List<FrameworkElement> marks;
            if(!fileDots.TryGetValue(path,out marks))fileDots[path]=marks=new List<FrameworkElement>();
            marks.Add(dot);
        }

        static bool InTab(SourceBuffer file,SideTab tab)
        {
            return tab==null || file.Owner==tab || String.Equals(file.Path,tab.Path,StringComparison.OrdinalIgnoreCase);
        }
        void UpdateTabDot(SideTab tab)
        {
            if(tab.UnsavedDot!=null)tab.UnsavedDot.Visibility=tab.Path!=null && unsaved.ContainsKey(tab.Path)?Visibility.Visible:Visibility.Collapsed;
        }
        void SetDirty(SourceBuffer source,bool dirty)
        {
            if(unsaved.ContainsKey(source.Path)==dirty)return;
            if(dirty)unsaved[source.Path]=source;
            else unsaved.Remove(source.Path);
            List<FrameworkElement> dots;
            if(fileDots.TryGetValue(source.Path,out dots))
                foreach(var dot in dots)dot.Visibility=dirty?Visibility.Visible:Visibility.Collapsed;
            foreach(var tab in sideTabs)UpdateTabDot(tab);
            ListUnsaved(selectedTab);
        }

        SourceBuffer CreateSource(SideTab tab,string path,FileRevision revision)
        {
            var file=new SourceBuffer{Path=path,Owner=tab,Revision=revision,Document=new TextDocument(revision.Text)};
            var history=file.Document.UndoStack;
            history.MarkAsOriginalFile();
            history.PropertyChanged+=(s,e)=>{
                if(e.PropertyName=="IsOriginalFile" && !file.Saving)SetDirty(file,!history.IsOriginalFile);
            };
            return file;
        }

        static bool HasEdits(Workspace w,ChatView view)
        {
            return view.unsaved.Keys.Any(path=>w.Contains(path));
        }
        internal static bool UnsavedIn(Workspace w){return views.Any(view=>HasEdits(w,view));}
        internal static bool CanCloseEditors()
        {
            var files=views.SelectMany(view=>view.unsaved.Values).ToArray();
            if(files.Length==0)return true;
            if(files.Any(file=>file.Saving))return false;
            return InlinePrompt.Ask("还有未保存的文件",FileList(files)+"\n\n退出会丢失未保存的修改。",null,"放弃并退出","返回编辑",danger:true);
        }
        static string FileList(SourceBuffer[] files)
        {
            return String.Join("\n",files.Select(file=>
            {
                string root=(file.Owner.TreeRoot??"").TrimEnd('\\')+"\\";
                string rel=file.Path.StartsWith(root,StringComparison.OrdinalIgnoreCase)?file.Path.Substring(root.Length):file.Path;
                string folder=Path.GetDirectoryName(rel);
                return "•  "+Path.GetFileName(rel)+(String.IsNullOrEmpty(folder)?"":"    ·    "+folder);
            }));
        }
        async Task<bool> ConfirmFileClose(SideTab tab)
        {
            var files=unsaved.Values.Where(file=>InTab(file,tab)).ToArray();
            if(files.Length==0)return true;
            if(files.Any(file=>file.Saving))return false;
            bool discard=false;
            bool save=InlinePrompt.Ask("要保存对 "+files.Length+" 个文件的修改吗？",
                FileList(files)+"\n\n选择不保存将丢弃这些修改。",null,files.Length==1?"保存":"全部保存","取消",()=>discard=true);
            if(!save && !discard)return false;
            foreach(var file in files)
            {
                if(discard)SetDirty(file,false);
                else if(!await SaveSource(file))return false;
            }
            return !unsaved.Values.Any(file=>InTab(file,tab));
        }

        async Task<bool> SaveSource(SourceBuffer file)
        {
            if(file==null || file.Saving || Removing(file.Path))return false;
            if(!unsaved.ContainsKey(file.Path))return true;
            if(!UnderTree(dir,file.Path))
            {
                if(!InlinePrompt.Ask("保存到原目录？","此文件属于切换前的目录。保存将写入原文件，当前工作区的同名文件不会改变。\n\n"+file.Path,
                    null,"保存到原目录","取消",danger:true))return false;
                if(closed || file.Saving || Removing(file.Path) || !unsaved.ContainsKey(file.Path))return false;
            }
            file.Saving=true;
            var text=file.Document.Text;
            try
            {
                var saved=await Task.Run(()=>file.Revision.Save(text));
                file.Revision=saved;
                if(activeSource==file)currentRevision=saved;
                // 后台写入期间用户仍可输入，不能把更新的内容标成已保存。
                bool same=file.Document.Text==text;
                if(same)file.Document.UndoStack.MarkAsOriginalFile();
                else file.Document.UndoStack.DiscardOriginalFileMarker();
                SetDirty(file,!same);
                if(!closed && activeSource==file && SplitVisible)RefreshSavedSvg(text);
                if(!closed && same && activeSource==file && selectedTab==editedTab && PreviewVisible && IsHtml(file.Path))
                    PreviewDocument();
                if(!closed && selectedTab!=null && selectedTab.Kind==PageType.File && selectedTab.Tree)RefreshProjectTree();
                return same;
            }
            catch(Exception ex){ChatError(ex,"保存 "+Path.GetFileName(file.Path)+" 失败");return false;}
            finally{file.Saving=false;}
        }

        void ConfigureEditor(TextEditor editor)
        {
            editor.PreviewKeyDown+=(s,e)=>{
                var key=e.Key==Key.System?e.SystemKey:e.Key;
                if(EditorShortcut(editor,key,Keyboard.Modifiers))e.Handled=true;
            };
        }
        bool EditorShortcut(TextEditor editor,Key key,ModifierKeys mods)
        {
            if(mods==ModifierKeys.Alt && key==Key.L && fileSearchPanel!=null && !fileSearchPanel.IsClosed)
            {
                fileSearchPanel.ToggleScope();return true;
            }
            if(mods==ModifierKeys.Alt && key==Key.Z)
            {
                editor.WordWrap=!editor.WordWrap;return true;
            }
            if(mods==ModifierKeys.Control)
            {
                if((key==Key.F || key==Key.H) && fileSearchPanel!=null){fileSearchPanel.Open(key==Key.H);return true;}
                if(key==Key.W){CloseTab(selectedTab);return true;}
            }
            if(key==Key.F3 && fileSearchPanel!=null){fileSearchPanel.Move(mods==ModifierKeys.Shift?-1:1);return true;}
            if(editor.IsReadOnly || activeSource==null)return false;
            if(mods==ModifierKeys.Control && key==Key.S){SaveActive();return true;}
            if(mods==ModifierKeys.Control && key==Key.Z){editor.Undo();return true;}
            if((mods==ModifierKeys.Control && key==Key.Y) || (mods==(ModifierKeys.Control|ModifierKeys.Shift) && key==Key.Z))
            {editor.Redo();return true;}
            if(mods==(ModifierKeys.Control|ModifierKeys.Shift) && key==Key.K)
            {
                var doc=editor.Document;
                var first=doc.GetLineByOffset(editor.SelectionStart);
                int end=editor.SelectionStart+Math.Max(0,editor.SelectionLength-1);
                var last=doc.GetLineByOffset(end);
                int start=first.Offset;
                if(last.NextLine==null && first.PreviousLine!=null)start=first.PreviousLine.EndOffset;
                doc.Remove(start,last.Offset+last.TotalLength-start);
                return true;
            }
            if((mods==ModifierKeys.Alt || mods==(ModifierKeys.Alt|ModifierKeys.Shift)) && (key==Key.Up || key==Key.Down))
            {
                MoveSourceLines(editor,key==Key.Down,(mods&ModifierKeys.Shift)!=0);return true;
            }
            return false;
        }
        async void SaveActive(){await SaveSource(activeSource);}
        static void MoveSourceLines(TextEditor editor,bool down,bool copy)
        {
            var doc=editor.Document;
            int offset=editor.SelectionStart,length=editor.SelectionLength;
            var first=doc.GetLineByOffset(offset);
            var last=doc.GetLineByOffset(offset+Math.Max(0,length-1));
            var other=down?last.NextLine:first.PreviousLine;
            if(!copy && other==null)return;
            int start=first.Offset,end=last.EndOffset;
            var block=doc.GetText(start,end-start);
            var separator=first.DelimiterLength>0?first:first.PreviousLine;
            string newline=separator==null?Environment.NewLine:doc.GetText(separator.EndOffset,separator.DelimiterLength);
            if(copy)
            {
                doc.Insert(end,newline+block);
                if(down)offset+=block.Length+newline.Length;
            }
            else
            {
                var neighbor=doc.GetText(other.Offset,other.Length);
                var between=down?last:other;
                newline=doc.GetText(between.EndOffset,between.DelimiterLength);
                int span=neighbor.Length+newline.Length;
                doc.Replace(down?start:other.Offset,block.Length+span,down?neighbor+newline+block:block+newline+neighbor);
                offset+=down?span:-span;
            }
            editor.Select(offset,Math.Min(length,doc.TextLength-offset));
        }
    }
}
