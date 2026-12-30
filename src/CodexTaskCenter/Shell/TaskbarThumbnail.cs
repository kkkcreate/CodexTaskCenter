using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskCenter
{
    sealed partial class Panel
    {
        const int ForceIconic=7,HasIconicBitmap=10,RequestThumbnail=0x0323;
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetIconicThumbnail(IntPtr window,IntPtr bitmap,int options);
        [DllImport("dwmapi.dll")]
        static extern int DwmInvalidateIconicBitmaps(IntPtr window);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr bitmap);

        // 小方块是实际窗口，默认缩略图会把上面的数字一同截进去。仅在小方块模式提供无角标预览。
        void SetMiniThumbnail()
        {
            var hwnd=new WindowInteropHelper(Window).Handle;
            if(hwnd==IntPtr.Zero)return;
            int enabled=mini?1:0;
            DwmSetWindowAttribute(hwnd,HasIconicBitmap,ref enabled,sizeof(int));
            DwmSetWindowAttribute(hwnd,ForceIconic,ref enabled,sizeof(int));
            DwmInvalidateIconicBitmaps(hwnd);
        }
        IntPtr ThumbnailMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            if(!mini || message!=RequestThumbnail || Window.Icon==null)return IntPtr.Zero;
            int size=Math.Min(64,Math.Min((int)(lParam.ToInt64()>>16)&65535,(int)lParam.ToInt64()&65535));
            if(size<1)return IntPtr.Zero;
            var visual=new DrawingVisual();
            using(var context=visual.RenderOpen())context.DrawImage(Window.Icon,new Rect(0,0,size,size));
            var image=new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);
            image.Render(visual);
            using(var pixels=new System.Drawing.Bitmap(size,size,System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            {
                var data=pixels.LockBits(new System.Drawing.Rectangle(0,0,size,size),System.Drawing.Imaging.ImageLockMode.WriteOnly,pixels.PixelFormat);
                try{image.CopyPixels(Int32Rect.Empty,data.Scan0,size*data.Stride,data.Stride);}
                finally{pixels.UnlockBits(data);}
                var bitmap=pixels.GetHbitmap(System.Drawing.Color.Transparent);
                try{handled=DwmSetIconicThumbnail(hwnd,bitmap,0)==0;}
                finally{DeleteObject(bitmap);}
            }
            return IntPtr.Zero;
        }
    }
}
