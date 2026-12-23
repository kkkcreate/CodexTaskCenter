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
            Btn("SourceClose").Click+=(s,e)=>{fileOpen=false;fileWide=false;fileSequence++;content.Clear();Get<TextBox>("LineNumbers").Clear();LayoutFiles();};
            Btn("SourceExpand").Click+=(s,e)=>{fileWide=!fileWide;LayoutFiles();};
            Get<GridSplitter>("SourceGrip").DragCompleted+=(s,e)=>{
                var cols=Get<Grid>("Split").ColumnDefinitions;chatSize=cols[0].Width;fileSize=cols[2].Width;
            };
            Root.SizeChanged+=(s,e)=>{if(fileOpen)LayoutFiles();};
            Root.PreviewKeyDown+=(s,e)=>{
                if(fileOpen && e.Key==Key.Escape && cancelInline==null){e.Handled=true;Btn("SourceClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            };
        }
        void LayoutFiles()
        {
            bool wide=fileOpen && (fileWide || Root.ActualWidth<665);
            var cols=Get<Grid>("Split").ColumnDefinitions;
            cols[0].MinWidth=fileOpen && !wide?315:0;
            cols[2].MinWidth=fileOpen && !wide?300:0;
            cols[0].Width=wide?new GridLength(0):chatSize;
            cols[2].Width=fileOpen?fileSize:new GridLength(0);
            Get<DockPanel>("MainChat").Visibility=wide?Visibility.Collapsed:Visibility.Visible;
            Get<DockPanel>("SourcePane").Visibility=fileOpen?Visibility.Visible:Visibility.Collapsed;
            Get<GridSplitter>("SourceGrip").Visibility=fileOpen && !wide?Visibility.Visible:Visibility.Collapsed;
            Btn("SourceExpand").Visibility=Root.ActualWidth<665?Visibility.Collapsed:Visibility.Visible;
            Btn("SourceExpand").Content=wide?"\uE73F":"\uE740";
        }
        internal async Task OpenFile(string path,string name)
        {
            int seq=++fileSequence;
            fileOpen=true;LayoutFiles();
            Get<TextBlock>("SourceName").Text=name;
            var address=Get<TextBlock>("SourcePath");address.Text=path??name;address.ToolTip=path;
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
                content.ScrollToHome();numbers.ScrollToHome();
                Btn("CopyCode").IsEnabled=true;
            }
            catch(Exception ex){if(seq==fileSequence)content.Text=ex.Message;}
            if(seq==fileSequence)Btn("LocateCode").IsEnabled=path!=null && File.Exists(path);
        }
    }
}
