using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows.Input;
using Markdig;
using Markdig.Syntax;
using Markdig.Renderers.Html;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        WebView2CompositionControl previewBrowser;
        Task svgShell;
        DispatcherTimer previewIdle;
        string displayedSvg;
        bool previewReady;
        string queuedSvg;
        int svgVersion;
        bool SplitVisible {get{return Get<GridSplitter>("PreviewDivider").Visibility==Visibility.Visible;}}
        bool PreviewVisible {get{return Get<Border>("PreviewSurface").Visibility==Visibility.Visible;}}
        static bool Previewable(string path){return IsHtml(path) || Regex.IsMatch(path,@"(?i)\.(svg|md|markdown|mdown|mkd)$");}
        void UpdatePreviewActions()
        {
            bool preview=PreviewVisible;
            var glyph=FindIcons.Get(preview?"show-source":"preview");
            if(Get<StackPanel>("HtmlTools").Visibility==Visibility.Visible)
            {
                Get<System.Windows.Shapes.Path>("HtmlMark").Data=glyph;
                Get<TextBlock>("HtmlMode").Text=preview?"源码":"预览";
                Btn("HtmlRefresh").Visibility=preview?Visibility.Visible:Visibility.Collapsed;
                Btn("HtmlToggle").ToolTip=(preview?"查看源码":"预览网页")+" (Ctrl+Shift+V)";
                System.Windows.Automation.AutomationProperties.SetName(Btn("HtmlToggle"),preview?"查看源码":"预览网页");
                return;
            }
            var toggle=Btn("PreviewToggle");
            if(toggle.Visibility!=Visibility.Visible)return;
            Get<System.Windows.Shapes.Path>("PreviewMark").Data=glyph;
            string label=preview?"查看源码":"查看预览";
            toggle.ToolTip=label+" (Ctrl+Shift+V)";
            System.Windows.Automation.AutomationProperties.SetName(toggle,label);
            bool svg=editedTab!=null && editedTab.Path!=null && editedTab.Path.EndsWith(".svg",StringComparison.OrdinalIgnoreCase);
            Btn("PreviewSplit").Visibility=svg && !SplitVisible?Visibility.Visible:Visibility.Collapsed;
            UpdatePreviewTone();
        }
        void UpdatePreviewTone()
        {
            bool dark=!PreviewVisible || (svgShell!=null && previewBrowser!=null && previewBrowser.CoreWebView2!=null &&
                previewBrowser.CoreWebView2.DocumentTitle=="svg-dark");
            Get<StackPanel>("PreviewActions").Tag=dark?"Dark":"Light";
        }
        void ToggleDocumentPreview()
        {
            var tab=selectedTab;
            if(tab==null || tab!=editedTab || tab.Path==null)return;
            tab.SplitPreview=null;
            if(PreviewVisible)
            {
                tab.SourceOnly=tab.Path;
                CloseDocumentPreview();SourceText.Focus();
            }
            else{tab.SourceOnly=null;PreviewDocument();}
        }
        DateTime previewChord;
        bool PreviewShortcut(Key key,ModifierKeys mods)
        {
            bool html=Get<StackPanel>("HtmlTools").Visibility==Visibility.Visible;
            if(input.IsKeyboardFocusWithin || (!html && Btn("PreviewToggle").Visibility!=Visibility.Visible) || Get<Border>("ProjectTree").IsKeyboardFocusWithin)return false;
            if(html && PreviewVisible && key==Key.F5 && mods==ModifierKeys.None){RefreshHtml();return true;}
            if(html && PreviewVisible && key==Key.S && mods==ModifierKeys.Control && activeSource!=null){SaveActive();return true;}
            if(key==Key.LeftCtrl || key==Key.RightCtrl || key==Key.LeftShift || key==Key.RightShift)return false;
            bool chord=DateTime.UtcNow<=previewChord;
            previewChord=DateTime.MinValue;
            if(key==Key.K && mods==ModifierKeys.Control && Btn("PreviewSplit").Visibility==Visibility.Visible)
            {previewChord=DateTime.UtcNow.AddSeconds(3);return true;}
            if(chord && key==Key.V && mods==ModifierKeys.None){if(!SplitVisible)OpenSplitPreview();return true;}
            if(key==Key.V && mods==(ModifierKeys.Control|ModifierKeys.Shift)){ToggleDocumentPreview();return true;}
            return false;
        }
        void OpenSplitPreview()
        {
            var tab=selectedTab;
            if(tab==null || tab!=editedTab || tab.Path==null || Btn("PreviewSplit").Visibility!=Visibility.Visible)return;
            tab.SourceOnly=null;tab.SplitPreview=tab.Path;
            if(PreviewVisible)
            {
                // 沿用已加载的预览，避免从单栏进入分栏时闪烁。
                PreviewLayout(true);
                Get<Border>("SourceView").Visibility=Visibility.Visible;
                UpdatePreviewActions();
            }
            else PreviewDocument(true);
            SourceText.Focus();
        }
        void PreviewLayout(bool split)
        {
            var area=Get<Grid>("DocumentArea");
            var host=Get<Border>("PreviewSurface");
            var cols=area.ColumnDefinitions;
            cols[0].Width=new GridLength(1,GridUnitType.Star);
            cols[2].Width=split?new GridLength(1,GridUnitType.Star):new GridLength(0);
            cols[0].MinWidth=cols[2].MinWidth=split?96:0;
            Get<GridSplitter>("PreviewDivider").Visibility=split?Visibility.Visible:Visibility.Collapsed;
            Grid.SetColumn(host,split?2:0);Grid.SetColumnSpan(host,split?1:3);
        }
        void ReleasePreview()
        {
            if(previewIdle!=null)previewIdle.Stop();
            Get<Border>("PreviewSurface").Child=null;
            var old=previewBrowser;
            previewBrowser=null;svgShell=null;displayedSvg=null;
            if(old!=null)old.Dispose();
        }
        void CloseDocumentPreview()
        {
            var host=Get<Border>("PreviewSurface");
            if(host==null)return;
            host.Visibility=Visibility.Collapsed;
            previewReady=false;queuedSvg=null;svgVersion++;
            if(SplitVisible)PreviewLayout(false);
            if(selectedTab!=null && selectedTab.Path!=null)Get<Border>("SourceView").Visibility=Visibility.Visible;
            // 连续查看图标时复用同一张本地空白画布，闲置或关闭会话时释放浏览器。
            if(closed || svgShell==null)ReleasePreview();
            else
            {
                if(previewIdle==null)
                {
                    previewIdle=new DispatcherTimer{Interval=TimeSpan.FromSeconds(45)};
                    previewIdle.Tick+=(s,e)=>ReleasePreview();
                }
                previewIdle.Stop();previewIdle.Start();
            }
            UpdatePreviewActions();
        }
        async Task PreparePreview(WebView2CompositionControl web,string path,string text)
        {
            var environment=await TerminalSurface.BrowserEnvironment();
            if(closed || previewBrowser!=web)return;
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            if(closed || previewBrowser!=web)return;
            await web.EnsureCoreWebView2Async(environment);
            if(closed || previewBrowser!=web)return;
            var core=web.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;core.Settings.IsWebMessageEnabled=false;
            core.Settings.AreDevToolsEnabled=false;core.Settings.IsZoomControlEnabled=false;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.DownloadStarting+=(s,e)=>e.Cancel=true;
            core.NewWindowRequested+=(s,e)=>e.Handled=true;
            core.FrameNavigationStarting+=(s,e)=>e.Cancel=true;
            bool initial=true;
            core.NavigationStarting+=(s,e)=>{
                // 初始化时的空白页不占用首个本地文档的导航机会。
                if(initial && e.Uri=="about:blank")return;
                if(initial && e.Uri.StartsWith("data:text/html;charset=utf-8;base64,",StringComparison.Ordinal))
                {initial=false;return;}
                e.Cancel=!e.Uri.StartsWith("about:blank#",StringComparison.Ordinal);
            };
            if(text==null)core.DocumentTitleChanged+=(s,e)=>{
                if(!closed && previewBrowser==web && PreviewVisible)UpdatePreviewTone();
            };
            string html=await Task.Run(()=>DocumentHtml(path,text));
            if(closed || previewBrowser!=web)return;
            core.NavigateToString(html);
            var condition=text==null?"typeof updateScene==='function'":"!!document.querySelector('meta[http-equiv]') && document.readyState==='complete'";
            await WaitForPreview(web,condition);
            initial=false;
        }
        async Task WaitForPreview(WebView2CompositionControl web,string condition)
        {
            for(int n=0;n<46;n++)
            {
                if(closed || web!=previewBrowser)return;
                if(await web.CoreWebView2.ExecuteScriptAsync(condition)=="true")return;
                await Task.Delay(n<10?16:90);
            }
            throw new IOException("预览未能完成加载，请检查文件内容。");
        }
        async Task PaintSvg(WebView2CompositionControl web,string text,int version,bool reset)
        {
            if(text==displayedSvg && web==previewBrowser)
            {
                if(reset)await web.CoreWebView2.ExecuteScriptAsync("fit()");
                return;
            }
            // 仅传递已隔离的图像或经过过滤的字形列表。旧请求不能覆盖后来选择的文件。
            string payload=await Task.Run(()=>Convert.ToBase64String(Encoding.UTF8.GetBytes(SvgScene(text))));
            if(closed || web!=previewBrowser || version!=svgVersion)return;
            displayedSvg=null;
            var ready=await web.CoreWebView2.ExecuteScriptAsync("updateScene('"+payload+"',"+(reset?"true":"false")+")");
            if(ready!="true" && version==svgVersion)
                await WaitForPreview(web,"!document.images.length || document.images[0].naturalWidth>0");
            if(version==svgVersion && web==previewBrowser)displayedSvg=text;
        }
        async void PreviewDocument(bool split=false,bool retry=true)
        {
            CloseDocumentPreview();
            if(!split)fileSearchPanel.Close();
            var host=Get<Border>("PreviewSurface");
            var path=selectedTab.Path;string text=SourceText.Text;
            bool svg=path.EndsWith(".svg",StringComparison.OrdinalIgnoreCase);
            if(!svg || !retry)ReleasePreview();
            if(previewIdle!=null)previewIdle.Stop();
            int version=svgVersion;
            var web=previewBrowser??(previewBrowser=new WebView2CompositionControl());
            try
            {
                PreviewLayout(split);
                Get<Border>("SourceView").Visibility=split?Visibility.Visible:Visibility.Collapsed;
                if(host.Child!=web)host.Child=web;
                host.Visibility=Visibility.Visible;
                UpdatePreviewActions();
                host.Opacity=svg && text!=displayedSvg?0:1;
                if(svg)
                {
                    if(svgShell==null)svgShell=PreparePreview(web,path,null);
                    await svgShell;
                    if(closed || previewBrowser!=web || version!=svgVersion)return;
                    await PaintSvg(web,text,version,true);
                }
                else if(IsHtml(path))await PrepareHtml(web,path,currentRevision.ReadOnlyReason==null?text:null);
                else await PreparePreview(web,path,text);
                if(closed || previewBrowser!=web || version!=svgVersion)return;
                host.Opacity=1;previewReady=true;
                if(queuedSvg!=null){var latest=queuedSvg;queuedSvg=null;RefreshSavedSvg(latest);}
            }
            catch(Exception ex)
            {
                if(closed || previewBrowser!=web || version!=svgVersion)return;
                if(svg && retry && !(ex is XmlException)){PreviewDocument(SplitVisible,false);return;}
                ReleasePreview();CloseDocumentPreview();ChatError(ex,"预览失败，已显示源码");
            }
        }
        async void RefreshSavedSvg(string text)
        {
            if(!SplitVisible || previewBrowser==null)return;
            if(!previewReady){queuedSvg=text;return;}
            var web=previewBrowser;
            int version=++svgVersion;
            try{await PaintSvg(web,text,version,false);}
            catch(Exception ex)
            {
                if(!closed && web==previewBrowser && version==svgVersion)
                    ChatError(ex,"文件已保存，SVG 预览更新失败");
            }
        }
        // 仅修饰普通文本。链接、图片描述、代码和 HTML 转义仍交给 Markdig。
        sealed class MarkdownTextRenderer : Markdig.Renderers.Html.Inlines.LiteralInlineRenderer
        {
            protected override void Write(Markdig.Renderers.HtmlRenderer renderer,Markdig.Syntax.Inlines.LiteralInline literal)
            {
                if(!renderer.EnableHtmlForInline){base.Write(renderer,literal);return;}
                for(var parent=literal.Parent;parent!=null;parent=parent.Parent)
                    if(parent is Markdig.Syntax.Inlines.LinkInline){base.Write(renderer,literal);return;}
                string value=literal.Content.ToString();
                int offset=0;
                for(var match=MarkdownChecks.Match(value);match.Success;match=match.NextMatch())
                {
                    renderer.WriteEscape(value.Substring(offset,match.Index-offset));
                    renderer.Write(match.Groups["warning"].Success?"<span class='md-warning'>":
                        match.Groups["failed"].Success?"<span class='md-failed'>":"<span class='md-check'>")
                        .WriteEscape(match.Value).Write("</span>");
                    offset=match.Index+match.Length;
                }
                if(offset==0)base.Write(renderer,literal);
                else renderer.WriteEscape(value.Substring(offset));
            }
        }
        sealed class MarkdownCodeRenderer : Markdig.Renderers.Html.CodeBlockRenderer
        {
            readonly MarkdownCode highlighting=new MarkdownCode();
            protected override void Write(Markdig.Renderers.HtmlRenderer renderer,CodeBlock block)
            {
                if(!renderer.EnableHtmlForBlock){base.Write(renderer,block);return;}
                var fence=block as FencedCodeBlock;
                string language=fence==null?null:fence.Info;
                string source=block.Lines.ToString();
                renderer.EnsureLine().Write("<div class='md-code'><div class='md-code-tools'><span>")
                    .WriteEscape(String.IsNullOrWhiteSpace(language)?"代码":language).Write("</span>");
                if(source.Length>0)renderer.Write("<button type='button' title='复制代码' aria-label='复制代码'></button>");
                renderer.Write("</div><pre><code").WriteAttributes(block).Write(">");
                highlighting.Write(language,source,(value,ink)=>{
                    if(ink!=null)renderer.Write("<span style='color:").Write(ink.Css).Write("'>");
                    renderer.WriteEscape(value);
                    if(ink!=null)renderer.Write("</span>");
                });
                renderer.WriteLine("</code></pre></div>");
            }
        }
        static string RenderMarkdownHtml(string text)
        {
            var tree=Markdig.Markdown.Parse(text,MarkdownSyntax);
            using(var writer=new StringWriter())
            {
                var renderer=new Markdig.Renderers.HtmlRenderer(writer);
                MarkdownSyntax.Setup(renderer);
                renderer.ObjectRenderers.Replace<Markdig.Renderers.Html.Inlines.LiteralInlineRenderer>(new MarkdownTextRenderer());
                renderer.ObjectRenderers.Replace<Markdig.Renderers.Html.CodeBlockRenderer>(new MarkdownCodeRenderer());
                renderer.Render(tree);
                return writer.ToString();
            }
        }
        internal static string DocumentHtml(string path,string text)
        {
            // 文件不进入脚本上下文，禁止外部资源和活动内容。SVG 作为独立图像载入。
            string nonce=Guid.NewGuid().ToString("N");
            string head="<!doctype html><meta charset='utf-8'><meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; script-src 'nonce-"+nonce+"'; base-uri 'none'; form-action 'none'\">";
            if(!path.EndsWith(".svg",StringComparison.OrdinalIgnoreCase))
            {
                var svg="<svg xmlns='http://www.w3.org/2000/svg' viewBox='-1 -1 18 18'><path fill='white' d='"+
                    ActionIcons.Check.ToString(System.Globalization.CultureInfo.InvariantCulture)+"'/></svg>";
                string check="data:image/svg+xml,"+Uri.EscapeDataString(svg);
                string warning="data:image/svg+xml,"+Uri.EscapeDataString("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>"+
                    "<path fill='#FFBC48' d='"+WarningShape+"'/><path fill='#563308' d='"+WarningMark+"'/></svg>");
                string failed="data:image/svg+xml,"+Uri.EscapeDataString(
                    "<svg xmlns='http://www.w3.org/2000/svg' viewBox='-1 -1 18 18'><path stroke='white' stroke-width='1.8' stroke-linecap='round' d='"+
                    MarkdownCross.ToString(System.Globalization.CultureInfo.InvariantCulture)+"'/></svg>");
                string copy="data:image/svg+xml,"+Uri.EscapeDataString(
                    "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'><path fill='none' stroke='#586b82' stroke-width='1.4' stroke-linejoin='round' d='"+
                    ActionIcons.CopyShape.ToString(System.Globalization.CultureInfo.InvariantCulture)+"'/></svg>");
                string copied="data:image/svg+xml,"+Uri.EscapeDataString(svg.Replace("fill='white'","fill='#868686'"));
                return head+@"<style>
::-webkit-scrollbar{width:10px;height:10px}::-webkit-scrollbar-thumb{min-height:40px;min-width:40px;background:#ccd1d6;border-radius:6px}
body{max-width:860px;margin:auto;padding:24px 6% 60px;color:#273242;font:14px/1.7 'Segoe UI','Microsoft YaHei UI',sans-serif;overflow-wrap:anywhere}
body>:first-child{margin-top:0}*{box-sizing:border-box}
h1,h2,h3,h4,h5,h6{font-weight:600;color:#182434;line-height:1.45;margin:18px 0 7px}h1{font-size:23px}h2{font-size:19px}h3{font-size:17px}h4{font-size:16px}h5{font-size:15px}h6{font-size:14px;color:#52657a}
p,ul,ol,blockquote,pre{margin:0 0 10px}
ul,ol{padding-left:24px}li{padding:1px 0}li ul,li ol{margin:3px 0 0}ul{list-style:disc}li.task-list-item{list-style:none;position:relative}li.task-list-item input[type=checkbox]{position:absolute;top:5px;left:-23px;appearance:none;border:1.4px solid #8494a8;border-radius:50%;margin:0;width:16px;height:16px;opacity:1}
li.task-list-item input[type=checkbox]:checked,.md-check{display:inline-block;background:#129478 url('"+check+@"') center/100% no-repeat;border:none;border-radius:50%}
li.task-list-item input[type=checkbox]:not(:checked){border-radius:3px}
.md-failed{display:inline-block;background:#d33f49 url('"+failed+@"') center/100% no-repeat;border-radius:50%}
.md-warning{display:inline-block;background:url('"+warning+@"') center/100% no-repeat}
.md-check,.md-failed,.md-warning{color:transparent;width:16px;height:16px;vertical-align:-3px;font:14px/16px 'Segoe UI Symbol';white-space:nowrap;overflow:hidden}
strong{font-weight:600;color:#182434}del{color:#68778a}mark{background:#fff0bd;color:inherit}ins{text-decoration-color:#078264}
a{color:#0966bc;text-decoration:underline;text-underline-offset:2px;cursor:pointer}
blockquote{border-left:3px solid #9bb7d6;background:#f5f8fc;color:#41566f;padding:9px 14px}blockquote>:last-child{margin-bottom:0}
pre,code{font:14px/1.55 Consolas,'Microsoft YaHei UI',monospace;color:#245485}
code{background:#eff4f9;border-radius:3px;padding:1px 3px}
.md-code{margin:4px 0 12px;padding:6px 9px 11px 14px;border-radius:9px;background:#f6f8fa;border:1px solid #e2e8ef}
.md-code-tools{display:flex;align-items:center;justify-content:space-between;gap:8px;color:#586b82;font-weight:600;font-size:12px;margin-bottom:3px;user-select:none}
.md-code-tools span{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.md-code-tools button{flex:none;width:26px;height:26px;border:none;background:none;display:grid;place-items:center;cursor:pointer;border-radius:50%}
.md-code-tools button:hover,.md-code-tools button:focus,.md-code-tools button.done{background:#f1f3f4;outline:none}
.md-code-tools button:active{background:#e4e7ea}
.md-code-tools button:before{content:'';width:16px;height:16px;background:url('"+copy+@"') center/contain no-repeat}
.md-code-tools button.done:before{background-image:url('"+copied+@"')}
pre{margin:0 5px 0 0;white-space:pre-wrap}pre code{white-space:inherit;color:#273242;background:none;padding:0}
hr{border:none;border-top:1px solid #dee5ed;margin:16px 0}img{max-width:100%;height:auto;border-radius:8px}
table{border-collapse:separate;border-spacing:0;width:100%;border:1px solid #dfe4eb;border-radius:10px;overflow:hidden;margin:10px 0 18px;line-height:1.5;font-size:14px;overflow-wrap:anywhere;color:#253040;text-align:left}
td,th{padding:9px 11px;vertical-align:top}
th:not([align]){text-align:left}th{font-weight:600;color:#3c4c61;background:#f5f7fa}
tbody td{border-top:1px solid #e7ebf0}
tbody tr:first-child td{border-top-color:#dfe4eb}
table code{font:14px/1.5 Consolas,'Microsoft YaHei UI',monospace;color:#245485;background:none;padding:0}
a code,a strong,table a code{color:inherit}
@media(max-width:560px){td,th{padding:8px 9px}table{font-size:13px}table code{font-size:13px}}
</style>"+RenderMarkdownHtml(text)+@"<script nonce='"+nonce+@"'>
// 只读取所点击代码块的文本，既不拼接用户脚本，也不开放宿主对象。
document.addEventListener('click',async event=>{
    const button=event.target.closest('.md-code-tools button');
    if(!button || !event.isTrusted)return;
    const block=button.closest('.md-code').querySelector('pre code');
    try{
        await navigator.clipboard.writeText(block.textContent);
    }catch{
        const selection=getSelection(),range=document.createRange();
        range.selectNodeContents(block);
        selection.removeAllRanges();
        selection.addRange(range);
        let copied=false;
        try{copied=document.execCommand('copy')}catch{}
        if(!copied){
            button.title='请按 Ctrl+C 复制已选代码';
            return;
        }
        selection.removeAllRanges();
    }
    clearTimeout(button.resetTimer);
    button.classList.add('done');
    button.title='已复制';
    button.resetTimer=setTimeout(()=>{button.classList.remove('done');button.title='复制代码'},1250);
});
</script>";
            }
            return SvgPage(head,text==null?"":SvgScene(text),nonce);
        }
        static string SvgScene(string text)
        {
            var glyphs=new StringBuilder();
            int units=1024,ascent=896;
            var xml=new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=3000000};
            using(var reader=XmlReader.Create(new StringReader(text),xml))
            {
                while(reader.Read())
                {
                    if(reader.NodeType!=XmlNodeType.Element)continue;
                    if(reader.LocalName=="font-face")
                    {
                        int value;
                        if(int.TryParse(reader.GetAttribute("units-per-em"),out value) && value>0 && value<=65536)units=value;
                        ascent=int.TryParse(reader.GetAttribute("ascent"),out value) && value>=0 && value<=units*2?value:units;
                        continue;
                    }
                    if(reader.LocalName!="glyph")continue;
                    var d=reader.GetAttribute("d");
                    if(String.IsNullOrWhiteSpace(d) || !Regex.IsMatch(d,@"\A[0-9a-zA-Z ., +\r\n\t-]+\z"))continue;
                    var name=reader.GetAttribute("glyph-name")??reader.GetAttribute("unicode")??"";
                    glyphs.Append("<figure><svg viewBox='0 0 ").Append(units).Append(" ").Append(units).Append("'><path transform='translate(0 ").Append(ascent)
                        .Append(") scale(1 -1)' fill='#303c4c' d='").Append(d).Append("'/></svg><figcaption>").Append(WebUtility.HtmlEncode(name)).Append("</figcaption></figure>");
                }
            }
            return glyphs.Length>0?"<section>"+glyphs+"</section>":"<img draggable='false' alt='SVG 无法显示，请切换到源码检查' src='data:image/svg+xml;base64,"+Convert.ToBase64String(Encoding.UTF8.GetBytes(text))+"'>";
        }
        static string SvgPage(string head,string scene,string nonce)
        {
            return head+@"<style>*{box-sizing:border-box}body{margin:0;background-color:#f8f9fb;background-image:radial-gradient(#dce1e7 .8px, transparent .9px);background-size:15px 15px;user-select:none;overflow:hidden;color:#424242;font:13px 'Microsoft YaHei UI'}
main{position:fixed;inset:0;cursor:grab;touch-action:none}main.drag{cursor:grabbing}#scene{position:absolute;transform-origin:0 0}img{display:block;width:70vw;height:70vh;object-fit:contain;pointer-events:none}
section{background:white;display:grid;width:min(86vw,880px);grid-template-columns:repeat(auto-fill,minmax(100px,1fr));padding:12px;border-radius:12px;color:#39495d}figure{margin:0;padding:12px 4px;text-align:center;overflow:hidden}svg{width:58px;height:58px}figcaption{overflow:hidden;white-space:nowrap;text-overflow:ellipsis}
body.dark{background:#202020;color:#ccc}body.white{background:white}
#frame{position:absolute;left:0;top:0;pointer-events:none;outline:1px dashed #3888d7}
nav{position:fixed;top:9px;left:12px;display:flex;flex-wrap:wrap;align-items:center;gap:4px 0;max-width:calc(100vw - 88px);color:inherit}
nav .tools{display:flex;align-items:center;gap:4px;position:relative}
nav .tools+.tools{margin-left:21px}
nav .tools+.tools:before{content:'';position:absolute;left:-11px;top:3px;width:1px;height:16px;background:currentColor;opacity:.22}
nav button{display:grid;place-items:center;padding:0;background:transparent;border:none;color:inherit;width:22px;height:22px;cursor:pointer;border-radius:4px;font:12px 'Segoe UI',sans-serif}
nav button:hover:enabled{background:#e3e5e8}
nav button[aria-pressed=true]{background:#e3e5e8;box-shadow:inset 0 0 0 1px #b9bdc3}
nav button:focus-visible{outline:1px solid #498bc9}
nav button:disabled{opacity:.44;cursor:default}
.dark nav button:hover:enabled,.dark nav button[aria-pressed=true]{background:#444}
.dark nav button[aria-pressed=true]{box-shadow:inset 0 0 0 1px #686868}
nav svg{width:16px;height:16px;display:block;fill:none;stroke:currentColor;stroke-width:1;stroke-linejoin:round}
nav i{width:14px;height:14px;border-radius:3px;border:1px solid #aaa}
nav [data-bg=dark] i{background:#202020}
nav [data-bg=white] i{background:white}
@media(max-width:343px){nav .tools+.tools{margin-left:9px}nav .tools+.tools:before{left:-5px}}
@media(max-width:262px){nav{left:5px;max-width:calc(100vw - 62px)}nav .tools{gap:2px;flex-wrap:wrap;max-width:100%}nav .tools+.tools{margin-left:0}nav .tools+.tools:before{display:none}}
</style>
<main><div id='scene'>"+scene+@"</div><div id='frame' hidden></div></main>
<nav aria-label='SVG 预览工具'>
 <div class='tools' role='group' aria-label='缩放'>
  <button id='plus' aria-label='放大' title='放大'><svg><rect x='1.5' y='1.5' width='13' height='13' rx='2'/><path d='M5 8H11M8 5V11'/></svg></button>
  <button id='minus' aria-label='缩小' title='缩小'><svg><rect x='1.5' y='1.5' width='13' height='13' rx='2'/><path d='M5 8H11'/></svg></button>
  <button id='actual' aria-label='原始大小' title='原始大小'>1:1</button>
  <button id='fit' aria-label='适应窗口' title='适应窗口'><svg><path d='M2.5 5.5V2.5H5.5 M10.5 2.5H13.5V5.5 M13.5 10.5V13.5H10.5 M5.5 13.5H2.5V10.5 M5.5 5.5H10.5V10.5H5.5Z'/></svg></button>
 </div>
 <div class='tools' role='group' aria-label='背景'>
  <button data-bg='dark' aria-label='深色背景' title='深色背景'><i></i></button>
  <button data-bg='white' aria-label='白色背景' title='白色背景'><i></i></button>
 </div>
 <div class='tools' role='group' aria-label='辅助显示'>
  <button data-bg='' aria-label='透明背景' title='透明背景' aria-pressed='true'><svg><rect x='1.5' y='1.5' width='13' height='13' rx='2'/><path stroke='none' fill='currentColor' d='M2 2H8V8H2ZM8 8H14V14H8Z'/></svg></button>
  <button id='bounds' aria-label='显示边界框' title='显示边界框' aria-pressed='false'><svg><path d='M1.5 1.5H4.5V4.5H1.5ZM11.5 1.5H14.5V4.5H11.5ZM1.5 11.5H4.5V14.5H1.5ZM11.5 11.5H14.5V14.5H11.5ZM5.5 2.5H10.5M5.5 13.5H10.5M2.5 5.5V10.5M13.5 5.5V10.5'/></svg></button>
 </div>
</nav><script nonce='"+nonce+@"'>
const pane=document.querySelector('main'),scene=document.querySelector('#scene'),reset=document.querySelector('#fit');
let x,y,k,drag;
function updateScene(base64,resetView){
 const grid=!!scene.querySelector('section');
 scene.innerHTML=new TextDecoder().decode(Uint8Array.from(atob(base64),c=>c.charCodeAt(0)));
 if(resetView || grid || scene.querySelector('section'))fit();
 return !document.images.length || document.images[0].naturalWidth>0;
}
const actual=document.getElementById('actual'),bounds=document.getElementById('bounds'),frame=document.getElementById('frame');
function naturalScale(){
 const img=scene.querySelector('img');
 return img && img.naturalWidth && img.naturalHeight && img.width && img.height ?
  Math.max(img.naturalWidth/img.width,img.naturalHeight/img.height):1;
}
function syncTools(){
 const img=scene.querySelector('img'),ratio=naturalScale();
 actual.disabled=Math.abs(k-ratio)<.0001;
 if(frame.hidden)return;
 const width=img && img.naturalWidth?img.naturalWidth/ratio:scene.offsetWidth;
 const height=img && img.naturalHeight?img.naturalHeight/ratio:scene.offsetHeight;
 frame.style.width=width*k+'px';frame.style.height=height*k+'px';
 frame.style.transform='translate('+(x+(scene.offsetWidth-width)*k/2)+'px,'+(y+(scene.offsetHeight-height)*k/2)+'px)';
}
bounds.onclick=()=>{
 frame.hidden=!frame.hidden;bounds.setAttribute('aria-pressed',!frame.hidden);
 bounds.title=frame.hidden?'显示边界框':'隐藏边界框';bounds.setAttribute('aria-label',bounds.title);syncTools();
};
scene.addEventListener('load',syncTools,true);
function draw(){scene.style.transform='translate('+x+'px,'+y+'px) scale('+k+')';syncTools()}
function fit(){k=1;x=Math.round((innerWidth-scene.offsetWidth)/2);y=Math.max(16,Math.round((innerHeight-scene.offsetHeight)/2));draw()}
fit();reset.onclick=fit;pane.ondblclick=fit;window.onresize=fit;
window.addEventListener('load',()=>requestAnimationFrame(fit),{once:true});
function scaleAtCenter(scale){
 const w=innerWidth/2,h=innerHeight/2;
 x=w-(w-x)*scale/k;y=h-(h-y)*scale/k;k=scale;draw();
}
document.querySelector('#plus').onclick=()=>scaleAtCenter(Math.min(k*1.25,30));
document.querySelector('#minus').onclick=()=>scaleAtCenter(Math.max(k/1.25,.01));
actual.onclick=()=>{fit();scaleAtCenter(naturalScale())};
const colors=document.querySelectorAll('[data-bg]');
colors.forEach(b=>b.onclick=()=>{document.body.className=b.dataset.bg;document.title='svg-'+b.dataset.bg;colors.forEach(c=>c.setAttribute('aria-pressed',c===b))});
pane.addEventListener('wheel',e=>{e.preventDefault();let scale=Math.min(30,Math.max(.04,k*Math.exp(-e.deltaY*(e.deltaMode ? .04 : .0016))));
x=e.clientX-(e.clientX-x)*scale/k;y=e.clientY-(e.clientY-y)*scale/k;k=scale;draw()},{passive:false});
pane.onpointerdown=e=>{if(e.button!==0)return;pane.setPointerCapture(e.pointerId);drag=[e.clientX-x,e.clientY-y];pane.classList.add('drag')};
pane.onpointermove=e=>{if(!drag)return;x=e.clientX-drag[0];y=e.clientY-drag[1];draw()};
pane.onlostpointercapture=pane.onpointercancel=pane.onpointerup=()=>{drag=null;pane.classList.remove('drag')};
</script>";
        }
    }
}
