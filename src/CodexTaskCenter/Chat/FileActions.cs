using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.AvalonEdit.Search;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        EditorFind fileSearchPanel;
        double fileNameWidth;
        static readonly Lazy<List<FileApp>> fileApps=new Lazy<List<FileApp>>(FileApp.Installed);
        static FileApp preferredApp;

        internal sealed class FileApp
        {
            public string Name,Exe;
            ImageSource icon;
            string associated;
            bool choose;
            [DllImport("shlwapi.dll",CharSet=CharSet.Unicode)]
            static extern int AssocQueryString(uint flags,uint kind,string ext,string verb,StringBuilder result,ref uint length);
            [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
            static extern IntPtr SHGetFileInfo(string path,uint attrs,out ShellInfo info,uint size,uint flags);
            [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
            struct ShellInfo
            {
                public IntPtr Handle;
                public int Index;
                public uint Attributes;
                [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Display;
                [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string Type;
            }
            [DllImport("user32.dll")]
            static extern bool DestroyIcon(IntPtr handle);
            static string Association(string ext,uint kind)
            {
                var buffer=new StringBuilder(2048);
                uint count=(uint)buffer.Capacity;
                return AssocQueryString(0,kind,ext,"open",buffer,ref count)==0?buffer.ToString():null;
            }
            public static FileApp Default(string path)
            {
                string ext=Path.GetExtension(path??"").ToLowerInvariant();
                if(System.Text.RegularExpressions.Regex.IsMatch(ext,@"^\.(js|cjs|mjs|ts|mts|cts|py|ps1|sh|cmd|bat|vbs)\z"))
                {
                    string handler=Association(ext,2);
                    var editor=fileApps.Value.FirstOrDefault(a=>a.Name!="Terminal" && a.Name!="Git Bash" && String.Equals(a.Exe,handler,StringComparison.OrdinalIgnoreCase));
                    if(editor!=null)return editor;
                }
                // 只查询扩展名，绝不通过文件关联直接执行脚本、程序或快捷方式。
                if(!System.Text.RegularExpressions.Regex.IsMatch(ext,@"^\.(txt|md|log|xml|json|yaml|yml|css|vue|tsx|jsx|cs|java|cpp|c|h|rs|go|ini|toml|sql|png|jpe?g|gif|bmp|webp|tiff?|pdf|docx?|xlsx?|pptx?)\z"))
                    return new FileApp{Name="选择打开方式…",choose=true};
                string name=Association(ext,4),exe=Association(ext,2);
                if(String.IsNullOrWhiteSpace(name) || String.Equals(Path.GetFileName(exe),"OpenWith.exe",StringComparison.OrdinalIgnoreCase))
                    return new FileApp{Name="选择打开方式…",choose=true};
                // 系统关联使用产品全称，菜单与已安装编辑器共用一个显示名，保留原始打开方式。
                if(String.Equals(name.Trim(),"Visual Studio Code",StringComparison.OrdinalIgnoreCase))name="VS Code";
                var app=new FileApp{Name=name,associated=exe};
                bool binary=exe!=null && exe.Length>2 && exe[1]==':' && exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                    !exe.StartsWith(Environment.SystemDirectory+"\\",StringComparison.OrdinalIgnoreCase);
                ShellInfo info;
                // 商店应用可能只提供文件类型图标，按关联类型获取，避免访问用户文件。
                if(SHGetFileInfo(binary?exe:ext,128,out info,(uint)Marshal.SizeOf(typeof(ShellInfo)),binary?0x101u:0x111u)!=IntPtr.Zero && info.Handle!=IntPtr.Zero)
                {
                    try{app.icon=Imaging.CreateBitmapSourceFromHIcon(info.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());app.icon.Freeze();}
                    finally{DestroyIcon(info.Handle);}
                }
                return app;
            }
            internal bool SameProgram(FileApp other)
            {
                return this==other || Name==other.Name || !String.IsNullOrEmpty(associated) && String.Equals(associated,other.Exe,StringComparison.OrdinalIgnoreCase);
            }
            public static List<FileApp> Installed()
            {
                string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string programs=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                var apps=new List<FileApp>();
                Action<string,string> include=(name,path)=>{
                    if(File.Exists(path) && !apps.Any(a=>a.Name==name))apps.Add(new FileApp{Name=name,Exe=path});
                };
                foreach(string root in new[]{Path.Combine(local,"Programs"),programs})
                    include("VS Code",Path.Combine(root,@"Microsoft VS Code\Code.exe"));
                foreach(string root in new[]{Path.Combine(local,"Programs"),programs})
                {
                    include("VS Code Insiders",Path.Combine(root,@"Microsoft VS Code Insiders\Code - Insiders.exe"));
                    include("Cursor",Path.Combine(root,@"cursor\Cursor.exe"));
                    include("Windsurf",Path.Combine(root,@"Windsurf\Windsurf.exe"));
                    include("Antigravity",Path.Combine(root,@"Antigravity\Antigravity.exe"));
                }
                include("Terminal",Path.Combine(local,@"Microsoft\WindowsApps\wt.exe"));
                include("Git Bash",Path.Combine(programs,@"Git\git-bash.exe"));
                include("Android Studio",Path.Combine(programs,@"Android\Android Studio\bin\studio64.exe"));
                foreach(var root in new[]{Path.Combine(programs,"JetBrains"),Path.Combine(local,"Programs")})
                {
                    try
                    {
                        foreach(string folder in Directory.GetDirectories(root,"IntelliJ IDEA*").OrderByDescending(x=>x))
                            include("IntelliJ IDEA",Path.Combine(folder,@"bin\idea64.exe"));
                        foreach(string folder in Directory.GetDirectories(root,"WebStorm*").OrderByDescending(x=>x))
                            include("WebStorm",Path.Combine(folder,@"bin\webstorm64.exe"));
                    }
                    catch(IOException){}
                    catch(UnauthorizedAccessException){}
                }
                return apps;
            }
            public FrameworkElement Icon()
            {
                // WindowsApps 中的 wt.exe 是执行别名，提取到的常常是通用程序图标。
                if(Name=="Terminal")
                {
                    var terminal=new Grid{Width=16,Height=13,VerticalAlignment=VerticalAlignment.Center};
                    terminal.Children.Add(new Border{CornerRadius=new CornerRadius(2),Background=Shade(53)});
                    terminal.Children.Add(new Border{CornerRadius=new CornerRadius(2,2,0,0),Background=Shade(104),Height=3,VerticalAlignment=VerticalAlignment.Top});
                    terminal.Children.Add(new System.Windows.Shapes.Path{Data=Geometry.Parse("M3.5,5.5 L6,8 3.5,10.5 M7.5,10.5 H12"),
                        Stroke=Shade(241),StrokeThickness=1.3,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
                    return terminal;
                }
                if(Exe!=null && icon==null)
                {
                    try
                    {
                        using(var ico=System.Drawing.Icon.ExtractAssociatedIcon(Exe))
                        {
                            if(ico!=null)
                            {
                                icon=Imaging.CreateBitmapSourceFromHIcon(ico.Handle,Int32Rect.Empty,BitmapSizeOptions.FromWidthAndHeight(16,16));
                                icon.Freeze();
                            }
                        }
                    }
                    catch(Exception){}
                }
                if(icon!=null)return new Image{Source=icon,Width=16,Height=16};
                return new TextBlock{Text=Exe==null?"\uE8A7":"\uE756",FontSize=14,FontFamily=new FontFamily("Segoe MDL2 Assets"),Width=16};
            }
            public void Open(string path)
            {
                if(!File.Exists(path))throw new FileNotFoundException("文件已移走或删除。");
                string folder=Path.GetDirectoryName(path);
                if(Exe==null)
                {
                    // 不让脚本、快捷方式等通过系统关联直接执行。
                    if(choose || Default(path).choose)
                        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"OpenWith.exe"),"\""+path+"\""){UseShellExecute=false});
                    else Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
                    return;
                }
                var args=Name=="Terminal"?"-d .":Name=="Git Bash"?"--cd=\""+folder+"\"":"\""+path+"\"";
                Process.Start(new ProcessStartInfo(Exe,args){WorkingDirectory=folder,UseShellExecute=false});
            }
        }
        void LaunchCode(FileApp app,string path)
        {
            try
            {
                app.Open(path);
                preferredApp=app.Exe==null?null:app;
                Get<ContentPresenter>("EditorIcon").Content=app.Icon();
            }
            catch(Exception ex){ChatError(ex,"无法用 "+app.Name+" 打开文件");}
        }
        void ApplicationItems(ItemsControl menu,string path)
        {
            var system=FileApp.Default(path);
            foreach(var app in new[]{system}.Concat(fileApps.Value.Where(a=>!system.SameProgram(a))))
            {
                var row=new StackPanel{Orientation=Orientation.Horizontal};
                row.Children.Add(app.Icon());
                row.Children.Add(new TextBlock{Text=app.Name,Margin=new Thickness(7,0,0,0),VerticalAlignment=VerticalAlignment.Center});
                var item=new MenuItem{Header=row};
                item.Click+=(s,e)=>LaunchCode(app,path);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var locate=new MenuItem{Header="打开所在文件夹"};
            locate.Click+=(s,e)=>{try{Locate(path);}catch(Exception ex){ChatError(ex);}};
            menu.Items.Add(locate);
            var copy=new MenuItem{Header="另存为…"};
            copy.Click+=async(s,e)=>{
                try
                {
                    var picker=new Microsoft.Win32.SaveFileDialog{FileName=Path.GetFileName(path),OverwritePrompt=true};
                    if(picker.ShowDialog(Window.GetWindow(Root))==true && !String.Equals(picker.FileName,path,StringComparison.OrdinalIgnoreCase))
                        await System.Threading.Tasks.Task.Run(()=>File.Copy(path,picker.FileName,true));
                }
                catch(Exception ex){ChatError(ex,"无法另存文件");}
            };
            menu.Items.Add(copy);
            if(Btn("CopyCode").Visibility!=Visibility.Visible)FileCommand(menu,"复制文件内容","CopyCode");
        }
        void FileCommand(ItemsControl menu,string title,string target)
        {
            var button=Btn(target);
            var item=new MenuItem{Header=title,IsEnabled=button.IsEnabled};
            item.Click+=(s,e)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            menu.Items.Add(item);
        }
        ContextMenu CodeApplications(string path,bool more=false)
        {
            var menu=new ContextMenu{PlacementTarget=Btn(more?"CodeMore":"CodeMenu"),Placement=PlacementMode.Bottom,MinWidth=more?115:172,FontSize=12};
            var style=Root.TryFindResource("Flyout") as Style;
            if(style!=null)menu.Style=style;
            if(!more)
            {
                ApplicationItems(menu,path);
                var arrow=Btn("CodeMenu");
                menu.Opened+=(s,e)=>{if(menu.PlacementTarget==arrow)arrow.Background=Shade(242);};
                menu.Closed+=(s,e)=>{if(menu.PlacementTarget==arrow)arrow.ClearValue(Control.BackgroundProperty);};
            }
            else
            {
                FileCommand(menu,Get<TextBlock>("ChangeLabel").Text,"CodeChanges");
                if(Get<Border>("OpenTools").Visibility!=Visibility.Visible)
                {
                    menu.Items.Add(new Separator());
                    ApplicationItems(menu,path);
                }
            }
            return menu;
        }
        void SetupCodeActions()
        {
            var tree=Get<TreeView>("ProjectFiles");
            tree.AddHandler(TreeViewItem.ExpandedEvent,new RoutedEventHandler(TrackLevel));
            tree.AddHandler(TreeViewItem.CollapsedEvent,new RoutedEventHandler(TrackLevel));
            tree.AddHandler(TreeViewItem.SelectedEvent,new RoutedEventHandler(TrackLevel));
            Btn("CodeMore").Click+=(s,e)=>DropMenu.Toggle(CodeApplications(selectedTab.Path,true));
            Btn("OpenCode").Click+=(s,e)=>LaunchCode(preferredApp??FileApp.Default(selectedTab.Path),selectedTab.Path);
            Btn("CodeMenu").Click+=(s,e)=>DropMenu.Toggle(CodeApplications(selectedTab.Path));
            Get<System.Windows.Shapes.Path>("OpenTreeIcon").Data=Geometry.Parse(FileGlyph.FolderShape);
            Btn("OpenTreeEditor").Click+=(s,e)=>LaunchTreeEditor(false);
            Btn("TreeEditorMenu").Click+=(s,e)=>LaunchTreeEditor(true);
            Btn("ExternalEditor").Click+=(s,e)=>{
                var menu=CodeApplications(selectedTab.Path);
                menu.PlacementTarget=Btn("ExternalEditor");
                DropMenu.Toggle(menu);
            };
            Btn("CodeChanges").Click+=(s,e)=>ToggleChanges();
            Btn("TreeToggle").Click+=(s,e)=>{
                selectedTab.Tree=!selectedTab.Tree;
                TreeLayout();
                if(selectedTab.Tree)RefreshProjectTree();
            };
            Btn("RevertSource").Click+=(s,e)=>RevertFile(selectedTab);
            Btn("TreeRefresh").Click+=(s,e)=>{
                var spin=(RotateTransform)Get<FrameworkElement>("TreeRefreshIcon").RenderTransform;
                if(SystemParameters.ClientAreaAnimation)
                    spin.BeginAnimation(RotateTransform.AngleProperty,new System.Windows.Media.Animation.DoubleAnimation(0,360,TimeSpan.FromMilliseconds(520)){
                        EasingFunction=new System.Windows.Media.Animation.QuadraticEase{EasingMode=System.Windows.Media.Animation.EasingMode.EaseInOut},
                        FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop});
                RefreshProjectTree();
            };
            WireWorkspaceSearch();
            Get<DockPanel>("CodeTools").SizeChanged+=(s,e)=>TreeLayout();
            Get<Grid>("AddressSlot").SizeChanged+=(s,e)=>FitAddress();
        }
        static string Shorten(string text,double room,Func<string,double> measure,bool extension)
        {
            if(measure(text)<=room)return text;
            string suffix=extension?Path.GetExtension(text):"";
            if(measure("…"+suffix)>room)suffix="";
            int low=0,high=Math.Min(text.Length-suffix.Length,512);
            while(low<high)
            {
                int next=(low+high+1)/2;
                if(measure(text.Substring(0,next)+"…"+suffix)<=room)low=next;
                else high=next-1;
            }
            if(low>0 && Char.IsHighSurrogate(text[low-1]))low--;
            return text.Substring(0,low)+"…"+suffix;
        }
        void FitAddress()
        {
            var address=Get<TextBlock>("SourcePath");
            var parts=address.Tag as string[];
            if(parts==null || parts.Length==0)return;
            double room=Math.Max(0,Get<Grid>("AddressSlot").ActualWidth-29);
            var probe=new TextBlock{FontFamily=address.FontFamily,FontSize=address.FontSize,FontWeight=FontWeights.SemiBold};
            Func<string,double> measure=text=>{
                probe.Text=text;
                probe.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                return probe.DesiredSize.Width;
            };
            string name=Shorten(parts.Last(),room,measure,true);
            room-=measure(name);
            probe.FontWeight=FontWeights.Normal;
            const string sep="  /  ";
            string prefix="";
            // 文件名优先。保留离文件最近的父目录，只缩短当前最左一级。
            for(int i=parts.Length-2;i>=0;i--)
            {
                string more=i>0?"…"+sep:"";
                string tail=sep+prefix;
                if(measure(more+parts[i]+tail)<=room){prefix=parts[i]+tail;continue;}
                string part=Shorten(parts[i],room-measure(more+tail),measure,false);
                if(part.Length>4)prefix=more+part+tail;
                else if(measure("…"+tail)<=room)prefix="…"+tail;
                break;
            }
            address.Inlines.Clear();
            if(prefix!="")address.Inlines.Add(new Run(prefix));
            address.Inlines.Add(new Run(name){FontWeight=FontWeights.SemiBold,Foreground=Shade(42)});
        }
        void CodeAddress(SideTab tab,bool refresh)
        {
            if(tab.TreeRoot==null)tab.TreeRoot=dir;
            var address=Get<TextBlock>("SourcePath");
            var path=tab.Path??tab.TreeRoot;
            var root=tab.TreeRoot.TrimEnd('\\')+"\\";
            string relative=path.StartsWith(root,StringComparison.OrdinalIgnoreCase)?path.Substring(root.Length):path;
            address.Tag=relative.TrimEnd('\\').Split('\\');
            var probe=new TextBlock{Text=((string[])address.Tag).Last(),FontFamily=address.FontFamily,FontSize=address.FontSize,FontWeight=FontWeights.SemiBold};
            probe.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            fileNameWidth=probe.DesiredSize.Width;
            FitAddress();
            address.ToolTip=path;
            Get<TextBlock>("ChangeLabel").Text=tab.Changes?"查看文件":"显示更改";
            System.Windows.Automation.AutomationProperties.SetName(Btn("CodeChanges"),Get<TextBlock>("ChangeLabel").Text);
            if(tab.Path!=null)Get<ContentPresenter>("EditorIcon").Content=(preferredApp??FileApp.Default(tab.Path)).Icon();
            Get<Border>("OpenTools").Visibility=Get<Border>("ChangeTools").Visibility=tab.Path==null?Visibility.Collapsed:Visibility.Visible;
            Get<Border>("FileActions").Visibility=Visibility.Collapsed;
            Get<StackPanel>("TreeWelcome").Visibility=tab.Path==null?Visibility.Visible:Visibility.Collapsed;
            Get<Border>("SourceView").Visibility=tab.Path==null?Visibility.Collapsed:Visibility.Visible;
            TreeLayout();
            if(tab.Tree && refresh)RefreshProjectTree();
        }
    }
}
