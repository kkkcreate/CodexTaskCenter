using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        CancellationTokenSource quickRequest;
        int quickIndex;
        TextPointer quickStart,quickEnd;
        void SetupQuickFiles()
        {
            input.SelectionChanged+=(s,e)=>{if(input.IsKeyboardFocused)SearchQuickFiles();};
            input.TextChanged+=(s,e)=>{if(input.IsKeyboardFocused)SearchQuickFiles();};
            input.LostKeyboardFocus+=(s,e)=>CloseQuickFiles();
            Root.Unloaded+=(s,e)=>CloseQuickFiles();
            var strip=Get<ScrollViewer>("AttachmentStrip");
            // 滚动容器只提交实际位移，卡片用合成动画从当前可见位置跟上，不逐帧重新排版。
            var move=new TranslateTransform();
            Get<WrapPanel>("Attached").RenderTransform=move;
            double? pendingOffset=null;
            Action stop=()=>{pendingOffset=null;move.BeginAnimation(TranslateTransform.XProperty,null);};
            strip.Unloaded+=(s,e)=>stop();
            strip.ScrollChanged+=(s,e)=>{
                if(e.OriginalSource!=strip)return;
                if(e.ExtentWidthChange!=0 || e.ViewportWidthChange!=0){stop();return;}
                if(!pendingOffset.HasValue || e.HorizontalChange==0)return;
                pendingOffset=null;
                double distance=move.X+e.HorizontalChange;
                if(Math.Abs(distance)<2 || !SystemParameters.ClientAreaAnimation){stop();return;}
                var glide=new DoubleAnimation(distance,0,TimeSpan.FromMilliseconds(135)){
                    EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
                move.BeginAnimation(TranslateTransform.XProperty,glide,HandoffBehavior.SnapshotAndReplace);
            };
            strip.PreviewMouseWheel+=(s,e)=>{
                if(strip.ScrollableWidth<=0 || e.Delta==0)return;
                double offset=(pendingOffset??strip.HorizontalOffset)-e.Delta;
                pendingOffset=Math.Max(0,Math.Min(strip.ScrollableWidth,offset));
                strip.ScrollToHorizontalOffset(pendingOffset.Value);
                e.Handled=true;
            };
        }
        void CloseQuickFiles()
        {
            if(quickRequest==null)return;
            quickRequest.Cancel();quickRequest.Dispose();quickRequest=null;
            quickStart=quickEnd=null;
            Get<Border>("FileSuggestions").Visibility=Visibility.Collapsed;
            Get<StackPanel>("FileChoices").Children.Clear();
        }
        async void SearchQuickFiles()
        {
            CloseQuickFiles();
            if(closed || input.IsReadOnly || !input.Selection.IsEmpty || String.IsNullOrWhiteSpace(dir))return;
            var end=input.CaretPosition;
            var start=end;
            // 允许中文输入法把查询词拆分成多个文本段，遇到已有文件引用或换行就结束。
            string term="";
            while(start!=null && term.Length<=512)
            {
                var context=start.GetPointerContext(LogicalDirection.Backward);
                if(context==TextPointerContext.Text)
                {
                    string run=start.GetTextInRun(LogicalDirection.Backward);
                    int i=run.Length-1;
                    while(i>=0 && !Char.IsWhiteSpace(run[i]) && run[i]!='@')i--;
                    term=run.Substring(i+1)+term;
                    if(i>=0)
                    {
                        if(run[i]!='@')return;
                        start=start.GetPositionAtOffset(i-run.Length);
                        break;
                    }
                }
                else if(!(start.GetAdjacentElement(LogicalDirection.Backward) is Run))return;
                start=start.GetNextContextPosition(LogicalDirection.Backward);
            }
            if(start==null || term.Length>512)return;
            var before=start.GetTextInRun(LogicalDirection.Backward);
            if(before.Length>0)
            {
                char last=before[before.Length-1];
                if(last<128 && (Char.IsLetterOrDigit(last) || "._-".Contains(last)))return;
            }
            string folder=dir,query=term.Replace('/','\\');
            var request=quickRequest=new CancellationTokenSource();
            var token=request.Token;
            try
            {
                await Task.Delay(115,token);
                var results=await Task.Run(()=>FindFiles(folder,query,token),token);
                if(request!=quickRequest || closed || dir!=folder)return;
                if(results.Count==0){CloseQuickFiles();return;}
                quickStart=start;quickEnd=end;
                var choices=Get<StackPanel>("FileChoices");
                foreach(string path in results.OrderBy(p=>String.Equals(Path.GetFileName(p),query,StringComparison.OrdinalIgnoreCase)?0:
                    Path.GetFileName(p).StartsWith(query,StringComparison.OrdinalIgnoreCase)?1:2).ThenBy(p=>p.Length))
                {
                    string relative=path.Substring(folder.Length).TrimStart('\\','/');
                    var line=new DockPanel();
                    line.Children.Add(FileGlyph.For(path,15));
                    line.Children.Add(new TextBlock{Text=Path.GetFileName(path),TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=Math.Max(105,input.ActualWidth*.54),FontSize=12.5});
                    line.Children.Add(new TextBlock{Text=Path.GetDirectoryName(relative).Replace('\\','/'),TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(8,0,0,0),Foreground=Shade(141),FontSize=12});
                    var row=new Button{Style=(Style)Root.FindResource("fileRow"),Tag=path,Content=line,ToolTip=relative,Height=29,Margin=new Thickness(0),Padding=new Thickness(9,3,9,3),Focusable=false,HorizontalContentAlignment=HorizontalAlignment.Stretch};
                    int index=choices.Children.Count;
                    row.MouseEnter+=(s,e)=>HighlightChoice(index);
                    row.Click+=(s,e)=>AcceptFile(path);
                    choices.Children.Add(row);
                }
                Get<ScrollViewer>("ChoiceScroll").MaxHeight=Math.Max(64,Math.Min(232,Root.ActualHeight-Get<Border>("InputFrame").ActualHeight-110));
                Get<Border>("FileSuggestions").Visibility=Visibility.Visible;
                HighlightChoice(0);Get<ScrollViewer>("ChoiceScroll").ScrollToTop();
            }
            catch(OperationCanceledException){}
            catch(Exception){if(quickRequest==request)CloseQuickFiles();}
        }
        void HighlightChoice(int index)
        {
            var rows=Get<StackPanel>("FileChoices").Children;
            quickIndex=index;
            for(int i=0;i<rows.Count;i++)((Button)rows[i]).Background=i==index?Shade(242):Brushes.Transparent;
        }
        void AcceptFile(string path)
        {
            if(quickRequest==null || sending || input.IsReadOnly)return;
            var start=quickStart;var end=quickEnd;
            CloseQuickFiles();
            string root=dir.TrimEnd('\\','/')+"\\";
            if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))return;
            var relative=path.Substring(root.Length).Replace('\\','/');
            FileReferences.Insert(input,start,end,relative);
            CloseQuickFiles();input.Focus();
        }
        bool ChooseFileKey(KeyEventArgs e)
        {
            if(quickRequest==null || Keyboard.Modifiers!=ModifierKeys.None)return false;
            var rows=Get<StackPanel>("FileChoices").Children;
            if(e.Key==Key.Escape)CloseQuickFiles();
            else if(e.Key==Key.Enter || e.Key==Key.Tab)
            {
                if(rows.Count>0 && !e.IsRepeat)AcceptFile((string)((Button)rows[quickIndex]).Tag);
            }
            else if(rows.Count>0 && (e.Key==Key.Up || e.Key==Key.Down))
            {
                HighlightChoice((quickIndex+(e.Key==Key.Up?-1:1)+rows.Count)%rows.Count);
                ((Button)rows[quickIndex]).BringIntoView();
            }
            else return false;
            return e.Handled=true;
        }
    }
}
