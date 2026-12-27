using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media.Imaging;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        internal void RevealPictureChat(ChatView chat)
        {
            if(current==chat && selected!=null && UI<FrameworkElement>("ChatHost").Visibility!=Visibility.Visible)
                Layout(true);
        }
    }
    sealed partial class ChatView
    {
        internal static ChatView ImageOwner(FrameworkElement element)
        {
            return views.LastOrDefault(v=>!v.closed && v.Root.IsAncestorOf(element));
        }
        internal bool AcceptPicture {get{return !closed && !Archived && !input.IsReadOnly;}}
        internal void InsertPicture(string name,byte[] data)
        {
            if(!AcceptPicture)return;
            HideSide();
            AddBytes(name,data);
            input.Focus();
        }
        internal void OpenPictureTab(string name,FrameworkElement page,BitmapSource original)
        {
            if(closed)return;
            var tab=AddSideTab(PageType.Picture,name);
            tab.Page=page;
            var preview=new StackPanel{Width=298};
            preview.Children.Add(new TextBlock{Text=name,FontSize=12,Foreground=Shade(39),TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,2,0,6)});
            var image=new Image{Source=original,Height=194,Stretch=System.Windows.Media.Stretch.Uniform,StretchDirection=StretchDirection.DownOnly};
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(image,System.Windows.Media.BitmapScalingMode.HighQuality);
            preview.Children.Add(image);
            TabCard(tab,preview);
            ShowSideTab(tab);
        }
        void TabCard(SideTab tab,FrameworkElement preview)
        {
            tab.Header.ToolTip=new ToolTip{Template=(ControlTemplate)Root.FindResource("imageTabCard"),Content=preview,
                Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,HorizontalOffset=-12,VerticalOffset=-10};
            ToolTipService.SetInitialShowDelay(tab.Header,400);
            tab.Header.ToolTipOpening+=(s,e)=>{if(selectedTab==tab)e.Handled=true;};
        }
    }
    static partial class ChatImages
    {
        internal static void OpenTab(ChatView chat,BitmapSource bitmap,string path,string name)
        {
            new PictureActions(name,path,to=>File.Copy(path,to,true),null,bitmap,chat).ShowTab();
        }
        // 同时提供无损 PNG 和系统位图，让粘贴目标能够保留透明通道。
        static void CopyBitmap(BitmapSource bitmap)
        {
            var data=new DataObject();
            data.SetImage(bitmap);
            data.SetData("PNG",new MemoryStream(ChatView.EncodePng(bitmap)));
            Clipboard.SetDataObject(data,true);
        }
        sealed class PictureActions
        {
            readonly string name;
            string path;
            readonly Action<string> save;
            readonly Func<BitmapSource> load;
            readonly BitmapSource original;
            readonly ChatView owner;
            readonly Panel panel;
            bool working;
            internal PictureActions(string name,string path,Action<string> save,Func<BitmapSource> load,BitmapSource original=null,ChatView owner=null)
            {
                this.name=String.IsNullOrWhiteSpace(name)?"图像.png":Path.GetFileName(name);
                this.path=path;this.save=save;this.load=load;this.original=original;this.owner=owner;
                panel=InlinePrompt.Owner;
            }
            ChatView Target(FrameworkElement element)
            {
                return owner??ChatView.ImageOwner(element)??(panel.Board==null?null:panel.Board.ActiveChat);
            }
            enum Command { Copy,Download,OpenTab,Attach,Locate }
            internal void Attach(FrameworkElement element,int? overlay=null)
            {
                var menu=new ContextMenu{Style=(Style)panel.Window.FindResource("Flyout"),FontSize=12,MinWidth=162};
                Action<Command> run=action=>Run(action,element,overlay);
                Choice(menu,"复制图像",()=>run(Command.Copy));
                Choice(menu,"下载副本",()=>run(Command.Download));
                Choice(menu,"在新标签页中打开图像",()=>run(Command.OpenTab));
                Choice(menu,"添加到聊天",()=>run(Command.Attach));
                Choice(menu,"在资源管理器中打开",()=>run(Command.Locate));
                menu.Opened+=(s,e)=>{
                    var chat=Target(element);
                    ((MenuItem)menu.Items[2]).IsEnabled=chat!=null;
                    ((MenuItem)menu.Items[3]).IsEnabled=chat!=null && chat.AcceptPicture;
                };
                element.ContextMenu=menu;
            }
            async void Run(Command command,FrameworkElement element,int? overlay=null)
            {
                if(working || (overlay.HasValue && overlay!=generation))return;
                working=true;
                var w=panel.Window;
                try
                {
                    if(overlay.HasValue && (command==Command.Download || command==Command.Locate) && download!=null)
                    {
                        SaveImage(w,command==Command.Locate);
                        return;
                    }
                    var chat=Target(element);
                    if(command==Command.Download || command==Command.Locate)
                    {
                        bool locate=command==Command.Locate;
                        if(locate && File.Exists(path)){OpenLocal(path,false);return;}
                        string file=save==null?Path.ChangeExtension(name,".png"):name;
                        string to=locate?null:DownloadDialog.Choose(w,file,"另存原图");
                        if(!locate && to==null)return;
                        if(!locate && !String.Equals(Path.GetExtension(to),Path.GetExtension(file),StringComparison.OrdinalIgnoreCase))
                            throw new IOException("请选择与原图相同的文件格式。");
                        var write=save??(dest=>File.WriteAllBytes(dest,ChatView.EncodePng(original)));
                        if(locate)path=await Task.Run(()=>PreviewCopy(file,write));
                        else if(!String.Equals(to,path,StringComparison.OrdinalIgnoreCase))await Task.Run(()=>write(to));
                        if(locate)OpenLocal(path,false);
                        else if(panel.Board!=null)panel.Board.ReportResult("图片已保存到 "+to);
                        return;
                    }
                    // 缩略图只在实际执行命令时取原件，不把卡片上的裁切图交给剪贴板。
                    var bitmap=original??await Task.Run(load);
                    if(overlay.HasValue && overlay!=generation)return;
                    if(command==Command.Copy){CopyBitmap(bitmap);if(panel.Board!=null)panel.Board.ReportResult("已复制图片");return;}
                    if(chat==null)return;
                    byte[] bytes=null;
                    if(command==Command.Attach)
                    {
                        if(!chat.AcceptPicture)return;
                        bytes=await Task.Run(()=>ChatView.EncodePng(bitmap));
                        if(!chat.AcceptPicture || (overlay.HasValue && overlay!=generation))return;
                    }
                    if(!element.IsLoaded || chat!=Target(element))return;
                    if(overlay.HasValue)Get<Button>(w,"ImageClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(panel.Board!=null)panel.Board.RevealPictureChat(chat);
                    if(command==Command.Attach)chat.InsertPicture(Path.ChangeExtension(name,".png"),bytes);
                    else new PictureActions(name,path,save,null,bitmap,chat).ShowTab();
                }
                catch(Exception ex)
                {
                    if(panel.Board!=null)panel.Board.ReportError("图片操作失败",ex);
                }
                finally{working=false;}
            }
            internal void ShowTab()
            {
                Grid page;
                using(var stream=typeof(ChatImages).Assembly.GetManifestResourceStream("ImageTab.xaml"))
                    page=(Grid)XamlReader.Load(stream);
                var w=panel.Window;
                page.Resources[typeof(Button)]=Get<Grid>(w,"ImageLayer").Resources[typeof(Button)];
                page.Resources["ImageDropArrow"]=Get<Grid>(w,"ImageLayer").Resources["ImageDropArrow"];
                var image=Get<Image>(page,"ImagePreview");
                image.Source=original;
                Attach(image);
                var viewport=new PictureViewport(page,w);
                Get<Button>(page,"ImageSave").Click+=(s,e)=>Run(Command.Download,image);
                var info=Get<Button>(page,"PictureInfo");
                info.ToolTip=name;
                info.Click+=(s,e)=>{
                    var menu=Menu(page,"PictureInfo",true);
                    Choice(menu,original.PixelWidth+" × "+original.PixelHeight+" 像素",null);
                    Choice(menu,"复制图像",()=>Run(Command.Copy,image));
                    Choice(menu,"在资源管理器中打开",()=>Run(Command.Locate,image));
                    DropMenu.Toggle(menu);
                };
                owner.OpenPictureTab(name,page,original);
                viewport.Scale(0);
            }
        }
    }
}
