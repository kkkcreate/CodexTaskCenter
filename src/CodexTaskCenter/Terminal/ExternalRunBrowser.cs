using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.Win32;

namespace TaskCenter
{
    // 只核对默认浏览器窗口的地址栏，不遍历网页、读取历史或改变浏览器的调试设置。
    static class ExternalRunBrowser
    {
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr handle);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr handle,int command);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr handle);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle,out int process);
        [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr parent);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window,uint command);

        static string Browser(Uri url)
        {
            using(var choice=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\"+url.Scheme+@"\UserChoice"))
            {
                var id=choice==null?"":Convert.ToString(choice.GetValue("ProgId"));
                foreach(var pair in new[]{"MSEdgeHTM:msedge","ChromeHTML:chrome","FirefoxURL:firefox","BraveHTML:brave","VivaldiHTM:vivaldi"})
                {
                    var mapping=pair.Split(':');
                    if(id.StartsWith(mapping[0],StringComparison.OrdinalIgnoreCase))return mapping[1];
                }
            }
            return "";
        }
        internal static bool SameRunAddress(Uri requested,string displayed)
        {
            Uri actual;
            if(requested==null || !requested.IsAbsoluteUri || (requested.Scheme!="http" && requested.Scheme!="https") ||
                requested.UserInfo!="" || String.IsNullOrWhiteSpace(displayed))return false;
            displayed=displayed.Trim();
            if(!displayed.Contains("://"))displayed=requested.Scheme+"://"+displayed;
            if(!Uri.TryCreate(displayed,UriKind.Absolute,out actual) || actual.UserInfo!="" ||
                actual.Scheme!=requested.Scheme || actual.Port!=requested.Port ||
                !String.Equals(actual.IdnHost,requested.IdnHost,StringComparison.OrdinalIgnoreCase))return false;
            string root=requested.AbsolutePath;
            return root=="/" || actual.AbsolutePath==root || actual.AbsolutePath.StartsWith(root.TrimEnd('/')+"/",StringComparison.Ordinal);
        }
        static bool Matches(IntPtr handle,Uri url,Stopwatch timer)
        {
            // 浏览器可能隐藏协议，且应用启动后已跳转到具体页面。地址栏正在编辑时不据此判断。
            var root=AutomationElement.FromHandle(handle);
            var address=new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit),
                new PropertyCondition(AutomationElement.IsPasswordProperty,false));
            var walker=TreeWalker.ControlViewWalker;
            return CheckToolbar(root,walker,address,url,0,timer);
        }
        static bool CheckToolbar(AutomationElement node,TreeWalker walker,Condition address,Uri url,int depth,Stopwatch timer)
        {
            if(timer.ElapsedMilliseconds>=1150)return false;
            var type=node.Current.ControlType;
            if(type==ControlType.Document || type==ControlType.Tab || type==ControlType.TabItem || depth>10)return false;
            if(type==ControlType.ToolBar)
            {
                foreach(AutomationElement box in node.FindAll(TreeScope.Descendants,address))
                {
                    if(timer.ElapsedMilliseconds>=1150)return false;
                    var current=box.Current;
                    string label=current.Name??"";
                    if(current.IsOffscreen || current.HasKeyboardFocus ||
                        !(current.AutomationId=="urlbar-input" || label.Contains("地址栏") || label.Contains("地址和搜索") ||
                          label.IndexOf("address",StringComparison.OrdinalIgnoreCase)>=0))continue;
                    object value;
                    if(box.TryGetCurrentPattern(ValuePattern.Pattern,out value) && SameRunAddress(url,((ValuePattern)value).Current.Value))return true;
                }
                return false;
            }
            for(var child=walker.GetFirstChild(node);child!=null && timer.ElapsedMilliseconds<1150;child=walker.GetNextSibling(child))
                if(CheckToolbar(child,walker,address,url,depth+1,timer))return true;
            return false;
        }
        static Tuple<IntPtr,int> Locate(Uri target)
        {
            var timer=Stopwatch.StartNew();
            var browser=Browser(target);
            if(browser=="")return null;
            for(var handle=GetTopWindow(IntPtr.Zero);handle!=IntPtr.Zero && timer.ElapsedMilliseconds<1150;handle=GetWindow(handle,2))
            {
                int pid;
                if(!IsWindowVisible(handle) || GetWindowThreadProcessId(handle,out pid)==0)continue;
                try
                {
                    using(var process=Process.GetProcessById(pid))
                        if(!String.Equals(process.ProcessName,browser,StringComparison.OrdinalIgnoreCase))continue;
                    if(Matches(handle,target,timer))return Tuple.Create(handle,pid);
                }
                catch(Exception){}
            }
            return null;
        }
        internal static async Task<bool> TryActivateAsync(string url)
        {
            Uri target;
            if(!Uri.TryCreate(url,UriKind.Absolute,out target) || (target.Scheme!="http" && target.Scheme!="https") || target.UserInfo!="")return false;
            try
            {
                // 超时后只使用内置浏览器，迟到的探测结果不能再抢走焦点。
                var query=Task.Run(()=>Locate(target));
                if(await Task.WhenAny(query,Task.Delay(1300))!=query)return false;
                var match=await query;
                int pid;
                if(match==null || GetWindowThreadProcessId(match.Item1,out pid)==0 || pid!=match.Item2)return false;
                if(IsIconic(match.Item1))ShowWindowAsync(match.Item1,9);
                return SetForegroundWindow(match.Item1);
            }
            catch(Exception){return false;}
        }
    }
}
