using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace TaskCenter
{
    static partial class FileReferences
    {
        static bool Absolute(string path){return path.Length>=3 && path[1]==':' && path[2]=='/';}
        static string Token(string path){return "@\""+(Absolute(path)?"":"./")+path+"\"";}
        static string Root(string folder){return String.IsNullOrWhiteSpace(folder)?"":folder.Replace('\\','/').TrimEnd('/')+"/";}
        static string Encode(string text){return WebUtility.HtmlEncode(text);}

        // Windows HTML 剪贴板的偏移量按 UTF-8 字节计算，中文和表情不能按字符计数。
        static string ClipboardHtml(string fragment)
        {
            const string header="Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
            const string before="<html>\r\n<body>\r\n<!--StartFragment-->",after="<!--EndFragment-->\r\n</body>\r\n</html>";
            int start=String.Format(CultureInfo.InvariantCulture,header,0,0,0,0).Length;
            int from=start+before.Length,to=from+Encoding.UTF8.GetByteCount(fragment);
            return String.Format(CultureInfo.InvariantCulture,header,start,to+after.Length,from,to)+before+fragment+after;
        }
        internal static void WriteClipboard(IDataObject data,string text,string folder)
        {
            string plain=text;
            if(Contains(text))
            {
                var html=new StringBuilder("<p data-pm-slice=\"1 1 []\">");
                int offset=0;
                plain=pathPattern.Replace(text,m=>{
                    html.Append(Encode(text.Substring(offset,m.Index-offset)).Replace("\n","<br>"));
                    offset=m.Index+m.Length;
                    string path=m.Groups["file"].Value;
                    string label=path.Substring(path.LastIndexOf('/')+1);
                    string full=Encode(Absolute(path)?path:Root(folder)+path);
                    string name=Encode(label);
                    html.Append("<span at-mention-label=\"").Append(name).Append("\" at-mention-path=\"").Append(Encode(path))
                        .Append("\" at-mention-fs-path=\"").Append(full).Append("\" data-prompt-link-href=\"").Append(full)
                        .Append("\" data-prompt-link-label=\"").Append(name)
                        .Append("\" data-appearance=\"inline-mention\" data-layout=\"inline-flow\" data-font-weight=\"medium\" data-tone=\"accent\" data-interactive=\"\" data-underline-on-hover=\"\">")
                        .Append("<span contenteditable=\"false\"></span><span>").Append(name).Append("</span></span>");
                    return label;
                });
                html.Append(Encode(text.Substring(offset)).Replace("\n","<br>")).Append("</p>");
                data.SetData(DataFormats.Html,ClipboardHtml(html.ToString()),false);
            }
            data.SetData(DataFormats.UnicodeText,plain);
            data.SetData(DataFormats.Text,plain);
        }
        internal static void Copy(string text,string folder)
        {
            if(!Contains(text)){Clipboard.SetText(text);return;}
            var data=new DataObject();
            WriteClipboard(data,text,folder);
            Clipboard.SetDataObject(data,true);
        }

        static string Attribute(string tag,string key)
        {
            var match=Regex.Match(tag,@"\s"+key+@"\s*=\s*([""'])(.*?)\1",RegexOptions.IgnoreCase);
            return WebUtility.HtmlDecode(match.Groups[2].Value).Replace('\\','/');
        }
        static string Resolve(string tag,string folder,string repository)
        {
            string path=Attribute(tag,"at-mention-fs-path");
            if(path=="")path=Attribute(tag,"data-prompt-link-href");
            if(path=="")path=Attribute(tag,"at-mention-path");
            if(path.StartsWith("./"))path=path.Substring(2);
            if(path.Length==0 || path.StartsWith("/") || (Absolute(path) && !Regex.IsMatch(path,@"^[a-zA-Z]:/")))return null;
            string tail=Absolute(path)?path.Substring(3):path;
            if(Regex.IsMatch(tail,@"[\x00-\x1f:""<>|?*]") || tail.Split('/').Any(x=>x=="" || x=="." || x==".."))return null;
            // 基准项目的引用随独立工作区切换，其他目录的文件保留完整路径。
            foreach(string root in new[]{Root(folder),Root(repository)})
                if(root.Length>0 && path.StartsWith(root,StringComparison.OrdinalIgnoreCase))return path.Substring(root.Length);
            return path;
        }
        // 只读取与可见文字吻合的文件引用属性，保留 Unicode 文本中的换行和空格，不加载网页内容。
        static string DecodeMentions(string html,string text,string folder,string repository)
        {
            const string start="<!--StartFragment-->",end="<!--EndFragment-->";
            int from=html.IndexOf(start,StringComparison.OrdinalIgnoreCase);
            if(from<0)from=html.IndexOf('<');else from+=start.Length;
            if(from<0)return null;
            int to=html.IndexOf(end,from,StringComparison.OrdinalIgnoreCase);
            var fragment=html.Substring(from,(to<0?html.Length:to)-from);
            var result=new StringBuilder();
            int caret=0,copied=0;
            foreach(Match part in Regex.Matches(fragment,@"<[^<>]*>|[^<]+|<"))
            {
                string value=part.Value;
                if(value.StartsWith("<") && value.Length>1)
                {
                    if(!value.StartsWith("<span ",StringComparison.OrdinalIgnoreCase))continue;
                    string label=Attribute(value,"at-mention-label");
                    if(label=="")label=Attribute(value,"data-prompt-link-label");
                    if(label=="")continue;
                    string path=Resolve(value,folder,repository);
                    if(path==null || label!=path.Substring(path.LastIndexOf('/')+1))continue;
                    while(caret<text.Length && Char.IsWhiteSpace(text[caret]))caret++;
                    if(caret<copied || String.CompareOrdinal(text,caret,label,0,label.Length)!=0)return null;
                    result.Append(text,copied,caret-copied).Append(Token(path));
                    copied=caret+label.Length;
                }
                else foreach(char c in WebUtility.HtmlDecode(value))
                {
                    if(Char.IsWhiteSpace(c))continue;
                    while(caret<text.Length && Char.IsWhiteSpace(text[caret]))caret++;
                    if(caret>=text.Length || text[caret++]!=c)return null;
                }
            }
            if(copied==0 || caret<copied)return null;
            return result.Append(text,copied,text.Length-copied).ToString();
        }
        static void PutText(RichTextBox editor,string value)
        {
            if(value.Length==0)return;
            // 普通换行保持行内排版，避免粘贴时产生额外段间距。
            var run=new Run(value,editor.Selection.Start);
            var end=run.ElementEnd.GetInsertionPosition(LogicalDirection.Forward);
            editor.Selection.Select(end,end);
        }
        internal static bool TryPaste(RichTextBox editor,IDataObject data,string text,string folder,string repository)
        {
            if(text.Length==0 || text.Length>65536)return false;
            string value=null;
            if(data.GetDataPresent(DataFormats.Html,false))
            {
                string html=data.GetData(DataFormats.Html,false) as string;
                if(html!=null && html.Length<=1024*1024 && (html.Contains("at-mention-path") || html.Contains("at-mention-fs-path") || html.Contains("data-prompt-link-label")))
                    value=DecodeMentions(html,text,folder,repository);
            }
            if(value==null && text.Length<2000 && Contains(text))value=text;
            if(value==null)return false;
            value=value.Replace("\r\n","\n").Replace('\r','\n');
            using(editor.DeclareChangeBlock())
            {
                editor.Selection.Text="";
                int at=0;
                foreach(Match m in pathPattern.Matches(value))
                {
                    PutText(editor,value.Substring(at,m.Index-at));
                    Insert(editor,editor.Selection.Start,editor.Selection.End,m.Groups["file"].Value);
                    at=m.Index+m.Length;
                }
                PutText(editor,value.Substring(at));
            }
            return true;
        }
    }
}
