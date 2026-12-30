using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    internal sealed class SoftwareRelease
    {
        internal const string History="https://github.com/kkkcreate/CodexTaskCenter/releases";
        const string Latest="https://api.github.com/repos/kkkcreate/CodexTaskCenter/releases/latest";
        internal Version Number;
        internal string Name,Url,Digest,Notes,Date;
        internal long Bytes;

        internal static SoftwareRelease Parse(string json)
        {
            var data=new JavaScriptSerializer().Deserialize<Map>(json);
            string tag=Conversation.Str(data,"tag_name")??"";
            Version version;
            if(!Regex.IsMatch(tag,@"\Av\d+\.\d+\.\d+\z") || !Version.TryParse(tag.Substring(1),out version) ||
                !Object.Equals(data["draft"],false) || !Object.Equals(data["prerelease"],false))
                throw new InvalidDataException("没有找到可用的正式版本。");
            string name="CodexTaskCenter-"+version+"-win-x64.zip";
            var asset=SharedServer.Rows(data,"assets").FirstOrDefault(a=>Conversation.Str(a,"name")==name &&
                Conversation.Str(a,"state")=="uploaded" && Conversation.Str(a,"browser_download_url")==History+"/download/"+tag+"/"+name);
            if(asset==null)throw new InvalidDataException("最新版本还没有可下载的 Windows x64 安装包。");
            long bytes;
            string digest=Conversation.Str(asset,"digest")??"";
            if(!Int64.TryParse(Conversation.Str(asset,"size"),out bytes) || bytes<=0 ||
                !Regex.IsMatch(digest,@"\Asha256:[a-fA-F0-9]{64}\z"))
                throw new InvalidDataException("安装包缺少完整的校验信息，请稍后重试。");
            DateTimeOffset published;
            string date=DateTimeOffset.TryParse(Conversation.Str(data,"published_at"),CultureInfo.InvariantCulture,
                DateTimeStyles.None,out published)?published.ToLocalTime().ToString("yyyy-MM-dd")+"  ·  ":"";
            string notes=Regex.Replace((Conversation.Str(data,"body")??"").Trim(),@"(?m)^#{1,6}\s+","").Replace("**","");
            return new SoftwareRelease{Number=version,Name=name,Url=Conversation.Str(asset,"browser_download_url"),
                Digest=digest.Substring(7),Bytes=bytes,Date=date,Notes=notes};
        }
        static HttpWebResponse Request(string url)
        {
            var uri=new Uri(url);
            for(int redirects=0;redirects<=4;redirects++)
            {
                if(uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo.Length!=0 ||
                    !(uri.Host=="api.github.com" || uri.Host=="github.com" ||
                      uri.Host=="release-assets.githubusercontent.com" || uri.Host=="objects.githubusercontent.com"))
                    throw new InvalidDataException("无法确认下载地址，请在 GitHub 上查看发布记录。");
                var request=(HttpWebRequest)WebRequest.Create(uri);
                request.AllowAutoRedirect=false;request.UserAgent="CodexTaskCenter";
                request.Timeout=15000;request.ReadWriteTimeout=30000;
                request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
                var reply=(HttpWebResponse)request.GetResponse();
                if(reply.StatusCode==HttpStatusCode.OK)return reply;
                using(reply)
                {
                    if((int)reply.StatusCode<300 || (int)reply.StatusCode>=400 || String.IsNullOrEmpty(reply.Headers["Location"]))
                        throw new IOException();
                    uri=new Uri(uri,reply.Headers["Location"]);
                }
            }
            throw new IOException();
        }
        internal static SoftwareRelease LatestVersion()
        {
            using(var response=Request(Latest))
            using(var input=new StreamReader(response.GetResponseStream()))
                return Parse(input.ReadToEnd());
        }
        internal void Download(string path,Action<int> progress)
        {
            using(var response=Request(Url))
            using(var stream=response.GetResponseStream())Save(stream,path,progress);
        }
        // 在目标目录内校验临时文件，失败时不覆盖用户原有的安装包。
        internal void Save(Stream input,string path,Action<int> progress)
        {
            string part=Path.Combine(Path.GetDirectoryName(path),Path.GetRandomFileName()+".part");
            bool created=false;
            try
            {
                using(var file=new FileStream(part,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                using(var hash=SHA256.Create())
                {
                    created=true;
                    var buffer=new byte[65536];
                    int count,last=-1;
                    while((count=input.Read(buffer,0,buffer.Length))>0)
                    {
                        if(file.Length+count>Bytes)throw new InvalidDataException("安装包大小不符，已停止下载。");
                        file.Write(buffer,0,count);
                        int percent=(int)(file.Length*100/Bytes);
                        if(progress!=null && percent!=last){progress(percent);last=percent;}
                    }
                    file.Position=0;
                    if(file.Length!=Bytes || !String.Equals(BitConverter.ToString(hash.ComputeHash(file)).Replace("-",""),Digest,
                        StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("安装包校验失败，已丢弃本次下载，请重试。");
                }
                if(File.Exists(path))File.Replace(part,path,null);
                else File.Move(part,path);
                created=false;
            }
            finally{if(created)File.Delete(part);}
        }
    }

    sealed partial class JiraBoard
    {
        SoftwareRelease latestRelease;
        bool updateBusy,updateChecked;
        static readonly Version InstalledVersion=typeof(JiraBoard).Assembly.GetName().Version;
        void SetupSoftwareUpdates()
        {
            UI<ContentControl>("UpdateIcon").Content=ActionIcons.Icon(ActionIcons.Refresh,Btn("CheckUpdate").Foreground);
            Label("InstalledVersion").Text="当前版本 "+InstalledVersion.ToString(3)+"  ·  Windows x64";
            Btn("CheckUpdate").Click+=(s,e)=>CheckUpdate();
            Btn("SaveUpdate").Click+=(s,e)=>DownloadUpdate();
            Btn("ReleaseHistory").Click+=(s,e)=>{
                try{Process.Start(new ProcessStartInfo(SoftwareRelease.History){UseShellExecute=true});}
                catch{Label("UpdateStatus").Text="无法打开系统浏览器，请稍后重试。";}
            };
        }
        void UpdateProgress(bool busy,string text)
        {
            updateBusy=busy;
            Btn("CheckUpdate").IsEnabled=!busy;
            Btn("SaveUpdate").IsEnabled=!busy && latestRelease!=null;
            Label("UpdateStatus").Text=text;
            Show("UpdateProgress",busy);
        }
        void ShowRelease(SoftwareRelease release)
        {
            latestRelease=release;updateChecked=true;
            Label("ReleaseVersion").Text="最新版本 "+release.Number;
            Label("ReleaseDetails").Text=release.Date+(release.Bytes/1048576.0).ToString("0.##")+" MB  ·  ZIP";
            Label("ReleaseNotes").Text=release.Notes;
            Show("NotesSection",!String.IsNullOrWhiteSpace(release.Notes));
            Show("ReleaseBox",true);
            UpdateProgress(false,release.Number>new Version(InstalledVersion.ToString(3))?"有新版本可下载":"当前已是最新版本");
        }
        async void CheckUpdate()
        {
            if(updateBusy || closed)return;
            updateChecked=true;latestRelease=null;
            Show("ReleaseBox",false);
            UI<ProgressBar>("UpdateProgress").IsIndeterminate=true;
            UpdateProgress(true,"正在检查更新…");
            try
            {
                var release=await Task.Run(()=>SoftwareRelease.LatestVersion());
                if(!closed)ShowRelease(release);
            }
            catch(InvalidDataException ex){if(!closed)UpdateProgress(false,ex.Message);}
            catch(Exception){if(!closed)UpdateProgress(false,"检查失败，请检查网络后重试，或查看 GitHub 发布记录。");}
        }
        async void DownloadUpdate()
        {
            var release=latestRelease;
            if(updateBusy || release==null || closed)return;
            string path;
            try{path=DownloadDialog.Choose(Window.GetWindow(Root),release.Name,"下载安装包");}
            catch{UpdateProgress(false,"无法打开保存对话框，请重试。");return;}
            if(path==null || closed)return;
            if(!String.Equals(Path.GetExtension(path),".zip",StringComparison.OrdinalIgnoreCase))
            {UpdateProgress(false,"请以 .zip 格式保存安装包。");return;}
            var bar=UI<ProgressBar>("UpdateProgress");
            bar.IsIndeterminate=false;bar.Value=0;
            UpdateProgress(true,"正在下载安装包…");
            try
            {
                var progress=new Progress<int>(p=>{if(!closed && updateBusy && release==latestRelease)bar.Value=p;});
                await Task.Run(()=>release.Download(path,((IProgress<int>)progress).Report));
                if(!closed)UpdateProgress(false,"下载完成，SHA-256 校验通过。已保存到 "+path);
            }
            catch(InvalidDataException ex){if(!closed)UpdateProgress(false,ex.Message);}
            catch(Exception){if(!closed)UpdateProgress(false,"下载失败，请检查网络和保存位置，或查看 GitHub 发布记录。");}
        }
    }
}
