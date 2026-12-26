using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace TaskCenter
{
    sealed class WindowsShare
    {
        [ComImport,Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShareWindow
        {
            [return:MarshalAs(UnmanagedType.IInspectable)]
            object GetForWindow(IntPtr window,ref Guid id);
            void ShowShareUIForWindow(IntPtr window);
        }
        DataTransferManager manager;
        StorageFile file;
        Window owner;
        internal static DataTransferManager Manager(IntPtr handle)
        {
            var id=new Guid("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C");
            var interop=(IShareWindow)WindowsRuntimeMarshal.GetActivationFactory(typeof(DataTransferManager));
            return (DataTransferManager)interop.GetForWindow(handle,ref id);
        }
        internal static void Attach(DataPackage data,StorageFile item)
        {
            data.Properties.Title="任务中心配置";
            data.SetStorageItems(new IStorageItem[]{item},true);
        }
        void Reset(object sender=null,EventArgs args=null)
        {
            if(manager!=null)manager.DataRequested-=Requested;
            if(owner!=null)owner.Closed-=Reset;
            manager=null;file=null;owner=null;
        }
        void Requested(DataTransferManager sender,DataRequestedEventArgs e)
        {
            try{Attach(e.Request.Data,file);}
            catch(Exception ex){e.Request.FailWithDisplayText("分享配置失败。"+ex.Message);}
            finally{Reset();}
        }
        internal static Task<StorageFile> ReadFile(string path)
        {
            var loaded=new TaskCompletionSource<StorageFile>(TaskCreationOptions.RunContinuationsAsynchronously);
            var file=StorageFile.GetFileFromPathAsync(path);
            file.Completed=(result,status)=>{
                try{loaded.TrySetResult(result.GetResults());}catch(Exception ex){loaded.TrySetException(ex);}
            };
            return loaded.Task;
        }
        internal async Task Show(Window window,string path)
        {
            var item=await ReadFile(path);
            if(!window.IsVisible)return;
            var handle=new WindowInteropHelper(window).Handle;
            Reset();
            try
            {
                manager=Manager(handle);
                file=item;owner=window;
                owner.Closed+=Reset;
                manager.DataRequested+=Requested;
                ((IShareWindow)WindowsRuntimeMarshal.GetActivationFactory(typeof(DataTransferManager))).ShowShareUIForWindow(handle);
            }
            catch{Reset();throw;}
        }
    }
}
