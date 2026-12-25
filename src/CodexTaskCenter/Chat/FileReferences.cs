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
    static class FileReferences
    {
        static readonly Regex pathPattern=new Regex(@"@""\./(?<file>[^""\r\n]+)""");
        static readonly Brush blue=new SolidColorBrush(Color.FromRgb(0,104,222));
        static readonly Geometry icon=Geometry.Parse("M9 1.5 H4 A1.5 1.5 0 0 0 2.5 3 V13 A1.5 1.5 0 0 0 4 14.5 H12 A1.5 1.5 0 0 0 13.5 13 V6 Z M9 1.5 V5 A1 1 0 0 0 10 6 H13.5");
        internal static bool Contains(string text){return pathPattern.IsMatch(text);}
        static InlineUIContainer Link(string path,TextPointer position=null)
        {
            var name=path.Substring(path.LastIndexOf('/')+1);
            var row=new StackPanel{Orientation=Orientation.Horizontal,ToolTip=path,Tag="@\"./"+path+"\"",Cursor=Cursors.IBeam,Margin=new Thickness(1,0,1,0)};
            System.Windows.Automation.AutomationProperties.SetName(row,path);
            row.Children.Add(new System.Windows.Shapes.Path{Data=icon,Width=15,Height=16,Stroke=blue,StrokeThickness=1.2,StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center});
            row.Children.Add(new TextBlock{Text=name,Foreground=blue,Margin=new Thickness(3,0,0,0),FontSize=14,MaxWidth=256,
                TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
            var link=position==null?new InlineUIContainer(row):new InlineUIContainer(row,position);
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
            editor.Document=new FlowDocument(line){PagePadding=new Thickness(0),FontSize=14,FontFamily=editor.FontFamily};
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
        internal static void CopyAsText(RichTextBox editor)
        {
            DataObject.AddCopyingHandler(editor,(s,e)=>{
                if(editor.Selection.IsEmpty)return;
                string text=Read(editor.Selection.Start,editor.Selection.End);
                e.DataObject.SetData(DataFormats.UnicodeText,text);
                e.DataObject.SetData(DataFormats.Text,text);
            });
        }
    }
}
