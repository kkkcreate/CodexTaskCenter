using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        readonly RowOrder mainOrder=new RowOrder(),pickerOrder=new RowOrder();
        // 只在本次查询的分页内记住手动顺序。换账号、改条件或点击表头重新排序时采用服务器返回的顺序。
        sealed class RowOrder
        {
            string scope,query;
            int size;
            readonly Dictionary<int,string[]> pages=new Dictionary<int,string[]>();
            internal void Apply(string account,string jql,int count,IssuePage page)
            {
                if(scope!=account || query!=jql || size!=count)
                {
                    pages.Clear();scope=account;query=jql;size=count;
                }
                string[] keys;
                if(!pages.TryGetValue(page.Offset,out keys))return;
                // 新工单保留服务端位置，仅重排仍在本页的记录。
                var original=page.Rows.Where(t=>keys.Contains(t.Key)).OrderBy(t=>Array.IndexOf(keys,t.Key)).ToArray();
                int index=0;
                for(int i=0;i<page.Rows.Count;i++)
                    if(keys.Contains(page.Rows[i].Key))page.Rows[i]=original[index++];
            }
            internal void Save(int offset,List<Ticket> rows){pages[offset]=rows.Select(t=>t.Key).ToArray();}
        }
        static void MoveRow<T>(List<T> rows,int from,int to)
        {
            var row=rows[from];rows.RemoveAt(from);rows.Insert(to,row);
        }
        static void SetupTableDrag(ListView table,Action<int,int> move,Action<int> click=null)
        {
            var drag=new IssueRowDrag(table);
            table.PreviewMouseLeftButtonDown+=(s,e)=>{
                if(!drag.Begin(e.OriginalSource as DependencyObject,e.GetPosition(table)))return;
                if(!drag.Capture()){drag.Cancel();return;}
                e.Handled=true;
                if(click==null)table.SelectedIndex=drag.From;
            };
            table.PreviewMouseMove+=(s,e)=>{
                if(!drag.Active)return;
                if(e.LeftButton!=MouseButtonState.Pressed)drag.Cancel();
                else drag.Update(e.GetPosition(table));
                e.Handled=true;
            };
            table.PreviewMouseLeftButtonUp+=(s,e)=>{
                if(!drag.Active)return;
                e.Handled=true;
                drag.Finish(e.GetPosition(table),move,click);
            };
            table.LostMouseCapture+=(s,e)=>{if(drag.Active && e.OriginalSource==drag.CapturedRow)drag.Cancel();};
            table.PreviewMouseWheel+=(s,e)=>{if(drag.Dragging)e.Handled=true;};
            table.Unloaded+=(s,e)=>{if(drag.Active)drag.Cancel();};
        }
    }

    sealed class IssueRowDrag
    {
        // 落点用拖动前的实际行高计算。移动预览只改变绘制位置，不影响命中区域的计算和列表布局。
        sealed class Slot
        {
            internal int Index;
            internal ListViewItem Row;
            internal double Top,Height;
            internal TranslateTransform Shift=new TranslateTransform();
            internal void Set(double y)
            {
                if(Shift.Y==y)return;
                Shift.Y=y;
                if(y==0)Row.ClearValue(UIElement.RenderTransformProperty);
                else if(Row.RenderTransform!=Shift)Row.RenderTransform=Shift;
            }
        }

        readonly ListView table;
        ObservableCollection<object> rows;
        Point start;
        object item;
        Button link;
        readonly List<Slot> slots=new List<Slot>();
        Rect bounds;
        Slot source;
        ScrollViewer viewer;
        Vector scrollStart;
        bool dragging;
        internal bool Dragging {get{return dragging;}}
        int destination;
        internal int From {get;private set;}
        internal bool Active {get{return rows!=null;}}
        internal ListViewItem CapturedRow {get;private set;}
        Window owner;
        // 捕获到起始行，避免 ListView 自己的鼠标框选与自动滚动逻辑接管拖动。
        internal bool Capture()
        {
            CapturedRow=table.ItemContainerGenerator.ContainerFromIndex(From) as ListViewItem;
            if(CapturedRow==null || !CapturedRow.CaptureMouse())return false;
            owner=Window.GetWindow(table);
            if(owner!=null)owner.PreviewKeyDown+=Escape;
            return true;
        }
        void Escape(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.Escape){e.Handled=true;Cancel();}
        }
        static T Parent<T>(DependencyObject child) where T:Visual
        {
            while(child!=null && !(child is T))child=VisualTreeHelper.GetParent(child);
            return child as T;
        }
        bool Lift()
        {
            var row=table.ItemContainerGenerator.ContainerFromIndex(From) as ListViewItem;
            var host=Parent<System.Windows.Controls.Panel>(row);
            var body=Parent<ScrollContentPresenter>(host);
            viewer=Parent<ScrollViewer>(body);
            if(host==null || body==null || viewer==null)return false;
            scrollStart=new Vector(viewer.HorizontalOffset,viewer.VerticalOffset);
            bounds=new Rect(body.TranslatePoint(new Point(),table),body.RenderSize);
            foreach(var child in host.Children.OfType<ListViewItem>())
            {
                int index=table.ItemContainerGenerator.IndexFromContainer(child);
                if(index<0 || child.ActualHeight<=0)continue;
                var slot=new Slot{Index=index,Row=child,Top=child.TranslatePoint(new Point(),table).Y,Height=child.ActualHeight};
                if(index==From)source=slot;
                slots.Add(slot);
            }
            if(source==null || !bounds.Contains(start))return false;
            slots.Sort((a,b)=>a.Index.CompareTo(b.Index));
            dragging=true;
            destination=From;
            table.Cursor=Cursors.SizeAll;table.ForceCursor=true;
            System.Windows.Controls.Panel.SetZIndex(row,1000);
            row.Background=new SolidColorBrush(Color.FromRgb(222,235,255));
            row.Effect=new DropShadowEffect{BlurRadius=11,ShadowDepth=2,Opacity=.23,Color=Color.FromRgb(24,55,94)};
            ToolTipService.SetIsEnabled(row,false);
            return true;
        }
        void Preview(int to,double y)
        {
            if(destination!=to)
            {
                foreach(var slot in slots)
                {
                    if(slot==source)continue;
                    slot.Set(slot.Index>From && slot.Index<=to?-source.Height:
                        slot.Index<From && slot.Index>=to?source.Height:0);
                }
                destination=to;
            }
            source.Set(to<0?0:Math.Max(bounds.Top-source.Top,Math.Min(bounds.Bottom-source.Top-source.Height,y)));
        }
        internal IssueRowDrag(ListView source){table=source;}
        static ButtonBase FindButton(DependencyObject hit)
        {
            while(hit!=null && !(hit is ListViewItem))
            {
                var button=hit as ButtonBase;
                if(button!=null)return button;
                hit=hit is Visual?VisualTreeHelper.GetParent(hit):LogicalTreeHelper.GetParent(hit);
            }
            return null;
        }
        internal bool Begin(DependencyObject hit,Point point)
        {
            if(Active)Cancel();
            var data=table.ItemsSource as ObservableCollection<object>;
            if(hit==null || data==null || data.Count==0)return false;
            var row=ItemsControl.ContainerFromElement(table,hit) as ListViewItem;
            if(row==null)return false;
            var control=FindButton(hit);
            if(control!=null && control.Name!="IssueSummary")return false;
            From=table.ItemContainerGenerator.IndexFromContainer(row);
            if(From<0 || From>=data.Count)return false;
            rows=data;item=data[From];start=point;link=control as Button;
            return true;
        }
        internal void Update(Point point)
        {
            if(!Active)return;
            if(!dragging)
            {
                var distance=point-start;
                if(Math.Abs(distance.Y)<Math.Max(5,SystemParameters.MinimumVerticalDragDistance))return;
                if(!Lift()){Cancel();return;}
            }
            if(table.ItemsSource!=rows || From>=rows.Count || rows[From]!=item ||
                viewer.HorizontalOffset!=scrollStart.X || viewer.VerticalOffset!=scrollStart.Y ||
                table.ItemContainerGenerator.IndexFromContainer(source.Row)!=From)
            {
                Cancel();return;
            }
            if(!bounds.Contains(point)){Preview(-1,0);return;}
            double dy=point.Y-start.Y;
            int to=From;
            foreach(var slot in slots)
            {
                if(slot.Top>=bounds.Bottom || slot.Top+slot.Height<=bounds.Top)continue;
                double middle=slot.Top+slot.Height/2;
                if(slot.Index>From && source.Top+source.Height+dy>=middle)to=slot.Index;
                if(slot.Index<From && source.Top+dy<=middle){to=slot.Index;break;}
            }
            Preview(to,dy);
        }
        internal void Finish(Point point,Action<int,int> move,Action<int> click)
        {
            if(!Active)return;
            Update(point);
            if(!Active)return;
            var data=rows;var button=link;bool moved=dragging;
            int from=From,to=destination;
            bool valid=table.ItemsSource==data && from<data.Count && data[from]==item;
            Cancel();
            if(!valid)return;
            if(moved)
            {
                if(to<0 || to==from || to>=data.Count)return;
                move(from,to);
                data.Move(from,to);
                return;
            }
            var hit=table.InputHitTest(point) as DependencyObject;
            var row=hit==null?null:ItemsControl.ContainerFromElement(table,hit) as ListViewItem;
            if(row==null || table.ItemContainerGenerator.IndexFromContainer(row)!=from)return;
            if(button!=null)
            {
                if(FindButton(hit)==button)button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else if(click!=null)click(from);
        }
        internal void Cancel()
        {
            rows=null;item=null;link=null;
            if(dragging)
            {
                foreach(var slot in slots)slot.Set(0);
                source.Row.ClearValue(System.Windows.Controls.Panel.ZIndexProperty);
                source.Row.ClearValue(Control.BackgroundProperty);
                source.Row.ClearValue(UIElement.EffectProperty);
                source.Row.ClearValue(ToolTipService.IsEnabledProperty);
                table.ClearValue(FrameworkElement.CursorProperty);
                table.ClearValue(FrameworkElement.ForceCursorProperty);
                dragging=false;
            }
            slots.Clear();source=null;viewer=null;
            if(owner!=null)owner.PreviewKeyDown-=Escape;
            owner=null;
            if(CapturedRow!=null && CapturedRow.IsMouseCaptured)CapturedRow.ReleaseMouseCapture();
            CapturedRow=null;
        }
    }
}
