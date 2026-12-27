using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    // 引用保存相对路径。首次发送创建工作区后，同一个引用仍然指向工作区内的文件。
    static partial class FileReferences
    {
        static readonly Regex pathPattern=new Regex(@"@""(?:\./(?<file>[^""\r\n]+)|(?<file>[A-Za-z]:/[^""\r\n]+))""");
        internal static bool Contains(string text){return pathPattern.IsMatch(text);}
        static InlineUIContainer Link(string path,TextPointer position=null)
        {
            var name=path.Substring(path.LastIndexOf('/')+1);
            // 行内引用整体换行。只有文件名比整行还长时，才允许在名称内部折行。
            var row=new DockPanel{UseLayoutRounding=false};
            var glyph=FileGlyph.Reference(name);
            row.Children.Add(glyph);
            var title=new TextBlock{Text=name,Foreground=FileGlyph.ReferenceBrush,Margin=new Thickness(4,0,0,0),FontSize=14,
                FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI"),FontWeight=FontWeights.SemiBold,
                TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
            TextOptions.SetTextFormattingMode(row,TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(row,TextRenderingMode.Grayscale);
            row.Children.Add(title);
            var button=new Button{Content=row,Tag=Token(path),CommandParameter=path,Cursor=Cursors.Hand,Focusable=false,
                Margin=new Thickness(0),Padding=new Thickness(0),Background=Brushes.Transparent,UseLayoutRounding=false};
            button.SetResourceReference(FrameworkElement.StyleProperty,"fileRow");
            System.Windows.Automation.AutomationProperties.SetName(button,"打开 "+path);
            button.MouseEnter+=(s,e)=>title.TextDecorations=TextDecorations.Underline;
            button.MouseLeave+=(s,e)=>title.TextDecorations=null;
            var link=position==null?new InlineUIContainer(button):new InlineUIContainer(button,position);
            link.BaselineAlignment=BaselineAlignment.Center;
            return link;
        }
        internal static void Insert(RichTextBox editor,TextPointer start,TextPointer end,string path)
        {
            using(editor.DeclareChangeBlock())
            {
                editor.Selection.Select(start,end);
                editor.Selection.Text="";
                var link=Link(path,editor.Selection.Start);
                var after=link.ElementEnd.GetInsertionPosition(LogicalDirection.Forward);
                editor.Selection.Select(after,after);
            }
        }
        internal static void Set(RichTextBox editor,string value)
        {
            var line=new Paragraph{Margin=new Thickness(0)};
            string text=value??"";
            int at=0;
            foreach(Match m in pathPattern.Matches(text))
            {
                if(m.Index>at)line.Inlines.Add(new Run(text.Substring(at,m.Index-at)));
                line.Inlines.Add(Link(m.Groups["file"].Value));
                at=m.Index+m.Length;
            }
            if(at<text.Length)line.Inlines.Add(new Run(text.Substring(at)));
            editor.Document=new FlowDocument(line){PagePadding=new Thickness(0),FontSize=14,FontFamily=editor.FontFamily,LineHeight=editor.IsReadOnly?23:20};
            editor.CaretPosition=line.ContentEnd;
        }
        internal static string Read(TextPointer start,TextPointer end)
        {
            var text=new StringBuilder();
            for(var p=start;p!=null && p.CompareTo(end)<0;p=p.GetNextContextPosition(LogicalDirection.Forward))
            {
                var context=p.GetPointerContext(LogicalDirection.Forward);
                if(context==TextPointerContext.Text)
                {
                    var run=p.GetTextInRun(LogicalDirection.Forward);
                    text.Append(run,0,Math.Min(run.Length,p.GetOffsetToPosition(end)));
                }
                else if(context==TextPointerContext.EmbeddedElement)
                {
                    var file=p.GetAdjacentElement(LogicalDirection.Forward) as FrameworkElement;
                    if(file!=null)text.Append(file.Tag as string);
                }
                else if(context==TextPointerContext.ElementStart)
                {
                    var next=p.GetAdjacentElement(LogicalDirection.Forward);
                    if(next is LineBreak || (next is Paragraph && ((Paragraph)next).PreviousBlock!=null))text.Append("\n");
                }
            }
            return text.ToString();
        }
        internal static string Read(RichTextBox editor){return Read(editor.Document.ContentStart,editor.Document.ContentEnd);}
        // 相邻引用只补视觉间距，保留输入的空格以及原有剪贴板和发送内容。
        static void SpaceLinks(RichTextBox editor)
        {
            foreach(var block in editor.Document.Blocks)
            {
                var line=block as Paragraph;
                if(line==null)continue;
                Button previous=null;
                foreach(var inline in line.Inlines)
                {
                    if(previous!=null && inline is Run && String.IsNullOrEmpty(((Run)inline).Text))continue;
                    var link=inline as InlineUIContainer;
                    var next=link==null?null:link.Child as Button;
                    if(previous!=null)previous.Margin=new Thickness(0,0,next!=null?5:0,0);
                    previous=next;
                }
                if(previous!=null)previous.Margin=new Thickness(0);
            }
        }
        internal static void Wire(RichTextBox editor,Func<string> folder,Action<string> open)
        {
            editor.TextChanged+=(s,e)=>SpaceLinks(editor);
            editor.AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                var button=e.OriginalSource as Button;
                if(button==null || !(button.CommandParameter is string))return;
                e.Handled=true;
                open((string)button.CommandParameter);
            }));
            DataObject.AddCopyingHandler(editor,(s,e)=>{
                if(editor.Selection.IsEmpty)return;
                string text=Read(editor.Selection.Start,editor.Selection.End);
                WriteClipboard(e.DataObject,text,folder());
            });
        }
    }
}
