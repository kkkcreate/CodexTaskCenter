using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskCenter
{
    internal static class GptPortrait
    {
        const int MaxBytes=1024*1024,MaxPixels=2048,Thumbnail=128;
        static readonly HashSet<string> hosts=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
            "chatgpt.com","chat.openai.com","cdn.openai.com","images.openai.com","cdn.oaistatic.com",
            "persistent.oaistatic.com","files.oaiusercontent.com","lh3.googleusercontent.com"
        };
        sealed class Portrait
        {
            internal DateTime Until;
            internal Lazy<ImageSource> Image;
        }
        static readonly Dictionary<string,Portrait> cache=new Dictionary<string,Portrait>();
        static readonly SemaphoreSlim slots=new SemaphoreSlim(4);

        internal static bool IsAllowed(string url)
        {
            Uri uri;
            return !String.IsNullOrWhiteSpace(url) && url.Length<=8192 && !url.Any(Char.IsControl) &&
                Uri.TryCreate(url,UriKind.Absolute,out uri) && uri.Scheme==Uri.UriSchemeHttps && uri.IsDefaultPort &&
                uri.UserInfo=="" && uri.Fragment=="" && hosts.Contains(uri.IdnHost);
        }
        // 在后台加载。顶部账号和切换菜单共用缩略图，缓存键不保留带查询参数的原始地址。
        internal static ImageSource Load(string url)
        {
            try
            {
                if(!IsAllowed(url))return null;
                string key;
                using(var hash=SHA256.Create())key=Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(url)));
                Portrait entry;
                bool created=false;
                lock(cache)
                {
                    if(!cache.TryGetValue(key,out entry) || entry.Until<=DateTime.UtcNow)
                    {
                        if(cache.Count>=24)cache.Remove(cache.OrderBy(p=>p.Value.Until).First().Key);
                        entry=new Portrait{Until=DateTime.UtcNow.AddSeconds(45),Image=new Lazy<ImageSource>(()=>Fetch(new Uri(url)))};
                        cache[key]=entry;created=true;
                    }
                }
                var result=entry.Image.Value;
                if(created && result!=null)lock(cache)entry.Until=DateTime.UtcNow.AddMinutes(10);
                return result;
            }
            catch(Exception){return null;}
        }

        static ImageSource Fetch(Uri uri)
        {
            if(!slots.Wait(1500))return null;
            try
            {
                var request=(HttpWebRequest)WebRequest.Create(uri);
                request.Method="GET";request.Accept="image/jpeg, image/png, image/webp";
                request.Timeout=4500;request.ReadWriteTimeout=3000;request.MaximumResponseHeadersLength=16;
                request.AllowAutoRedirect=false;request.PreAuthenticate=false;request.UseDefaultCredentials=false;
                request.Credentials=null;request.CookieContainer=null;request.Proxy=null;
                request.CachePolicy=new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
                // 总时限也约束持续分块返回的响应，服务端未声明长度时仍逐块检查大小。
                using(var timer=new Timer(_=>request.Abort(),null,5000,Timeout.Infinite))
                using(var response=(HttpWebResponse)request.GetResponse())
                {
                    if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>MaxBytes || response.ContentLength==0)return null;
                    string type=(response.ContentType??"").Split(';')[0].Trim().ToLowerInvariant();
                    if(type!="image/png" && type!="image/jpeg" && type!="image/webp")return null;
                    using(var stream=response.GetResponseStream())
                    using(var data=new MemoryStream())
                    {
                        var buffer=new byte[16384];int read;
                        while((read=stream.Read(buffer,0,buffer.Length))>0)
                        {
                            if(data.Length+read>MaxBytes)return null;
                            data.Write(buffer,0,read);
                        }
                        if(response.ContentLength>=0 && response.ContentLength!=data.Length)return null;
                        return Decode(data,type);
                    }
                }
            }
            catch(Exception){return null;}
            finally{slots.Release();}
        }
        static ImageSource Decode(MemoryStream data,string type)
        {
            if(data.Length<12)return null;
            var b=data.GetBuffer();
            if(type=="image/png" && (b[0]!=137 || Encoding.ASCII.GetString(b,1,7)!="PNG\r\n\x1a\n") ||
                type=="image/jpeg" && (b[0]!=255 || b[1]!=216 || b[2]!=255) ||
                type=="image/webp" && (Encoding.ASCII.GetString(b,0,4)!="RIFF" || Encoding.ASCII.GetString(b,8,4)!="WEBP"))return null;
            data.Position=0;
            var frames=BitmapDecoder.Create(data,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None).Frames;
            if(frames.Count!=1)return null;
            int w=frames[0].PixelWidth,h=frames[0].PixelHeight,side=Math.Min(w,h);
            if(side<=0 || w>MaxPixels || h>MaxPixels)return null;
            data.Position=0;
            var bitmap=new BitmapImage();
            bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
            bitmap.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
            bitmap.StreamSource=data;bitmap.SourceRect=new Int32Rect((w-side)/2,(h-side)/2,side,side);
            if(side>Thumbnail)bitmap.DecodePixelWidth=Thumbnail;
            bitmap.EndInit();
            // 只缓存可跨线程使用的缩略图像素，释放原图与解码流。
            var result=new WriteableBitmap(bitmap);
            result.Freeze();return result;
        }
    }
}
