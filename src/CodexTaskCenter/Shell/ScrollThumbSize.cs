using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Markup;

namespace TaskCenter
{
    // 仅调整轨道计算滑块比例时使用的视口。滚动容器的真实范围、翻页距离和位置保持不变。
    sealed class ScrollThumbSize : IMultiValueConverter
    {
        static readonly ScrollThumbSize instance=new ScrollThumbSize();
        static ScrollThumbSize()
        {
            EventManager.RegisterClassHandler(typeof(Track),FrameworkElement.SizeChangedEvent,new SizeChangedEventHandler(Attach));
        }
        [ThreadStatic] static Style style;
        internal static void UseOn(FrameworkElement root)
        {
            // 主窗口、独立对话和弹出层使用同一套滑块。实际拖动区比可见滑块宽。
            if(style==null)
            {
                using(var stream=typeof(ScrollThumbSize).Assembly.GetManifestResourceStream("ScrollBar.xaml"))
                    style=(Style)XamlReader.Load(stream);
                if(Application.Current!=null)Application.Current.Resources[typeof(ScrollBar)]=style;
            }
            root.Resources[typeof(ScrollBar)]=style;
        }
        static void Attach(object sender,SizeChangedEventArgs e)
        {
            var track=(Track)sender;
            var bar=track.TemplatedParent as ScrollBar;
            if(bar==null)return;
            var current=BindingOperations.GetMultiBinding(track,Track.ViewportSizeProperty);
            if(current!=null && current.Converter==instance)return;
            var size=new MultiBinding{Mode=BindingMode.OneWay,Converter=instance};
            foreach(string key in new[]{"ViewportSize","Minimum","Maximum","Orientation"})
                size.Bindings.Add(new Binding(key){Source=bar,Mode=BindingMode.OneWay});
            foreach(string key in new[]{"ActualWidth","ActualHeight"})
                size.Bindings.Add(new Binding(key){Source=track,Mode=BindingMode.OneWay});
            BindingOperations.SetBinding(track,Track.ViewportSizeProperty,size);
        }
        public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
        {
            foreach(object v in values)if(v==DependencyProperty.UnsetValue || v==null)return Binding.DoNothing;
            double viewport=(double)values[0],span=(double)values[2]-(double)values[1];
            double length=(double)values[(Orientation)values[3]==Orientation.Vertical?5:4];
            if(span<=0 || length<=0 || double.IsNaN(viewport))return viewport;
            double min=Math.Min(42,length*.35);
            return Math.Max(viewport,span*min/(length-min));
        }
        public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
