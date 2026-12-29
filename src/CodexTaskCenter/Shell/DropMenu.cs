using System;
using System.Windows;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;

namespace TaskCenter
{
    static class DropMenu
    {
        static Action Hold(Button button)
        {
            button.SetCurrentValue(UIElement.IsHitTestVisibleProperty,false);
            return ()=>button.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                if(button.ContextMenu==null || !button.ContextMenu.IsOpen)button.ClearValue(UIElement.IsHitTestVisibleProperty);
            }));
        }
        internal static void Open(Popup popup)
        {
            var release=Hold((Button)popup.PlacementTarget);
            EventHandler close=null;
            close=(s,e)=>{popup.Closed-=close;release();};
            popup.Closed+=close;
            popup.IsOpen=true;
        }
        // 按可见边框定位，外侧阴影不计入对齐距离。按钮靠近屏幕边缘时允许菜单向上展开。
        internal static void AlignFlyout(ContextMenu menu,FrameworkElement owner,bool right)
        {
            var style=owner.TryFindResource("Flyout") as Style;
            if(style==null)return;
            menu.Style=style;
            var inset=(Thickness)owner.FindResource("FlyoutShadow");
            menu.Placement=PlacementMode.Custom;
            menu.CustomPopupPlacementCallback=(popup,target,offset)=>{
                double scale=System.Windows.Media.VisualTreeHelper.GetDpi(owner).DpiScaleX;
                // 与菜单模板采用相同的像素取整，避免 150% 缩放时阴影的半像素偏差。
                double left=right?target.Width-popup.Width+Math.Round((inset.Right+1)*scale):-Math.Round(inset.Left*scale);
                return new[]{
                    new CustomPopupPlacement(new Point(left,target.Height),PopupPrimaryAxis.Horizontal),
                    new CustomPopupPlacement(new Point(left,-popup.Height),PopupPrimaryAxis.Horizontal)};
            };
        }
        internal static void Toggle(ContextMenu menu)
        {
            menu.Resources["CheckMark"]=ActionIcons.Check;
            var button=(Button)menu.PlacementTarget;
            if(button.ContextMenu!=null && button.ContextMenu.IsOpen)
            {
                button.ContextMenu.IsOpen=false;
                return;
            }
            bool attached=button.ContextMenu==menu;
            button.ContextMenu=menu;
            // 菜单在鼠标按下时自动关闭，等本次输入分发结束再恢复按钮命中，避免抬起时再次展开。
            var release=Hold(button);
            var state=DependencyPropertyDescriptor.FromProperty(ContextMenu.IsOpenProperty,typeof(ContextMenu));
            EventHandler close=null;
            close=(s,e)=>{
                if(menu.IsOpen)return;
                state.RemoveValueChanged(menu,close);
                if(!attached && button.ContextMenu==menu)button.ContextMenu=null;
                release();
            };
            state.AddValueChanged(menu,close);
            menu.IsOpen=true;
        }
    }
}
