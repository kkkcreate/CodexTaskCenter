using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace TaskCenter
{
    static class BrowserChecks
    {
        internal static int Run()
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var frame=new DispatcherFrame();
            int code=1;
            app.Dispatcher.BeginInvoke(new Action(async()=>{
                try{await ChatView.CheckBrowser();code=0;}
                catch(Exception ex){Console.WriteLine(ex);}
                finally{frame.Continue=false;}
            }));
            Dispatcher.PushFrame(frame);
            return code;
        }

        // 回环服务仅返回两张固定的测试页面，不接触真实网络和登录账号。
        internal static void Serve(TcpListener server)
        {
            try
            {
                while(true)
                using(var client=server.AcceptTcpClient())
                using(var socket=client.GetStream())
                {
                    socket.ReadTimeout=1500;
                    try
                    {
                        var reader=new StreamReader(socket,Encoding.ASCII);
                        string line=reader.ReadLine();
                        if(line==null)continue;
                        while(!String.IsNullOrEmpty(reader.ReadLine())){}
                        if(line.StartsWith("GET /site.png "))
                        {
                            var header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nConnection: close\r\n\r\n");
                            socket.Write(header,0,header.Length);
                            using(var bitmap=System.Drawing.SystemIcons.Information.ToBitmap())
                            using(var png=new MemoryStream())
                            {
                                bitmap.Save(png,System.Drawing.Imaging.ImageFormat.Png);
                                png.WriteTo(socket);
                            }
                            continue;
                        }
                        string title=line.StartsWith("GET /next ")?"Second":"First";
                        var page=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nConnection: close\r\n\r\n<title>"+title+"</title>"+
                            (title=="First"?"<link rel='icon' type='image/png' href='/site.png'>":"<link rel='icon' href='data:,'>"));
                        socket.Write(page,0,page.Length);
                    }
                    catch(IOException){}
                }
            }
            catch(SocketException){}
            catch(ObjectDisposedException){}
            catch(InvalidOperationException){}
        }
    }

    sealed partial class ChatView
    {
        static void BrowserAssert(bool valid,string message)
        {
            if(!valid)throw new InvalidOperationException(message);
            Console.WriteLine("通过 "+message);
        }

        internal static async Task CheckBrowser()
        {
            Uri target;
            BrowserAssert(ReleaseDownload(new Uri("https://github.com/example/app/releases/download/v1.2.3/app.zip")) &&
                ReleaseDownload(new Uri("https://github.com/example/app/releases/latest/download/app.zip?mode=1")) &&
                !new[]{"https://github.com/example/app/releases/tag/v1","https://github.com.evil.test/o/r/releases/download/v1/test",
                    "http://github.com/o/r/releases/download/v1/test","https://user@github.com/o/r/releases/download/v1/test",
                    "https://github.com:3000/o/r/releases/download/v1/test"}.Any(raw=>ReleaseDownload(new Uri(raw))),
                "仅由用户主动打开的 GitHub HTTPS 发行附件交给系统浏览器");
            string draftUrl="http://localhost:8013/#/business-tools/structure-queries/FabricManager";
            var urls=MessageLinks("请打开"+draftUrl+"，然后看 [文档](https://example.com/faq(a)?x=1&y=2)。还有 baidu.com。").ToList();
            BrowserAssert(urls.Count==3 && urls[0].Address.OriginalString==draftUrl &&
                urls[1].Address.OriginalString=="https://example.com/faq(a)?x=1&y=2" && urls[2].Address.Host=="baidu.com" &&
                !MessageLinks(@"user@example.com file:///C:/app.com javascript:example.com a.vue C:\d\e.com https://me:secret@host.com").Any(),
                "输入框网址保留路径、锚点、括号和参数，排除标点、凭据、邮箱及文件路径");
            BrowserAssert(WebAddress("baidu.com",out target) && target.AbsoluteUri=="https://baidu.com/" &&
                WebAddress("ChatGPT.com:8443/chat?q=1#test",out target) && target.AbsoluteUri=="https://chatgpt.com:8443/chat?q=1#test" &&
                WebAddress("www.example.com.cn",out target) && WebAddress("192.168.1.100:9000",out target) && target.Port==9000 &&
                target.Scheme=="http","输入普通域名、二级域名、路径、端口和局域网地址");
            BrowserAssert(!new[]{"Chat.xaml","main.ts","BomTable.vue",".env","package.json","README.md","file:///C:/a.txt",
                "user@example.com","chatgpt.com:88@evil.com",@"C:\code\x.com","a..b.com","a.com:99999","javascript:foo.com"}.Any(x=>WebAddress(x,out target)) &&
                !WebAddress("baidu.com",out target,false) && !HttpAddress("baidu.com",out target),"文件、其他协议和网页发起的导航不会自动补全域名");
            BrowserAssert(WebAddress("localhost:8080/test",out target) && target.IsLoopback &&
                !HttpAddress("localhost:8080/test",out target) &&
                WebAddress("https://example.invalid",out target) &&
                !WebAddress("file:///C:/other.txt",out target) && !WebAddress("javascript:alert(1)",out target) &&
                !WebAddress("https://name:secret@example.invalid/",out target),"地址栏接受网页和本地服务，拒绝其他协议和内嵌凭据");
            string root=Path.Combine(Path.GetTempPath(),"TaskCenterHtml-"+Guid.NewGuid().ToString("N"));
            string workspace=Directory.CreateDirectory(Path.Combine(root,"workspace")).FullName;
            string folder=Directory.CreateDirectory(Path.Combine(root,"本地 预览")).FullName;
            string oldHome=Environment.GetEnvironmentVariable("CODEX_HOME");
            Environment.SetEnvironmentVariable("CODEX_HOME",root);
            var view=new ChatView(folder:workspace);
            var window=new Window{Content=view.Root,ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None,
                Width=900,Height=650,Left=-20000,Top=-20000};
            Exception error=null;
            view.ErrorHandler=(message,ex)=>error=new Exception(message,ex);
            Func<Func<bool>,Task> wait=async ready=>{
                for(int i=0;i<260 && !ready() && error==null;i++)await Task.Delay(60);
                if(error!=null)throw error;
                if(!ready())
                {
                    var notice=view.selectedTab==null || view.selectedTab.Page==null?null:view.selectedTab.Page.FindName("WebNotice") as TextBlock;
                    var web=view.selectedTab==null?null:view.selectedTab.Browser;
                    throw new TimeoutException("等待浏览器超时 "+(notice==null?"":notice.Text)+(web==null || web.CoreWebView2==null?"":
                        web.CoreWebView2.Source+" 图标 "+web.CoreWebView2.FaviconUri+" 请求序号 "+view.selectedTab.IconRequest));
                }
            };
            Func<Task> preview=()=>wait(()=>view.PreviewVisible && view.previewReady);
            Action<string> click=id=>view.Btn(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Action<string> link=url=>{
                var doc=new MarkdownView(view).Render("[查看页面]("+url+")");
                ((Paragraph)doc.Blocks.FirstBlock).Inlines.OfType<Hyperlink>().Single().RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            };
            var server=new TcpListener(IPAddress.Loopback,0);
            server.Start();
            var serving=Task.Run(()=>BrowserChecks.Serve(server));
            try
            {
                window.Show();view.fileWide=true;
                window.UpdateLayout();
                var frame=view.Get<Border>("InputFrame");
                view.ComposerActions(true,false);window.UpdateLayout();
                var stop=view.Btn("Stop");
                var glyph=(System.Windows.Shapes.Path)stop.Content;
                var bounds=glyph.Data.Bounds;
                var center=glyph.TranslatePoint(new Point(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2),stop);
                BrowserAssert(Math.Abs(stop.ActualWidth/2-center.X)<.01 && Math.Abs(stop.ActualHeight/2-center.Y)<.01,"停止按钮内外图形同心");
                Check.CaptureElement(stop,"StopCentered",6);
                view.Draft=draftUrl;window.UpdateLayout();await Task.Delay(60);
                var prompt=view.input;
                var firstRun=(Run)((Paragraph)prompt.Document.Blocks.FirstBlock).Inlines.FirstInline;
                var hitRect=firstRun.ContentStart.GetPositionAtOffset(7).GetCharacterRect(LogicalDirection.Forward);
                var hitLink=view.draftLinks.At(new Point(hitRect.X+1,hitRect.Y+hitRect.Height/2));
                BrowserAssert(hitLink!=null && hitLink.Address.OriginalString==draftUrl,"点击输入框内的网址文字可定位到完整链接");
                BrowserAssert(view.Btn("DraftGlobe").IsVisible && firstRun.TextEffects.Count==1 &&
                    firstRun.TextEffects[0].PositionCount==draftUrl.Length && view.Draft==draftUrl,"输入框整条网址上色，地球按钮可见，原文不变");
                Check.CaptureElement(frame,"DraftAddress",1);
                window.Width=362;window.UpdateLayout();await Task.Delay(50);
                Check.CaptureElement(frame,"DraftAddressThin",1.5);
                window.Width=900;window.UpdateLayout();
                prompt.Selection.Select(firstRun.ContentEnd,firstRun.ContentEnd);
                prompt.Selection.Text=" 其他文字";window.UpdateLayout();
                BrowserAssert(view.Draft==draftUrl+" 其他文字" && firstRun.TextEffects[0].PositionCount==draftUrl.Length,"继续输入不污染链接范围");
                prompt.Undo();window.UpdateLayout();
                BrowserAssert(view.Draft==draftUrl && view.Btn("DraftGlobe").IsVisible,"网址上色不占用撤销步骤");
                string testAddress="http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/test#detail";
                var generated=new TurnSummary();
                var launch=new StepData(new System.Collections.Generic.Dictionary<string,object>()){
                    Command="pwsh.exe -Command \"adeck start --background --no-open\"",
                    Output="Artifact: html/demo\nOpen: https://example.org/html/demo\nLocal: "+testAddress.Replace("/test#detail","/html/DEMO?key=local"),
                    Status="completed"};
                var addressToOpen=generated.Record("generated",launch);
                BrowserAssert(addressToOpen!=null && addressToOpen.IsLoopback && generated.Record("generated",launch)==null,
                    "只处理本轮生成的本机预览一次，保留本机访问参数");
                view.OpenGeneratedPreview(addressToOpen);
                await wait(()=>view.selectedTab!=null && view.selectedTab.Title.Text=="First");
                var generatedTab=view.selectedTab;
                view.HideSide();view.OpenGeneratedPreview(addressToOpen);
                BrowserAssert(view.fileOpen && view.selectedTab==generatedTab && generatedTab.Path==addressToOpen.AbsoluteUri && view.sideTabs.Count==1,
                    "生成预览使用内置页签，再次打开复用原页");
                view.CloseTab(generatedTab);view.recentPages.Clear();
                launch.Status="failed";
                BrowserAssert(generated.Record("failed",launch)==null,"失败的预览不会自动打开");
                launch.Status="completed";launch.Command="adeck status";
                BrowserAssert(generated.Record("status",launch)==null,"读取历史和查询状态不会自动打开");
                launch.Command="adeck start --background";launch.Output="Artifact: html/demo\nOpen: http://127.0.0.1:8090/html/test?redirect=other";
                BrowserAssert(generated.Record("unexpected",launch)==null,"额外跳转参数不触发访问");
                launch.Output="Artifact: html/demo\nOpen: https://example.org/html/demo";
                BrowserAssert(generated.Record("external",launch)==null,"云端预览不会自动打开");
                view.Draft=testAddress;window.UpdateLayout();
                click("DraftGlobe");
                click("DraftGlobe");
                await wait(()=>view.selectedTab!=null && view.selectedTab.Title.Text=="First");
                BrowserAssert(view.Draft==testAddress && view.selectedTab.Path.EndsWith("#detail"),"点击输入框地球在软件内打开本地服务，不发送或修改草稿");
                var opened=view.selectedTab;
                BrowserAssert(view.sideTabs.Count==1,"网页仍在初始化时连续点击只保留一份");
                await wait(()=>opened.SiteIcon.Content!=null);
                window.UpdateLayout();
                BrowserAssert(Check.Visuals<Image>(opened.Header).Any(i=>i.Source!=null && i.ActualWidth>=13),"网页页签加载当前网站图标");
                Check.CaptureElement(view.Get<Border>("TabBar"),"WebTabIcon",1.3);
                await opened.Browser.CoreWebView2.ExecuteScriptAsync("window.reuseProbe=73");
                view.HideSide();link(testAddress);
                await wait(()=>view.fileOpen);
                BrowserAssert(view.sideTabs.Count==1 && view.selectedTab==opened &&
                    await opened.Browser.CoreWebView2.ExecuteScriptAsync("window.reuseProbe")=="73","点击对话链接仅激活已有网页并保留页面状态");
                var pageCard=view.PreviewLink(new TurnPage{Address=new Uri(testAddress),Title="网页预览"});
                pageCard.Measure(new Size(550,90));pageCard.Arrange(new Rect(0,0,550,90));pageCard.UpdateLayout();
                view.HideSide();Check.Visuals<Button>(pageCard).First(b=>Equals(b.Content,"打开")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                BrowserAssert(view.fileOpen && view.selectedTab==opened && view.sideTabs.Count==1,"网页预览卡片也复用已有标签");
                foreach(string other in new[]{testAddress.Replace("#detail","#list"),testAddress.Replace("#detail","?a=1#detail"),testAddress.Replace("/test","/Test")})
                {
                    view.OpenUserWebLink(new Uri(other));
                    BrowserAssert(view.sideTabs.Count==2 && view.selectedTab!=opened,"不同页面独立打开 "+other);
                    view.CloseTab(view.selectedTab);
                }
                view.CloseTab(view.selectedTab);
                view.recentPages.Clear();
                view.Draft="";window.UpdateLayout();
                BrowserAssert(!view.Btn("DraftGlobe").IsVisible,"清空网址后恢复普通输入框");
                view.NewTab();
                var query=view.Get<TextBox>("SideQuery");
                var suggest=view.Btn("WebSuggestion");
                var launcher=(Grid)view.Get<ScrollViewer>("Launcher").Content;
                window.UpdateLayout();await Task.Delay(60);
                Action<Key> key=k=>query.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(query),0,k){RoutedEvent=UIElement.PreviewKeyDownEvent});
                query.Text="package.json";
                query.Text="baidu.com";
                await Task.Delay(240);window.UpdateLayout();
                var popup=view.Get<Border>("QueryPanel");
                Check.CaptureElement(popup,"WebSuggestion");
                BrowserAssert(suggest.IsVisible && (string)suggest.Content=="baidu.com" && (string)suggest.ToolTip=="https://baidu.com/" &&
                    view.Get<TextBlock>("SideHint").Visibility==Visibility.Collapsed && view.Get<StackPanel>("SideResults").Children.Count==0 &&
                    Math.Abs(popup.ActualWidth-launcher.ActualWidth)<1,"网址建议弹层与输入框等宽且旧的文件搜索不会覆盖网址 "+suggest.Visibility+" / "+suggest.IsVisible+" / "+suggest.Content+" / "+suggest.ToolTip+" / "+popup.ActualWidth+" / "+launcher.ActualWidth);
                key(Key.Escape);
                BrowserAssert(!suggest.IsVisible && query.IsVisible && view.fileOpen && query.Text=="baidu.com","Esc 关闭网址建议并保留输入");
                query.Text="chatgpt.com";window.UpdateLayout();
                BrowserAssert(suggest.IsVisible && (string)suggest.ToolTip=="https://chatgpt.com/","再次输入域名重新显示建议 "+suggest.Visibility+" / "+suggest.ToolTip+" / "+query.Text);
                query.Text="README.md";
                BrowserAssert(!suggest.IsVisible && suggest.Content==null,"切回文件查询立即移除网址建议");
                var anchor=view.Get<Grid>("QueryAnchor");
                var tools=view.Get<System.Windows.Controls.Primitives.UniformGrid>("SideTools");
                double y=tools.TranslatePoint(new Point(),view.Root).Y;
                var webSearch=view.Btn("SearchWeb");
                await wait(()=>webSearch.IsVisible);
                BrowserAssert(view.SuggestionsVisible && !view.Get<TextBlock>("SideHint").IsVisible &&
                    Math.Abs(tools.TranslatePoint(new Point(),view.Root).Y-y)<1,"无本地匹配时弹层首行可搜索网页，快捷入口不移动");
                key(Key.Escape);
                BrowserAssert(!view.SuggestionsVisible && view.fileOpen && query.Text=="README.md","Esc 关闭空结果浮层并保留文件查询");
                view.RememberPage("https://speedtest.cn/","测速网 - 专业测网速，网速测试，宽带测速、游戏测速");
                query.Text="测试";await wait(()=>webSearch.IsVisible);
                popup.UpdateLayout();
                BrowserAssert(view.Get<StackPanel>("SideResults").Children.Count==1 && (string)webSearch.Content=="测试" &&
                    Check.Visuals<TextBlock>(webSearch).Any(x=>x.Text=="搜索网页"),"关键词旁显示搜索网页，下面保留匹配的网页历史");
                Check.CaptureElement(popup,"WebSearchKeyword",1.25);
                BrowserAssert(SearchAddress("测试 & a+#").Query=="?wd=%E6%B5%8B%E8%AF%95%20%26%20a%2B%23" &&
                    SearchAddress(@"D:\tmp\missing.txt")==null && SearchAddress("https://a:secret@invalid")==null,"搜索词编码并排除本地路径及带凭据的链接");
                // 预置一个已打开的结果页，核对点击和回车均只切换页签，测试不连接实际搜索服务。
                var searchTab=view.AddSideTab(PageType.Web,"已打开的搜索",SearchAddress("测试").AbsoluteUri);
                view.NewTab();window.UpdateLayout();query.Text="测试";
                await wait(()=>webSearch.IsVisible);click("SearchWeb");
                BrowserAssert(view.selectedTab==searchTab && view.sideTabs.Count==1,"单击搜索网页复用已有结果");
                view.NewTab();window.UpdateLayout();query.Text="测试";key(Key.Enter);
                await wait(()=>view.selectedTab==searchTab);
                BrowserAssert(view.sideTabs.Count==1,"快速回车等待本地搜索完成后打开网页");
                view.CloseTab(searchTab);view.recentPages.Clear();view.NewTab();window.UpdateLayout();
                foreach(string ext in new[]{"html","css","ts","vue","json","md","js","txt","svg"})
                    File.WriteAllText(Path.Combine(workspace,"index."+ext),"sample");
                query.Text="index";
                var results=view.Get<StackPanel>("SideResults");
                await wait(()=>results.Children.Count==9 && view.Get<ScrollViewer>("QueryScroll").ScrollableHeight>0);
                BrowserAssert(view.SuggestionsVisible && !webSearch.IsVisible && Math.Abs(anchor.ActualWidth-popup.ActualWidth)<1 &&
                    Math.Abs(tools.TranslatePoint(new Point(),view.Root).Y-y)<1,"多条文件结果限制在等宽浮层内滚动");
                Action checkIcons=()=>{
                    popup.UpdateLayout();
                    var icons=Check.Visuals<Viewbox>(results).ToList();
                    BrowserAssert(icons.Count==9 && icons.All(icon=>Math.Abs(icon.ActualWidth-16)<1 &&
                        Math.Abs(icon.ActualHeight-16)<1 && System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(icon)==null &&
                        icon.TranslatePoint(new Point(16,0),results).X<=((DockPanel)icon.Parent).Children[1].TranslatePoint(new Point(),results).X-8),
                        "文件搜索浮层的九种图标完整显示且与文件名留有间距，宽度 "+popup.ActualWidth);
                };
                checkIcons();
                Check.CaptureElement(popup,"FileSuggestions",1);
                key(Key.Escape);
                double originalWidth=launcher.MaxWidth;
                launcher.MaxWidth=300;window.UpdateLayout();
                query.Text="index.";
                await wait(()=>results.Children.Count==9 && popup.IsVisible && popup.ActualWidth<=301);
                checkIcons();
                Check.CaptureElement(popup,"FileSuggestionsNarrow",1.5);
                key(Key.Escape);
                launcher.MaxWidth=originalWidth;window.UpdateLayout();
                query.Text="index.ts";key(Key.Escape);await Task.Delay(240);
                BrowserAssert(!view.SuggestionsVisible && results.Children.Count==0,"关闭时取消在途文件查询，不再弹出");
                string localAddress="127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port;
                query.Text=localAddress;click("WebSuggestion");
                await wait(()=>view.selectedTab.Title.Text=="First");
                BrowserAssert(view.sideTabs.Count==1 && view.selectedTab.Kind==PageType.Web,"点击建议在原位置打开应用内网页");
                await wait(()=>view.selectedTab.SiteIcon.Content!=null);
                view.CloseTab(view.selectedTab);
                view.NewTab();window.UpdateLayout();
                query.Text="First";
                await wait(()=>view.SuggestionsVisible && results.Children.Count==1 && webSearch.IsVisible);
                popup.UpdateLayout();
                BrowserAssert(Check.Visuals<Image>(results).Any(i=>i.Source!=null),"网址历史保留网站图标");
                BrowserAssert(((Button)results.Children[0]).ToolTip.ToString().StartsWith(localAddress),"搜索中可按标题找回当前对话已打开的网页");
                query.Text=localAddress+"/next";key(Key.Enter);
                await wait(()=>view.selectedTab.Title.Text=="Second");
                BrowserAssert(view.sideTabs.Count==1,"回车打开带路径的本地网址");
                view.CloseTab(view.selectedTab);
                view.fileWide=true;
                string sample=Environment.GetEnvironmentVariable("TASKCENTER_WORKFLOW_SAMPLE");
                if(!String.IsNullOrEmpty(sample))
                {
                    link(new Uri(sample).AbsoluteUri.Substring("file://".Length));
                    await preview();
                    var page=view.previewBrowser.CoreWebView2;
                    BrowserAssert(await page.ExecuteScriptAsync("document.querySelectorAll('[data-job]').length>0")=="true","对话链接在真实浏览器中渲染工作流样稿");
                    var shot=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots"));
                    using(var output=File.Create(Path.Combine(shot.FullName,"EmbeddedWorkflow.png")))
                        await page.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,output);
                    BrowserAssert(await page.ExecuteScriptAsync("(()=>{let n=document.querySelectorAll('[data-job]').length;document.querySelector('[data-group]').click();let m=document.querySelectorAll('[data-job]').length;return m>0&&m<n})()")=="true","HTML 样稿脚本可交互筛选");
                    view.CloseTab(view.selectedTab);
                }
                string path=Path.Combine(folder,"workflow-view.html");
                Directory.CreateDirectory(Path.Combine(folder,"assets"));
                File.WriteAllText(Path.Combine(folder,"assets","test.css"),"body { color: rgb(11, 22, 33) }");
                File.WriteAllText(Path.Combine(folder,"assets","test.js"),"document.title='Workflow'");
                File.WriteAllText(path,"<link rel='stylesheet' href='assets/test.css'><body>内容<script src='assets/test.js'></script></body>");
                link(new Uri(path).AbsoluteUri.Substring("file://".Length));
                await preview();
                var external=view.selectedTab;
                var core=view.previewBrowser.CoreWebView2;
                BrowserAssert(view.SourceText.IsReadOnly && external.Path==path && !core.Settings.IsWebMessageEnabled &&
                    !core.Settings.AreHostObjectsAllowed && core.Source.StartsWith("https://") &&
                    await core.ExecuteScriptAsync("document.title==='Workflow' && getComputedStyle(document.body).color==='rgb(11, 22, 33)'")=="true",
                    "对话里的工作区外 HTML 默认预览，源码只读，相对样式与脚本有效");
                BrowserAssert(HtmlAsset(folder,"../not-visible.js")==null && HtmlAsset(folder,".git/config.js")==null &&
                    HtmlAssetType("settings.json")==null && HtmlAssetType("worker.exe")==null,"本地资源不能越过页面目录或加载私密配置");
                click("HtmlToggle");
                BrowserAssert(!view.PreviewVisible && view.SourceText.Text.Contains("assets/test.css"),"可切换到工作区外的只读源码");
                click("HtmlToggle");await preview();
                File.WriteAllText(path,"<title>Updated</title>");
                click("HtmlRefresh");await preview();
                BrowserAssert(view.previewBrowser.CoreWebView2.DocumentTitle=="Updated","刷新重新读取磁盘中的 HTML");

                foreach(var ext in new[]{".html",".HTM"})
                {
                    var file=Path.Combine(workspace,"tree"+ext);
                    File.WriteAllText(file,"<title>Tree</title>");
                    var leaf=view.Leaf(external,file,false,false);
                    Action open=()=>leaf.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(view.Root),0,Key.Enter){RoutedEvent=UIElement.KeyDownEvent});
                    open();await wait(()=>view.editedTab==external && view.SourceText.Text.Contains("<title>Tree</title>"));
                    BrowserAssert(!view.PreviewVisible && external.SourceOnly==file,"文件树默认查看源码 "+ext);
                    click("HtmlToggle");await preview();
                    open();
                    BrowserAssert(!view.PreviewVisible && view.SourceText.Text.Contains("<title>Tree</title>"),"树中再次打开手动预览的网页回到源码 "+ext);
                }
                external.Path=path;external.Rename(Path.GetFileName(path));await view.LoadFile(external);await preview();
                string editable=Path.Combine(workspace,"index.htm");
                File.WriteAllText(editable,"<title>Old</title>");
                await view.OpenFile(editable,"index.htm");await preview();
                var local=view.selectedTab;
                click("HtmlToggle");
                view.SourceText.Text="<title>Edited</title>";
                click("HtmlToggle");await preview();
                BrowserAssert(view.previewBrowser.CoreWebView2.DocumentTitle=="Edited" && view.unsaved.ContainsKey(editable) &&
                    File.ReadAllText(editable).Contains("Old"),"预览未保存编辑时不写回磁盘");
                click("HtmlRefresh");await preview();
                BrowserAssert(view.previewBrowser.CoreWebView2.DocumentTitle=="Edited" && view.unsaved.ContainsKey(editable) &&
                    File.ReadAllText(editable).Contains("Old"),"手动刷新保留未保存的修改");
                view.SelectPage(external);await preview();
                view.SelectPage(local);await preview();
                BrowserAssert(view.SourceText.Text.Contains("Edited") && view.unsaved.ContainsKey(editable),"往返页签保留未保存的 HTML");
                BrowserAssert(await view.SaveSource(view.activeSource),"保存工作区 HTML");
                await preview();
                BrowserAssert(view.previewBrowser.CoreWebView2.DocumentTitle=="Edited" && !view.unsaved.ContainsKey(editable) &&
                    File.ReadAllText(editable).Contains("Edited"),"保存后刷新预览并清除未保存标记");

                string url="http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port;
                view.NewTab();click("NewBrowser");
                var tab=view.selectedTab;
                var address=(TextBox)tab.Page.FindName("WebLocation");
                window.UpdateLayout();
                await wait(()=>PresentationSource.FromVisual(address)!=null);
                Action<string> navigate=to=>{
                    address.Text=to;
                    address.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(address),0,Key.Enter){RoutedEvent=UIElement.KeyDownEvent});
                };
                Func<string,Button> button=id=>(Button)tab.Page.FindName(id);
                navigate(url);
                await wait(()=>tab.Title.Text=="First");
                await wait(()=>tab.SiteIcon.Content!=null);
                navigate(url+"/next");
                await wait(()=>tab.Title.Text=="Second" && button("WebBack").IsEnabled);
                await wait(()=>tab.SiteIcon.Content==null);
                BrowserAssert(tab.SiteIcon.Content==null,"跳转到无图标的网页清除上一页图标");
                button("WebBack").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await wait(()=>tab.Title.Text=="First" && button("WebForward").IsEnabled);
                button("WebForward").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await wait(()=>tab.Title.Text=="Second");
                BrowserAssert(address.Text==url+"/next" && button("WebExternal").IsEnabled && button("WebRefresh").IsEnabled &&
                    !tab.Browser.CoreWebView2.Settings.IsWebMessageEnabled && !tab.Browser.CoreWebView2.Settings.AreHostObjectsAllowed,
                    "浏览器地址、前进后退、刷新及外部打开入口与页面同步");
                bool reloaded=false;
                tab.Browser.CoreWebView2.NavigationCompleted+=(s,e)=>reloaded=e.IsSuccess;
                button("WebRefresh").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await wait(()=>reloaded);
                BrowserAssert(tab.Browser.CoreWebView2.Source==url+"/next","点击刷新重新加载当前网页");
                navigate("file:///C:/other.txt");
                BrowserAssert(((TextBlock)tab.Page.FindName("WebNotice")).Visibility==Visibility.Visible &&
                    tab.Browser.CoreWebView2.Source==url+"/next","浏览器拦截本地文件地址");
                button("WebDismiss").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                BrowserAssert(((TextBlock)tab.Page.FindName("WebNotice")).Visibility==Visibility.Collapsed,"网页错误可手动关闭");
                window.Width=326;window.UpdateLayout();
                BrowserAssert(address.ActualWidth>110 && button("WebExternal").ActualWidth>=29,"窄窗口保留地址栏和完整导航按钮");
                link(url+"/");
                await wait(()=>view.selectedTab!=tab && view.selectedTab.Title.Text=="First");
                view.CloseTab(view.selectedTab);
                BrowserAssert(view.selectedTab==tab && tab.Browser.CoreWebView2.Source==url+"/next","会话网页链接在新标签打开，关闭后恢复原网页");
                view.CloseTab(tab);view.CloseTab(local);view.CloseTab(external);
                BrowserAssert(!view.sideTabs.Any() && view.previewBrowser==null,"关闭网页和 HTML 标签后释放浏览器");
            }
            finally
            {
                server.Stop();
                view.Dispose();window.Close();
                Environment.SetEnvironmentVariable("CODEX_HOME",oldHome);
                serving.Wait(3000);
                Directory.Delete(root,true);
            }
        }
    }
}
