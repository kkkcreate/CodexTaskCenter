using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        sealed class Attachment
        {
            public string Name,Value,FilePath,Error,RelativeName;
            public bool Image,Loading,Selected;
            public long Size;
            public byte[] RetryBytes;
            public JiraFile Remote;
            public JiraClient Api;
            public Grid Card;
        }
        const int InlineImage=4*1024*1024,InlineText=256*1024;
        readonly List<Attachment> attachments=new List<Attachment>();
        JiraClient ticketApi;
        bool HasFiles {get{return attachments.Any(a=>a.Selected);}}
        bool PreparingFiles {get{return attachments.Any(a=>a.Loading && a.Selected);}}
        static bool IsPicture(string name)
        {
            return Regex.IsMatch(name,@"(?i)\.(png|jpe?g|gif|bmp|webp|tiff?)$");
        }
        static bool TextFile(string name)
        {
            return Regex.IsMatch(name,@"(?i)\.(txt|xaml|md|csv|tsv|json|xml|cs|vue|s?css|less|jsx?|tsx?|mjs|cjs|java|html?|py|sql|sh|kt|log|yml|yaml|ini|toml|go|cpp|c|h|ps1|diff|patch|rs|properties)$");
        }
        static string ImageData(byte[] data)
        {
            if(data.Length<4 || data.Length>64*1024*1024)throw new IOException("图片数据异常或过大。");
            string mime=data[0]==137?"png":data[0]==255?"jpeg":data[0]==71?"gif":null;
            using(var inputStream=new MemoryStream(data))
            {
                var head=BitmapDecoder.Create(inputStream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
                if((long)head.PixelWidth*head.PixelHeight>64000000)throw new IOException("图片分辨率过高，请先缩小。");
                if(mime==null || data.Length>InlineImage)
                {
                    inputStream.Position=0;
                    var source=new BitmapImage();
                    source.BeginInit();source.CacheOption=BitmapCacheOption.OnLoad;
                    source.StreamSource=inputStream;
                    if(data.Length>InlineImage)
                    {
                        if(head.PixelWidth>=head.PixelHeight)source.DecodePixelWidth=Math.Min(2560,head.PixelWidth);
                        else source.DecodePixelHeight=Math.Min(2560,head.PixelHeight);
                    }
                    source.EndInit();source.Freeze();
                    data=EncodePng(source);mime="png";
                    if(data.Length>InlineImage)
                    {
                        var encoder=new JpegBitmapEncoder{QualityLevel=90};
                        encoder.Frames.Add(BitmapFrame.Create(source));
                        using(var jpeg=new MemoryStream()){encoder.Save(jpeg);data=jpeg.ToArray();mime="jpeg";}
                    }
                }
            }
            return "data:image/"+mime+";base64,"+Convert.ToBase64String(data);
        }
        static string PlainAttachment(byte[] bytes)
        {
            using(var reader=new StreamReader(new MemoryStream(bytes),new UTF8Encoding(false,true),true))
            {
                var text=reader.ReadToEnd();
                if(text.Contains('\0'))throw new IOException("无法作为文本读取此文件。");
                return text;
            }
        }
        void AddBytes(string name,byte[] data)
        {
            var a=new Attachment{Name=name,Size=data.Length,Image=IsPicture(name),Selected=true};
            attachments.Add(a);LoadAttachment(a,data);
        }
        void Files(IEnumerable<string> paths)
        {
            if(sending || queuedTurn!=null || Maintaining)return;
            foreach(string path in paths)
            {
                try
                {
                    var file=new FileInfo(path);
                    if(!file.Exists){Say("请选择可读取的文件。");continue;}
                    if(attachments.Any(item=>String.Equals(item.FilePath,file.FullName,StringComparison.OrdinalIgnoreCase)))continue;
                    var a=new Attachment{Name=file.Name,Size=file.Length,FilePath=file.FullName,Selected=true,
                        Image=IsPicture(file.Name) && file.Length<=64*1024*1024};
                    if(!String.IsNullOrEmpty(dir) && file.FullName.StartsWith(dir.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                        a.RelativeName=file.FullName.Substring(dir.TrimEnd('\\').Length+1);
                    attachments.Add(a);LoadAttachment(a,null);
                }
                catch(Exception ex){Say(ex.Message);}
            }
            input.Focus();
        }
        void TicketFiles()
        {
            foreach(var old in attachments.Where(x=>x.Remote!=null).ToArray())RemoveFile(old);
            if(!includeTicket || ticket==null || ticketApi==null)return;
            var files=ticket.Files.ToList();
            foreach(var html in new[]{ticket.RichDescription}.Concat(ticket.Notes.Select(x=>x.Body)))
                foreach(Match tag in Regex.Matches(html??"", @"(?is)<img\b[^>]*>"))
                {
                    var image=JiraRich.ImageFile(ticket,ticketApi,tag.Value,"");
                    if(image!=null)files.Add(image);
                }
            long budget=8*1024*1024;
            foreach(var file in files.Where(f=>!String.IsNullOrEmpty(f.Content)).GroupBy(x=>x.Content).Select(g=>g.First()))
            {
                bool video=Regex.IsMatch(file.Name??"", @"(?i)\.(mp4|mov|mkv|avi|wmv|flv|webm|mp3|wav|m4v)$") ||
                    Regex.IsMatch(file.Type??"", @"(?i)^(audio|video)/");
                long bytes=file.Size<0?1024*1024:file.Size;
                bool include=!video && bytes<=InlineImage && bytes<=budget && (file.Size>=0 || file.IsImage);
                if(include)budget-=bytes;
                var a=new Attachment{Name=file.LocalName,Size=file.Size,Remote=file,Api=ticketApi,Selected=include,
                    Image=file.IsImage && file.Size<=64*1024*1024};
                attachments.Add(a);
                if(include)LoadAttachment(a,null);else DrawFile(a);
            }
        }
        async void LoadAttachment(Attachment a,byte[] supplied)
        {
            if(a.Loading || closed)return;
            a.Loading=true;a.Error=null;a.Selected=true;
            supplied=supplied??a.RetryBytes;a.RetryBytes=null;
            DrawFile(a);
            try
            {
                bool text=supplied!=null || TextFile(a.Name) && a.Size>=0 && a.Size<=InlineText;
                if(a.Image || text)
                {
                    a.Value=await Task.Run(()=>{
                        byte[] bytes=supplied??(a.Remote==null?File.ReadAllBytes(a.FilePath):a.Api.ChatFile(a.Remote));
                        return a.Image?ImageData(bytes):PlainAttachment(bytes);
                    });
                }
            }
            catch(Exception ex)
            {
                a.Error=ex.GetBaseException().Message;
                a.Selected=false;a.RetryBytes=supplied;
            }
            finally
            {
                a.Loading=false;
                if(!closed && attachments.Contains(a))DrawFile(a);
            }
        }
        // 二进制文件通过本机路径交给 Codex。仅在用户发送时下载选中的 Jira 原件。
        async Task PrepareFilePaths()
        {
            foreach(var a in attachments.Where(x=>x.Selected && x.Value==null).ToArray())
            {
                if(a.Remote!=null && a.FilePath==null)
                {
                    string path=Path.Combine(Store.SettingsDir,"Attachments",Guid.NewGuid().ToString("N"),"file-"+a.Remote.LocalName);
                    await Task.Run(()=>{
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        a.Api.Download(a.Remote,path);
                    });
                    a.FilePath=path;
                }
                if(!File.Exists(a.FilePath))throw new IOException("附件不存在，请重新添加 "+a.Name);
            }
        }
        void RemoveFile(Attachment a)
        {
            attachments.Remove(a);
            Get<WrapPanel>("Attached").Children.Remove(a.Card);
            UpdateComposer();
        }
        void EditFile(Attachment a)
        {
            if(a.Loading || sending || queuedTurn!=null)return;
            if(!a.Selected){LoadAttachment(a,null);return;}
            if(a.Value==null)
            {
                if(a.FilePath!=null){try{Locate(a.FilePath);}catch(Exception ex){Say(ex.Message);}}
                else {a.Selected=false;DrawFile(a);}
                return;
            }
            var editor=new TextBox{Text=a.Value,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,Height=240,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            if(!InlinePrompt.Ask(a.Name,"仅修改本次发送的文本内容。",editor,"应用","取消"))return;
            a.Value=editor.Text;a.Size=Encoding.UTF8.GetByteCount(a.Value);DrawFile(a);
        }
        void DrawFile(Attachment a)
        {
            var strip=Get<WrapPanel>("Attached");
            if(a.Card==null)
            {
                a.Card=new Grid{Margin=new Thickness(3,2,6,3),VerticalAlignment=VerticalAlignment.Top};
                strip.Children.Add(a.Card);
            }
            var card=a.Card;
            card.Children.Clear();
            if(a.Image && a.Value!=null)
            {
                var preview=ChatImages.Tile(a.Value,true);
                preview.Width=preview.Height=116;
                preview.Margin=new Thickness(0,4,4,0);
                card.Children.Add(preview);
            }
            else
            {
                string action=a.Loading?"正在读取…":a.Error!=null?"读取失败 · 点击重试":!a.Selected?"＋ 点击附上":a.Value!=null?"编辑文本":a.Remote!=null?"已选择":"本地文件";
                string size=a.Size<0?"":a.Size<1024?a.Size+" B":a.Size<1048576?(a.Size/1024d).ToString("0.#")+" KB":(a.Size/1048576d).ToString("0.#")+" MB";
                var info=new StackPanel{Width=140,Margin=new Thickness(0,0,9,0)};
                info.Children.Add(new TextBlock{Text=a.Name,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12.5,FontWeight=FontWeights.SemiBold});
                info.Children.Add(new TextBlock{Text=action+(size==""?"":" · "+size),FontSize=11,Foreground=a.Error!=null?Brushes.Firebrick:Shade(92),
                    Margin=new Thickness(0,4,0,0),TextTrimming=TextTrimming.CharacterEllipsis});
                var line=new DockPanel();
                line.Children.Add(FileGlyph.For(a.Name,21));
                line.Children.Add(info);
                var chip=new Button{Content=line,Margin=new Thickness(0,4,4,0),Height=60,Background=Shade(244),
                    ToolTip=(a.RelativeName??a.Name)+"\n"+(a.Error??(a.Selected && a.Value==null?"以本机路径提供给 Codex，读取取决于文件权限":action))};
                chip.Click+=(s,e)=>EditFile(a);card.Children.Add(chip);
            }
            var remove=new Button{Content="×",Width=18,Height=18,Padding=new Thickness(0),Margin=new Thickness(0),FontSize=13,
                Foreground=Brushes.White,Background=Shade(110),ToolTip="移除 "+a.Name,VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Right};
            System.Windows.Automation.AutomationProperties.SetName(remove,"移除 "+a.Name);
            remove.Click+=(s,e)=>{RemoveFile(a);input.Focus();};
            card.Children.Add(remove);UpdateComposer();
        }
    }
}
