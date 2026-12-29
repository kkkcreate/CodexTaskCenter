using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    // 整组通知共用一个位置。只移动最终绘制和命中区域，不改变正文换行、滚动区或详情的测量。
    sealed class NoticeDrag
    {
        readonly FrameworkElement host;
        readonly ScrollViewer viewport;
        readonly TranslateTransform shift=new TranslateTransform();
        readonly Action<bool> pressed;
        Window owner;
        FrameworkElement header;
        Button link;
        object linkTarget;
        Point start,origin;
        double gapX,gapY;
        internal bool Active {get{return header!=null;}}
        internal bool Dragging {get;private set;}

        internal NoticeDrag(FrameworkElement layer,ScrollViewer viewer,Action<bool> onPress)
        {
            host=layer;viewport=viewer;pressed=onPress;
            viewport.RenderTransform=shift;
            host.SizeChanged+=(s,e)=>Fit();
            viewport.SizeChanged+=(s,e)=>Fit();
            viewport.IsVisibleChanged+=(s,e)=>{if(viewport.IsVisible)Fit();else Cancel();};
            viewport.Unloaded+=(s,e)=>Cancel();
            viewport.LostMouseCapture+=(s,e)=>{if(e.OriginalSource==viewport)Cancel();};
            viewport.PreviewMouseMove+=(s,e)=>{
                if(!Active)return;
                e.Handled=true;
                if(e.LeftButton==MouseButtonState.Pressed)Move(e.GetPosition(host));
                else Cancel();
            };
            viewport.PreviewMouseLeftButtonUp+=(s,e)=>{
                if(!Active)return;
                e.Handled=true;
                Finish(e.GetPosition(host));
            };
            viewport.PreviewMouseWheel+=(s,e)=>{if(Active)e.Handled=true;};
        }
        internal void Attach(FrameworkElement area,Button title)
        {
            area.IsVisibleChanged+=(s,e)=>{if(area==header && !area.IsVisible)Cancel();};
            area.PreviewMouseLeftButtonDown+=(s,e)=>{
                if(e.Handled || !Begin(area,title,e.OriginalSource as DependencyObject,e.GetPosition(host)))return;
                if(!Capture()){Cancel();return;}
                e.Handled=true;
            };
        }
        double SpanX {get{return Math.Max(0,host.ActualWidth-viewport.ActualWidth);}}
        double SpanY {get{return Math.Max(0,host.ActualHeight-viewport.ActualHeight);}}
        void Fit()
        {
            // 整组始终向左上方展开。只有超出可用区域的轴需要移动。
            shift.X=-Math.Min(gapX,SpanX);
            shift.Y=-Math.Min(gapY,SpanY);
        }
        internal void PinCorner()
        {
            // 上次放大可能碰到边界。再次缩放以此刻可见的右下角为准，避免跳回旧拖动位置。
            gapX=Math.Min(gapX,SpanX);
            gapY=Math.Min(gapY,SpanY);
        }
        internal bool Begin(FrameworkElement area,Button title,DependencyObject source,Point at)
        {
            if(Active || !area.IsVisible || !viewport.IsVisible)return false;
            Button hit=null;
            while(source!=area)
            {
                if(source==null || source is ScrollViewer || source is TextBoxBase || source is Thumb)return false;
                if(source is ButtonBase)
                {
                    if(source!=title)return false;
                    if(title.IsEnabled && title.IsHitTestVisible)hit=title;
                }
                var content=source as FrameworkContentElement;
                source=content!=null?content.Parent:VisualTreeHelper.GetParent(source);
            }
            start=at;origin=viewport.TranslatePoint(new Point(),host);
            header=area;link=hit;linkTarget=hit==null?null:hit.Tag;
            pressed(true);
            return true;
        }
        internal bool Capture()
        {
            if(!Active || !viewport.CaptureMouse())return false;
            owner=Window.GetWindow(viewport);
            if(owner!=null){owner.Deactivated+=Deactivate;owner.PreviewKeyDown+=Escape;}
            return true;
        }
        void Deactivate(object sender,EventArgs e){Cancel();}
        void Escape(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.Escape){e.Handled=true;Cancel();}
        }
        internal void Move(Point at)
        {
            if(!Active)return;
            var delta=at-start;
            if(!Dragging)
            {
                if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
                Dragging=true;
                viewport.Cursor=Cursors.SizeAll;
            }
            gapX=Math.Max(0,Math.Min(SpanX,SpanX-origin.X-delta.X));
            gapY=Math.Max(0,Math.Min(SpanY,SpanY-origin.Y-delta.Y));
            Fit();
        }
        internal void Finish(Point at)
        {
            if(!Active)return;
            // 即使最后一段没有收到移动事件，也按释放位置判断。拖出再移回同一标题仍属于拖动。
            Move(at);
            var button=link;
            var action=linkTarget;
            bool click=!Dragging && button!=null && button.IsVisible && button.IsEnabled &&
                new Rect(button.TranslatePoint(new Point(),host),button.RenderSize).Contains(at) &&
                new Rect(viewport.TranslatePoint(new Point(),host),viewport.RenderSize).Contains(at);
            Cancel();
            if(click && action!=null && button.Tag==action && button.IsVisible && button.IsEnabled)
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        }
        internal void Cancel()
        {
            if(!Active)return;
            header=null;link=null;linkTarget=null;Dragging=false;
            if(owner!=null){owner.Deactivated-=Deactivate;owner.PreviewKeyDown-=Escape;owner=null;}
            viewport.ClearValue(FrameworkElement.CursorProperty);
            if(viewport.IsMouseCaptured)viewport.ReleaseMouseCapture();
            pressed(false);
        }
    }
}
