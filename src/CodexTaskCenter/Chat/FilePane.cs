using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        bool fileOpen,fileWide;
        int fileSequence;
        GridLength chatSize=new GridLength(1,GridUnitType.Star),fileSize=new GridLength(1.2,GridUnitType.Star);
        internal static string LocalFile(string name,string baseDir)
        {
            try
            {
                if(String.IsNullOrWhiteSpace(name))return null;
                name=Store.Normalize(name);
                if(!Path.IsPathRooted(name))name=Path.Combine(baseDir,name);
                if(!Regex.IsMatch(name,@"^[a-zA-Z]:[\\/][^:""\x00-\x1F]+$"))return null;
                name=Path.GetFullPath(name);
                if(new DriveInfo(name.Substring(0,1)).DriveType!=DriveType.Fixed)return null;
                return name;
            }
            catch(Exception){return null;}
        }
        internal static void Locate(string path)
        {
            if(path==null || LocalFile(path,null)==null || !File.Exists(path))throw new IOException("找不到本地文件。");
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"/select,\""+path+"\""){UseShellExecute=false});
        }
        async void CopyText(string text,Button button)
        {
            try{Clipboard.SetText(text);button.Content="\uE73E";await Task.Delay(1300);button.Content="\uE8C8";}
            catch(Exception ex){Say(ex.Message);}
        }
        void SetupFiles()
        {
            var content=Get<TextBox>("SourceText");
            content.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((s,e)=>Get<TextBox>("LineNumbers").ScrollToVerticalOffset(e.VerticalOffset)));
            Btn("CopyCode").Click+=(s,e)=>CopyText(content.Text,Btn("CopyCode"));
            Btn("LocateCode").Click+=(s,e)=>{try{Locate(content.Tag as string);}catch(Exception ex){Say(ex.Message);}};
            SetupTabs();
            Btn("SourceExpand").Click+=(s,e)=>{fileWide=!fileWide;LayoutFiles();};
            Get<GridSplitter>("SourceGrip").DragStarted+=(s,e)=>StartSplit();
            Get<GridSplitter>("SourceGrip").DragCompleted+=(s,e)=>{
                EndSplit();
                var cols=Get<Grid>("Split").ColumnDefinitions;chatSize=cols[0].Width;fileSize=cols[2].Width;
            };
            Root.SizeChanged+=(s,e)=>{if(fileOpen && (e.PreviousSize.Width<665)!=(e.NewSize.Width<665))LayoutFiles();};
            Root.PreviewKeyDown+=(s,e)=>{
                if(fileOpen && e.Key==Key.Escape && cancelInline==null){e.Handled=true;Btn("SourceClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            };
        }
        void LayoutFiles()
        {
            // 工单详情已占左侧，右侧所有工具与对话共用同一块区域。
            bool jira=ticket!=null;
            bool wide=fileOpen && (jira || isSideChat || fileWide || Root.ActualWidth<665);
            var tabBar=Get<Border>("TabBar");
            tabBar.Visibility=jira || fileOpen?Visibility.Visible:Visibility.Collapsed;
            Grid.SetColumn(tabBar,jira?0:2);
            Grid.SetColumnSpan(tabBar,jira?3:1);
            var main=Get<DockPanel>("MainChat");
            Grid.SetRow(main,jira?1:0);
            Grid.SetRowSpan(main,jira?1:2);
            Btn("IssueTab").Visibility=jira?Visibility.Visible:Visibility.Collapsed;
            Btn("IssueTab").Background=fileOpen?System.Windows.Media.Brushes.Transparent:Shade(240);
            Btn("IssueTab").Foreground=fileOpen?Shade(98):Shade(35);
            Btn("SourceClose").Visibility=jira?Visibility.Collapsed:Visibility.Visible;
            var cols=Get<Grid>("Split").ColumnDefinitions;
            cols[0].MinWidth=fileOpen && !wide?315:0;
            cols[2].MinWidth=fileOpen && !wide?300:0;
            cols[0].Width=wide?new GridLength(0):chatSize;
            cols[2].Width=fileOpen?fileSize:new GridLength(0);
            Get<DockPanel>("MainChat").Visibility=wide?Visibility.Collapsed:Visibility.Visible;
            Get<DockPanel>("SourcePane").Visibility=fileOpen?Visibility.Visible:Visibility.Collapsed;
            Get<GridSplitter>("SourceGrip").Visibility=fileOpen && !wide?Visibility.Visible:Visibility.Collapsed;
            Btn("SourceExpand").Visibility=jira || isSideChat || Root.ActualWidth<665?Visibility.Collapsed:Visibility.Visible;
            Get<System.Windows.Shapes.Path>("ExpandIcon").Data=System.Windows.Media.Geometry.Parse(wide?"M2,7 H7 V2 M10,15 V10 H15":"M2,7 V2 H7 M10,15 H15 V10");
            Btn("SourceExpand").ToolTip=wide?"还原分栏":"展开右侧区域";
            Btn("PaneToggle").Visibility=jira || fileOpen || isSideChat?Visibility.Collapsed:Visibility.Visible;
        }
        internal async Task OpenFile(string path,string name)
        {
            if(path!=null && Regex.IsMatch(path,@"(?i)\.(png|jpe?g|gif|bmp|webp|tiff?)$"))
            {
                try
                {
                    var image=await Task.Run(()=>ChatImages.Decode(path,int.MaxValue));
                    if(!closed)ChatImages.Open(image,null,name,path,to=>File.Copy(path,to,true));
                }
                catch(Exception ex){if(!closed)SideHint("无法预览图片。"+ex.Message);}
                return;
            }
            var tab=sideTabs.FirstOrDefault(t=>t.Kind==PageType.File && String.Equals(t.Path,path,StringComparison.OrdinalIgnoreCase));
            if(tab==null)tab=AddSideTab(PageType.File,name,path);
            ShowSideTab(tab);
            await LoadFile(tab);
        }
        async Task LoadFile(SideTab tab)
        {
            int seq=++fileSequence;
            var path=tab.Path;
            var address=Get<TextBlock>("SourcePath");address.Text=path??tab.Title.Text;address.ToolTip=path;
            var content=Get<TextBox>("SourceText");var numbers=Get<TextBox>("LineNumbers");
            numbers.Clear();content.Text="正在打开…";content.Tag=path;
            Btn("CopyCode").IsEnabled=Btn("LocateCode").IsEnabled=false;
            try
            {
                var value=await Task.Run(()=>{
                    if(path==null || !File.Exists(path))throw new IOException("找不到原文件，可能已移动或删除。");
                    if(new FileInfo(path).Length>8388608)throw new IOException("文件较大，请在文件夹中打开。");
                    using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                    using(var reader=new StreamReader(stream,new UTF8Encoding(false,true),true))
                    {
                        var body=reader.ReadToEnd();
                        if(body.Contains('\0'))throw new IOException("无法预览二进制文件。");
                        return body;
                    }
                });
                if(seq!=fileSequence || closed)return;
                content.Text=value;
                numbers.Text=String.Join("\n",Enumerable.Range(1,1+value.Count(c=>c=='\n')));
                content.ScrollToVerticalOffset(tab.Offset);content.ScrollToHorizontalOffset(tab.Horizontal);numbers.ScrollToVerticalOffset(tab.Offset);
                Btn("CopyCode").IsEnabled=true;
            }
            catch(Exception ex){if(seq==fileSequence)content.Text=ex.Message;}
            if(seq==fileSequence)Btn("LocateCode").IsEnabled=path!=null && File.Exists(path);
        }
    }
}
