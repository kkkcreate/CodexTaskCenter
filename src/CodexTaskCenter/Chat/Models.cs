using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        Popup modelPanel;
        static string ModelKey(Map row)
        {
            string name=Conversation.Str(row,"model");
            return name==""?Conversation.Str(row,"id"):name;
        }
        static string[] Levels(Map row)
        {
            return SharedServer.Rows(row,"supportedReasoningEfforts").Select(x=>Conversation.Str(x,"reasoningEffort")).Where(x=>x!="").Distinct().ToArray();
        }
        static string DefaultLevel(Map row)
        {
            var choices=Levels(row);
            string value=Conversation.Str(row,"defaultReasoningEffort");
            return choices.Contains(value)?value:choices.FirstOrDefault();
        }
        void SelectLevel(Map row,string value)
        {
            if(Busy || sending || Maintaining || ExternalRunning)return;
            model=ModelKey(row);effort=value;UpdateComposer();
        }
        async void Models()
        {
            var b=Btn("Model");
            if(!b.IsEnabled)return;
            if(modelPanel!=null && modelPanel.IsOpen){modelPanel.IsOpen=false;return;}
            var outer=new Border{Width=258,CornerRadius=new CornerRadius(17),Background=Brushes.White,BorderBrush=Shade(228),BorderThickness=new Thickness(1),
                Padding=new Thickness(9),Margin=new Thickness(12,10,12,10),Child=Caption("正在读取可用模型…"),
                Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=14,Opacity=.12,ShadowDepth=3}};
            outer.Resources.MergedDictionaries.Add(Root.Resources);
            var popup=modelPanel=new Popup{Child=outer,AllowsTransparency=true,StaysOpen=false,PlacementTarget=b,Placement=PlacementMode.Top,VerticalOffset=6,HorizontalOffset=-150};
            DropMenu.Open(popup);
            outer.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){popup.IsOpen=false;e.Handled=true;input.Focus();}};
            try
            {
                var rows=await Task.Run(()=>SharedServer.Models());
                if(!popup.IsOpen || closed)return;
                if(rows.Count==0)throw new InvalidOperationException();
                outer.Child=Strength(rows,outer,popup);
            }
            catch(Exception){outer.Child=Caption("暂时无法读取模型，沿用当前设置");}
        }
        FrameworkElement Strength(List<Map> rows,Border outer,Popup popup)
        {
            var current=rows.FirstOrDefault(x=>ModelKey(x)==(model??settings.Model))??
                rows.FirstOrDefault(x=>Conversation.Str(x,"isDefault")=="True")??rows.First();
            var choices=Levels(current);
            var selected=effort??settings.Effort;
            if(!choices.Contains(selected))selected=DefaultLevel(current);
            var panel=new StackPanel();
            var top=new DockPanel();
            var lightning=new Button{Content="\uE945",Style=(Style)Root.FindResource("circle"),ToolTip="降低推理强度",Foreground=Shade(122),IsEnabled=choices.Length>0};
            var reset=new Button{Content="\uE72C",Style=(Style)Root.FindResource("circle"),ToolTip="恢复模型默认强度",Foreground=Shade(122)};
            reset.Click+=(s,e)=>{SelectLevel(current,DefaultLevel(current));outer.Child=Strength(rows,outer,popup);};
            lightning.Click+=(s,e)=>{SelectLevel(current,choices[Math.Max(0,Array.IndexOf(choices,selected)-1)]);outer.Child=Strength(rows,outer,popup);};
            DockPanel.SetDock(reset,Dock.Right);top.Children.Add(reset);top.Children.Add(lightning);
            var title=new StackPanel();
            var strength=Caption(EffortName(selected)??"默认",14);strength.Foreground=Brushes.RoyalBlue;strength.FontWeight=FontWeights.SemiBold;strength.TextAlignment=TextAlignment.Center;
            var name=Caption(TurnSettings.Label(ModelKey(current))+"  ›");name.TextAlignment=TextAlignment.Center;
            title.Children.Add(strength);title.Children.Add(name);
            var models=new Button{Content=title,Padding=new Thickness(3,1,3,3),ToolTip="选择模型"};
            models.Click+=(s,e)=>outer.Child=ModelList(rows,current,outer,popup);
            top.Children.Add(models);panel.Children.Add(top);
            int index=Array.IndexOf(choices,selected);
            if(choices.Length<2)return panel;
            var track=new Grid{Height=30,Background=Brushes.Transparent,Margin=new Thickness(2,8,2,0),Cursor=Cursors.Hand,Focusable=true};
            var background=new Border{Background=Shade(232),Height=24,CornerRadius=new CornerRadius(12)};
            var fill=new Border{Background=new SolidColorBrush(Color.FromRgb(0,130,250)),Height=24,HorizontalAlignment=HorizontalAlignment.Left,CornerRadius=new CornerRadius(12)};
            var handle=new Border{CornerRadius=new CornerRadius(14),Width=28,Height=28,Background=Brushes.White,BorderThickness=new Thickness(1),BorderBrush=Shade(221),
                HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false};
            track.Children.Add(background);track.Children.Add(fill);
            var dots=new List<Border>();
            foreach(var choice in choices)
            {
                var dot=new Border{Width=5,Height=5,CornerRadius=new CornerRadius(3),HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false};
                dots.Add(dot);track.Children.Add(dot);
            }
            track.Children.Add(handle);
            Action redraw=()=>{
                double spacing=Math.Max(1,track.ActualWidth-28)/(choices.Length-1);
                for(int i=0;i<dots.Count;i++)
                {
                    dots[i].Margin=new Thickness(12+i*spacing,0,0,0);
                    dots[i].Background=i<=index?Brushes.LightSkyBlue:Brushes.DarkGray;
                }
                handle.Margin=new Thickness(index*spacing,0,0,0);
                fill.Width=index*spacing+20;
                strength.Text=EffortName(choices[index]);
                System.Windows.Automation.AutomationProperties.SetName(track,"推理强度 "+strength.Text);
            };
            Action<double> choose=x=>{
                index=Math.Min(choices.Length-1,Math.Max(0,(int)Math.Round((x-14)*(choices.Length-1)/Math.Max(1,track.ActualWidth-28))));
                SelectLevel(current,choices[index]);redraw();
            };
            track.SizeChanged+=(s,e)=>redraw();
            track.MouseLeftButtonDown+=(s,e)=>{track.Focus();track.CaptureMouse();choose(e.GetPosition(track).X);e.Handled=true;};
            track.MouseMove+=(s,e)=>{if(track.IsMouseCaptured)choose(e.GetPosition(track).X);};
            track.MouseLeftButtonUp+=(s,e)=>{if(track.IsMouseCaptured){track.ReleaseMouseCapture();e.Handled=true;}};
            track.KeyDown+=(s,e)=>{
                if(e.Key!=Key.Right && e.Key!=Key.Left)return;
                index=Math.Max(0,Math.Min(index+(e.Key==Key.Left?-1:1),choices.Length-1));
                SelectLevel(current,choices[index]);redraw();e.Handled=true;
            };
            panel.Children.Add(track);return panel;
        }
        FrameworkElement ModelList(List<Map> rows,Map current,Border outer,Popup popup)
        {
            var list=new StackPanel();
            var heading=Caption("选择模型");heading.Margin=new Thickness(7,3,0,6);list.Children.Add(heading);
            var reset=new Button{Content="默认   ·   推荐模型集",HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(7,7,7,7)};
            reset.Click+=(s,e)=>{model=effort=null;UpdateComposer();popup.IsOpen=false;};list.Children.Add(reset);
            foreach(var row in rows)
            {
                var cell=new DockPanel{Width=205};
                if(row==current){var tick=Glyph("\uE73E");DockPanel.SetDock(tick,Dock.Right);cell.Children.Add(tick);}
                var name=Caption(TurnSettings.Label(ModelKey(row)),13);name.Foreground=Shade(40);cell.Children.Add(name);
                var entry=new Button{Padding=new Thickness(7,6,7,6),Content=cell};
                entry.Click+=(s,e)=>{SelectLevel(row,Levels(row).Contains(effort??settings.Effort)?effort??settings.Effort:DefaultLevel(row));outer.Child=Strength(rows,outer,popup);};
                list.Children.Add(entry);
            }
            return new ScrollViewer{MaxHeight=Math.Max(150,Math.Min(Root.ActualHeight-130,324)),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=list};
        }
    }
}
