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
                case ".json":case ".jsonc":case ".jsonl":case ".json5":
                    ink="#AD7800";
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
                case ".md":case ".mdx":type="Markdown";ink="#2666A6";line="M1,4 H17 V14 H1 Z M4,11 V7 L6,9.5 L8,7 V11 M12.5,7 V11 M11,9.5 L12.5,11 L14,9.5";break;
                case ".txt":case ".log":type="文本";line="M3,2 H15 V16 H3 Z M6,6 H12 M6,9 H12 M6,12 H10";break;
                case ".vue":type="Vue";break;
                case ".js":case ".cjs":case ".mjs":type="JavaScript";badge="JS";ink="#F4D343";break;
                case ".ts":case ".mts":case ".cts":type="TypeScript";badge="TS";ink="#3178C6";break;
                case ".tsx":case ".jsx":type="React";ink="#138CB8";
                    line="M1,9 A8,3 0 1 1 17,9 A8,3 0 1 1 1,9 M5,2.07 A8,3 60 1 1 13,15.93 A8,3 60 1 1 5,2.07 M5,15.93 A8,3 -60 1 1 13,2.07 A8,3 -60 1 1 5,15.93 M8,9 A1,1 0 1 0 10,9 A1,1 0 1 0 8,9";break;
                case ".cs":case ".csproj":type="C#";badge="C#";ink="#7548BC";break;
                case ".py":case ".pyw":type="Python";badge="Py";ink="#366996";break;
                case ".java":type="Java";ink="#C5522D";line="M2,8 H13 V11 Q13,15 8,15 H7 Q3,15 3,11 L2,8 M13,8 H15 Q18,9 16,11 L13,12 M8,6 Q5,4 9,1 M2,17 H14";break;
                case ".css":case ".scss":case ".less":case ".sass":type="样式表";ink=ext==".css"?"#236FC0":"#BD4880";line="M7.5,2 L5,16 M13,2 L10.5,16 M3,6 H16 M2,12 H15";break;
                case ".html":case ".htm":ink="#E2612E";type="HTML";line="M6,4 L1,9 L6,14 M12,4 L17,9 L12,14";break;
                case ".ps1":case ".sh":case ".cmd":case ".bat":type="命令脚本";ink="#2871B9";line="M1,3 H17 V15 H1 Z M4,6 L7,9 L4,12 M9,12 H13";break;
                case ".xml":case ".xaml":ink="#DF8138";type="XML";line="M5,5 L1,9 L5,13 M13,5 L17,9 L13,13 M11,3 L7,15";break;
                case ".yml":case ".yaml":case ".ini":case ".toml":case ".config":type="配置";ink="#568698";line="M2,5 H5 M9,5 H16 M2,13 H9 M13,13 H16 M5,5 A2,2 0 1 1 9,5 A2,2 0 1 1 5,5 M9,13 A2,2 0 1 1 13,13 A2,2 0 1 1 9,13";break;
                case ".sql":case ".sqlite":case ".db":type="数据库";ink="#398A95";line="M2.5,4 A6.5,2.5 0 1 1 15.5,4 A6.5,2.5 0 1 1 2.5,4 V14 C2.5,17 15.5,17 15.5,14 V4 M2.5,9 C2.5,12 15.5,12 15.5,9";break;
                case ".go":case ".rs":case ".php":case ".kt":case ".c":case ".h":case ".cpp":case ".hpp":
                    type="代码";line="M5,5 L1,9 L5,13 M13,5 L17,9 L13,13 M11,3 L7,15";break;
                default:line="M3.5,3 Q3.5,1.5 5,1.5 H10.5 L15,6 V15 Q15,16.5 13.5,16.5 H5 Q3.5,16.5 3.5,15 Z M10,2 V6.5 H14.5";break;
            }
            var canvas=new Grid{Width=18,Height=18,IsHitTestVisible=false};
            if(ext==".vue")
            {
                canvas.Children.Add(new Glyph{Data=Geometry.Parse("M0,2 H4.2 L9,10.2 L13.8,2 H18 L9,17 Z"),Fill=ColorOf("#36B582")});
                canvas.Children.Add(new Glyph{Data=Geometry.Parse("M4.2,2 H7.1 L9,5.3 L10.9,2 H13.8 L9,10.2 Z"),Fill=ColorOf("#32495E")});
            }
            else if(badge==null)canvas.Children.Add(Line(line,ink));
            else canvas.Children.Add(new Border{CornerRadius=new CornerRadius(3),Background=ColorOf(ink),Margin=new Thickness(0,1,0,1),
                Child=new TextBlock{Text=badge,FontFamily=new FontFamily("Segoe UI"),FontWeight=FontWeights.Bold,FontSize=badge.Length==1?12:badge.Length==2?10:7.7,
                    Foreground=badge=="JS"?Brushes.Black:Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}});
            var view=new Viewbox{Child=canvas,Width=size,Height=size,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center};
            System.Windows.Automation.AutomationProperties.SetName(view,type);
            return view;
        }
    }
}
