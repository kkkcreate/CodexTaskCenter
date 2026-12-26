using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace TaskCenter
{
    // 仅托管随程序打包的 xterm 页面。终端内容只能作为数据传入，禁止外部页面、下载和弹窗。
    sealed class TerminalSurface : IDisposable
    {
        static Task<CoreWebView2Environment> environment;
        static bool loaderSet;
        static readonly JavaScriptSerializer json=new JavaScriptSerializer();
        public readonly WebView2CompositionControl Control=new WebView2CompositionControl();
        public Action<string> Message;
        public Action<string> Failed;
        bool disposed;
        public bool Ready {get;private set;}

        static Stream Resource(string name)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream("Terminal."+name);
        }
        static string Read(string name)
        {
            using(var text=new StreamReader(Resource(name),Encoding.UTF8))return text.ReadToEnd();
        }
        static string Page()
        {
            return Read("page").Replace("/* WINDOWS_BUILD */0",Environment.OSVersion.Version.Build.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("/* XTERM_STYLE */",Read("xterm.css"))
                .Replace("/* XTERM_LIB */",Read("xterm.js")).Replace("/* FIT_LIB */",Read("addon-fit.js"));
        }
        static async Task<CoreWebView2Environment> EnvironmentForTerminal()
        {
#if TEST
            var folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"terminal-test");
#else
            var folder=Path.Combine(Store.SettingsDir,"Terminal");
#endif
            if(!loaderSet)
            {
                var lib=Path.Combine(folder,"1.0.3537.50");
                Directory.CreateDirectory(lib);
                var dll=Path.Combine(lib,"WebView2Loader.dll");
                using(var data=Resource("WebView2Loader.dll"))
                using(var stream=new MemoryStream())
                {
                    data.CopyTo(stream);
                    var bytes=stream.ToArray();
                    if(!File.Exists(dll) || !File.ReadAllBytes(dll).SequenceEqual(bytes))
                    {
                        var temp=dll+"."+Guid.NewGuid().ToString("N")+".tmp";
                        File.WriteAllBytes(temp,bytes);
                        if(File.Exists(dll))File.Replace(temp,dll,null);else File.Move(temp,dll);
                    }
                }
                CoreWebView2Environment.SetLoaderDllFolderPath(lib);
                loaderSet=true;
            }
            return await CoreWebView2Environment.CreateAsync(null,Path.Combine(folder,"WebView"));
        }
        // 独立的网页数据目录，外部页面不复用本地终端的消息通道。
        internal static async Task<CoreWebView2Environment> BrowserEnvironment()
        {
            if(environment==null || environment.IsFaulted || environment.IsCanceled)environment=EnvironmentForTerminal();
            await environment;
#if TEST
            var folder=AppDomain.CurrentDomain.BaseDirectory;
#else
            var folder=Store.SettingsDir;
#endif
            return await CoreWebView2Environment.CreateAsync(null,Path.Combine(folder,"Browser"));
        }
        public async Task Start()
        {
            var page=Task.Run((Func<string>)Page);
            if(environment==null || environment.IsFaulted || environment.IsCanceled)environment=EnvironmentForTerminal();
            var env=await environment;
            if(disposed)return;
            await Control.EnsureCoreWebView2Async(env);
            if(disposed)return;
            var core=Control.CoreWebView2;
            var settings=core.Settings;
            settings.AreHostObjectsAllowed=false;
            settings.AreDefaultScriptDialogsEnabled=false;
            settings.AreDevToolsEnabled=false;
            settings.AreBrowserAcceleratorKeysEnabled=false;
            settings.IsZoomControlEnabled=false;
            settings.IsStatusBarEnabled=false;
            settings.AreDefaultContextMenusEnabled=false;
            core.NewWindowRequested+=(s,e)=>e.Handled=true;
            core.DownloadStarting+=(s,e)=>e.Cancel=true;
            core.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.FrameNavigationStarting+=(s,e)=>e.Cancel=true;
            bool loading=false;
            core.NavigationStarting+=(s,e)=>{
                e.Cancel=!loading || !(e.Uri=="about:blank" || e.Uri.StartsWith("data:text/html;charset=utf-8;base64,",StringComparison.Ordinal));
                loading=false;
            };
            core.NavigationCompleted+=(s,e)=>{if(!disposed && !Ready && !e.IsSuccess)Failed("无法加载本地终端页面。"+e.WebErrorStatus);};
            core.ProcessFailed+=(s,e)=>{
                if(!disposed && (e.ProcessFailedKind==CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                    e.ProcessFailedKind==CoreWebView2ProcessFailedKind.RenderProcessExited))Failed("终端界面进程已退出，请重新打开。");
            };
            core.WebMessageReceived+=(s,e)=>{
                if(disposed || e.Source!="about:blank")return;
                string data=e.TryGetWebMessageAsString();
                if(!Ready && data=="0:ready:")Ready=true;
                if(Ready)Message(data);
            };
            var html=await page;
            if(!disposed){loading=true;core.NavigateToString(html);}
        }
        public void Post(int id,string kind,string value=null)
        {
            if(disposed || !Ready)return;
            try{Control.CoreWebView2.PostWebMessageAsJson(json.Serialize(new{id,kind,value}));}
            catch(Exception ex){Failed(ex.Message);}
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;Control.Dispose();
        }
    }
}
