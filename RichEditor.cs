using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    static partial class JiraRich
    {
        internal static FlowDocument StartDocument(string html,Ticket ticket,JiraClient api)
        {
            var doc=NewDoc();
            if(IsMarkup(html))Render(doc,Unwrap(html),ticket,api,true);
            else doc.Blocks.Add(Para(html??""));
            if(doc.Blocks.Count==0 || !(doc.Blocks.LastBlock is Paragraph))doc.Blocks.Add(Para());
            return doc;
        }
        static string WrapHtml(string text,string tag){return "<"+tag+">"+text+"</"+tag+">";}
        static string InlineHtml(Inline item)
        {
            var run=item as Run;var span=item as Span;var link=item as Hyperlink;
            if(item is LineBreak)return "<br/>";
            string value=run!=null?WebUtility.HtmlEncode(run.Text).Replace("\r","").Replace("\n","<br/>"):span!=null?String.Concat(span.Inlines.Select(InlineHtml)):"";
            if(link!=null)
            {
                var href=link.Tag as string;
                if(!String.IsNullOrEmpty(href))value="<a href=\""+WebUtility.HtmlEncode(href)+"\">"+value+"</a>";
            }
            if(run!=null)
            {
                if(item.FontWeight.ToOpenTypeWeight()>=600)value=WrapHtml(value,"strong");
                if(item.FontStyle==FontStyles.Italic)value=WrapHtml(value,"em");
                if(item.TextDecorations!=null && item.TextDecorations.Any(x=>x.Location==TextDecorationLocation.Underline))value=WrapHtml(value,"u");
                if(item.TextDecorations!=null && item.TextDecorations.Any(x=>x.Location==TextDecorationLocation.Strikethrough))value=WrapHtml(value,"s");
                if(item.FontFamily.Source.StartsWith("Consolas"))value=WrapHtml(value,"code");
            }
            return value;
        }
        static string BlocksHtml(BlockCollection blocks)
        {
            var output=new StringBuilder();
            foreach(var b in blocks)
            {
                if(b is BlockUIContainer)
                {
                    string image=b.Tag as string;
                    if(image!=null && Regex.IsMatch(image,@"(?i)^<img\b") && !Regex.IsMatch(image,@"(?i)\son\w+\s*=|javascript:"))output.Append(image);
                    continue;
                }
                var p=b as Paragraph;var list=b as System.Windows.Documents.List;var table=b as Table;
                if(p!=null)
                {
                    string body=String.Concat(p.Inlines.Select(InlineHtml));
                    string align=p.TextAlignment==TextAlignment.Center?"center":p.TextAlignment==TextAlignment.Right?"right":"";
                    output.Append(align==""?"<p>":"<p style=\"text-align:"+align+"\">").Append(body==""?"<br/>":body).Append("</p>");
                }
                else if(list!=null)
                {
                    var content=String.Concat(list.ListItems.Select(x=>WrapHtml(BlocksHtml(x.Blocks),"li")));
                    output.Append(WrapHtml(content,list.MarkerStyle==TextMarkerStyle.Decimal?"ol":"ul"));
                }
                else if(table!=null)
                {
                    var cells=new StringBuilder();
                    foreach(var group in table.RowGroups)
                    foreach(var row in group.Rows)
                        cells.Append(WrapHtml(String.Concat(row.Cells.Select(c=>WrapHtml(BlocksHtml(c.Blocks),"td"))),"tr"));
                    var original=table.Tag as Tuple<string,string>;
                    var now=new TextRange(table.ContentStart,table.ContentEnd).Text;
                    output.Append(original!=null && original.Item2==now?original.Item1:WrapHtml(cells.ToString(),"table"));
                }
                else if(b is Section)output.Append(BlocksHtml(((Section)b).Blocks));
            }
            return output.ToString();
        }
        internal static string Export(FlowDocument doc)
        {
            var html=BlocksHtml(doc.Blocks);
            if(!Regex.IsMatch(html,@"(?i)<(?:img|table)\b") && Plain(html)=="")return "";
            return html;
        }
    }

    sealed class RichEditor
    {
        public readonly RichTextBox Input;
        public readonly StackPanel View=new StackPanel();
        readonly string initial,original;
        public string Text {get{return new TextRange(Input.Document.ContentStart,Input.Document.ContentEnd).Text.Trim();}}
        public string Html {get{return JiraRich.Export(Input.Document);}}
        public bool Changed {get{return initial!=Html;}}
        public string Value
        {
            get
            {
                var html=Html;
                if(html==initial)return original;
                if(!JiraRich.IsMarkup(original) && Regex.IsMatch(html,@"^<p>[^<]*</p>$") && !Text.Contains("<"))return Text;
                return html;
            }
        }
        public RichEditor(string source,Ticket ticket,JiraClient api)
        {
            original=source??"";
            var wrapper=new Border{BorderBrush=new SolidColorBrush(Color.FromRgb(206,214,226)),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(5)};
            var stack=new StackPanel();wrapper.Child=stack;View.Children.Add(wrapper);
            var bar=new WrapPanel{Margin=new Thickness(3)};
            stack.Children.Add(new Border{Background=Brushes.WhiteSmoke,BorderBrush=Brushes.Gainsboro,BorderThickness=new Thickness(0,0,0,1),Child=bar});
            Input=new RichTextBox{Style=null,BorderThickness=new Thickness(0),Padding=new Thickness(8,6,8,6),Background=Brushes.White,
                IsDocumentEnabled=false,MinHeight=140,MaxHeight=310,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                Document=JiraRich.StartDocument(original,ticket,api),AllowDrop=false,IsUndoEnabled=true};
            DataObject.AddPastingHandler(Input,(s,e)=>{
                if(e.DataObject.GetDataPresent(DataFormats.UnicodeText))e.FormatToApply=DataFormats.UnicodeText;
                else e.CancelCommand();
            });
            stack.Children.Add(Input);
            initial=Html;
            Action<string,string,RoutedCommand> add=(glyph,title,command)=>{
                var b=new Button{Content=glyph,ToolTip=title,Focusable=false,Height=28,MinWidth=28,Margin=new Thickness(1,0,1,0),Background=Brushes.Transparent,
                    FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=13,Padding=new Thickness(6,4,6,4),Command=command,CommandTarget=Input};
                System.Windows.Automation.AutomationProperties.SetName(b,title);bar.Children.Add(b);
            };
            add("\uE7A7","撤销",ApplicationCommands.Undo);add("\uE7A6","重做",ApplicationCommands.Redo);
            add("\uE8DD","加粗",EditingCommands.ToggleBold);add("\uE8DB","下划线",EditingCommands.ToggleUnderline);add("\uE8DC","斜体",EditingCommands.ToggleItalic);
            add("\uE8FD","项目符号",EditingCommands.ToggleBullets);add("\uE8D2","编号列表",EditingCommands.ToggleNumbering);
            add("\uE8E4","左对齐",EditingCommands.AlignLeft);add("\uE8E3","居中",EditingCommands.AlignCenter);add("\uE8E2","右对齐",EditingCommands.AlignRight);
            add("\uE71B","插入链接",null);
            var link=(Button)bar.Children[bar.Children.Count-1];
            var line=new DockPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(6)};
            var url=new TextBox{ToolTip="https://",MinWidth=60};
            var apply=new Button{Content="插入"};var cancel=new Button{Content="取消"};
            DockPanel.SetDock(cancel,Dock.Right);DockPanel.SetDock(apply,Dock.Right);line.Children.Add(cancel);line.Children.Add(apply);line.Children.Add(url);
            stack.Children.Insert(1,line);
            link.Click+=(s,e)=>{line.Visibility=Visibility.Visible;url.Focus();};
            cancel.Click+=(s,e)=>{line.Visibility=Visibility.Collapsed;Input.Focus();};
            apply.Click+=(s,e)=>{
                Uri dest;
                if(!Uri.TryCreate(url.Text.Trim(),UriKind.Absolute,out dest) || (dest.Scheme!="https" && dest.Scheme!="http") || dest.UserInfo!=""){url.SelectAll();url.Focus();return;}
                try
                {
                    var start=Input.Selection.Start;
                    var text=Input.Selection.IsEmpty?dest.AbsoluteUri:Input.Selection.Text;
                    Input.Selection.Text="";
                    var tag=new Hyperlink(new Run(text),start){Tag=dest.AbsoluteUri,ToolTip=dest.AbsoluteUri};
                    Input.CaretPosition=tag.ElementEnd;line.Visibility=Visibility.Collapsed;Input.Focus();
                }
                catch(InvalidOperationException){url.ToolTip="请在同一段内选择链接文本。";}
            };
            add("\uE943","行内代码",null);
            ((Button)bar.Children[bar.Children.Count-1]).Click+=(s,e)=>Input.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty,new FontFamily("Consolas"));
            add("\uE75C","清除格式",null);
            ((Button)bar.Children[bar.Children.Count-1]).Click+=(s,e)=>Input.Selection.ClearAllProperties();
        }
    }
}
