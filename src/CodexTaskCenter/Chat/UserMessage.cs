using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        // 限制可见高度，保留完整文本供选择、复制和编辑，窄窗换行后按实际高度重算。
        void FoldUserMessage(MessageBlock item,Border bubble)
        {
            const double limit=18*23;
            bubble.Child=null;
            bubble.HorizontalAlignment=HorizontalAlignment.Right;
            var inner=new Border{Child=item.User};
            var clip=new StackPanel{ClipToBounds=true,MaxHeight=limit};
            clip.Children.Add(inner);
            var stack=new StackPanel();
            stack.Children.Add(clip);
            var ink=new SolidColorBrush(Color.FromRgb(29,55,87));
            var label=new TextBlock{Text="显示更多",FontSize=14,Foreground=ink,VerticalAlignment=VerticalAlignment.Center};
            var arrow=new System.Windows.Shapes.Path{Data=Geometry.Parse("M1,2 L5,6 L9,2"),
                Width=10,Height=8,Stroke=ink,StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(6,1,0,0),RenderTransformOrigin=new Point(.5,.5)};
            var content=new StackPanel{Orientation=Orientation.Horizontal};
            content.Children.Add(label);content.Children.Add(arrow);
            var toggle=item.More=new Button{Style=(Style)Root.FindResource("ComposerTextAction"),Content=content,
                Visibility=Visibility.Collapsed,Margin=new Thickness(1,5,0,0),Padding=new Thickness(0),
                HorizontalAlignment=HorizontalAlignment.Left,Background=Brushes.Transparent,Cursor=Cursors.Hand};
            bool expanded=false;
            Action refresh=()=>{
                bool longText=inner.ActualHeight>limit+1;
                if(!longText)expanded=false;
                clip.MaxHeight=expanded || !longText?Double.PositiveInfinity:limit;
                toggle.Visibility=longText?Visibility.Visible:Visibility.Collapsed;
                label.Text=expanded?"收起":"显示更多";
                System.Windows.Automation.AutomationProperties.SetName(toggle,label.Text);
                arrow.RenderTransform=expanded?new RotateTransform(180):Transform.Identity;
            };
            inner.SizeChanged+=(sender,args)=>refresh();
            toggle.Click+=(sender,args)=>{expanded=!expanded;refresh();};
            stack.Children.Add(toggle);
            bubble.Child=stack;
        }

        // 历史分页和待发送消息都有独立容器，判断相邻关系时只展开这些外层容器。
        static IEnumerable<MessageBlock> UserRows(StackPanel scope)
        {
            foreach(FrameworkElement child in scope.Children)
            {
                if(child.Visibility==Visibility.Collapsed)continue;
                var page=child as StackPanel;
                if(page!=null)
                {
                    foreach(var row in UserRows(page))yield return row;
                    continue;
                }
                var item=child.Tag as MessageBlock;
                yield return item!=null && item.IsUserInput?item:null;
            }
        }
        static void RefreshUserGroups(StackPanel scope)
        {
            MessageBlock last=null;
            bool paired=false;
            foreach(var item in UserRows(scope))
            {
                if(last!=null)PlaceUserActions(last,paired || item!=null);
                paired=last!=null && item!=null;
                last=item;
            }
            if(last!=null)PlaceUserActions(last,paired);
        }
        static void PlaceUserActions(MessageBlock item,bool side)
        {
            var tools=(StackPanel)item.UserRow.Children[0];
            Dock where=side?Dock.Left:Dock.Bottom;
            if(DockPanel.GetDock(tools)==where)return;
            DockPanel.SetDock(tools,where);
            tools.Margin=side?new Thickness(0,0,7,0):new Thickness(0,3,0,0);
        }
    }
}
