using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        static bool LongPaste(string text)
        {
            return text.Length>=2000 || text.Count(c=>c=='\n')>=40;
        }
        static byte[] PastedBitmap(BitmapSource source)
        {
            if(source==null)throw new IOException("无法读取剪贴板图片。");
            // Windows 位图的保留字节有时全为零，按透明通道编码会得到一张空图。
            if(source.Format==PixelFormats.Bgra32 || source.Format==PixelFormats.Pbgra32)
            {
                int stride=checked(source.PixelWidth*4);
                var pixels=new byte[checked(stride*source.PixelHeight)];
                source.CopyPixels(pixels,stride,0);
                bool opaque=false;
                for(int i=3;i<pixels.Length;i+=4)if(pixels[i]!=0){opaque=true;break;}
                if(!opaque)source=BitmapSource.Create(source.PixelWidth,source.PixelHeight,96,96,PixelFormats.Bgr32,null,pixels,stride);
            }
            return EncodePng(source);
        }
        internal static byte[] EncodePng(BitmapSource source)
        {
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using(var buffer=new MemoryStream()){encoder.Save(buffer);return buffer.ToArray();}
        }
        static byte[] ClipboardBytes(object value)
        {
            var bytes=value as byte[];
            if(bytes!=null)return bytes;
            var source=value as Stream;
            if(source==null)return null;
            if(source.CanSeek)source.Position=0;
            using(var output=new MemoryStream()){source.CopyTo(output);return output.ToArray();}
        }
        bool PasteAttachment(IDataObject data)
        {
            if(data==null || input.IsReadOnly || sending || queuedTurn!=null)return false;
            try
            {
                if(data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files=data.GetData(DataFormats.FileDrop) as string[];
                    if(files!=null && files.Length>0){Files(files);return true;}
                }
                // 优先读取应用提供的原始 PNG，保留真实的半透明像素。
                foreach(var format in new[]{"PNG","image/png"})
                {
                    if(!data.GetDataPresent(format,false))continue;
                    var png=ClipboardBytes(data.GetData(format,false));
                    if(png==null || png.Length<8)continue;
                    AddBytes("截图.png",png);return true;
                }
                if(data.GetDataPresent(DataFormats.Bitmap))
                {
                    var bitmap=data.GetData(DataFormats.Bitmap) as BitmapSource;
                    if(bitmap==null)bitmap=Clipboard.GetImage();
                    if(bitmap!=null){AddBytes("截图.png",PastedBitmap(bitmap));return true;}
                }
                var text=data.GetData(DataFormats.UnicodeText) as string;
                if(text!=null && FileReferences.TryPaste(input,data,text,dir,workspace==null?null:workspace.Repository))return true;
                if(text!=null && LongPaste(text))
                {
                    AddBytes("粘贴的文本-"+DateTime.Now.ToString("HHmmss")+".txt",Encoding.UTF8.GetBytes(text));
                    return true;
                }
                return false;
            }
            catch(Exception ex){ChatError(ex);return true;}
        }
        bool PasteClipboard()
        {
            try{return PasteAttachment(Clipboard.GetDataObject());}
            catch(Exception ex){ChatError(ex,"剪贴板正忙，请重新粘贴");return true;}
        }
    }
}
