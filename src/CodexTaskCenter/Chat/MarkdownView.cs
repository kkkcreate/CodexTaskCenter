using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Markdig.Extensions.TaskLists;
using MdTable=Markdig.Extensions.Tables.Table;
using MdRow=Markdig.Extensions.Tables.TableRow;
using MdCell=Markdig.Extensions.Tables.TableCell;
using Doc=System.Windows.Documents;

namespace TaskCenter
{
    static class EmbeddedLibraries
    {
        internal static void Register()
        {
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,args)=>{
                var name=new AssemblyName(args.Name).Name;
                var prefix=name.StartsWith("Microsoft.Web.WebView2.",StringComparison.Ordinal)?"Terminal.":"Markdown.";
                using(var data=Assembly.GetExecutingAssembly().GetManifestResourceStream(prefix+name+".dll"))
                {
                    if(data==null)return null;
                    using(var bytes=new System.IO.MemoryStream())
                    {
                        data.CopyTo(bytes);
                        return Assembly.Load(bytes.ToArray());
                    }
                }
            };
        }
    }

    sealed partial class ChatView
    {
        // 所有助手消息共用语法树和排版。保留原文用于复制，禁用内嵌 HTML。
        sealed class MarkdownView
        {
            static readonly MarkdownPipeline Pipeline=new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().UseTaskLists().UseAutoLinks().DisableHtml().Build();
            static readonly FontFamily Mono=new FontFamily("Consolas, Microsoft YaHei UI");
            readonly ChatView owner;
            public readonly List<string> Images=new List<string>();
            public MarkdownView(ChatView owner){this.owner=owner;}
            public FlowDocument Render(string source)
            {
                var doc=new FlowDocument{FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=14,PagePadding=new Thickness(0),
                    Foreground=Shade(33),TextAlignment=TextAlignment.Left};
                var tree=Markdown.Parse(source,Pipeline);
                Blocks(doc.Blocks,tree);
                return doc;
            }
            void Blocks(BlockCollection blocks,ContainerBlock parent)
            {
                foreach(var node in parent)
                {
                    var quote=node as QuoteBlock;
                    if(quote!=null)
                    {
                        var section=new Section{BorderThickness=new Thickness(3,0,0,0),BorderBrush=Shade(210),Padding=new Thickness(12,0,0,0),
                            Margin=new Thickness(0,5,0,8),Foreground=Shade(85)};
                        Blocks(section.Blocks,quote);
                        blocks.Add(section);continue;
                    }
                    var list=node as ListBlock;
                    if(list!=null)
                    {
                        int start;
                        var items=new Doc.List{Padding=new Thickness(26,0,0,0),Margin=new Thickness(0,1,0,5),
                            MarkerStyle=list.IsOrdered?TextMarkerStyle.Decimal:TextMarkerStyle.Disc};
                        if(list.IsOrdered && int.TryParse(list.OrderedStart,out start) && start>0)items.StartIndex=start;
                        foreach(var child in list.OfType<ListItemBlock>())
                        {
                            var li=new ListItem{Margin=new Thickness(0)};
                            Blocks(li.Blocks,child);
                            items.ListItems.Add(li);
                        }
                        blocks.Add(items);continue;
                    }
                    var table=node as MdTable;
                    if(table!=null){blocks.Add(GridTable(table));continue;}
                    var code=node as CodeBlock;
                    if(code!=null)
                    {
                        var box=new Paragraph{FontFamily=Mono,FontSize=13,Background=Shade(245),LineHeight=20,Padding=new Thickness(12,9,12,9),Margin=new Thickness(0,4,0,9)};
                        var fence=code as FencedCodeBlock;
                        if(fence!=null && !String.IsNullOrWhiteSpace(fence.Info))
                        {
                            box.Inlines.Add(new Run(fence.Info){Foreground=Shade(100),FontSize=12});
                            box.Inlines.Add(new LineBreak());
                        }
                        box.Inlines.Add(new Run(code.Lines.ToString()));
                        blocks.Add(box);continue;
                    }
                    if(node is ThematicBreakBlock)
                    {
                        blocks.Add(new Paragraph{Margin=new Thickness(0,3,0,8),LineHeight=1,FontSize=1,BorderThickness=new Thickness(0,1,0,0),BorderBrush=Shade(223)});
                        continue;
                    }
                    var leaf=node as LeafBlock;
                    if(leaf==null || leaf.Inline==null)continue;
                    var p=new Paragraph{LineHeight=23,Margin=new Thickness(0,0,0,parent is MdCell?0:parent is ListItemBlock?2:7)};
                    var heading=leaf as HeadingBlock;
                    if(heading!=null)
                    {
                        p.FontSize=Math.Max(14,23-2*heading.Level);
                        p.LineHeight=p.FontSize+10;p.FontWeight=FontWeights.SemiBold;
                        p.Margin=new Thickness(0,blocks.Count==0?0:9,0,5);
                    }
                    Inlines(p.Inlines,leaf.Inline,false);
                    if(p.Inlines.Count>0)blocks.Add(p);
                }
            }
            Doc.Table GridTable(MdTable table)
            {
                var view=new Doc.Table{CellSpacing=0,Margin=new Thickness(0,5,0,12),FontSize=13};
                var group=new Doc.TableRowGroup();
                view.RowGroups.Add(group);
                foreach(var column in table.ColumnDefinitions)
                    view.Columns.Add(new Doc.TableColumn{Width=new GridLength(1,GridUnitType.Star)});
                foreach(var row in table.OfType<MdRow>())
                {
                    var line=new Doc.TableRow();
                    if(row.IsHeader){line.Background=Shade(245);line.FontWeight=FontWeights.SemiBold;}
                    int i=0;
                    foreach(var source in row.OfType<MdCell>())
                    {
                        var cell=new Doc.TableCell{Padding=new Thickness(8,5,8,5),BorderThickness=new Thickness(0,0,0,1),BorderBrush=Shade(226)};
                        if(i<table.ColumnDefinitions.Count)
                        {
                            var alignment=table.ColumnDefinitions[i].Alignment;
                            if(alignment==Markdig.Extensions.Tables.TableColumnAlign.Right)cell.TextAlignment=TextAlignment.Right;
                            if(alignment==Markdig.Extensions.Tables.TableColumnAlign.Center)cell.TextAlignment=TextAlignment.Center;
                        }
                        Blocks(cell.Blocks,source);
                        line.Cells.Add(cell);i++;
                    }
                    group.Rows.Add(line);
                }
                return view;
            }
            void Link(InlineCollection parts,string url,ContainerInline label,bool inLink)
            {
                Uri uri;
                bool web=Uri.TryCreate(url,UriKind.Absolute,out uri) && (uri.Scheme=="https" || uri.Scheme=="http") && uri.Host.Length>0;
                string file=null;
                if(!web && !String.IsNullOrEmpty(url) && (uri==null || uri.IsFile && !uri.IsUnc))
                {
                    var path=Regex.Replace(Uri.UnescapeDataString(url),@"(#L\d+(-L?\d+)?|:\d+(:\d+)?)$","");
                    path=Regex.Replace(path,@"^(?:file://)?/(?=[a-zA-Z]:[\\/])","");
                    file=LocalFile(path,owner.dir);
                }
                if(inLink || (!web && file==null))
                {
                    if(label!=null)Inlines(parts,label,inLink);else parts.Add(new Run(url));
                    return;
                }
                var link=new Hyperlink{Foreground=new SolidColorBrush(Color.FromRgb(0,91,177)),ToolTip=url};
                if(label==null)link.Inlines.Add(new Run(url));else Inlines(link.Inlines,label,true);
                link.Click+=async(s,e)=>{
                    e.Handled=true;
                    try
                    {
                        if(web)System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});
                        else await owner.OpenFile(file,System.IO.Path.GetFileName(file));
                    }
                    catch(Exception ex){owner.ChatError(ex,"无法打开该链接");}
                };
                parts.Add(link);
            }
            void Inlines(InlineCollection parts,ContainerInline parent,bool inLink)
            {
                foreach(var node in parent)
                {
                    var literal=node as LiteralInline;
                    if(literal!=null)
                    {
                        string value=literal.Content.ToString();
                        var local=ChatImages.LocalLine.Match(value);
                        if(local.Success && local.Length==value.Length)Images.Add(local.Groups[1].Value);
                        else parts.Add(new Run(value));
                        continue;
                    }
                    if(node is LineBreakInline){parts.Add(new LineBreak());continue;}
                    var code=node as CodeInline;
                    if(code!=null){parts.Add(new Run(code.Content){FontFamily=Mono,Background=Shade(240)});continue;}
                    var task=node as TaskList;
                    if(task!=null){parts.Add(new Run(task.Checked?"☑ ":"☐ "));continue;}
                    var emphasis=node as EmphasisInline;
                    if(emphasis!=null)
                    {
                        var span=new Span();
                        if(emphasis.DelimiterChar=='~')span.TextDecorations=TextDecorations.Strikethrough;
                        else if(emphasis.DelimiterChar=='=')span.Background=Brushes.LemonChiffon;
                        else if(emphasis.DelimiterCount>=2)span.FontWeight=FontWeights.Bold;
                        else span.FontStyle=FontStyles.Italic;
                        Inlines(span.Inlines,emphasis,inLink);
                        parts.Add(span);continue;
                    }
                    var link=node as LinkInline;
                    if(link!=null)
                    {
                        if(link.IsImage && !String.IsNullOrWhiteSpace(link.Url))Images.Add(link.Url);
                        else Link(parts,link.Url,link,inLink);
                        continue;
                    }
                    var auto=node as AutolinkInline;
                    if(auto!=null){Link(parts,auto.Url,null,inLink);continue;}
                    var entity=node as HtmlEntityInline;
                    if(entity!=null){parts.Add(new Run(entity.Transcoded.ToString()));continue;}
                    var container=node as ContainerInline;
                    if(container!=null)Inlines(parts,container,inLink);
                    else parts.Add(new Run(node.ToString()));
                }
            }
        }

        void ShowMarkdown(MessageBlock item,string[] files=null)
        {
            try
            {
                var renderer=new MarkdownView(this);
                item.Text.Document=renderer.Render(item.Raw);
                var paths=(files??new string[0]).Concat(renderer.Images).Distinct().ToArray();
                if(!paths.SequenceEqual(item.Images.Tag as string[]??new string[0]))
                {
                    item.Images.Children.Clear();
                    foreach(var path in paths)item.Images.Children.Add(ChatImages.Tile(path,false));
                    item.Images.Tag=paths;
                }
            }
            catch(Exception)
            {
                // 解析失败时仍让用户看到并复制本轮原文。
                item.Text.Document=new FlowDocument(new Paragraph(new Run(item.Raw))){PagePadding=new Thickness(0)};
            }
        }
    }
}
