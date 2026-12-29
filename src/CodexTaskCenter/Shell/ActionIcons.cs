using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskCenter
{
    static class ActionIcons
    {
        internal static readonly Geometry Resume=Shape("F0 M8,1 A7,7 0 1 1 8,15 A7,7 0 1 1 8,1 Z M8,2.35 A5.65,5.65 0 1 1 8,13.65 A5.65,5.65 0 1 1 8,2.35 Z M6.15,5.42 Q6.15,4.84 6.66,5.14 L11.02,7.66 Q11.61,8 11.02,8.34 L6.66,10.86 Q6.15,11.16 6.15,10.58 Z",16);
        // 复选框、菜单选中态和操作成功反馈共用项目图标库的 checkMark.svg。
        internal static readonly Geometry Check=Shape("M13.484,3.531 L7.017,12.463 C6.801,12.762 6.384,12.828 6.086,12.612 C6.034,12.575 5.988,12.53 5.949,12.48 L2.515,8.035 C2.459,7.962 2.472,7.858 2.545,7.801 C2.574,7.779 2.61,7.767 2.647,7.767 L3.875,7.767 C4.082,7.767 4.277,7.862 4.403,8.026 L6.454,10.681 L11.624,3.542 C11.75,3.369 11.951,3.267 12.164,3.267 L13.349,3.267 C13.442,3.267 13.516,3.341 13.516,3.433 C13.516,3.468 13.505,3.503 13.484,3.531 Z",16);
        // 来自项目图标库的 Edit.svg、annex_delete.svg 和 refresh.svg，保留原始画布留白并统一为 16 像素。
        internal static readonly Geometry Edit=Shape("F0 M2.5,20 L21.5,20 C21.776,20 22,20.224 22,20.5 L22,21.5 C22,21.776 21.776,22 21.5,22 L2.5,22 C2.224,22 2,21.776 2,21.5 L2,20.5 C2,20.224 2.224,20 2.5,20 Z M17.207,2.297 L20.293,5.383 C20.683,5.773 20.683,6.407 20.293,6.797 L9,18.09 L4.999,18.086 C4.724,18.085 4.5,17.862 4.5,17.586 L4.5,13.59 L15.793,2.297 C16.183,1.907 16.817,1.907 17.207,2.297 Z M13.457,7.462 L6.5,14.418 L8.171,16.089 L15.128,9.133 L13.457,7.462 Z M16.5,4.419 L14.872,6.047 L16.543,7.718 L18.171,6.09 L16.5,4.419 Z",24);
        internal static readonly Geometry Delete=Shape("F0 M10.5,1.333 C10.96,1.333 11.333,1.706 11.333,2.167 L11.333,3.999 L14.333,4 C14.517,4 14.667,4.149 14.667,4.333 L14.667,5 C14.667,5.184 14.517,5.333 14.333,5.333 L13.333,5.332 L13.333,14 C13.333,14.368 13.035,14.667 12.667,14.667 L3.333,14.667 C2.965,14.667 2.667,14.368 2.667,14 L2.666,5.332 L1.667,5.333 C1.483,5.333 1.333,5.184 1.333,5 L1.333,4.333 C1.333,4.149 1.483,4 1.667,4 L4.666,3.999 L4.667,2.167 C4.667,1.706 5.04,1.333 5.5,1.333 L10.5,1.333 Z M12,5.333 L4,5.333 L4,13.333 L12,13.333 L12,5.333 Z M7,7.333 C7.184,7.333 7.333,7.483 7.333,7.667 L7.333,11 C7.333,11.184 7.184,11.333 7,11.333 L6.333,11.333 C6.149,11.333 6,11.184 6,11 L6,7.667 C6,7.483 6.149,7.333 6.333,7.333 L7,7.333 Z M9.667,7.333 C9.851,7.333 10,7.483 10,7.667 L10,11 C10,11.184 9.851,11.333 9.667,11.333 L9,11.333 C8.816,11.333 8.667,11.184 8.667,11 L8.667,7.667 C8.667,7.483 8.816,7.333 9,7.333 L9.667,7.333 Z M10,2.667 L6,2.667 L5.999,3.999 L9.999,3.999 L10,2.667 Z",16);
        internal static readonly Geometry Refresh=Shape("F0 M8,2.667 C6.168,2.667 4.55,3.591 3.59,5 L5.333,5 L5.333,6.333 L1.333,6.333 L1.333,2.333 L2.667,2.333 L2.667,4 C3.883,2.381 5.818,1.333 8,1.333 C11.682,1.333 14.667,4.318 14.667,8 L13.333,8 C13.333,5.054 10.946,2.667 8,2.667 Z M2.667,8 C2.667,10.946 5.054,13.333 8,13.333 C9.832,13.333 11.45,12.409 12.41,11 L10.667,11 L10.667,9.667 L14.667,9.667 L14.667,13.667 L13.333,13.667 L13.333,12 C12.117,13.619 10.182,14.667 8,14.667 C4.318,14.667 1.333,11.682 1.333,8 L2.667,8 Z",16);
        // 经办人、报告人和活动记录使用同一个 annex-upLoadUser.svg 图形。
        internal static readonly Geometry Person=Shape("F0 M10.3333333,9 C12.1742825,9 13.6666667,10.3257175 13.6666667,12.1666667 L13.6666667,13 C13.6666667,13.5522847 13.2189514,14 12.6666667,14 L3.33333333,14 C2.78104858,14 2.33333333,13.5522847 2.33333333,13 L2.33333333,12.1666667 C2.33333333,10.3257175 3.8257175,9 5.66666667,9 L10.3333333,9 Z M10.3333333,10.3333333 L5.66666667,10.3333333 C4.50746866,10.3333333 3.66666667,11.1160575 3.66666667,12.1666667 L3.66666667,12.6666667 L12.3333333,12.6666667 L12.3333333,12.1666667 C12.3333333,11.1535792 11.5515162,10.3895839 10.456291,10.336305 L10.3333333,10.3333333 Z M8,2 C9.65685425,2 11,3.34314575 11,5 C11,6.65685425 9.65685425,8 8,8 C6.34314575,8 5,6.65685425 5,5 C5,3.34314575 6.34314575,2 8,2 Z M8,3.33333333 C7.07952542,3.33333333 6.33333333,4.07952542 6.33333333,5 C6.33333333,5.92047458 7.07952542,6.66666667 8,6.66666667 C8.92047458,6.66666667 9.66666667,5.92047458 9.66666667,5 C9.66666667,4.07952542 8.92047458,3.33333333 8,3.33333333 Z",16);
        // 项目图标库的 rank-up.svg 和 rank-down.svg，共用当前排序列的强调色。
        internal static readonly Geometry RankUp=Shape("F0 M8.5,2.5 L8.5,22 L6.5,22 L6.5,9.5 L2,9.5 L8.5,2.5 Z M17.70001,2 L21.5,11.5 L19.346,11.5 L18.546,9.5 L14.854,9.5 L14.054,11.5 L11.9,11.5 L15.70001,2 L17.70001,2 Z M16.70001,4.88517 L15.654,7.5 L17.746,7.5 L16.70001,4.88517 Z M21.5,13 L21.5,14.9885357 L15.311,19.5 L21.5,19.5 L21.5,21.5 L11.9,21.5 L11.9,19.5114643 L18.087,15 L11.9,15 L11.9,13 L21.5,13 Z",24);
        internal static readonly Geometry RankDown=Shape("F0 M8.5,22 L8.5,2.5 L6.5,2.5 L6.5,15 L2,15 L8.5,22 Z M17.70001,2 L21.5,11.5 L19.346,11.5 L18.546,9.5 L14.854,9.5 L14.054,11.5 L11.9,11.5 L15.70001,2 L17.70001,2 Z M16.70001,4.88517 L15.654,7.5 L17.746,7.5 L16.70001,4.88517 Z M21.5,13 L21.5,14.9885357 L15.311,19.5 L21.5,19.5 L21.5,21.5 L11.9,21.5 L11.9,19.5114643 L18.087,15 L11.9,15 L11.9,13 L21.5,13 Z",24);
        static readonly Geometry starShape=Shape("M8 1.3 L10.1 5.6 L14.8 6.3 L11.4 9.6 L12.2 14.3 L8 12.1 L3.8 14.3 L4.6 9.6 L1.2 6.3 L5.9 5.6 Z",16);
        internal static Path Star(Brush color,bool filled)
        {
            return new Path{Data=starShape,Width=16,Height=16,VerticalAlignment=VerticalAlignment.Center,
                Stroke=color,StrokeThickness=1.65,StrokeLineJoin=PenLineJoin.Round,Fill=filled?color:Brushes.Transparent};
        }
        static Geometry Shape(string path,int size)
        {
            var shape=Geometry.Parse(path).Clone();
            if(size!=16)shape.Transform=new ScaleTransform(16.0/size,16.0/size);
            shape.Freeze();
            return shape;
        }
        internal static Path Icon(Geometry shape,Brush color)
        {
            return new Path{Data=shape,Width=16,Height=16,Fill=color,VerticalAlignment=VerticalAlignment.Center};
        }
        // 所有外部跳转共用“转到 ChatGPT”的图形，描边随按钮前景色变化。
        internal static readonly Geometry External=Shape("M6 3H3.5Q2 3 2 4.5v8Q2 14 3.5 14h8q1.5 0 1.5-1.5V10M7 9l7-7M8.5 2H14v5.5",16);
        internal static void ExternalAction(Button button)
        {
            if(button.Content!=null && !(button.Content is string))return;
            var icon=new Path{Data=External,Width=16,Height=16,VerticalAlignment=VerticalAlignment.Center,
                StrokeThickness=1.7,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
            icon.SetBinding(Path.StrokeProperty,new System.Windows.Data.Binding("Foreground"){Source=button});
            var text=button.Content as string;
            if(string.IsNullOrEmpty(text)){button.Content=icon;return;}
            System.Windows.Automation.AutomationProperties.SetName(button,text);
            var line=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            line.Children.Add(new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center});
            icon.Margin=new Thickness(5,0,0,0);
            line.Children.Add(icon);
            button.Content=line;
        }
        static readonly Geometry copyShape=Shape("M5.5 5.5 V4 Q5.5 2 7.5 2 H12 Q14 2 14 4 V8.5 Q14 10.5 12 10.5 H10.5 M4 5.5 H8.5 Q10.5 5.5 10.5 7.5 V12 Q10.5 14 8.5 14 H4 Q2 14 2 12 V7.5 Q2 5.5 4 5.5 Z",16);
        internal static Path Copy(Brush color)
        {
            return new Path{Data=copyShape,Width=16,Height=16,Stroke=color,StrokeThickness=1.4,
                StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center};
        }
        internal static async void Copied(Button button)
        {
            var done=Icon(Check,button.Foreground);
            button.Content=done;
            await System.Threading.Tasks.Task.Delay(1250);
            if(button.Content==done)button.Content=Copy(button.Foreground);
        }
        internal static void ShowRowAction(Button button,bool visible)
        {
            button.Opacity=visible?1:0;button.IsHitTestVisible=visible;
        }
        internal static void OnHover(Button button,FrameworkElement row)
        {
            // 隐藏时保留布局和键盘导航，鼠标不能命中不可见的按钮。
            System.Action paint=()=>{
                bool show=row.IsMouseOver || row.IsKeyboardFocusWithin;
                ShowRowAction(button,show);
            };
            row.MouseEnter+=(s,e)=>paint();
            row.MouseLeave+=(s,e)=>paint();
            row.IsKeyboardFocusWithinChanged+=(s,e)=>paint();
            paint();
        }
    }
}
