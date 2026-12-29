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
            public string Name,Value,FilePath,Error,RelativeName,OriginalText;
            public bool Image,Loading,Selected,Edited,AddedByUser;
            // 来源在添加时确定，不能用文件名、下载状态或当前工单引用推断。
            public bool DraftContent {get{return Edited || AddedByUser && (Remote==null || Selected);}}
            public long Size;
            public byte[] RetryBytes,Original;
            public JiraFile Remote;
            public JiraClient Api;
            public Grid Card;
            public bool EditableTxt {get{return Size>=0 && Size<=EditableText && String.Equals(Path.GetExtension(Name),".txt",StringComparison.OrdinalIgnoreCase);}}
        }
        const int InlineImage=4*1024*1024,InlineText=256*1024,EditableText=4*1024*1024;
        readonly List<Attachment> attachments=new List<Attachment>();
        JiraClient ticketApi;
        Attachment ticketText;
        string editedTicketText;
        bool ticketTextWanted;
        bool IncludeTicket {get{return ticketText!=null || (ticketTextWanted && attachments.Any(a=>a.Remote!=null));}}
        bool HasTicketMaterial
        {
            get
            {
                if(ticket==null)return false;
                if(IncludeTicket || editedTicketText!=null || ticket.ChatDetails.Length>0)return true;
                if(ticketApi==null)return false;
                return ticket.Files.Any(file=>!String.IsNullOrWhiteSpace(file.Content)) ||
                    (ticket.RichDescription??"").IndexOf("<img",StringComparison.OrdinalIgnoreCase)>=0 ||
                    ticket.Notes.Any(n=>n.Kind=="注释" && (n.Body??"").IndexOf("<img",StringComparison.OrdinalIgnoreCase)>=0);
            }
        }
        internal bool HasManualFiles {get{return attachments.Any(a=>a.DraftContent);}}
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
            var a=new Attachment{Name=name,Size=data.Length,Image=IsPicture(name),Selected=true,AddedByUser=true};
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
                    if(!file.Exists){ChatError(new FileNotFoundException("所选文件不存在或不可读取。",path),"添加文件失败");continue;}
                    if(attachments.Any(item=>String.Equals(item.FilePath,file.FullName,StringComparison.OrdinalIgnoreCase)))continue;
                    var a=new Attachment{Name=file.Name,Size=file.Length,FilePath=file.FullName,Selected=true,AddedByUser=true,
                        Image=IsPicture(file.Name) && file.Length<=64*1024*1024};
                    if(!String.IsNullOrEmpty(dir) && file.FullName.StartsWith(dir.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                        a.RelativeName=file.FullName.Substring(dir.TrimEnd('\\').Length+1);
                    attachments.Add(a);LoadAttachment(a,null);
                }
                catch(Exception ex){ChatError(ex);}
            }
            input.Focus();
        }
        void ClearTicketFiles()
        {
            ticketTextWanted=false;
            foreach(var a in attachments.Where(a=>a==ticketText || a.Remote!=null).ToArray())RemoveFile(a);
        }
        void RefreshTicketText()
        {
            // 仅在用户尚未编辑时同步工单。排队和发送期间固定本次附件内容。
            if(!ticketTextWanted || ticket==null || sending || queuedTurn!=null)return;
            if(editedTicketText!=null && SameDraftText(editedTicketText,ticket.ChatDetails))editedTicketText=null;
            if(ticketText!=null && ticketText.Edited && editedTicketText!=null)return;
            string value=editedTicketText??ticket.ChatDetails;
            if(String.IsNullOrWhiteSpace(value))
            {
                if(ticketText!=null)RemoveFile(ticketText,false);
                return;
            }
            if(ticketText==null)
            {
                ticketText=new Attachment{Name=ticket.Key+".txt",Selected=true};
                attachments.Insert(0,ticketText);
            }
            if(ticketText.Value!=value || ticketText.Edited!=(editedTicketText!=null))SetFileText(ticketText,value,editedTicketText!=null);
        }
        void SetFileText(Attachment a,string text,bool edited)
        {
            a.Value=text;a.Size=Encoding.UTF8.GetByteCount(text);a.Edited=edited;
            DrawFile(a);
        }
        static bool SameDraftText(string left,string right)
        {
            // 编辑框可能把换行转换为 Windows 格式。保留正文中的缩进和空格。
            return left==right || left!=null && right!=null &&
                left.Replace("\r\n","\n").Replace('\r','\n')==right.Replace("\r\n","\n").Replace('\r','\n');
        }
        void RestoreRemoteText(Attachment a)
        {
            a.Edited=false;a.Size=a.Remote.Size;
            a.Value=a.Size>=0 && a.Size<=InlineText?a.OriginalText:null;
            a.OriginalText=null;
        }
        void TicketFiles()
        {
            if(ticket==null || IncludeTicket)return;
            ticketTextWanted=true;
            RefreshTicketText();
            if(ticketText!=null)Get<ScrollViewer>("AttachmentStrip").ScrollToLeftEnd();
            // 单独移除工单文本后重新勾选时，保留用户对其余工单附件的选择。
            if(ticketApi==null || attachments.Any(a=>a.Remote!=null))return;
            var files=ticket.Files.ToList();
            foreach(var html in new[]{ticket.RichDescription}.Concat(ticket.Notes.Where(x=>x.Kind=="注释").Select(x=>x.Body)))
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
                        if(!a.Image)return PlainAttachment(bytes);
                        var image=ImageData(bytes);
                        // 上传可以压缩，预览与下载始终读取粘贴或选择时的原图。
                        if(bytes.Length>InlineImage || (bytes[0]!=137 && bytes[0]!=255 && bytes[0]!=71))a.Original=bytes;
                        return image;
                    });
                }
            }
            catch(Exception ex)
            {
                a.Error=ex.GetBaseException().Message;
                if(!closed && attachments.Contains(a))ChatError(ex,"读取附件失败");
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
        bool ConfirmRemoveFile(Attachment a)
        {
            return attachments.Contains(a) && InlinePrompt.ConfirmRemoval("确认移除附件？",
                "将从本条消息中移除「"+a.Name+"」，不会删除本地文件或 Jira 上的附件。","确认移除") &&
                !closed && attachments.Contains(a);
        }
        void RemoveFile(Attachment a,bool manual=true)
        {
            attachments.Remove(a);
            Get<WrapPanel>("Attached").Children.Remove(a.Card);
            if(a==ticketText){ticketText=null;if(manual)ticketTextWanted=false;UpdatePlus();}
            else if(a.Remote!=null)UpdatePlus();
            else UpdateComposer();
        }
        async void EditFile(Attachment a)
        {
            if(a.Loading || sending || queuedTurn!=null)return;
            if(!a.Selected)
            {
                if(a.Remote!=null && a.Error==null)a.AddedByUser=true;
                LoadAttachment(a,null);return;
            }
            string before=a.Value;
            if(before==null && a.EditableTxt)
            {
                // 较大的 TXT 默认仍按文件路径发送，只有主动编辑并应用后才发送文本副本。
                bool wasVisible=Root.IsVisible;
                a.Loading=true;DrawFile(a);
                try
                {
                    before=await Task.Run(()=>PlainAttachment(a.Remote==null?File.ReadAllBytes(a.FilePath):a.Api.ChatFile(a.Remote,EditableText)));
                }
                catch(Exception ex){if(!closed)ChatError(ex,"无法编辑文本");return;}
                finally
                {
                    a.Loading=false;
                    if(!closed && attachments.Contains(a))DrawFile(a);
                }
                if(closed || (wasVisible && !Root.IsVisible) || !attachments.Contains(a))return;
            }
            if(before==null)
            {
                if(a.FilePath!=null){try{Locate(a.FilePath);}catch(Exception ex){ChatError(ex);}}
                else {a.Selected=false;DrawFile(a);}
                return;
            }
            string value=InlinePrompt.EditAttachment(a.Name,before);
            if(closed || !attachments.Contains(a))return;
            if(value!=null && !SameDraftText(value,before))
            {
                if(a==ticketText && !Ticket.HasText(value))
                {
                    if(ConfirmRemoveFile(a)){editedTicketText=null;RemoveFile(a);}
                }
                else if(a==ticketText)
                {
                    var original=ticket.ChatDetails;
                    editedTicketText=SameDraftText(value,original)?null:value;
                    SetFileText(a,editedTicketText??original,editedTicketText!=null);
                }
                else if(a.Remote!=null && a.Edited && SameDraftText(value,a.OriginalText))
                {
                    RestoreRemoteText(a);DrawFile(a);
                }
                else
                {
                    if(a.Remote!=null && !a.Edited)a.OriginalText=before;
                    SetFileText(a,value,true);
                }
            }
            input.Focus();
        }
        internal const double CardSize=122,CardStep=CardSize+8;
        Button FileTile(Attachment a)
        {
            string action;
            if(a.Loading)action="正在读取…";
            else if(a.Error!=null)action="点击重试";
            else if(!a.Selected)action="＋ 点击附上";
            else if(a==ticketText)action="Jira 任务要求";
            else if(a.Value!=null || a.EditableTxt)action=a.Edited?"已编辑 · 点击修改":"点击可编辑";
            else action=a.Remote!=null?"已选择":"打开文件位置";
            var body=new DockPanel{Width=CardSize,Height=CardSize,Clip=new RectangleGeometry(new Rect(0,0,CardSize,CardSize),11,11)};
            var label=new DockPanel{Margin=new Thickness(9,0,8,0)};
            label.Children.Add(FileGlyph.For(a.Name,13));
            label.Children.Add(new TextBlock{Text=a.Name,FontSize=12,Foreground=Shade(42),TextWrapping=TextWrapping.NoWrap,
                TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
            var footer=new Border{Height=32,Background=Brushes.White,Child=label};
            DockPanel.SetDock(footer,Dock.Bottom);body.Children.Add(footer);
            var top=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            var chip=new Button{Style=(Style)Root.FindResource("fileRow"),Margin=new Thickness(0),Padding=new Thickness(0)};
            var icon=FileGlyph.For(a.Name,22);icon.Margin=new Thickness(0);top.Children.Add(icon);
            if(a.Loading || !a.Selected || a.Error!=null || a.Remote!=null || a.Value!=null || a.EditableTxt)
                top.Children.Add(new TextBlock{Text=action,Foreground=a.Error!=null?Brushes.Firebrick:a==ticketText?new SolidColorBrush(Color.FromRgb(20,96,174)):Shade(91),FontSize=11,Margin=new Thickness(0,6,0,0)});
            if(a==ticketText)
            {
                if(a.Edited)
                {
                    var ink=new SolidColorBrush(Color.FromRgb(7,102,189));
                    var hover=new SolidColorBrush(Color.FromRgb(0,78,155));
                    var edited=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,Height=18,Margin=new Thickness(0,2,0,0)};
                    var pencil=ActionIcons.Icon(ActionIcons.Edit,ink);
                    var link=new TextBlock{Text="已编辑",FontSize=11,Foreground=ink,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,0,0,0)};
                    edited.Children.Add(new Viewbox{Width=12,Height=12,Child=pencil});
                    edited.Children.Add(link);
                    top.Children.Add(edited);
                    chip.Cursor=System.Windows.Input.Cursors.Hand;
                    Action<bool> highlight=active=>{
                        pencil.Fill=link.Foreground=active?hover:ink;
                        link.TextDecorations=active?TextDecorations.Underline:null;
                    };
                    chip.MouseEnter+=(s,e)=>highlight(true);
                    chip.MouseLeave+=(s,e)=>highlight(chip.IsKeyboardFocused);
                    chip.IsKeyboardFocusedChanged+=(s,e)=>highlight(chip.IsKeyboardFocused || chip.IsMouseOver);
                    action+=" 已编辑，点击继续修改";
                }
                else
                {
                    top.Children.Add(new TextBlock{Text="点击可编辑",Foreground=Shade(113),FontSize=11,
                        HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,2,0,0)});
                    action+=" 点击可编辑";
                }
            }
            body.Children.Add(new Border{Background=a==ticketText?new SolidColorBrush(Color.FromRgb(240,246,253)):Shade(246),Child=top});
            var frame=new Grid();
            frame.Children.Add(body);
            frame.Children.Add(new Border{BorderThickness=new Thickness(1),BorderBrush=Shade(229),CornerRadius=new CornerRadius(11),IsHitTestVisible=false});
            chip.Content=frame;
            System.Windows.Automation.AutomationProperties.SetName(chip,a.Name+" "+action);
            chip.Click+=(s,e)=>EditFile(a);
            return chip;
        }
        void DrawFile(Attachment a)
        {
            var strip=Get<WrapPanel>("Attached");
            if(a.Card==null)
            {
                a.Card=new Grid{Width=CardStep,Height=CardStep,Background=Brushes.Transparent};
                strip.Children.Insert(attachments.IndexOf(a),a.Card);
            }
            var card=a.Card;
            card.Children.Clear();
            FrameworkElement tile=a.Image && a.Value!=null?ChatImages.Tile(a.Value,true,a.Name,a.Original):FileTile(a);
            if(tile is ImageTile)((ImageTile)tile).Group=strip.Children.OfType<Grid>().SelectMany(c=>c.Children.OfType<ImageTile>());
            tile.Width=tile.Height=CardSize;
            tile.Margin=new Thickness(4);
            card.Children.Add(tile);
            var remove=new Button{Content="×",Style=(Style)Root.FindResource("removeFile"),Focusable=false};
            System.Windows.Automation.AutomationProperties.SetName(remove,"移除 "+a.Name);
            remove.Click+=(s,e)=>{if(ConfirmRemoveFile(a))RemoveFile(a);input.Focus();};
            card.Children.Add(remove);UpdateComposer();
        }
    }
}
