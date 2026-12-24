using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Glyph=System.Windows.Shapes.Path;

namespace TaskCenter
{
    static class FileGlyph
    {
        static Brush ColorOf(string rgb)
        {
            var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(rgb));
            brush.Freeze();return brush;
        }
        static Glyph Line(string path,string color)
        {
            return new Glyph{Data=Geometry.Parse(path),Stroke=ColorOf(color),StrokeThickness=1.35,
                StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
        }
        // 同一套矢量图形用于候选文件、附件和标签页，不调用系统外壳读取文件图标。
        public static FrameworkElement For(string name,double size=16)
        {
            string ext=System.IO.Path.GetExtension(name??"").ToLowerInvariant();
            string badge=null,ink="#62676D",line=null,type="文件";
            switch(ext)
            {
                case ".doc":case ".docx":case ".docm":case ".dotx":case ".rtf":
                    badge="W";ink="#2165C5";type="Word 文档";break;
                case ".xlsx":case ".xls":case ".xlsm":case ".xlsb":case ".csv":case ".tsv":
                    badge="X";ink="#148452";type="电子表格";break;
                case ".ppt":case ".pptx":case ".pptm":
                    badge="P";ink="#CF5329";type="演示文稿";break;
                case ".json":case ".jsonc":case ".jsonl":
                    type="JSON";line="M6,2 C2,2 6,9 1.7,9 C6,9 2,16 6,16 M12,2 C16,2 12,9 16.3,9 C12,9 16,16 12,16";break;
                case ".pdf":type="PDF";badge="PDF";ink="#CC3632";break;
                case ".zip":case ".7z":case ".rar":case ".gz":case ".tar":
                    type="压缩包";ink="#A87821";line="M2,3 H16 V6 H2 Z M3.5,6 V15 H14.5 V6 M7,9 H11";break;
                case ".png":case ".gif":case ".webp":case ".jpg":case ".jpeg":case ".svg":case ".bmp":case ".tif":case ".tiff":
                    type="图像";ink="#8361AB";line="M2,2.5 H16 V15.5 H2 Z M2,13 L6,9 L9,12 L12,8 L16,12 M6,6 A1,1 0 1 1 5.99,6";break;
                case ".mp4":case ".avi":case ".webm":case ".mov":case ".mkv":case ".wmv":
                    type="视频";ink="#8C58B6";line="M2,4 H12 V14 H2 Z M12,7 L16,5 V13 L12,11";break;
                case ".mp3":case ".wav":case ".flac":case ".ogg":
                    type="音频";line="M6,13 V4 L15,2 V12 M6,13 A2,2 0 1 1 5.99,13 M15,12 A2,2 0 1 1 14.99,12";break;
                case ".md":case ".mdx":type="Markdown";line="M1,4 H17 V14 H1 Z M4,11 V7 L6,9.5 L8,7 V11 M12.5,7 V11 M11,9.5 L12.5,11 L14,9.5";break;
                case ".txt":case ".log":type="文本";line="M3,2 H15 V16 H3 Z M6,6 H12 M6,9 H12 M6,12 H10";break;
                case ".vue":case ".cs":case ".js":case ".ts":case ".tsx":case ".jsx":case ".html":case ".xml":
                case ".xaml":case ".py":case ".java":case ".css":case ".scss":case ".sql":case ".c":case ".cpp":
                    type="代码";line="M5,5 L1,9 L5,13 M13,5 L17,9 L13,13 M11,3 L7,15";break;
                default:line="M3.5,3 Q3.5,1.5 5,1.5 H10.5 L15,6 V15 Q15,16.5 13.5,16.5 H5 Q3.5,16.5 3.5,15 Z M10,2 V6.5 H14.5";break;
            }
            var canvas=new Grid{Width=18,Height=18,IsHitTestVisible=false};
            if(badge==null)canvas.Children.Add(Line(line,ink));
            else canvas.Children.Add(new Border{CornerRadius=new CornerRadius(3),Background=ColorOf(ink),Margin=new Thickness(0,1,0,1),
                Child=new TextBlock{Text=badge,FontFamily=new FontFamily("Segoe UI"),FontWeight=FontWeights.Bold,FontSize=badge.Length==1?12:7.7,
                    Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}});
            var view=new Viewbox{Child=canvas,Width=size,Height=size,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center};
            System.Windows.Automation.AutomationProperties.SetName(view,type);
            return view;
        }
    }
}
