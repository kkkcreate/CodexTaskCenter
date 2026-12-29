using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        static bool WebAddress(string input,out Uri target,bool typed=true)
        {
            // 只有用户输入才补全域名，保留 Markdown 相对文件链接及网页跳转的原有校验。
            if(input!=null && Regex.IsMatch(input,@"\A(localhost|127\.0\.0\.1|\[::1\])(?=[:/?#]|\z)",RegexOptions.IgnoreCase))
                input="http://"+input;
            if(HttpAddress(input,out target))return true;
            if(!typed || String.IsNullOrWhiteSpace(input) || input.Length>8192)return false;
            var end=input.IndexOfAny(new[]{'/','?','#',':'});
            var host=end<0?input:input.Substring(0,end);
            if(host.Length>253 || host.IndexOf('.')<=0 || host.Contains("..") ||
                end>=0 && input[end]==':' && !Regex.IsMatch(input.Substring(end),@"\A:[0-9]{1,5}(?:[/?#]|\z)"))return false;
            // 域名和文件名共用一个搜索框。常用域名后缀才自动补全，其他站点仍可显式输入协议。
            var kind=Uri.CheckHostName(host);
            if(kind==UriHostNameType.IPv4)
            {
                if(!Regex.IsMatch(host,@"\A(?:[0-9]{1,3}\.){3}[0-9]{1,3}\z"))return false;
            }
            else if(kind!=UriHostNameType.Dns || host.Contains("_") ||
                !Regex.IsMatch(host,@"\.(?:com|net|org|edu|gov|mil|int|info|biz|io|ai|co|me|tv|cn|hk|tw|mo|us|ca|uk|de|fr|jp|kr|in|au|it|nl|ru|sg|br|ch|eu|es|se|nz|cc|top|xyz|dev|app|cloud|tech|site|online|pro|shop|store|live|wiki|link|team|work|local|test|公司|网络|中国|xn--[a-z0-9-]+)\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return false;
            return HttpAddress((kind==UriHostNameType.IPv4?"http://":"https://")+input,out target);
        }
        static bool HttpAddress(string input,out Uri target)
        {
            target=null;
            if(String.IsNullOrWhiteSpace(input) || Regex.IsMatch(input,@"[\\\x00-\x1f]"))return false;
            return Uri.TryCreate(input,UriKind.Absolute,out target) &&
                (target.Scheme==Uri.UriSchemeHttp || target.Scheme==Uri.UriSchemeHttps) &&
                target.Host!="" && target.UserInfo=="";
        }
        internal static bool ReleaseDownload(Uri url)
        {
            return url!=null && url.IsAbsoluteUri && url.Scheme==Uri.UriSchemeHttps && url.IsDefaultPort &&
                url.Host=="github.com" && url.UserInfo=="" &&
                Regex.IsMatch(url.AbsolutePath,@"\A/[^/]+/[^/]+/releases/(?:download/[^/]+|latest/download)/[^/]+\z");
        }
        // 仅处理用户主动打开的发行附件。内嵌网页与本地预览都不能借自动跳转启动外部程序。
        void OpenGeneratedPreview(Uri url)
        {
            // 切到别的会话、文件或终端后不抢焦点，仍可从本轮预览卡片打开。
            if(!closed && Root.IsVisible && !fileOpen && url!=null && url.IsLoopback)OpenWeb(url);
        }
        void OpenUserWebLink(Uri url)
        {
            if(closed)return;
            if(!ReleaseDownload(url)){OpenWeb(url);return;}
            try{Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});}
            catch(Exception ex){ChatError(ex,"无法在系统浏览器中打开下载链接");}
        }
        void OpenAddress()
        {
            var query=Get<TextBox>("SideQuery");
            Uri url;
            if(WebAddress(query.Text.Trim(),out url)){OpenUserWebLink(url);return;}
            if(fileSearch!=null)fileSearch.Cancel();
            query.Focus();query.SelectAll();SideHint("请输入域名、完整网址或 localhost 地址。");
        }

        // 网页与本地 HTML 使用不同的临时配置。两者均不能访问终端的宿主对象、消息或凭据。
        static async Task<CoreWebView2> PrepareBrowser(WebView2CompositionControl web,CoreWebView2Environment environment,bool local)
        {
            var options=environment.CreateCoreWebView2ControllerOptions();
            options.ProfileName=local?"LocalHtml":"WebTabs";
            options.IsInPrivateModeEnabled=true;
            web.AllowExternalDrop=false;
            await web.EnsureCoreWebView2Async(environment,options);
            var core=web.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsWebMessageEnabled=false;
            core.Settings.AreDevToolsEnabled=false;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.AreBrowserAcceleratorKeysEnabled=false;
            core.Settings.IsGeneralAutofillEnabled=false;
            core.Settings.IsPasswordAutosaveEnabled=false;
            core.Settings.AreDefaultScriptDialogsEnabled=false;
            core.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.BasicAuthenticationRequested+=(s,e)=>e.Cancel=true;
            core.ClientCertificateRequested+=(s,e)=>e.Cancel=true;
            core.DownloadStarting+=(s,e)=>e.Cancel=true;
            core.LaunchingExternalUriScheme+=(s,e)=>e.Cancel=true;
            core.ServerCertificateErrorDetected+=(s,e)=>e.Action=CoreWebView2ServerCertificateErrorAction.Cancel;
            return core;
        }
        void OpenWebLink(string address,bool user)
        {
            Uri target;
            if(!user || !HttpAddress(address,out target))return;
            Root.Dispatcher.BeginInvoke(new Action(()=>{if(!closed)OpenWeb(target);}));
        }
        // 普通链接按完整地址比较。运行入口只核对同一服务，保留用户已经打开的页面和路由。
        bool SelectOpenWeb(Uri target,bool service=false)
        {
            var path=target.AbsoluteUri;
            Func<SideTab,bool> matches=t=>t!=null && t.Kind==PageType.Web && t.Path!=null &&
                (service?ExternalRunBrowser.SameRunAddress(target,t.Path):t.Path==path);
            var tab=matches(selectedTab)?selectedTab:sideTabs.FirstOrDefault(matches);
            if(tab!=null)
            {
                if(fileOpen && selectedTab!=null && selectedTab.Kind==PageType.Start)RemoveHeader(selectedTab);
                if(!fileOpen || selectedTab!=tab)SelectPage(tab);
                return true;
            }
            var linked=linkedTabs.FirstOrDefault(t=>matches(t.Page) && (!service || t.Owner.IssueWorkspace==IssueWorkspace) &&
                !t.Owner.closed && t.Owner.sideTabs.Contains(t.Page));
            if(linked==null)return false;
            linked.Open();return true;
        }
        ContentPresenter WebMark(SideTab source=null)
        {
            var mark=new ContentPresenter{Width=14,Height=14,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center,
                ContentTemplate=(DataTemplate)Root.FindResource("SiteIcon")};
            if(source!=null)mark.SetBinding(ContentPresenter.ContentProperty,new System.Windows.Data.Binding("Content"){Source=source.SiteIcon});
            return mark;
        }
        // 只读取浏览器已经下载的图标。关闭、换页或图标更新后丢弃旧请求。
        async void ReadSiteIcon(SideTab tab,CoreWebView2 core)
        {
            int request=++tab.IconRequest;
            try
            {
                if(String.IsNullOrEmpty(core.FaviconUri)){tab.SiteIcon.Content=null;return;}
                using(var stream=await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png))
                using(var bytes=new MemoryStream())
                {
                    if(stream==null || closed || !sideTabs.Contains(tab) || request!=tab.IconRequest)return;
                    // WebView2 的图标流不保证可随机定位，先复制到可供 WPF 解码的流。
                    stream.CopyTo(bytes);
                    if(bytes.Length==0)return;
                    bytes.Position=0;
                    var icon=new BitmapImage();
                    icon.BeginInit();icon.CacheOption=BitmapCacheOption.OnLoad;
                    icon.DecodePixelWidth=32;icon.StreamSource=bytes;icon.EndInit();icon.Freeze();
                    tab.SiteIcon.Content=icon;
                    var recent=recentPages.FirstOrDefault(p=>p.Address.AbsoluteUri==tab.Path);
                    if(recent!=null)recent.Icon=icon;
                }
            }
            catch(Exception){if(!closed && request==tab.IconRequest)tab.SiteIcon.Content=null;}
        }
        async void OpenWeb(Uri initial,bool service=false)
        {
            if(closed || initial!=null && (!initial.IsAbsoluteUri || !HttpAddress(initial.AbsoluteUri,out initial)))return;
            if(initial!=null && SelectOpenWeb(initial,service))return;
            DockPanel page;
            using(var stream=typeof(ChatView).Assembly.GetManifestResourceStream("Browser.xaml"))
                page=(DockPanel)XamlReader.Load(stream);
            var tab=AddSideTab(PageType.Web,initial==null?"浏览器":initial.Host,initial==null?null:initial.AbsoluteUri);
            var location=(TextBox)page.FindName("WebLocation");
            var notice=(TextBlock)page.FindName("WebNotice");
            var back=(Button)page.FindName("WebBack");
            var forward=(Button)page.FindName("WebForward");
            var refresh=(Button)page.FindName("WebRefresh");
            var external=(Button)page.FindName("WebExternal");
            ActionIcons.ExternalAction(external);
            refresh.Content=ActionIcons.Icon(ActionIcons.Refresh,refresh.Foreground);
            Action<string> warn=message=>{
                notice.Text=message;
                notice.Visibility=message==null?Visibility.Collapsed:Visibility.Visible;
            };
            ((Button)page.FindName("WebDismiss")).Click+=(s,e)=>warn(null);
            var web=tab.Browser=new WebView2CompositionControl();
            ((Border)page.FindName("WebSurface")).Child=web;
            tab.Page=page;
            ShowSideTab(tab);
            location.Text=tab.Path??"";
            CoreWebView2 core=null;
            Action<Uri> go=target=>{
                warn(null);
                location.Text=target.AbsoluteUri;
                if(core==null){initial=target;return;}
                try{core.Navigate(target.AbsoluteUri);if(selectedTab==tab && fileOpen)web.Focus();}
                catch(Exception ex){warn("无法访问该地址。"+ex.Message);}
            };
            location.GotKeyboardFocus+=(s,e)=>location.SelectAll();
            location.KeyDown+=(s,e)=>{
                if(e.Key!=Key.Enter)return;
                e.Handled=true;
                Uri target;
                if(WebAddress(location.Text.Trim(),out target))
                {
                    if(ReleaseDownload(target))OpenUserWebLink(target);
                    else go(target);
                }
                else warn("请输入域名、完整网址或 localhost 地址。");
            };
            page.PreviewKeyDown+=(s,e)=>{
                var key=e.Key==Key.System?e.SystemKey:e.Key;
                if(key==Key.L && Keyboard.Modifiers==ModifierKeys.Control){location.Focus();location.SelectAll();}
                else if(key==Key.F5 && refresh.IsEnabled)core.Reload();
                else if(key==Key.Left && Keyboard.Modifiers==ModifierKeys.Alt && back.IsEnabled)core.GoBack();
                else if(key==Key.Right && Keyboard.Modifiers==ModifierKeys.Alt && forward.IsEnabled)core.GoForward();
                else return;
                e.Handled=true;
            };
            try
            {
                await Dispatcher.Yield(DispatcherPriority.Loaded);
                if(closed || !sideTabs.Contains(tab))return;
                if(initial==null && selectedTab==tab && fileOpen)location.Focus();
                var environment=await TerminalSurface.BrowserEnvironment();
                if(closed || !sideTabs.Contains(tab))return;
                core=await PrepareBrowser(web,environment,false);
                if(closed || !sideTabs.Contains(tab))return;
                Action history=()=>{back.IsEnabled=core.CanGoBack;forward.IsEnabled=core.CanGoForward;};
                core.NavigationStarting+=(s,e)=>{
                    Uri url;
                    e.Cancel=!HttpAddress(e.Uri,out url);
                    warn(e.Cancel?"已阻止非 HTTP 网页或包含登录信息的地址。":null);
                };
                core.FrameNavigationStarting+=(s,e)=>{
                    Uri url;
                    e.Cancel=e.Uri!="about:blank" && e.Uri!="about:srcdoc" && !HttpAddress(e.Uri,out url);
                };
                core.NewWindowRequested+=(s,e)=>{e.Handled=true;OpenWebLink(e.Uri,e.IsUserInitiated);};
                try{core.FaviconChanged+=(s,e)=>{if(!closed && sideTabs.Contains(tab))ReadSiteIcon(tab,core);};}
                catch(NotImplementedException){} // 旧运行时仍可使用默认地球图标。
                core.SourceChanged+=(s,e)=>{
                    Uri url;
                    if(closed || !sideTabs.Contains(tab) || !HttpAddress(core.Source,out url))return;
                    if(e.IsNewDocument){tab.IconRequest++;tab.SiteIcon.Content=null;}
                    location.Text=tab.Path=url.AbsoluteUri;
                    tab.Header.ToolTip=tab.Path;
                    refresh.IsEnabled=external.IsEnabled=true;
                };
                core.HistoryChanged+=(s,e)=>{if(!closed && sideTabs.Contains(tab))history();};
                core.NavigationCompleted+=(s,e)=>{
                    if(closed || !sideTabs.Contains(tab))return;
                    history();
                    if(e.IsSuccess)
                    {
                        RememberPage(core.Source,core.DocumentTitle,tab.SiteIcon.Content as BitmapImage);
                        if(tab.SiteIcon.Content==null)ReadSiteIcon(tab,core);
                    }
                    Uri failed;
                    if(!e.IsSuccess && HttpAddress(core.Source,out failed) && ReleaseDownload(failed))
                        warn("请点右上角“在系统浏览器中打开”，使用有仓库访问权限的 GitHub 账号下载。");
                    else if(!e.IsSuccess && e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)
                        warn("页面加载失败，请检查地址或网络后刷新。");
                };
                core.DocumentTitleChanged+=(s,e)=>{
                    if(!closed && sideTabs.Contains(tab) && !String.IsNullOrWhiteSpace(core.DocumentTitle))
                    {tab.Rename(core.DocumentTitle);SizeTabs();}
                };
                back.Click+=(s,e)=>{if(core.CanGoBack)core.GoBack();};
                forward.Click+=(s,e)=>{if(core.CanGoForward)core.GoForward();};
                refresh.Click+=(s,e)=>core.Reload();
                external.Click+=(s,e)=>{
                    Uri safe;
                    if(!HttpAddress(core.Source,out safe))return;
                    try{Process.Start(new ProcessStartInfo(safe.AbsoluteUri){UseShellExecute=true});}
                    catch(Exception ex){warn("无法打开系统浏览器。"+ex.Message);}
                };
                if(initial!=null)go(initial);
            }
            catch(Exception ex)
            {
                if(!closed && sideTabs.Contains(tab))warn("无法启动内嵌浏览器。"+ex.Message);
            }
        }
    }
}
