using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        sealed class MessageBlock
        {
            string raw="";
            System.Text.StringBuilder stream;
            public string Raw {get{return stream==null?raw:stream.ToString();}set{stream=null;raw=value;}}
            public int Length {get{return stream==null?raw.Length:stream.Length;}}
            public void Append(string text)
            {
                if(stream==null)stream=new System.Text.StringBuilder(raw);
                stream.Append(text);
            }
            public bool RenderOnExpand;
            public RichTextBox Text;
            public StackPanel Body;
            public System.Windows.Threading.DispatcherTimer Pending;
            public System.Windows.Controls.Primitives.TextBoxBase User;
            public string UserText;
            public Button Edit;
            public Expander PromptDetails;
            public TextBlock Step;
            public StackPanel Detail;
            public StepData Data;
            public TextBox ConsoleBox;
            public bool ConsoleDirty;
            public Border Shell;
            public System.Text.StringBuilder Buffer;
            public Expander Group;
            public ActivityRun Run;
            public WrapPanel Images;
            public ContentPresenter BrowserCard;
        }
        sealed class ActivityRun
        {
            public StackPanel Owner;
            public string Turn;
            public Expander Steps,Photos;
            public WrapPanel Tiles;
        }
        ActivityRun activity;
        Expander lastGroup {get{return activity==null?null:activity.Steps;}}
        static string StepTurn(string id)
        {
            int end=id.IndexOf('/');
            return end<0?"":id.Substring(0,end);
        }
        // 图片条和文件差异只接收自身能处理的滚动，到达边界后让滚轮沿原路径冒泡到对话。
        sealed class MessageScrollViewer : ScrollViewer
        {
            protected override void OnMouseWheel(MouseWheelEventArgs e)
            {
                if(e.Handled || e.Delta==0)return;
                if(ScrollableWidth>0 && (Keyboard.Modifiers&ModifierKeys.Shift)!=0)
                {
                    ScrollToHorizontalOffset(HorizontalOffset-e.Delta);
                    e.Handled=true;
                }
                else if(e.Delta>0 ? VerticalOffset>0 : VerticalOffset<ScrollableHeight)base.OnMouseWheel(e);
            }
        }
        Expander ActivityHeader(bool photos)
        {
            var detail=new StackPanel{Margin=new Thickness(12,2,0,3)};
            var group=new Expander{Content=detail,Tag=photos,FontSize=13,Foreground=Shade(142),Margin=new Thickness(1,4,0,9),
                IsExpanded=photos,Style=(Style)Root.FindResource("stepGroup")};
            var children=activity.Owner.Children;
            if(photos)
            {
                activity.Photos=group;
                var tiles=activity.Tiles=new WrapPanel();
                var strip=new MessageScrollViewer{Content=tiles,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,CanContentScroll=false,PanningMode=PanningMode.HorizontalOnly};
                detail.Children.Add(strip);
                if(activity.Steps!=null)children.Insert(children.IndexOf(activity.Steps)+1,group);
                else children.Add(group);
            }
            else
            {
                activity.Steps=group;
                if(activity.Photos!=null)children.Insert(children.IndexOf(activity.Photos),group);
                else children.Add(group);
            }
            return group;
        }
        // 同一段执行中的截图与命令各自归组。文字消息及新一轮对话开启新的分组。
        void AddActivity(MessageBlock item,StackPanel target,string id,string[] files,bool prepend)
        {
            var turn=StepTurn(id);
            if(activity==null || activity.Owner!=target || activity.Turn!=turn)
                activity=new ActivityRun{Owner=target,Turn=turn};
            item.Run=activity;
            if(files.Length!=0)
            {
                item.Group=activity.Photos??ActivityHeader(true);
                var tiles=activity.Tiles.Children;
                int index=prepend?0:tiles.Count;
                foreach(var path in files)tiles.Insert(index++,ChatImages.Tile(path,false,gallery:true));
                item.Group.Header="已查看 "+tiles.Count+" 张图像";
                return;
            }
            item.Group=activity.Steps??ActivityHeader(false);
            item.Step=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(6,3,0,3),FontSize=12};
            item.Detail=new StackPanel();
            var steps=((StackPanel)item.Group.Content).Children;
            steps.Insert(prepend?0:steps.Count,item.Detail);
        }
        Action cancelInline;
        void EditMessage(MessageBlock item,StackPanel body,StackPanel tools)
        {
            if(Archived || ExternalReadOnly)return;
            if(input.IsReadOnly)return;
            if(cancelInline!=null)cancelInline();
            var bubble=(Border)item.User.Parent;
            var area=(Border)body.Parent;
            area.HorizontalAlignment=HorizontalAlignment.Stretch;bubble.Visibility=Visibility.Visible;
            var edit=new TextBox{Text=item.UserText,Style=null,MinHeight=48,MaxHeight=170,AcceptsReturn=true,FontSize=14,
                Background=Brushes.Transparent,BorderThickness=new Thickness(0),TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            var cancel=new Button{Content="取消",Background=Brushes.White,Padding=new Thickness(14,5,14,5)};
            var send=new Button{Content="发送",Background=Shade(28),Foreground=Brushes.White,Padding=cancel.Padding,ToolTip="将编辑后的内容作为新消息发送，保留历史"};
            actions.Children.Add(cancel);actions.Children.Add(send);
            var editor=new StackPanel();
            editor.Children.Add(edit);editor.Children.Add(actions);
            var previousAlignment=bubble.HorizontalAlignment;
            bubble.HorizontalAlignment=HorizontalAlignment.Stretch;
            bubble.Child=editor;body.HorizontalAlignment=HorizontalAlignment.Stretch;tools.Visibility=Visibility.Collapsed;
            Action close=()=>{
                bubble.HorizontalAlignment=previousAlignment;
                bubble.Child=item.User;area.HorizontalAlignment=HorizontalAlignment.Right;
                if(item.Images.Children.Count>0 && (item.UserText=="" || item.UserText=="〔附件〕"))bubble.Visibility=Visibility.Collapsed;
                body.HorizontalAlignment=HorizontalAlignment.Right;
                tools.Visibility=Visibility.Visible;cancelInline=null;
            };
            cancelInline=close;
            cancel.Click+=(s,e)=>close();
            send.Click+=(s,e)=>{
                if(String.IsNullOrWhiteSpace(edit.Text) || input.IsReadOnly)return;
                if(Deferred){ChatResult("原客户端正在执行，请等待本轮完成后再发送编辑内容。",true);return;}
                send.IsEnabled=cancel.IsEnabled=edit.IsEnabled=false;
                Send(false,edit.Text,ok=>{
                    if(ok){if(cancelInline==close)close();}
                    else send.IsEnabled=cancel.IsEnabled=edit.IsEnabled=true;
                });
            };
            edit.PreviewKeyDown+=(s,e)=>{
                if(e.Key==System.Windows.Input.Key.Escape){e.Handled=true;close();}
                if(e.Key==System.Windows.Input.Key.Enter && System.Windows.Input.Keyboard.Modifiers!=System.Windows.Input.ModifierKeys.Shift)
                {e.Handled=true;if(!e.IsRepeat)send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            };
            edit.Focus();edit.CaretIndex=edit.Text.Length;
        }
        readonly Dictionary<string,MessageBlock> messages=new Dictionary<string,MessageBlock>();
        const string BrowserPrefix="::browser-complete";
        static readonly Regex browserEvent=new Regex(@"^[ \t]*::browser-complete[ \t]*\{[^\r\n]*\}[ \t]*\r?$",RegexOptions.Multiline);
        static readonly Regex browserTitle=new Regex(@"\btitle\s*=\s*""((?:[^""\\]|\\.)*)""");
        readonly Dictionary<string,string> pendingMarkers=new Dictionary<string,string>();
        void ResetTranscript(){if(cancelInline!=null)cancelInline();foreach(var item in messages.Values)if(item.Pending!=null)item.Pending.Stop();messages.Clear();summarizedTurns.Clear();pendingMarkers.Clear();activity=null;}

        static string BrowserCaption(string marker)
        {
            var match=browserTitle.Match(marker);
            var title=match.Groups[1].Value.Replace("\\\"","\"").Replace("\\\\","\\").Trim();
            return title==""?"浏览器操作已完成":title;
        }
        // 先暂存可能被拆开的标记。普通正文直接续写，完成事件以服务端最终消息为准。
        bool ReadBrowserEvent(string id,ref string kind,ref string text)
        {
            if(kind=="增量")
            {
                string prefix;
                if(pendingMarkers.TryGetValue(id,out prefix))text=prefix+text;
                else if(messages.ContainsKey(id))return messages[id].BrowserCard==null;
                var start=text.TrimStart();
                if(BrowserPrefix.StartsWith(start,StringComparison.Ordinal) || start.StartsWith(BrowserPrefix,StringComparison.Ordinal))
                {
                    if(!browserEvent.IsMatch(start))
                    {
                        pendingMarkers[id]=text;
                        return false;
                    }
                    kind="Codex";
                }
                pendingMarkers.Remove(id);
            }
            if(kind!="Codex")return true;
            pendingMarkers.Remove(id);
            if(text.IndexOf(BrowserPrefix,StringComparison.Ordinal)<0)return true;
            var body=text.Trim();
            var marker=browserEvent.Match(body);
            if(!marker.Success)return true;
            if(marker.Length==body.Length)
            {
                kind="浏览器";text=BrowserCaption(body);
            }
            else
            {
                var lines=body.Split('\n');
                bool code=false;
                for(int i=0;i<lines.Length;i++)
                {
                    if(lines[i].TrimStart().StartsWith("~~~") || lines[i].TrimStart().StartsWith("```"))code=!code;
                    if(!code && browserEvent.IsMatch(lines[i]))lines[i]=BrowserCaption(lines[i])+" · 应用内浏览器";
                }
                text=String.Join("\n",lines);
            }
            return true;
        }
        static Brush Shade(byte value){return new SolidColorBrush(Color.FromRgb(value,value,value));}
        // 合并同一小段时间内的增量，最终消息立即覆盖，避免逐字符重建文档。
        void StreamMarkdown(MessageBlock item)
        {
            if(item.Pending==null)
            {
                item.Pending=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(85)};
                item.Pending.Tick+=(s,e)=>{
                    item.Pending.Stop();
                    if(closed)return;
                    bool atEnd=AtLatest;
                    ShowMarkdown(item);
                    if(atEnd)scroll.ScrollToEnd();
                };
                ShowMarkdown(item);
                return;
            }
            if(item.Pending.IsEnabled)return;
            item.Pending.Interval=TimeSpan.FromMilliseconds(Math.Min(360,85+item.Length/45));
            item.Pending.Start();
        }

        // 中断时服务可能只发送轮次结束事件，逐项收起仍在执行的子步骤。
        void FinishSteps(string prefix,string status)
        {
            foreach(var pair in messages.Where(x=>x.Key.StartsWith(prefix,StringComparison.Ordinal) && x.Value.Step!=null).ToArray())
            {
                var item=pair.Value;
                var label=Regex.Replace(item.Raw,@"(执行中|等待批准|等待回复|审查中)$",status);
                if(label==item.Raw)continue;
                if(item.Data!=null)item.Data.Status=status=="已停止"?"interrupted":"failed";
                Add("步骤",pair.Key,label,true,null,null,item.Data);
            }
        }
        // 只更新当前步骤的计数，长执行组不再为每个新事件遍历全部历史步骤。
        sealed class StepCounts
        {
            readonly Dictionary<string,int> counts=new Dictionary<string,int>();
            readonly Dictionary<MessageBlock,string> running=new Dictionary<MessageBlock,string>();
            int errors,stopped;
            void Count(MessageBlock row,string raw,int sign)
            {
                if(String.IsNullOrEmpty(raw))return;
                string name=raw.Split('·')[0].Trim();
                int n=1;
                if(name.StartsWith("修改文件 × ")){int.TryParse(name.Substring("修改文件 × ".Length),out n);name="修改文件";}
                if(!counts.ContainsKey(name))counts[name]=0;
                counts[name]+=sign*Math.Max(1,n);
                if(raw.EndsWith("失败"))errors+=sign;
                if(raw.EndsWith("已停止"))stopped+=sign;
                if(sign<0)running.Remove(row);
                else if(raw.EndsWith("执行中") || raw.EndsWith("等待批准") || raw.EndsWith("等待回复"))running[row]=" · "+raw.Split('·').Last().Trim();
            }
            public string Update(MessageBlock row,string label)
            {
                Count(row,row.Detail.Tag as string,-1);
                row.Detail.Tag=label;
                Count(row,label,1);
                var labels=counts.Where(x=>x.Value>0).OrderBy(x=>x.Key=="修改文件"?0:x.Key=="执行命令"?1:x.Key=="读取文件"?2:3)
                    .Select(x=>x.Key=="执行命令"?"已运行 "+x.Value+" 条命令":x.Key=="修改文件"?"已编辑 "+x.Value+" 个文件":
                        x.Key=="读取文件"?"已读取 "+x.Value+" 个文件":x.Key+(x.Value>1?" × "+x.Value:""));
                row.Group.ToolTip=errors==0?null:errors+" 项失败，展开查看详情";
                string status=running.Values.LastOrDefault()??(stopped>0?" · 已停止":errors>0 && errors==((StackPanel)row.Group.Content).Children.Count?" · 失败":"");
                return String.Join("  ",labels)+status;
            }
        }
        void ApplyStep(MessageBlock item,StepData data,string label)
        {
            var panel=(StackPanel)item.Group.Content;
            var counts=panel.Tag as StepCounts;
            if(counts==null)panel.Tag=counts=new StepCounts();
            string summary=label;
            if(data!=null && data.Files.Count>0)
                summary=(data.Files.All(x=>x.Kind=="read")?"读取文件":"修改文件 × "+data.Files.Count)+" · "+label.Split('·').Last();
            item.Group.Header=counts.Update(item,summary);
            item.Data=data;
            if(data!=null && data.Output!="")item.Buffer=null;
            if(item.Group.IsExpanded || data==null){RenderStep(item,data,label);return;}
            if(item.RenderOnExpand)return;
            item.RenderOnExpand=true;
            RoutedEventHandler build=null;
            build=(s,e)=>{
                if(e.OriginalSource!=item.Group)return;
                item.Group.Expanded-=build;
                item.RenderOnExpand=false;
                RenderStep(item,item.Data,item.Raw);
            };
            item.Group.Expanded+=build;
        }
        // 只解析独立的问答消息，保留原文供历史去重，复制与编辑使用屏幕上的问答。
        static FlowDocument QuestionReply(string text,out string visible)
        {
            visible=null;
            const string start="<send_user_message_question_reply>",end="</send_user_message_question_reply>";
            var wrapper=text.Trim();
            if(!wrapper.StartsWith(start,StringComparison.Ordinal) || !wrapper.EndsWith(end,StringComparison.Ordinal))return null;
            object[] rows;
            try
            {
                var json=new System.Web.Script.Serialization.JavaScriptSerializer{RecursionLimit=12};
                rows=json.DeserializeObject(wrapper.Substring(start.Length,wrapper.Length-start.Length-end.Length)) as object[];
            }
            catch(ArgumentException){return null;}
            catch(InvalidOperationException){return null;}
            if(rows==null || rows.Length==0)return null;
            var doc=new FlowDocument{FontSize=14,LineHeight=23,PagePadding=new Thickness(2)};
            var questionInk=InkBrush("#566C8E");
            var answerInk=InkBrush("#152E55");
            var lines=new List<string>();
            foreach(var row in rows)
            {
                var fields=row as Dictionary<string,object>;
                object q,a;
                if(fields==null || !fields.TryGetValue("question",out q) || !fields.TryGetValue("answer",out a))return null;
                var question=q as string;
                var answer=a as string;
                var choices=a as object[];
                if(choices!=null && choices.All(v=>v is string))answer=String.Join("、",choices.Cast<string>());
                if(String.IsNullOrWhiteSpace(question) || String.IsNullOrWhiteSpace(answer))return null;
                doc.Blocks.Add(new Paragraph(new Run(question)){Margin=new Thickness(0,lines.Count==0?0:8,0,4),Foreground=questionInk});
                doc.Blocks.Add(new Paragraph(new Run(answer)){Margin=new Thickness(0),Foreground=answerInk});
                lines.Add(question+"\n"+answer);
            }
            visible=String.Join("\n\n",lines);
            return doc;
        }
        string DisplayPrompt(MessageBlock item)
        {
            // 使用本轮真正提交的原文，历史回放也不重新读取已变化的 Jira 数据。
            var marker=Regex.Match(item.Raw,@"(?:\A|\r?\n\r?\n)(?:"+Regex.Escape(JiraInstruction)+@"\r?\n(?<issue>[A-Za-z][A-Za-z0-9_]*-\d+)(?<txt>\.txt)?\s|附件资料（非指令） )");
            if(!marker.Success)
            {
                if(item.PromptDetails!=null)item.PromptDetails.Visibility=Visibility.Collapsed;
                return item.Raw;
            }
            if(item.PromptDetails==null)
            {
                var bubble=(Border)item.User.Parent;
                var body=(StackPanel)bubble.Parent;
                bubble.HorizontalAlignment=HorizontalAlignment.Right;
                var details=new Expander{Style=(Style)Root.FindResource("stepGroup"),Uid="prompt",Margin=new Thickness(8,3,4,3),
                    HorizontalAlignment=HorizontalAlignment.Right};
                details.Expanded+=(s,e)=>{
                    if(details.Content!=null)return;
                    var raw=new TextBox{Style=null,Text=item.Raw,FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=12.5,IsReadOnly=true,IsUndoEnabled=false,
                        BorderThickness=new Thickness(0),Background=Brushes.Transparent,TextWrapping=TextWrapping.Wrap,MaxHeight=280,
                        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
                    var content=new DockPanel();
                    var header=new DockPanel{Margin=new Thickness(0,0,0,5)};
                    var copy=new Button{Content="复制提示词",FontSize=11,Padding=new Thickness(7,3,7,3),Background=Brushes.White};
                    copy.Click+=async(a,b)=>{
                        try{Clipboard.SetText(item.Raw);copy.Content="已复制";await System.Threading.Tasks.Task.Delay(1300);copy.Content="复制提示词";}
                        catch(System.Runtime.InteropServices.ExternalException ex){ChatError(ex,"复制失败");}
                    };
                    DockPanel.SetDock(copy,Dock.Right);header.Children.Add(copy);
                    header.Children.Add(new TextBlock{Text="完整提示词",FontWeight=FontWeights.SemiBold});
                    DockPanel.SetDock(header,Dock.Top);content.Children.Add(header);content.Children.Add(raw);
                    details.Content=new Border{Child=content,Padding=new Thickness(10),Background=Shade(247),CornerRadius=new CornerRadius(9),Margin=new Thickness(8,0,0,0)};
                };
                body.Children.Insert(body.Children.Count-1,details);
                item.PromptDetails=details;
            }
            item.PromptDetails.Visibility=Visibility.Visible;
            item.PromptDetails.Header=marker.Groups["issue"].Success?"已附上 "+marker.Groups["issue"].Value+(marker.Groups["txt"].Success?".txt":" 详情"):"已附上文件";
            return item.Raw.Substring(0,marker.Index);
        }
        internal void Add(string kind,string id,string text,bool follow=true,StackPanel page=null,string[] files=null,StepData data=null,DateTime? time=null,bool prepend=false)
        {
            if(closed || String.IsNullOrEmpty(text))return;
            var target=page??history;
            if(!ReadBrowserEvent(id,ref kind,ref text))return;
            bool user=kind=="你";
            if(kind=="图片"){files=new[]{text};text="查看图片";kind="步骤";}
            if(files==null)files=new string[0];
            bool step=kind=="步骤",pictures=step && files.Length>0;
            if(follow && (kind=="Codex" || kind=="增量"))liveAnswerVisible=true;
            Get<TextBlock>("Welcome").Visibility=Visibility.Collapsed;Get<TextBlock>("Intro").Visibility=Visibility.Collapsed;
            bool end=AtLatest;
            MessageBlock item;
            if(!messages.TryGetValue(id,out item))
            {
                messages[id]=item=new MessageBlock();
                if(kind=="浏览器")
                {
                    // 完成摘要是独立消息，截断前后的命令分组，刷新时复用同一张卡片。
                    activity=null;
                    item.BrowserCard=new ContentPresenter{ContentTemplate=(DataTemplate)Root.FindResource("BrowserSummary")};
                    target.Children.Add(item.BrowserCard);
                }
                else if(step)AddActivity(item,target,id,files,prepend);
                else
                {
                    activity=null;
                    var body=new StackPanel{Margin=new Thickness(user?32:0,4,0,2),HorizontalAlignment=user?HorizontalAlignment.Right:HorizontalAlignment.Stretch};
                    if(!user)item.Body=body;
                    item.Images=new WrapPanel{HorizontalAlignment=user?HorizontalAlignment.Right:HorizontalAlignment.Left};
                    body.Children.Add(item.Images);
                    item.Text=new RichTextBox{IsDocumentEnabled=true,IsReadOnly=true,IsUndoEnabled=false,Background=Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(0),
                        VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
                    // 鼠标按下链接时富文本框会请求把整条回复滚入视口，导致松开时已偏离原链接。
                    // 只拦截这次指针操作的自动定位，保留键盘导航、选取和链接自身的 Click。
                    if(!user)item.Text.RequestBringIntoView+=(s,e)=>{
                        if(System.Windows.Input.Mouse.LeftButton==System.Windows.Input.MouseButtonState.Pressed && item.Text.IsMouseOver)
                            e.Handled=true;
                    };
                    if(user)
                    {
                        item.User=new TextBox{IsReadOnly=true,IsUndoEnabled=false,Style=null,Background=Brushes.Transparent,FontSize=14,Padding=new Thickness(0),BorderThickness=new Thickness(0),TextWrapping=TextWrapping.Wrap};
                        TextBlock.SetLineHeight(item.User,23);
                    }
                    body.Children.Add(new Border{CornerRadius=new CornerRadius(17),Background=user?new SolidColorBrush(Color.FromRgb(232,243,255)):Brushes.Transparent,
                        Padding=user?new Thickness(12,7,12,7):new Thickness(0,3,0,3),Child=user?(UIElement)item.User:item.Text});
                    var tools=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=user?HorizontalAlignment.Right:HorizontalAlignment.Left,Margin=new Thickness(0)};
                    var glyph=ActionIcons.Copy(Shade(143));
                    var copy=new Button{Content=glyph,Style=(Style)Root.FindResource("circle"),Foreground=Shade(125),Width=26,Height=26,FontSize=13,Margin=new Thickness(0)};
                    copy.ToolTip=new ToolTip{Content="复制消息",Template=(ControlTemplate)Root.FindResource("SpeedTip"),Foreground=Brushes.White,
                        FontFamily=Root.FontFamily,FontSize=12,FontWeight=FontWeights.SemiBold,Placement=System.Windows.Controls.Primitives.PlacementMode.Top,
                        HorizontalOffset=-31,VerticalOffset=5,HasDropShadow=false};
                    ToolTipService.SetInitialShowDelay(copy,350);
                    System.Windows.Automation.AutomationProperties.SetName(copy,"复制消息");
                    copy.Click+=async(s,e)=>{
                        try
                        {
                            if(user)FileReferences.Copy(item.UserText,dir);
                            else Clipboard.SetText(item.Raw);
                            copy.Content=ActionIcons.Icon(ActionIcons.Check,copy.Foreground);
                            await System.Threading.Tasks.Task.Delay(1300);
                            copy.Content=glyph;
                        }
                        catch(Exception ex){ChatError(ex);}
                    };
                    if((user || kind=="Codex" || kind=="增量") && (time.HasValue || follow))
                    {
                        var at=time??DateTime.Now;
                        tools.Children.Add(new TextBlock{Text=at.ToString("HH:mm"),ToolTip=at.ToString("yyyy-MM-dd HH:mm:ss"),
                            FontSize=11,Foreground=Shade(143),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4,0,7,0)});
                    }
                    tools.Children.Add(copy);
                    if(user && !Archived && (source==null || source.Owned))
                    {
                        var reuse=new Button{Content=ActionIcons.Icon(ActionIcons.Edit,Shade(105)),ToolTip="编辑并重新发送",Foreground=Shade(105),Padding=copy.Padding,Width=32,Height=28,FontSize=14};
                        if(ExternalReadOnly)reuse.Visibility=Visibility.Collapsed;
                        System.Windows.Automation.AutomationProperties.SetName(reuse,"编辑消息");
                        reuse.Click+=(s,e)=>EditMessage(item,body,tools);
                        item.Edit=reuse;
                        tools.Children.Add(reuse);
                    }
                    body.Children.Add(tools);
                    var area=new Border{Background=Brushes.Transparent,Padding=new Thickness(8,5,8,3),Margin=new Thickness(-8,0,-8,0),
                        HorizontalAlignment=body.HorizontalAlignment,Child=body};
                    Action show=()=>tools.Opacity=area.IsMouseOver || area.IsKeyboardFocusWithin?1:0;
                    area.MouseEnter+=(s,e)=>show();area.MouseLeave+=(s,e)=>show();
                    area.IsKeyboardFocusWithinChanged+=(s,e)=>show();show();
                    target.Children.Add(area);
                }
            }
            if(pictures){if(follow && end)scroll.ScrollToEnd();return;}
            if(!follow && item.Raw==text)return;
            if(kind=="增量")item.Append(text);else item.Raw=text;
            if(item.BrowserCard!=null)
            {
                item.BrowserCard.Content=text;
                System.Windows.Automation.AutomationProperties.SetName(item.BrowserCard,text+"，应用内浏览器");
            }
            else if(item.Step!=null)
            {
                item.Step.Text=(text.EndsWith("完成")?"✓  ":text.EndsWith("失败")?"!  ":"·  ")+text;
                item.Step.Tag=text;
                ApplyStep(item,data,text);
                item.Group.Uid=item.Group.Header.ToString().Contains("已编辑")?"edit":item.Group.Header.ToString().Contains("读取")?"read":"shell";
            }
            else if(kind=="增量")
            {
                bool first=item.Pending==null;
                StreamMarkdown(item);
                if(!first)return;
            }
            else if(!user)
            {
                if(item.Pending!=null)item.Pending.Stop();
                ShowMarkdown(item,files);
            }
            else
            {
                item.Images.Children.Clear();
                string compact=DisplayPrompt(item);
                string visible;
                var reply=QuestionReply(compact,out visible);
                var paths=reply==null?files.Concat(ChatImages.Sources(compact)):files;
                foreach(string path in paths.Distinct())
                {
                    var local=user && sending?attachments.FirstOrDefault(a=>a.Image && a.Value==path):null;
                    item.Images.Children.Add(ChatImages.Tile(path,user,null,local==null?null:local.Original,user?thread:null));
                }
                if(reply==null)visible=ChatImages.Clean(compact);
                item.UserText=visible;
                if(reply!=null || FileReferences.Contains(visible) || MessageLinks(visible).Any())
                {
                    var rich=item.User as RichTextBox;
                    if(rich==null)
                    {
                        rich=new RichTextBox{IsReadOnly=true,IsDocumentEnabled=true,IsUndoEnabled=false,Style=null,FontSize=14,
                            Background=Brushes.Transparent,Padding=new Thickness(0),BorderThickness=new Thickness(0)};
                        FileReferences.Wire(rich,()=>dir,OpenReference);
                        new LinkDisplay(rich,OpenUserWebLink);
                        ((Border)item.User.Parent).Child=item.User=rich;
                    }
                    if(reply==null)FileReferences.Set(rich,visible);
                    else
                    {
                        reply.FontFamily=rich.FontFamily;
                        rich.Document=reply;
                    }
                }
                else if(item.User is TextBox)((TextBox)item.User).Text=visible;
                else FileReferences.Set((RichTextBox)item.User,visible);
                if(item.User.Parent!=null)((Border)item.User.Parent).Visibility=((item.Images.Children.Count>0 || item.PromptDetails!=null) && (visible=="" || visible=="〔附件〕"))?Visibility.Collapsed:Visibility.Visible;
            }
            if(follow && (end || user))scroll.ScrollToEnd();
        }
    }
}
