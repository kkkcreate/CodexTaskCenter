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
            popup.Closed+=(s,e)=>release();
            popup.IsOpen=true;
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
