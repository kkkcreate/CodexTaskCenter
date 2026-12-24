using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskCenter
{
    sealed class JiraFile
    {
        public string Id,Name,Content,Thumbnail,Type,Created;
        public long Size;
        public bool IsImage{get{return (Type??"").StartsWith("image/",StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(Name??"",@"(?i)\.(png|jpg|jpeg|gif|bmp|webp)$");}}
        public string Caption{get{return Size<0?Name:Name+"   ·   "+SizeLabel;}}
        public string SizeLabel{get{return (Size<1024?Size+" B":Size<1048576?(Size/1024d).ToString("0.#")+" KB":(Size/1048576d).ToString("0.#")+" MB");}}
        public string LocalName
        {
            get
            {
                string value=String.Join("_",(Name??"").Split(Path.GetInvalidFileNameChars())).Trim(' ','.');
                if(value=="")value="attachment";
                Uri address;
                if(IsImage && !Regex.IsMatch(value,@"(?i)\.(png|jpe?g|bmp|webp|gif|tiff?)$") && Uri.TryCreate(Content,UriKind.Absolute,out address))
                {
                    var ext=Regex.Match(address.AbsolutePath,@"(?i)\.(png|jpe?g|bmp|webp|gif|tiff?)$");
                    if(ext.Success)value+=ext.Value;
                }
                return value;
            }
        }
    }
    sealed partial class JiraClient
    {
        static readonly SemaphoreSlim imageSlots=new SemaphoreSlim(4);
        Uri AttachmentUri(string path)
        {
            Uri site=new Uri(Url+"/"),target;
            if(String.IsNullOrWhiteSpace(path) || !Uri.TryCreate(site,path,out target) || target.UserInfo!="" ||
                target.Scheme!=site.Scheme || target.Host!=site.Host || target.Port!=site.Port ||
                !target.AbsolutePath.StartsWith(site.AbsolutePath,StringComparison.Ordinal) ||
                !(Regex.IsMatch(target.AbsolutePath.Substring(site.AbsolutePath.Length),@"^(secure/(attachment|thumbnail)/\d+/|rest/api/(2|3|latest)/attachment/(content|thumbnail)/\d+(/|$))",RegexOptions.IgnoreCase) ||
                  JEditorImage(site,target)) ||
                Regex.IsMatch(target.AbsolutePath,@"(?i)%(2f|5c|2e|25)"))
                throw new IOException("已阻止非当前站点的附件地址。");
            return target;
        }
        // JEditor 图片保存在独立的插件目录。只接受当前站点的指定读取接口。
        static bool JEditorImage(Uri site,Uri target)
        {
            if(target.AbsolutePath!=site.AbsolutePath+"plugins/servlet/jeditor_file_provider" || target.Fragment!="")return false;
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var pair in target.Query.TrimStart('?').Split('&'))
            {
                int eq=pair.IndexOf('=');
                if(eq<1)return false;
                string name=pair.Substring(0,eq),value=Uri.UnescapeDataString(pair.Substring(eq+1));
                if(!names.Add(name) || (name!="imgId" && name!="fileName") || value.Length==0 || value.Length>512 ||
                    value.IndexOfAny(new[]{'/','\\','\0','\r','\n'})>=0 || value==".." || value==".")return false;
            }
            return names.Contains("imgId");
        }
        static readonly Regex imageRoute=new Regex(@"/(?:secure/(?:attachment|thumbnail)|rest/api/(?:2|3|latest)/attachment/(?:content|thumbnail))/(\d+)(?:/|$)",RegexOptions.IgnoreCase);
        static bool IsThumbnail(Uri url)
        {
            return url.AbsolutePath.IndexOf("/thumbnail/",StringComparison.OrdinalIgnoreCase)>=0;
        }
        public JiraFile ResolveImage(Ticket t,string src,string id,string alt,params string[] originals)
        {
            Uri address=null;
            if(!String.IsNullOrWhiteSpace(src))
            {
                try{address=AttachmentUri(src);}
                catch(IOException){}
            }
            if(address!=null && JEditorImage(new Uri(Url+"/"),address))
                return new JiraFile{Content=address.AbsoluteUri,Name=alt==""?"图片":alt,Size=-1,Type="image/*"};
            var path=imageRoute.Match(address==null?"":address.AbsolutePath);
            if(String.IsNullOrEmpty(id) && path.Success)id=path.Groups[1].Value;
            var file=t.Files.FirstOrDefault(f=>!String.IsNullOrEmpty(id) && f.Id==id);
            if(file==null && !String.IsNullOrEmpty(alt) && String.IsNullOrEmpty(id))
                file=t.Files.LastOrDefault(f=>f.Name==alt && f.IsImage);
            if(file!=null && !String.IsNullOrEmpty(file.Content))return file;

            // 富文本里的缩略图可能不在附件集合中。优先使用同一附件的原图链接。
            string thumbnail=address!=null && IsThumbnail(address)?address.AbsoluteUri:null;
            if(address==null || thumbnail!=null)
            {
                foreach(string raw in originals)
                {
                    if(String.IsNullOrWhiteSpace(raw))continue;
                    Uri candidate;
                    try{candidate=AttachmentUri(raw);}
                    catch(IOException){continue;}
                    var match=imageRoute.Match(candidate.AbsolutePath);
                    if(IsThumbnail(candidate) || (!String.IsNullOrEmpty(id) && match.Groups[1].Value!=id))continue;
                    address=candidate;
                    break;
                }
            }
            if(address==null)return null;
            if(IsThumbnail(address))
            {
                var original=new UriBuilder(address){Query="",Fragment=""};
                original.Path=Regex.Replace(address.AbsolutePath,@"(?i)/secure/thumbnail/(?=\d+/)", "/secure/attachment/");
                original.Path=Regex.Replace(original.Path,@"(?i)(/rest/api/(?:2|3|latest)/attachment/)thumbnail/(?=\d+)", "$1content/");
                address=AttachmentUri(original.Uri.AbsoluteUri);
            }
            return new JiraFile{Id=id,Content=address.AbsoluteUri,Thumbnail=thumbnail,Name=alt==""?"图片":alt,Size=-1,Type="image/*"};
        }
        long Transfer(string url,Stream output,long limit,long expected)
        {
            return TransferSameSite(AttachmentUri(url),output,limit,expected);
        }
        long TransferSameSite(Uri url,Stream output,long limit,long expected)
        {
            var req=(HttpWebRequest)WebRequest.Create(url);
            req.Method="GET";req.Timeout=20000;req.ReadWriteTimeout=30000;req.AllowAutoRedirect=false;
            req.Headers[HttpRequestHeader.Authorization]=authorization;
            using(var res=(HttpWebResponse)req.GetResponse())
            {
                if(res.StatusCode!=HttpStatusCode.OK || (res.ContentType.StartsWith("text/html",StringComparison.OrdinalIgnoreCase) && !res.Headers.AllKeys.Contains("Content-Disposition")))
                    throw new IOException("未返回有效附件，请检查登录状态。");
                if(res.ContentLength>limit)throw new IOException("图片过大，请下载查看。");
                using(var body=res.GetResponseStream())
                {
                    byte[] data=new byte[65536];int n;long total=0;
                    while((n=body.Read(data,0,data.Length))>0)
                    {
                        total+=n;
                        if(total>limit)throw new IOException("图片过大，请下载查看。");
                        output.Write(data,0,n);
                    }
                    if((expected>=0 && total!=expected) || (res.ContentLength>=0 && res.ContentLength!=total))
                        throw new IOException("附件长度与 Jira 不符，未保存。");
                    return total;
                }
            }
        }
        public void Download(JiraFile file,string path)
        {
            SaveAttachment(file,Path.GetDirectoryName(path),path);
        }
        [System.Runtime.InteropServices.DllImport("shell32.dll",ExactSpelling=true)]
        static extern int SHGetKnownFolderPath(ref Guid id,uint flags,IntPtr token,out IntPtr path);
        internal static string DownloadsFolder()
        {
            // 读取系统实际的下载目录，包括用户迁移到其他盘的情形。
            var id=new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr path;
            int hr=SHGetKnownFolderPath(ref id,0,IntPtr.Zero,out path);
            try
            {
                System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(hr);
                return System.Runtime.InteropServices.Marshal.PtrToStringUni(path);
            }
            finally{System.Runtime.InteropServices.Marshal.FreeCoTaskMem(path);}
        }
        internal string SaveAttachment(JiraFile file,string directory,string destination=null)
        {
            string folder=directory??DownloadsFolder();
            string temp=Path.Combine(folder,".jira-"+Guid.NewGuid().ToString("N")+".part");
            try
            {
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    Transfer(file.Content,stream,long.MaxValue,file.Size);
                if(destination!=null)
                {
                    if(File.Exists(destination))File.Replace(temp,destination,null);
                    else File.Move(temp,destination);
                    return destination;
                }
                string name=file.LocalName;
                if(Regex.IsMatch(name,@"(?i)^(con|prn|aux|nul|com\d|lpt\d)(\.|$)"))name="_"+name;
                for(int n=0;;n++)
                {
                    string target=Path.Combine(folder,n==0?name:Path.GetFileNameWithoutExtension(name)+" ("+n+")"+Path.GetExtension(name));
                    try{File.Move(temp,target);return target;}
                    catch(IOException){if(!File.Exists(target) && !Directory.Exists(target))throw;}
                }
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
        internal byte[] ChatFile(JiraFile file)
        {
            imageSlots.Wait();
            try
            {
                using(var data=new MemoryStream())
                {
                    Transfer(file.Content,data,file.IsImage?OriginalLimit:256*1024,file.Size);
                    return data.ToArray();
                }
            }
            finally{imageSlots.Release();}
        }
        const long OriginalLimit=64L*1024*1024;
        const long ThumbnailLimit=16L*1024*1024;
        static BitmapSource DecodeImage(MemoryStream data,bool small,int width,int height)
        {
            data.Position=0;
            var head=BitmapDecoder.Create(data,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
            if(head.PixelWidth<1 || head.PixelHeight<1 || (long)head.PixelWidth*head.PixelHeight>64000000)
                throw new IOException("图片尺寸过大，请下载查看。");
            data.Position=0;
            var bitmap=new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource=data;
            bitmap.CacheOption=BitmapCacheOption.OnLoad;
            // 仅列表小图允许降采样。预览按原始像素解码，缩放由查看器负责。
            if(small)
            {
                if(head.PixelHeight>height && (long)height*head.PixelWidth<(long)width*head.PixelHeight)bitmap.DecodePixelHeight=height;
                else if(head.PixelWidth>width)bitmap.DecodePixelWidth=width;
            }
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        public BitmapSource Preview(JiraFile file,bool small,int width=0,int height=0)
        {
            BitmapSource fallback=null;
            imageSlots.Wait();
            try
            {
                bool precise=width>0 && height>0;
                if(!precise){width=240;height=Int32.MaxValue;}
                if(small && !String.IsNullOrEmpty(file.Thumbnail))
                {
                    try
                    {
                        using(var thumb=new MemoryStream())
                        {
                            Transfer(file.Thumbnail,thumb,ThumbnailLimit,-1);
                            fallback=DecodeImage(thumb,true,width,height);
                            if(!precise || fallback.PixelWidth>=width || fallback.PixelHeight>=height || file.Size>OriginalLimit)return fallback;
                        }
                    }
                    catch(WebException){}
                    catch(IOException){}
                    catch(NotSupportedException){}
                    catch(FormatException){}
                }
                if(file.Size>OriginalLimit)throw new IOException("原图超过 64 MB，请下载查看。");
                using(var data=new MemoryStream())
                {
                    Transfer(file.Content,data,OriginalLimit,file.Size);
                    return DecodeImage(data,small,width,height);
                }
            }
            catch(Exception ex)
            {
                if(fallback==null || !(ex is IOException || ex is WebException || ex is FormatException || ex is NotSupportedException))throw;
                return fallback;
            }
            finally{imageSlots.Release();}
        }
        public FrameworkElement Picture(JiraFile file,bool attachment)
        {
            var box=new Border{Background=Brushes.WhiteSmoke,CornerRadius=new CornerRadius(5),Margin=new Thickness(0,4,6,5),
                MaxHeight=attachment?104:145,MaxWidth=attachment?200:240,HorizontalAlignment=HorizontalAlignment.Left,ToolTip=file.Caption};
            if(attachment){box.Margin=new Thickness(0);box.HorizontalAlignment=HorizontalAlignment.Center;box.VerticalAlignment=VerticalAlignment.Center;}
            var caption=new TextBlock{Text="正在加载图片…",FontSize=12,Margin=new Thickness(6),TextWrapping=TextWrapping.Wrap};
            box.Child=caption;
            LoadPicture(box,caption,file,attachment);
            return box;
        }
        async void LoadPicture(Border box,TextBlock caption,JiraFile file,bool attachment)
        {
            try
            {
                var dpi=VisualTreeHelper.GetDpi(InlinePrompt.Owner==null?(Visual)box:InlinePrompt.Owner.Window);
                int width=(int)Math.Ceiling(box.MaxWidth*dpi.DpiScaleX),height=(int)Math.Ceiling(box.MaxHeight*dpi.DpiScaleY);
                var bitmap=await Task.Run(()=>Preview(file,true,width,height)).ConfigureAwait(false);
                if(box.Dispatcher.HasShutdownStarted)return;
                await box.Dispatcher.InvokeAsync(()=>{
                    var image=new Image{Source=bitmap,Stretch=Stretch.Uniform,SnapsToDevicePixels=true,UseLayoutRounding=true,
                        Width=Math.Min(attachment?200:240,bitmap.PixelWidth/dpi.DpiScaleX),
                        MaxHeight=Math.Min(attachment?104:145,bitmap.PixelHeight/dpi.DpiScaleY)};
                    RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
                    box.Child=image;
                    box.Tag=ChatImages.Enable(box,bitmap,()=>Preview(file,false),file.LocalName,null,path=>Download(file,path));
                }).Task.ConfigureAwait(false);
            }
            catch(Exception ex)
            {
                if(!box.Dispatcher.HasShutdownStarted)box.Dispatcher.Invoke(()=>{caption.Text=file.Name+" · 无法预览";box.ToolTip=ex.Message;});
            }
        }
    }
    sealed partial class JiraBoard
    {
        void ShowFiles(Ticket ticket,string directory=null)
        {
            var list=UI<WrapPanel>("Files");
            list.Children.Clear();
            var api=client;
            foreach(var file in ticket.Files)
            {
                string downloaded=null;
                var content=new StackPanel();
                var card=new Border{Child=content,Width=206,Background=Brushes.White,CornerRadius=new CornerRadius(7),
                    Margin=new Thickness(0,0,12,12),BorderBrush=Ink("#DCE3EC"),BorderThickness=new Thickness(1)};
                var preview=new Border{Height=108,Background=Ink("#F6F8FB"),CornerRadius=new CornerRadius(7,7,0,0)};
                if(file.IsImage)preview.Child=api.Picture(file,true);
                else preview.Child=new Viewbox{Width=34,Height=34,Child=FileGlyph.For(file.LocalName)};
                content.Children.Add(preview);
                var footer=new DockPanel{Margin=new Thickness(7,4,5,5)};
                content.Children.Add(footer);
                var save=new Button{Name="DownloadFile",Content="\uE896",FontFamily=new FontFamily("Segoe MDL2 Assets"),
                    ToolTip="下载到系统下载文件夹",FontSize=14,Width=28,Height=28,Padding=new Thickness(0),
                    Foreground=Ink("#425773"),Background=Brushes.Transparent,VerticalAlignment=VerticalAlignment.Center};
                System.Windows.Automation.AutomationProperties.SetName(save,"下载 "+file.LocalName);
                DockPanel.SetDock(save,Dock.Right);footer.Children.Add(save);
                var metadata=new StackPanel();footer.Children.Add(metadata);
                var title=new TextBlock{Text=file.LocalName,TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,Foreground=Ink("#0052CC")};
                var link=new Button{Content=title,HorizontalAlignment=HorizontalAlignment.Left,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    ToolTip=file.Caption,Background=Brushes.Transparent,Padding=new Thickness(0,2,0,2),Margin=new Thickness(0)};
                link.MouseEnter+=(s,e)=>title.TextDecorations=TextDecorations.Underline;
                link.MouseLeave+=(s,e)=>title.TextDecorations=null;
                metadata.Children.Add(link);
                string caption=file.Created??"";
                if(file.Size>=0)caption+=(caption==""?"":"  ·  ")+file.SizeLabel;
                var status=new TextBlock{Text=caption,FontSize=11,Foreground=Ink("#63758C"),TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis};
                metadata.Children.Add(status);
                RoutedEventHandler download=async(s,e)=>{
                    if(!save.IsEnabled || closed)return;
                    try
                    {
                        if(s==save && File.Exists(downloaded)){ChatView.Locate(downloaded);return;}
                        // 在同一工单内切换对话不会改变附件归属。
                        if(client!=api || selected==null || selected.Key!=ticket.Key)
                            throw new InvalidOperationException("账号或工单已切换，请重新打开附件。");
                        save.IsEnabled=link.IsEnabled=false;status.Text="下载中…";
                        downloaded=await Task.Run(()=>api.SaveAttachment(file,directory));
                        status.Text="已下载";status.ToolTip=downloaded;
                        save.Content="\uE838";save.ToolTip="打开所在文件夹";
                        System.Windows.Automation.AutomationProperties.SetName(save,"打开所在文件夹");
                    }
                    catch(Exception ex)
                    {
                        status.Text=caption;
                        if(!closed)Fail(new IOException((s==save && File.Exists(downloaded)?"打开文件夹失败":"下载失败")+" · "+ex.Message,ex));
                    }
                    finally{save.IsEnabled=link.IsEnabled=true;}
                };
                save.Click+=download;link.Click+=download;
                list.Children.Add(card);
            }
            if(list.Children.Count==0)list.Children.Add(new TextBlock{Text="暂无附件",Foreground=Brushes.SlateGray});
        }
    }
}
