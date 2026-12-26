using System;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;

namespace TaskCenter
{
    // 归属与占用是两个概念。只查询原会话对应的文件句柄，从不删除锁文件或结束其他程序。
    static class ThreadWriter
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Owner { public int Id; public System.Runtime.InteropServices.ComTypes.FILETIME Started; }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Info
        {
            public Owner Process;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Application;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string Service;
            public uint Type,Status,Session;
            public int Restartable;
        }
        const string Manager="rstrtmgr.dll";
        [DllImport(Manager,CharSet=CharSet.Unicode)] static extern int RmStartSession(out uint session,int options,string key);
        [DllImport(Manager,CharSet=CharSet.Unicode)] static extern int RmRegisterResources(uint session,int count,string[] files,int apps,IntPtr appList,int services,IntPtr serviceList);
        [DllImport(Manager)] static extern int RmGetList(uint session,out uint needed,ref uint count,[In,Out] Info[] items,out uint reasons);
        [DllImport(Manager)] static extern int RmEndSession(uint session);

        internal static string FileName(string thread)
        {
            Guid id;
            return Guid.TryParse(thread,out id)?Path.Combine(TurnSettings.Home,"thread-writer-locks",id.ToString("D")+".lock"):null;
        }
        internal static bool Conflict(string message)
        {
            return message!=null && message.IndexOf("already has an active writer",StringComparison.OrdinalIgnoreCase)>=0;
        }
        // 文件存在不能证明占用。只在能够确认客户端时提前拦截，共享服务及未知情况由正常恢复请求判断。
        internal static string Client(string thread)
        {
            string file=FileName(thread);
            if(!File.Exists(file))return null;
            try
            {
                uint session;
                if(RmStartSession(out session,0,Guid.NewGuid().ToString("N"))!=0)return null;
                try
                {
                    if(RmRegisterResources(session,1,new[]{file},0,IntPtr.Zero,0,IntPtr.Zero)!=0)return null;
                    uint count=8,needed,reasons;
                    var items=new Info[count];
                    if(RmGetList(session,out needed,ref count,items,out reasons)!=0)return null;
                    for(int i=0;i<count;i++)
                    {
                        int pid=items[i].Process.Id;
                        using(var owner=Process.GetProcessById(pid))
                        {
                            if(!owner.ProcessName.Equals("codex",StringComparison.OrdinalIgnoreCase))continue;
                            using(var info=new ManagementObject("Win32_Process.Handle='"+pid+"'"))
                            using(var parent=Process.GetProcessById(Convert.ToInt32(info["ParentProcessId"])))
                            {
                                if(parent.StartTime>owner.StartTime)continue;
                                switch(parent.ProcessName.ToLowerInvariant())
                                {
                                    case "chatgpt":return "ChatGPT";
                                    case "code":case "code - insiders":return "VS Code";
                                }
                            }
                        }
                    }
                }
                finally{RmEndSession(session);}
            }
            catch(Exception){ /* 进程可能已经退出，不阻塞正常续聊。 */ }
            return null;
        }
    }
}
