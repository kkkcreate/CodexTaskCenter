using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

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
            table.Unloaded+=(s,e)=>{if(drag.Active)drag.Cancel();};
        }
    }

    sealed class IssueRowDrag
    {
        sealed class InsertionLine : Adorner
        {
            public double Y;
            public InsertionLine(ListView table):base(table){IsHitTestVisible=false;}
            protected override void OnRender(DrawingContext dc)
            {
                var color=new SolidColorBrush(Color.FromRgb(22,104,201));
                dc.DrawLine(new Pen(color,2),new Point(6,Y),new Point(ActualWidth-14,Y));
                dc.DrawEllipse(color,null,new Point(6,Y),3,3);
            }
        }

        readonly ListView table;
        ObservableCollection<object> rows;
        Point start;
        object item;
        Button link;
        AdornerLayer layer;
        InsertionLine line;
        bool dragging;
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
                if(Math.Abs(distance.X)<SystemParameters.MinimumHorizontalDragDistance &&
                   Math.Abs(distance.Y)<SystemParameters.MinimumVerticalDragDistance)return;
                dragging=true;
                table.Cursor=Cursors.SizeNS;table.ForceCursor=true;
                layer=AdornerLayer.GetAdornerLayer(table);
                line=new InsertionLine(table);
            }
            destination=-1;
            var hit=table.InputHitTest(point) as DependencyObject;
            var row=hit==null?null:ItemsControl.ContainerFromElement(table,hit) as ListViewItem;
            if(row!=null)
            {
                int target=table.ItemContainerGenerator.IndexFromContainer(row);
                if(target>=0)
                {
                    double top=row.TranslatePoint(new Point(),table).Y;
                    bool after=point.Y>=top+row.ActualHeight/2;
                    int slot=target+(after?1:0);
                    destination=slot>From?slot-1:slot;
                    line.Y=after?top+row.ActualHeight:top;
                }
            }
            if(layer==null)return;
            if(destination<0 || destination==From){if(VisualTreeHelper.GetParent(line)!=null)layer.Remove(line);}
            else
            {
                if(VisualTreeHelper.GetParent(line)==null)layer.Add(line);
                line.InvalidateVisual();
            }
        }
        internal void Finish(Point point,Action<int,int> move,Action<int> click)
        {
            if(!Active)return;
            Update(point);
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
            if(layer!=null && VisualTreeHelper.GetParent(line)!=null)layer.Remove(line);
            layer=null;line=null;
            if(dragging)
            {
                table.ClearValue(FrameworkElement.CursorProperty);
                table.ClearValue(FrameworkElement.ForceCursorProperty);
                dragging=false;
            }
            if(owner!=null)owner.PreviewKeyDown-=Escape;
            owner=null;
            if(CapturedRow!=null && CapturedRow.IsMouseCaptured)CapturedRow.ReleaseMouseCapture();
            CapturedRow=null;
        }
    }
}
