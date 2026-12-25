using System;
using System.Linq;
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
            bool fit=true;
            double zoom=1;
            internal PictureViewport(FrameworkElement root,Window owner)
            {
                this.root=root;
                tab=root!=owner;
                scroll=Get<ScrollViewer>(root,"ImageScroll");
                image=Get<Image>(root,"ImagePreview");
                Get<Button>(root,"ZoomMenu").Click+=(s,e)=>ZoomOptions();
                scroll.Loaded+=(s,e)=>{owner.DpiChanged+=ScreenChanged;Refresh();};
                scroll.Unloaded+=(s,e)=>owner.DpiChanged-=ScreenChanged;
                scroll.SizeChanged+=(s,e)=>Refresh();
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
                var bitmap=image.Source as BitmapSource;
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
                Get<TextBlock>(root,"ZoomValue").Text=fit && !tab?"适应窗口":Math.Round(zoom*100)+"%";
                if(fit)scroll.ScrollToHome();
            }
        }
    }
}
