using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        static readonly Brush SpeedBlue=new SolidColorBrush(Color.FromRgb(0,103,203));
        static void Reveal(FrameworkElement surface)
        {
            if(surface==null || !SystemParameters.ClientAreaAnimation)return;
            var offset=new TranslateTransform();
            surface.RenderTransform=offset;
            var rise=new DoubleAnimation(10,0,TimeSpan.FromMilliseconds(175)){
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
            offset.BeginAnimation(TranslateTransform.YProperty,rise);
            surface.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.25,1,TimeSpan.FromMilliseconds(125)){FillBehavior=FillBehavior.Stop});
        }
        ToolTip SpeedHint(Map model,string[] tiers,bool enabled)
        {
            string title=tiers.Length>1?"选择速度":enabled?"切换到标准速度":"极速模式";
            if(!enabled && tiers.Length==1)
            {
                var option=SharedServer.Rows(model,"serviceTiers").FirstOrDefault(t=>Conversation.Str(t,"id")==tiers[0]);
                var rate=System.Text.RegularExpressions.Regex.Match(Conversation.Str(option,"description"),@"(\d+(?:\.\d+)?)\s*[x×]");
                if(rate.Success)title=rate.Groups[1].Value+" 倍速度";
            }
            var info=new StackPanel();
            info.Children.Add(new TextBlock{Text=title,Foreground=Brushes.White,FontWeight=FontWeights.SemiBold});
            if(!enabled || tiers.Length>1)info.Children.Add(new TextBlock{Text="用量更多",Foreground=Shade(187)});
            return new ToolTip{Content=info,Placement=System.Windows.Controls.Primitives.PlacementMode.Top,HorizontalOffset=-37,VerticalOffset=4,
                Template=(ControlTemplate)Root.FindResource("SpeedTip"),FontSize=12};
        }

        // 把远近三层星屑预绘为连续纹理。每帧只平移图层，鼠标拖动和布局不参与动画。
        const int TileLength=198;
        // 每层匀速移动一个完整周期，保持远近速度差，循环接缝不发生跳变。
        static readonly int[] dustPeriods={3100,2360,1780};
        static DrawingBrush Dust(int depth)
        {
            var random=new Random(143+depth);
            var image=new DrawingGroup();
            int count=new[]{21,14,9}[depth];
            using(var dc=image.Open())
            {
                for(int i=0;i<count;i++)
                {
                    double x=(i+.17+.6*random.NextDouble())*TileLength/count;
                    double y=3+18*random.NextDouble();
                    double r=.45+.15*depth+.21*random.NextDouble();
                    double shine=.44+.17*depth+random.NextDouble()*.24;
                    var tint=Color.FromArgb((byte)(Math.Min(1,shine)*255),235,252,255);
                    var core=new SolidColorBrush(tint);
                    var halo=new RadialGradientBrush(Color.FromArgb((byte)(tint.A*.22),176,235,255),Color.FromArgb(0,160,219,255));
                    dc.DrawEllipse(halo,null,new Point(x+r*.2,y),r*1.85,r*1.7);
                    if(depth>0 && i%3!=0)
                    {
                        var tail=new LinearGradientBrush(Color.FromArgb((byte)(tint.A*.36),211,246,255),Color.FromArgb(0,152,218,255),0);
                        dc.DrawRoundedRectangle(tail,null,new Rect(x,y-.38,r*(1.75+.4*depth),.76),.38,.38);
                    }
                    if(depth==2 && i%3==1)
                    {
                        var glint=new Pen(core,.58);
                        dc.DrawLine(glint,new Point(x-1.5,y),new Point(x+1.5,y));
                        dc.DrawLine(glint,new Point(x,y-1.5),new Point(x,y+1.5));
                    }
                    dc.DrawEllipse(core,null,new Point(x,y),r,r*.96);
                }
            }
            var tile=new Rect(0,0,TileLength,24);
            var brush=new DrawingBrush(image){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,
                ViewboxUnits=BrushMappingMode.Absolute,Viewbox=tile,Viewport=tile};
            brush.Freeze();
            return brush;
        }
        static readonly DrawingBrush[] dustLayers={Dust(0),Dust(1),Dust(2)};
        static Grid SpeedTrail(bool ultra=false)
        {
            var band=new Grid{IsHitTestVisible=false,Name="SpeedTrail",UseLayoutRounding=false,SnapsToDevicePixels=false};
            band.SizeChanged+=(s,e)=>band.Clip=new RectangleGeometry(new Rect(e.NewSize),12,12);
            for(int i=0;i<dustLayers.Length;i++)
            {
                var shift=new TranslateTransform();
                var flow=new Border{Background=dustLayers[i],Margin=new Thickness(0,0,-TileLength,0),RenderTransform=shift};
                var slide=new DoubleAnimation(0,-TileLength,TimeSpan.FromMilliseconds(dustPeriods[i]*(ultra?2:1))){RepeatBehavior=RepeatBehavior.Forever};
                flow.IsVisibleChanged+=(s,e)=>{
                    if(flow.IsVisible && SystemParameters.ClientAreaAnimation)shift.BeginAnimation(TranslateTransform.XProperty,slide);
                    else shift.BeginAnimation(TranslateTransform.XProperty,null);
                };
                band.Children.Add(flow);
            }
            return band;
        }
    }
}
