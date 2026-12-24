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
        public string Id,Name,Content,Thumbnail,Type;
        public long Size;
        public bool IsImage{get{return (Type??"").StartsWith("image/",StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(Name??"",@"(?i)\.(png|jpg|jpeg|gif|bmp|webp)$");}}
        public string Caption{get{return Size<0?Name:Name+"   ·   "+(Size<1024?Size+" B":Size<1048576?(Size/1024d).ToString("0.#")+" KB":(Size/1048576d).ToString("0.#")+" MB");}}
        public string LocalName
        {
            get
            {
                string value=String.Join("_",(Name??"").Split(Path.GetInvalidFileNameChars())).Trim(' ','.');
                return value==""?"attachment":value;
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
            string temp=Path.Combine(Path.GetDirectoryName(path),".jira-"+Guid.NewGuid().ToString("N")+".part");
            try
            {
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    Transfer(file.Content,stream,long.MaxValue,file.Size);
                if(File.Exists(path))File.Replace(temp,path,null);
                else File.Move(temp,path);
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
        static BitmapSource DecodeImage(MemoryStream data,bool small)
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
            if(small && head.PixelWidth>240)bitmap.DecodePixelWidth=240;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        public BitmapSource Preview(JiraFile file,bool small)
        {
            imageSlots.Wait();
            try
            {
                if(small && !String.IsNullOrEmpty(file.Thumbnail))
                {
                    try
                    {
                        using(var thumb=new MemoryStream())
                        {
                            Transfer(file.Thumbnail,thumb,ThumbnailLimit,-1);
                            return DecodeImage(thumb,true);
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
                    return DecodeImage(data,small);
                }
            }
            finally{imageSlots.Release();}
        }
        public FrameworkElement Picture(JiraFile file,bool attachment)
        {
            var box=new Border{Background=Brushes.WhiteSmoke,CornerRadius=new CornerRadius(5),Margin=new Thickness(0,4,6,5),
                MaxHeight=attachment?85:145,MaxWidth=attachment?135:240,HorizontalAlignment=HorizontalAlignment.Left,ToolTip=file.Caption};
            var caption=new TextBlock{Text="正在加载图片…",FontSize=12,Margin=new Thickness(6),TextWrapping=TextWrapping.Wrap};
            box.Child=caption;
            LoadPicture(box,caption,file,attachment);
            return box;
        }
        async void LoadPicture(Border box,TextBlock caption,JiraFile file,bool attachment)
        {
            try
            {
                var bitmap=await Task.Run(()=>Preview(file,true)).ConfigureAwait(false);
                if(box.Dispatcher.HasShutdownStarted)return;
                await box.Dispatcher.InvokeAsync(()=>{
                    var image=new Image{Source=bitmap,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,MaxWidth=attachment?135:240};
                    RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
                    box.Child=image;
                    box.Tag=ChatImages.Enable(box,bitmap,()=>Preview(file,false),file.Name,null,path=>Download(file,path));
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
        void ShowFiles(Ticket ticket)
        {
            var list=UI<StackPanel>("Files");
            list.Children.Clear();
            var api=client;
            int seq=version;
            foreach(var file in ticket.Files)
            {
                var row=new DockPanel{Margin=new Thickness(0,2,0,4)};
                var save=new Button{Content="下载",ToolTip=file.Name,Padding=new Thickness(8,4,8,4),VerticalAlignment=VerticalAlignment.Center};
                save.Click+=async(s,e)=>{
                    if(!save.IsEnabled || seq!=version || client!=api)return;
                    var picker=new Microsoft.Win32.SaveFileDialog{FileName=file.LocalName,Title="保存 Jira 附件",OverwritePrompt=true,AddExtension=false};
                    if(picker.ShowDialog()!=true)return;
                    string path=picker.FileName;
                    save.IsEnabled=false;save.Content="下载中";
                    try
                    {
                        await Task.Run(()=>api.Download(file,path));
                        if(!closed && seq==version)Say("已保存到 "+path);
                    }
                    catch(Exception ex){if(!closed && seq==version)Fail(new IOException("下载失败 · "+ex.Message,ex));}
                    finally{save.Content="下载";save.IsEnabled=true;}
                };
                DockPanel.SetDock(save,Dock.Right);row.Children.Add(save);
                var content=new StackPanel();
                var caption=new DockPanel();caption.Children.Add(FileGlyph.For(file.LocalName));content.Children.Add(caption);
                caption.Children.Add(new TextBlock{Text=file.Caption,ToolTip=file.Name,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,4,0)});
                if(file.IsImage)content.Children.Add(api.Picture(file,true));
                row.Children.Add(content);list.Children.Add(row);
            }
            if(list.Children.Count==0)list.Children.Add(new TextBlock{Text="暂无附件",Foreground=Brushes.SlateGray});
        }
    }
}
