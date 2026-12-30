using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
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
                var prefix=name.StartsWith("Microsoft.Web.WebView2.",StringComparison.Ordinal)?"Terminal.":"Library.";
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
        // 对话与文件预览共用语法，禁用内嵌 HTML。界面装饰只作用于渲染结果。
        static readonly MarkdownPipeline MarkdownSyntax=new MarkdownPipelineBuilder()
            .UsePipeTables().UseEmphasisExtras().UseTaskLists().UseAutoLinks().DisableHtml().Build();
        static readonly Regex MarkdownChecks=new Regex(@"(?:(?<warning>⚠)|(?<failed>[❌❎✗✘✖☒])|[✅☑✓✔])[\uFE0E\uFE0F]?");
        const string WarningShape="M7 1.8 Q8 .1 9 1.8 L15.7 13.5 Q16.4 15 14.8 15 H1.2 Q-.4 15 .3 13.5 Z";
        const string WarningMark="M7.25 5 H8.75 L8.55 10 H7.45 Z M7.2 11.2 H8.8 V12.8 H7.2 Z";
        static readonly Geometry MarkdownCross=Geometry.Parse("M4,4 L12,12 M12,4 L4,12");

        sealed class MarkdownView
        {
            static readonly FontFamily Body=new FontFamily("Segoe UI, Microsoft YaHei UI");
            static readonly FontFamily Mono=new FontFamily("Consolas, Microsoft YaHei UI");
            static readonly FontFamily Symbols=new FontFamily("Segoe UI Symbol");
            static readonly int[] HeadingSizes={23,19,17,16,15,14};
            static readonly Typeface SymbolFace=new Typeface(Symbols,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
            static readonly Brush TextInk=Tone("#273242"),HeadingInk=Tone("#182434"),Muted=Tone("#586B82");
            static readonly Brush LinkInk=Tone("#0966BC"),CodeInk=Tone("#245485"),InlineFill=Tone("#EFF4F9"),TableCodeFill=Tone("#EDEEEF");
            static readonly Brush QuoteEdge=Tone("#9BB7D6"),QuoteFill=Tone("#F5F8FC"),QuoteInk=Tone("#41566F");
            static readonly Brush Line=Tone("#E2E8EF"),HeaderInk=Tone("#3C4C61"),Highlight=Tone("#FFF0BD");
            static readonly Brush TableFrame=Surface(Brushes.White),TableHeader=Surface(Tone("#F5F7FA"),true);
            static readonly Brush CodeFrame=Surface(Tone("#F6F8FA"));
            static readonly Brush CheckBadge=CreateBadge(true),FailedBadge=CreateBadge(false),EmptyBadge=CreateBadge(null);
            static Brush Tone(string hex)
            {
                var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                return brush;
            }
            readonly ChatView owner;
            readonly MarkdownCode highlighting=new MarkdownCode();
            public readonly List<string> Images=new List<string>();
            readonly List<ImageTile> TableImages=new List<ImageTile>();
            readonly HashSet<string> TableSources=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            readonly Action<string> copyCode;
            public MarkdownView(ChatView owner,Action<string> copyCode=null)
            {
                this.owner=owner;
                this.copyCode=copyCode??Clipboard.SetText;
            }
            public FlowDocument Render(string source)
            {
                var doc=new FlowDocument{FontFamily=Body,FontSize=14,PagePadding=new Thickness(0),
                    Foreground=TextInk,TextAlignment=TextAlignment.Left};
                var tree=Markdown.Parse(source,MarkdownSyntax);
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
                        var section=new Section{BorderThickness=new Thickness(3,0,0,0),BorderBrush=QuoteEdge,
                            Padding=new Thickness(13,8,13,8),Margin=new Thickness(0,4,0,12),
                            Background=QuoteFill,Foreground=QuoteInk};
                        Blocks(section.Blocks,quote);
                        if(section.Blocks.LastBlock!=null)
                        {
                            var last=section.Blocks.LastBlock;
                            last.Margin=new Thickness(last.Margin.Left,last.Margin.Top,last.Margin.Right,0);
                        }
                        blocks.Add(section);continue;
                    }
                    var list=node as ListBlock;
                    if(list!=null){ListItems(blocks,list,parent is ListItemBlock);continue;}
                    var table=node as MdTable;
                    if(table!=null){blocks.Add(GridTable(table));continue;}
                    var code=node as CodeBlock;
                    if(code!=null){blocks.Add(CodePanel(code));continue;}
                    if(node is ThematicBreakBlock)
                    {
                        blocks.Add(new Paragraph{Margin=new Thickness(0,8,0,12),LineHeight=1,FontSize=1,
                            BorderThickness=new Thickness(0,1,0,0),BorderBrush=Line});
                        continue;
                    }
                    var leaf=node as LeafBlock;
                    if(leaf==null || leaf.Inline==null)continue;
                    bool cell=parent is MdCell;
                    var p=new Paragraph{LineHeight=cell?21:24,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,
                        Margin=new Thickness(0,0,0,cell?0:parent is ListItemBlock?3:9)};
                    var heading=leaf as HeadingBlock;
                    if(heading!=null)
                    {
                        p.FontSize=HeadingSizes[heading.Level-1];p.LineHeight=p.FontSize+10;
                        p.FontWeight=FontWeights.SemiBold;p.Foreground=heading.Level==6?Muted:HeadingInk;
                        p.Margin=new Thickness(0,blocks.Count==0?0:15,0,6);
                    }
                    int pictureCount=TableImages.Count;
                    Inlines(p.Inlines,leaf.Inline,false,cell);
                    if(TableImages.Count!=pictureCount)p.LineStackingStrategy=LineStackingStrategy.MaxHeight;
                    if(p.Inlines.Count>0)blocks.Add(p);
                }
            }
            Section CodePanel(CodeBlock code)
            {
                string source=code.Lines.ToString();
                var fence=code as FencedCodeBlock;
                string language=fence==null?null:fence.Info;
                var panel=new Section{Background=CodeFrame,Padding=new Thickness(14,6,9,11),Margin=new Thickness(0,4,0,12)};
                var header=new DockPanel{LastChildFill=true};
                var copy=new Button{Style=(Style)owner.Root.FindResource("TranscriptIcon"),
                    Content=ActionIcons.Copy(Muted),Foreground=Muted,ToolTip="复制代码",Visibility=source.Length>0?Visibility.Visible:Visibility.Hidden};
                System.Windows.Automation.AutomationProperties.SetName(copy,"复制代码");
                copy.Click+=(s,e)=>{
                    e.Handled=true;
                    try{copyCode(source);}
                    catch(Exception ex){owner.ChatError(ex,"无法复制代码");return;}
                    TranscriptCopied(copy);
                };
                DockPanel.SetDock(copy,Dock.Right);
                header.Children.Add(copy);
                header.Children.Add(new TextBlock{Text=String.IsNullOrWhiteSpace(language)?"代码":language,
                    Foreground=Muted,FontFamily=Body,FontSize=12,FontWeight=FontWeights.SemiBold,
                    TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
                panel.Blocks.Add(new BlockUIContainer(header){Margin=new Thickness(0,0,0,3)});
                var body=new Paragraph{FontFamily=Mono,FontSize=14,Foreground=TextInk,LineHeight=22,Margin=new Thickness(0,0,5,0)};
                highlighting.Write(language,source,(value,ink)=>{
                    var part=new Run(value);
                    if(ink!=null)part.Foreground=ink.Brush;
                    body.Inlines.Add(part);
                });
                panel.Blocks.Add(body);
                return panel;
            }
            void ListItems(BlockCollection blocks,ListBlock list,bool nested)
            {
                int start;
                if(!Int32.TryParse(list.OrderedStart,out start) || start<1)start=1;
                Doc.List items=null;
                foreach(var child in list.OfType<ListItemBlock>())
                {
                    // 混合清单按标记分段，复选图标前不再重复绘制项目符号。
                    var first=child.FirstOrDefault() as ParagraphBlock;
                    bool task=first!=null && first.Inline!=null && first.Inline.FirstChild is TaskList;
                    var marker=list.IsOrdered?TextMarkerStyle.Decimal:task?TextMarkerStyle.None:TextMarkerStyle.Disc;
                    if(items==null || items.MarkerStyle!=marker)
                    {
                        if(items!=null)items.Margin=new Thickness(0);
                        items=new Doc.List{Padding=new Thickness(marker==TextMarkerStyle.None?0:24,0,0,0),
                            Margin=new Thickness(0,0,0,nested?1:8),MarkerStyle=marker,MarkerOffset=6};
                        if(list.IsOrdered)items.StartIndex=start;
                        blocks.Add(items);
                    }
                    var li=new ListItem{Margin=new Thickness(0)};
                    Blocks(li.Blocks,child);
                    items.ListItems.Add(li);
                    start++;
                }
            }
            // 用固定大小的圆角绘制左上角，再镜像平铺，保留原生文档的文本选取和链接。
            static Brush Surface(Brush fill,bool header=false)
            {
                var shape=new RectangleGeometry(new Rect(.5,.5,4095,4095),9,9);
                var brush=new DrawingBrush(new GeometryDrawing(fill,new Pen(Line,1),shape)){
                    Stretch=Stretch.None,AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top,
                    TileMode=header?TileMode.FlipX:TileMode.FlipXY,Viewport=new Rect(0,0,.5,header?1:.5)
                };
                brush.Freeze();
                return brush;
            }
            static readonly Brush WarningBadge=CreateWarning();
            static Brush CreateWarning()
            {
                var drawing=new DrawingGroup();
                drawing.Children.Add(new GeometryDrawing(Tone("#FFBC48"),null,Geometry.Parse(WarningShape)));
                drawing.Children.Add(new GeometryDrawing(Tone("#563308"),null,Geometry.Parse(WarningMark)));
                var badge=new DrawingBrush(drawing){Stretch=Stretch.Uniform,Transform=new TranslateTransform(0,1)};
                badge.Freeze();
                return badge;
            }
            static Brush CreateBadge(bool? passed)
            {
                var drawing=new DrawingGroup();
                if(!passed.HasValue)
                    drawing.Children.Add(new GeometryDrawing(null,new Pen(Tone("#8494A8"),1.4),new RectangleGeometry(new Rect(0,0,16,16),3,3)));
                else
                {
                    drawing.Children.Add(new GeometryDrawing(Tone(passed.Value?"#129478":"#D33F49"),null,new EllipseGeometry(new Point(8,8),9,9)));
                    if(passed.Value)drawing.Children.Add(new GeometryDrawing(Brushes.White,null,ActionIcons.Check));
                    else drawing.Children.Add(new GeometryDrawing(null,new Pen(Brushes.White,1.8){
                        StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},MarkdownCross));
                }
                var badge=new DrawingBrush(drawing){Stretch=Stretch.Uniform,Transform=new TranslateTransform(0,1)};
                badge.Freeze();
                return badge;
            }
            // 图标绘制在原始字符上，选择与复制时仍是原文。
            static Run Badge(string value,Brush badge)
            {
                // 根据字形宽度统一占位，避免不同勾选符号渲染出大小不一的圆。
                GlyphTypeface face;
                ushort glyph;
                double size=15;
                if(SymbolFace.TryGetGlyphTypeface(out face) && face.CharacterToGlyphMap.TryGetValue(value[0],out glyph))
                    size=Math.Min(20,15/face.AdvanceWidths[glyph]);
                return new Run(value){Background=badge,Foreground=Brushes.Transparent,
                    FontFamily=Symbols,FontSize=size,FontWeight=FontWeights.Normal,
                    BaselineAlignment=BaselineAlignment.Center,FontStyle=FontStyles.Normal};
            }
            static void Literal(InlineCollection parts,string value)
            {
                int offset=0;
                for(var match=MarkdownChecks.Match(value);match.Success;match=match.NextMatch())
                {
                    if(match.Index>offset)parts.Add(new Run(value.Substring(offset,match.Index-offset)));
                    parts.Add(Badge(match.Value,match.Groups["warning"].Success?WarningBadge:match.Groups["failed"].Success?FailedBadge:CheckBadge));
                    offset=match.Index+match.Length;
                }
                if(offset<value.Length)parts.Add(new Run(value.Substring(offset)));
            }
            // 按显示文字估算列宽，链接只计算标题。限制长路径的权重，避免挤占相邻短列。
            static int ColumnWeight(Doc.TableCell cell)
            {
                int width=0;
                foreach(char c in new TextRange(cell.ContentStart,cell.ContentEnd).Text)
                {
                    if(c=='\r' || c=='\n')continue;
                    width+=c<'\u2e80'?1:2;
                    if(width>=30)return 30;
                }
                return width;
            }
            Doc.Table GridTable(MdTable table)
            {
                // 行尾分隔符有时会生成额外的对齐定义，以解析出的单元格数量为准。
                var widths=new int[table.OfType<MdRow>().Select(row=>row.Count).DefaultIfEmpty().Max()];
                int inset=widths.Length<=3?10:widths.Length==4?7:4;
                var view=new Doc.Table{CellSpacing=0,Margin=new Thickness(0,5,0,14),FontSize=14,
                    Background=TableFrame,Foreground=TextInk};
                var group=new Doc.TableRowGroup();
                view.RowGroups.Add(group);
                foreach(var row in table.OfType<MdRow>())
                {
                    var line=new Doc.TableRow();
                    if(row.IsHeader)
                    {
                        line.Background=TableHeader;line.FontWeight=FontWeights.SemiBold;
                        line.Foreground=HeaderInk;
                    }
                    int i=0;
                    foreach(var source in row.OfType<MdCell>())
                    {
                        var cell=new Doc.TableCell{Padding=new Thickness(inset,9,inset,9),
                            BorderThickness=new Thickness(0,group.Rows.Count==0?0:1,0,0),BorderBrush=Line};
                        if(i<table.ColumnDefinitions.Count)
                        {
                            var alignment=table.ColumnDefinitions[i].Alignment;
                            if(alignment==Markdig.Extensions.Tables.TableColumnAlign.Right)cell.TextAlignment=TextAlignment.Right;
                            if(alignment==Markdig.Extensions.Tables.TableColumnAlign.Center)cell.TextAlignment=TextAlignment.Center;
                        }
                        Blocks(cell.Blocks,source);
                        if(i<widths.Length && group.Rows.Count<48)widths[i]=Math.Max(widths[i],ColumnWeight(cell));
                        line.Cells.Add(cell);i++;
                    }
                    group.Rows.Add(line);
                }
                // 各列先分相同的基础宽度，再按前 48 行的内容微调，长段落不能挤占其他列。
                var weights=widths.Select(width=>38+width).ToArray();
                // 文档表格按百分比分配星号宽度，总权重超过 100 会把末列挤成逐字换行。
                double total=weights.Sum();
                foreach(int weight in weights)
                    view.Columns.Add(new Doc.TableColumn{Width=new GridLength(100.0*weight/total,GridUnitType.Star)});
                return view;
            }
            // 表格图片属于所在单元格，不能提取到消息末尾的独立图片栏。
            void Picture(InlineCollection parts,string url,bool inTable,string alt=null)
            {
                if(!inTable){Images.Add(url);return;}
                string path=ImagePath(url);
                TableSources.Add(path);
                var tile=(ImageTile)ChatImages.Tile(path,false,inTable:true);
                if(!String.IsNullOrWhiteSpace(alt))
                {
                    tile.ToolTip=alt;
                    System.Windows.Automation.AutomationProperties.SetName(tile,alt);
                }
                TableImages.Add(tile);
                tile.Group=TableImages;
                var fit=new Viewbox{Child=tile,StretchDirection=StretchDirection.DownOnly};
                parts.Add(new InlineUIContainer(fit){BaselineAlignment=BaselineAlignment.Center});
            }
            string ImagePath(string url)
            {
                if(url.StartsWith("data:",StringComparison.OrdinalIgnoreCase))return url;
                string path=Uri.UnescapeDataString(url.Trim('<','>',' '));
                path=Regex.Replace(path,@"^(?:file://)?/(?=[a-zA-Z]:[\\/])","");
                return LocalFile(path,owner.dir)??url;
            }
            public bool InTable(string path)
            {
                return TableSources.Count>0 && !String.IsNullOrEmpty(path) && TableSources.Contains(ImagePath(path));
            }
            void Link(InlineCollection parts,string url,ContainerInline label,bool inLink,bool inTable)
            {
                Uri uri;
                bool web=WebAddress(url,out uri,false);
                string file=null;
                if(!web && !String.IsNullOrEmpty(url) && (uri==null || uri.IsFile && !uri.IsUnc))
                {
                    var path=Regex.Replace(Uri.UnescapeDataString(url),@"(#L\d+(-L?\d+)?|:\d+(:\d+)?)$","");
                    path=Regex.Replace(path,@"^(?:file://)?/(?=[a-zA-Z]:[\\/])","");
                    file=LocalFile(path,owner.dir);
                }
                if(inLink || (!web && file==null))
                {
                    if(label!=null)Inlines(parts,label,inLink,inTable);else parts.Add(new Run(url));
                    return;
                }
                var link=new Hyperlink{Foreground=LinkInk,ToolTip=url,Cursor=System.Windows.Input.Cursors.Hand,ForceCursor=true};
                if(label==null)link.Inlines.Add(new Run(url));else Inlines(link.Inlines,label,true,inTable);
                link.Click+=async(s,e)=>{
                    e.Handled=true;
                    try
                    {
                        if(web)owner.OpenUserWebLink(uri);
                        else await owner.OpenFile(file,System.IO.Path.GetFileName(file));
                    }
                    catch(Exception ex){owner.ChatError(ex,"无法打开该链接");}
                };
                parts.Add(link);
            }
            void Inlines(InlineCollection parts,ContainerInline parent,bool inLink,bool inTable)
            {
                foreach(var node in parent)
                {
                    var literal=node as LiteralInline;
                    if(literal!=null)
                    {
                        string value=literal.Content.ToString();
                        var local=ChatImages.LocalLine.Match(value);
                        if(local.Success && local.Length==value.Length)Picture(parts,local.Groups[1].Value,inTable);
                        else if(!inLink)Literal(parts,value);
                        else parts.Add(new Run(value));
                        continue;
                    }
                    if(node is LineBreakInline){parts.Add(new LineBreak());continue;}
                    var code=node as CodeInline;
                    if(code!=null)
                    {
                        var run=new Run(code.Content){FontFamily=Mono};
                        if(!inLink)run.Foreground=inTable?TextInk:CodeInk;
                        run.Background=inTable?TableCodeFill:InlineFill;
                        parts.Add(run);continue;
                    }
                    var task=node as TaskList;
                    if(task!=null){parts.Add(Badge(task.Checked?"☑":"☐",task.Checked?CheckBadge:EmptyBadge));continue;}
                    var emphasis=node as EmphasisInline;
                    if(emphasis!=null)
                    {
                        var span=new Span();
                        char mark=emphasis.DelimiterChar;
                        if(mark=='~' && emphasis.DelimiterCount==2)
                        {
                            span.TextDecorations=TextDecorations.Strikethrough;
                            if(!inLink)span.Foreground=Muted;
                        }
                        else if(mark=='~' || mark=='^')
                        {
                            span.BaselineAlignment=mark=='^'?BaselineAlignment.Superscript:BaselineAlignment.Subscript;
                            span.FontSize=11;
                        }
                        else if(mark=='+')span.TextDecorations=TextDecorations.Underline;
                        else if(mark=='=')span.Background=Highlight;
                        else if(emphasis.DelimiterCount>=2)span.FontWeight=FontWeights.Bold;
                        else span.FontStyle=FontStyles.Italic;
                        Inlines(span.Inlines,emphasis,inLink,inTable);
                        parts.Add(span);continue;
                    }
                    var link=node as LinkInline;
                    if(link!=null)
                    {
                        if(link.IsImage && !String.IsNullOrWhiteSpace(link.Url))
                            Picture(parts,link.Url,inTable,String.Concat(link.OfType<LiteralInline>().Select(x=>x.Content.ToString())));
                        else Link(parts,link.Url,link,inLink,inTable);
                        continue;
                    }
                    var auto=node as AutolinkInline;
                    if(auto!=null){Link(parts,auto.Url,null,inLink,inTable);continue;}
                    var entity=node as HtmlEntityInline;
                    if(entity!=null)
                    {
                        if(inLink)parts.Add(new Run(entity.Transcoded.ToString()));
                        else Literal(parts,entity.Transcoded.ToString());
                        continue;
                    }
                    var container=node as ContainerInline;
                    if(container!=null)Inlines(parts,container,inLink,inTable);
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
                var paths=(files??new string[0]).Where(path=>!renderer.InTable(path)).Concat(renderer.Images).Distinct().ToArray();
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
