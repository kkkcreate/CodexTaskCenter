using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        const int HtmlPreviewLimit=16*1024*1024;
        static bool IsHtml(string path)
        {
            return path!=null && (path.EndsWith(".html",StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".htm",StringComparison.OrdinalIgnoreCase));
        }
        async void RefreshHtml()
        {
            var tab=selectedTab;
            if(tab==null || editedTab!=tab || !IsHtml(tab.Path) || !PreviewVisible)return;
            // 有修改时预览编辑缓冲区，避免重新读取磁盘覆盖未保存内容。
            if(unsaved.ContainsKey(tab.Path))PreviewDocument();
            else await LoadFile(tab,false);
        }
        static string HtmlAssetType(string path)
        {
            switch(Path.GetExtension(path).ToLowerInvariant())
            {
                case ".css":return "text/css";
                case ".js":case ".mjs":return "text/javascript";
                case ".png":return "image/png";
                case ".jpg":case ".jpeg":return "image/jpeg";
                case ".gif":return "image/gif";
                case ".webp":return "image/webp";
                case ".svg":return "image/svg+xml";
                case ".ico":return "image/x-icon";
                case ".avif":return "image/avif";
                case ".ttf":return "font/ttf";
                case ".otf":return "font/otf";
                case ".woff":return "font/woff";
                case ".woff2":return "font/woff2";
                default:return null;
            }
        }
        // 仅提供页面目录下的普通静态文件。逐级检查目录链接，避免将整个工作区映射给网页。
        static byte[] HtmlAsset(string root,string relative)
        {
            string path=root;
            foreach(var part in relative.Split('/'))
            {
                if(part.Length==0 || part.StartsWith(".") || part.EndsWith(".") || part.EndsWith(" ") ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return null;
                path=Path.Combine(path,part);
                if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System))!=0)return null;
            }
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new BinaryReader(file))
                return file.Length>HtmlPreviewLimit?null:reader.ReadBytes((int)file.Length);
        }
        static string ReadHtml(string path)
        {
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                if(file.Length>HtmlPreviewLimit)throw new IOException("HTML 文件超过本地预览上限。");
                using(var reader=new StreamReader(file,new UTF8Encoding(false,true),true))return reader.ReadToEnd();
            }
        }
        async Task PrepareHtml(WebView2CompositionControl web,string path,string text)
        {
            if(text==null)text=await Task.Run(()=>ReadHtml(path));
            var body=Encoding.UTF8.GetBytes(text);
            var environment=await TerminalSurface.BrowserEnvironment();
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            if(closed || previewBrowser!=web)return;
            var core=await PrepareBrowser(web,environment,true);
            if(closed || previewBrowser!=web)return;
            string root=Path.GetDirectoryName(path);
            var page=new Uri("https://"+Guid.NewGuid().ToString("N")+".preview.invalid/"+Uri.EscapeDataString(Path.GetFileName(path)));
            const string policy="default-src 'none'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; "+
                "img-src 'self' data: blob:; font-src 'self' data:; base-uri 'self'; form-action 'none'; frame-ancestors 'none'; worker-src 'none'";
            const string headers="Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n";
            // 每次打开都生成单独的源，只允许当前文档及锚点。外链必须由用户点击，并在独立网页页签中打开。
            core.NavigationStarting+=(s,e)=>{
                Uri target;
                bool valid=HttpAddress(e.Uri,out target);
                if(valid && target.GetLeftPart(UriPartial.Path)==page.AbsoluteUri)return;
                e.Cancel=true;
                if(valid && target.Host!=page.Host)OpenWebLink(e.Uri,e.IsUserInitiated);
            };
            core.NewWindowRequested+=(s,e)=>{
                e.Handled=true;
                Uri url;
                if(HttpAddress(e.Uri,out url) && url.Host!=page.Host)OpenWebLink(e.Uri,e.IsUserInitiated);
            };
            core.FrameNavigationStarting+=(s,e)=>e.Cancel=true;
            core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested+=async(s,e)=>{
                Uri target;
                if(e.Request.Method!="GET" || !HttpAddress(e.Request.Uri,out target) ||
                    target.Scheme!="https" || target.Host!=page.Host || !target.IsDefaultPort)
                {
                    e.Response=environment.CreateWebResourceResponse(null,403,"Forbidden",headers);return;
                }
                if(e.ResourceContext==CoreWebView2WebResourceContext.Document && target.AbsolutePath==page.AbsolutePath)
                {
                    e.Response=environment.CreateWebResourceResponse(new MemoryStream(body,false),200,"OK",
                        headers+"Content-Type: text/html; charset=utf-8\r\nContent-Security-Policy: "+policy);
                    return;
                }
                string relative=Uri.UnescapeDataString(target.AbsolutePath.Substring(1));
                string type=HtmlAssetType(target.AbsolutePath);
                if(type==null){e.Response=environment.CreateWebResourceResponse(null,404,"Not Found",headers);return;}
                using(var wait=e.GetDeferral())
                {
                    byte[] data=null;
                    try{data=await Task.Run(()=>HtmlAsset(root,relative));}
                    catch(IOException){}
                    catch(UnauthorizedAccessException){}
                    catch(ArgumentException){}
                    catch(NotSupportedException){}
                    if(closed || previewBrowser!=web)return;
                    e.Response=data==null?environment.CreateWebResourceResponse(null,404,"Not Found",headers):
                        environment.CreateWebResourceResponse(new MemoryStream(data,false),200,"OK",headers+"Content-Type: "+type);
                }
            };
            var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted+=(s,e)=>result.TrySetResult(e.IsSuccess);
            core.Navigate(page.AbsoluteUri);
            if(await Task.WhenAny(result.Task,Task.Delay(15000))!=result.Task || !result.Task.Result)
                throw new IOException("本地网页未能完成加载。");
        }
    }
}
