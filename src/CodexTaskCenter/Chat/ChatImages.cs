using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskCenter
{
    // 在移到更高缩放的屏幕时补足缩略图像素，回到低缩放屏时复用已加载的图像。
    sealed class ImageTile : Border
    {
        internal Action Preview;
        internal bool InTable;
        internal IEnumerable<ImageTile> Group;
        internal Task Loading;
        internal Func<BitmapSource> Original;
        internal string FileName,LocalPath;
        internal Action<string> Save;
        internal Action<DpiScale> Fetch;
        double density;
        internal void Start(Action<DpiScale> fetch)
        {
            Fetch=fetch;
            EnsurePixels(VisualTreeHelper.GetDpi(InlinePrompt.Owner==null?(Visual)this:InlinePrompt.Owner.Window));
        }
        protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi,newDpi);
            EnsurePixels(newDpi);
        }
        void EnsurePixels(DpiScale dpi)
        {
            if(Fetch==null || density>=dpi.DpiScaleX)return;
            density=dpi.DpiScaleX;
            Fetch(dpi);
        }
        internal bool Current(DpiScale dpi){return density==dpi.DpiScaleX;}
        internal ImageTile()
        {
            // 只有在同一张缩略图上按下再松开才算点击，忽略从遮罩或其他控件落下的松开事件。
            bool pressed=false;
            MouseLeftButtonDown+=(s,e)=>pressed=true;
            MouseLeave+=(s,e)=>pressed=false;
            IsEnabledChanged+=(s,e)=>pressed=false;
            MouseLeftButtonUp+=(s,e)=>{
                if(!pressed)return;
                pressed=false;
                if(Preview!=null){e.Handled=true;Preview();}
            };
        }
    }
    static partial class ChatImages
    {
        static readonly Regex Markdown=new Regex(@"!\[[^\]\r\n]*\]\(((?:[^()\r\n]|\([^()\r\n]*\))+)\)");
        internal static readonly Regex LocalLine=new Regex(@"(?im)^[ \t]*((?:file:///|/)?[a-z]:[\\/][^\r\n]*\.(?:png|jpe?g|gif|webp|bmp|tiff?))[ \t]*\r?$");
        public static System.Collections.Generic.IEnumerable<string> Sources(string value)
        {
            foreach(Match m in Markdown.Matches(value))yield return m.Groups[1].Value;
            foreach(Match m in LocalLine.Matches(value))yield return m.Groups[1].Value;
        }
        public static string Clean(string text)
        {
            if(text.IndexOf("# Files mentioned by the user:",StringComparison.Ordinal)>=0 && text.Contains("## My request:"))
                text=text.Substring(text.IndexOf("## My request:",StringComparison.Ordinal)+14);
            return LocalLine.Replace(Markdown.Replace(text,""),"").Trim();
        }
        internal static BitmapSource Decode(string path,int width,byte[] data=null,bool square=false,int height=0,bool preferNative=false)
        {
            if(data!=null){if(data.Length>64*1024*1024)throw new IOException();}
            else if(path.StartsWith("data:image/",StringComparison.OrdinalIgnoreCase))
            {
                if(path.Length>22369624 || !path.Contains(";base64,"))throw new IOException();
                data=Convert.FromBase64String(path.Substring(path.IndexOf(',')+1));
            }
            else
            {
                path=Store.Normalize(Uri.UnescapeDataString(path.Trim('<','>',' ')));
                if(path.StartsWith("file:///",StringComparison.OrdinalIgnoreCase))path=path.Substring(8);
                if(path.StartsWith("/") && path.Length>3 && path[2]==':')path=path.Substring(1);
                if(!Regex.IsMatch(path,@"(?i)^[a-z]:[\\/].+\.(png|jpe?g|bmp|gif|webp|tiff?)$") || new DriveInfo(path.Substring(0,1)).DriveType==DriveType.Network)
                    throw new IOException();
                if(new FileInfo(path).Length>64*1024*1024)throw new IOException();
            }
            using(Stream stream=data==null?(Stream)new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete):new MemoryStream(data))
            {
                var head=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
                if(head.PixelWidth<1 || head.PixelHeight<1 || (long)head.PixelWidth*head.PixelHeight>64000000)throw new IOException();
                int w=head.PixelWidth,h=head.PixelHeight,side=Math.Min(w,h);
                stream.Position=0;
                var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
                // 先按卡片比例截取，再按物理像素缩放，避免宽截图先缩小再放大。
                if(square)bitmap.SourceRect=new Int32Rect((w-side)/2,(h-side)/2,side,side);
                // 常规截图只从原始像素缩放一次，超大图片在解码阶段限制内存。
                if(!preferNative || (long)w*h>4000000)
                {
                    if(!square && height>0 && h>height && (long)height*w<(long)width*h)bitmap.DecodePixelHeight=height;
                    else if((square?side:w)>width)bitmap.DecodePixelWidth=width;
                }
                bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();return bitmap;
            }
        }
        // 发送时被转码的图片按会话保存原件，历史记录只持有发送版本，不能用它反推原图。
        static string OriginalFolder(string root,string thread)
        {
            Guid id;
            if(!Guid.TryParse(thread,out id))return null;
            return Path.Combine(root??Store.SettingsDir,"Attachments","Images",id.ToString("D"));
        }
        static string ImageKey(string value)
        {
            using(var hash=System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(System.Text.Encoding.ASCII.GetBytes(value))).TrimEnd('=').Replace('/','_').Replace('+','-');
        }
        internal static void KeepOriginal(string thread,string value,string name,byte[] bytes,string root=null)
        {
            var folder=OriginalFolder(root,thread);
            if(folder==null || bytes==null)return;
            var ext=Path.GetExtension(name);
            if(!Regex.IsMatch(ext??"",@"(?i)^\.(png|jpe?g|gif|bmp|webp|tiff?)$"))ext=".png";
            Directory.CreateDirectory(folder);
            string target=Path.Combine(folder,ImageKey(value)+ext);
            if(File.Exists(target))return;
            string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            try{File.WriteAllBytes(temp,bytes);File.Move(temp,target);}
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
        internal static string HistoryImage(string thread,string value,string root=null)
        {
            if(!value.StartsWith("data:image/",StringComparison.OrdinalIgnoreCase))return value;
            var folder=OriginalFolder(root,thread);
            if(folder==null || !Directory.Exists(folder))return value;
            return Directory.EnumerateFiles(folder,ImageKey(value)+".*")
                .FirstOrDefault(p=>Regex.IsMatch(p,@"(?i)\.(png|jpe?g|gif|bmp|webp|tiff?)$"))??value;
        }
        static readonly System.Threading.SemaphoreSlim thumbnailSlots=new System.Threading.SemaphoreSlim(3);
        public static FrameworkElement Tile(string path,bool user,string attachment=null,byte[] original=null,string thread=null,bool gallery=false,bool inTable=false)
        {
            var box=new ImageTile{CornerRadius=new CornerRadius(8),BorderBrush=Brushes.Gainsboro,BorderThickness=new Thickness(1),
                Width=gallery?90:122,MaxWidth=gallery?216:300,Height=gallery?82:122,
                Margin=gallery?new Thickness(2,1,2,4):new Thickness(3,3,3,5),ClipToBounds=true,Background=Brushes.WhiteSmoke};
            if(inTable)
            {
                box.InTable=true;box.Width=118;box.Height=90;box.MaxWidth=200;box.Margin=new Thickness(0);
                box.CornerRadius=new CornerRadius(6);
            }
            if(attachment!=null){box.CornerRadius=new CornerRadius(11);box.BorderBrush=Brushes.Gainsboro;}
            if(attachment!=null)box.Width=box.Height=ChatView.CardSize;
            box.UseLayoutRounding=true;box.SnapsToDevicePixels=true;
            RenderOptions.SetBitmapScalingMode(box,BitmapScalingMode.HighQuality);
            box.Start(dpi=>box.Loading=Fill(box,path,attachment,original,thread,dpi));
            return box;
        }
        static async Task Fill(ImageTile box,string path,string attachment,byte[] original,string thread,DpiScale dpi)
        {
            BitmapSource bitmap=null;
            int edge=2*(int)Math.Round(box.BorderThickness.Left*dpi.DpiScaleX);
            int width=(int)Math.Round((attachment==null?box.MaxWidth:box.Width)*dpi.DpiScaleX)-edge;
            int height=(int)Math.Round(box.Height*dpi.DpiScaleY)-2*(int)Math.Round(box.BorderThickness.Top*dpi.DpiScaleY);
            int displayWidth=width;
            await thumbnailSlots.WaitAsync().ConfigureAwait(false);
            try
            {
                bitmap=await Task.Run(()=>{
                    if(thread!=null && original==null)
                    {
                        try{path=HistoryImage(thread,path);}
                        catch(IOException){}
                        catch(UnauthorizedAccessException){}
                    }
                    var sample=Decode(path,width*4,original,attachment!=null,height*4,attachment==null);
                    displayWidth=Math.Min(width,Math.Max(1,(int)Math.Round((double)height*sample.PixelWidth/sample.PixelHeight)));
                    double ratio=Math.Min((double)width/sample.PixelWidth,(double)height/sample.PixelHeight);
                    if(ratio>=1)return sample;
                    return Downsample(sample,Math.Max(1,(int)Math.Round(sample.PixelWidth*ratio)),
                        Math.Max(1,(int)Math.Round(sample.PixelHeight*ratio)));
                }).ConfigureAwait(false);
            }
            catch(Exception){}
            finally{thumbnailSlots.Release();}
            if(box.Dispatcher.HasShutdownStarted)return;
            await box.Dispatcher.InvokeAsync(new Action(()=>{
                if(!box.Current(dpi))return;
                if(bitmap==null && box.Preview!=null)return;
                if(bitmap==null){box.Child=new TextBlock{Text="图片不可用",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.Gray,FontSize=12};return;}
                box.Child=null;
                if(box.InTable)
                {
                    box.Width=(bitmap.PixelWidth+edge)/dpi.DpiScaleX;
                    box.Height=(bitmap.PixelHeight+edge)/dpi.DpiScaleY;
                }
                else if(attachment==null)box.Width=Math.Max(46,(displayWidth+edge)/dpi.DpiScaleX);
                RenderOptions.SetBitmapScalingMode(box,bitmap.PixelWidth==displayWidth || bitmap.PixelHeight==height
                    ?BitmapScalingMode.NearestNeighbor:BitmapScalingMode.HighQuality);
                box.Background=new ImageBrush(bitmap){Stretch=attachment==null?Stretch.Uniform:Stretch.UniformToFill,AlignmentY=AlignmentY.Center};
                bool inline=path.StartsWith("data:image/",StringComparison.OrdinalIgnoreCase);
                string source=null;
                if(!inline)
                {
                    source=Store.Normalize(Uri.UnescapeDataString(path.Trim('<','>',' ')));
                    if(source.StartsWith("file:///",StringComparison.OrdinalIgnoreCase))source=source.Substring(8);
                    if(source.StartsWith("/") && source.Length>3 && source[2]==':')source=source.Substring(1);
                    source=ChatView.LocalFile(source,null);
                }
                string name=inline?"图像."+Regex.Match(path,@"^data:image/(png|jpe?g|gif|webp|bmp|tiff?)",RegexOptions.IgnoreCase).Groups[1].Value:Path.GetFileName(source);
                Enable(box,()=>Decode(path,int.MaxValue,original),attachment??name,source,destination=>{
                    if(original!=null)File.WriteAllBytes(destination,original);
                    else if(inline)File.WriteAllBytes(destination,Convert.FromBase64String(path.Substring(path.IndexOf(',')+1)));
                    else File.Copy(source,destination,true);
                });
                if(attachment!=null)System.Windows.Automation.AutomationProperties.SetName(box,attachment);
            })).Task.ConfigureAwait(false);
        }
        public static Action Enable(ImageTile box,Func<BitmapSource> full,string name,string source,Action<string> save)
        {
            box.Cursor=Cursors.Hand;
            box.Original=full;box.FileName=name;box.LocalPath=source;box.Save=save;
            box.Preview=()=>OpenGroup(box);
            if(InlinePrompt.Owner!=null)new PictureActions(name,source,save,full).Attach(box);
            return box.Preview;
        }

        static Action<string> download;
        static string location,filename;
        static void OpenLocal(string path,bool launch)
        {
            if(!launch){ChatView.Locate(path);return;}
            if(ChatView.LocalFile(path,null)==null || !Regex.IsMatch(path,@"(?i)\.(png|jpe?g|gif|bmp|webp|tiff?)\z"))
                throw new IOException("只能打开本地图片。");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path){UseShellExecute=true});
        }
        static ContextMenu Menu(FrameworkElement w,string id,bool left=false)
        {
            var button=Get<Button>(w,id);
            var menu=new ContextMenu{Style=(Style)InlinePrompt.Owner.Window.FindResource("Flyout"),MinWidth=182,FontSize=12,
                PlacementTarget=button,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
                HorizontalOffset=left?-9:button.ActualWidth-173,VerticalOffset=-2};
            return menu;
        }
        static void Choice(ContextMenu menu,string title,Action run,bool selected=false)
        {
            var item=new MenuItem{Header=title,IsChecked=selected,IsEnabled=run!=null};
            if(run!=null)item.Click+=(s,e)=>run();
            menu.Items.Add(item);
        }
        static readonly double[] scales={.25,.5,1,1.5,2};
        static void FileOptions(Window w)
        {
            var menu=Menu(w,"ImageOpen");
            var program=ChatView.FileApp.Default(filename);
            Choice(menu,program.Name,()=>SaveImage(w,true,true));
            ((MenuItem)menu.Items[0]).Icon=program.Icon();
            menu.Items.Add(new Separator());
            Choice(menu,"打开所在文件夹",()=>SaveImage(w,true));
            Choice(menu,"另存为…",download==null?null:(Action)(()=>SaveImage(w,false)));
            DropMenu.Toggle(menu);
        }
        static void PictureInfo(Window w)
        {
            var menu=Menu(w,"PictureInfo",true);
            var bitmap=((PictureViewport)Get<Image>(w,"ImagePreview").Tag).Original;
            if(bitmap==null)return;
            menu.Items.Add(new MenuItem{Header=new TextBlock{Text=filename,MaxWidth=290,TextTrimming=TextTrimming.CharacterEllipsis},ToolTip=filename,IsEnabled=false});
            Choice(menu,bitmap.PixelWidth+" × "+bitmap.PixelHeight+" 像素",null);
            menu.Items.Add(new Separator());
            Choice(menu,"复制图片",()=>{
                try{CopyBitmap(bitmap);}catch(Exception ex){ImageFailure(w,"复制图像失败",ex);}
            });
            DropMenu.Toggle(menu);
        }
        internal static string PreviewCopy(string name,Action<string> save,string directory=null)
        {
            string ext=Path.GetExtension(name);
            if(!Regex.IsMatch(ext,@"(?i)^\.(png|jpe?g|gif|bmp|webp|tiff?)\z"))throw new IOException("不支持的图片格式。");
            var root=directory??Path.Combine(Path.GetTempPath(),"CodexTaskCenter","Preview");
            Directory.CreateDirectory(root);
            // 只回收本应用生成的临时预览，不触及另存的文件或对话原件。
            try
            {
                foreach(string file in Directory.EnumerateFiles(root,"preview-*"))
                    if(Regex.IsMatch(Path.GetFileName(file),@"(?i)^preview-[0-9a-f]{32}\.(png|jpe?g|gif|bmp|webp|tiff?)\z") &&
                       File.GetLastWriteTimeUtc(file)<DateTime.UtcNow.AddDays(-1))File.Delete(file);
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            string path=Path.Combine(root,"preview-"+Guid.NewGuid().ToString("N")+ext);
            try{save(path);return path;}
            catch{if(File.Exists(path))File.Delete(path);throw;}
        }
        static void FileButtons(Window w,bool enabled)
        {
            Get<Button>(w,"ImageSave").IsEnabled=enabled && download!=null;
            Get<Button>(w,"ImageOpen").IsEnabled=Get<Button>(w,"DefaultOpen").IsEnabled=enabled && (download!=null || location!=null);
        }
        static void ImageFailure(Window w,string title,Exception ex)
        {
            var host=InlinePrompt.Owner;
            var board=host!=null && host.Window==w?host.Board:null;
            Get<TextBlock>(w,"ImageMessage").Text=board==null?JiraBoard.ErrorReason(ex):"";
            if(board!=null)board.ReportError(title,ex);
        }
        static async void SaveImage(Window w,bool locate,bool launch=false)
        {
            int seq=generation;
            var note=Get<TextBlock>(w,"ImageMessage");
            var save=download;
            string name=filename;
            try
            {
                if(locate && File.Exists(location)){OpenLocal(location,launch);return;}
                if(save==null)return;
                FileButtons(w,false);
                if(locate)
                {
                    note.Text="正在打开原图…";
                    string copy=await Task.Run(()=>PreviewCopy(name,save));
                    if(seq!=generation)return;
                    location=copy;note.Text="";
                    OpenLocal(copy,launch);
                    return;
                }
                var path=DownloadDialog.Choose(w,name,"另存原图");
                if(path==null || seq!=generation)return;
                if(!String.Equals(Path.GetExtension(path),Path.GetExtension(name),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请选择与原图相同的文件格式。");
                note.Text="正在保存…";
                if(!String.Equals(path,location,StringComparison.OrdinalIgnoreCase))await Task.Run(()=>save(path));
                if(InlinePrompt.Owner!=null && InlinePrompt.Owner.Board!=null)InlinePrompt.Owner.Board.ReportResult("图片已保存到 "+path);
                if(seq!=generation)return;
                location=path;note.Text="";
            }
            catch(Exception ex){if(seq==generation)ImageFailure(w,locate?"打开原图失败":"保存原图失败",ex);}
            finally{if(seq==generation)FileButtons(w,true);}
        }
        static int generation;
        sealed class PictureGallery
        {
            internal ImageTile[] Items;
            internal int Index;
            internal ChatView Owner;
            // 限制快速连翻时同时解码的大图数量，仍允许绕过一张正在等待网络的图片。
            internal readonly System.Threading.SemaphoreSlim Decoders=new System.Threading.SemaphoreSlim(2);
        }
        static void OpenGroup(ImageTile tile)
        {
            if(InlinePrompt.Owner==null || InlinePrompt.Active)return;
            // 打开时按消息或附件栏的顺序固定本组，慢加载的缩略图也保留原位置。
            var group=tile.Group;
            var row=tile.Parent as WrapPanel;
            if(group==null && row!=null)group=row.Children.OfType<ImageTile>();
            var owner=ChatView.ImageOwner(tile);
            if(group!=null)
            {
                var items=group.Where(x=>x.Original!=null || (x.Loading!=null && !x.Loading.IsCompleted)).ToArray();
                int index=Array.IndexOf(items,tile);
                if(items.Length>1 && index>=0)
                {
                    ShowPicture(new PictureGallery{Items=items,Index=index,Owner=owner});
                    return;
                }
            }
            Open(null,tile.Original,tile.FileName,tile.LocalPath,tile.Save,owner);
        }
        static void UpdateNavigation(Window w,PictureGallery gallery)
        {
            Get<Button>(w,"ImagePrevious").Visibility=gallery!=null && gallery.Index>0?Visibility.Visible:Visibility.Collapsed;
            Get<Button>(w,"ImageNext").Visibility=gallery!=null && gallery.Index+1<gallery.Items.Length?Visibility.Visible:Visibility.Collapsed;
            Get<Grid>(w,"ImageToolRow").Visibility=gallery==null?Visibility.Visible:Visibility.Collapsed;
            Get<Border>(w,"GalleryCount").Visibility=gallery==null?Visibility.Collapsed:Visibility.Visible;
            Get<TextBlock>(w,"GalleryPosition").Text=gallery==null?"":"第 "+(gallery.Index+1)+" 张，共 "+gallery.Items.Length+" 张";
        }
        static T Get<T>(FrameworkElement w,string name) where T:FrameworkElement{return (T)w.FindName(name);}
        public static void Wire(Window w)
        {
            var layer=Get<Grid>(w,"ImageLayer");
            var menuBar=Get<Grid>(w,"ImageMenuBar");
            var viewport=new PictureViewport(w,w);
            var picture=Get<Image>(w,"ImagePreview");
            picture.Tag=viewport;
            bool dismissing=false;
            Action close=()=>{
                dismissing=false;
                if(layer.IsMouseCaptured)layer.ReleaseMouseCapture();
                generation++;layer.Tag=null;
                picture.ContextMenu=null;layer.Visibility=Visibility.Collapsed;viewport.SetOriginal(null);
                download=null;location=null;Get<Grid>(w,"Shell").Effect=null;Get<Grid>(w,"Shell").IsEnabled=true;
            };
            Action<int> move=delta=>{
                var gallery=layer.Tag as PictureGallery;
                if(gallery==null || gallery.Index+delta<0 || gallery.Index+delta>=gallery.Items.Length)return;
                gallery.Index+=delta;
                ShowPicture(gallery);
            };
            Get<Button>(w,"ImagePrevious").Click+=(s,e)=>move(-1);
            Get<Button>(w,"ImageNext").Click+=(s,e)=>move(1);
            Get<Button>(w,"ImageSave").Click+=(s,e)=>SaveImage(w,false);
            Get<Button>(w,"DefaultOpen").Click+=(s,e)=>SaveImage(w,true,true);
            Get<Button>(w,"ActualSize").Click+=(s,e)=>viewport.Scale(1);
            Get<Button>(w,"FitImage").Click+=(s,e)=>viewport.Scale(0);
            Get<Button>(w,"CopyImage").Click+=async(s,e)=>{
                var source=viewport.Original;
                if(source==null)return;
                try
                {
                    CopyBitmap(source);
                    var icon=Get<ContentControl>(w,"CopyImageMark");
                    var done=Get<System.Windows.Shapes.Path>(w,"CopyImageDone");
                    icon.Visibility=Visibility.Collapsed;done.Visibility=Visibility.Visible;
                    await Task.Delay(1300);
                    done.Visibility=Visibility.Collapsed;icon.Visibility=Visibility.Visible;
                }
                catch(Exception ex){ImageFailure(w,"复制图像失败",ex);}
            };
            // 滚动容器会在冒泡阶段处理空白处的按下事件，需在它之前判断遮罩点击。
            layer.PreviewMouseDown+=(s,e)=>{
                if(e.ChangedButton!=MouseButton.Left)return;
                var node=e.OriginalSource as DependencyObject;
                while(node!=null && node!=layer)
                {
                    // 菜单展开时按钮会暂时退出命中测试，再次按下应由工具栏承接，不能穿透到遮罩。
                    if(node==picture || node==menuBar || node==Get<Border>(w,"PictureTools") || node==Get<Border>(w,"GalleryCount") ||
                        node is System.Windows.Controls.Primitives.ButtonBase || node is System.Windows.Controls.Primitives.ScrollBar ||
                        node is System.Windows.Controls.Primitives.Thumb || node is System.Windows.Controls.Primitives.ResizeGrip)return;
                    node=node is Visual?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);
                }
                if(node!=layer)return;
                // 遮罩接收完整的按下和松开，避免把同一次点击的后半段交给底层窗口。
                e.Handled=true;
                dismissing=true;
                layer.CaptureMouse();
            };
            layer.LostMouseCapture+=(s,e)=>{if(e.OriginalSource==layer)dismissing=false;};
            layer.PreviewMouseUp+=(s,e)=>{
                if(!dismissing || e.ChangedButton!=MouseButton.Left)return;
                e.Handled=true;
                close();
            };
            Get<Button>(w,"ImageOpen").Click+=(s,e)=>FileOptions(w);
            Get<Button>(w,"PictureInfo").Click+=(s,e)=>PictureInfo(w);
            Get<Button>(w,"ImageExpand").Click+=(s,e)=>{if(InlinePrompt.Owner!=null)InlinePrompt.Owner.ToggleMaximize();};
            Get<Button>(w,"ImageClose").Click+=(s,e)=>close();
            w.PreviewKeyDown+=(s,e)=>{
                if(layer.Visibility!=Visibility.Visible)return;
                if(e.Key==Key.Escape){e.Handled=true;close();return;}
                if(layer.Tag is PictureGallery && Keyboard.Modifiers==ModifierKeys.None && (e.Key==Key.Left || e.Key==Key.Right))
                {
                    e.Handled=true;
                    move(e.Key==Key.Left?-1:1);
                }
            };
            layer.IsVisibleChanged+=(s,e)=>{if(!(bool)e.NewValue && layer.Visibility==Visibility.Visible)close();};
        }
        // 原始像素与设备无关单位之间的换算。
        internal static Size NaturalSize(BitmapSource bitmap,double dpiX,double dpiY)
        {
            return new Size(bitmap.PixelWidth/dpiX,bitmap.PixelHeight/dpiY);
        }
        // 比例以设备像素为准。窗口能容纳时保持一比一，避免高分屏把截图放大后再插值。
        internal static double FitRatio(BitmapSource bitmap,double width,double height,double dpiX=1,double dpiY=1)
        {
            return Math.Min(1,Math.Min(Math.Max(1,Math.Floor(width*dpiX))/bitmap.PixelWidth,
                                       Math.Max(1,Math.Floor(height*dpiY))/bitmap.PixelHeight));
        }
        public static void Open(BitmapSource bitmap,Func<BitmapSource> full,string name="图像.png",string source=null,Action<string> save=null,ChatView owner=null)
        {
            ShowPicture(null,bitmap,full,name,source,save,owner);
        }
        static async void ShowPicture(PictureGallery gallery,BitmapSource bitmap=null,Func<BitmapSource> full=null,string name=null,string source=null,Action<string> save=null,ChatView owner=null)
        {
            if(InlinePrompt.Owner==null || InlinePrompt.Active)return;
            int seq=++generation;
            var w=InlinePrompt.Owner.Window;
            var layer=Get<Grid>(w,"ImageLayer");
            var image=Get<Image>(w,"ImagePreview");
            var note=Get<TextBlock>(w,"ImageMessage");
            var viewport=(PictureViewport)image.Tag;
            var current=gallery==null?null:gallery.Items[gallery.Index];
            layer.Tag=gallery;
            if(image.IsMouseCaptured)image.ReleaseMouseCapture();
            image.ContextMenu=null;viewport.SetOriginal(null);image.Visibility=Visibility.Hidden;
            download=null;location=null;note.Text="";
            FileButtons(w,false);
            Get<Button>(w,"PictureInfo").ToolTip=null;
            Get<Button>(w,"ZoomMenu").IsEnabled=Get<Button>(w,"PictureInfo").IsEnabled=Get<Border>(w,"PictureTools").IsEnabled=false;
            Get<TextBlock>(w,"ZoomValue").Text="适应窗口";
            UpdateNavigation(w,gallery);
            if(layer.Visibility!=Visibility.Visible)
            {
                Get<Grid>(w,"Shell").Effect=new System.Windows.Media.Effects.BlurEffect{Radius=5};
                layer.Visibility=Visibility.Visible;
                Get<Grid>(w,"Shell").IsEnabled=false;
            }
            if(!layer.IsKeyboardFocusWithin)Get<Button>(w,"ImageClose").Focus();
            Get<ScrollViewer>(w,"ImageScroll").ScrollToHome();
            try
            {
                if(current!=null)
                {
                    if(current.Original==null && current.Loading!=null)
                    {
                        note.Text="正在载入原图…";
                        await current.Loading;
                        if(seq!=generation)return;
                    }
                    if(current.Original==null)throw new IOException("图片不可用，请检查原文件。");
                    full=current.Original;name=current.FileName;source=current.LocalPath;save=current.Save;owner=gallery.Owner;
                }
                filename=String.IsNullOrWhiteSpace(name)?"图像.png":Path.GetFileName(name);
                filename=String.Concat(filename.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c));
                if(!Regex.IsMatch(filename,@"(?i)\.(png|jpe?g|gif|bmp|webp|tiff?)$"))filename+=".png";
                location=source;download=save;
                var program=ChatView.FileApp.Default(filename);
                Get<ContentPresenter>(w,"PictureProgram").Content=program.Icon();
                System.Windows.Automation.AutomationProperties.SetName(Get<Button>(w,"DefaultOpen"),program.Name);
                FileButtons(w,true);
                Get<Button>(w,"PictureInfo").ToolTip=filename;
                if(full!=null)
                {
                    if(gallery!=null)
                    {
                        if(gallery.Decoders.CurrentCount==0)note.Text="正在载入原图…";
                        await gallery.Decoders.WaitAsync();
                    }
                    try
                    {
                        // 排队时已翻过的图片直接跳过。原图返回后再次确认，避免覆盖新图片和右键菜单。
                        if(seq!=generation)return;
                        var load=Task.Run(full);
                        if(await Task.WhenAny(load,Task.Delay(150))!=load && seq==generation)note.Text="正在载入原图…";
                        bitmap=await load;
                    }
                    finally{if(gallery!=null)gallery.Decoders.Release();}
                    if(seq!=generation)return;
                }
                note.Text="";
                viewport.SetOriginal(bitmap);image.Visibility=Visibility.Visible;
                new PictureActions(filename,source,save,null,bitmap,owner).Attach(image,seq);
                Get<Button>(w,"ZoomMenu").IsEnabled=Get<Button>(w,"PictureInfo").IsEnabled=Get<Border>(w,"PictureTools").IsEnabled=true;
                layer.UpdateLayout();viewport.Scale(0);
            }
            catch(Exception ex)
            {
                if(generation==seq)ImageFailure(w,"原图加载失败",ex);
            }
        }
    }
}
