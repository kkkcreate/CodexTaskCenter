using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal sealed class MessageLink
        {
            internal int Start,End;
            internal Uri Address;
        }
        static readonly Regex addressCandidate=new Regex(
            @"(?<![a-z0-9_@./\\:+-])(?:https?://|(?:localhost|\[::1\])(?=[:/])|[a-z0-9][a-z0-9.-]*\.(?=[a-z0-9]))[^\s<>""'\x60，。！？；：、（）《》【】“”‘’]+",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

        internal static IEnumerable<MessageLink> MessageLinks(string text)
        {
            if(String.IsNullOrEmpty(text))yield break;
            foreach(Match match in addressCandidate.Matches(text))
            {
                if(match.Length>8192)continue;
                string raw=match.Value.TrimEnd('.',',','!','?',';',':');
                foreach(var pair in new[]{"()","[]","{}"})
                {
                    if(!raw.EndsWith(pair.Substring(1),StringComparison.Ordinal))continue;
                    int extra=raw.Count(c=>c==pair[1])-raw.Count(c=>c==pair[0]);
                    while(extra-->0 && raw.Length>0 && raw[raw.Length-1]==pair[1])raw=raw.Substring(0,raw.Length-1);
                }
                Uri url;
                if(WebAddress(raw,out url))yield return new MessageLink{Start=match.Index,End=match.Index+raw.Length,Address=url};
            }
        }

        // 只给文字上色，保留原来的字符、选区、输入法和撤销记录。
        sealed class LinkDisplay
        {
            readonly RichTextBox editor;
            readonly Button globe;
            readonly TextEffectCollection effects=new TextEffectCollection();
            readonly List<MessageLink> links=new List<MessageLink>();
            readonly Brush blue=new SolidColorBrush(Color.FromRgb(10,88,171));
            MessageLink pressed;
            Point down;

            internal LinkDisplay(RichTextBox box,Action<Uri> open,Button icon=null)
            {
                editor=box;globe=icon;
                var style=new Style(typeof(Run));
                style.Setters.Add(new Setter(TextElement.TextEffectsProperty,new Binding{Source=effects}));
                editor.Resources.Add(typeof(Run),style);
                editor.TextChanged+=(s,e)=>Refresh();
                editor.AddHandler(Mouse.QueryCursorEvent,new QueryCursorEventHandler((s,e)=>{
                    if(e.LeftButton==MouseButtonState.Released && At(e.GetPosition(editor))!=null)
                    {e.Cursor=Cursors.Hand;e.Handled=true;}
                }),true);
                editor.PreviewMouseLeftButtonDown+=(s,e)=>{
                    down=e.GetPosition(editor);
                    pressed=e.ClickCount==1 && Keyboard.Modifiers==ModifierKeys.None?At(down):null;
                };
                editor.PreviewMouseLeftButtonUp+=(s,e)=>{
                    var link=pressed;pressed=null;
                    var at=e.GetPosition(editor);
                    if(link!=null && editor.Selection.IsEmpty && Math.Abs(at.X-down.X)<SystemParameters.MinimumHorizontalDragDistance &&
                        Math.Abs(at.Y-down.Y)<SystemParameters.MinimumVerticalDragDistance && link==At(at))
                        open(link.Address);
                };
                if(globe!=null)
                {
                    globe.Click+=(s,e)=>{if(links.Count!=0)open(links[0].Address);};
                    editor.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((s,e)=>PlaceIcon()));
                }
            }
            void PlaceIcon()
            {
                if(globe==null)return;
                bool leading=links.Count!=0 && links[0].Start==2;
                globe.Visibility=leading && editor.VerticalOffset<1?Visibility.Visible:Visibility.Collapsed;
                globe.ToolTip=leading?links[0].Address.AbsoluteUri:null;
                editor.Margin=leading?new Thickness(18,0,0,0):new Thickness(0);
            }
            internal MessageLink At(Point point)
            {
                if(links.Count==0)return null;
                var here=editor.GetPositionFromPoint(point,false);
                if(here==null)return null;
                int index=editor.Document.ContentStart.GetOffsetToPosition(here);
                if(here.LogicalDirection==LogicalDirection.Backward)index--;
                return links.FirstOrDefault(x=>index>=x.Start && index<x.End);
            }
            void Refresh()
            {
                pressed=null;links.Clear();effects.Clear();
                // 中文输入法可能把地址拆成相邻的多个 Run。跨文件引用和换行时重新识别。
                var group=new List<Run>();
                foreach(var paragraph in editor.Document.Blocks.OfType<Paragraph>())
                {
                    foreach(var inline in paragraph.Inlines)
                    {
                        var run=inline as Run;
                        if(run!=null)group.Add(run);
                        else {Scan(group);group.Clear();}
                    }
                    Scan(group);group.Clear();
                }
                PlaceIcon();
            }
            void Scan(List<Run> group)
            {
                if(group.Count==0)return;
                var text=group.Count==1?group[0].Text:String.Concat(group.Select(r=>r.Text));
                if(text.IndexOf('.')<0 && text.IndexOf(':')<0)return;
                int offset=0,index=0;
                foreach(var link in MessageLinks(text))
                {
                    while(offset+group[index].Text.Length<=link.Start)offset+=group[index++].Text.Length;
                    int start=editor.Document.ContentStart.GetOffsetToPosition(group[index].ContentStart)+link.Start-offset;
                    while(offset+group[index].Text.Length<link.End)offset+=group[index++].Text.Length;
                    link.End=editor.Document.ContentStart.GetOffsetToPosition(group[index].ContentStart)+link.End-offset;
                    link.Start=start;
                    links.Add(link);
                    effects.Add(new TextEffect(null,blue,null,start,link.End-start));
                }
            }
        }
    }
}
