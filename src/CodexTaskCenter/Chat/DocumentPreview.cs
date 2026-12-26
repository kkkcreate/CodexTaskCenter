using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;
using System.Net;
using Markdig;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        WebView2CompositionControl previewBrowser;
        bool PreviewVisible {get{return Get<Border>("PreviewSurface").Visibility==Visibility.Visible;}}
        static bool Previewable(string path){return Regex.IsMatch(path,@"(?i)\.(svg|md|markdown|mdown|mkd)$");}
        void PreviewIcon(bool source)
        {
            Get<System.Windows.Shapes.Path>("PreviewMark").Data=FindIcons.Get(source?"code":"open-preview");
            Btn("PreviewToggle").Background=InkBrush(source?"#F5F1F3F5":"#F5353535");
            Btn("PreviewToggle").Foreground=InkBrush(source?"#3C434A":"#DDDDE0");
            System.Windows.Automation.AutomationProperties.SetName(Btn("PreviewToggle"),source?"查看源码":"预览");
        }
        void ToggleDocumentPreview()
        {
            var tab=selectedTab;
            if(tab==null || tab!=editedTab || tab.Path==null)return;
            if(PreviewVisible)
            {
                tab.SourceOnly=tab.Path;
                CloseDocumentPreview();SourceText.Focus();
            }
            else{tab.SourceOnly=null;PreviewDocument();}
        }
        void CloseDocumentPreview()
        {
            var host=Get<Border>("PreviewSurface");
            if(host==null)return;
            host.Visibility=Visibility.Collapsed;host.Child=null;
            if(previewBrowser!=null){previewBrowser.Dispose();previewBrowser=null;}
            PreviewIcon(false);
        }
        async void PreviewDocument()
        {
            CloseDocumentPreview();fileSearchPanel.Close();
            var host=Get<Border>("PreviewSurface");
            var path=selectedTab.Path;string text=SourceText.Text;
            var web=previewBrowser=new WebView2CompositionControl();
            try
            {
                PreviewIcon(true);host.Visibility=Visibility.Visible;host.Child=web;
                string html=await System.Threading.Tasks.Task.Run(()=>DocumentHtml(path,text));
                var environment=await TerminalSurface.BrowserEnvironment();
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
                    // WebView2 的首个本地页面可能使用内嵌数据地址，后续只允许页内锚点。
                    e.Cancel=initial?!(e.Uri=="about:blank" || e.Uri.StartsWith("data:text/html;charset=utf-8;base64,",StringComparison.Ordinal)):
                        !e.Uri.StartsWith("about:blank#",StringComparison.Ordinal);
                    initial=false;
                };
                core.NavigationCompleted+=(s,e)=>{
                    if(!closed && previewBrowser==web && !e.IsSuccess && e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)
                    {
                        CloseDocumentPreview();
                        ChatError(new IOException(e.WebErrorStatus.ToString()),"预览加载失败，已显示源码");
                    }
                };
                core.NavigateToString(html);
            }
            catch(Exception ex)
            {
                if(closed || previewBrowser!=web)return;
#if TEST
                Console.WriteLine("预览加载失败 "+ex);
#endif
                CloseDocumentPreview();ChatError(ex,"预览失败，已显示源码");
            }
        }
        internal static string DocumentHtml(string path,string text)
        {
            // 文件不进入脚本上下文，禁止外部资源和活动内容。SVG 作为独立图像载入。
            string nonce=Guid.NewGuid().ToString("N");
            string head="<!doctype html><meta charset='utf-8'><meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; script-src 'nonce-"+nonce+"'; base-uri 'none'; form-action 'none'\">";
            if(!path.EndsWith(".svg",StringComparison.OrdinalIgnoreCase))
            {
                var pipeline=new MarkdownPipelineBuilder().UsePipeTables().UseTaskLists().UseAutoLinks().DisableHtml().Build();
                return head+@"<style>body{max-width:860px;margin:auto;padding:24px 6% 60px;font:15px/1.7 'Segoe UI','Microsoft YaHei UI',sans-serif;color:#253040;overflow-wrap:anywhere}
h1,h2{line-height:1.35;border-bottom:1px solid #e4e8ee;padding-bottom:.35em}h1{font-size:1.9em}h2{font-size:1.52em}a{color:#1066b0}pre,code{background:#f3f5f8;font:14px/1.55 Consolas,monospace;border-radius:5px}pre{padding:15px;overflow:auto}code{padding:2px 4px}table{border-collapse:collapse}td,th{padding:6px 12px;border:1px solid #dde3ec}blockquote{margin-left:0;border-left:4px solid #c8d4e2;padding-left:16px;color:#576679}img{max-width:100%}</style>"+Markdig.Markdown.ToHtml(text,pipeline);
            }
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
            string scene=glyphs.Length>0?"<section>"+glyphs+"</section>":"<img draggable='false' alt='SVG 无法显示，请切换到源码检查' src='data:image/svg+xml;base64,"+Convert.ToBase64String(Encoding.UTF8.GetBytes(text))+"'>";
            return head+@"<style>*{box-sizing:border-box}body{margin:0;background-color:#f8f9fb;background-image:radial-gradient(#dce1e7 .8px, transparent .9px);background-size:15px 15px;user-select:none;overflow:hidden;color:#39495d;font:13px 'Microsoft YaHei UI'}
main{position:fixed;inset:0;cursor:grab;touch-action:none}main.drag{cursor:grabbing}#scene{position:absolute;transform-origin:0 0}img{display:block;width:70vw;height:70vh;object-fit:contain;pointer-events:none}
section{background:white;display:grid;width:min(86vw,880px);grid-template-columns:repeat(auto-fill,minmax(100px,1fr));padding:12px;border-radius:12px}figure{margin:0;padding:12px 4px;text-align:center;overflow:hidden}svg{width:58px;height:58px}figcaption{overflow:hidden;white-space:nowrap;text-overflow:ellipsis}button{position:fixed;right:14px;bottom:14px;padding:7px 12px;color:#324963;border:1px solid #d7dfe8;border-radius:18px;background:white;cursor:pointer}</style>
<main><div id='scene'>"+scene+"</div></main><button>适应窗口</button><script nonce='"+nonce+@"'>
const pane=document.querySelector('main'),scene=document.querySelector('#scene'),reset=document.querySelector('button');
let x,y,k,drag;
function draw(){scene.style.transform='translate('+x+'px,'+y+'px) scale('+k+')'}
function fit(){k=1;x=Math.round((innerWidth-scene.offsetWidth)/2);y=Math.max(16,Math.round((innerHeight-scene.offsetHeight)/2));draw()}
fit();reset.onclick=fit;pane.ondblclick=fit;window.onresize=fit;
pane.addEventListener('wheel',e=>{e.preventDefault();let scale=Math.min(30,Math.max(.04,k*Math.exp(-e.deltaY*(e.deltaMode ? .04 : .0016))));
x=e.clientX-(e.clientX-x)*scale/k;y=e.clientY-(e.clientY-y)*scale/k;k=scale;draw()},{passive:false});
pane.onpointerdown=e=>{if(e.button!==0)return;pane.setPointerCapture(e.pointerId);drag=[e.clientX-x,e.clientY-y];pane.classList.add('drag')};
pane.onpointermove=e=>{if(!drag)return;x=e.clientX-drag[0];y=e.clientY-drag[1];draw()};
pane.onlostpointercapture=pane.onpointercancel=pane.onpointerup=()=>{drag=null;pane.classList.remove('drag')};
</script>";
        }
    }
}
