using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace TaskCenter
{
    // 与工单列表一样，只有越过相邻行中点才让位，松手前不写入设置。
    internal sealed class AccountRowDrag
    {
        readonly StackPanel host;
        readonly ScrollViewer viewer;
        readonly Border row;
        readonly Point start;
        readonly int first,from;
        readonly Border[] slots;
        readonly double[] tops;
        int to;
        internal bool Moving {get;private set;}

        internal AccountRowDrag(StackPanel list,ScrollViewer scroll,Border source,int firstMovable,Point point)
        {
            host=list;viewer=scroll;row=source;first=firstMovable;start=point;
            slots=list.Children.Cast<Border>().ToArray();
            tops=slots.Select(r=>r.TranslatePoint(new Point(),list).Y).ToArray();
            from=to=Array.IndexOf(slots,row);
        }
        internal void Track(Point point)
        {
            if(from<first)return;
            double dy=point.Y-start.Y;
            if(!Moving)
            {
                if(Math.Abs(dy)<Math.Max(5,SystemParameters.MinimumVerticalDragDistance))return;
                Moving=true;
                System.Windows.Controls.Panel.SetZIndex(row,100);
                row.ForceCursor=true;
                row.Background=new SolidColorBrush(Color.FromRgb(222,235,255));
                row.Effect=new DropShadowEffect{BlurRadius=11,ShadowDepth=2,Opacity=.23,Color=Color.FromRgb(24,55,94)};
                ToolTipService.SetIsEnabled(row,false);
            }
            var local=host.TranslatePoint(point,viewer);
            bool inside=new Rect(viewer.RenderSize).Contains(local) && point.X>=0 && point.X<=host.ActualWidth;
            if(inside && viewer.ScrollableHeight>0)
            {
                if(local.Y<16)viewer.ScrollToVerticalOffset(viewer.VerticalOffset-12);
                if(local.Y>viewer.ActualHeight-16)viewer.ScrollToVerticalOffset(viewer.VerticalOffset+12);
            }
            to=inside?from:-1;
            dy=inside?Math.Max(tops[first]-tops[from],Math.Min(host.ActualHeight-row.ActualHeight-tops[from],dy)):0;
            for(int i=first;inside && i<slots.Length;i++)
            {
                double middle=tops[i]+slots[i].ActualHeight/2;
                if(i>from && tops[from]+row.ActualHeight+dy>=middle)to=i;
                if(i<from && tops[from]+dy<=middle){to=i;break;}
            }
            for(int i=first;i<slots.Length;i++)
            {
                double offset=i==from?dy:to<0?0:i>from && i<=to?-row.ActualHeight:i<from && i>=to?row.ActualHeight:0;
                slots[i].RenderTransform=offset==0?Transform.Identity:new TranslateTransform(0,offset);
            }
        }
        internal int Finish()
        {
            if(Moving)
            {
                foreach(var slot in slots)slot.ClearValue(UIElement.RenderTransformProperty);
                row.ClearValue(System.Windows.Controls.Panel.ZIndexProperty);
                row.ForceCursor=false;
                row.Background=Brushes.Transparent;row.Effect=null;ToolTipService.SetIsEnabled(row,true);
            }
            if(row.IsMouseCaptured)row.ReleaseMouseCapture();
            return !Moving || to<first?0:to-from;
        }
    }
}
