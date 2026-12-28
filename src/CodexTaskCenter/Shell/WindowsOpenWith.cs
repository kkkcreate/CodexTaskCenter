using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TaskCenter
{
    static class WindowsOpenWith
    {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct OpenAsInfo
        {
            public string File,Protocol;
            public uint Flags;
        }
        [DllImport("shell32.dll",ExactSpelling=true)]
        static extern int SHOpenWithDialog(IntPtr owner,ref OpenAsInfo info);

        internal static bool Show(Window owner,string target,string protocol,uint flags)
        {
            var info=new OpenAsInfo{File=target,Protocol=protocol,Flags=flags};
            int result=SHOpenWithDialog(new WindowInteropHelper(owner).Handle,ref info);
            return result>=0 || result==unchecked((int)0x800704C7);
        }
        internal static void OpenFolder(Window owner,string folder)
        {
            // 系统选择仅对这次打开生效，不改变文件关联或快捷按钮的编辑器。
            const uint execute=4,hideRegistration=0x20;
            if(!Show(owner,folder,null,execute|hideRegistration))
                throw new IOException("无法打开 Windows 应用选择框，请从常用编辑器中选择。");
        }
    }
}
