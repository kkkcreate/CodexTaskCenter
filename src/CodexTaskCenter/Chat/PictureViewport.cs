using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TaskCenter
{
    static partial class ChatImages
    {
        // 浮层和每个图片标签独立保存视口，统一按目标屏幕的物理像素计算缩放。
        sealed class PictureViewport
        {
            readonly FrameworkElement root;
            readonly ScrollViewer scroll;
            readonly Image image;
            readonly bool tab;
            BitmapSource original;
            internal BitmapSource Original{get{return original;}}
            internal void SetOriginal(BitmapSource value)
            {
                revision++;
                image.Source=original=value;
            }
            int revision;
            bool fit=true;
            double zoom=1;
            internal PictureViewport(FrameworkElement root,Window owner)
            {
                this.root=root;
                tab=root!=owner;
                scroll=Get<ScrollViewer>(root,"ImageScroll");
                image=Get<Image>(root,"ImagePreview");
                if(tab)original=(BitmapSource)image.Source;
                Get<Button>(root,"ZoomMenu").Click+=(s,e)=>ZoomOptions();
                scroll.Loaded+=(s,e)=>{owner.DpiChanged+=ScreenChanged;Refresh();};
                scroll.Unloaded+=(s,e)=>{owner.DpiChanged-=ScreenChanged;revision++;};
                scroll.SizeChanged+=(s,e)=>Refresh();
                scroll.IsVisibleChanged+=(s,e)=>{if((bool)e.NewValue)Refresh();};
                scroll.PreviewMouseWheel+=(s,e)=>{
                    if(e.Delta==0 || image.Source==null)return;
                    double next=e.Delta>0?scales.FirstOrDefault(v=>v>zoom+.001):scales.LastOrDefault(v=>v<zoom-.001);
                    if(next>0)Scale(next);
                    e.Handled=true;
                };
                Point start=new Point(),offset=new Point();
                image.MouseLeftButtonDown+=(s,e)=>{
                    if(e.ClickCount==2){Scale(fit || zoom!=1?1:0);return;}
                    start=e.GetPosition(scroll);offset=new Point(scroll.HorizontalOffset,scroll.VerticalOffset);
                    image.CaptureMouse();
                };
                image.MouseMove+=(s,e)=>{
                    if(!image.IsMouseCaptured)return;
                    var delta=e.GetPosition(scroll)-start;
                    scroll.ScrollToHorizontalOffset(offset.X-delta.X);scroll.ScrollToVerticalOffset(offset.Y-delta.Y);
                };
                image.MouseLeftButtonUp+=(s,e)=>image.ReleaseMouseCapture();
            }
            void ScreenChanged(object sender,DpiChangedEventArgs args)
            {
                root.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(Refresh));
            }
            void Refresh()
            {
                if(!scroll.IsVisible)return;
                Get<Button>(root,"PictureInfo").Visibility=scroll.ActualWidth<(tab?190:390)?Visibility.Collapsed:Visibility.Visible;
                Scale(fit?0:zoom);
            }
            void ZoomOptions()
            {
                var menu=Menu(root,"ZoomMenu");
                foreach(var value in scales)Choice(menu,(value*100)+"%",()=>Scale(value),!fit && value==zoom);
                menu.Items.Add(new Separator());
                Choice(menu,"缩放至适合窗口",()=>Scale(0),fit);
                DropMenu.Toggle(menu);
            }
            internal void Scale(double scale)
            {
                var bitmap=original;
                if(bitmap==null)return;
                var dpi=VisualTreeHelper.GetDpi(image);
                fit=scale==0;
                zoom=fit?FitRatio(bitmap,scroll.ActualWidth,scroll.ActualHeight,dpi.DpiScaleX,dpi.DpiScaleY):scale;
                image.Width=Math.Max(1,Math.Round(bitmap.PixelWidth*zoom))/dpi.DpiScaleX;
                image.Height=Math.Max(1,Math.Round(bitmap.PixelHeight*zoom))/dpi.DpiScaleY;
                double radius=Math.Min(15,Math.Min(image.Width,image.Height)/6);
                image.Clip=new RectangleGeometry(new Rect(0,0,image.Width,image.Height),radius,radius);
                RenderOptions.SetBitmapScalingMode(image,zoom==1
                    ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
                RenderDisplay((int)Math.Round(image.Width*dpi.DpiScaleX),(int)Math.Round(image.Height*dpi.DpiScaleY));
                Get<TextBlock>(root,"ZoomValue").Text=fit && !tab?"适应窗口":Math.Round(zoom*100)+"%";
                if(fit)scroll.ScrollToHome();
            }

            async void RenderDisplay(int width,int height)
            {
                int id=++revision;
                if(zoom>=1 || !original.IsFrozen || !scroll.IsVisible || (long)width*height>16000000)
                {
                    image.Source=original;
                    return;
                }
                var current=(BitmapSource)image.Source;
                if(current.PixelWidth!=width || current.PixelHeight!=height)
                {
                    // 拖动分隔栏时即时跟随，停下后再从原图生成与屏幕像素完全对应的显示副本。
                    image.Source=original;
                    await Task.Delay(80);
                    if(id!=revision || !scroll.IsVisible)return;
                    BitmapSource scaled;
                    var source=original;
                    try{scaled=await Task.Run(()=>Downsample(source,width,height));}
                    catch(Exception){return;}
                    if(id!=revision || !scroll.IsVisible)return;
                    image.Source=scaled;
                }
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.NearestNeighbor);
            }
        }
        // 在目标像素网格上轻微增强不透明区域的笔画边缘，透明边缘、剪贴板和下载原件保持原样。
        static BitmapSource Downsample(BitmapSource source,int width,int height)
        {
            var resized=new TransformedBitmap(source,new ScaleTransform((double)width/source.PixelWidth,(double)height/source.PixelHeight));
            if(resized.PixelWidth!=width || resized.PixelHeight!=height)return resized.GetAsFrozen() as BitmapSource;
            var pixels=new FormatConvertedBitmap(resized,PixelFormats.Pbgra32,null,0);
            int stride=width*4;
            var input=new byte[stride*height];
            pixels.CopyPixels(input,stride,0);
            var output=(byte[])input.Clone();
            for(int y=1;y<height-1;y++)
            for(int i=y*stride+4;i<(y+1)*stride-4;i+=4)
            {
                if(input[i+3]!=255 || input[i-1]!=255 || input[i+7]!=255 || input[i+3-stride]!=255 || input[i+3+stride]!=255)continue;
                for(int c=i;c<i+3;c++)
                {
                    int delta=(4*input[c]-input[c-4]-input[c+4]-input[c-stride]-input[c+stride])/8;
                    output[c]=(byte)Math.Max(0,Math.Min(255,input[c]+Math.Max(-20,Math.Min(20,delta))));
                }
            }
            var result=BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,output,stride);
            result.Freeze();
            return result;
        }
    }
}
