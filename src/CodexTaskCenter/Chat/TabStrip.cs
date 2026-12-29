using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        static long nextTabOrder;
        long tabOrder=++nextTabOrder;
        internal string ForkGroup;
        bool ConversationTabs {get{return ticket!=null || ForkGroup!=null;}}
        internal bool RunningTab {get{return IsBusy || sending || queuedTurn!=null || ExternalRunning;}}
        string seenTabTurn;
        int signalState;
        // 同一会话在多个页签栏和溢出菜单都有标记。创建即同步，避免等待 Loaded 时错过后台完成事件。
        readonly List<WeakReference<Border>> signalMarkers=new List<WeakReference<Border>>();

        internal static FrameworkElement Spinner(Brush ink)
        {
            var angle=new RotateTransform();
            var ring=new Grid{Width=14,Height=14,VerticalAlignment=VerticalAlignment.Center};
            ring.Children.Add(new Ellipse{Stroke=ink,StrokeThickness=1.4,Opacity=.22,Margin=new Thickness(1)});
            ring.Children.Add(new Path{Data=Geometry.Parse("M7 1.7 A5.3 5.3 0 0 1 12.3 7"),Stroke=ink,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeThickness=1.6,
                RenderTransform=angle,RenderTransformOrigin=new Point(.5,.5)});
            ring.IsVisibleChanged+=(s,e)=>angle.BeginAnimation(RotateTransform.AngleProperty,
                ring.IsVisible && SystemParameters.ClientAreaAnimation?
                new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(890)){RepeatBehavior=RepeatBehavior.Forever}:null);
            return ring;
        }
        void UpdateTabSignal()
        {
            int state=RunningTab?1:source!=null && source.Ended && source.Unread &&
                (source.Turn==null || source.Turn!=seenTabTurn)?2:0;
            if(signalState==state)return;
            signalState=state;
            for(int i=signalMarkers.Count-1;i>=0;i--)
            {
                Border marker;
                if(signalMarkers[i].TryGetTarget(out marker))RenderSignal(marker);
                else signalMarkers.RemoveAt(i);
            }
        }
        void RenderSignal(Border marker)
        {
            marker.Visibility=signalState==0?Visibility.Collapsed:Visibility.Visible;
            marker.Child=signalState==1?Spinner(Shade(82)):signalState==2?
                new Ellipse{Fill=Shade(147),Width=7,Height=7,Margin=new Thickness(2,0,2,0)}:null;
            AutomationProperties.SetName(marker,signalState==1?"对话执行中":signalState==2?"已完成，未查看":"");
        }
        Border TabSignal()
        {
            var marker=new Border{Margin=new Thickness(4,0,1,0),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
            signalMarkers.RemoveAll(reference=>{Border old;return !reference.TryGetTarget(out old);});
            signalMarkers.Add(new WeakReference<Border>(marker));
            RenderSignal(marker);return marker;
        }

        // 每个页签的顺序跟随原会话或文件，跨会话移动不重建编辑器、终端或对话。
        sealed class StripItem
        {
            public ChatView Owner;
            public SideTab Page;
            public FrameworkElement Header;
            public Action Open,Close;
            public string Name;
            public ChatView Chat {get{return Page==null?Owner:Page.Chat;}}
            public string Title {get{return Page==null?Name:Page.Title.Text;}}
            public long Order
            {
                get{return Page==null?Owner.tabOrder:Page.Order;}
                set{if(Page==null)Owner.tabOrder=value;else Page.Order=value;}
            }
        }
        readonly List<StripItem> linkedTabs=new List<StripItem>();
        readonly List<StripItem> orderedTabs=new List<StripItem>();
        StripItem dragTab;
        Point dragStart;
        int dragTarget;
        Popup tabMenu;
        void SetupTabStrip()
        {
            var strip=Get<StackPanel>("SideTabs");
            Get<ContentControl>("ConversationSignal").Content=TabSignal();
            ActionIcons.OnHover(Btn("CloseIssueTab"),Get<Grid>("IssueHeader"));
            Btn("MoreTabs").Click+=(s,e)=>OpenTabMenu();
            Get<Border>("TabBar").SizeChanged+=(s,e)=>SizeTabs();
            strip.PreviewMouseLeftButtonDown+=(s,e)=>{
                var point=e.GetPosition(strip);
                dragTab=HitTab(point.X);
                if(dragTab==null)return;
                double right=dragTab.Header.TranslatePoint(new Point(dragTab.Header.ActualWidth,0),strip).X;
                if(point.X>right-25){dragTab=null;return;}
                dragStart=point;
            };
            strip.PreviewMouseMove+=(s,e)=>{
                if(dragTab==null || e.LeftButton!=MouseButtonState.Pressed)return;
                var point=e.GetPosition(strip);
                if(!strip.IsMouseCaptured)
                {
                    if(Math.Abs(point.X-dragStart.X)<SystemParameters.MinimumHorizontalDragDistance)return;
                    if(!strip.CaptureMouse()){dragTab=null;return;}
                    System.Windows.Controls.Panel.SetZIndex(dragTab.Header,1);
                }
                e.Handled=true;
                var hit=HitTab(point.X);
                if(hit==null)return;
                dragTarget=orderedTabs.IndexOf(hit);
                int from=orderedTabs.IndexOf(dragTab);
                for(int i=0;i<orderedTabs.Count;i++)
                {
                    var item=orderedTabs[i];
                    double distance=item==dragTab?point.X-dragStart.X:i>from && i<=dragTarget?-dragTab.Header.ActualWidth:
                        i<from && i>=dragTarget?dragTab.Header.ActualWidth:0;
                    item.Header.RenderTransform=new TranslateTransform(distance,0);
                }
            };
            strip.PreviewMouseLeftButtonUp+=(s,e)=>{
                if(dragTab==null)return;
                if(!strip.IsMouseCaptured){dragTab=null;return;}
                e.Handled=true;
                int from=orderedTabs.IndexOf(dragTab),to=dragTarget;
                EndTabDrag();
                if(from>=0 && from!=to)MoveTab(from,to);
            };
            strip.LostMouseCapture+=(s,e)=>{if(e.OriginalSource==strip)EndTabDrag();};
            strip.Unloaded+=(s,e)=>{if(tabMenu!=null)tabMenu.IsOpen=false;EndTabDrag();};
        }
        StripItem HitTab(double x)
        {
            double edge=0;
            StripItem last=null;
            foreach(var item in orderedTabs.Where(t=>t.Header.Visibility==Visibility.Visible))
            {
                last=item;edge+=item.Header.ActualWidth+item.Header.Margin.Left+item.Header.Margin.Right;
                if(x<edge)return item;
            }
            return last;
        }
        void EndTabDrag()
        {
            if(dragTab==null)return;
            System.Windows.Controls.Panel.SetZIndex(dragTab.Header,0);
            dragTab=null;
            foreach(var t in orderedTabs)t.Header.ClearValue(UIElement.RenderTransformProperty);
            var strip=Get<StackPanel>("SideTabs");
            if(strip.IsMouseCaptured)strip.ReleaseMouseCapture();
        }
        void MoveTab(int from,int to)
        {
            if(from==to || to<0 || to>=orderedTabs.Count)return;
            var order=orderedTabs.Select(t=>t.Order).ToArray();
            var moved=orderedTabs[from];
            orderedTabs.RemoveAt(from);orderedTabs.Insert(to,moved);
            for(int i=0;i<order.Length;i++)orderedTabs[i].Order=order[i];
            foreach(var owner in orderedTabs.Select(t=>t.Owner).Distinct())owner.sideTabs.Sort((a,b)=>a.Order.CompareTo(b.Order));
            SizeTabs();
        }
        void SizeTabs()
        {
            var strip=Get<StackPanel>("SideTabs");
            if(strip==null)return;
            EndTabDrag();
            orderedTabs.Clear();
            orderedTabs.AddRange(linkedTabs);
            if(ConversationTabs && !IssueTabClosed)
                orderedTabs.Add(new StripItem{Owner=this,Header=Get<Grid>("IssueHeader"),Name=Get<TextBlock>("IssueTabName").Text,
                    Open=HideSide,Close=CloseConversationTab});
            foreach(var page in sideTabs)
                orderedTabs.Add(new StripItem{Owner=this,Page=page,Header=page.Header,Open=()=>SelectPage(page),Close=()=>CloseTab(page)});
            orderedTabs.Sort((a,b)=>a.Order.CompareTo(b.Order));
            int count=orderedTabs.Count;
            double room=Get<Border>("TabBar").ActualWidth-76-(Btn("SourceExpand").Visibility==Visibility.Visible?30:0)
                -(Btn("IssueHistory").Visibility==Visibility.Visible?30:0);
            bool extra=count>1 && count*119>room;
            Btn("MoreTabs").Visibility=extra?Visibility.Visible:Visibility.Collapsed;
            if(extra)room-=30;
            int slots=extra?Math.Max(1,(int)(room/119)):count;
            double width=Math.Max(45,Math.Floor(room/Math.Max(slots,1)));
            var active=orderedTabs.FirstOrDefault(t=>t.Owner==this && (fileOpen?t.Page==selectedTab:t.Page==null));
            // 优先展示最前面的页签，始终给当前页保留一个可见位置。
            int limit=slots-(active!=null && orderedTabs.IndexOf(active)>=slots?1:0);
            for(int i=0;i<count;i++)
            {
                var item=orderedTabs[i];
                var header=item.Header;
                if(i>=strip.Children.Count || strip.Children[i]!=header)
                {
                    if(header.Parent==strip)strip.Children.Remove(header);
                    strip.Children.Insert(i,header);
                }
                header.Visibility=i<limit || item==active?Visibility.Visible:Visibility.Collapsed;
                double max=159;
                if(item.Page!=null && item.Page.Kind==PageType.File && item.Page.Path!=null)
                {
                    item.Page.Title.Measure(new Size(double.PositiveInfinity,28));
                    max=Math.Min(236,Math.Max(159,item.Page.Title.DesiredSize.Width+68));
                }
                header.Width=Math.Min(max,width)-2;
            }
            if(strip.Children.Count>count)strip.Children.RemoveRange(count,strip.Children.Count-count);
        }
        Path TerminalGlyph()
        {
            return new Path{Style=(Style)Root.FindResource("TerminalGlyph"),Margin=new Thickness(0,0,6,0)};
        }
        FrameworkElement ChatGlyph()
        {
            var glyph=new Path{Data=(Geometry)Root.FindResource("ChatOutline"),StrokeThickness=1.35,StrokeLineJoin=PenLineJoin.Round,
                Width=16,Height=16,Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};
            glyph.SetBinding(Path.StrokeProperty,new System.Windows.Data.Binding("Foreground"){
                RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(Button),1)});
            return glyph;
        }
        void OpenTabMenu()
        {
            if(tabMenu!=null){tabMenu.IsOpen=false;return;}
            var rows=new StackPanel();
            System.Windows.Documents.TextElement.SetFontFamily(rows,Root.FontFamily);
            var popup=new Popup{PlacementTarget=Btn("MoreTabs"),Placement=PlacementMode.Bottom,AllowsTransparency=true,
                StaysOpen=false,HorizontalOffset=-255,VerticalOffset=-4};
            foreach(var item in orderedTabs.Where(t=>t.Header.Visibility==Visibility.Collapsed))
            {
                var line=new DockPanel{Background=Brushes.Transparent};
                var close=new Button{Style=(Style)Root.FindResource("circle"),Content="\uE711",Width=24,Height=24,FontSize=10,Foreground=Shade(120)};
                AutomationProperties.SetName(close,"关闭 "+item.Title);
                ActionIcons.OnHover(close,line);
                close.Click+=(s,e)=>{popup.IsOpen=false;item.Close();};
                DockPanel.SetDock(close,Dock.Right);line.Children.Add(close);
                var label=new DockPanel();
                if(item.Chat!=null)
                {
                    var marker=item.Chat.TabSignal();DockPanel.SetDock(marker,Dock.Right);label.Children.Add(marker);
                }
                if(item.Page!=null && item.Page.Kind==PageType.File && item.Page.Path!=null)label.Children.Add(FileGlyph.For(item.Page.Path,14));
                else if(item.Page!=null && item.Page.Kind==PageType.Web)label.Children.Add(WebMark(item.Page));
                else if(item.Chat!=null)label.Children.Add(ChatGlyph());
                else if(item.Page.Kind==PageType.Terminal)label.Children.Add(TerminalGlyph());
                else label.Children.Add(new TextBlock{Text=item.Page.Icon,FontFamily=new FontFamily("Segoe MDL2 Assets"),Margin=new Thickness(0,0,7,0)});
                label.Children.Add(new TextBlock{Text=item.Title,FontFamily=Root.FontFamily,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=13,VerticalAlignment=VerticalAlignment.Center});
                var button=new Button{Content=label,Style=(Style)Root.FindResource("tabButton"),Padding=new Thickness(9,0,6,0),Height=32};
                button.Click+=(s,e)=>{popup.IsOpen=false;item.Open();};
                line.Children.Add(button);rows.Children.Add(line);
            }
            popup.Child=new Border{Child=new ScrollViewer{Content=rows,MaxHeight=Math.Max(90,Math.Min(370,Root.ActualHeight-80)),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled},
                Background=Brushes.White,Width=284,CornerRadius=new CornerRadius(12),Padding=new Thickness(5),Margin=new Thickness(11),
                BorderBrush=Shade(227),BorderThickness=new Thickness(1),
                Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=13,ShadowDepth=3,Opacity=.14}};
            popup.Closed+=(s,e)=>tabMenu=null;
            popup.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape)popup.IsOpen=false;};
            tabMenu=popup;DropMenu.Open(popup);
        }
    }
}
