using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TaskCenter
{
    // 只构建 WPF 文档元素。服务器内容不能作为 XAML 或脚本运行，也不自动请求外部资源。
    static partial class JiraRich
    {
        static readonly Regex tags=new Regex(@"</?(?:a|b|i|u|em|br|strong|p|span|li|[ou]l|hr|img|font|code|pre|blockquote|table|thead|tbody|tr|td|th|div|h[1-6]|s|del|strike|tt)\b[^>]*>",RegexOptions.IgnoreCase);
        static readonly Regex tokens=new Regex(@"(?is)<table\b[^>]*>.*?</table\s*>|</?[a-z][^>]*>|[^<]+|<");
        static readonly Regex hidden=new Regex(@"(?is)<!--.*?-->|<(script|style|iframe|object|svg)\b[^>]*>.*?</\1\s*>");
        static readonly Brush ink=Paint("#172F4A"),muted=Paint("#536E89"),blue=Paint("#155CB1"),line=Paint("#DCE5EF"),pale=Paint("#EEF3F8");
        static Brush Paint(string value)
        {
            var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));b.Freeze();return b;
        }
        static string Attribute(string token,string name)
        {
            var found=Regex.Match(token,@"(?is)\s"+name+@"\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))");
            return WebUtility.HtmlDecode(found.Groups[1].Value+found.Groups[2].Value+found.Groups[3].Value);
        }
        // 只解开被转义的排版标签，代码块里的示例和普通比较符号保持原样。
        static readonly Regex escaped=new Regex(@"(?is)<(pre|code)\b[^>]*>.*?</\1\s*>|&(?:amp;)*(?:lt|#0*60|#x0*3c);/?(?:a|br|b|i|p|div|span|table|thead|tbody|tr|th|td|font|img|strong|em|u|[ou]l|li|h[1-6]|blockquote|script|style|pre|code)\b[^<>]{0,4096}?&(?:amp;)*(?:gt|#0*62|#x0*3e);");
        static string Unwrap(string value)
        {
            if(String.IsNullOrEmpty(value))return "";
            var clean=escaped.Replace(value,m=>{
                string part=m.Value;
                for(int i=0;i<4 && part.StartsWith("&");i++)part=WebUtility.HtmlDecode(part);
                return part;
            });
            return hidden.Replace(Regex.Replace(clean,@"(?i)&(?:amp;)+(nbsp|quot|apos|#160|#39);","&$1;"),"");
        }
        public static bool IsMarkup(string raw){return tags.IsMatch(Unwrap(raw));}
        public static string Field(string raw){return IsMarkup(raw)?Plain(raw):WebUtility.HtmlDecode(raw??"").Trim();}
        public static string EditText(string raw){return IsMarkup(raw)?Plain(raw):raw??"";}
        public static string Pick(string raw,string rendered)
        {
            var value=Unwrap(String.IsNullOrWhiteSpace(rendered)?raw:rendered);
            var source=Unwrap(raw);
            // JEditor 的原始字段本身是 HTML，渲染字段还会带一整套网页编辑按钮。
            if(Regex.IsMatch(source,@"(?i)^\s*<(p|div|table|[ou]l|img|h[1-6]|blockquote|pre)\b") &&
                (!Regex.IsMatch(value,@"(?i)<img\b") || Regex.IsMatch(source,@"(?i)<img\b")))value=source;
            if(String.IsNullOrWhiteSpace(value))return "";
            if(tags.IsMatch(value))return value;
            var html=WebUtility.HtmlEncode(WebUtility.HtmlDecode(value));
            html=Regex.Replace(html,@"(?m)^h([1-6])\.\s+(.+)$","<h$1>$2</h$1>");
            html=Regex.Replace(html,@"(?m)^[*#]\s+","• ");
            html=Regex.Replace(html,@"\{\{([^}\n]+)\}\}","<code>$1</code>");
            html=Regex.Replace(html,@"\*([^*\r\n]+)\*","<strong>$1</strong>");
            html=Regex.Replace(html,@"!([^!|\r\n]+?\.(?:png|gif|jpe?g|bmp|webp))(?:\|[^!\r\n]*)?!","<img alt=\"$1\"/>",RegexOptions.IgnoreCase);
            return html.Replace("\r","").Replace("\n","<br/>");
        }
        public static string Plain(string value)
        {
            if(String.IsNullOrEmpty(value))return "";
            var text=Regex.Replace(Unwrap(value),@"(?i)<(?:br\b[^>]*|/p|/div|/li|/tr|/h\d|/pre)>","\n");
            text=Regex.Replace(text,@"(?i)</t[dh]>","  ");
            return Regex.Replace(WebUtility.HtmlDecode(tags.Replace(text,"")).Replace('\u00a0',' '),@"\n[ \t]*\n+","\n").Trim();
        }
        static Paragraph Para(string text="",double size=14,bool bold=false,Brush color=null)
        {
            var p=new Paragraph{FontSize=size,LineHeight=size+7,Margin=new Thickness(0,0,0,6),
                FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Foreground=color??ink};
            if(text!="")p.Inlines.Add(new Run(text));
            return p;
        }
        static FlowDocument NewDoc()
        {
            return new FlowDocument{PagePadding=new Thickness(0),FontFamily=new FontFamily("Microsoft YaHei UI"),TextAlignment=TextAlignment.Left,Foreground=ink};
        }
        public static void Message(RichTextBox box,string message)
        {
            var doc=NewDoc();doc.Blocks.Add(Para(message));box.Document=doc;
        }
        public static void Display(RichTextBox box,Ticket t,JiraClient api)
        {
            var doc=NewDoc();
            if(String.IsNullOrWhiteSpace(t.RichDescription))doc.Blocks.Add(Para("未填写描述",13,false,muted));
            else Render(doc,t.RichDescription,t,api);
            box.Document=doc;
        }
        static void ChangesTable(FlowDocument doc,JiraNote note,bool labels,JiraClient api)
        {
            var table=new Table{CellSpacing=0,Margin=new Thickness(3,2,0,4)};
            foreach(int n in new[]{1,2,2})table.Columns.Add(new TableColumn{Width=new GridLength(n,GridUnitType.Star)});
            var group=new TableRowGroup();table.RowGroups.Add(group);
            Action<string[],bool> add=(values,head)=>{
                var row=new TableRow();group.Rows.Add(row);
                for(int i=0;i<3;i++)
                {
                    var p=Para(values[i],12,head,i==0 && !head?muted:ink);
                    if(!head && i>0 && (values[0]=="经办人" || values[0]=="报告人") && values[i]!="无" && values[i]!="未分配")
                    {
                        var parts=Regex.Match(values[i],@"^(.*?)\s*\[\s*(.+?)\s*\]$");
                        var user=api.FindPerson(parts.Success?parts.Groups[2].Value:values[i],parts.Success?parts.Groups[1].Value:values[i]);
                        if(user!=null && p.Inlines.FirstInline!=null)user.Attach(p.Inlines.FirstInline);
                    }
                    p.Margin=new Thickness(0);p.TextAlignment=head?TextAlignment.Center:TextAlignment.Left;
                    row.Cells.Add(new TableCell(p){Padding=new Thickness(4,1,5,1)});
                }
            };
            if(labels)add(new[]{"域","原值","新值"},true);
            foreach(var diff in note.Changes)add(diff,false);
            doc.Blocks.Add(table);
        }
        public static void Activity(RichTextBox box,Ticket t,JiraClient api,string kind)
        {
            var doc=NewDoc();
            var notes=kind=="全部"?t.Notes.Concat(t.Creation==null?new JiraNote[0]:new[]{t.Creation}).OrderBy(x=>x.At).ToList():t.Notes.Where(x=>x.Kind==kind).ToList();
            if(t.Warnings.Count>0)doc.Blocks.Add(Para(String.Join("，",t.Warnings),12,false,Brushes.DarkOrange));
            if(notes.Count==0)doc.Blocks.Add(Para("暂无"+(kind=="全部"?"活动记录":kind),13,false,muted));
            bool first=true,columns=true;
            foreach(var note in notes)
            {
                var author=Para("",13);
                author.Margin=new Thickness(0,4,0,2);
                author.Padding=new Thickness(5,7,2,2);
                if(!first){author.BorderBrush=line;author.BorderThickness=new Thickness(0,1,0,0);}
                first=false;
                string person=String.IsNullOrWhiteSpace(note.Author)?"未知用户":note.Author;
                var link=new Run(person){Foreground=blue,Cursor=System.Windows.Input.Cursors.Hand};
                if(note.Person!=null)note.Person.Attach(link);
                link.MouseEnter+=(s,e)=>link.TextDecorations=TextDecorations.Underline;
                link.MouseLeave+=(s,e)=>link.TextDecorations=null;
                var personIcon=ActionIcons.Icon(ActionIcons.Person,blue);
                personIcon.Margin=new Thickness(0,0,5,0);
                author.Inlines.Add(new InlineUIContainer(personIcon){BaselineAlignment=BaselineAlignment.Center});
                author.Inlines.Add(link);
                string action=note.Kind=="注释"?"添加了评论":note.Kind=="工作日志"?"记录了工作":note.Kind=="改动记录"?"进行了改变":"创建问题";
                author.Inlines.Add(new Run(" "+action+"  -  "+note.Time){Foreground=muted,FontSize=12});
                doc.Blocks.Add(author);
                if(note.Changes!=null && note.Changes.Length>0){ChangesTable(doc,note,columns,api);columns=false;}
                else if(!String.IsNullOrEmpty(note.Body))Render(doc,note.Body,t,api);
            }
            box.Document=doc;
        }
        static void RenderTable(FlowDocument doc,string html)
        {
            var table=new Table{CellSpacing=0,Margin=new Thickness(0,5,0,9)};
            var group=new TableRowGroup();table.RowGroups.Add(group);
            int max=0;
            foreach(Match row in Regex.Matches(html,@"(?is)<tr\b[^>]*>(.*?)</tr\s*>"))
            {
                var tr=new TableRow();
                foreach(Match cell in Regex.Matches(row.Groups[1].Value,@"(?is)<t([hd])\b[^>]*>(.*?)</t[hd]\s*>"))
                {
                    bool head=cell.Groups[1].Value.ToLowerInvariant()=="h";
                    tr.Cells.Add(new TableCell(Para(Plain(cell.Groups[2].Value),12,head)){BorderBrush=line,Background=head?pale:Brushes.White,
                        Padding=new Thickness(5,4,5,1),BorderThickness=new Thickness(.5)});
                }
                if(tr.Cells.Count>0){group.Rows.Add(tr);max=Math.Max(max,tr.Cells.Count);}
            }
            if(max==0){doc.Blocks.Add(Para(Plain(html)));return;}
            for(int i=0;i<max;i++)table.Columns.Add(new TableColumn{Width=new GridLength(1,GridUnitType.Star)});
            doc.Blocks.Add(table);
            table.Tag=Tuple.Create(html,new TextRange(table.ContentStart,table.ContentEnd).Text);
        }
        static Inline Item(string text,string href,string site)
        {
            Uri target;
            if(href!="" && Uri.TryCreate(new Uri(site+"/"),href,out target) &&
                (target.Scheme=="https" || target.Scheme=="http") && target.UserInfo=="")
            {
                var link=new Hyperlink(new Run(text)){Tag=target.AbsoluteUri,Foreground=blue,ToolTip=target.AbsoluteUri,FocusVisualStyle=null};
                link.Click+=(s,e)=>{
                    try{if(InlinePrompt.Ask("在浏览器打开链接",target.AbsoluteUri))
                        Process.Start(new ProcessStartInfo(target.AbsoluteUri){UseShellExecute=true});}
                    catch(Exception ex){if(InlinePrompt.Owner!=null && InlinePrompt.Owner.Board!=null)InlinePrompt.Owner.Board.ReportError("无法打开此链接",ex);}
                    e.Handled=true;
                };
                return link;
            }
            return new Run(text);
        }
        internal static JiraFile ImageFile(Ticket ticket,JiraClient api,string tag,string href)
        {
            var alt=Attribute(tag,"alt");
            if(alt=="")alt=Attribute(tag,"title");
            string src=Attribute(tag,"src");
            if(src=="" || src.StartsWith("data:"))src=Attribute(tag,"data-src");
            if(src=="")src=Attribute(tag,"data-original");
            return api.ResolveImage(ticket,src,Attribute(tag,"data-attachment-id"),alt,Attribute(tag,"data-original"),Attribute(tag,"data-src"),href);
        }
        static void Render(FlowDocument doc,string html,Ticket ticket,JiraClient api,bool editing=false,List<ImageTile> pictures=null)
        {
            if(pictures==null)pictures=new List<ImageTile>();
            string site=api.Url;
            var stack=new Stack<int>();
            string href="",mention="";
            int bold=0,italic=0,code=0,strike=0,under=0,quote=0,pre=0;
            Paragraph p=null;
            foreach(Match token in tokens.Matches(html))
            {
                string s=token.Value;
                if(s.Length>1 && s[0]=='<')
                {
                    var tag=Regex.Match(s,@"^<(/?)([a-zA-Z0-9]+)");
                    var name=tag.Groups[2].Value.ToLowerInvariant();
                    int delta=tag.Groups[1].Length>0?-1:1;
                    switch(name)
                    {
                        case "table":
                            p=null;
                            if(delta>0)
                            {
                                RenderTable(doc,s);
                                if(!editing)foreach(Match img in Regex.Matches(s,@"(?is)<img\b[^>]*>"))Render(doc,img.Value,ticket,api,false,pictures);
                            }
                            break;
                        case "p":case "div":case "hr":if(p==null || p.Tag==null)p=null;break;
                        case "b":case "strong":bold=Math.Max(0,bold+delta);break;
                        case "em":case "i":italic=Math.Max(0,italic+delta);break;
                        case "u":under=Math.Max(0,under+delta);break;
                        case "s":case "del":case "strike":strike=Math.Max(0,strike+delta);break;
                        case "code":case "tt":code=Math.Max(0,code+delta);break;
                        case "pre":pre=Math.Max(0,pre+delta);p=null;break;
                        case "blockquote":quote=Math.Max(0,quote+delta);p=null;break;
                        case "a":
                            href=delta>0?Attribute(s,"href"):"";
                            mention=delta>0 && Attribute(s,"class").Contains("user-hover")?Attribute(s,"rel"):"";
                            break;
                        case "h1":case "h2":case "h3":case "h4":case "h5":case "h6":
                            p=null;if(delta<0)break;
                            p=Para("",name=="h1"?19:name=="h2"?17:15,true);
                            p.Margin=new Thickness(0,5,0,8);doc.Blocks.Add(p);break;
                        case "br":
                            if(p==null){p=Para();doc.Blocks.Add(p);}
                            p.Inlines.Add(new LineBreak());break;
                        case "ol":case "ul":
                            p=null;
                            if(delta>0)stack.Push(name=="ol"?1:0);
                            else if(stack.Count>0)stack.Pop();
                            break;
                        case "li":
                            p=null;if(delta<0)break;
                            int number=stack.Count==0?0:stack.Peek();
                            if(number>0){stack.Pop();stack.Push(number+1);}
                            p=Para(number>0?number+".   ":"•   ");
                            p.Margin=new Thickness(Math.Min(50,Math.Max(1,stack.Count)*16),0,0,4);
                            p.TextIndent=-13;p.Tag=true;doc.Blocks.Add(p);break;
                        case "img":
                            var alt=Attribute(s,"alt");
                            if(alt=="")alt=Attribute(s,"title");
                            var file=ImageFile(ticket,api,s,href);
                            p=null;
                            if(file==null)doc.Blocks.Add(new BlockUIContainer(new TextBlock{Text=alt==""?"外部图片":alt,Foreground=muted}){Tag=s});
                            else doc.Blocks.Add(new BlockUIContainer(api.Picture(file,false,pictures)){Tag=s,Margin=new Thickness(0,4,0,6)});
                            break;
                    }
                    continue;
                }
                string text=WebUtility.HtmlDecode(s).Replace('\u00a0',' ');
                if(pre==0)
                {
                    text=Regex.Replace(text,@"\s+"," ");
                    if(p==null)text=text.TrimStart();
                }
                if(text=="")continue;
                if(p==null)
                {
                    p=Para();
                    if(quote>0 || pre>0)
                    {
                        p.BorderBrush=line;p.BorderThickness=new Thickness(3,0,0,0);
                        p.Background=pale;p.Padding=new Thickness(9,6,6,6);
                    }
                    doc.Blocks.Add(p);
                }
                p.Tag=null;
                Inline item=Item(text,href,site);
                if(mention!="")api.FindPerson(mention,text).Attach(item);
                if(bold>0)item.FontWeight=FontWeights.Bold;
                if(italic>0)item.FontStyle=FontStyles.Italic;
                if(strike>0)item.TextDecorations=TextDecorations.Strikethrough;
                if(under>0)item.TextDecorations=TextDecorations.Underline;
                if(code>0 || pre>0){item.FontFamily=new FontFamily("Consolas, Microsoft YaHei UI");item.Background=pale;}
                p.Inlines.Add(item);
            }
        }
    }
}
