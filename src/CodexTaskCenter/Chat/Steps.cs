using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed class StepData
    {
        public string Status,Command,Directory,Duration,Exit,Output;
        public Func<string> Read;
        public readonly List<FileStep> Files=new List<FileStep>();
        internal StepData(Map item)
        {
            Command=Conversation.Str(item,"command");
            Directory=Conversation.Str(item,"cwd");
            Output=Conversation.Str(item,"aggregatedOutput");
            Status=Conversation.Str(item,"status");
            Exit=Conversation.Str(item,"exitCode");
            double ms;
            if(double.TryParse(Conversation.Str(item,"durationMs"),out ms))Duration=Math.Max(.1,ms/1000).ToString("0.#")+"s";
            foreach(var part in SharedServer.Rows(item,"commandActions").Where(x=>Conversation.Str(x,"type")=="read"))
            {
                string path=Conversation.Str(part,"path");
                if(path=="")path=Conversation.Str(part,"name");
                if(path!="" && !Files.Any(x=>x.Path==path))Files.Add(new FileStep(path,"read",""));
            }
            foreach(var part in SharedServer.Rows(item,"changes"))
            {
                string path=Conversation.Str(part,"path"),kind=Conversation.Str(Conversation.Obj(part,"kind"),"type");
                if(path!="")Files.Add(new FileStep(path,kind,Conversation.Str(part,"diff")));
            }
        }
        public static StepData FromHistory(string value,string thread,long ordinal,string home)
        {
            try
            {
                var data=new StepData(new JavaScriptSerializer{MaxJsonLength=int.MaxValue}.Deserialize<Map>(value));
                if(data.Command!="")data.Read=()=>{
                    string result="";
                    using(var reader=new Reader(Path.Combine(home,"thread_history_1.sqlite")))
                        reader.Query("SELECT json_extract(item_json,'$.aggregatedOutput') FROM thread_items WHERE thread_id='"+Guid.Parse(thread).ToString("D")+"' AND rollout_ordinal="+ordinal+" AND item_type='commandExecution'",r=>result=r(0));
                    return result;
                };
                return data;
            }
            catch(ArgumentException){return null;}
            catch(InvalidOperationException){return null;}
        }
    }

    sealed class FileStep
    {
        public readonly string Path,Kind,Diff;
        public int Added,Deleted;
        public FileStep(string path,string kind,string diff)
        {
            Path=path;Kind=kind;Diff=diff??"";
            foreach(var line in Lines())
            {
                if(line.Item1=='+')Added++;
                if(line.Item1=='-')Deleted++;
            }
        }
        public IEnumerable<Tuple<char,string,string>> Lines()
        {
            bool full=Kind=="add" || Kind=="delete",hunk=false;
            int old=1,next=1;
            using(var reader=new StringReader(Diff))
            {
                string line;
                while((line=reader.ReadLine())!=null)
                {
                    if(full)
                    {
                        yield return Tuple.Create(Kind=="add"?'+':'-',(next++).ToString(),line);continue;
                    }
                    if(line.StartsWith("@@"))
                    {
                        var match=Regex.Match(line,@"^@@ -(\d+)(?:,\d+)? \+(\d+)");
                        if(match.Success){int.TryParse(match.Groups[1].Value,out old);int.TryParse(match.Groups[2].Value,out next);}
                        if(hunk)yield return Tuple.Create('…',"","⋯");
                        hunk=true;continue;
                    }
                    if(!hunk && (line.StartsWith("--- ") || line.StartsWith("+++ ") || line.StartsWith("diff ") || line.StartsWith("index ")))continue;
                    if(line.StartsWith("\\"))continue;
                    char mark=line.Length>0?line[0]:' ';
                    if(mark!='-' && mark!='+' && mark!=' ')continue;
                    int number=mark=='-'?old:next;
                    if(mark!='-')next++;
                    if(mark!='+')old++;
                    yield return Tuple.Create(mark,number.ToString(),line.Length==0?"":line.Substring(1));
                }
            }
        }
    }

    sealed partial class ChatView
    {
        void WatchSteps(Conversation chat,string prefix)
        {
            if(prefix=="")chat.PreviewReady=uri=>{if(chat==conversation)OpenGeneratedPreview(uri);};
            chat.StepReceived=(id,label,data)=>{
                if(prefix=="" && chat==conversation)RecordTree(data);
                Add("步骤",prefix+id,label,true,null,null,data);
            };
            chat.OutputReceived=(id,chunk)=>{
                MessageBlock item;
                if(!messages.TryGetValue(prefix+id,out item) || item.Data==null)return;
                if(item.Buffer==null)item.Buffer=new StringBuilder();
                item.Buffer.Append(chunk);
                if(item.ConsoleBox==null)return;
                if(!item.ConsoleBox.IsVisible){item.ConsoleDirty=true;return;}
                bool bottom=item.ConsoleBox.ExtentHeight-item.ConsoleBox.VerticalOffset-item.ConsoleBox.ViewportHeight<24;
                item.ConsoleBox.AppendText(Plain(chunk));
                if(bottom)item.ConsoleBox.ScrollToEnd();
            };
        }
        static string Plain(string s){return Regex.Replace(s??"", @"\x1B\[[0-9;?]*[ -/]*[@-~]","");}
        static TextBlock Caption(string value,double size=12)
        {
            return new TextBlock{Text=value,FontSize=size,Foreground=Shade(136),VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        }
        static TextBlock Glyph(string value,double size=12)
        {
            var b=Caption(value,size);b.FontFamily=new FontFamily("Segoe MDL2 Assets");b.Width=22;return b;
        }
        static Button Flat(FrameworkElement child,string title)
        {
            var b=new Button{Content=child,Padding=new Thickness(0),Margin=new Thickness(0),Height=32,HorizontalContentAlignment=HorizontalAlignment.Stretch};
            System.Windows.Automation.AutomationProperties.SetName(b,title);
            b.Template=new ControlTemplate(typeof(Button)){VisualTree=new FrameworkElementFactory(typeof(ContentPresenter))};
            return b;
        }
        void RenderStep(MessageBlock block,StepData data,string label)
        {
            var host=block.Detail;
            bool reopen=block.Shell!=null && block.Shell.Visibility==Visibility.Visible;
            host.Children.Clear();
            if(data==null || (data.Command=="" && data.Files.Count==0)){host.Children.Add(block.Step);return;}
            foreach(var file in data.Files)FileRow(host,file,data);
            if(data.Command=="")return;
            var row=new DockPanel{Background=Brushes.Transparent};
            var arrow=new System.Windows.Shapes.Path{Style=(Style)Root.FindResource("FoldIcon"),Margin=new Thickness(5,0,5,0)};
            DockPanel.SetDock(arrow,Dock.Right);row.Children.Add(arrow);
            var terminal=TerminalGlyph();
            terminal.Stroke=Shade(135);
            row.Children.Add(terminal);
            bool live=label.EndsWith("执行中");
            string command=data.Command.Trim(),prefix=live?"正在执行 ":data.Status=="interrupted"?"已停止 ":data.Duration!=null?"已在 "+data.Duration+" 内运行 ":"已运行 ";
            var shortCommand=Regex.Replace(command,@"^.*?\\(?:pwsh|powershell)\.exe['""]?\s+-Command\s+", "",RegexOptions.IgnoreCase);
            var title=Caption(prefix+shortCommand.Replace("\r"," ").Replace("\n"," "));
            row.Children.Add(title);
            var button=Flat(row,"查看命令详情");
            button.MouseEnter+=(s,e)=>title.Foreground=Shade(47);
            button.MouseLeave+=(s,e)=>title.Foreground=Shade(136);
            host.Children.Add(button);
            var content=new DockPanel{LastChildFill=true};
            var shell=new Border{Background=Shade(244),BorderBrush=Shade(222),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(9,6,9,6),
                Margin=new Thickness(0,1,4,6),Visibility=Visibility.Collapsed,Child=content};
            host.Children.Add(shell);block.Shell=shell;
            var head=Caption("Shell");head.Foreground=Shade(83);head.ToolTip=data.Directory;DockPanel.SetDock(head,Dock.Top);content.Children.Add(head);
            bool ok=data.Status=="completed" && (data.Exit=="" || data.Exit=="0");
            var state=Caption(live?"运行中…":ok?"✓ 成功":data.Status=="declined"?"已拒绝":data.Exit!=""?"退出码 "+data.Exit:"未成功");
            state.HorizontalAlignment=HorizontalAlignment.Right;DockPanel.SetDock(state,Dock.Bottom);content.Children.Add(state);
            var box=new TextBox{Style=null,Background=Brushes.Transparent,BorderThickness=new Thickness(0),IsReadOnly=true,IsUndoEnabled=false,
                MaxHeight=215,MinHeight=45,FontFamily=new FontFamily("Consolas, Microsoft YaHei UI"),Foreground=Shade(80),FontSize=12,Padding=new Thickness(0,7,0,5),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,TextWrapping=TextWrapping.NoWrap};
            content.Children.Add(box);block.ConsoleBox=null;
            box.IsVisibleChanged+=(s,e)=>{
                if(!box.IsVisible || !block.ConsoleDirty || block.ConsoleBox!=box || block.Buffer==null)return;
                block.ConsoleDirty=false;
                box.Text="$ "+command+"\n\n"+Plain(block.Buffer.ToString());box.ScrollToEnd();
            };
            Action toggle=async()=>{
                bool opening=shell.Visibility==Visibility.Collapsed;
                shell.Visibility=opening?Visibility.Visible:Visibility.Collapsed;arrow.RenderTransform=new RotateTransform(opening?90:0);
                if(!opening || block.ConsoleBox!=null)return;
                block.ConsoleBox=box;block.ConsoleDirty=false;
                string output=data.Output!=""?data.Output:block.Buffer==null?"":block.Buffer.ToString();
                box.Text="$ "+command+"\n\n"+Plain(output);
                if(data.Read!=null)
                {
                    try{box.AppendText(Plain(await Task.Run(data.Read)));}
                    catch(Exception){box.AppendText("无法读取本次输出。");}
                }
                box.ScrollToHome();
            };
            button.Click+=(s,e)=>toggle();
            if(reopen)toggle();
        }
        void FileRow(StackPanel host,FileStep file,StepData data)
        {
            bool read=file.Kind=="read";
            string path=file.Path, name=path.Replace('\\','/').Split('/').Last();
            var line=new DockPanel{Background=Brushes.Transparent};
            var link=new DockPanel{Background=Brushes.Transparent,HorizontalAlignment=HorizontalAlignment.Left};
            var label=Caption((data.Status=="interrupted"?"已停止":data.Status=="failed"?"操作失败":data.Status=="inProgress"?(read?"正在读取":"正在编辑"):(read?"已读取":"已编辑"))+" ");
            if(read)link.Children.Add(Glyph("\uE82D",13));
            else link.Children.Add(new Border{Child=ActionIcons.Icon(ActionIcons.Edit,label.Foreground),Margin=new Thickness(0,0,6,0)});
            link.Children.Add(label);
            var title=Caption(name);title.MaxWidth=260;
            title.TextDecorations=new TextDecorationCollection{new TextDecoration{Location=TextDecorationLocation.Underline,Pen=new Pen(Shade(131),1){DashStyle=DashStyles.Dot}}};
            link.Children.Add(title);
            var button=Flat(link,"预览 "+name);
            string normalized=LocalFile(path,String.IsNullOrEmpty(data.Directory)?dir:data.Directory);
            button.ToolTip=new ToolTip{Content=new TextBlock{Text=normalized??path,TextWrapping=TextWrapping.Wrap,FontFamily=new FontFamily("Consolas"),MaxWidth=360,Foreground=Brushes.White},
                Background=Shade(28),Padding=new Thickness(10,7,10,7),BorderThickness=new Thickness(0)};
            button.Click+=async(s,e)=>await OpenFile(normalized,name);
            line.Children.Add(button);host.Children.Add(line);
            line.MouseEnter+=(s,e)=>{label.Foreground=Shade(51);title.Foreground=Shade(66);};
            line.MouseLeave+=(s,e)=>{label.Foreground=title.Foreground=Shade(136);};
            if(read || file.Diff=="")return;
            var stats=new StackPanel{Orientation=Orientation.Horizontal,Background=Brushes.Transparent,Margin=new Thickness(5,0,0,0)};
            var plus=Caption("+"+file.Added);var minus=Caption(" -"+file.Deleted);var arrow=new System.Windows.Shapes.Path{Style=(Style)Root.FindResource("FoldIcon")};arrow.Margin=new Thickness(6,0,0,0);arrow.Opacity=0;
            stats.Children.Add(plus);stats.Children.Add(minus);stats.Children.Add(arrow);
            var expand=Flat(stats,"查看 "+name+" 的修改");expand.HorizontalAlignment=HorizontalAlignment.Left;
            line.Children.Add(expand);
            var preview=new Border{Visibility=Visibility.Collapsed,CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1),Margin=new Thickness(0,0,3,7),BorderBrush=Shade(229)};
            host.Children.Add(preview);
            Action color=()=>{
                bool on=expand.IsMouseOver || expand.IsKeyboardFocusWithin || preview.Visibility==Visibility.Visible;
                plus.Foreground=on?Brushes.SeaGreen:Shade(135);minus.Foreground=on?Brushes.Crimson:Shade(135);
                arrow.Opacity=on?1:0;
            };
            expand.MouseEnter+=(s,e)=>color();expand.MouseLeave+=(s,e)=>color();expand.IsKeyboardFocusWithinChanged+=(s,e)=>color();
            expand.Click+=(s,e)=>{
                if(preview.Child==null)preview.Child=DiffView(file,name);
                bool open=preview.Visibility==Visibility.Collapsed;
                preview.Visibility=open?Visibility.Visible:Visibility.Collapsed;
                arrow.RenderTransform=new RotateTransform(open?90:0);color();
            };
        }
        FrameworkElement DiffView(FileStep file,string name)
        {
            var dock=new DockPanel();
            var header=new DockPanel{Background=Shade(248),Height=29};
            var copy=new Button{Content=ActionIcons.Copy(Shade(95)),ToolTip="复制差异",Foreground=Shade(95),Style=(Style)Root.FindResource("TranscriptIcon")};
            copy.Click+=(s,e)=>{
                try{Clipboard.SetText(file.Diff);TranscriptCopied(copy);}
                catch(Exception ex){ChatError(ex,"无法复制差异");}
            };
            DockPanel.SetDock(copy,Dock.Right);header.Children.Add(copy);
            var headerName=Caption(name+"   +"+file.Added+"  -"+file.Deleted);headerName.Margin=new Thickness(10,0,0,0);
            header.Children.Add(headerName);DockPanel.SetDock(header,Dock.Top);dock.Children.Add(header);
            var rows=new StackPanel();
            foreach(var line in file.Lines())
            {
                bool add=line.Item1=='+',remove=line.Item1=='-';
                var text=new TextBlock{Text=line.Item2.PadLeft(5)+"   "+line.Item1+" "+line.Item3,FontFamily=new FontFamily("Consolas, Microsoft YaHei UI"),
                    Foreground=new SolidColorBrush(Color.FromRgb(33,53,87)),FontSize=12,Padding=new Thickness(5,3,12,3)};
                rows.Children.Add(new Border{BorderThickness=new Thickness(3,0,0,0),BorderBrush=add?Brushes.SeaGreen:remove?Brushes.Firebrick:Brushes.Transparent,
                    Background=add?Brushes.Honeydew:remove?Brushes.MistyRose:Brushes.White,Child=text});
            }
            dock.Children.Add(new MessageScrollViewer{MaxHeight=240,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Content=rows});
            return dock;
        }
    }
}
