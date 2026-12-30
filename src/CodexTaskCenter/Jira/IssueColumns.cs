using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        // 仅在即将显示提示时测量，避免滚动列表和拖动列宽时重复排版。
        internal static bool FitsLabel(TextBlock label)
        {
            if(label==null || label.ActualWidth<=0 || label.ActualHeight<=0)return false;
            var copy=new TextBlock{Text=label.Text,FontFamily=label.FontFamily,FontSize=label.FontSize,
                FontStyle=label.FontStyle,FontWeight=label.FontWeight,FontStretch=label.FontStretch,Padding=label.Padding,
                LineHeight=label.LineHeight,LineStackingStrategy=label.LineStackingStrategy,TextWrapping=label.TextWrapping};
            TextOptions.SetTextFormattingMode(copy,TextOptions.GetTextFormattingMode(label));
            double width=label.TextWrapping==TextWrapping.NoWrap?Double.PositiveInfinity:label.ActualWidth;
            copy.Measure(new Size(width,Double.PositiveInfinity));
            return copy.DesiredSize.Width<=Math.Min(label.ActualWidth,label.MaxWidth)+.5 &&
                copy.DesiredSize.Height<=Math.Min(label.ActualHeight,label.MaxHeight)+.5;
        }
        sealed class IssuePlanCell : INotifyPropertyChanged
        {
            internal Ticket Ticket;
            internal string Scope;
            internal Action<IssuePlanCell> Changed;
            PlannedTask existing;
            DateTime? date;
            bool chosen;
            public bool Available {get{return existing==null;}}
            public string Label {get{return Available?"加入计划":date==DateTime.Today?"今天":date.Value.ToString("M月d日");}}
            public string Hint {get{return Available?null:"已安排在 "+date.Value.ToString("yyyy-MM-dd");}}
            public bool Selected
            {
                get{return !Available || chosen;}
                set
                {
                    if(!Available || chosen==value)return;
                    chosen=value;
                    if(Changed!=null)Changed(this);
                    Notify();
                }
            }
            internal void Update(PlannedTask plan)
            {
                if(existing==plan && (plan==null || date==plan.Date))return;
                existing=plan;date=plan==null?(DateTime?)null:plan.Date;
                Notify();
            }
            public event PropertyChangedEventHandler PropertyChanged;
            void Notify()
            {
                var handler=PropertyChanged;
                if(handler!=null)handler(this,new PropertyChangedEventArgs(""));
            }
        }

        readonly List<IssuePlanCell> rowPlans=new List<IssuePlanCell>();
        IssuePlanCell PlanCell(Ticket ticket,string scope,bool pick)
        {
            var cell=new IssuePlanCell{Ticket=ticket,Scope=scope};
            cell.Update(prefs.Plans.FirstOrDefault(p=>p.Scope==scope && p.Key==ticket.Key));
            if(pick)
            {
                cell.Selected=picked.ContainsKey(ticket.Key);
                cell.Changed=ChangePick;
                pickRows.Add(cell);
            }
            else rowPlans.Add(cell);
            return cell;
        }
        void RefreshRowPlans()
        {
            foreach(var cell in rowPlans)
                cell.Update(prefs.Plans.FirstOrDefault(p=>p.Scope==cell.Scope && p.Key==cell.Ticket.Key));
        }
        static object IssueRow(Ticket t,IssueProgress progress,IssuePlanCell plan)
        {
            return new{Ticket=t,Plan=plan,t.Key,Progress=progress,Priority=new Choice{Name=t.Priority},t.Summary,t.Components,
                t.LabelNames,t.Status,t.Assigned,t.Reported,Assignee=String.IsNullOrEmpty(t.Assignee)?"未分配":t.Assignee,
                Created=(t.Created??"").Split(' ')[0],t.Due,t.Reporter};
        }
        Popup rowCalendar;
        void PlanFromRow(Ticket ticket,Button source)
        {
            if(rowCalendar!=null)rowCalendar.IsOpen=false;
            var existing=FindPlan(ticket);
            if(existing!=null && CompletedPlan(existing)){ShowPlanDetail(existing);return;}
            var api=client;
            var date=existing==null?DateTime.Today:Upcoming(existing.Date);
            var calendar=new Calendar{DisplayDate=date,SelectedDate=date,FirstDayOfWeek=DayOfWeek.Monday,
                CalendarDayButtonStyle=(Style)Root.FindResource("PlanDayButton"),BorderThickness=new Thickness(0),Background=Brushes.White};
            LimitDates(calendar.BlackoutDates);
            var popup=new Popup{PlacementTarget=source,Placement=PlacementMode.Bottom,VerticalOffset=3,StaysOpen=false,AllowsTransparency=true,
                Child=new Border{Child=calendar,CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1),
                    BorderBrush=Ink("#D3DEEC"),Background=Brushes.White,Padding=new Thickness(6)}};
            rowCalendar=popup;
            Action<DateTime> commit=day=>{
                if(!popup.IsOpen || day.Date<DateTime.Today || calendar.BlackoutDates.Contains(day))return;
                popup.IsOpen=false;
                if(!closed && client==api && tickets.Contains(ticket))ScheduleRow(ticket,day);
            };
            // 只有明确点选日期或按回车才保存，切换月份、键盘导航和点外部关闭都不写入。
            calendar.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler((s,e)=>{
                var day=e.OriginalSource as CalendarDayButton;
                if(day!=null && day.DataContext is DateTime)commit((DateTime)day.DataContext);
            }),true);
            calendar.AddHandler(UIElement.MouseLeftButtonUpEvent,new System.Windows.Input.MouseButtonEventHandler((s,e)=>{
                var hit=calendar.InputHitTest(e.GetPosition(calendar)) as DependencyObject;
                while(hit is Visual && !(hit is CalendarDayButton))hit=VisualTreeHelper.GetParent(hit);
                var day=hit as CalendarDayButton;
                if(day!=null && day.IsEnabled && day.DataContext is DateTime)commit((DateTime)day.DataContext);
            }),true);
            calendar.PreviewKeyDown+=(s,e)=>{
                if(e.Key==System.Windows.Input.Key.Escape){popup.IsOpen=false;e.Handled=true;}
                if(e.Key==System.Windows.Input.Key.Enter && calendar.DisplayMode==CalendarMode.Month && calendar.SelectedDate.HasValue)
                {commit(calendar.SelectedDate.Value);e.Handled=true;}
            };
            popup.Closed+=(s,e)=>{if(rowCalendar==popup)rowCalendar=null;};
            DropMenu.Open(popup);
            calendar.Focus();
        }
        void ScheduleRow(Ticket ticket,DateTime date)
        {
            if(date.Date<DateTime.Today)return;
            var plan=FindPlan(ticket);
            if(plan!=null && (plan.Date==date || CompletedPlan(plan)))return;
            var old=plan==null?(DateTime?)null:plan.Date;
            if(plan==null)
            {
                plan=PlannedTask.ForTicket(client,ticket,date);
                prefs.Plans.Add(plan);
            }
            plan.Date=date;
            try{prefs.Save(prefsFile);}
            catch(Exception ex)
            {
                if(old.HasValue)plan.Date=old.Value;else prefs.Plans.Remove(plan);
                Fail(ex);return;
            }
            PlansSaved();
        }

        static string ColumnName(GridViewColumn column)
        {
            var head=column.Header as GridViewColumnHeader;
            return head==null?column.Header as string:head.Tag as string;
        }
        static void SetupIssueColumns(ListView table,FrameworkElement pinned=null)
        {
            double reserved=pinned==null?0:pinned.Width;
            // 固定区不参与列重排。行内按钮与正文共享行高，横向滚动时仅抵消固定区的偏移。
            var position=new TranslateTransform();
            var heading=new TranslateTransform();
            if(pinned!=null)
            {
                pinned.RenderTransform=heading;
                table.Tag=position;
            }
            var columns=((GridView)table.View).Columns;
            var summary=columns.First(c=>ColumnName(c)=="概要");
            double viewport=0;
            bool sizing=false;
            Action<bool> resize=onlyExpand=>{
                if(sizing || viewport<=0)return;
                double fixedWidth=columns.Where(c=>c!=summary).Sum(c=>Double.IsNaN(c.Width)?c.ActualWidth:c.Width);
                // 工单表仅留左侧间距，选择器保留 GridView 两侧间距与末尾留白。
                double desired=Math.Max(168,Math.Floor(viewport-fixedWidth-reserved-(pinned==null?6:2)));
                if(summary.Width==desired || (onlyExpand && summary.Width>desired))return;
                sizing=true;
                try{summary.Width=desired;}finally{sizing=false;}
            };
            table.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((s,e)=>{
                var viewer=e.OriginalSource as ScrollViewer;
                if(viewer==null || viewer.TemplatedParent!=table)return;
                if(pinned!=null)
                {
                    double edge=Math.Max(0,viewer.ViewportWidth-reserved);
                    var origin=viewer.TranslatePoint(new Point(),(UIElement)pinned.Parent);
                    heading.X=origin.X+edge;
                    heading.Y=origin.Y;
                    position.X=edge+viewer.HorizontalOffset;
                }
                if(viewport==viewer.ViewportWidth)return;
                viewport=viewer.ViewportWidth;
                resize(false);
            }),true);
            table.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((s,e)=>resize(true)),true);
            foreach(var c in columns)
                ((INotifyPropertyChanged)c).PropertyChanged+=(s,e)=>{
                    if(e.PropertyName=="Width" && s!=summary)resize(false);
                };
        }
        static void FitStatus(ListView table,List<Ticket> tickets)
        {
            var status=((GridView)table.View).Columns.First(c=>ColumnName(c)=="状态");
            var measure=new TextBlock{FontFamily=table.FontFamily,FontSize=11,FontWeight=FontWeights.Bold,TextWrapping=TextWrapping.NoWrap};
            double width=112;
            foreach(string name in tickets.Select(t=>t.Status).Distinct())
            {
                measure.Text=name;
                measure.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
                width=Math.Max(width,Math.Ceiling(measure.DesiredSize.Width)+34);
            }
            status.Width=width;
        }
    }
}
