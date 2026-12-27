using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace TaskCenter
{
    sealed class EditorFind : IBackgroundRenderer
    {
        readonly TextEditor editor;
        readonly Border layer;
        readonly TextBox query=Input(),replace=Input();
        readonly TextBlock count=new TextBlock{FontSize=12,Foreground=BrushColor("#B3B3B3"),MinWidth=68,Margin=new Thickness(5,0,0,0),TextAlignment=TextAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
        readonly List<Match> hits=new List<Match>();
        readonly StackPanel opts=new StackPanel{Orientation=Orientation.Horizontal};
        readonly StackPanel nav=new StackPanel{Orientation=Orientation.Horizontal};
        readonly DockPanel second=new DockPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,4,0,0)};
        readonly Button fold,matchCase,word,regex,selection,previous,next,preserve,replaceOne,replaceAll;
        readonly DispatcherTimer delay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(95)};
        int index=-1,start,anchor;
        bool exact,whole,pattern,editing,keepCase;
        TextAnchor scopeStart,scopeEnd;
        bool Within {get{return scopeStart!=null;}}
        readonly Brush normal=BrushColor("#2F66B395"),current=BrushColor("#4F66B395"),scopeFill=BrushColor("#12FFFFFF");
        readonly Pen outline=new Pen(BrushColor("#5F66B395"),1),activeOutline=new Pen(BrushColor("#66B395"),1);
        internal bool IsClosed {get{return layer.Visibility!=Visibility.Visible;}}
        public KnownLayer Layer {get{return KnownLayer.Selection;}}
        static Brush BrushColor(string value){var b=(SolidColorBrush)new BrushConverter().ConvertFromString(value);b.Freeze();return b;}
        static TextBox Input()
        {
            return new TextBox{Style=null,FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI"),FontSize=13,Foreground=Brushes.WhiteSmoke,
                CaretBrush=Brushes.White,Background=Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(4,0,2,0),
                VerticalContentAlignment=VerticalAlignment.Center,Height=23,MaxLength=4096,MinWidth=14,
                UseLayoutRounding=true,SnapsToDevicePixels=true,SelectionBrush=BrushColor("#2794E5"),SelectionTextBrush=Brushes.White,SelectionOpacity=.38};
        }
        static FrameworkElement Icon(string name)
        {
            var icon=new System.Windows.Shapes.Path{Width=16,Height=16,Stretch=Stretch.None,Data=FindIcons.Get(name)};
            if(name=="preserve-case")
            {
                // AB 的字形在原始画布上偏高，按实际可见边界对齐输入框中心。
                var bounds=icon.Data.Bounds;
                icon.RenderTransform=new TranslateTransform(0,(icon.Height-bounds.Height)/2-bounds.Top);
            }
            if(name=="close"){icon.RenderTransformOrigin=new Point(.5,.5);icon.RenderTransform=new ScaleTransform(1.4,1.4);}
            icon.SetBinding(System.Windows.Shapes.Path.FillProperty,new System.Windows.Data.Binding("Foreground"){
                RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(Button),1)});
            return icon;
        }
        Button Cmd(System.Windows.Controls.Panel row,object label,string tip,Action click)
        {
            var b=new Button{Style=(Style)layer.FindResource("FindCommand"),Content=label,ToolTip=tip};
            System.Windows.Automation.AutomationProperties.SetName(b,tip);
            b.Click+=(s,e)=>click();row.Children.Add(b);return b;
        }
        static void Pressed(Button b,bool yes)
        {
            b.Background=yes?BrushColor("#444444"):Brushes.Transparent;
            b.BorderBrush=yes?BrushColor("#777777"):Brushes.Transparent;
            b.Foreground=yes?Brushes.White:BrushColor("#ABABAB");
        }
        Border InputBox(TextBox field,StackPanel options)
        {
            var area=new DockPanel();
            if(options!=null){DockPanel.SetDock(options,Dock.Right);area.Children.Add(options);}
            var input=new Grid();
            string label=field==query?"Find":"Replace";
            System.Windows.Automation.AutomationProperties.SetName(field,label);
            var hint=new TextBlock{Text=label,FontFamily=field.FontFamily,FontSize=field.FontSize,Foreground=BrushColor("#858585"),
                Margin=new Thickness(6,0,0,0),IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center};
            field.TextChanged+=(s,e)=>hint.Visibility=field.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            input.Children.Add(hint);input.Children.Add(field);area.Children.Add(input);
            var edge=new Border{Height=25,BorderThickness=new Thickness(1),BorderBrush=BrushColor("#474747"),CornerRadius=new CornerRadius(3),
                Background=BrushColor("#202020"),Child=area};
            field.IsKeyboardFocusWithinChanged+=(s,e)=>edge.BorderBrush=BrushColor(field.IsKeyboardFocusWithin?"#656565":"#474747");
            return edge;
        }
        internal EditorFind(TextEditor owner,Border host)
        {
            editor=owner;layer=host;
            var body=new DockPanel();
            var rows=new StackPanel();
            var line=new DockPanel();
            fold=Cmd(body,Icon("chevron-right"),"切换替换栏",()=>ToggleReplace(second.Visibility!=Visibility.Visible));
            fold.Width=18;fold.Height=double.NaN;fold.VerticalAlignment=VerticalAlignment.Stretch;fold.Margin=new Thickness(1,0,4,0);
            matchCase=Cmd(opts,Icon("case-sensitive"),"区分大小写 (Alt+C)",()=>{exact=!exact;Refresh();});
            word=Cmd(opts,Icon("whole-word"),"全字匹配 (Alt+W)",()=>{whole=!whole;Refresh();});
            regex=Cmd(opts,Icon("regex"),"正则表达式 (Alt+R)",()=>{pattern=!pattern;Refresh();});
            foreach(Button button in opts.Children)button.Width=22;
            nav.Children.Add(count);
            previous=Cmd(nav,Icon("arrow-up"),"上一个 (Shift+Enter)",()=>Move(-1));
            next=Cmd(nav,Icon("arrow-down"),"下一个 (Enter)",()=>Move(1));
            selection=Cmd(nav,Icon("list-selection"),"在选区中查找 (Alt+L)",ToggleScope);
            editor.TextArea.SelectionChanged+=(s,e)=>UpdateScopeButton();
            editor.DocumentChanged+=(s,e)=>Close();
            Cmd(nav,Icon("close"),"关闭 (Esc)",Close);
            foreach(Button button in nav.Children.OfType<Button>())button.Width=24;
            line.Children.Add(nav);line.Children.Add(InputBox(query,opts));
            rows.Children.Add(line);body.Children.Add(rows);
            var cmds=new StackPanel{Orientation=Orientation.Horizontal};
            var replaceOpts=new StackPanel{Orientation=Orientation.Horizontal};
            preserve=Cmd(replaceOpts,Icon("preserve-case"),"保留大小写 (Alt+P)",()=>{keepCase=!keepCase;Pressed(preserve,keepCase);});
            preserve.UseLayoutRounding=false;
            replaceOne=Cmd(cmds,Icon("replace"),"替换 (Enter)",()=>Replace(false));
            replaceAll=Cmd(cmds,Icon("replace-all"),"全部替换 (Ctrl+Alt+Enter)",()=>Replace(true));
            replaceOne.Width=replaceAll.Width=25;
            second.Children.Add(cmds);second.Children.Add(InputBox(replace,replaceOpts));rows.Children.Add(second);
            layer.Child=body;
            Action layout=()=>{
                layer.Width=Math.Min(419,Math.Max(1,editor.ActualWidth-12));
                bool narrow=layer.Width<348;
                DockPanel.SetDock(nav,narrow?Dock.Bottom:Dock.Right);
                nav.HorizontalAlignment=HorizontalAlignment.Right;
                selection.Visibility=layer.Width<218?Visibility.Collapsed:Visibility.Visible;
                opts.Visibility=layer.Width<158?Visibility.Collapsed:Visibility.Visible;
                DockPanel.SetDock(cmds,narrow?Dock.Bottom:Dock.Right);
                cmds.Width=narrow?double.NaN:169;
            };
            editor.SizeChanged+=(s,e)=>layout();layout();
            query.TextChanged+=(s,e)=>Queue();
            editor.TextChanged+=(s,e)=>{if(!editing && !IsClosed){anchor=editor.CaretOffset;Queue();}};
            delay.Tick+=(s,e)=>Refresh();
            layer.PreviewKeyDown+=(s,e)=>{
                Key k=e.Key==Key.System?e.SystemKey:e.Key;
                if(k==Key.Enter || k==Key.F3)
                {
                    if(k==Key.Enter && second.IsVisible && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Alt))Replace(true);
                    else if(replace.IsKeyboardFocused && k==Key.Enter)Replace(false);
                    else Move((Keyboard.Modifiers&ModifierKeys.Shift)!=0?-1:1);
                }
                else if(Keyboard.Modifiers==ModifierKeys.Alt && "CWRLP".Contains(k.ToString()))
                {
                    var btn=k==Key.C?matchCase:k==Key.W?word:k==Key.R?regex:k==Key.P?preserve:selection;
                    if(!btn.IsEnabled || !btn.IsVisible)return;
                    btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if(Keyboard.Modifiers==ModifierKeys.Control && (k==Key.H || k==Key.F))Open(k==Key.H);
                else return;
                e.Handled=true;
            };
            editor.TextArea.TextView.BackgroundRenderers.Add(this);
        }
        void ToggleReplace(bool value)
        {
            second.Visibility=value && !editor.IsReadOnly?Visibility.Visible:Visibility.Collapsed;
            fold.Content=Icon(second.Visibility==Visibility.Visible?"chevron-down":"chevron-right");
        }
        internal void Open(bool replacing=false)
        {
            bool keepSelection=false;
            if(IsClosed || (!Within && editor.IsKeyboardFocusWithin))
            {
                int length=editor.SelectionLength;
                start=anchor=length>0?editor.SelectionStart:editor.CaretOffset;
                if(length>0 && length<1024 && !editor.SelectedText.Contains("\n") && !editor.SelectedText.Contains("\r"))query.Text=editor.SelectedText;
                else if(length==0)
                {
                    int left=start,right=start;
                    var doc=editor.Document;
                    while(left>0 && start-left<1024 && WordCharacter(doc.GetCharAt(left-1)))left--;
                    while(right<doc.TextLength && right-left<1024 && WordCharacter(doc.GetCharAt(right)))right++;
                    if(right>left && right-left<1024){anchor=left;query.Text=doc.GetText(left,right-left);}
                }
                else keepSelection=true;
            }
            layer.Visibility=Visibility.Visible;fold.IsEnabled=!editor.IsReadOnly;ToggleReplace(replacing);
            UpdateScopeButton();
            query.Focus();query.SelectAll();Refresh(!keepSelection);
        }
        void UpdateScopeButton()
        {
            selection.IsEnabled=Within || editor.SelectionLength>0;
        }
        internal void ToggleScope()
        {
            if(IsClosed || !selection.IsEnabled)return;
            if(Within)
            {
                scopeStart=scopeEnd=null;
                anchor=editor.SelectionStart;
            }
            else
            {
                // 点击时读取当前选区。随后跳到匹配项或编辑文档时，两个锚点仍限定原来的搜索范围。
                int from=editor.SelectionStart,to=from+editor.SelectionLength;
                if(to<=from)return;
                var doc=editor.Document;
                var first=doc.GetLineByOffset(from);
                var last=doc.GetLineByOffset(to);
                if(first!=last)
                {
                    from=first.Offset;
                    if(to==last.Offset)last=last.PreviousLine;
                    to=last.EndOffset;
                }
                scopeStart=doc.CreateAnchor(from);
                scopeEnd=doc.CreateAnchor(to);
                scopeStart.MovementType=AnchorMovementType.BeforeInsertion;
                scopeEnd.MovementType=AnchorMovementType.AfterInsertion;
                scopeStart.SurviveDeletion=scopeEnd.SurviveDeletion=true;
                anchor=editor.CaretOffset;
            }
            UpdateScopeButton();
            Refresh();
        }
        static bool WordCharacter(char value){return Char.IsLetterOrDigit(value) || value=='_';}
        internal void Close()
        {
            bool focus=layer.IsKeyboardFocusWithin;
            delay.Stop();hits.Clear();index=-1;scopeStart=scopeEnd=null;layer.Visibility=Visibility.Collapsed;
            editor.TextArea.TextView.InvalidateLayer(Layer);
            if(focus){editor.TextArea.Focus();editor.TextArea.Caret.BringCaretToView();}
        }
        void Queue()
        {
            if(IsClosed)return;
            hits.Clear();index=-1;count.Text="…";delay.Stop();delay.Start();
            editor.TextArea.TextView.InvalidateLayer(Layer);
        }
        internal void Move(int delta)
        {
            if(IsClosed){Open();return;}
            if(delay.IsEnabled){Refresh();return;}
            if(hits.Count==0)return;
            index=(index+delta+hits.Count)%hits.Count;anchor=hits[index].Index;Show();
        }
        void Refresh(bool selectHit=true)
        {
            delay.Stop();hits.Clear();index=-1;
            if(IsClosed)return;
            Pressed(matchCase,exact);Pressed(word,whole);Pressed(regex,pattern);Pressed(selection,Within);
            string input=query.Text;
            previous.IsEnabled=next.IsEnabled=replaceOne.IsEnabled=replaceAll.IsEnabled=false;count.Foreground=BrushColor("#AEAEAE");
            try
            {
                if(input!="")
                {
                    var expr=pattern?input:Regex.Escape(input);
                    if(whole)expr=@"(?<!\w)(?:"+expr+@")(?!\w)";
                    var matcher=new Regex(expr,RegexOptions.Multiline|RegexOptions.CultureInvariant|(exact?RegexOptions.None:RegexOptions.IgnoreCase),TimeSpan.FromMilliseconds(100));
                    var text=editor.Text;
                    var timer=System.Diagnostics.Stopwatch.StartNew();
                    int from=Within?scopeStart.Offset:0,to=Within?scopeEnd.Offset:text.Length;
                    // 用真实的前后文判断全词和正则边界，匹配本身不能越出选区。
                    for(var m=matcher.Match(text,from);m.Success && m.Index<=to;m=m.NextMatch())
                    {
                        if(hits.Count>=20000 || timer.ElapsedMilliseconds>180){hits.Clear();count.Text="请缩小范围";return;}
                        if(m.Index+m.Length>to || (Within && from==to))break;
                        hits.Add(m);
                    }
                    // 输入过程以原始光标为起点，避免中间一次匹配把后续搜索带到别处。
                    if(hits.Count!=0)index=Math.Max(0,hits.FindIndex(m=>m.Index>=anchor));
                }
                Show(selectHit);
            }
            catch(ArgumentException){count.Text="表达式错误";count.Foreground=Brushes.LightSalmon;}
            catch(RegexMatchTimeoutException){hits.Clear();count.Text="查找超时";count.Foreground=Brushes.LightSalmon;}
            finally{editor.TextArea.TextView.InvalidateLayer(Layer);}
        }
        void Show(bool selectHit=true)
        {
            previous.IsEnabled=next.IsEnabled=replaceOne.IsEnabled=replaceAll.IsEnabled=hits.Count>0;
            count.Text=hits.Count==0?"No results":(index+1)+" of "+hits.Count;
            if(!selectHit)return;
            if(index<0)
            {
                if(query.IsKeyboardFocused && !Within && query.Text.Length>0)editor.Select(Math.Min(start,editor.Document.TextLength),0);
                return;
            }
            var m=hits[index];
            editor.Select(m.Index,m.Length);
            editor.TextArea.Caret.BringCaretToView();
            editor.TextArea.TextView.InvalidateLayer(Layer);
        }
        string Replacement(Match m)
        {
            var value=pattern?m.Result(replace.Text):replace.Text;
            if(!keepCase || value.Length==0 || m.Length==0)return value;
            string from=m.Value;
            if(from.Any(Char.IsLetter) && from.All(c=>!Char.IsLetter(c) || Char.IsUpper(c)))return value.ToUpperInvariant();
            if(from.Any(Char.IsLetter) && from.All(c=>!Char.IsLetter(c) || Char.IsLower(c)))return value.ToLowerInvariant();
            if(Char.IsUpper(from[0]))return Char.ToUpperInvariant(value[0])+value.Substring(1);
            if(Char.IsLower(from[0]))return Char.ToLowerInvariant(value[0])+value.Substring(1);
            return value;
        }
        void Replace(bool all)
        {
            if(editor.IsReadOnly)return;
            if(delay.IsEnabled)Refresh();
            if(index<0)return;
            editing=true;
            try
            {
                var targets=all?hits.AsEnumerable().Reverse():new[]{hits[index]};
                var edits=new List<KeyValuePair<Match,string>>();
                long size=0;
                foreach(var hit in targets)
                {
                    string value=Replacement(hit);
                    size+=value.Length;
                    if(size>2000000){count.Text="替换过大";return;}
                    edits.Add(new KeyValuePair<Match,string>(hit,value));
                }
                using(editor.Document.RunUpdate())
                foreach(var edit in edits)
                {
                    editor.Document.Replace(edit.Key.Index,edit.Key.Length,edit.Value);
                }
            }
            catch(ArgumentException){count.Text="替换错误";return;}
            finally{editing=false;}
            anchor=editor.CaretOffset;
            Refresh();
        }
        public void Draw(TextView view,DrawingContext dc)
        {
            if(IsClosed || !view.VisualLinesValid || view.VisualLines.Count==0)return;
            int first=view.VisualLines.First().FirstDocumentLine.Offset,last=view.VisualLines.Last().LastDocumentLine.EndOffset;
            if(Within)
            {
                int from=Math.Max(first,scopeStart.Offset),to=Math.Min(last,scopeEnd.Offset);
                if(to>from)
                    foreach(var rect in BackgroundGeometryBuilder.GetRectsForSegment(view,new TextSegment{StartOffset=from,Length=to-from}))
                        dc.DrawRectangle(scopeFill,null,rect);
            }
            for(int i=0;i<hits.Count;i++)
            {
                var m=hits[i];if(m.Index>last)break;
                if(m.Index+m.Length<first)continue;
                foreach(var rect in BackgroundGeometryBuilder.GetRectsForSegment(view,new TextSegment{StartOffset=m.Index,Length=m.Length}))
                    dc.DrawRectangle(i==index?current:normal,i==index?activeOutline:outline,
                        new Rect(rect.X+.5,rect.Y+.5,Math.Max(0,rect.Width-1),Math.Max(0,rect.Height-1)));
            }
        }
    }
}
