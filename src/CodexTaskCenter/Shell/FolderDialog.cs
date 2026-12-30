using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Icon=System.Drawing.Icon;

namespace TaskCenter
{
    // 统一使用资源管理器的文件夹模式，保留系统地址栏、搜索和新建文件夹。
    internal static class FolderDialog
    {
        [ComImport,Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialog {}
        [ComImport,Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count,IntPtr filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IFileDialogEvents sink,out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint flags);
            void GetOptions(out uint flags);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)]string name);
            void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)]string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)]string label);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)]string label);
            void GetResult(out IShellItem result);
        }
        [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr context,ref Guid handler,ref Guid iid,out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint type,[MarshalAs(UnmanagedType.LPWStr)]out string path);
        }
        [ComImport,Guid("00000114-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IOleWindow
        {
            [PreserveSig] int GetWindow(out IntPtr hwnd);
            void ContextSensitiveHelp(bool enter);
        }
        [ComVisible(true),Guid("973510DB-7D7F-452B-8975-74A85828D354"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialogEvents
        {
            void OnFileOk(IFileDialog dialog);
            void OnFolderChanging(IFileDialog dialog,IntPtr folder);
            void OnFolderChange(IFileDialog dialog);
            void OnSelectionChange(IFileDialog dialog);
            void OnShareViolation(IFileDialog dialog,IntPtr item,out int result);
            void OnTypeChange(IFileDialog dialog);
            void OnOverwrite(IFileDialog dialog,IntPtr item,out int result);
        }
        [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
        sealed class IconEvents : IFileDialogEvents
        {
            internal Icon Icon;
            public void OnFolderChange(IFileDialog dialog)
            {
                var window=dialog as IOleWindow;
                IntPtr handle;
                if(Icon==null || window==null || window.GetWindow(out handle)!=0 || handle==IntPtr.Zero)return;
                SendMessage(handle,0x0080,IntPtr.Zero,Icon.Handle);
                SendMessage(handle,0x0080,new IntPtr(1),Icon.Handle);
            }
            public void OnFileOk(IFileDialog dialog){}
            public void OnFolderChanging(IFileDialog dialog,IntPtr folder){}
            public void OnSelectionChange(IFileDialog dialog){}
            public void OnShareViolation(IFileDialog dialog,IntPtr item,out int result){result=0;}
            public void OnTypeChange(IFileDialog dialog){}
            public void OnOverwrite(IFileDialog dialog,IntPtr item,out int result){result=0;}
        }

        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IShellItem result);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hwnd,uint message,IntPtr param,IntPtr data);

        internal static string Pick(FrameworkElement source,string title,string initial)
        {
            var owner=Window.GetWindow(source);
            try{return Select(owner==null?IntPtr.Zero:new WindowInteropHelper(owner).Handle,title,initial);}
            catch(COMException)
            {
                MessageBox.Show(owner,"无法打开文件夹选择窗口，请重试。","Codex 任务中心",MessageBoxButton.OK,MessageBoxImage.Warning);
                return null;
            }
        }
        internal static string Select(IntPtr owner,string title,string initial)
        {
            var dialog=(IFileDialog)new FileOpenDialog();
            IShellItem start=null,result=null;
            try
            {
                uint flags;
                dialog.GetOptions(out flags);
                const uint pickFolders=0x20,forceFileSystem=0x40,pathMustExist=0x800;
                dialog.SetOptions(flags|pickFolders|forceFileSystem|pathMustExist);
                dialog.SetTitle(title+" · Codex 任务中心");
                var iid=typeof(IShellItem).GUID;
                if(Directory.Exists(initial) && SHCreateItemFromParsingName(initial,IntPtr.Zero,ref iid,out start)==0)
                    dialog.SetFolder(start);
                var assembly=typeof(FolderDialog).Assembly;
                using(var stream=assembly.GetManifestResourceStream("TaskCenterBlue.ico"))
                using(var icon=stream==null?Icon.ExtractAssociatedIcon(assembly.Location):
                    new Icon(stream,System.Windows.Forms.SystemInformation.SmallIconSize))
                {
                    uint cookie;
                    dialog.Advise(new IconEvents{Icon=icon},out cookie);
                    try
                    {
                        int hr=dialog.Show(owner);
                        if(hr==unchecked((int)0x800704C7))return null;
                        Marshal.ThrowExceptionForHR(hr);
                        dialog.GetResult(out result);
                        string path;
                        result.GetDisplayName(0x80058000,out path);
                        return Directory.Exists(path)?Path.GetFullPath(path):null;
                    }
                    finally{dialog.Unadvise(cookie);}
                }
            }
            finally
            {
                if(result!=null)Marshal.ReleaseComObject(result);
                if(start!=null)Marshal.ReleaseComObject(start);
                Marshal.ReleaseComObject(dialog);
            }
        }
    }
}
