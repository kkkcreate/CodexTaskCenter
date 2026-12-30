using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Task=System.Threading.Tasks.Task;
using Key=System.Windows.Input.Key;
using Mouse=System.Windows.Input.Mouse;
using MouseEventArgs=System.Windows.Input.MouseEventArgs;

namespace TaskCenter
{
    sealed partial class PersonCard
    {
        internal static void CheckCard(Window owner)
        {
            var trigger=new Rect(100,50,46,18);
            var cardBounds=new Rect(50,73,314,106);
            foreach(var point in new[]{new Point(140,67),new Point(110,71),new Point(122,74),new Point(52,90),new Point(363,178)})
                if(!Contains(point,trigger,cardBounds,7))throw new Exception("卡片过渡区域误触离开 "+point);
            if(Contains(new Point(105,30),trigger,cardBounds,7) || Contains(new Point(47,70),trigger,cardBounds,7))
                throw new Exception("卡片阻止移动到其他用户名");
            Console.WriteLine("通过 姓名与卡片间隙、阴影边界保留悬停，移到其他姓名后关闭");
            string svg="<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 48 48'><style>.spot{fill:#fff}</style><path d='M0,0 H48 V48 H0 Z' fill='#00a3bf'/><circle cx='24' cy='24' r='15' class='spot'/><circle cx='19' cy='22' r='2' fill='#253858'/><circle cx='29' cy='22' r='2' fill='#253858'/><path d='M18,28 H30 Q24,36 18,28' fill='#ff8b00'/></svg>";
            var person=new JiraPerson{Name="示例开发",Account="demo",Email="demo@example.invalid",Zone="Asia/Shanghai",
                Photo=AvatarVector.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(svg)))};
            bool day;
            var instant=new DateTime(2026,12,25,2,35,0,DateTimeKind.Utc);
            if(PersonContact.TimeLabel(person.Zone,instant,out day)!="10:35 上午-星期五-上海" || !day ||
                !PersonContact.TimeLabel(person.Zone,instant.AddHours(11),out day).StartsWith("9:35 下午") || day ||
                PersonContact.TimeLabel("Unknown/Invalid",instant,out day)!="")throw new Exception("本地时间或时区错误");
            if(PersonContact.MailLink(person.Email)!="mailto:"+person.Email || PersonContact.MailLink("a@b?bcc=x")!=null ||
                PersonContact.MailLink("a@b\r\ncc:x")!=null)throw new Exception("邮件链接包含额外参数");
            var name=new TextBlock{Text=person.Name};
            Set(name,person);
            string copied=null,mail=null;
            var card=new PersonCard(owner,name,person);
            card.BuildView(v=>copied=v,v=>{mail=v;return true;});
            card.popup.PlacementTarget=owner;
            card.popup.IsOpen=true;
            card.view.Measure(new Size(314,Double.PositiveInfinity));
            card.view.Arrange(new Rect(card.view.DesiredSize));
            card.view.UpdateLayout();
            if(!card.popup.StaysOpen || !card.popup.IsOpen || person.Photo==null || !person.Photo.IsFrozen)
                throw new Exception("人员卡片无法交互或头像未解码");
            var bmp=new RenderTargetBitmap(628,(int)Math.Ceiling(card.view.DesiredSize.Height*2),192,192,PixelFormats.Pbgra32);
            bmp.Render(card.view);
            var center=new int[1];bmp.CopyPixels(new Int32Rect(320,52,1,1),center,4,0);
            if(center[0]==0)throw new Exception("人员卡片排版为空");
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            var folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots"));
            using(var stream=File.Create(Path.Combine(folder.FullName,"PersonCard.png")))png.Save(stream);
            Action<string> press=key=>card.Control<Button>(key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            press("CopyName");
            if(!card.popup.IsOpen || copied!=person.Name || ((System.Windows.Shapes.Path)card.Control<Button>("CopyName").Content).Data!=ActionIcons.Check)throw new Exception("复制姓名失败或卡片消失");
            press("CopyEmail");
            if(!card.popup.IsOpen || copied!=person.Email || mail!=null || ((System.Windows.Shapes.Path)card.Control<Button>("CopyEmail").Content).Data!=ActionIcons.Check)throw new Exception("复制邮箱误触打开方式");
            press("Email");
            if(mail!=person.Email)throw new Exception("点击邮箱未传递收件人");
            card.Close();
            if(card.popup.IsOpen)throw new Exception("人员卡片未关闭");
            Console.WriteLine("通过 人员卡片头像、本地时间、连续复制、邮件选择及关闭");
        }
    }

    sealed partial class JiraClient
    {
        // 仅输出尺寸和像素比对结果，不把 Jira 正文、图片或账号写到磁盘。
        internal int CheckImagePixels(string key)
        {
            var ticket=Details(key);
            var files=ticket.Files.Where(x=>x.IsImage).Concat(new[]{ticket.RichDescription}.Concat(ticket.Notes.Select(x=>x.Body))
                .SelectMany(body=>System.Text.RegularExpressions.Regex.Matches(body??"", @"(?is)<img\b[^>]*>").Cast<System.Text.RegularExpressions.Match>())
                .Select(m=>JiraRich.ImageFile(ticket,this,m.Value,"")).Where(x=>x!=null));
            int checkedCount=0;
            foreach(var file in files.GroupBy(f=>f.Content).Select(g=>g.First()).Take(6))
            {
                using(var buffer=new MemoryStream())
                {
                    Transfer(file.Content,buffer,64L*1024*1024,file.Size);
                    buffer.Position=0;
                    var orig=BitmapDecoder.Create(buffer,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
                    var preview=Preview(file,false);
                    bool equal=SamePixels(orig,preview);
                    Console.WriteLine("原图 "+orig.PixelWidth+"×"+orig.PixelHeight+"，预览 "+preview.PixelWidth+"×"+preview.PixelHeight+"，像素一致 "+equal);
                    if(!equal)throw new IOException("预览像素与原图不同");
                    checkedCount++;
                }
            }
            return checkedCount;
        }
        internal static bool SamePixels(BitmapSource a,BitmapSource b)
        {
            if(a.PixelWidth!=b.PixelWidth || a.PixelHeight!=b.PixelHeight)return false;
            var left=new FormatConvertedBitmap(a,PixelFormats.Bgra32,null,0);
            var right=new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0);
            int stride=a.PixelWidth*4;
            int block=Math.Min(128,Math.Max(1,1048576/stride));
            var original=new byte[stride*block];var actual=new byte[stride*block];
            for(int y=0;y<a.PixelHeight;y+=block)
            {
                var area=new Int32Rect(0,y,a.PixelWidth,Math.Min(a.PixelHeight-y,block));
                left.CopyPixels(area,original,stride,0);
                right.CopyPixels(area,actual,stride,0);
                if(!original.SequenceEqual(actual))return false;
            }
            return true;
        }
        internal void ProbeMeta(string key)
        {
            var fields=M(Fetch(Issue(key)+"/editmeta"),"fields");
            foreach(var pair in fields)
            {
                var meta=M(fields,pair.Key);var name=S(meta,"name");var schema=M(meta,"schema");
                if(name=="是否为产品功能" || name=="发布内容清单" || pair.Key=="description" || pair.Key=="priority")
                    Console.WriteLine("字段 "+name+" "+pair.Key+" "+S(schema,"type")+" "+S(schema,"items")+" set="+((object[])Get(meta,"operations")).Contains("set")+" 可选项 "+Items(meta,"allowedValues").Count());
            }
            var star=ListAt("filter/favourite").FirstOrDefault(x=>S(x,"name")=="待办");
            if(star==null)return;
            string query=S(star,"jql");
            Console.WriteLine("收藏提供排序 "+System.Text.RegularExpressions.Regex.Match(query,@"(?i)\bORDER BY [a-z ,_]+").Value);
            if(query=="")query=S(Fetch("filter/"+S(star,"id")),"jql");
            var plain=Search("filter = "+S(star,"id"));var direct=Search(query);
            Console.WriteLine("筛选器排序 "+System.Text.RegularExpressions.Regex.Match(query,@"(?i)\bORDER BY [a-z ,_]+").Value+" 条数 "+direct.Total+"，编号引用与原查询顺序相同 "+plain.Rows.Select(x=>x.Key).SequenceEqual(direct.Rows.Select(x=>x.Key)));
            var now=Search(Favourites().First(x=>x.Name=="★  待办").Jql);
            Console.WriteLine("新版全部结果与原查询逐行相同 "+now.Rows.Select(x=>x.Key).SequenceEqual(direct.Rows.Select(x=>x.Key)));
        }
    }
    static partial class ChatImages
    {
        internal static void CheckCurrentDownload(string original)
        {
            string temp=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots","downloads");
            string file=PreviewCopy(filename,download,temp);
            if(!File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(file)))
                throw new Exception("翻页后下载的图片与当前原件不一致");
        }
    }
    sealed partial class ChatView
    {
        internal void AcceptRestartForCheck(string id)
        {
            Draft="";
            thread=id;
            var accepted=RestartAccepted;
            CheckRestart=null;RestartAccepted=null;
            accepted(id);
        }
        internal void AddDraftFileForCheck()
        {
            AddBytes("字段示例.txt",new byte[]{65});
        }
        internal static void CheckDraftOrigins(Window window,JiraClient api)
        {
            using(var view=new ChatView())
            {
                // 同一张图同时出现在附件、描述和注释里。使用超过自动下载阈值的图片，整个测试无需访问 Jira。
                const string tag="<img data-attachment-id='61' src='/secure/attachment/61/demo.png'>";
                var sample=new Ticket{Key="APP-901",Summary="查看详情",Description="检查 @\"./src/sample.cs\"",Comments="原始注释",RichDescription=tag};
                sample.Files.Add(new JiraFile{Id="61",Name="demo.png",Content="/secure/attachment/61/demo.png",Size=InlineImage+1});
                sample.Files.Add(new JiraFile{Id="62",Name="说明.zip",Content="/secure/attachment/62/demo.zip",Size=128});
                sample.Notes.Add(new JiraNote{Kind="注释",Body=tag});
                view.SetTicket(sample,api);
                if(view.ticketText==null || view.attachments.Count!=3 || view.UnsentContent!="" || view.HasManualFiles)
                    throw new Exception("自动附加的 Jira 说明、引用、图片和附件不得算入草稿");
                var photo=view.attachments.Single(a=>a.Image);
                photo.Loading=true;photo.Selected=true;view.UpdateComposer();
                if(view.UnsentContent!="")throw new Exception("工单图片读取中误成附件草稿");
                photo.Loading=false;view.UpdateComposer();
                if(view.UnsentContent!="")throw new Exception("工单图片自动载入后误成草稿");
                view.ClearTicketFiles();view.TicketFiles();
                if(view.HasManualFiles || view.UnsentContent!="")throw new Exception("重新附上原工单资料误成草稿");
                var original=view.ticketText.Value;
                view.CheckTextEditor(window,view.ticketText,original,true);
                view.CheckTextEditor(window,view.ticketText,"仅预览修改",false);
                if(view.UnsentContent!="" || view.ticketText.Edited)throw new Exception("应用未修改的内容或取消后误成草稿");
                view.CheckTextEditor(window,view.ticketText,"我的补充",true);
                view.RefreshTicket(sample,api);
                if(!view.UnsentContent.Contains("APP-901.txt") || view.UnsentContent.Contains("demo.png") || view.UnsentContent.Contains("说明.zip"))
                    throw new Exception("编辑工单信息后，只应将用户编辑的副本计入草稿");
                view.CheckTextEditor(window,view.ticketText,original,true);
                if(view.HasManualFiles || view.UnsentContent!="")throw new Exception("恢复原工单文字后未移除草稿");
                view.CheckTextEditor(window,view.ticketText,"再次修改",true);
                view.DiscardDraft();
                if(view.ticketText==null || view.ticketText.Value!=original || view.UnsentContent!="" || view.attachments.Count!=3)
                    throw new Exception("删除草稿应保留原始工单资料");
                view.Draft="@\"./src/manual.cs\"";
                if(view.UnsentContent!=view.Draft)throw new Exception("手动插入的文件引用没有计入正文草稿");
                view.Draft=" \t\u200B\uFEFF";
                if(view.UnsentContent!="")throw new Exception("只有空白或不可见字符时不应生成草稿");
                view.BindTestThread(Guid.NewGuid().ToString());
                view.Draft="首条已发送后的输入";view.AddDraftFileForCheck();
                if(view.UnsentContent!="")throw new Exception("已发送首条消息后，正文和手动附件不应再创建首轮草稿");
            }
            Console.WriteLine("通过 Jira 自动文字、图片和引用不算草稿，编辑、还原、删除与首轮已发隔离");
        }
        internal static async System.Threading.Tasks.Task<Entry> CheckPausedReply(Preferences prefs,string file,Action<string,SessionPause> change)
        {
            // 测试进程只连接内置的模拟会话，不向真实服务发送输入或授权。
            var json=new System.Web.Script.Serialization.JavaScriptSerializer();
            Func<object,Dictionary<string,object>> map=value=>json.Deserialize<Dictionary<string,object>>(json.Serialize(value));
            var entry=new Entry{Id=Guid.NewGuid().ToString(),Title="暂停问题示例",Status="inProgress",Owned=true,
                DirectoryPath=Directory.GetCurrentDirectory(),Start=Store.Now};
            int replies=0;
            using(var failed=new Conversation(System.Windows.Threading.Dispatcher.CurrentDispatcher,entry.DirectoryPath,false,null,
                (a,b,c)=>{},(a,b)=>{},(a,b)=>null){Simulate=true})
            {
                var start=failed.Send(new object[]{new{type="text",text="模拟停止失败"}},"stop-test");
                for(int i=0;i<350 && !start.IsCompleted;i++)await Task.Delay(20);
                if(!start.IsCompleted)throw new Exception("停止失败测试未收到启动回执");
                await start;
                failed.Interrupt(true);
                failed.Handle(map(new{id=4,error=new{message="模拟停止失败"}}));
                if(failed.Stopping || !failed.CanSteer)throw new Exception("停止失败后未恢复运行");
                // 即使随后从外部收到同轮中断，也不能归为本次失败的手动暂停。
                failed.Handle(map(new{method="turn/completed",@params=new{threadId=failed.ThreadId,turn=new{id=failed.CurrentTurn,status="interrupted"}}}));
                if(failed.Busy || failed.PausedByUser)throw new Exception("停止失败或外部中断误记为已暂停");
            }
            using(var chat=new ChatView(folder:entry.DirectoryPath,defaults:prefs,saveDefaults:()=>prefs.Save(file)))
            {
                chat.source=entry;
                chat.BindSessionPause(change);
                var agent=chat.conversation=new Conversation(chat.Root.Dispatcher,chat.dir,false,null,(a,b,c)=>{},chat.Changed,chat.Approval){Simulate=true};
                var start=agent.Send(new object[]{new{type="text",text="仅供停止测试"}},"stop-test");
                for(int i=0;i<350 && !start.IsCompleted;i++)await Task.Delay(20);
                if(!start.IsCompleted)throw new Exception("模拟暂停会话没有收到启动回执");
                await start;
                entry.Id=agent.ThreadId;entry.Turn=agent.CurrentTurn;
                chat.Draft="保留手动输入";
                chat.UpdateComposer();
                if(chat.Btn("Stop").Visibility!=Visibility.Visible || chat.Btn("Send").Visibility!=Visibility.Visible ||
                   !chat.Btn("Send").IsEnabled || chat.Btn("Voice").Visibility==Visibility.Visible)
                    throw new Exception("执行中已有输入应保留可追加、可暂停两个操作");
                chat.AskQuestions(map(new{questions=new[]{new{id="test",question="请提供一个示例",options=new[]{new{label="选项甲"}}}}}),answer=>replies++);
                var host=chat.Get<ContentControl>("ReplyHost");
                var card=(Border)host.Content;
                ((TextBox)card.FindName("ReplyText")).Text="暂停前正在写的答复";
                ((Button)card.FindName("PauseReply")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(prefs.Paused(entry.Id,entry.Turn))throw new Exception("中断回执之前不可标记暂停");
                ((Button)card.FindName("SendReply")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(replies!=0 || host.Content!=card)throw new Exception("等待中断回执时误提交了问答");
                for(int i=0;i<250 && agent.Busy;i++)await Task.Delay(20);
                if(agent.Busy || !agent.PausedByUser || !prefs.Paused(entry.Id,entry.Turn) || replies!=0)
                    throw new Exception("主动暂停未保存问题，或错误回复了旧请求");
                entry.Status="interrupted";
                ((Button)card.FindName("SendReply")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                chat.FlushPausedDraft();
            }
            var restored=Preferences.Load(file);
            if(!restored.Paused(entry) || File.ReadAllText(file).Contains("暂停前正在写的答复"))throw new Exception("未加密保存暂停问题");
            using(var chat=new ChatView(entry,defaults:restored,saveDefaults:()=>restored.Save(file)))
            {
                chat.BindSessionPause(change);
                if(chat.savedQuestion==null || chat.Draft!="保留手动输入")throw new Exception("重启后没有保留暂停问题与主输入框");
                chat.savedQuestion.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var card=(Border)chat.Get<ContentControl>("ReplyHost").Content;
                if(((TextBox)card.FindName("ReplyText")).Text!="暂停前正在写的答复")throw new Exception("暂停回复草稿丢失");
                ((Button)card.FindName("SendReply")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(replies!=0 || chat.Busy || chat.sending || !chat.Draft.Contains("保留手动输入") || !chat.Draft.Contains("请提供一个示例") ||
                   !chat.Draft.Contains("暂停前正在写的答复") || !chat.Draft.Contains("选项甲"))
                    throw new Exception("过期问题只能带回输入框，不得覆盖草稿、自动发送或重放旧请求");
            }
            restored.Pauses[entry.Id].Request="待批准权限";
            using(var chat=new ChatView(entry,defaults:restored))
            {
                chat.BindSessionPause(change);
                chat.savedQuestion.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var card=(Border)chat.Get<ContentControl>("ReplyHost").Content;
                if(!((TextBlock)card.FindName("ReplyQuestion")).Text.Contains("原授权请求已失效"))
                    throw new Exception("暂停权限请求没有明确显示授权失效");
                ((Button)card.FindName("SendReply")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(replies!=0 || chat.Busy || chat.sending || !chat.Draft.Contains("不代表授权"))
                    throw new Exception("重启不能恢复授权或自动发送，必须重新申请");
            }
            Console.WriteLine("通过 模拟主动暂停、停止失败、等待中断回执，重启后保留加密问题与两份草稿，过期请求和权限不自动重放");
            return entry;
        }
        internal string CheckedSignal
        {
            get{return "信号 "+signalState+"，运行 "+RunningTab+"，已载入 "+Root.IsLoaded+"，数据 "+(source==null?"空":source.Status+"，未读 "+source.Unread);}
        }
        internal async Task CheckGallery(Window window)
        {
            HideSide();
            string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots");
            var paths=new[]{"FindBar","FindResult","ReplacePanel","EditorFind"}.Select(n=>Path.Combine(folder,n+".png")).ToArray();
            Add("你","gallery-one","查看查找框",false,null,new[]{paths[0]});
            Add("Codex","gallery-images","查找、匹配结果、替换和编辑器预览\n\n"+
                String.Join("\n",paths.Select(p=>"![截图]("+p.Replace('\\','/')+")")),false);
            var tiles=messages["gallery-images"].Images.Children.OfType<ImageTile>().ToArray();
            var single=messages["gallery-one"].Images.Children.OfType<ImageTile>().Single();
            if(tiles.Length!=4)throw new Exception("同一条消息内未找到四张图片");
            await Task.WhenAll(tiles.Concat(new[]{single}).Select(x=>x.Loading));
            var layer=(Grid)window.FindName("ImageLayer");
            var image=(Image)window.FindName("ImagePreview");
            var count=(TextBlock)window.FindName("GalleryPosition");
            var prev=(Button)window.FindName("ImagePrevious");
            var next=(Button)window.FindName("ImageNext");
            var info=(Button)window.FindName("PictureInfo");
            Action<Key> key=value=>{
                var args=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(layer),0,value){RoutedEvent=UIElement.PreviewKeyDownEvent};
                layer.RaiseEvent(args);
                if(!args.Handled)throw new Exception("图片预览未处理按键 "+value);
            };
            Func<int,Task> verify=async index=>{
                for(int i=0;i<120 && image.Source==null;i++)await Task.Delay(20);
                window.UpdateLayout();
                if(!layer.IsVisible || count.Text!="第 "+(index+1)+" 张，共 4 张" || !count.IsVisible ||
                    prev.IsVisible!=(index>0) || next.IsVisible!=(index<3) || image.ContextMenu==null ||
                    (string)info.ToolTip!=Path.GetFileName(paths[index]) || image.Source==null ||
                    !JiraClient.SamePixels(ChatImages.Decode(paths[index],int.MaxValue),(BitmapSource)image.Source))
                    throw new Exception("翻页错位 "+index+" / "+count.Text+" / "+info.ToolTip);
            };
            tiles[2].Preview();await verify(2);
            Check.Snapshot(window,"ImageGallery");
            var hit=layer.InputHitTest(next.TranslatePoint(new Point(20,20),layer));
            hit.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseDownEvent});
            if(!layer.IsVisible)throw new Exception("点击箭头误关预览");
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await verify(3);
            key(Key.Right);await verify(3);
            prev.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await verify(2);
            key(Key.Left);await verify(1);
            ChatImages.CheckCurrentDownload(paths[1]);
            ((Button)window.FindName("ActualSize")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            key(Key.Left);await verify(0);key(Key.Left);await verify(0);
            if(((TextBlock)window.FindName("ZoomValue")).Text!="适应窗口")throw new Exception("翻页未重置缩放");
            Console.WriteLine("通过 多图按消息分组、从点击位置打开、首尾箭头、键盘翻页、原图像素和缩放复位");
            var slow=new System.Threading.Tasks.TaskCompletionSource<bool>();
            var release=new System.Threading.Tasks.TaskCompletionSource<bool>();
            var original=tiles[1].Original;
            tiles[1].Original=()=>{slow.TrySetResult(true);release.Task.Wait(3000);return original();};
            try
            {
                key(Key.Right);
                if(await Task.WhenAny(slow.Task,Task.Delay(1500))!=slow.Task)throw new Exception("慢图未启动");
                key(Key.Right);await verify(2);
            }
            finally{release.TrySetResult(true);tiles[1].Original=original;}
            await Task.Delay(180);await verify(2);
            ChatImages.CheckCurrentDownload(paths[2]);
            key(Key.Escape);
            if(layer.IsVisible || layer.Tag!=null || image.Source!=null)throw new Exception("未退出多图预览");
            single.Preview();
            if(count.IsVisible || prev.IsVisible || next.IsVisible || !((Border)window.FindName("PictureTools")).IsVisible)
                throw new Exception("单图误带翻页控件");
            key(Key.Escape);await Task.Delay(120);
            if(image.Source!=null)throw new Exception("关闭后旧图片又显示了");
            Console.WriteLine("通过 快速切换时丢弃过期原图、退出后释放图片组、单图保留原工具");
            var before=attachments.Count;
            AddBytes("第一张.png",File.ReadAllBytes(paths[0]));AddBytes("说明.txt",new byte[]{65});AddBytes("第二张.png",File.ReadAllBytes(paths[2]));
            for(int i=0;i<100 && PreparingFiles;i++)await Task.Delay(20);
            var cards=attachments.Skip(before).SelectMany(a=>a.Card.Children.OfType<ImageTile>()).ToArray();
            await Task.WhenAll(cards.Select(x=>x.Loading));
            cards[1].Preview();
            if(count.Text!="第 2 张，共 2 张")throw new Exception("草稿混入非图片附件");
            key(Key.Left);
            if((string)info.ToolTip!="第一张.png")throw new Exception("草稿翻页顺序不符");
            key(Key.Escape);
            RemoveFile(attachments[before]);
            cards[1].Preview();
            if(count.IsVisible)throw new Exception("移除的附件仍参与翻页");
            key(Key.Escape);
            foreach(var attachment in attachments.Skip(before).ToArray())RemoveFile(attachment);
            Console.WriteLine("通过 输入框图片组跳过普通附件并排除已移除的图片");
        }
        internal async System.Threading.Tasks.Task CheckPictures(Panel panel)
        {
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots","SavedFilter.png");
            var img=ChatImages.Decode(path,int.MaxValue);
            var draft=Draft;
            ChatImages.Open(img,null,"示例.png",path,to=>File.Copy(path,to,true),this);
            var overlay=(Image)panel.Window.FindName("ImagePreview");
            panel.Window.UpdateLayout();
            int fittedWidth=(int)Math.Round(overlay.Width*VisualTreeHelper.GetDpi(overlay).DpiScaleX);
            for(int i=0;i<100 && ((BitmapSource)overlay.Source).PixelWidth!=fittedWidth;i++)await System.Threading.Tasks.Task.Delay(25);
            if(!overlay.IsVisible || ((BitmapSource)overlay.Source).PixelWidth!=fittedWidth)
                throw new Exception("对话图片未按窗口物理像素重采样 "+fittedWidth+" 实际 "+((BitmapSource)overlay.Source).PixelWidth);
            ((Button)panel.Window.FindName("ActualSize")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(overlay.Source!=img)throw new Exception("浮层未还原原始图片");
            Console.WriteLine("通过 对话大图按实际窗口像素重采样，切换原始大小后恢复原件");
            var names=new[]{"复制图像","下载副本","在新标签页中打开图像","添加到聊天","在资源管理器中打开"};
            if(!overlay.ContextMenu.Items.OfType<MenuItem>().Select(m=>m.Header.ToString()).SequenceEqual(names))
                throw new Exception("图片菜单不完整");
            ((MenuItem)overlay.ContextMenu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if(selectedTab==null || selectedTab.Kind!=PageType.Picture || overlay.Source!=null)throw new Exception("右键未在独立标签中打开图片");
            var page=selectedTab.Page;
            var picture=(Image)page.FindName("ImagePreview");
            if(page.FindName("PictureTools")!=null || page.FindName("DefaultOpen")!=null ||
                page.FindName("PictureInfo")==null || page.FindName("ZoomMenu")==null || page.FindName("ImageSave")==null)
                throw new Exception("图片标签页应只保留图像、比例和下载");
            var zoom=(Button)page.FindName("ZoomMenu");
            Action<int> scale=index=>{
                zoom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ((MenuItem)zoom.ContextMenu.Items[index]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                zoom.ContextMenu.IsOpen=false;
            };
            var dpi=VisualTreeHelper.GetDpi(picture);
            var area=(ScrollViewer)page.FindName("ImageScroll");
            int target=(int)Math.Round(img.PixelWidth*ChatImages.FitRatio(img,area.ActualWidth,area.ActualHeight,dpi.DpiScaleX,dpi.DpiScaleY));
            for(int i=0;i<80 && ((BitmapSource)picture.Source).PixelWidth!=target;i++)await System.Threading.Tasks.Task.Delay(25);
            if(((BitmapSource)picture.Source).PixelWidth!=target || Math.Abs(picture.ActualWidth*dpi.DpiScaleX-target)>1 ||
                RenderOptions.GetBitmapScalingMode(picture)!=BitmapScalingMode.NearestNeighbor)
                throw new Exception("标签预览没有按目标像素重采样 "+target+" 实际 "+((BitmapSource)picture.Source).PixelWidth);
            Check.Snapshot(panel.Window,"ImageTab");
            scale(0);scale(1);scale(2);
            await System.Threading.Tasks.Task.Delay(200);
            if(picture.Source!=img || Math.Abs(picture.ActualWidth*dpi.DpiScaleX-img.PixelWidth)>1)throw new Exception("快速缩放后原始像素被覆盖");
            Console.WriteLine("通过 图片标签默认适应实际窗口、物理像素采样、连续切换比例后恢复原件");
            var previous=selectedTab;
            ((MenuItem)picture.ContextMenu.Items[3]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            for(int i=0;i<140 && (attachments.Count==0 || PreparingFiles);i++)await System.Threading.Tasks.Task.Delay(25);
            if(attachments.Count!=1 || !attachments[0].Image || fileOpen || Draft!=draft)throw new Exception("图像未仅添加到当前草稿");
            var tile=attachments[0].Card.Children.OfType<ImageTile>().Single();
            for(int i=0;i<100 && tile.ContextMenu==null;i++)await System.Threading.Tasks.Task.Delay(20);
            if(tile.ToolTip!=null || tile.ContextMenu==null || tile.ContextMenu.Items.Count!=5)throw new Exception("缩略图重复提示或右键功能缺失");
            ((MenuItem)tile.ContextMenu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            for(int i=0;i<120 && !fileOpen;i++)await System.Threading.Tasks.Task.Delay(20);
            var card=previous.Header.ToolTip as ToolTip;
            if(card==null || !(((StackPanel)card.Content).Children[1] is Image) || previous.Header.Width!=selectedTab.Header.Width)
                throw new Exception("图片标签宽度或悬停预览异常");
            card.PlacementTarget=previous.Header;card.IsOpen=true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if(card.ActualWidth<300)throw new Exception("悬浮卡片不可见");
            card.IsOpen=false;
            Console.WriteLine("通过 图片标签悬停预览与对话附件提示分离");
            zoom=(Button)selectedTab.Page.FindName("ZoomMenu");scale(2);
            if(!fileOpen || sideTabs.Count(t=>t.Kind==PageType.Picture)!=2 ||
                !JiraClient.SamePixels(img,(BitmapSource)((Image)selectedTab.Page.FindName("ImagePreview")).Source))
                throw new Exception("缩略图打开的新标签未读取原图");
            foreach(var tab in sideTabs.Where(t=>t.Kind==PageType.Picture).ToArray())CloseTab(tab);
            RemoveFile(attachments[0]);
            Console.WriteLine("通过 预览和缩略图右键菜单、独立图片标签、完整像素和仅加入聊天草稿");
        }
        void CheckReferenceClipboard(Panel panel,string withTwo)
        {
            // 使用与桌面端相同的嵌套结构，路径和文件名仅为测试数据。
            var sample=new DataObject();
            sample.SetData(DataFormats.Html,"Version:0.9\r\n<html><body><!--StartFragment--><p data-pm-slice=\"1 1 []\">测试<span at-mention-label=\"Demo.vue\" at-mention-path=\"src/Demo.vue\" at-mention-fs-path=\"D:/demo/src/Demo.vue\" data-prompt-link-href=\"D:/demo/src/Demo.vue\" data-prompt-link-label=\"Demo.vue\" class=\"_Mention_example\" data-appearance=\"inline-mention\"><span contenteditable=\"false\"></span><span>Demo.vue</span></span> </p><!--EndFragment--></body></html>");
            sample.SetData(DataFormats.UnicodeText,"测试Demo.vue ");
            Draft="前后";
            var paragraph=(System.Windows.Documents.Paragraph)input.Document.Blocks.FirstBlock;
            var cursor=paragraph.Inlines.FirstInline.ContentStart.GetPositionAtOffset(1);
            input.Selection.Select(cursor,cursor);
            if(!FileReferences.TryPaste(input,sample,"测试Demo.vue ",@"D:\demo","") || Draft!="前测试@\"./src/Demo.vue\" 后")
                throw new Exception("桌面端引用粘贴位置不正确 "+Draft);
            input.Undo();
            if(Draft!="前后")throw new Exception("无法整段撤销粘贴 "+Draft);
            input.SelectAll();
            if(!PasteAttachment(sample) || Draft!="测试@\"D:/demo/src/Demo.vue\" " || HasFiles)throw new Exception("外部项目文件被重定向 "+Draft);
            input.SelectAll();
            if(!FileReferences.TryPaste(input,sample,"测试Demo.vue ",@"D:\tree",@"D:\demo") || Draft!="测试@\"./src/Demo.vue\" ")
                throw new Exception("基准项目文件未映射到工作区 "+Draft);
            Console.WriteLine("通过 桌面端剪贴板引用、光标插入、整段撤销、跨项目路径和 worktree 映射");
            IDataObject copied=null;
            string message=withTwo+"\n\n对比 <A> & 🙂 @\"./中文 & 空格/文件.cs\" ";
            Draft=message;
            input.SelectAll();
            // 拦截真实复制事件并取消系统写入，测试不会替换用户的剪贴板。
            DataObjectCopyingEventHandler capture=(s,e)=>{copied=e.DataObject;e.CancelCommand();};
            DataObject.AddCopyingHandler(input,capture);
            try{input.Copy();}finally{DataObject.RemoveCopyingHandler(input,capture);}
            if(copied==null || !copied.GetDataPresent(DataFormats.Html,false))throw new Exception("选区复制未包含文件引用");
            var unicode=(string)copied.GetData(DataFormats.UnicodeText);
            var html=(string)copied.GetData(DataFormats.Html);
            if(unicode!="检查 BomView.vue 逻辑\n再检查 BomView.vue\n\n对比 <A> & 🙂 文件.cs " ||
               !html.Contains("at-mention-path=\"中文 &amp; 空格/文件.cs\"") ||
               !html.Contains("data-prompt-link-href=\""+dir.Replace('\\','/')+"/src/modules/bom/BomView.vue\""))
                throw new Exception("纯文本或引用路径不正确 "+unicode);
            var bytes=System.Text.Encoding.UTF8.GetBytes(html);
            Func<string,int> pos=name=>Int32.Parse(html.Substring(html.IndexOf(name+":",StringComparison.Ordinal)+name.Length+1,10));
            var fragment=System.Text.Encoding.UTF8.GetString(bytes,pos("StartFragment"),pos("EndFragment")-pos("StartFragment"));
            if(!fragment.StartsWith("<p data-pm-slice=\"1 1 []\">") || !fragment.EndsWith("</p>") || pos("EndHTML")!=bytes.Length)
                throw new Exception("剪贴板 UTF-8 字节位置偏移");
            input.SelectAll();
            if(!PasteAttachment(copied) || Draft!=message || HasFiles)throw new Exception("多文件复制粘贴路径丢失 "+Draft);
            if(input.Document.Blocks.Count!=1)throw new Exception("引用换行添加了额外的段间距");
            panel.Window.UpdateLayout();
            Check.Snapshot(panel.Window,"ReferenceClipboard");
            Draft="@\"./中文 & 空格/文件.cs\"";
            input.SelectAll();
            copied=null;
            DataObject.AddCopyingHandler(input,capture);
            try{input.Copy();}finally{DataObject.RemoveCopyingHandler(input,capture);}
            if(copied==null || (string)copied.GetData(DataFormats.UnicodeText)!="文件.cs" || !PasteAttachment(copied) ||
                Draft!="@\"./中文 & 空格/文件.cs\"")throw new Exception("只复制文件引用时路径丢失 "+Draft);
            Console.WriteLine("通过 单独复制文件引用，输入框保留紧凑的行间距");
            input.SelectAll();
            if(!PasteAttachment(new DataObject(DataFormats.UnicodeText,withTwo)) || Draft!=withTwo)
                throw new Exception("纯文本路径引用未还原 "+Draft);
            if(FileReferences.TryPaste(input,sample,"测试Other.vue ",dir,"") || PasteAttachment(new DataObject(DataFormats.UnicodeText,"https://example.org/src/test.vue")))
                throw new Exception("不匹配的引用或网页链接被转换");
            Console.WriteLine("通过 多文件互粘，保留中文、空格、换行与表情，校验 HTML 字节偏移和普通文字回退");
        }
        void CheckTextEditor(Window window,Attachment file,string replacement,bool apply,bool capture=false)
        {
            string previous=file.Value;
            Exception error=null;
            var op=window.Dispatcher.InvokeAsync(()=>{
                try
                {
                    var editor=(TextBox)((ContentControl)window.FindName("Editor")).Content;
                    if(window.Height==460)Check.Snapshot(window,"TextCompact");
                    window.UpdateLayout();
                    if(!InlinePrompt.Active || editor==null || !editor.AcceptsReturn || editor.Text!=previous ||
                        editor.ActualWidth<400 || editor.ActualHeight<115 || editor.ActualHeight>window.Height-200)
                        throw new Exception("文本编辑器没有显示完整的附件副本 "+window.Height+"  "+(editor==null?"无编辑器":editor.ActualWidth+"×"+editor.ActualHeight+"  "+editor.Text.Length+" / "+previous.Length));
                    if(capture)Check.Snapshot(window,"TextEditor");
                    editor.Text=replacement;
                    if(((TextBlock)window.FindName("TextCount")).Text!=replacement.Length.ToString("N0")+" 字符")
                        throw new Exception("字符数未更新");
                }
                catch(Exception ex){error=ex;}
                finally{((Button)window.FindName(apply?"Confirm":"Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            },DispatcherPriority.Loaded);
            ((Button)file.Card.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!op.Task.IsCompleted){op.Abort();throw new Exception("点击附件没有打开编辑器");}
            if(error!=null)throw error;
            if(file.Value!=(apply?replacement:previous) || InlinePrompt.Active ||
                ((ContentControl)window.FindName("Editor")).Content!=null)
                throw new Exception("编辑附件后状态错误");
        }
        internal string CheckAttachedIssue(Ticket expected,bool textOnly)
        {
            string sent;
            Input(out sent);
            if(!IncludeTicket || ticketText.Name!=expected.Key+".txt" || !sent.Contains(ticketText.Value) ||
                !sent.Contains(ticketText.Name) || !Get<WrapPanel>("Attached").Children.Contains(ticketText.Card) ||
                (!ticketText.Card.IsVisible && Root.IsVisible) ||
                textOnly && (!ticketText.Value.Contains(expected.Description) || attachments.Count!=1 ||
                    sent.Contains("APP-101.txt") || sent.Contains("test attachment")))
                throw new Exception("面包屑切换后右侧工单资料错误 "+expected.Key);
            return ticketText.Value;
        }
        void CheckTicketText(Panel panel)
        {
            var original=ticket.Description;
            var sample="复现步骤\n1. 勾选表格中的两条记录。\n2. 筛选后再清空筛选条件。\n\n预期结果\n仍然保留已勾选的记录。\n\n回归范围\n"+
                String.Join("\n",Enumerable.Range(1,100).Select(i=>i+". 请检查筛选、翻页、返回列表后的选择状态。"))+"\n原文尾部";
            ticket.Description=sample;
            RefreshTicket(ticket,ticketApi);
            ticket.Description=original;
            string text;
            var first=ticketText;
            if(first==null || first.Name!=ticket.Key+".txt" || first!=attachments[0] || first.Edited ||
                first.Value!="描述\n"+sample.Replace("\n\n","\n")+"\n\n注释\n"+ticket.Comments.Replace("\n\n","\n") || Draft.Contains(sample))
                throw new Exception("工单长描述、评论或附件顺序异常");
            var spaced=new Ticket{Description="\r\n第一行\r\n \t\r\n\u200B\r\n  第二行\n\n{code:java}\n  a\n\n  b\n{code}\n",Comments="\r\n注释内容\n\n"};
            if(spaced.ChatDetails!="描述\n第一行\n  第二行\n{code:java}\n  a\n\n  b\n{code}\n\n注释\n注释内容")
                throw new Exception("自动整理工单换行时破坏了代码块或缩进");
            Console.WriteLine("通过 工单描述和注释去除无效空行，保留缩进与代码段");
            Check.Snapshot(panel.Window,"JiraText");
            var cardText=Check.Visuals<TextBlock>(first.Card).ToArray();
            if(!cardText.Any(v=>v.Text=="Jira 任务要求") || !cardText.Any(v=>v.Text=="点击可编辑") || first.Card.Children.OfType<Button>().Any(b=>b.ToolTip!=null))
                throw new Exception("工单附件卡片文案或提示异常");
            Console.WriteLine("通过 Jira任务要求两行显示，附件不重复提示");
            CheckTextEditor(panel.Window,first,"取消时应放弃的文本",false,true);
            if(first.Edited)throw new Exception("取消后不应标为已编辑");
            panel.Resize(new Rect(0,0,980,460));
            CheckTextEditor(panel.Window,first,"紧凑窗口验证",false);
            panel.Resize(new Rect(0,0,1570,870));
            Console.WriteLine("通过 紧凑窗口中打开和取消长文本编辑");
            string custom="只使用这部分工单说明\r\n保留跨页选择。";
            CheckTextEditor(panel.Window,first,custom,true);
            RefreshTicket(ticket,ticketApi);SetTicket(ticket,ticketApi);
            panel.Window.UpdateLayout();
            if(!Check.Visuals<TextBlock>(first.Card).Any(t=>t.Text=="已编辑") || Check.Visuals<TextBlock>(first.Card).Any(t=>t.Text=="点击可编辑"))
                throw new Exception("已编辑的工单附件没有保留标识");
            Check.CaptureElement(first.Card,"JiraEdited",2);
            var editLink=Check.Visuals<TextBlock>(first.Card).Single(t=>t.Text=="已编辑");
            var editCard=first.Card.Children.OfType<Button>().First();
            if(!(editLink.Parent is StackPanel) || ((StackPanel)editLink.Parent).Background!=null ||
                editCard.Cursor!=System.Windows.Input.Cursors.Hand)throw new Exception("已编辑未使用无底色链接");
            editCard.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0){RoutedEvent=UIElement.MouseEnterEvent});
            if(editLink.TextDecorations!=TextDecorations.Underline)throw new Exception("编辑链接悬停时未显示下划线");
            Check.CaptureElement(first.Card,"JiraEditedHover",2);
            editCard.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0){RoutedEvent=UIElement.MouseLeaveEvent});
            Console.WriteLine("通过 编辑标识使用文字链接，悬停显示下划线并保留卡片的编辑入口");
            var parts=Input(out text);
            if(parts.Length!=2 || !text.Contains(JiraInstruction) || !text.Contains(first.Name) ||
                !text.Contains(custom) || text.IndexOf(custom)!=text.LastIndexOf(custom) || text.Contains("原文尾部") ||
                text.Contains(ticket.Comments) || !first.Edited || !HasManualFiles || ticket.Description!=original ||
                first.Size!=System.Text.Encoding.UTF8.GetByteCount(custom) || !text.Contains("test attachment"))
                throw new Exception("刷新后未仅保留用户确认的副本");
            Console.WriteLine("通过 工单长描述和注释的 TXT 编辑、取消、刷新保护和发送内容去重");
            AnswerRemoval(false);
            ((Button)first.Card.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!attachments.Contains(first) || first.Value!=custom)throw new Exception("取消移除附件应保留编辑副本");
            AnswerRemoval(true);
            ((Button)first.Card.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            RefreshTicket(ticket,ticketApi);Input(out text);
            if(IncludeTicket || text.Contains(custom) || text.Contains(JiraInstruction) || !text.Contains("test attachment"))
                throw new Exception("单独移除工单文本后仍在发送，或影响其他附件");
            Btn("TicketContext").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Input(out text);
            if(!IncludeTicket || ticketText.Value!=custom || attachments.Count!=5 || !text.Contains(custom))
                throw new Exception("重新附上丢失编辑，或重复加载附件");
            Console.WriteLine("通过 单独移除 TXT、保留图片和其他文件、重新附上编辑副本");
        }
        static void AnswerRemoval(bool accept)
        {
            var window=InlinePrompt.Owner.Window;
            window.Dispatcher.BeginInvoke(new Action(()=>{
                if(!InlinePrompt.Active || !((TextBlock)window.FindName("QuestionTitle")).Text.Contains("确认移除"))
                    throw new Exception("附件移除缺少二次确认");
                ((Button)window.FindName(accept?"Confirm":"Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
        }
        internal async System.Threading.Tasks.Task CheckAttachments(Panel panel)
        {
            string saved=Draft,root=dir;
            var size=new Rect(0,0,panel.Window.Width,panel.Window.Height);
            panel.Resize(new Rect(0,0,1570,870));
            var movie=new JiraFile{Name="演示.mp4",Size=250,Content="/jira/secure/attachment/558/movie.mp4"};
            var large=new JiraFile{Name="大文件.zip",Size=20000000,Content="/jira/secure/attachment/559/large.zip"};
            ticket.Files.Add(movie);ticket.Files.Add(large);
            ClearTicketFiles();TicketFiles();UpdatePlus();
            for(int i=0;PreparingFiles && i<160;i++)await System.Threading.Tasks.Task.Delay(30);
            if(PreparingFiles || attachments.Count(a=>a.Selected)!=3 || attachments.Count!=5 || attachments.Any(a=>a.Error!=null))
                throw new Exception("工单附件去重或选择有误 "+String.Join(", ",attachments.Select(a=>a.Name+" "+a.Selected+" "+a.Error)));
            Draft="请根据附件分析表格选择问题";
            string text;
            if(Input(out text).Length!=2 || !text.Contains("test attachment") || text.Contains("演示.mp4") || text.Contains("大文件.zip"))
                throw new Exception("工单图文发送有误");
            Console.WriteLine("通过 Jira 图文去重、视频和大文件按需附上");
            await System.Threading.Tasks.Task.Delay(180);
            Check.Snapshot(panel.Window,"JiraAttachments");
            CheckTicketText(panel);
            RemoveFile(attachments.First(a=>a.Name=="report.txt"));
            Input(out text);
            if(text.Contains("test attachment"))throw new Exception("仍发送已取消的文件");
            ticket.Files.Remove(movie);ticket.Files.Remove(large);
            ClearTicketFiles();UpdatePlus();
            var pix=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{12,43,205,0},4);
            var png=PastedBitmap(pix);
            var data=new DataObject();
            data.SetData("PNG",new MemoryStream(png));
            if(!PasteAttachment(data))throw new Exception("无法识别剪贴板 PNG");
            var paragraph=new string('字',2000);
            if(!PasteAttachment(new DataObject(DataFormats.UnicodeText,paragraph)) || PasteAttachment(new DataObject(DataFormats.UnicodeText,"短文本")))
                throw new Exception("粘贴文本长度判断有误");
            dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"quick-files");
            string sub=Path.Combine(dir,"src","modules","bom"),skip=Path.Combine(dir,"node_modules");
            Directory.CreateDirectory(sub);Directory.CreateDirectory(skip);
            File.WriteAllText(Path.Combine(sub,"BomView.vue"),"<template>\n  <p>{{ title }}</p>\n</template>\n\n<script setup lang=\"ts\">\nconst title: string = '物料清单'\n</script>\n\n<style scoped>\np { color: navy; }\n</style>");
            File.WriteAllText(Path.Combine(skip,"BomView.vue"),"skip");
            foreach(string name in new[]{"BomView.json","BomView.docx","BomView.xlsx","BomView.pdf","BomView.pptx"})
                File.WriteAllText(Path.Combine(sub,name),"sample");
            string binary=Path.Combine(dir,"说明.pdf");
            File.WriteAllText(binary,"test");
            if(!PasteAttachment(new DataObject(DataFormats.FileDrop,new[]{binary})))throw new Exception("剪贴板文件无法识别");
            for(int i=0;PreparingFiles && i<100;i++)await System.Threading.Tasks.Task.Delay(20);
            var tile=attachments.First(a=>a.Image);
            var converted=new FormatConvertedBitmap(ChatImages.Decode(tile.Value,1),PixelFormats.Bgra32,null,0);
            var rgb=new byte[4];converted.CopyPixels(rgb,4,0);
            if(rgb[2]!=205 || rgb[3]!=255)throw new Exception("零透明通道截图为空白");
            await PrepareFilePaths();
            if(Input(out text).Length!=2 || !text.Contains(paragraph) || !text.Contains(binary))throw new Exception("粘贴文件或长文本未带入");
            await System.Threading.Tasks.Task.Delay(150);
            var pasted=attachments.Single(a=>a.Name.EndsWith(".txt"));
            CheckTextEditor(panel.Window,pasted,"调整后的粘贴内容",true);
            string local=Path.Combine(dir,"说明.TXT");
            File.WriteAllText(local,"本地原文");Files(new[]{local});
            for(int i=0;PreparingFiles && i<100;i++)await System.Threading.Tasks.Task.Delay(20);
            CheckTextEditor(panel.Window,attachments.Single(a=>a.FilePath==local),"仅发送本地文件副本",true);
            if(IncludeTicket)AnswerRemoval(true);
            Btn("TicketContext").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(IncludeTicket)AnswerRemoval(true);
            Btn("TicketContext").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Input(out text);
            if(IncludeTicket || text.Contains(JiraInstruction) || text.Contains("本地原文") || text.Contains(paragraph) ||
                !text.Contains("调整后的粘贴内容") || !text.Contains("仅发送本地文件副本") || File.ReadAllText(local)!="本地原文")
                throw new Exception("关闭工单资料时影响独立文本附件或源文件");
            Console.WriteLine("通过 粘贴及本地 TXT 可编辑，原件未变，关闭附上工单保留手动附件");
            var largeText=Path.Combine(dir,"更大的文件.txt");
            var sample=String.Concat(Enumerable.Repeat("大文件中需要删去的段落\n",9000));
            File.WriteAllText(largeText,sample);Files(new[]{largeText});
            var big=attachments.Single(a=>a.FilePath==largeText);
            if(big.Value!=null || !big.EditableTxt)throw new Exception("大文件没有按需读取");
            ((Button)big.Card.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;!InlinePrompt.Active && i<100;i++)await System.Threading.Tasks.Task.Delay(30);
            var largeEditor=(TextBox)((ContentControl)panel.Window.FindName("Editor")).Content;
            bool complete=largeEditor!=null && largeEditor.Text==sample;
            if(largeEditor!=null)largeEditor.Text="仅保留这一句";
            ((Button)panel.Window.FindName("Confirm")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await System.Threading.Tasks.Task.Delay(40);
            Input(out text);
            if(!complete || !text.Contains("仅保留这一句") || text.Contains(largeText) || text.Contains("需要删去的段落") ||
                File.ReadAllText(largeText)!=sample)throw new Exception("大文件编辑或发送异常");
            Console.WriteLine("通过 256 KB 以上 TXT 按需编辑，发送用户选定的副本");
            var thumb=(Border)tile.Card.Children[0];
            if(!(thumb.Background is ImageBrush))throw new Exception("剪贴板缩略图为空白");
            Check.ClickThumbnail(thumb);
            if(((Grid)panel.Window.FindName("ImageLayer")).Visibility!=Visibility.Visible)throw new Exception("剪贴板图片无法预览");
            ((Button)panel.Window.FindName("ImageClose")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Console.WriteLine("通过 剪贴板图片像素与预览、长文本附件、文件粘贴和取消发送");
            foreach(var a in attachments.ToArray())RemoveFile(a);
            var pixels=new byte[4608*400*4];
            new Random(33).NextBytes(pixels);
            var original=BitmapSource.Create(4608,400,144,144,PixelFormats.Bgr32,null,pixels,4608*4);
            var full=new DataObject();
            full.SetData("PNG",new MemoryStream(PastedBitmap(original)));
            if(!PasteAttachment(full))throw new Exception("无法粘贴宽幅图片");
            for(int i=0;PreparingFiles && i<200;i++)await System.Threading.Tasks.Task.Delay(25);
            var photo=attachments.Single();
            string historyId=Guid.NewGuid().ToString("D");
            string home=Environment.GetEnvironmentVariable("CODEX_HOME");
            await System.Threading.Tasks.Task.Run(()=>ChatImages.KeepOriginal(historyId,photo.Value,photo.Name,photo.Original,home));
            var archived=ChatImages.HistoryImage(historyId,photo.Value,home);
            if(!File.ReadAllBytes(archived).SequenceEqual(photo.Original) || !JiraClient.SamePixels(original,ChatImages.Decode(archived,int.MaxValue)) ||
                ChatImages.HistoryImage(Guid.NewGuid().ToString(),photo.Value,home)!=photo.Value)throw new Exception("历史图片丢失原始内容或关联到其他对话");
            Console.WriteLine("通过 转码后重读原图和下载内容一致，其他对话不会混入");
            var preview=(Border)photo.Card.Children[0];
            for(int i=0;!(preview.Background is ImageBrush) && i<100;i++)await System.Threading.Tasks.Task.Delay(20);
            var small=(BitmapSource)((ImageBrush)preview.Background).ImageSource;
            double density=VisualTreeHelper.GetDpi(preview).DpiScaleX;
            if(small.PixelWidth!=small.PixelHeight || small.PixelWidth!=Math.Round(preview.Width*density)-2*Math.Round(density) ||
                RenderOptions.GetBitmapScalingMode(preview)!=BitmapScalingMode.NearestNeighbor || photo.Original==null)
                throw new Exception("缩略图未按边框内的物理像素裁切 "+small.PixelWidth+"x"+small.PixelHeight);
            Check.ClickThumbnail(preview);
            var picture=(Image)panel.Window.FindName("ImagePreview");
            for(int i=0;(picture.Source==null || picture.Source==small) && i<200;i++)await System.Threading.Tasks.Task.Delay(20);
            panel.Window.UpdateLayout();
            if(!JiraClient.SamePixels(original,(BitmapSource)picture.Source))throw new Exception("预览没有使用原图");

            var zoomButton=(Button)panel.Window.FindName("ZoomMenu");
            zoomButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu=zoomButton.ContextMenu;
            if(menu==null || !menu.IsOpen || !menu.Items.OfType<MenuItem>().Select(x=>x.Header.ToString()).SequenceEqual(new[]{"25%","50%","100%","150%","200%","缩放至适合窗口"}) ||
                !menu.Items.OfType<MenuItem>().Last().IsChecked)throw new Exception("预览比例菜单不正确");
            ((MenuItem)menu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));menu.IsOpen=false;
            if(!JiraClient.SamePixels(original,(BitmapSource)picture.Source))throw new Exception("切换原始大小后未恢复原图");
            if(Math.Abs(picture.Width*VisualTreeHelper.GetDpi(picture).DpiScaleX-4608)>.1)throw new Exception("预览原始宽度不正确");
            var open=(Button)panel.Window.FindName("ImageOpen");
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(open.ContextMenu==null || !open.ContextMenu.Items.OfType<MenuItem>().Select(x=>x.Header.ToString()).SequenceEqual(new[]{FileApp.Default("sample.png").Name,"打开所在文件夹","另存为…"}))
                throw new Exception("图片文件菜单不完整");
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(open.ContextMenu!=null && open.ContextMenu.IsOpen)throw new Exception("再次单击未收起图片菜单");
            var wide=BitmapSource.Create(1700,290,144,144,PixelFormats.Bgr32,null,pixels,1700*4);
            if(ChatImages.FitRatio(wide,1200,600,1.5,1.5)!=1 || Math.Abs(ChatImages.FitRatio(wide,930,600,1.5,1.5)*1700-1395)>.001)
                throw new Exception("适应窗口时应按可用物理像素缩放");
            if(ChatImages.FitRatio(wide,1904,1023)!=1 || Math.Abs(ChatImages.FitRatio(wide,930,1023)*1700-930)>.001)
                throw new Exception("高分屏适应窗口错误");
            ((Button)panel.Window.FindName("ImageClose")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            RemoveFile(photo);
            Console.WriteLine("通过 大于 4 MB 的 4608 像素剪贴板原图预览、正方形缩略图、固定比例与文件菜单");
            input.Focus();
            Draft="检查 @BomView.vue 逻辑";input.CaretPosition=input.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward).GetPositionAtOffset(-3);
            SearchQuickFiles();
            Root.UpdateLayout();
            double chatHeight=scroll.ViewportHeight,chatOffset=scroll.VerticalOffset;
            var composerArea=Get<StackPanel>("ComposerArea");
            double composerY=composerArea.TranslatePoint(new Point(),Root).Y;
            var choices=Get<StackPanel>("FileChoices");
            for(int i=0;choices.Children.Count==0 && i<65;i++)await System.Threading.Tasks.Task.Delay(25);
            if(choices.Children.Count!=1)throw new Exception("文件候选不正确 "+choices.Children.Count+" 焦点 "+input.IsKeyboardFocused);
            Draft="@BomView";input.CaretPosition=input.Document.ContentEnd;SearchQuickFiles();
            for(int i=0;choices.Children.Count==0 && i<65;i++)await System.Threading.Tasks.Task.Delay(25);
            Root.UpdateLayout();
            var suggestions=Get<Border>("FileSuggestions");
            var bottom=suggestions.TranslatePoint(new Point(0,suggestions.ActualHeight),Root);
            if(chatHeight<=0 || scroll.ViewportHeight!=chatHeight || scroll.VerticalOffset!=chatOffset ||
               composerArea.TranslatePoint(new Point(),Root).Y!=composerY || Math.Abs(bottom.Y-composerY)>5 ||
               suggestions.ActualHeight<Math.Min(180,Get<Canvas>("ChoiceLayer").ActualHeight-1) || Math.Abs(suggestions.ActualWidth-composerArea.ActualWidth)>1)
                throw new Exception("文件候选挤占对话或未浮在输入区上方 "+chatHeight+" / "+scroll.ViewportHeight+" / "+composerY+" / "+bottom.Y+" / "+suggestions.RenderSize);
            Console.WriteLine("通过 文件引用候选从单行变为多行不挤动对话，宽度与输入框对齐");
            Check.Snapshot(panel.Window,"QuickFiles");
            if(choices.Children.Count!=6 || choices.Children.OfType<Button>().Any(x=>((DockPanel)x.Content).TranslatePoint(new Point(0,0),x).X>14) ||
                choices.Children.OfType<Button>().Select(x=>System.Windows.Automation.AutomationProperties.GetName(((DockPanel)x.Content).Children[0])).Distinct().Count()!=6)
                throw new Exception("候选文件图标类型或左对齐错误");
            Console.WriteLine("通过 Word、Excel、JSON、PDF、演示文稿与代码图标左对齐");
            Draft="检查 @BomView.vue 逻辑";input.CaretPosition=input.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward).GetPositionAtOffset(-3);SearchQuickFiles();
            for(int i=0;choices.Children.Count==0 && i<65;i++)await System.Threading.Tasks.Task.Delay(25);
            ((Button)choices.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;PreparingFiles && i<60;i++)await System.Threading.Tasks.Task.Delay(20);
            Input(out text);
            if(text!="检查 @\"./src/modules/bom/BomView.vue\" 逻辑" || text!=Draft || HasFiles || choices.Children.Count!=0)
                throw new Exception("文件引用应只发送相对路径并保留前后文 "+text);
            string originalDraft=Draft;
            Check.Snapshot(panel.Window,"FileReference");
            input.Undo();
            if(Draft!="检查 @BomView.vue 逻辑")throw new Exception("文件引用无法撤销 "+Draft);
            input.Redo();
            if(Draft!=originalDraft)throw new Exception("重做引用路径丢失 "+Draft);
            Draft=originalDraft+"\n再检查 @\"./其他 目录/BomView.vue\"";
            string withTwo=Draft;
            Input(out text);
            if(text!=originalDraft+"\n再检查 @\"./其他 目录/BomView.vue\"" || HasFiles)throw new Exception("同名文件引用丢失 "+text);
            Add("你","file-reference",text,false);
            var rendered=messages["file-reference"].User as RichTextBox;
            if(rendered==null || FileReferences.Read(rendered)!=withTwo)throw new Exception("消息中的引用路径不一致");
            Check.Snapshot(panel.Window,"FileReferenceSent");
            foreach(var editor in new[]{input,rendered})
            {
                var references=(System.Windows.Documents.Paragraph)editor.Document.Blocks.FirstBlock;
                var link=(Button)references.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().First().Child;
                link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for(int i=0;i<100 && (!fileOpen || !Btn("CopyCode").IsEnabled);i++)await System.Threading.Tasks.Task.Delay(20);
                if(!fileOpen || selectedTab.Path!=Path.Combine(sub,"BomView.vue") || sideTabs.Count!=1 || SourceText.SyntaxHighlighting==null ||
                    SourceText.Text!=File.ReadAllText(selectedTab.Path) || SourceText.IsReadOnly || Draft!=withTwo)
                    throw new Exception("文件引用未打开对应工作区的源码编辑器");
                using(var highlighter=new ICSharpCode.AvalonEdit.Highlighting.DocumentHighlighter(SourceText.Document,SourceText.SyntaxHighlighting))
                    foreach(int line in new[]{1,6,10})if(highlighter.HighlightLine(line).Sections.Count==0)throw new Exception("Vue 语法未着色 "+line);
                Check.Snapshot(panel.Window,"ReferenceCode");
                HideSide();
            }
            CloseTab(selectedTab);
            Console.WriteLine("通过 草稿、消息引用点击打开文件并复用标签，Vue 模板、脚本和样式均着色");
            CheckReferenceClipboard(panel,withTwo);
            Console.WriteLine("通过 @ 引用只发送相对路径，保留前后文、同名文件、空格、中文目录和撤销重做");
            foreach(var a in attachments.ToArray())RemoveFile(a);
            Draft="test@example.org";input.CaretPosition=input.Document.ContentEnd;
            if(quickRequest!=null)throw new Exception("邮箱误触发文件搜索");
            var screenshot=new DataObject();
            screenshot.SetData("PNG",new MemoryStream(File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots","JiraTabs932.png"))));
            PasteAttachment(screenshot);Files(new[]{Path.Combine(sub,"BomView.docx"),Path.Combine(sub,"BomView.xlsx")});
            Draft="请对照截图与附件检查页面";
            for(int i=0;PreparingFiles && i<100;i++)await System.Threading.Tasks.Task.Delay(20);
            await System.Threading.Tasks.Task.Delay(180);
            Check.Snapshot(panel.Window,"ClipboardFiles");
            if(attachments.Count!=3 || attachments.Any(a=>Math.Abs(((FrameworkElement)a.Card.Children[0]).ActualWidth-122)>1 ||
                Math.Abs(((FrameworkElement)a.Card.Children[0]).ActualHeight-122)>1))throw new Exception("图文附件尺寸不一致");
            Files(new[]{Path.Combine(sub,"BomView.pdf"),Path.Combine(sub,"BomView.json"),Path.Combine(sub,"BomView.pptx")});
            var strip=Get<ScrollViewer>("AttachmentStrip");
            for(int i=0;PreparingFiles && i<100;i++)await System.Threading.Tasks.Task.Delay(20);
            // 先让新增卡片的布局和焦点定位完成，再从用户实际看到的起点发送滚轮事件。
            await panel.Window.Dispatcher.InvokeAsync(()=>panel.Window.UpdateLayout(),DispatcherPriority.ApplicationIdle).Task;
            if(strip.ScrollableWidth<1 || strip.ComputedHorizontalScrollBarVisibility==Visibility.Visible)throw new Exception("多附件滚动区域不正确");
            tile=attachments.First(a=>a.Image);
            foreach(var inputs in new[]{new[]{-37},new[]{-7,-12,-15},new[]{46},new[]{-240},new[]{-1200,17},new[]{1200}})
            {
                double expected=strip.HorizontalOffset;
                foreach(int delta in inputs)
                {
                    var wheel=new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,delta){
                        RoutedEvent=System.Windows.Input.Mouse.PreviewMouseWheelEvent};
                    tile.Card.RaiseEvent(wheel);
                    if(!wheel.Handled)throw new Exception("附件区域未响应滚轮");
                    expected=Math.Max(0,Math.Min(strip.ScrollableWidth,expected-delta));
                }
                // 横移请求在下一轮布局生效，等待滚动容器完成这一批滚轮事件。
                for(int frame=0;frame<12;frame++)
                {
                    panel.Window.UpdateLayout();
                    if(Math.Abs(strip.HorizontalOffset-expected)<=1)break;
                    await System.Threading.Tasks.Task.Delay(16);
                }
                if(Math.Abs(strip.HorizontalOffset-expected)>1)
                    throw new Exception("附件横移应为 "+expected+"，实际为 "+strip.HorizontalOffset+"，可滚动宽度 "+strip.ScrollableWidth+"，布局 "+strip.IsMeasureValid+"/"+strip.IsArrangeValid);
            }
            await System.Threading.Tasks.Task.Delay(230);
            if(Math.Abs(((TranslateTransform)Get<WrapPanel>("Attached").RenderTransform).X)>.1)throw new Exception("附件滚动未在预期位置停止");
            Console.WriteLine("通过 图文卡片等大且隐藏滚动条，支持小幅、连续、快速和反向滚动");
            foreach(var a in attachments.ToArray())RemoveFile(a);
            dir=root;Draft=saved;TicketFiles();UpdatePlus();panel.Resize(size);
            Console.WriteLine("通过 @ 只选择当前目录文件，保留前后文字，忽略依赖与邮箱");
        }
        internal async Task CheckConsoleColors()
        {
            var tab=selectedTab;
            if(tab==null || tab.Kind!=PageType.Log)throw new Exception("未打开构建日志");
            var page=(DockPanel)tab.Page;
            var log=page.Children.OfType<TextBox>().Single();
            // 测试在工单编辑后会隐藏宿主窗口。临时恢复离屏窗口，实际触发可见页签的自动刷新。
            var host=Window.GetWindow(Root);
            bool restore=host!=null && !host.IsVisible && Environment.GetEnvironmentVariable("TASKCENTER_UI_TEST")=="offscreen";
            try
            {
                if(restore)host.Show();
                Root.UpdateLayout();
                if(!page.IsVisible)((Button)((DockPanel)page.Children[1]).Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for(int i=0;i<150 && !log.Text.Contains("Finished: SUCCESS");i++)await Task.Delay(50);
                if(page.ActualWidth>0 && page.ActualHeight>0)Check.CaptureElement(page,"JenkinsConsoleLight",1);
            }
            finally{if(restore)host.Hide();}
            if(!log.Text.Contains("项目构建完成") || !log.Text.Contains("Finished: SUCCESS"))
                throw new Exception("未显示模拟构建日志 "+page.IsVisible+"/"+fileOpen+"/"+log.Text.Length+"/"+
                    ((DockPanel)page.Children[1]).Children.OfType<TextBlock>().Single().Text);
            if(log.VerticalContentAlignment!=VerticalAlignment.Top ||
                ((SolidColorBrush)log.Background).Color!=Colors.White || ((SolidColorBrush)log.Foreground).Color!=Colors.Black ||
                !log.IsReadOnly || log.TextWrapping!=TextWrapping.NoWrap)throw new Exception("构建日志样式错误 "+log.Background+"/"+log.Foreground);
            CloseTab(tab);
            Console.WriteLine("通过 Jenkins 日志白底黑字，保留中文、只读及原始行");
        }
        internal async Task CheckTabOverflow()
        {
            var pages=Enumerable.Range(1,14).Select(n=>AddSideTab(PageType.Log,"构建日志 "+n)).ToList();
            ShowSideTab(pages.Last());Root.UpdateLayout();
            if(Btn("MoreTabs").Visibility!=Visibility.Visible || !pages.Last().Header.IsVisible ||
                !orderedTabs[0].Header.IsVisible || pages[11].Header.IsVisible)throw new Exception("页签溢出时没有保留当前项和前排页签");
            var first=orderedTabs[0].Header;
            var firstOwner=orderedTabs[0].Owner;
            MoveTab(0,1);Root.UpdateLayout();
            if(orderedTabs[1].Header!=first || selectedTab!=pages.Last())throw new Exception("移动页签后顺序或选中项异常");
            Btn("MoreTabs").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(90);
            var card=(Border)tabMenu.Child;
            var list=(StackPanel)((ScrollViewer)card.Child).Content;
            if(list.Children.Count!=orderedTabs.Count(t=>t.Header.Visibility==Visibility.Collapsed))throw new Exception("更多页签列表与隐藏项不一致");
            var close=(Button)((DockPanel)list.Children[0]).Children[0];
            if(close.Opacity!=0 || close.IsHitTestVisible || close.ActualWidth!=24)throw new Exception("页签菜单关闭按钮未隐藏或没有保留宽度");
            Check.CaptureElement(card,"TabOverflow",1.25);
            var extra=orderedTabs.Where(t=>t.Header.Visibility==Visibility.Collapsed).ToList();
            var hidden=extra.First(t=>t.Owner==this && t.Page!=null);
            ((Button)((DockPanel)list.Children[extra.IndexOf(hidden)]).Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Root.UpdateLayout();
            if(selectedTab!=hidden.Page || !hidden.Header.IsVisible)throw new Exception("选择收起的页签没有立即展示");
            HideSide();
            foreach(var page in pages)DropTab(page);
            Root.UpdateLayout();
            if(Btn("MoreTabs").Visibility!=Visibility.Collapsed || !orderedTabs.Any(t=>t.Owner==firstOwner && t.Header.IsVisible))throw new Exception("关闭多余页签后未恢复");
            Console.WriteLine("通过 页签跨类型排序、溢出菜单、激活隐藏项与关闭恢复");
        }
        internal void CheckIssueTabs(Panel panel)
        {
            var size=new Rect(0,0,panel.Window.Width,panel.Window.Height);
            string draft=Draft;
            Draft="保留工单草稿";
            foreach(int width in new[]{1680,932})
            {
                panel.Resize(new Rect(0,0,width,790));
                Check.Snapshot(panel.Window,"JiraChat"+width);
                if(Btn("IssueTab").Visibility!=Visibility.Visible || Btn("PaneToggle").Visibility!=Visibility.Collapsed)
                    throw new Exception("工单对话没有固定标签");
                Btn("AddTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check.Snapshot(panel.Window,"JiraTabs"+width);
                if(Get<DockPanel>("IssueTools").Visibility!=Visibility.Visible || Btn("NewIssueChat").Visibility!=Visibility.Visible || Btn("NewIssueChat").ActualWidth<102 || Root.FindName("NewPage")!=null || Btn("NewIssueChat").Parent!=Get<UniformGrid>("SideTools") ||
                    panel.Board.Root.FindName("NewIssueChat")!=null || Get<TextBlock>("NewIssueKey").Text!=ticket.Key)
                    throw new Exception("新建工单对话入口位置错误");
                if((string)Btn("BrowseSource").Content!="查看工作区" || Btn("BrowseSource").ActualWidth<92 || Btn("NewBrowser").ActualWidth<92)
                    throw new Exception("查看工作区或浏览器入口布局异常");
                var page=selectedTab;
                if(Get<GridSplitter>("SourceGrip").Visibility==Visibility.Visible || Get<DockPanel>("MainChat").Visibility==Visibility.Visible ||
                    Get<DockPanel>("SourcePane").Visibility!=Visibility.Visible || Btn("IssueTab").ActualWidth<60 || Btn("AddTab").ActualWidth<20)
                    throw new Exception("Jira 新标签页出现第三栏或按钮被裁切");
                var board=panel.Board.Root;
                var grid=(Grid)board.FindName("Split");
                Btn("SourceClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check.Snapshot(panel.Window,"Hidden"+width);
                if(grid.ColumnDefinitions[2].ActualWidth>0 || grid.ColumnDefinitions[1].ActualWidth>0 ||
                    grid.ColumnDefinitions[0].ActualWidth<grid.ActualWidth-1 || ((Button)board.FindName("ExpandChat")).Visibility!=Visibility.Visible)
                    throw new Exception("收起后右侧残留占位");
                ((Button)board.FindName("ExpandChat")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!fileOpen || selectedTab!=page)throw new Exception("展开后丢失当前标签");
                Btn("IssueTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(fileOpen || !sideTabs.Contains(page) || Draft!="保留工单草稿" || Get<DockPanel>("MainChat").Visibility!=Visibility.Visible)
                    throw new Exception("返回工单对话丢失草稿或标签");
                CloseTab(page);
            }
            Draft=draft;panel.Resize(size);
            Console.WriteLine("通过 宽窄工单页对话、工具同级标签，切换保留草稿");
        }
        internal void VerifyMarkers(List<FlowItem> entries)
        {
            ResetTranscript();
            var page=new StackPanel();
            foreach(var row in entries)
            {
                var id=row.Turn+"/"+row.Id;
                Add(row.Kind,id,row.Text,false,page);
                Add(row.Kind,id,row.Text,false,page);
                var item=messages[id];
                if(item.BrowserCard==null || item.Group!=null || !Equals(item.BrowserCard.Content,BrowserCaption(row.Text)))
                    throw new Exception("历史记录没有显示独立浏览器摘要");
            }
            if(entries.Count==0 || messages.Count!=entries.Count || page.Children.Count!=entries.Count)
                throw new Exception("标记条数不匹配 "+messages.Count+"/"+entries.Count);
        }
        static void CheckExternalChat(Action<Window,string> capture)
        {
            var record=new Entry{Id=Guid.NewGuid().ToString(),Title="检查表格筛选结果",Originator="Codex Desktop",
                Status="completed",Turn="one",DirectoryPath=@"D:\Projects\demo"};
            var view=new ChatView(record);
            var panel=new Window{Width=824,Height=330,Content=view.Root};
            try
            {
                view.Add("你","1","检查筛选条件切换后，原有勾选状态是否保留。");
                view.Add("Codex","2","已检查切换条件、翻页和返回列表三个场景。原有勾选状态均已保留。");
                capture(panel,"ExternalChat");
                var title=view.Get<TextBlock>("Heading");
                var origin=view.Get<Border>("OriginBadge");
                double originWidth=origin.ActualWidth;
                Action checkOrigin=()=>{
                    Point center=origin.TranslatePoint(new Point(0,origin.ActualHeight/2),title);
                    if(originWidth<=0 || Math.Abs(origin.ActualWidth-originWidth)>1 || title.ActualWidth>title.DesiredSize.Width+1 ||
                        Math.Abs(center.X-title.ActualWidth-6)>1 || Math.Abs(center.Y-title.ActualHeight/2)>1)
                        throw new Exception("会话来源未紧随标题居中，或标识宽度被压缩");
                };
                checkOrigin();
                if(!view.ExternalReadOnly || !view.input.IsReadOnly || view.Get<StackPanel>("ComposerArea").Visibility!=Visibility.Collapsed ||
                    view.Get<TextBlock>("ExternalTitle").Text!="已在 ChatGPT 打开" ||
                    (view.Btn("ExternalOpen").Visibility==Visibility.Visible)!=Conversation.Desktop)
                    throw new Exception("外部桌面会话完成后未保持只读或错误识别来源");
                bool? sent=null;
                view.Send(false,"测试拦截",ok=>sent=ok);
                if(sent!=false || view.Btn("Send").IsEnabled || view.Busy)throw new Exception("外部会话可直接发送");
                Console.WriteLine("通过 外部会话完成后仍显示锁定卡片并拦截直接发送");
                record.Originator="codex_vscode";record.Status="inProgress";
                view.UpdateComposer();
                title.Text="检查表格筛选条件切换、翻页和返回列表后是否保留原有勾选状态";
                panel.Width=408;panel.Height=395;capture(panel,"ExternalCompact");
                checkOrigin();
                if(title.TextWrapping!=TextWrapping.NoWrap || title.TextTrimming!=TextTrimming.CharacterEllipsis ||
                    origin.TranslatePoint(new Point(origin.ActualWidth,0),view.Root).X>view.Root.ActualWidth-16)
                    throw new Exception("窄栏长标题未单行省略或来源标识超出标题栏");
                title.Text=record.Title;
                if(!view.ExternalReadOnly || view.Btn("ExternalOpen").Visibility!=Visibility.Collapsed ||
                    view.Get<TextBlock>("ExternalTitle").Text!="已在另一个应用中打开" ||
                    Grid.GetRow(view.Get<WrapPanel>("ExternalActions"))!=1)
                    throw new Exception("外部编辑器误判为桌面端或窄栏布局异常");
                Console.WriteLine("通过 外部编辑器不显示 ChatGPT 跳转，窄栏操作自动换行");
                var response=new Dictionary<string,object>();
                var child=new Dictionary<string,object>{{"id",record.Id}};
                response["thread"]=child;
                bool rejected=false;
                try{SharedServer.ForkId(record.Id,response);}catch(IOException){rejected=true;}
                child["id"]=Guid.NewGuid().ToString();
                if(!rejected || SharedServer.ForkId(record.Id,response)!=(string)child["id"])throw new Exception("聊天分支编号校验失败");
                record.Owned=true;record.Status="completed";view.UpdateComposer();
                if(view.input.IsReadOnly || view.Get<Border>("ExternalBar").Visibility!=Visibility.Collapsed ||
                    view.Get<StackPanel>("ComposerArea").Visibility!=Visibility.Visible)throw new Exception("本机会话未恢复输入");
                Console.WriteLine("通过 分支必须有独立编号，只有任务中心自己的会话可输入");
                panel.Width=844;view.Draft="检查折叠与展开的序号";
                view.Get<Border>("OriginBadge").Visibility=Visibility.Collapsed;
                view.SetWriter("ChatGPT");
                capture(panel,"WriterBusy");
                sent=null;view.Send(false,"测试拦截",ok=>sent=ok);
                if(sent!=false || !view.ExternalReadOnly || !view.input.IsReadOnly || !record.Owned ||
                    !view.Get<TextBlock>("ExternalNote").Text.Contains("草稿已保留") ||
                    !ThreadWriter.Conflict("thread "+record.Id+" already has an active writer") || ThreadWriter.Conflict("request failed"))
                    throw new Exception("占用状态与来源混淆");
                view.SetWriter(null);
                if(view.input.IsReadOnly || view.Draft!="检查折叠与展开的序号" || view.Busy)
                    throw new Exception("解除占用后草稿丢失或重复发送");
                Console.WriteLine("通过 本机原会话的临时写入占用、拦截发送与恢复草稿");
            }
            finally{panel.Content=null;panel.Close();view.Dispose();}
        }
        internal async System.Threading.Tasks.Task CheckDetails(Window window,Action<Window,string> capture)
        {
            CheckExternalChat(capture);
            var user=messages["1"];
            var tools=(StackPanel)user.UserRow.Children[0];
            if(user.UserRow.Background==null || (tools.Opacity!=0 && !user.UserRow.IsMouseOver))throw new Exception("悬停范围异常");
            if(!user.User.IsReadOnly || tools.Children.OfType<Button>().Count()!=1)throw new Exception("未指定首条消息时不应提供编辑操作");
            var json=new System.Web.Script.Serialization.JavaScriptSerializer();
            Func<object,StepData> parse=obj=>new StepData(json.Deserialize<Dictionary<string,object>>(json.Serialize(obj)));
            var file=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","src","CodexTaskCenter","Chat","Chat.xaml"));
            var data=parse(new{changes=new[]{new{path=file,kind=new{type="update"},diff="@@ -62,3 +62,4 @@\n <DockPanel>\n-  <TextBlock Text=\"旧标题\"/>\n+  <TextBlock Text=\"项目\"/>\n+  <Button Content=\"切换\"/>\n </DockPanel>"}},status="completed"});
            var patch=data.Files.Single();
            if(patch.Added!=2 || patch.Deleted!=1)throw new Exception("差异统计异常");
            Add("步骤","read","读取文件 · 完成",true,null,null,parse(new{commandActions=new[]{new{type="read",path=file}}}));
            Add("步骤","edit","修改文件 · 完成",true,null,null,data);
            Add("步骤","shell","执行命令 · 完成",true,null,null,parse(new{command="pnpm test --filter selection",aggregatedOutput="✓  保留跨页勾选\n✓  数据刷新后恢复选中项\n\n2 tests passed",status="completed",exitCode=0,durationMs=1250}));
            lastGroup.IsExpanded=true;
            var buttons=(DockPanel)messages["edit"].Detail.Children[0];
            ((Button)buttons.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)messages["shell"].Detail.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!messages["shell"].ConsoleBox.Text.Contains("2 tests passed"))throw new Exception("命令展开异常");
            Say("正在重连… Reconnecting... 4/5");
            if(Get<TextBlock>("State").Text!="正在重连… 4/5")throw new Exception("重连提示异常");
            scroll.ScrollToEnd();capture(window,"Details");
            await OpenFile(file,"Chat.xaml");
            if(!SourceText.Text.Contains("UserControl") || !SourceText.ShowLineNumbers || SourceText.LineCount<10 || SourceText.SyntaxHighlighting==null)throw new Exception("文件预览异常");
            scroll.ScrollToEnd();capture(window,"Source");
            Check.CheckDrag(window,Root,"SourceGrip");
            Btn("AddTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(Btn("AddTab").ToolTip!=null || selectedTab.Header.ToolTip!=null ||
                System.Windows.Automation.AutomationProperties.GetName(Btn("AddTab"))!="新标签页")
                throw new Exception("明显的加号无需提示，仍需无障碍名称");
            if(sideTabs.Count!=2 || selectedTab.Kind!=PageType.Start || terminals.Count!=0)throw new Exception("新标签页覆盖了文件或直接启动了终端");
            if(Get<DockPanel>("IssueTools").Visibility!=Visibility.Collapsed || Btn("NewIssueChat").Visibility!=Visibility.Collapsed || Root.FindName("NewPage")!=null)throw new Exception("普通对话误显示工单入口");
            capture(window,"SideLauncher");
            var empty=selectedTab;
            var originalDir=dir;dir=Path.GetDirectoryName(file);
            Get<TextBox>("SideQuery").Text="Chat.xaml";
            for(int count=0;count<50 && Get<StackPanel>("SideResults").Children.Count==0;count++)await System.Threading.Tasks.Task.Delay(25);
            if(!Get<StackPanel>("SideResults").Children.OfType<Button>().Any(b=>(string)b.ToolTip==file))throw new Exception("新标签页找不到本地文件");
            Console.WriteLine("通过 新标签页在本地项目内搜索文件");
            dir=originalDir;Get<TextBox>("SideQuery").Clear();
            Btn("SourceExpand").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            capture(window,"SideExpanded");
            Btn("SourceClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(fileOpen || sideTabs.Count!=2)throw new Exception("收起应保留页签");
            Btn("PaneToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(selectedTab!=empty || !fileOpen)throw new Exception("未恢复上次选择的页签");
            Uri url;
            if(WebAddress("file:///C:/private.txt",out url) || WebAddress("javascript:alert(1)",out url) || !WebAddress("localhost:8080",out url))throw new Exception("页面地址协议异常");
            Btn("NewSideChat").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(selectedTab.Chat==null || selectedTab.Chat==this || selectedTab.Chat.ticket!=null)throw new Exception("侧边聊天串入工单");
            CloseTab(selectedTab);
            if(sideTabs.Count!=1 || selectedTab.Kind!=PageType.File)throw new Exception("关闭标签未恢复文件");
            CloseTab(selectedTab);
            if(fileOpen || sideTabs.Count!=0)throw new Exception("关闭最后的标签应还原对话");
            Console.WriteLine("通过 右侧标签切换、新建、收起保留、展开及侧边聊天隔离");
            Say("");

            var popup=new System.Windows.Controls.Primitives.Popup();
            var overlay=new Border();
            var choices=new List<Dictionary<string,object>>{json.Deserialize<Dictionary<string,object>>(json.Serialize(new{model="gpt-6.3-astra",isDefault=true,defaultReasoningEffort="medium",serviceTiers=new[]{new{id="priority",name="Fast",description="1.5x speed, increased usage"}},supportedReasoningEfforts=new[]{"low","medium","high","xhigh","max","ultra"}.Select(v=>new{reasoningEffort=v})}))};
            int calls=0;
            var cache=new ModelCatalog(()=>{System.Threading.Interlocked.Increment(ref calls);return choices;});
            var first=cache.Read();var second=cache.Read();
            if(await first!=choices || await second!=choices || await cache.Read()!=choices || calls!=1)throw new Exception("重复读取模型");
            Console.WriteLine("通过 同时打开和再次打开共用一次模型查询");
            int catalogTries=0;
            var failedCatalog=new ModelCatalog(()=>{if(++catalogTries==1)throw new IOException("服务未运行");return choices;});
            if(await failedCatalog.Read()!=null || failedCatalog.Error!="服务未运行" || await failedCatalog.Read(true)!=choices || catalogTries!=2)
                throw new Exception("模型加载失败后无法立即重试");
            Console.WriteLine("通过 模型查询失败保留原因，手动重试可立即恢复");
            var oldModel=model;var oldEffort=effort;var oldSpeed=serviceTier;
            model="gpt-6.3-astra";effort="xhigh";serviceTier="default";
            var pick=(StackPanel)Strength(choices,overlay,popup);
            if(pick.Children.Count!=2 || Levels(choices[0]).Length!=6)throw new Exception("推理强度不匹配");
            var actions=((DockPanel)pick.Children[0]).Children.OfType<Button>().ToArray();
            if(Btn("Model").ToolTip!=null || actions.Count(a=>a.ToolTip!=null)!=1 || actions[1].Name!="Speed" ||
                ((TextBlock)((StackPanel)((ToolTip)actions[1].ToolTip).Content).Children[0]).Text!="1.5 倍速度")
                throw new Exception("只有闪电应提示实际速度和用量");
            Console.WriteLine("通过 仅闪电按钮提示当前模型的速度和用量");
            Action<StackPanel> lightning=p=>((Button)((DockPanel)p.Children[0]).Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            lightning(pick);
            var request=Conversation.TurnRequest("test",new object[0],model,effort,serviceTier);
            if((string)request["effort"]!="xhigh" || (string)request["serviceTier"]!="priority" || model!="gpt-6.3-astra" ||
               Get<FrameworkElement>("SpeedMark").Visibility!=Visibility.Visible)throw new Exception("极速误改推理强度或未发出速度参数");
            overlay.Resources.MergedDictionaries.Add(Root.Resources);
            overlay.Width=256;overlay.Padding=new Thickness(10,7,10,9);overlay.Background=Brushes.White;
            Action<string> savePicker=name=>{
                overlay.Measure(new Size(256,340));overlay.Arrange(new Rect(overlay.DesiredSize));overlay.UpdateLayout();
                var bmp=new RenderTargetBitmap(512,(int)Math.Ceiling(overlay.ActualHeight*2),192,192,PixelFormats.Pbgra32);
                bmp.Render(overlay);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
                var folder=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots"));
                using(var output=File.Create(Path.Combine(folder.FullName,name+".png")))png.Save(output);
            };
            savePicker("Speed");
            var preview=Check.Visuals<Grid>(overlay).Single(g=>g.Name=="SpeedTrail");
            if(preview.Children.Count!=3 || preview.ActualWidth<80 || preview.Clip==null || preview.IsHitTestVisible)
                throw new Exception("极速星屑缺失、遮挡拖动或超出蓝条");
            var trail=SpeedTrail();
            trail.Width=preview.ActualWidth;trail.Height=24;
            var offscreen=new Window{WindowStyle=WindowStyle.None,Width=256,Height=100,ShowActivated=false,ShowInTaskbar=false,
                Content=trail,Left=-18000,Top=-18000};
            try
            {
                offscreen.Show();
                await System.Threading.Tasks.Task.Delay(120);
                var offsets=trail.Children.OfType<Border>().Select(b=>b.RenderTransform.Value.OffsetX).ToArray();
                if(SystemParameters.ClientAreaAnimation && (offsets.Any(x=>x>=0) || offsets.Distinct().Count()!=3))
                    throw new Exception("星屑没有分层向左移动");
                Console.WriteLine("通过 极速星屑分层运动 "+String.Join(" / ",offsets.Select(x=>x.ToString("F1"))));
            }
            finally{offscreen.Content=null;offscreen.Close();}
            if(trail.Children.OfType<Border>().Any(b=>b.RenderTransform.HasAnimatedProperties))throw new Exception("隐藏后动画未释放");
            lightning((StackPanel)overlay.Child);
            savePicker("Standard");
            if(serviceTier!="default" || effort!="xhigh" || Conversation.TurnRequest("test",new object[0],null,null,null).ContainsKey("serviceTier"))
                throw new Exception("关闭极速或默认继承错误");
            choices[0]["supportedReasoningEfforts"]=json.DeserializeObject(json.Serialize(new[]{"low","medium","high","xhigh","max","ultra","persistent"}.Select(x=>new{reasoningEffort=x})));
            foreach(string level in new[]{"max","ultra"})
            {
                SelectLevel(choices[0],level);
                overlay.Child=Strength(choices,overlay,popup);
                savePicker(EffortName(level));
                if(Levels(choices[0]).Length!=6 || Levels(choices[0]).Last()!="ultra" ||
                    Get<TextBlock>("EffortText").Text!=(level=="max"?"Max":"Ultra") ||
                    (level=="ultra")!=(Get<TextBlock>("EffortText").Foreground==UltraInk) ||
                    (level=="ultra")!=Check.Visuals<Grid>(overlay).Any(g=>g.Name=="SpeedTrail") || serviceTier!="default")
                    throw new Exception("高档位滑杆或极速状态异常");
            }
            SelectLevel(choices[0],"xhigh");
            Console.WriteLine("通过 Max 与 Ultra 显示、用量提示、六档滑杆与独立速度");
            Console.WriteLine("通过 速度开关独立于模型和极高推理，恢复标准档与未选择的继承行为");
            choices[0]["serviceTiers"]=json.DeserializeObject("[{\"id\":\"priority\"},{\"id\":\"ultrafast\"}]");
            lightning((StackPanel)Strength(choices,overlay,popup));
            var speeds=(StackPanel)overlay.Child;
            if(speeds.Children.Count!=4 || serviceTier!="default")throw new Exception("多档速度未先展示选项");
            ((Button)speeds.Children[3]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(serviceTier!="ultrafast" || effort!="xhigh")throw new Exception("多档速度未选中");
            choices[0].Remove("serviceTiers");
            if(Speeds(choices[0]).Length!=0)throw new Exception("未支持极速却提供了选项");
            Console.WriteLine("通过 多档速度先选择，未提供加速能力时隐藏");
            model=oldModel;effort=oldEffort;serviceTier=oldSpeed;UpdateComposer();
            ((Button)((DockPanel)pick.Children[0]).Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!(overlay.Child is ScrollViewer))throw new Exception("强度标题未展开模型列表");
            foreach(var name in new[]{"6.2-astra","6.2-sol","6.1-terra","6.1-sol","6-astra","6-sol","6-luna","5.5","5.4"})
                choices.Add(new Dictionary<string,object>{{"model","gpt-"+name}});
            overlay.Child=ModelList(choices,choices[0],overlay,popup);
            savePicker("ModelMenu");
            var rail=Check.Visuals<ScrollBar>(overlay).First(b=>b.Orientation==Orientation.Vertical);
            if(Math.Abs(rail.ActualWidth-12)>.6 || !Check.Visuals<Border>(rail).Any(b=>b.Name=="Rail" && Math.Abs(b.ActualWidth-5)<.6))
                throw new Exception("模型菜单滚动条宽度异常 "+rail.ActualWidth+" / "+String.Join(",",Check.Visuals<Border>(rail).Select(b=>b.Name+"="+b.ActualWidth)));
            Console.WriteLine("通过 模型列表五像素滑块与十二像素拖动区域");
            string md="## 处理结果\n\n**重点** 与 *说明*、~~旧值~~、`a_b`，[详情](https://example.org)\n\n";
            Add("增量","md",md.Substring(0,12));
            Add("增量","md",md.Substring(12));
            var markdown=messages["md"];
            for(int tries=0;tries<60 && markdown.Pending.IsEnabled;tries++)await System.Threading.Tasks.Task.Delay(40);
            var paragraph=markdown.Text.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().Last();
            if(!paragraph.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any() || markdown.Raw!=md)
                throw new Exception("Markdown 流式链接解析失败");
            md+="> 说明\n\n1. 第一项\n2. 第二项\n\n|项目|状态|\n|---|---|\n|界面|通过|\n\n```txt\n  **示例** ![图](a.png)\n```";
            Add("Codex","md",md);
            var doc=markdown.Text.Document;
            if(!doc.Blocks.OfType<System.Windows.Documents.Table>().Any() || !doc.Blocks.OfType<System.Windows.Documents.Section>().Any() ||
                !doc.Blocks.OfType<System.Windows.Documents.List>().Any() || markdown.Images.Children.Count!=0 ||
                !new System.Windows.Documents.TextRange(doc.ContentStart,doc.ContentEnd).Text.Contains("  **示例** ![图](a.png)") || markdown.Raw!=md)
                throw new Exception("Markdown 表格、引用、列表或代码内容异常");
            capture(window,"Markdown");
            Console.WriteLine("通过 Markdown 流式与完整回复、代码块保真、保留复制原文");
            Console.WriteLine("通过 推理档位及点击标题展开模型列表");
            Console.WriteLine("通过 悬停操作条、已发消息只读、重连、差异统计、命令展开、右侧源码及行号");
        }
        static List<Dictionary<string,object>> ComposerModels()
        {
            return new List<Dictionary<string,object>>{
                new Dictionary<string,object>{{"model","test"},{"isDefault",true}},
                new Dictionary<string,object>{{"model","gpt-6.3-astra"},{"defaultReasoningEffort","medium"},
                    {"serviceTiers",new[]{new Dictionary<string,object>{{"id","priority"}}}},
                    {"supportedReasoningEfforts",new[]{"medium","high"}.Select(level=>new Dictionary<string,object>{{"reasoningEffort",level}}).ToArray()}}
            };
        }
        internal async System.Threading.Tasks.Task CheckComposer(Window window,Action<Window,string> capture)
        {
            var empty=new Ticket{Key="APP-100",Summary="仅有标题",Description=JiraRich.Plain("<p>&nbsp;<br/></p>"),Comments=" \r\n\u200B"};
            SetTicket(empty);
            string raw;
            Input(out raw);
            if(ticketText!=null || IncludeTicket || attachments.Count!=0 || raw.Contains("APP-100.txt") || Btn("TicketContext").Visibility==Visibility.Visible)
                throw new Exception("无描述与注释的工单创建了空 TXT");
            var commentOnly=new Ticket{Key=empty.Key,Comments="只补了一条注释"};
            RefreshTicket(commentOnly,null);
            if(ticketText==null || ticketText.Value!="注释\n只补了一条注释")throw new Exception("补充注释后没有附上");
            RefreshTicket(empty,null);
            if(ticketText!=null || attachments.Count!=0)throw new Exception("清空注释后仍有空 TXT");
            empty.Files.Add(new JiraFile{Name="test.mp4",Size=100,Content="/attachment/test.mp4"});
            SetTicket(empty,new JiraClient("http://127.0.0.1:2","demo","demo"));
            if(ticketText!=null || !IncludeTicket || attachments.Count!=1 || attachments[0].Name!="test.mp4")
                throw new Exception("只有附件的工单数据不正确");
            AnswerRemoval(true);
            Btn("TicketContext").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(attachments.Count!=0 || IncludeTicket)throw new Exception("取消附上未移除工单附件");
            Btn("TicketContext").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(attachments.Count!=1 || ticketText!=null || !IncludeTicket)throw new Exception("重新附上产生空白文本或重复附件");
            Console.WriteLine("通过 空工单、仅注释、清空注释、仅附件、取消和重新附上均无空白 TXT");
            var gate=new System.Threading.Tasks.TaskCompletionSource<Workspace>();
            PrepareWorkspace=(v,w)=>gate.Task;
            SetTicket(new Ticket{Key="APP-101",Summary="修复表格选中项",Description="请保留勾选状态",Attachments="",Comments="需要回归测试",Resolution=""});
            Draft="今天周几";
            if(ticketText==null || HasManualFiles)throw new Exception("自动附上工单不应产生额外草稿");
            CheckTextEditor(window,ticketText,"需要回归测试\r\n用户修改版",true);
            string snapshot;Input(out snapshot);
            catalog=new ModelCatalog(ComposerModels);
            await catalog.Read();
            model="test";effort="low";serviceTier="default";
            Send();
            var block=messages.Values.Single();
            if(Draft!="" || block.UserText!="今天周几" || Get<TextBlock>("Welcome").Visibility==Visibility.Visible || !Btn("Permissions").IsEnabled || !Btn("Model").IsEnabled)
                throw new Exception("首次发送没有立即上屏");
            Say("正在重连… 1/5");
            block.PromptDetails.IsExpanded=true;
            if(block.Raw!=snapshot || block.PromptDetails.Content==null || !snapshot.Contains("需要回归测试"))throw new Exception("附加提示词丢失");
            var timeBar=(StackPanel)block.UserRow.Children[0];
            if(!timeBar.Children.OfType<TextBlock>().Any(x=>x.Text.Contains(":")))throw new Exception("时间未在操作栏显示");
            // 等发送流程进入模拟工作区等待点，再打开权限菜单。离屏窗口不激活，下一轮输入分发可能自动收起原生菜单。
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Btn("Permissions").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu=Btn("Permissions").ContextMenu;
            if(menu==null || !((TextBlock)((MenuItem)menu.Items[0]).Header).Text.Contains("下一轮生效"))throw new Exception("连接时权限按钮未打开下一轮菜单");
            menu.UpdateLayout();
            if(menu.Style==null || menu.ActualWidth<190 || !menu.IsOpen)throw new Exception("权限弹层不可用 "+menu.ActualWidth+"/"+menu.IsOpen+"/"+(menu.Style!=null));
            var separator=(Separator)menu.Items[4];
            var rule=separator.Template.FindName("Rule",separator) as Border;
            if(rule==null || rule.Margin.Left!=rule.Margin.Right || rule.ActualWidth<120)throw new Exception("权限菜单分隔线未居中");
            menu.IsOpen=false;
            ((MenuItem)menu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if(SelectedMode!=1 || permission!=0 || Get<TextBlock>("PermissionText").Text!="帮我批准")throw new Exception("修改权限影响当前任务");
            bool asked=false;
            var cancelFullAccess=window.Dispatcher.BeginInvoke(new Action(()=>{
                asked=InlinePrompt.Active && ((TextBlock)window.FindName("QuestionTitle")).Text.Contains("完全访问权限");
                ((Button)window.FindName("Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            ((MenuItem)menu.Items[3]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await cancelFullAccess.Task;
            if(!asked || SelectedMode!=1 || permission!=0)throw new Exception("预选完全访问未确认或取消后仍更改权限");
            Btn("Model").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(modelPanel==null || !modelPanel.IsOpen || modelNotice.Visibility!=Visibility.Visible)throw new Exception("连接时未打开下一轮模型菜单");
            try
            {
                var surface=(Grid)modelPanel.Child;
                surface.UpdateLayout();
                Check.Visuals<Button>(surface).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="选择模型").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                surface.UpdateLayout();
                Check.Visuals<Button>(surface).Single(b=>Check.Visuals<TextBlock>(b).Any(t=>t.Text=="GPT-6.3 Astra")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                surface.UpdateLayout();
                Check.Visuals<Button>(surface).Single(b=>b.Name=="Speed").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(ChosenModel!="gpt-6.3-astra" || ChosenEffort!="medium" || ChosenTier!="priority" || model!="test" || effort!="low" || serviceTier!="default")
                    throw new Exception("连接时模型和速度未预选或影响本轮");
            }
            finally{modelPanel.IsOpen=false;}
            capture(window,"Prompt");
            gate.TrySetException(new IOException("模拟取消发送"));
            for(int i=0;i<100 && sending;i++)await System.Threading.Tasks.Task.Delay(40);
            if(sending || Draft!="今天周几" || messages.Count!=0)throw new Exception("未恢复发送失败的草稿");
            string retry;Input(out retry);
            if(retry!=snapshot || !retry.Contains("用户修改版") || retry.Contains("请保留勾选状态") ||
                (string)block.PromptDetails.Header!="已附上 APP-101.txt")throw new Exception("重试丢失 TXT 编辑内容");
            SetTicket(new Ticket{Key="APP-102",Summary="另一条工单",Description="另一段资料"});
            Input(out retry);
            if(retry.Contains("用户修改版") || !retry.Contains("另一段资料") || attachments.Count!=1)throw new Exception("跨工单复用了旧数据");
            Console.WriteLine("通过 发送失败保留 TXT、提示词折叠和切换工单隔离");
            ApplyTurnSettings();
            if(permission!=1 || model!="gpt-6.3-astra" || effort!="medium" || serviceTier!="priority")throw new Exception("下轮未采用所选权限和模型");
            Console.WriteLine("通过 消息立即上屏、重连、时间、完整提示词、权限切换与失败草稿");
            await CheckStopWorkspace();
        }
        bool simulateResume;
        internal async Task CheckAccountContinuation()
        {
            const string failureFlag="TASKCENTER_TEST_REJECT_THREAD";
            var before=GptAccount;
            var savedError=ErrorHandler;
            var previous=Environment.GetEnvironmentVariable(failureFlag);
            var linked=IssueWorkspace;
            var id=ThreadId;
            var path=Folder;
            string error="";
            using(var controller=new GptController(true,()=>false))
            {
                GptAccount=controller;
                var first=new GptSnapshot{Current=new GptIdentity{Id="first",Name="甲",ChatGpt=true}};
                var second=new GptSnapshot{Current=new GptIdentity{Id="second",Name="乙",ChatGpt=true}};
                controller.SetPreview(first);
                try
                {
                    ResetConnection();
                    conversation=new Conversation(Root.Dispatcher,dir,false,id,(a,b,c)=>{},(a,b)=>{},(a,b)=>null){Simulate=true};
                    Draft="待发送的原会话草稿";
                    await controller.PreviewSync(null,()=>Task.FromResult(second),(a,b)=>{throw new Exception("不应重复切换账号");});
                    if(conversation!=null || ThreadId!=id || Draft!="待发送的原会话草稿" || controller.Current!=second.Current)
                        throw new Exception("外部换号时未正确断开空闲连接或丢失原会话草稿");
                    await CheckResumeSend();
                    if(accountVersion!=controller.Version || linked!=IssueWorkspace || Folder!=path || ThreadId!=id)
                        throw new Exception("换号后替换了原会话或工作区");
                    Console.WriteLine("通过 换号后关闭旧连接，保留草稿并在原工作树按原会话编号恢复及发送");
                    ErrorHandler=(title,ex)=>error=ex.Message;
                    await controller.PreviewSync(null,()=>Task.FromResult(first),(a,b)=>{throw new Exception("不应重复切换账号");});
                    Environment.SetEnvironmentVariable(failureFlag,id);
                    await CheckResumeSend(true);
                    if(!error.Contains("模拟账号无权恢复原会话") || linked!=IssueWorkspace || Folder!=path || ThreadId!=id)
                        throw new Exception("拒绝恢复时未明确停在原会话 "+error);
                    Console.WriteLine("通过 换号后拒绝恢复时未新建会话，保留原会话编号、工作区和未发送草稿");
                }
                finally
                {
                    Environment.SetEnvironmentVariable(failureFlag,previous);
                    ErrorHandler=savedError;GptAccount=before;
                }
            }
        }
        internal async Task CheckResumeSend(bool expectFailure=false)
        {
            const string prompt="继续核对刚才的修改";
            var id=ThreadId;
            simulateResume=true;
            try
            {
                // 旧进程原本指向已删除的目录。恢复时必须断开并用原会话编号在新目录重连。
                ResetConnection();
                var old=conversation=new Conversation(Root.Dispatcher,dir,false,id,(a,b,c)=>{},(a,b)=>{},(a,b)=>null){Simulate=true};
                Draft=prompt;
                Send();
                for(int i=0;i<900 && (sending || Busy);i++)await Task.Delay(40);
                if(sending || Busy || ThreadId!=id)throw new Exception("续聊超时或替换了原会话");
                if(expectFailure)
                {
                    if(Draft!=prompt || conversation!=null)throw new Exception("恢复失败后未保留草稿或错误发出了消息");
                    return;
                }
                if(Draft!="" || conversation==null || conversation==old || conversation.CompletedTurn!="resume-ok" ||
                    IssueWorkspace==null || IssueWorkspace.ThreadId!=id || Folder!=IssueWorkspace.Folder)
                    throw new Exception("已清理工单未能用原会话成功续聊 "+LastCompleted+" "+Draft);
            }
            finally{simulateResume=false;ResetConnection();}
        }

        internal static async System.Threading.Tasks.Task CheckBaseBranchSend(Workspace work,string branch)
        {
            // 通过真实的发送入口和测试程序的模拟服务核对回执，不连接用户的 Codex。
            using(var view=new ChatView(folder:work.Folder))
            {
                view.UseWorkspace(work);
                var agent=view.conversation=new Conversation(view.Root.Dispatcher,view.dir,false,null,(kind,id,text)=>{},
                    (busy,text)=>view.UpdateComposer(),(method,data)=>null){Simulate=true};
                view.model="local-branch-test";
                view.Draft="验证已切换基准分支的工作区";
                view.Send();
                for(int i=0;i<500 && (view.sending || agent.Busy);i++)await System.Threading.Tasks.Task.Delay(30);
                if(view.sending || view.CheckedOutBranch!=branch || agent.CompletedTurn!="turn" || view.Draft!="" || view.Folder!=work.Folder)
                    throw new Exception("基准分支工作树未在原目录完成会话发送");
                Console.WriteLine("通过 基准分支保留本地提交时在原工作树发送消息并收到模拟回执");
            }
        }
        internal static void CheckAccountRefreshIsolation()
        {
            // 只构造模拟连接，不启动服务。普通刷新失败保留原连接，切换后的刷新失败必须丢弃空闲连接。
            using(var account=new GptController(true,()=>false))
            using(var idle=new ChatView())
            using(var sendingView=new ChatView())
            {
                Func<ChatView,Conversation> make=view=>new Conversation(view.Root.Dispatcher,view.dir,false,null,
                    (kind,id,text)=>{},(busy,message)=>{},(method,data)=>null){Simulate=true};
                var previous=idle.conversation=make(idle);
                var current=sendingView.conversation=make(sendingView);
                idle.Draft="保留原会话草稿";
                sendingView.sending=true;
                account.PreviewFailedRefresh(false).GetAwaiter().GetResult();
                if(idle.conversation!=previous || sendingView.conversation!=current)
                    throw new Exception("普通账号刷新失败不应断开会话");
                account.PreviewFailedRefresh(true).GetAwaiter().GetResult();
                if(idle.conversation!=null || idle.Draft!="保留原会话草稿" || sendingView.conversation!=current ||
                    account.Busy || account.Loaded || ChangingGpt || String.IsNullOrEmpty(account.Message))
                    throw new Exception("切换后读取失败时复用了旧账号连接、丢失草稿或中断了正在发送的会话");
                sendingView.sending=false;
                Console.WriteLine("通过 账号切换后读取失败时释放旧空闲连接，保留草稿和发送中的会话");
                using(var gate=new GptController(true,()=>sendingView.Maintaining))
                {
                    bool stopped=false;
                    sendingView.reviewingDelivery=true;sendingView.maintenance=current;
                    sendingView.Draft="原对话尚未发送";
                    sendingView.stopReview=()=>{stopped=true;sendingView.reviewingDelivery=false;sendingView.maintenance=null;};
                    gate.PreviewChoice=text=>false;
                    if(gate.CheckSwitchChoice().GetAwaiter().GetResult() || stopped || !sendingView.Maintaining || ChangingGpt)
                        throw new Exception("取消切换中断了正在进行的审查");
                    gate.PreviewChoice=text=>text.Contains("AI 审查");
                    if(!gate.CheckSwitchChoice().GetAwaiter().GetResult() || !stopped || sendingView.Maintaining ||
                        sendingView.Draft!="原对话尚未发送" || ChangingGpt)throw new Exception("切换未等待审查停止或草稿丢失");
                    Console.WriteLine("通过 取消切换保持审查，确认后停止审查并保留草稿");
                }
            }
        }
        internal ChatView OpenRecoverySideChat()
        {
            Btn("NewSideChat").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var side=selectedTab.Chat;
            if(side==null || side.RecoveryChanged==null || side.saveSessionPause==null)
                throw new Exception("侧边聊天没有接入退出恢复或暂停保存");
            return side;
        }
        internal string PrepareSidePause(string text)
        {
            thread=Guid.NewGuid().ToString("N");
            var pause=CapturePause("side-turn",null);
            if(pause==null)throw new Exception("无法记录侧边聊天的暂停状态");
            pause.Confirmed=true;
            WritePause(pause);
            Draft=text;
            return thread;
        }
        internal static void CheckNewPermissions()
        {
            var rows=ComposerModels();
            using(var active=new ChatView(folder:Directory.GetCurrentDirectory()))
            {
                // 沿用测试进程的模拟会话，只有首轮收到原模型 test 后才会等待追加消息。
                var agent=active.conversation=new Conversation(active.Root.Dispatcher,active.dir,false,null,(kind,id,text)=>{},
                    (busy,text)=>active.UpdateComposer(),(method,data)=>null){Simulate=true,NewThreadTitle="Jira APP-101 工单 标题"};
                Action<Func<bool>> wait=done=>{
                    var loop=new DispatcherFrame();
                    var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(20)};
                    int ticks=0;
                    poll.Tick+=(s,e)=>{if(done() || ++ticks>=500)loop.Continue=false;};
                    poll.Start();
                    try{Dispatcher.PushFrame(loop);}finally{poll.Stop();}
                    if(!done())throw new Exception("模拟会话未按预期收到回执");
                };
                active.model="test";active.effort="low";active.serviceTier="default";
                active.Draft="首条";active.Send();
                active.SelectLevel(rows[1],"medium");
                wait(()=>!active.sending);
                if(!agent.CanSteer || agent.Model!="test" || active.ChosenModel!="gpt-6.3-astra" || !active.Btn("Permissions").IsEnabled || !active.Btn("Model").IsEnabled)
                    throw new Exception("首次连接期间的模型选择影响本轮，或执行后按钮被禁用");
                ((MenuItem)active.PermissionMenu().Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                ((MenuItem)active.PermissionMenu().Items[5]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                active.SelectLevel(rows[1],"high");
                active.PickSpeed(rows,new Border(),new Popup(),"priority");
                if(active.permission!=0 || active.writable || agent.PermissionMode!=0 || !agent.CanSteer || active.model!="test" ||
                    active.effort!="low" || active.serviceTier!="default" || active.Get<TextBlock>("EffortText").Text!="高")
                    throw new Exception("预选设置中断或改写了当前轮次");
                active.Draft="追加";active.Send();
                wait(()=>!active.sending && !agent.Busy);
                if(agent.CompletedTurn!="steer-test" || active.permission!=0 || active.model!="test" || active.Draft!="")
                    throw new Exception("追加消息没有沿用当前轮次");
                active.ApplyTurnSettings();
                if(active.permission!=1 || !active.writable || active.model!="gpt-6.3-astra" || active.effort!="high" || active.serviceTier!="priority")
                    throw new Exception("下一轮没有应用预选结果");
                Console.WriteLine("通过 模拟连接、执行中调整权限与模型、原轮次追加及下轮应用");
            }
            var entry=new Entry{Owned=true,Status="inProgress",Turn="queued",DirectoryPath=Directory.GetCurrentDirectory()};
            using(var queued=new ChatView(entry))
            {
                queued.settings=new TurnSettings{Model="test",Effort="low",Reviewer="user",ServiceTier="default"};
                queued.sharedTurn=entry.Turn;queued.Draft="排队";queued.Send();
                if(queued.queuedTurn!=entry.Turn || !queued.input.IsReadOnly || !queued.Btn("Permissions").IsEnabled || !queued.Btn("Model").IsEnabled)
                    throw new Exception("排队时未独立开放设置");
                var menu=queued.PermissionMenu();
                ((MenuItem)menu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                queued.SelectLevel(rows[1],"high");
                queued.PickSpeed(rows,new Border(),new Popup(),"priority");
                if(queued.Get<TextBlock>("PermissionText").Text!="帮我批准" || queued.Btn("Permissions").Foreground==Brushes.Gray ||
                    queued.Get<TextBlock>("ModelText").Text!="GPT-6.3 Astra" || queued.Get<TextBlock>("EffortText").Text!="高" ||
                    queued.Get<FrameworkElement>("SpeedMark").Visibility!=Visibility.Visible || queued.settings.Model!="test" || queued.permission!=0)
                    throw new Exception("原轮次配置覆盖了排队时的预选结果");
                var list=(StackPanel)((ScrollViewer)queued.ModelList(rows,rows[1],new Border(),new Popup())).Content;
                var reset=(Button)list.Children[1];
                reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(queued.ChosenModel!=null || queued.ChosenTier!=null || queued.Get<TextBlock>("ModelText").Text!="test")
                    throw new Exception("排队期间未恢复默认模型");
                queued.SelectLevel(rows[1],"medium");
                var editQueue=queued.Btn("CancelQueue");
                if(editQueue.Width!=26 || editQueue.Height!=26 || editQueue.Style!=queued.Root.FindResource("circle"))throw new Exception("排队编辑按钮应和复制按钮同尺寸同样式");
                editQueue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(queued.Draft!="排队" || queued.ChosenModel!="gpt-6.3-astra")throw new Exception("撤回排队丢失草稿或设置");
                foreach(bool archive in new[]{false,true})
                {
                    entry.Owned=archive;queued.Archived=archive;queued.UpdateComposer();
                    ((MenuItem)menu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    queued.SelectLevel(rows[0],"low");
                    queued.PickSpeed(rows,new Border(),new Popup(),"priority");
                    if(queued.Btn("Permissions").IsEnabled || queued.Btn("Model").IsEnabled || queued.SelectedMode!=1 ||
                        queued.ChosenModel!="gpt-6.3-astra" || queued.ChosenEffort!="medium" || queued.ChosenTier!="default")
                        throw new Exception("只读或归档后仍可通过旧菜单修改设置");
                }
                Console.WriteLine("通过 排队时权限、模型、强度、速度预选与重置，撤回草稿及只读、归档保护");
            }
            var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
            var defaults=new Preferences();
            try
            {
                using(var oldChat=new ChatView(defaults:defaults,saveDefaults:()=>defaults.Save(path)))
                {
                    ((MenuItem)oldChat.PermissionMenu().Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    ((MenuItem)oldChat.PermissionMenu().Items[5]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    using(var issue=new ChatView(defaults:defaults,saveDefaults:()=>defaults.Save(path)))
                    using(var reloaded=new ChatView(defaults:Preferences.Load(path)))
                    {
                        issue.SetTicket(new Ticket{Key="APP-110",Summary="权限验证"});
                        if(issue.SelectedMode!=1 || reloaded.SelectedMode!=1 || !issue.writable || !reloaded.writable)throw new Exception("新对话未记住权限");
                        ((MenuItem)issue.PermissionMenu().Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        ((MenuItem)issue.PermissionMenu().Items[5]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        using(var newer=new ChatView(defaults:Preferences.Load(path)))
                            if(newer.SelectedMode!=0 || newer.writable || oldChat.SelectedMode!=1 || !oldChat.writable || reloaded.SelectedMode!=1)
                                throw new Exception("切换权限影响了其他已打开的对话");
                        Console.WriteLine("通过 普通和 Jira 新对话双向继承手动权限，已打开对话隔离并跨启动保存");
                    }
                }
            }
            finally{if(File.Exists(path))File.Delete(path);}
        }
        internal async System.Threading.Tasks.Task CheckStopWorkspace()
        {
            if(ticket==null)SetTicket(new Ticket{Key="APP-100",Summary="模拟任务",Description="验证停止操作"});
            string error=null;
            ErrorHandler=(title,ex)=>error=ex.Message;
            writeChosen=true;writable=false;permission=0;
            var w=new Workspace{Repository=Directory.GetCurrentDirectory()};
            PrepareWorkspace=async(v,item)=>{await RunTreeOperation("创建独立工作区",async stop=>{
                await System.Threading.Tasks.Task.Delay(70,stop);
                if(model=="fail-test")throw new IOException("模拟故障");
                Say("正在核对远端");await System.Threading.Tasks.Task.Delay(10000,stop);
            });throw new Exception("停止后仍在发送");};
            var note=Get<TextBlock>("State");
            foreach(bool early in new[]{false,true})
            {
                model="stop-test";
                Draft="停止后保留草稿";
                Send();
                for(int i=0;i<200 && (!Maintaining || !early && !note.Text.Contains("正在核对远端"));i++)await System.Threading.Tasks.Task.Delay(20);
                if(!Maintaining || Btn("Stop").Visibility!=Visibility.Visible)throw new Exception("无工作区停止入口 "+error);
                Btn("Stop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for(int i=0;i<220 && sending;i++)await System.Threading.Tasks.Task.Delay(20);
                if(error!=null || Maintaining || sending || note.Visibility!=Visibility.Collapsed || note.Text!="" || Draft!="停止后保留草稿" ||
                    attachments.Count!=1 || !Btn("Send").IsEnabled || !lastGroup.Header.ToString().Contains("已停止") ||
                    lastGroup.Header.ToString().Contains("失败") || messages.Values.Any(x=>x.Step!=null && x.Raw.EndsWith("执行中")))
                    throw new Exception("停止后进度、步骤或草稿异常 "+error+" "+note.Text+" "+lastGroup.Header);
                Console.WriteLine("通过 "+(early?"启动中":"思考中")+"停止工作区操作，回收进度并保留草稿和附件");
            }
            model="fail-test";
            Send();
            for(int i=0;i<220 && sending;i++)await System.Threading.Tasks.Task.Delay(20);
            if(error==null || !error.Contains("模拟故障") || note.Visibility!=Visibility.Collapsed || !lastGroup.Header.ToString().Contains("失败"))
                throw new Exception("工作区失败状态异常 "+error);
            Console.WriteLine("通过 工作区失败清空思考提示并保留实际错误原因");
        }
        internal static void CheckEditorChooser(Panel panel,string folder)
        {
            var area=SystemParameters.WorkArea;
            var button=new Button{Height=34,Width=134,Content="在编辑器中打开",VerticalAlignment=VerticalAlignment.Top,
                HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,20,0,0)};
            var host=new Window{WindowStyle=WindowStyle.None,UseLayoutRounding=true,SnapsToDevicePixels=true,
                ShowActivated=false,ShowInTaskbar=false,Opacity=0,
                Left=area.Left+24,Top=area.Top+32,Width=390,Height=300,Content=button};
            host.Resources["FlyoutShadow"]=panel.Window.FindResource("FlyoutShadow");
            host.Resources["Flyout"]=panel.Window.FindResource("Flyout");
            try
            {
                host.Show();
                foreach(bool right in new[]{false,true})
                {
                    button.Width=right?24:134;
                    host.UpdateLayout();
                    var menu=new ContextMenu{MinWidth=180,FontSize=12,Opacity=0,PlacementTarget=button};
                    DropMenu.AlignFlyout(menu,button,right);
                    bool current=true,blocked=false;
                    string selected=null;
                    EditorItems(menu,button,folder,()=>current,ex=>blocked=true,(parent,path)=>{
                        if(parent!=host)throw new Exception("未绑定原窗口");
                        selected=path;
                    });
                    DropMenu.Toggle(menu);
                    try
                    {
                        host.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                        menu.UpdateLayout();
                        var surface=Check.Visuals<Border>(menu).First(b=>b.Effect is System.Windows.Media.Effects.DropShadowEffect);
                        double expected=button.PointToScreen(new Point(right?button.ActualWidth+1:0,0)).X;
                        double actual=surface.PointToScreen(new Point(right?surface.ActualWidth:0,0)).X;
                        if(Math.Abs(expected-actual)>1.1)throw new Exception("工作区菜单可见边缘错位 "+expected+" / "+actual);
                        Console.WriteLine("通过 "+(right?"工具栏菜单右边缘":"工单菜单左边缘")+"与按钮偏差 "+Math.Abs(expected-actual).ToString("0.##")+" 像素，位置 "+actual+" / "+expected);
                        var other=menu.Items.OfType<MenuItem>().Last();
                        if(!Equals(other.Header,"选择其他应用…"))throw new Exception("缺少系统应用选择入口");
                        other.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        if(blocked || selected!=folder)throw new Exception("系统打开方式未收到完整工作区目录");
                        current=false;selected=null;
                        other.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        if(!blocked || selected!=null)throw new Exception("切换工作区后仍使用旧目录");
                    }
                    finally{menu.IsOpen=false;}
                }
                Console.WriteLine("通过 保留常用编辑器，系统应用选择只接收当前工作区且拒绝过期目标");
            }
            finally{host.Close();}
        }
        internal void BindTestThread(string id){thread=id;if(LinkPlan!=null)LinkPlan(id);if(LinkIssue!=null)LinkIssue(id);}
        internal void CheckAccountActivity(Func<string,bool> inUse,string other)
        {
            if(DraftScope==null || inUse(DraftScope))throw new Exception("未发送的工单草稿阻止删除账号");
            try
            {
                sending=true;
                if(!inUse(DraftScope) || inUse(other))throw new Exception("发送第一条消息时账号占用错误");
                sending=false;queuedTurn="account-test";
                if(!inUse(DraftScope) || inUse(other))throw new Exception("排队消息未按站点和账号隔离");
            }
            finally{sending=false;queuedTurn=null;}
        }
        static void CheckReviewAlignment(DockPanel notice)
        {
            // 对比实际绘制出的锁和文字的上下边缘，避免只比较控件高度而遗漏字形偏移。
            foreach(double scale in new[]{1.0,1.25,1.5,2.0})
            {
                int width=(int)Math.Ceiling(notice.ActualWidth*scale),height=(int)Math.Ceiling(notice.ActualHeight*scale);
                var image=new RenderTargetBitmap(width,height,96*scale,96*scale,PixelFormats.Pbgra32);
                var visual=new DrawingVisual();
                var box=new Rect(notice.RenderSize);
                using(var dc=visual.RenderOpen())
                    dc.DrawRectangle(new VisualBrush(notice){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=box},null,box);
                image.Render(visual);
                var pixels=new byte[width*height*4];
                image.CopyPixels(pixels,width*4,0);
                int[] top={height,height},bottom={-1,-1};
                for(int y=0;y<height;y++)
                    for(int x=0;x<width;x++)
                    {
                        int offset=(y*width+x)*4;
                        if(pixels[offset+3]<90 || pixels[offset+2]>190)continue;
                        int part=x<20*scale?0:1;
                        top[part]=Math.Min(y,top[part]);bottom[part]=y;
                    }
                double delta=(top[0]+bottom[0]-top[1]-bottom[1])/2.0;
                if(bottom.Min()<0 || Math.Abs(delta)>1)
                    throw new Exception("锁图标与文字的垂直中心偏差 "+delta+" 像素，缩放 "+scale+"，高度 "+height);
            }
        }

        internal void CheckReviewComposer()
        {
            var selectors=Get<StackPanel>("ProjectSelectors");
            var frame=Get<Border>("InputFrame");
            var area=Get<StackPanel>("StandardComposer");
            var draftRow=Get<Grid>("DraftRow");
            var notice=Get<DockPanel>("ReviewNotice");
            var saved=Draft;
            try
            {
                foreach(string text in new[]{"","先保留这段草稿，审查结束后再继续。"})
                {
                    Draft=text;
                    maintenance=new Conversation(Root.Dispatcher,dir,false,null,(a,b,c)=>{},(busy,status)=>{},(method,args)=>null){Ephemeral=true};
                    reviewingDelivery=true;
                    try
                    {
                        UpdateComposer();
                        foreach(int width in new[]{806,330})
                        {
                            var size=new Size(width,550);
                            Root.Measure(size);Root.Arrange(new Rect(size));Root.UpdateLayout();
                            if(!input.IsReadOnly || selectors.IsEnabled || notice.Visibility!=Visibility.Visible ||
                               (draftRow.Visibility==Visibility.Visible)!=(text.Length!=0) || frame.Background.ToString()!="#FFF5F7F9" ||
                               Btn("AddFile").IsEnabled || !Btn("Stop").IsEnabled || notice.ActualWidth>width)
                                throw new Exception("交付审查时输入框及项目选择器锁定失败 "+width+" "+frame.Background);
                            Check.CaptureElement(area,"ReviewComposer"+(text.Length==0?"":"Draft")+width,1.5);
                            CheckReviewAlignment(notice);
                        }
                    }
                    finally{reviewingDelivery=false;EndMaintenance(maintenance);}
                    if(input.IsReadOnly || !selectors.IsEnabled || notice.Visibility!=Visibility.Collapsed || draftRow.Visibility!=Visibility.Visible ||
                       frame.Background.ToString()!="#FFFFFFFF" || Draft!=text)throw new Exception("审查结束后没有恢复输入框、项目选择器或草稿");
                }
            }
            finally{Draft=saved;}
            Console.WriteLine("通过 审查期间提示锁定，保留草稿和停止入口，宽窄窗口均可在审查结束后继续输入");
        }

        void CheckMarkdownPictures()
        {
            var folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots");
            var left=Path.Combine(folder,"TicketAvailable580.png");
            var right=Path.Combine(folder,"TicketAttached580.png");
            string sample="## 附上工单\n\n| 未附上工单 | 已附上工单 |\n|:---|:---|\n| ![未附上]("+left.Replace('\\','/')+") | ![已附上]("+new Uri(right).AbsoluteUri+") |\n\n"+
                "### 验证结果\n\n| 检查项 | 结果 |\n|:---|:---|\n| Git 差异检查 | ✅ 通过 |\n| 页面检查 | ❌ 未通过 |\n| 开发环境-待验证 | ⚠️ 可能提前清理 |\n\n⚠ 请先确认工作区。\n\n- [x] 本地验证\n- [ ] 线上验证";
            Add("Codex","compare-images",sample,files:new[]{left,right});
            var msg=messages["compare-images"];
            var tables=msg.Text.Document.Blocks.OfType<System.Windows.Documents.Table>().ToArray();
            if(tables.Length!=2 || msg.Images.Children.Count!=0 || msg.Raw!=sample)throw new Exception("Markdown 图片被移出表格、重复显示或改写了原文");
            var cells=tables[0].RowGroups[0].Rows[1].Cells;
            var tiles=cells.Cast<System.Windows.Documents.TableCell>().Select(c=>(ImageTile)((Viewbox)((System.Windows.Documents.InlineUIContainer)
                ((System.Windows.Documents.Paragraph)c.Blocks.FirstBlock).Inlines.FirstInline).Child).Child).ToArray();
            var loop=new DispatcherFrame();
            var all=Task.WhenAll(tiles.Select(t=>t.Loading));
            all.ContinueWith(t=>loop.Continue=false);
            if(!all.IsCompleted)Dispatcher.PushFrame(loop);
            all.GetAwaiter().GetResult();
            if(tiles.Length!=2 || tiles[0].LocalPath!=left || tiles[1].LocalPath!=right ||
                tiles.Any(t=>t.Original==null || t.Preview==null || !t.Group.SequenceEqual(tiles)))
                throw new Exception("图片未在对应列成功加载或缺少预览分组");
            var status=tables[1].RowGroups[0].Rows;
            Func<int,System.Windows.Documents.Run> mark=i=>(System.Windows.Documents.Run)
                ((System.Windows.Documents.Paragraph)status[i].Cells[1].Blocks.FirstBlock).Inlines.FirstInline;
            if(mark(1).Text!="✅" || mark(2).Text!="❌" || mark(1).Background==mark(2).Background || !(mark(2).Background is DrawingBrush) ||
               !DocumentHtml("status.md",sample).Contains("<span class='md-failed'>❌</span>"))
                throw new Exception("未区分成功、未通过及未完成清单");
            string warnHtml=DocumentHtml("warning.md",sample+"\n\n`⚠️`\n\n```js\n// ⚠️\n```");
            if(mark(3).Text!="⚠️" || !(mark(3).Background is DrawingBrush) || mark(3).Background==mark(2).Background ||
                !warnHtml.Contains("<span class='md-warning'>⚠️</span>") || !warnHtml.Contains("<span class='md-warning'>⚠</span>") ||
                warnHtml.Split(new[]{"<span class='md-warning'>"},StringSplitOptions.None).Length!=3)
                throw new Exception("警告符号未保留原文或误处理了代码内容");
            foreach(int width in new[]{806,436,330})
            {
                var size=new Size(width,640);
                Root.Measure(size);Root.Arrange(new Rect(size));Root.UpdateLayout();
                Check.CaptureElement(msg.Text,"MarkdownPictures"+width,1.5);
                var a=tiles[0].TranslatePoint(new Point(tiles[0].ActualWidth,0),msg.Text);
                var b=tiles[1].TranslatePoint(new Point(),msg.Text);
                var end=tiles[1].TranslatePoint(new Point(tiles[1].ActualWidth,0),msg.Text);
                if(a.X<=0 || a.X>b.X || end.X>msg.Text.ActualWidth+1 || msg.Text.ExtentWidth>msg.Text.ViewportWidth+1)
                    throw new Exception("表格图片在窄窗口越界 "+width+" "+a.X+" "+b.X+" "+end.X+" "+msg.Text.ActualWidth);
            }
            Console.WriteLine("通过 工作区图片和文件链接原位显示，可点击分组查看，窄屏不溢出，区分绿勾、红叉和未勾选任务");
        }

        internal void CheckMarkdownRendering()
        {
            const string checkList="## 五、交付前检查\n\n| 检查项 | 结果 |\n| --- | --- |\n| 当前任务分支 | `codex/DEMO-108-0000000008` |\n| 当前 HEAD | `a12345678b` |\n| 本地目标远端跟踪分支 | `a12345678b` |\n| 本轮修改文件 | 3 个 |\n| 全部暂存文件 | 53 个 |\n| 未暂存改动 | 无 |\n| 未跟踪文件 | 无 |\n| 未解决冲突 | 无 |\n| Git 差异检查 | ✅ 通过 |";
            const string changes="### 修改文件\n\n| 文件 | 修改内容 | 用例 |\n|:---|:---|---:|\n| [BomView.vue](https://example.org/BomView.vue) | 切换页签时保留当前选择 | 12 |\n| `utils.ts` | 补充空值判断，保留 **手动输入** 的数量 | 8 |\n| `HoopsRender.vue` | 清除旧的对比状态，再载入新模型 | 5 |";
            const string markdown=checkList+"\n\n"+changes;
            Add("Codex","tables",markdown);
            var message=messages["tables"];
            var view=message.Text;
            var doc=view.Document;
            var tables=doc.Blocks.OfType<System.Windows.Documents.Table>().ToArray();
            if(tables.Length!=2 || message.Raw!=markdown || tables[0].RowGroups[0].Rows.Count!=10)
                throw new Exception("Markdown 表格未完整解析或改变了原文");
            var status=(System.Windows.Documents.Paragraph)tables[0].RowGroups[0].Rows[9].Cells[1].Blocks.FirstBlock;
            var check=status.Inlines.OfType<System.Windows.Documents.Run>().First();
            var linkCell=tables[1].RowGroups[0].Rows[1].Cells[0];
            if(!tables[0].Columns[0].Width.IsStar || tables[0].Columns[0].Width.Value>=tables[0].Columns[1].Width.Value ||
                tables[1].RowGroups[0].Rows[1].Cells[2].TextAlignment!=TextAlignment.Right ||
                !linkCell.Blocks.OfType<System.Windows.Documents.Paragraph>().Single().Inlines.OfType<System.Windows.Documents.Hyperlink>().Any() ||
                !(check.Background is DrawingBrush) || check.Text!="✅" ||
                !new System.Windows.Documents.TextRange(doc.ContentStart,doc.ContentEnd).Text.Contains("✅ 通过"))
                throw new Exception("Markdown 列宽、对齐、链接、状态图标或选取原文错误");
            const string report="# 图纸预览优化\n\n切换图纸后，**当前视角**会保留。点击 [BomView.vue](https://example.org/BomView.vue) 可以查看改动，默认页签已从 ~~三维~~ 改为 ==图纸==。\n\n## 一、验证步骤\n\n1. 打开有多个版本的图纸。\n2. 在 `二维` 和 `三维` 之间切换。\n   - 检查缩放比例。\n   - 确认选中的零件仍然高亮。\n\n> **注意**　预览使用本地数据，线上环境还需单独验证。\n\n### 验证进度\n\n- [x] 切换页签后保留选择\n- [ ] 核对线上图纸\n\n---\n\n## 二、本地运行\n\n```powershell\npnpm install\npnpm dev --host localhost\n```\n\n访问 [本地预览](http://localhost:8092/)，按 *Ctrl + R* 刷新。";
            const string formatting="### 三、交互检查\n\n**默认页签**切换后，已提交的表单应保留手动输入的值。\n\n#### 兼容性\n\n- 检查上下标 H~2~O、x^2^ 和 ++新增字段++。\n- `✅` 作为代码保留，普通文字里的 ✅ 使用统一图标。\n\n##### 异常处理\n\n> 请求还未完成时切换图纸。\n>\n> > 迟到的响应不应覆盖最新结果。\n\n###### 对比范围\n\n| 项目 | 结果 | 数量 |\n|:--|:--:|--:|\n| 页面加载 | **✅ 通过** | 12 |\n| 初始视角 | ✔️ 通过 | 6 |\n| 消息提示 | ✓ 通过 | 4 |\n| 数据回填 | ☑ 通过 | 3 |";
            Add("Codex","report",report);
            Add("Codex","formatting",formatting);
            var full=messages["report"].Text;
            var extras=messages["formatting"].Text;
            var lists=full.Document.Blocks.OfType<System.Windows.Documents.List>().ToArray();
            if(lists.Length!=2 || lists[0].MarkerStyle!=TextMarkerStyle.Decimal || lists[1].MarkerStyle!=TextMarkerStyle.None ||
                !full.Document.Blocks.OfType<System.Windows.Documents.Section>().Any() ||
                !new System.Windows.Documents.TextRange(full.Document.ContentStart,full.Document.ContentEnd).Text.Contains("pnpm dev --host localhost"))
                throw new Exception("Markdown 任务列表、引用或代码块排版错误");
            string html=DocumentHtml("report.md",report+"\n\n"+formatting+"\n\n<script>bad()</script>");
            if(!html.Contains("<sub>2</sub>") || !html.Contains("<sup>2</sup>") || !html.Contains("<ins>新增字段</ins>") ||
                !html.Contains("<code>✅</code>") || !html.Contains("<span>powershell</span>") ||
                !html.Contains("<span class='md-check'>✔️</span>") || html.Contains("<script>bad()"))
                throw new Exception("文件预览语法、代码原文、勾选图标或 HTML 转义错误");
            const string languages="## 链接与代码\n\n打开 [本地预览](http://localhost:8092/) 查看页面，在 [BomView.vue](src/BomView.vue) 中调整视图。\n也可以直接访问 https://example.org/docs 。\n\n### JavaScript\n\n```js\n// 只显示已通过的记录\nconst ready = items.filter(row => row.passed);\nconsole.log('通过数量', ready.length);\n```\n\n### TypeScript\n\n```ts\ninterface Task {\n  title: string;\n  passed: boolean;\n}\n\nfunction summary(tasks: Task[]): string {\n  const total = tasks.length;\n  return total > 0 ? `共 ${total} 项` : '暂无任务';\n}\n```\n\n### Vue\n\n```vue\n<template>\n  <button @click=\"refresh\">刷新</button>\n</template>\n```";
            Add("Codex","languages",languages);
            var examples=messages["languages"].Text;
            string copied=null;
            examples.Document=new MarkdownView(this,text=>copied=text).Render(languages);
            var buttons=examples.Document.Blocks.OfType<System.Windows.Documents.Section>()
                .SelectMany(b=>b.Blocks.OfType<System.Windows.Documents.BlockUIContainer>())
                .Select(b=>((DockPanel)b.Child).Children.OfType<Button>().Single()).ToList();
            if(buttons.Count!=3 || buttons.Any(b=>b.Style!=Root.FindResource("TranscriptIcon")))
                throw new Exception("代码块应各自提供无边框复制图标");
            var codeBlocks=examples.Document.Blocks.OfType<System.Windows.Documents.Section>()
                .SelectMany(b=>b.Blocks.OfType<System.Windows.Documents.Paragraph>()).ToArray();
            if(codeBlocks.Length!=3 || codeBlocks.Any(p=>p.Inlines.OfType<System.Windows.Documents.Run>()
                .Select(r=>r.Foreground).Distinct().Count()<4) || messages["languages"].Raw!=languages ||
                examples.Document.Blocks.OfType<System.Windows.Documents.Paragraph>()
                    .SelectMany(p=>p.Inlines.OfType<System.Windows.Documents.Hyperlink>()).Count()!=3)
                throw new Exception("Markdown 链接、代码块或代码高亮异常");
            foreach(var link in examples.Document.Blocks.OfType<System.Windows.Documents.Paragraph>()
                .SelectMany(p=>p.Inlines.OfType<System.Windows.Documents.Hyperlink>())
                .Concat(linkCell.Blocks.OfType<System.Windows.Documents.Paragraph>().Single().Inlines.OfType<System.Windows.Documents.Hyperlink>()))
            {
                var query=new System.Windows.Input.QueryCursorEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0){RoutedEvent=System.Windows.Input.Mouse.QueryCursorEvent};
                link.Inlines.FirstInline.RaiseEvent(query);
                if(query.Cursor!=System.Windows.Input.Cursors.Hand)throw new Exception("Markdown 链接未显示手形光标 "+link.ToolTip);
            }
            foreach(string sample in new[]{
                "javascript|const label = '中文'; // 注释","typescript|const id: number = 12;","tsx|function App() { return <b>Hi</b>; }",
                "vue|<template>内容</template>","json|{\"active\": true}","py|def check(x):\n  return x > 1",
                "csharp|public int Value = 5;","java|public class App {}","sql|SELECT 1 FROM users",
                "css|body { color: black; }","bash|npm run build --silent # 生产","powershell|$n = 5","yaml|active: true"})
            {
                var pair=sample.Split('|');
                var raw=new System.Text.StringBuilder();
                bool color=false;
                new MarkdownCode().Write(pair[0],pair[1],(part,ink)=>{raw.Append(part);color|=ink!=null;});
                if(!color || raw.ToString()!=pair[1])throw new Exception("Markdown 代码原文或着色错误 "+pair[0]);
            }
            const string literal="<script>bad()</script> && 1 < 2";
            string samplePage=DocumentHtml("sample.md",languages+"\n\n```unknown\n"+literal+"\n```");
            if(samplePage.Contains("<script>") || !samplePage.Contains("&lt;script&gt;") || !samplePage.Contains("<span style='color:"))
                throw new Exception("代码标签转义或浅色高亮失败");
            Console.WriteLine("通过 13 种代码语言与别名、网页与文件链接、HTML 转义和源码保真");
            const string auditTable="| 编号 | 审查问题 | 核实结果及本次处理 | 剩余风险 |\n|---|---|---|---|\n"+
                "| 1 | 三维对比渲染期间编辑结构 | 已核实异步对比渲染与结构编辑存在交叉执行的可能，暂缓修复 | 对比渲染尚未完成时编辑 BOM，可能出现模型画面与对比按钮状态不一致 |\n"+
                "| 2 | 工艺查看器重载后隐藏全部模型 | 已确认 `ModelView.vue` 每次加载完成都会调用 `hideAllHoops`，保留现有行为 | 修订、刷新附件或取消对比后，可能丢失用户之前设置的显隐状态 |\n"+
                "| 3 | 多实例装配仅追加第一个返回模型 | 已确认增量追加使用 `children[0]`，暂缓修复 | 同一物料有多个装配实例时，可能出现部分实例未渲染 |\n"+
                "| 4 | 模型加载期间显隐状态被覆盖 | 已确认隐藏路径存在等待前获取快照的情况，暂缓修复 | 加载期间快速切换显隐时，模型最终状态可能与表格不一致 |";
            Add("Codex","auditTable",auditTable);
            var audit=messages["auditTable"].Text;
            const string methodTable="| 优先级 | 方法 | 当前问题 | 优化方向 |\n|---|---|---|---|\n| P0 | `getVisibleRowCount` | 每个展开节点都全表 filter，包括叶子节点 | 预先构建父子索引，按可见节点遍历 |\n| P0 | `collect` | 每个节点都重新创建 parentMap | 每轮收集只构建一次父节点索引 |\n| P1 | `toggleNodesExpanded` | 重复收集子孙节点，叶子节点也同步展开状态 | 展开节点去重，区分叶子节点，保留正确计数语义 |\n| P1 | `expandToLevel` | 多个请求分别重建树，完成后再次重建 | 合并数据更新，减少重复初始化 |\n| P2 | `reuseStructureRows` | 对大量响应式对象重复更新属性 | 减少没有变化的属性写入 |";
            Add("Codex","methodTable",methodTable,false);
            var methods=messages["methodTable"].Text;
            Add("Codex","pidTable","| 进程 | PID | 启动时间 |\n|---|---:|---|\n| `node.exe` | 32532 | 17:04:09 |\n| `esbuild.exe` | 39696 | 17:04:11 |",false);
            var processTable=messages["pidTable"].Text;
            var pidColumns=processTable.Document.Blocks.OfType<System.Windows.Documents.Table>().Single().Columns;
            if(pidColumns.Count!=3 || pidColumns.Any(c=>c.Width.Value<28 || c.Width.Value>38))
                throw new Exception("进程表格列宽失衡 "+String.Join(",",pidColumns.Select(c=>c.Width.ToString())));
            var sizes=methods.Document.Blocks.OfType<System.Windows.Documents.Table>().Single().Columns.Select(c=>c.Width.Value).ToArray();
            if(sizes.Length!=4 || Math.Abs(sizes.Sum()-100)>.01 || Math.Abs(sizes[0]-19)>2 ||
                Math.Abs(sizes[1]-24)>2 || Math.Abs(sizes[2]-sizes[3])>1 || sizes[3]<27)
                throw new Exception("表格比例失衡 "+String.Join(",",sizes));
            foreach(int width in new[]{806,436,330,768})
            {
                var size=new Size(width,620);
                Root.Measure(size);Root.Arrange(new Rect(size));Root.UpdateLayout();
                Check.CaptureElement(audit,"MarkdownAudit"+width,1);
                Check.CaptureElement(methods,"MarkdownMethods"+width,1.5);
                Check.CaptureElement(processTable,"MarkdownProcess"+width,1.25);
                if(methods.ExtentWidth>methods.ViewportWidth+1 || methods.ActualHeight>(width>=768?480:1250))
                    throw new Exception("方法表格溢出或末列换行过多 "+width+" "+methods.ActualHeight);
                Console.WriteLine("四列表格 "+width+" 宽度 "+audit.ActualWidth+" 高度 "+audit.ActualHeight);
                if(audit.ExtentWidth>audit.ViewportWidth+1 || audit.ActualHeight>(width>=768?540:1450))
                    throw new Exception("四列审查表格溢出或末列被压成单字 "+width+" "+audit.ActualHeight);
                Check.CaptureElement(view,"MarkdownTable"+width,1.5);
                Check.CaptureElement(full,"MarkdownReport"+width,1.5);
                Check.CaptureElement(extras,"MarkdownMore"+width,1.5);
                Check.CaptureElement(examples,"MarkdownCode"+width,1.5);
                if(new[]{view,full,extras,examples}.Any(v=>v.ViewportWidth<=0 || v.ExtentWidth>v.ViewportWidth+1))
                    throw new Exception("Markdown 发生横向溢出，窗口宽度 "+width);
            }
            buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(copied.Replace("\r\n","\n")!=languages.Split(new[]{"```ts\n"},StringSplitOptions.None)[1].Split(new[]{"\n```"},StringSplitOptions.None)[0] ||
                !(buttons[1].Content is Border) || buttons[0].Content is Border ||
                ((Border)buttons[1].Content).BorderThickness!=new Thickness(0))
                throw new Exception("复制包含语言、缺少缩进或错误更新了相邻代码块");
            examples.UpdateLayout();
            Check.CaptureElement(examples,"MarkdownCodeCopied",1.5);
            Check.CaptureElement(buttons[1],"MarkdownCopied",3);
            buttons[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!copied.Replace("\r\n","\n").StartsWith("<template>\n  <button") || !copied.EndsWith("</template>"))
                throw new Exception("复制代码丢失缩进、尖括号或混入其他段落");
            Console.WriteLine("通过 独立复制各代码块、保留缩进换行、无边框圆底对勾与相邻按钮隔离");
            CheckMarkdownPictures();
            Console.WriteLine("通过 Markdown 各级标题、清单、引用、表格、链接、图标、代码保真、宽窄窗口与文件预览");
        }
        internal void CheckTicketIcon()
        {
            SetTicket(new Ticket{Key="APP-807",Summary="调整图纸页签",Description="打开工单附件并检查预览"});
            try
            {
                var toggle=Btn("TicketContext");
                var icon=Get<Viewbox>("TicketIcon");
                var outline=Get<System.Windows.Shapes.Path>("TicketMark");
                var check=Get<Grid>("TicketCheck");
                foreach(int width in new[]{580,300})
                {
                    var size=new Size(width,520);
                    Func<bool,Size> capture=attached=>{
                        Root.Measure(size);Root.Arrange(new Rect(size));Root.UpdateLayout();
                        var center=icon.TranslatePoint(new Point(icon.ActualWidth/2,icon.ActualHeight/2),toggle);
                        if(IncludeTicket!=attached || toggle.Visibility!=Visibility.Visible || outline.Data!=ActionIcons.Ticket ||
                           (outline.Visibility==Visibility.Visible)==attached || (check.Visibility==Visibility.Visible)!=attached ||
                           Math.Abs(center.Y-toggle.ActualHeight/2)>1 || Math.Abs(icon.ActualWidth-16)>1 || Math.Abs(icon.ActualHeight-16)>1 ||
                           Math.Abs(toggle.ActualHeight-Btn("Permissions").ActualHeight)>1 || toggle.TranslatePoint(new Point(toggle.ActualWidth,0),Root).X>width)
                            throw new Exception("附上工单图标状态、居中或尺寸不正确 "+width+" "+center);
                        string state=attached?"Attached":"Available";
                        Check.CaptureElement(Get<Grid>("ComposerTools"),"TicketTools"+state+width,1.5);
                        Check.CaptureElement(toggle,"Ticket"+state+width,2);
                        return toggle.RenderSize;
                    };
                    var on=capture(true);
                    AnswerRemoval(true);toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(capture(false)!=on)throw new Exception("取消附上时按钮尺寸改变");
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(capture(true)!=on)throw new Exception("再次附上时按钮尺寸改变");
                }
                Console.WriteLine("通过 附上工单的两种图标、宽窄窗口居中、取消及重新附上时保持尺寸");
            }
            finally{SetTicket(null);}
        }
        internal void CheckReferenceLayout()
        {
            const string sample="引用的文件和后续文字@\"./src/BomView.vue\"测试";
            Draft=sample;
            Add("你","ref-baseline",sample,false);
            var sent=(RichTextBox)messages["ref-baseline"].User;
            foreach(int width in new[]{650,302})
            {
                var size=new Size(width,510);
                Root.Measure(size);Root.Arrange(new Rect(size));Root.UpdateLayout();
                foreach(var box in new[]{input,sent})
                {
                    var line=(System.Windows.Documents.Paragraph)box.Document.Blocks.FirstBlock;
                    var inline=line.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().Single();
                    var button=(Button)inline.Child;
                    var label=((DockPanel)button.Content).Children.OfType<TextBlock>().Single();
                    if(button.Margin.Left!=4 || button.Margin.Right!=4 || FileReferences.Read(box)!=sample)
                        throw new Exception("引用两侧间距或文本有误");
                    var origin=label.TranslatePoint(new Point(0,label.BaselineOffset),box);
                    var after=inline.NextInline.ContentStart.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward);
                    if(Math.Abs(origin.Y-after.Y-box.FontFamily.Baseline*box.FontSize)>1)
                        throw new Exception("文件名与后续正文基线错位 "+width+" "+origin+" "+after);
                    Check.CaptureElement(box.IsReadOnly?(Border)box.Parent:Get<Border>("InputFrame"),
                        (box.IsReadOnly?"SentReference":"DraftReference")+width,1);
                }
            }
            Console.WriteLine("通过 输入框和已发送消息的行内文件引用保留间距、原文和自动换行");
        }
        internal void CheckToolRoundTrip(Panel panel)
        {
            var loop=new DispatcherFrame();
            string received=null;
            int prompts=0;
            bool offered=false;
            var previous=conversation;
            var previousThread=thread;
            var previousTicket=ticket;
            ticket=new Ticket{Key="APP-807"};
            var tag=(Border)panel.Window.FindName("ComputerBadge");
            var context=(TextBlock)panel.Window.FindName("ComputerContext");
            var header=(Border)panel.Window.FindName("Header");
            bool running=false,waiting=false;
            var surface=(FrameworkElement)panel.Window.Content;
            Action<double> draw=width=>{
                var size=new Size(width,790);
                surface.Measure(size);surface.Arrange(new Rect(size));surface.UpdateLayout();
            };
            var timeout=new DispatcherTimer{Interval=TimeSpan.FromSeconds(12)};
            timeout.Tick+=(s,e)=>loop.Continue=false;
            using(var fake=new Conversation(Root.Dispatcher,Directory.GetCurrentDirectory(),false,null,
                (kind,id,text)=>{if(kind=="Codex")received=text;},(busy,text)=>{
                    if(!busy){loop.Continue=false;return;}
                    if(text=="等待批准…")waiting=tag.Visibility==Visibility.Collapsed;
                    if(text!="正在操作电脑…" || running)return;
                    draw(810);
                    running=tag.Visibility==Visibility.Visible && context.Text=="APP-807";
                    Check.CaptureElement(header,"ComputerHeader",1.25);
                    using(var other=new Conversation(Root.Dispatcher,Directory.GetCurrentDirectory(),false,null,null,null,null))
                    {
                        panel.SetComputerActivity(other,"APP-903");draw(380);
                        running=running && context.Text=="2 个会话" && context.ActualWidth>0 &&
                            ((Border)panel.Window.FindName("ComputerDivider")).Visibility==Visibility.Visible;
                        Check.CaptureElement(header,"ComputerHeaderNarrow",1.25);
                        panel.SetComputerActivity(other,null);draw(1250);
                        running=running && context.Text=="APP-807";
                    }
                },
                (method,data)=>{
                    if(method!=ToolPermissionRequest || Conversation.Str(data,"serverName")!="cua_repl")return null;
                    prompts++;
                    Root.Dispatcher.BeginInvoke(new Action(()=>{
                        Check.Snapshot(panel.Window,"ToolPermissionOverlay");
                        Check.CaptureElement((Border)panel.Window.FindName("QuestionCard"),"ToolPermissionCard",1.25);
                        var check=((ContentControl)panel.Window.FindName("Editor")).Content as CheckBox;
                        offered=check!=null && check.IsChecked==false && Equals(check.Content,"本轮内允许再次操作此应用") &&
                            ((TextBlock)panel.Window.FindName("QuestionTitle")).Text=="Computer Use 请求授权";
                        if(check!=null)check.IsChecked=true;
                        ((Button)panel.Window.FindName("Confirm")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }));
                    thread=conversation.ThreadId;
                    return Approval(method,data);
                }))
            {
                conversation=fake;WatchConversation(fake);fake.Simulate=true;timeout.Start();
                fake.Send(new object[]{new{type="text",text="模拟授权"}},"tool-test");
                try{Dispatcher.PushFrame(loop);}finally{timeout.Stop();conversation=previous;thread=previousThread;ticket=previousTicket;}
                if(!running || !waiting || tag.Visibility!=Visibility.Collapsed)
                    throw new Exception("操作来源标记在运行、等待授权、并行或结束时状态不符");
                Console.WriteLine("通过 标题栏仅在任务中心发起的电脑操作期间显示，区分单工单和并行操作，等待授权时隐藏");
                if(!offered || prompts!=1 || fake.ActiveComputerAccess!=null)
                    throw new Exception("相同应用二次请求不应重复弹窗，或本轮权限未按时结束。次数 "+prompts);
                if(received!="查看 http://localhost:8013/" || fake.Summary==null || !fake.Summary.HasData)
                    throw new Exception("模拟工具授权未收到有效答复或实时回复缺失页面摘要");
                fake.Summary.Build();
                if(fake.Summary.Pages.Single().Address.Port!=8013)throw new Exception("实时预览卡地址错误");
            }
            Console.WriteLine("通过 同一轮同一应用两次独立请求仅弹一次，真实弹窗、回传及实时预览卡生成");
        }
        internal void CheckTextActions()
        {
            var sample=new StackPanel{Background=Brushes.White,Resources=Root.Resources,Margin=new Thickness(0)};
            System.Windows.Documents.TextElement.SetFontFamily(sample,Root.FontFamily);
            var stamp=new DateTime(2026,12,29,17,42,0);
            string original="对话流里面连续发送的文字，时间和复制按钮放在左侧。";
            string carried=null;
            RestartRequested=(sender,text)=>carried=text;
            Add("你","firstText",original,false,sample,time:stamp);
            Add("你","nextText","接下来的消息只需要复制。",false,sample,time:stamp);
            Add("Codex","replyText","可以按原有布局显示。",false,sample,time:stamp);
            OfferFirstEdit("firstText");OfferFirstEdit("nextText");
            var first=messages["firstText"];
            var next=messages["nextText"];
            var tools=(StackPanel)first.UserRow.Children[0];
            if(tools.Children.OfType<Button>().Count()!=2 || firstEdit==null || firstEdit.Width!=26 || firstEdit.Height!=26 ||
                firstEdit.Style!=tools.Children.OfType<Button>().First().Style ||
                ((StackPanel)next.UserRow.Children[0]).Children.OfType<Button>().Count()!=1 ||
                Check.Visuals<Button>(messages["replyText"].Body).Any(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="复制消息"))
                throw new Exception("仅首条用户输入允许编辑，GPT 回复无复制图标");
            firstEdit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(carried!=original || first.UserText!=original)throw new Exception("首条消息未作为独立草稿带出");
            tools.Opacity=1;
            double previous=Double.PositiveInfinity;
            foreach(int width in new[]{620,370,278})
            {
                sample.Width=width;
                sample.Measure(new Size(width,Double.PositiveInfinity));
                sample.Arrange(new Rect(0,0,width,sample.DesiredSize.Height));sample.UpdateLayout();
                var bubble=(Border)first.User.Parent;
                var left=tools.TranslatePoint(new Point(),sample);
                var right=bubble.TranslatePoint(new Point(),sample);
                Check.CaptureElement(sample,"ChatTextActions"+width,1);
                if(left.X<0 || left.X+tools.ActualWidth>right.X || right.X+bubble.ActualWidth>width+.5 ||
                    !tools.Children.OfType<TextBlock>().Any(t=>t.Text=="17:42" && t.ActualWidth>20) ||
                    Math.Abs(left.Y+tools.ActualHeight/2-right.Y-bubble.ActualHeight/2)>1 ||
                    bubble.ActualWidth>=previous)throw new Exception("消息操作区未在左侧居中或气泡未变窄 "+width+" 左侧 "+left+" "+tools.RenderSize+" 气泡 "+right+" "+bubble.RenderSize);
                previous=bubble.ActualWidth;
            }
            RestartRequested=null;
            var longText=String.Join("\n",Enumerable.Repeat("检查当前调整涉及的功能，核对修改结果。",32));
            Add("你","long",longText,false,sample,time:stamp);
            var single=messages["long"];
            var bottom=(StackPanel)single.UserRow.Children[0];
            bottom.Opacity=1;
            Action arrange=()=>{
                sample.Measure(new Size(sample.Width,Double.PositiveInfinity));
                sample.Arrange(new Rect(0,0,sample.Width,sample.DesiredSize.Height));sample.UpdateLayout();
            };
            foreach(int width in new[]{620,340})
            {
                sample.Width=width;arrange();arrange();
                double folded=single.UserRow.ActualHeight;
                if(single.More.Visibility!=Visibility.Visible || folded>535 || DockPanel.GetDock(bottom)!=Dock.Bottom ||
                    DockPanel.GetDock(tools)!=Dock.Left || single.UserText!=longText)
                    throw new Exception("长消息没有按实际高度折叠，或操作区位置不正确 "+folded);
                Check.CaptureElement(single.UserRow,"UserFold"+width,1.25);
                single.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));arrange();
                if(single.UserRow.ActualHeight<folded+150 || single.UserText!=longText)
                    throw new Exception("展开后消息被截断");
                single.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));arrange();
                if(Math.Abs(single.UserRow.ActualHeight-folded)>1)throw new Exception("收起后高度不一致");
            }
            Add("你","attachment","〔附件〕",false,sample);
            Add("你","after","单条输入",false,sample);
            if(DockPanel.GetDock(bottom)!=Dock.Bottom || DockPanel.GetDock(messages["after"].UserRow.Children[0])!=Dock.Bottom)
                throw new Exception("单独附件被计为连续文字");
            Add("你","after2","下一条文字",false,sample);
            if(DockPanel.GetDock(messages["after"].UserRow.Children[0])!=Dock.Left || messages["after"].More.Visibility!=Visibility.Collapsed)
                throw new Exception("连续文字未移到左侧或短消息显示展开按钮");
            Console.WriteLine("通过 宽窄窗口长消息折叠与展开、保留全文、图片断开分组、单条在下、连续在左");
            Console.WriteLine("通过 仅首条可编辑、新草稿带入文字、GPT 回复无整条复制、时间和复制在宽窄布局中居左");
        }
        internal void CheckTurnSummary()
        {
            CheckTextActions();
            var web=new TurnSummary();
            web.RecordAnswer("请检查 "+(char)96+"http://localhost:8013"+(char)96+"，再打开 [同一地址](http://localhost:8013/)。详见 https://example.org。");
            web.Build();
            if(web.Pages.Count!=1 || web.Pages[0].Title!="网页预览" || web.Pages[0].Address.Port!=8013)
                throw new Exception("同轮本地预览需去重，普通引用不生成预览卡");
            var card=PreviewLink(web.Pages[0]);
            card.Resources=Root.Resources;
            card.Measure(new Size(590,Double.PositiveInfinity));
            card.Arrange(new Rect(0,0,590,card.DesiredSize.Height));card.UpdateLayout();
            Check.CaptureElement(card,"LocalPageCard",1);
            var summary=new TurnSummary();
            var main=new TurnFile("src/Chat/Browser.xaml");
            main.Apply(new FileStep(main.Path,"update","@@ -1 +1 @@\n-old\n+new"));
            summary.Files.Add(main);
            foreach(string name in new[]{"Chat.xaml","SideTabs.cs","Steps.cs","TurnSummary.cs"})
            {
                var file=new TurnFile("src/Chat/"+name);
                file.Apply(new FileStep(file.Path,"update","@@ -1,1 +1,3 @@\n-A\n+B\n+C\n+D"));
                file.Apply(new FileStep(file.Path,"update","@@ -2,1 +2,1 @@\n-C\n+E"));
                if(file.Added!=3 || file.Deleted!=1)throw new Exception("同一文件中间行重复修改应抵消");
                summary.Files.Add(file);
            }
            summary.Added=13;summary.Deleted=5;
            summary.Pages.Add(TurnPage.Parse("Open: http://localhost:27319/html/DEMO\nArtifact: html/预览页面"));
            if(summary.Pages[0]==null || TurnPage.Parse("Open: https://example.org/html/no\nArtifact: html/demo")!=null)
                throw new Exception("页面预览卡只能指向本机 Artideck");
            var area=new StackPanel{Resources=Root.Resources};
            System.Windows.Documents.TextElement.SetFontFamily(area,Root.FontFamily);
            Add("Codex","test/final","本轮完成",false,area);
            ShowSummary("test/final","test",summary);ShowSummary("test/final","test",summary);
            var body=messages["test/final"].Body;
            if(body.Children.Count!=4)throw new Exception("摘要在刷新后重复或缺失");
            var cards=(StackPanel)body.Children[2];
            foreach(int width in new[]{736,330})
            {
                area.Measure(new Size(width,Double.PositiveInfinity));
                area.Arrange(new Rect(0,0,width,area.DesiredSize.Height));area.UpdateLayout();
                Check.CaptureElement(cards,"TurnSummary"+width,1);
            }
            var buttons=Check.Visuals<Button>(cards).ToList();
            Func<Button,string> label=b=>System.Windows.Automation.AutomationProperties.GetName(b);
            if(buttons.Single(b=>label(b)=="更多打开方式").Style!=Btn("CodeMenu").Style)
                throw new Exception("预览打开按钮应与文件按钮使用相同的菜单箭头");
            if(buttons.Count(b=>label(b).StartsWith("查看 src/"))!=3)throw new Exception("首次应只呈现三个文件");
            var more=buttons.Single(b=>label(b)=="再显示 2 个文件");
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));area.UpdateLayout();
            if(Check.Visuals<Button>(cards).Count(b=>label(b).StartsWith("查看 src/"))!=5)throw new Exception("未展开全部文件");
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            buttons.Single(b=>label(b)=="查看变更").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var tab=selectedTab;
            buttons.Single(b=>label(b).Contains("SideTabs.cs")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(tab!=selectedTab || tab.Kind!=PageType.Changes || ((ComboBox)((DockPanel)tab.Page).Children[0]).SelectedIndex!=2)
                throw new Exception("查看变更需在同一标签切换到对应文件");
            Console.WriteLine("通过 轮次摘要、展开收起、查看历史补丁、复用变更标签");
        }
        internal void CheckQuestions()
        {
            var writer=new System.Web.Script.Serialization.JavaScriptSerializer();
            var prompt=new {id="type",question="聊天区域的字体，你更希望先看哪种效果？",options=new[]{
                new {label="中文用微软雅黑 UI，英文和数字用 Segoe UI，行距稍微放宽"},
                new {label="保留当前字体，只调整字号和行距"},new {label="先给我看两种排版的对比图"}}};
            Func<object[],Dictionary<string,object>> make=questions=>
                (Dictionary<string,object>)writer.DeserializeObject(writer.Serialize(new {questions=questions}));
            var host=Get<ContentControl>("ReplyHost");
            var area=Get<StackPanel>("ComposerArea");
            string result=null,draft=Draft;
            int submitted=0;
            Action<object> done=value=>{result=writer.Serialize(value);submitted++;};
            AskQuestions(make(new object[]{prompt}),done);
            var card=(Border)host.Content;
            card.Width=636;
            Root.UpdateLayout();
            if(!host.IsVisible || area.IsVisible || ((Button)card.FindName("SendReply")).IsEnabled)
                throw new Exception("问题卡与输入栏显示不正确");
            Check.CaptureElement(card,"ReplyCard",1.5);
            card.Width=340;
            Root.UpdateLayout();
            Check.CaptureElement(card,"ReplyCardNarrow",1.5);
            Action<Button> click=b=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var options=(StackPanel)card.FindName("ReplyOptions");
            click((Button)options.Children[2]);
            if(submitted!=1 || !result.Contains(prompt.options[2].label) || !area.IsVisible || host.IsVisible || Draft!=draft)
                throw new Exception("点选回复、收起或草稿恢复失败 "+result);
            var row=messages.Last(m=>m.Key.StartsWith("reply/")).Value;
            if(!(row.User is RichTextBox) || row.UserText!=prompt.question+"\n"+prompt.options[2].label)
                throw new Exception("结构化回复未转换为问答");
            Root.UpdateLayout();
            Check.CaptureElement((Border)row.User.Parent,"QuestionReply",1.5);
            var many=make(new object[]{prompt,new {id="other",question="请输入补充说明"},new {id="secret",question="敏感内容",isSecret=true}});
            AskQuestions(many,done);
            click((Button)((Border)host.Content).FindName("SkipReply"));
            card=(Border)host.Content;
            ((TextBox)card.FindName("ReplyText")).Text="自定义回复";
            var send=(Button)card.FindName("SendReply");
            if(!send.IsEnabled)throw new Exception("手写回复不能发送");
            click(send);
            if(submitted!=2 || !result.Contains("自定义回复") || result.Contains("secret") || result.Contains("type") || host.IsVisible)
                throw new Exception("多题跳过或自定义回复错误 "+result);
            AskQuestions(many,done);
            AskQuestions(many,done);
            click((Button)((Border)host.Content).FindName("CloseReply"));
            if(submitted!=3 || !host.IsVisible)throw new Exception("问题队列丢失");
            var stale=(Button)((Border)host.Content).FindName("SkipReply");
            ClearQuestions();
            click(stale);
            if(submitted!=3 || host.IsVisible || Draft!=draft)throw new Exception("结束后有残留回复");
            Console.WriteLine("通过 问题卡、选项、自定义回复、关闭、跳过、排队、草稿保护及历史问答展示");
        }

        async System.Threading.Tasks.Task CheckActivityRun()
        {
            var section=new StackPanel{Width=650,Background=Brushes.White};
            section.Resources["EditShape"]=Root.FindResource("EditShape");
            int commands=0,pictures=0;
            foreach(int n in new[]{7,5,1})
            {
                for(int k=0;k<n;k++)Add("步骤","sample/c"+(++commands),"执行命令 · "+(k==2?"失败":"完成"),false,section);
                Add("步骤","sample/f"+commands,n==5?"修改文件 × 2 · 完成":"修改文件 · 完成",false,section);
                for(int k=0;k<(n==7?4:n==5?2:0);k++)
                {
                    string file=new[]{"SvgPreviewActions","SvgSourceActions","SvgSplitActions","SvgSplit","ReplyCard","QuestionReply"}[pictures];
                    Add("图片","sample/p"+(++pictures),Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots",file+".png"),false,section);
                }
            }
            Add("步骤","sample/c1","执行命令 · 完成",false,section);
            var tiles=activity.Tiles.Children.OfType<ImageTile>().ToArray();
            await System.Threading.Tasks.Task.WhenAll(tiles.Select(t=>t.Loading));
            if(section.Children.Count!=2 || activity.Steps.Header.ToString()!="已编辑 4 个文件  已运行 13 条命令" ||
                activity.Photos.Header.ToString()!="已查看 6 张图像" || tiles.Length!=6 || tiles.Any(t=>t.Original==null) ||
                !tiles.Any(t=>t.Width>150) || activity.Steps.ToolTip==null)
                throw new Exception("操作或图像未正确合并 "+activity.Steps.Header+" "+activity.Photos.Header);
            section.Measure(new Size(650,double.PositiveInfinity));
            section.Arrange(new Rect(0,0,650,section.DesiredSize.Height));
            section.UpdateLayout();
            Check.CaptureElement(section,"ChatSummary",1.5);
            Add("步骤","next-turn/c1","执行命令 · 完成",false,section);
            if(section.Children.Count!=3)throw new Exception("跨轮合并了操作");
            Console.WriteLine("通过 同一段操作合并、图片原图与动态宽度、更新去重及不同轮次隔离");
        }
        internal void SampleComposer()
        {
            settings=new TurnSettings{Model="gpt-6.3-astra",Effort="xhigh"};
            permission=1;
            UpdateComposer();
        }
        static void VerifyMarkup()
        {
            string markup="<body>\n  <script type=\"module\" src=\"/src/main.js\"></script>\n<script\n setup lang=\"ts\">\nconst ok = true\n</script>\n<style scoped lang='css'>p { color: red; }</style>\n<div id=\"app\"></div>";
            foreach(var ext in new[]{"html","vue"})
            {
                var doc=new ICSharpCode.AvalonEdit.Document.TextDocument(markup);
                using(var hi=new ICSharpCode.AvalonEdit.Highlighting.DocumentHighlighter(doc,CodePreview.Language("demo."+ext,markup)))
                {
                    Func<int,string,string> token=(n,word)=>{
                        var row=doc.GetLineByNumber(n);
                        var pos=row.Offset+doc.GetText(row).IndexOf(word,StringComparison.Ordinal);
                        return String.Join(" ",hi.HighlightLine(n).Sections.Where(t=>t.Offset<=pos && pos<t.Offset+t.Length).Select(t=>t.Color.Name));
                    };
                    if(!token(2,"type").Contains("Variable") || !token(2,"src").Contains("Variable") ||
                        token(2,"module")==token(2,"script") || token(2,"/src")==token(2,"src") || !token(4,"lang").Contains("Variable") ||
                        !token(5,"const").Contains("Storage") || !token(7,"lang").Contains("Variable") || !token(8,"id").Contains("Variable"))
                        throw new Exception("高亮错误 "+ext+" "+String.Join(" / ",new[]{token(2,"script"),token(2,"type"),token(2,"module"),token(2,"src"),token(2,"/src"),token(4,"lang"),token(5,"const"),token(7,"lang"),token(8,"id")}));
                }
            }
            Console.WriteLine("通过 HTML 和 Vue 外链脚本、跨行属性、内嵌脚本与样式分段高亮");
        }
        internal async Task CheckRecording(Window window)
        {
            string before=Draft;
            Draft="测试草稿";input.CaretPosition=input.Document.ContentEnd;
            using(var request=new System.Threading.CancellationTokenSource())
            {
                StartVoice(request,true);
                window.UpdateLayout();
                for(int n=0;n<90;n++)RenderLevel((int)(2000*(1+Math.Sin(n*.25))),5);
                window.UpdateLayout();
                Check.CaptureElement(Get<Border>("InputFrame"),"Recording",1.25);
                Btn("VoiceCancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!request.IsCancellationRequested || Draft!="测试草稿")throw new Exception("取消录音影响草稿");
            }
            await InsertRecording(VoiceRecording.Wave(new byte[32000]));
            window.UpdateLayout();
            if(voiceClip==null || !Get<Border>("VoiceNotice").IsVisible || Draft!="测试草稿")
                throw new Exception("静音未提示或覆盖草稿");
            Check.CaptureElement(Get<StackPanel>("ComposerArea"),"RecordingFailed",1.25);
            Btn("VoiceDismiss").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(voiceClip!=null || voiceWork!=null)throw new Exception("录音未释放");
            Console.WriteLine("通过 录音界面、取消、静音提示、保留草稿与关闭清理");
            if(Environment.GetEnvironmentVariable("TASKCENTER_SPEECH_SAMPLE")=="1")
            {
                using(var voice=new System.Speech.Synthesis.SpeechSynthesizer())
                using(var audio=new MemoryStream())
                {
                    voice.SelectVoiceByHints(System.Speech.Synthesis.VoiceGender.Female,System.Speech.Synthesis.VoiceAge.Adult,0,new System.Globalization.CultureInfo("zh-CN"));
                    voice.SetOutputToAudioStream(audio,new System.Speech.AudioFormat.SpeechAudioFormatInfo(16000,System.Speech.AudioFormat.AudioBitsPerSample.Sixteen,System.Speech.AudioFormat.AudioChannel.Mono));
                    voice.Speak("你好，今天天气很好。");
                    voice.SetOutputToNull();
                    await InsertRecording(VoiceRecording.Wave(audio.ToArray()));
                    if(Draft=="测试草稿" || !Draft.Contains("测试草稿"))throw new Exception("合成语音未被识别 "+Get<TextBlock>("VoiceReason").Text);
                    Console.WriteLine("通过 本机合成中文语音转写写入草稿 "+Draft);
                }
            }
            Draft=before;UpdateComposer();
        }
        internal void CheckComposerIcons(Window window)
        {
            var menu=PermissionMenu();
            menu.IsOpen=true;menu.UpdateLayout();
            var checkedItem=menu.Items.OfType<MenuItem>().First(i=>i.IsChecked);
            var tick=checkedItem.Template.FindName("Tick",checkedItem) as System.Windows.Shapes.Path;
            if(tick==null || tick.Data!=ActionIcons.Check || tick.Visibility!=Visibility.Visible)throw new Exception("权限勾选图标不正确");
            Check.CaptureElement(menu,"PermissionCheck",1.5);
            menu.IsOpen=false;
            var frame=Get<Border>("InputFrame");
            Action<string,string> capture=(name,action)=>{
                Get<TextBlock>("ModelText").Text="GPT-6.3 Astra";
                Get<TextBlock>("EffortText").Text=action=="Voice"?"中":"极高";
                Get<FrameworkElement>("SpeedMark").Visibility=action=="Voice"?Visibility.Visible:Visibility.Collapsed;
                window.UpdateLayout();
                if(!Btn(action).IsVisible || new[]{"Voice","Send","Stop"}.Count(k=>Btn(k).IsVisible)!=1)
                    throw new Exception("对话框主按钮状态异常 "+action);
                foreach(string key in new[]{"AddFile","Mic",action})
                {
                    var button=Btn(key);
                    var p=button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight/2),frame);
                    var x=key=="AddFile"?23:frame.ActualWidth-(key=="Mic"?59:23);
                    if(Math.Abs(p.X-x)>1.5 || Math.Abs(p.Y-frame.ActualHeight+23)>1.5 ||
                        Math.Abs(button.ActualWidth-28)>1 || Math.Abs(button.ActualHeight-28)>1)
                        throw new Exception("对话按钮位置或尺寸异常 "+key+" "+p+" "+frame.RenderSize);
                }
                Check.CaptureElement(frame,name,1);
            };
            UpdateComposer();capture("ComposerIdle","Voice");
            foreach(string key in new[]{"Permissions","TicketContext"})
            {
                var button=Btn(key);
                button.ApplyTemplate();
                var surface=button.Template.FindName("Surface",button) as Border;
                if(surface==null || surface.CornerRadius.TopLeft!=9 || button.Height!=28 || button.FontSize!=Btn("Permissions").FontSize)
                    throw new Exception("权限与工单按钮尺寸或圆角异常 "+key);
            }
            Console.WriteLine("通过 输入框权限与附上工单按钮同高、同字号、小圆角");
            foreach(string name in new[]{"AddFile","Permissions"})
            {
                var owner=Btn(name);
                var tip=owner.ToolTip as ToolTip;
                if(tip==null || tip.Template!=Root.FindResource("SpeedTip") || tip.PlacementTarget!=owner ||
                    !Equals(tip.Content,name=="AddFile"?"添加附件":"更改权限") || tip.CustomPopupPlacementCallback==null)
                    throw new Exception("输入框悬浮提示不正确 "+name);
                var pos=tip.CustomPopupPlacementCallback(new Size(88,46),owner.RenderSize,new Point())[0].Point;
                if(Math.Abs(pos.X+44-owner.ActualWidth/2)>1 || pos.Y!=-41)throw new Exception("悬浮提示不在按钮正上方");
            }
            var terminal=Btn("NewTerminal");
            terminal.ApplyTemplate();
            var mark=terminal.Template.FindName("NewTerminalIcon",terminal) as System.Windows.Shapes.Path;
            if(mark==null || mark.Visibility!=Visibility.Visible || mark.Data!=Root.FindResource("TerminalOutline") || mark.Width!=16 || mark.Height!=16)
                throw new Exception("终端入口未使用统一矢量图标");
            Console.WriteLine("通过 输入框更改权限和添加附件提示居中，终端图标与侧边聊天尺寸一致");
            Draft="帮我检查这段代码";UpdateComposer();capture("ComposerSend","Send");
            Draft="";UpdateComposer();ComposerActions(true,false);capture("ComposerStop","Stop");
            UpdateComposer();
            Console.WriteLine("通过 对话框语音、发送及停止状态的图标尺寸、边距和垂直居中");
        }
        // 从实际命中的控件依次发送隧道和冒泡事件，覆盖图片内层容器拦截滚轮的情况。
        async Task CheckMessageWheel(FrameworkElement target,int delta,string scene)
        {
            Root.UpdateLayout();
            var point=target.TranslatePoint(new Point(target.ActualWidth/2,target.ActualHeight/2),scroll);
            var hit=scroll.InputHitTest(point);
            if(hit==null || point.Y<0 || point.Y>=scroll.ActualHeight)throw new Exception(scene+" 没有命中消息区域 "+point);
            double before=scroll.VerticalOffset;
            var wheel=new System.Windows.Input.MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,delta){
                RoutedEvent=Mouse.PreviewMouseWheelEvent};
            hit.RaiseEvent(wheel);
            if(!wheel.Handled){wheel.RoutedEvent=Mouse.MouseWheelEvent;hit.RaiseEvent(wheel);}
            await Root.Dispatcher.InvokeAsync(()=>Root.UpdateLayout(),DispatcherPriority.ContextIdle);
            if((before-scroll.VerticalOffset)*delta<=0)
                throw new Exception(scene+" 上的滚轮未带动对话 "+hit.GetType().Name+" "+before+" → "+scroll.VerticalOffset);
        }
        async Task CheckStreamingScroll()
        {
            var page=new StackPanel();
            var previous=activity;
            var oldLive=liveAnswerVisible;
            string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots","CommonReferences.png");
            history.Children.Add(page);
            Add("图片","wheel/one",file,false,page);
            var strip=(ScrollViewer)activity.Tiles.Parent;
            var tile=(ImageTile)activity.Tiles.Children[0];
            await tile.Loading;
            Add("增量","wheel/answer","正在检查文件。",true,page);
            scroll.ScrollToEnd();
            await Task.Delay(120);
            await CheckMessageWheel(tile,120,"单张执行截图");
            double reading=scroll.VerticalOffset;
            Add("增量","wheel/answer","\n\n继续输出，保留上面的阅读位置。",true,page);
            await Task.Delay(210);
            if(Math.Abs(scroll.VerticalOffset-reading)>1)throw new Exception("增量输出打断了上翻阅读");
            await CheckMessageWheel(tile,-120,"执行截图下滚");
            Add("步骤","wheel/gallery","查看图片",true,page,Enumerable.Repeat(file,10).ToArray());
            var tiles=activity.Tiles.Children.Cast<ImageTile>().ToArray();
            await Task.WhenAll(tiles.Select(t=>t.Loading));
            var gallery=(ScrollViewer)activity.Tiles.Parent;
            scroll.ScrollToEnd();
            await Task.Delay(100);
            if(strip.ScrollableWidth>0 || gallery.ScrollableWidth<=0)throw new Exception("未覆盖单图和横向溢出的多图");
            await CheckMessageWheel(tiles[0],120,"横向多图");
            if(gallery.HorizontalOffset!=0)throw new Exception("纵向滚动改变了图片横向位置");
            await CheckMessageWheel(tiles[0],-120,"横向多图下滚");
            Add("Codex","wheel/normal","带图片的回复",true,page,new[]{file});
            var normal=(ImageTile)messages["wheel/normal"].Images.Children[0];
            await normal.Loading;
            scroll.ScrollToEnd();
            await Task.Delay(120);
            await CheckMessageWheel(normal,120,"回复图片");
            // 回复不再有下方复制操作行，上一次滚动会把最后一行正文移出视口。
            scroll.ScrollToEnd();
            await Root.Dispatcher.InvokeAsync(()=>Root.UpdateLayout(),DispatcherPriority.ContextIdle);
            await CheckMessageWheel(messages["wheel/normal"].Text,120,"回复正文");
            Add("你","wheel/user","再检查一次。",true,page,new[]{file});
            var uploaded=(ImageTile)messages["wheel/user"].Images.Children[0];
            await uploaded.Loading;
            scroll.ScrollToEnd();
            await Task.Delay(100);
            await CheckMessageWheel(uploaded,120,"用户图片");
            var command=new StepData(new Dictionary<string,object>{{"command","git status"},{"status","completed"},{"aggregatedOutput","done"}});
            Add("步骤","wheel/shell","执行命令 · 完成",false,page,null,command);
            var shell=messages["wheel/shell"];
            shell.Group.IsExpanded=true;
            ((Button)shell.Detail.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            scroll.ScrollToEnd();
            await Task.Delay(100);
            await CheckMessageWheel(shell.ConsoleBox,120,"短命令输出");
            var diff=DiffView(new FileStep("sample.txt","update","@@ -1 +1 @@\n-before\n+after"),"sample.txt");
            page.Children.Add(diff);
            scroll.ScrollToEnd();
            await Task.Delay(100);
            await CheckMessageWheel(Check.Visuals<ScrollViewer>(diff).Single(),120,"文件差异");
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight-16);
            await Task.Delay(80);
            reading=scroll.VerticalOffset;
            Add("增量","wheel/trailing","追加内容。",true,page);
            await Task.Delay(140);
            if(Math.Abs(scroll.VerticalOffset-reading)>1)throw new Exception("上翻一行后被输出强行拉回底部");
            var overButton=new System.Windows.Input.MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,120){RoutedEvent=Mouse.MouseWheelEvent};
            Btn("Latest").RaiseEvent(overButton);
            await Root.Dispatcher.InvokeAsync(()=>Root.UpdateLayout(),DispatcherPriority.ContextIdle);
            if(!overButton.Handled || scroll.VerticalOffset>=reading)throw new Exception("悬浮在跳至最新按钮上无法继续滚动");
            Btn("Latest").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(90);
            Add("增量","wheel/trailing","\n\n恢复跟随。",true,page);
            await Task.Delay(220);
            if(scroll.ScrollableHeight-scroll.VerticalOffset>2)throw new Exception("回到底部后未恢复自动跟随");
            Console.WriteLine("通过 短命令、差异区滚动与小幅上翻保护，跳至最新后继续跟随");
            CheckBrowserSummary(page);
            history.Children.Remove(page);
            foreach(var key in messages.Keys.Where(k=>k.StartsWith("wheel/")).ToArray())messages.Remove(key);
            activity=previous;liveAnswerVisible=oldLive;
            Console.WriteLine("通过 流式回复中的单图、多图、正文均可滚动，阅读位置不被新内容打断");
        }
        void CheckBrowserSummary(StackPanel page)
        {
            const string title="定位到本地预览服务异常";
            const string raw="::browser-complete{title=\""+title+"\"}";
            Add("步骤","wheel/before","执行命令 · 完成",false,page);
            var before=activity;
            int count=page.Children.Count;
            Add("增量","wheel/browser","::bro",true,page);
            Add("增量","wheel/browser","wser-complete{title=\"定位到",true,page);
            if(page.Children.Count!=count)throw new Exception("流中露出了半条浏览器标记");
            Add("增量","wheel/browser","本地预览服务异常\"}",true,page);
            var card=messages["wheel/browser"].BrowserCard;
            Add("Codex","wheel/browser",raw,true,page);
            Add("Codex","wheel/browser",raw,false,page);
            Add("步骤","wheel/after","执行命令 · 完成",false,page);
            Root.UpdateLayout();
            if(card==null || page.Children.Count!=count+2 || page.Children[count]!=card || activity==before ||
                !Check.Visuals<TextBlock>(card).Any(t=>t.Text==title) ||
                !Check.Visuals<TextBlock>(card).Any(t=>t.Text=="应用内浏览器"))
                throw new Exception("流式浏览器卡片被折叠、重复或顺序错误");
            Check.CaptureElement(card,"BrowserSummary",1.5);
            card.MaxWidth=238;
            Root.UpdateLayout();
            Check.CaptureElement(card,"BrowserSummaryNarrow",1.5);
            using(var reloaded=new ChatView())
                reloaded.VerifyMarkers(new List<FlowItem>{new FlowItem{Kind="Codex",Id="browser",Turn="test",Text=raw}});
            Add("Codex","wheel/code","~~~\n"+raw+"\n~~~",false,page);
            Add("你","wheel/example",raw,false,page);
            if(messages["wheel/code"].Raw.IndexOf(raw,StringComparison.Ordinal)<0 || messages["wheel/example"].UserText!=raw)
                throw new Exception("误解析了代码示例或用户原文");
            Console.WriteLine("通过 浏览器摘要单独可见，分片、刷新和历史重载不重复，不影响代码及用户原文");
        }
        async Task CheckLatestButton()
        {
            var button=Btn("Latest");
            var dots=Get<StackPanel>("LatestDots");
            if(!button.IsVisible || button.ActualWidth!=32 || dots.IsVisible)
                throw new Exception("上翻消息后没有显示返回底部箭头");
            Check.CaptureElement(button,"LatestArrow",2);
            sending=true;UpdateComposer();Root.UpdateLayout();
            if(!dots.IsVisible || button.ActualWidth!=40 || Get<FrameworkElement>("LatestArrow").IsVisible)
                throw new Exception("对话运行期间没有切换到动态三点");
            if(SystemParameters.ClientAreaAnimation)
            {
                var shifts=dots.Children.Cast<UIElement>().Select(d=>(TranslateTransform)d.RenderTransform).ToArray();
                var peaks=new List<int>();
                for(int i=0;i<60 && peaks.Count<3;i++)
                {
                    await Task.Delay(25);
                    for(int k=0;k<3;k++)
                        if(shifts[k].Y<-2.5 && !peaks.Contains(k))peaks.Add(k);
                }
                if(!peaks.SequenceEqual(new[]{0,1,2}))throw new Exception("三点没有从左到右依次跳动");
            }
            Check.CaptureElement(button,"LatestRunning",2);
            button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseEnterEvent});
            Root.UpdateLayout();
            var surface=(Border)button.Template.FindName("Surface",button);
            if(dots.IsVisible || !Get<FrameworkElement>("LatestArrow").IsVisible || button.ActualWidth!=40 ||
                surface.ActualWidth!=32 || surface.ActualHeight!=32 ||
                dots.Children.Cast<UIElement>().Any(d=>((TranslateTransform)d.RenderTransform).HasAnimatedProperties))
                throw new Exception("悬浮三点时没有切换为圆形箭头或点击区域发生变化");
            Check.CaptureElement(button,"LatestHover",2);
            button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseLeaveEvent});
            Root.UpdateLayout();
            if(!dots.IsVisible || surface.ActualWidth!=40 || Get<FrameworkElement>("LatestArrow").IsVisible ||
                (SystemParameters.ClientAreaAnimation && dots.Children.Cast<UIElement>().Any(d=>!((TranslateTransform)d.RenderTransform).HasAnimatedProperties)))
                throw new Exception("移出后没有恢复三点动画");
            Console.WriteLine("通过 对话运行中悬浮三点显示圆形箭头，移出后恢复动画且点击范围不变");
            sending=false;UpdateComposer();Root.UpdateLayout();
            if(dots.IsVisible || button.ActualWidth!=32 || dots.Children.Cast<UIElement>().Any(d=>((TranslateTransform)d.RenderTransform).HasAnimatedProperties))
                throw new Exception("对话停止后跳动动画仍在运行");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(100);
            if(button.IsVisible || scroll.ScrollableHeight-scroll.VerticalOffset>2)throw new Exception("跳至最新后未贴底");
            Console.WriteLine("通过 上翻显示箭头、运行中三点依次跳动、停止后恢复和点击贴底");
        }
        void CheckTreeGrip()
        {
            var page=Get<DockPanel>("CodePage");
            var area=Get<Grid>("TreeArea");
            var grip=Get<GridSplitter>("TreeGrip");
            var panel=Get<Border>("ProjectTree");
            var tab=selectedTab;
            Root.UpdateLayout();
            double width=panel.ActualWidth;
            if(!grip.IsVisible || width<185 || Math.Abs(grip.TranslatePoint(new Point(3,0),panel).X)>1)
                throw new Exception("文件树分隔条未对齐左边界 "+width+" / "+area.ActualWidth);
            Action<double> drag=dx=>{
                grip.RaiseEvent(new DragStartedEventArgs(4,20){RoutedEvent=Thumb.DragStartedEvent});
                grip.RaiseEvent(new DragDeltaEventArgs(dx,0){RoutedEvent=Thumb.DragDeltaEvent});
                Root.UpdateLayout();
                grip.RaiseEvent(new DragCompletedEventArgs(dx,0,false){RoutedEvent=Thumb.DragCompletedEvent});
                Root.UpdateLayout();
            };
            drag(-80);
            if(Math.Abs(panel.ActualWidth-width-80)>1)throw new Exception("左拖未加宽文件树 "+panel.ActualWidth+" / "+width);
            tab.Tree=false;TreeLayout();Root.UpdateLayout();
            if(grip.IsVisible || area.ColumnDefinitions[1].ActualWidth>0)throw new Exception("收起文件树仍占空间");
            tab.Tree=true;TreeLayout();Root.UpdateLayout();
            if(Math.Abs(panel.ActualWidth-width-80)>1)throw new Exception("再打开文件树丢失拖拽宽度");
            page.Width=400;Root.UpdateLayout();
            if(grip.IsVisible || Math.Abs(panel.ActualWidth-area.ActualWidth)>1)throw new Exception("窄屏文件树没有独占区域");
            page.Width=Double.NaN;Root.UpdateLayout();
            if(!grip.IsVisible || Math.Abs(panel.ActualWidth-width-80)>1)throw new Exception("恢复分栏丢失拖拽宽度");
            drag(-4000);
            if(area.ColumnDefinitions[0].ActualWidth<219)throw new Exception("拖拽挤掉编辑器");
            drag(4000);
            if(Math.Abs(panel.ActualWidth-186)>1)throw new Exception("拖拽未限制文件树最小宽度");
            drag(-156);
            Console.WriteLine("通过 文件树左右拖拽、宽度边界、显示切换和窄窗口恢复");
        }
        async System.Threading.Tasks.Task CheckRevertPrompt(Panel panel,bool accept,string impact,string capture=null,Action during=null)
        {
            var win=panel.Window;
            var revision=currentRevision;
            var path=selectedTab.Path;
            var bytes=File.Exists(path)?File.ReadAllBytes(path):null;
            var time=File.GetLastWriteTimeUtc(path);
            Func<bool> unchanged=()=>time==File.GetLastWriteTimeUtc(path) &&
                (bytes==null?!File.Exists(path):File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes));
            bool shown=false;
            var response=win.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                if(!InlinePrompt.Active)return;
                shown=true;
                bool confirmed=false;
                try
                {
                    string question=((TextBlock)win.FindName("Question")).Text;
                    if(impact==null || !((TextBlock)win.FindName("QuestionTitle")).Text.Contains(Path.GetFileName(path)) ||
                        !question.Contains(Path.GetFileName(path)) || !question.Contains(impact) || !question.Contains("仅影响这个文件") ||
                        !Equals(((Button)win.FindName("Confirm")).Content,"确认回退") || !Equals(((Button)win.FindName("Dismiss")).Content,"取消") ||
                        ((Button)win.FindName("Confirm")).Style!=win.FindResource("DialogDanger") || !unchanged())
                        throw new Exception("回退确认未准确列出文件和影响，或确认前已写盘 "+question);
                    if(capture!=null)Check.Snapshot(win,capture);
                    if(during!=null)during();
                    confirmed=accept;
                }
                finally{((Button)win.FindName(confirmed?"Confirm":"Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            }));
            Btn("RevertSource").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await response.Task;
            for(int i=0;i<300 && revertingFile;i++)await System.Threading.Tasks.Task.Delay(30);
            if(shown!=(impact!=null) || revertingFile || !accept && (!unchanged() || !selectedTab.Changes || currentRevision!=revision))
                throw new Exception("回退提示、取消或未保存编辑保护异常 "+path);
        }
        internal static async System.Threading.Tasks.Task CheckTreeRootChange(string repo,Workspace work)
        {
            string name="tree-"+Guid.NewGuid().ToString("N")+".txt";
            string source=Path.Combine(repo,name),target=Path.Combine(work.Folder,name);
            File.WriteAllText(source,"源项目");
            File.WriteAllText(target,"工作树");
            try
            {
                using(var view=new ChatView(folder:repo))
                {
                    var tab=view.AddSideTab(PageType.File,name,source);
                    tab.Tree=true;
                    view.ShowSideTab(tab);
                    await view.LoadFile(tab);
                    view.SourceText.Document.Insert(0,"未保存的编辑");
                    if(!view.unsaved.ContainsKey(source))throw new Exception("没有记录切换前的编辑");
                    view.UseWorkspace(work);
                    var branch=view.Get<TextBlock>("TreeBranch");
                    var bar=view.Get<DockPanel>("TreeBranchBar");
                    for(int i=0;i<250 && (branch.Text!=work.Branch || view.editedTab!=tab);i++)await Task.Delay(20);
                    if(branch.Text!=work.Branch || !Equals(bar.Tag,work.Folder) || !Convert.ToString(bar.ToolTip).Contains(work.Folder) ||
                       tab.Path!=target || tab.TreeRoot!=work.Folder || view.EditorFolder()!=work.Folder || view.SourceText.Text!="工作树")
                        throw new Exception("创建工作树后文件树、编辑器和真实分支未同步 "+branch.Text+" / "+tab.Path);
                    var draft=view.unsaved[source];
                    if(draft.Owner==tab || !draft.Owner.Title.Text.StartsWith("原目录") || !draft.Document.Text.Contains("未保存的编辑"))
                        throw new Exception("未保存的源文件未在原目录页签保留");
                    var dismiss=view.Root.Dispatcher.BeginInvoke(new Action(()=>((Button)InlinePrompt.Owner.Window.FindName("Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
                    if(await view.SaveSource(draft) || !view.unsaved.ContainsKey(source) || File.ReadAllText(source)!="源项目" || File.ReadAllText(target)!="工作树")
                        throw new Exception("取消保存时误写了原项目或工作树");
                    if(!dismiss.Task.IsCompleted)throw new Exception("保存原目录文件时没有要求用户确认");
                }
                Console.WriteLine("通过 创建后右侧工作树、实际分支和同名文件同步，未保存源文件另页保留并在写回前确认");
            }
            finally{File.Delete(source);File.Delete(target);}
        }
        internal async System.Threading.Tasks.Task VerifyFileBrowser(Panel panel,string repo)
        {
            VerifyMarkup();
            string source=Path.Combine(repo,@"src\views\ProcessManagement\ProcessModule.vue");
            Directory.CreateDirectory(Path.GetDirectoryName(source));
            Directory.CreateDirectory(Path.Combine(repo,"docs"));
            Directory.CreateDirectory(Path.Combine(repo,"public"));
            Directory.CreateDirectory(Path.Combine(repo,".vscode"));
            File.WriteAllText(Path.Combine(repo,".vscode","local.json"),"{}");
            foreach(string config in new[]{".env",".env.development",".gitignore",".editorconfig",".npmrc"})
                File.WriteAllText(Path.Combine(repo,config),"");
            var hiddenFolder=Directory.CreateDirectory(Path.Combine(repo,"hidden-dir"));
            File.WriteAllText(Path.Combine(hiddenFolder.FullName,"nested-secret.txt"),"");
            hiddenFolder.Attributes|=FileAttributes.Hidden;
            var hidden=Path.Combine(repo,"hidden.txt");
            File.WriteAllText(hidden,"hidden");File.SetAttributes(hidden,FileAttributes.Hidden);
            foreach(string example in new[]{"useTasks.ts","TaskRow.vue","tasks.scss","views.json","main.js"})
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(source),example),"");
            File.WriteAllText(Path.Combine(repo,"package.json"),"{}");
            File.WriteAllText(Path.Combine(repo,"index.html"),"<body>\n  <div id=\"app\"></div>\n  <script type=\"module\" src=\"/src/main.js\"></script>\n  <!-- built files will be auto injected -->\n</body>");
            File.WriteAllText(Path.Combine(repo,"README.md"),"# 工作区示例\n\n## 交付前检查\n\n"+
                "| 检查项 | 结果 |\n| --- | --- |\n| 当前任务分支 | `codex/DEMO-108-0000000008` |\n| Git 差异检查 | ✅ 通过 |\n\n"+
                "> **注意**　预览使用本地数据，线上环境还需单独验证。\n\n- [x] 完成本地检查\n- [ ] 核对线上图纸\n\n"+
                "```ts\n// 仅保留已通过的任务\nconst ready: Task[] = items.filter(row => row.passed);\nconsole.log('通过数量', ready.length);\n```\n");
            string before="<template>\n  <section class=\"tasks\">\n    <h2>任务列表</h2>\n    <TaskRow v-for=\"item in tasks\" :key=\"item.id\" :task=\"item\" />\n  </section>\n</template>\n\n<script setup lang=\"ts\">\nimport { computed } from 'vue'\nimport TaskRow from './TaskRow.vue'\n\nconst props = defineProps<{ items: Task[] }>()\nconst tasks = computed(() => props.items)\n</script>\n";
            File.WriteAllText(source,before,new System.Text.UTF8Encoding(true));
            Worktrees.Git(repo,"init","-q","-b","main");
            Worktrees.Git(repo,"add","-f","--","src","README.md","package.json","index.html",".vscode","hidden.txt","hidden-dir",".env",".env.development",".gitignore",".editorconfig",".npmrc");
            Worktrees.Git(repo,"-c","user.name=Test","-c","user.email=test@example.invalid","-c","commit.gpgSign=false","commit","-qm","test: 添加预览示例");
            var rev=FileRevision.Read(repo,source,false);
            string after=before.Replace("任务列表","今日计划").Replace("props.items)","props.items.filter(item => !item.done))");
            rev.Save(after);
            var diff=FileRevision.Read(repo,source,true);
            if(!diff.CanRevert || !diff.Diff.Contains("今日计划") || diff.Bytes[0]!=239)throw new Exception("编辑后差异或编码不匹配");
            try{rev.Save("过期版本");throw new Exception("错误地覆盖外部修改");}catch(IOException){}
            var added=Path.Combine(repo,"任务说明.txt");File.WriteAllText(added,"示例++");
            if(!FileRevision.Read(repo,added,true).Diff.EndsWith("示例++"))throw new Exception("新增内容丢失结尾加号");
            panel.Board.SampleProject(repo);
            UseDirectory(repo);
            SampleComposer();
            var frame=Get<Border>("InputFrame");
            frame.MaxWidth=706;
            string extensions="vue ts js tsx jsx html css scss less json xml yaml cs java py go cpp sql md txt csv ini toml log docx doc xlsx xls pptx ppt pdf rtf zip odt ps1 sh png jpg jpeg gif svg bmp webp tiff ico ods odp tif avif";
            string refs=String.Join(" ",extensions.Split(' ').Select((ext,i)=>"@\"./RefDemo/RefDemo"+(i+1).ToString("00")+"."+ext+"\""));
            string original=Draft;
            string adjacent=String.Concat(new[]{"ProcessModule.vue","package.json",".env","api.js","hoops.ts"}.Select(name=>"@\"./"+name+"\""));
            Draft=adjacent;
            panel.Window.UpdateLayout();
            Check.CaptureElement(frame,"InlineReferences",1.5);
            Check.CaptureElement(frame,"InlineReferences100",1);
            var buttons=((System.Windows.Documents.Paragraph)input.Document.Blocks.FirstBlock).Inlines
                .OfType<System.Windows.Documents.InlineUIContainer>().Select(inline=>(Button)inline.Child).ToArray();
            if(buttons.Length!=5 || buttons.Take(4).Any(b=>b.Margin.Right<4) || buttons.Last().Margin.Right!=0 || Draft!=adjacent)
                throw new Exception("相邻引用视觉间距或路径内容异常");
            Console.WriteLine("通过 连续五个文件引用保持独立间距，路径内容不变");
            var filler=new Border{Height=900};
            history.Children.Add(filler);
            panel.Window.UpdateLayout();scroll.ScrollToEnd();
            await System.Threading.Tasks.Task.Delay(90);
            var oldViewport=scroll.ViewportHeight;
            Draft="";
            if(!FileReferences.TryPaste(input,new DataObject(DataFormats.UnicodeText,refs),refs,repo,""))throw new Exception("多文件引用未识别");
            await System.Threading.Tasks.Task.Delay(160);
            panel.Window.UpdateLayout();
            Check.CaptureElement(frame,"CommonReferences",1);
            var links=((System.Windows.Documents.Paragraph)input.Document.Blocks.FirstBlock).Inlines.OfType<System.Windows.Documents.InlineUIContainer>().ToList();
            if(links.Count!=49 || Draft!=refs || HasFiles || input.ExtentHeight-input.ViewportHeight>1 ||
               links.Any(x=>((Button)x.Child).ActualHeight>23 || ((DockPanel)((Button)x.Child).Content).Children.OfType<TextBlock>().Single().TextTrimming!=TextTrimming.None))
                throw new Exception("引用被裁切或提前出现滚动条 "+links.Count+" "+input.ExtentHeight+"/"+input.ViewportHeight+" "+links.Max(x=>((Button)x.Child).ActualHeight));
            if(scroll.ViewportHeight>=oldViewport-90 || scroll.ScrollableHeight-scroll.VerticalOffset>2)
                throw new Exception("输入框变高后消息没有跟随上移");
            scroll.ScrollToVerticalOffset(72);
            await System.Threading.Tasks.Task.Delay(100);
            Draft=refs+" "+refs;
            await System.Threading.Tasks.Task.Delay(160);
            input.ScrollToEnd();
            await System.Threading.Tasks.Task.Delay(100);
            Check.CaptureElement(frame,"ScrollingReferences",1);
            if(Math.Abs(scroll.VerticalOffset-72)>2 || input.ExtentHeight<=input.ViewportHeight || Math.Abs(input.ActualHeight-248)>1)
                throw new Exception("长草稿滚动位置或高度错误 "+scroll.VerticalOffset+" "+input.ActualHeight);
            var testFile=Path.Combine(repo,"引用示例.png");
            File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots","CommonReferences.png"),testFile);
            Files(new[]{testFile});
            for(int i=0;PreparingFiles && i<100;i++)await System.Threading.Tasks.Task.Delay(20);
            await System.Threading.Tasks.Task.Delay(150);
            Check.CaptureElement(frame,"AttachmentReferences",1);
            foreach(var a in attachments.ToArray())RemoveFile(a);
            File.Delete(testFile);
            frame.MaxWidth=270;
            Draft="@\"./RefDemo/这是一个超长文件名称需要跨行完整显示且保留最后的扩展名.RefDemo37.png\"";
            await System.Threading.Tasks.Task.Delay(100);
            Check.CaptureElement(frame,"LongReference",1);
            if(input.ExtentWidth-input.ViewportWidth>1 || input.ActualHeight<52)throw new Exception("长文件名未换行");
            frame.MaxWidth=Double.PositiveInfinity;
            await CheckLatestButton();
            await CheckStreamingScroll();
            history.Children.Remove(filler);Draft=original;
            Console.WriteLine("通过 49 种引用、长文件名、输入高度、滚动贴底及上翻阅读位置");
            Add("Codex","files","### 修改文件\n\n|文件|修改内容|\n|---|---|\n|[ProcessModule.vue](src/views/ProcessManagement/ProcessModule.vue)|启用序号列|");
            var rich=messages["files"].Text;
            var link=rich.Document.Blocks.OfType<System.Windows.Documents.Table>().Single().RowGroups[0].Rows[1].Cells[0].Blocks
                .OfType<System.Windows.Documents.Paragraph>().Single().Inlines.OfType<System.Windows.Documents.Hyperlink>().Single();
            link.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
            for(int i=0;i<150 && editedTab==null;i++)await System.Threading.Tasks.Task.Delay(20);
            if(!fileOpen || editedTab==null || editedTab.Path!=source || SourceText.Text!=after)throw new Exception("首次点击表格中的文件未打开");
            CloseTab(editedTab);
            Console.WriteLine("通过 Markdown 修改文件表格一次点击打开目标文件");
            fileWide=true;
            NewTab();BrowseFile();
            var tree=Get<TreeView>("ProjectFiles");
            panel.Window.UpdateLayout();
            var refresh=Btn("TreeRefresh");
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var spin=(RotateTransform)Get<FrameworkElement>("TreeRefreshIcon").RenderTransform;
            if(refresh.ActualWidth!=24 || refresh.ActualHeight!=24 || SystemParameters.ClientAreaAnimation && !spin.HasAnimatedProperties)
                throw new Exception("刷新按钮不是圆形或旋转动画未启动");
            Console.WriteLine("通过 文件树圆形刷新按钮与点击动画");
            for(int i=0;i<160 && (tree.Items.Count<2 || ((TreeViewItem)tree.Items[0]).Items.Count==0);i++)await System.Threading.Tasks.Task.Delay(25);
            var changes=(TreeViewItem)tree.Items[0];
            if(changes.Items.Count!=2)throw new Exception("更改列表未列出全部文件");
            var group=(TreeViewItem)tree.Items[2];
            Func<TreeViewItem,string> caption=row=>((DockPanel)row.Header).Children.OfType<TextBlock>().Single().Text;
            var names=group.Items.OfType<TreeViewItem>().Select(caption).ToList();
            if(!new[]{".vscode",".env",".env.development",".gitignore",".editorconfig",".npmrc"}.All(names.Contains) ||
                names.Contains("hidden.txt") || names.Contains("hidden-dir") ||
                FindFiles(repo,"hidden.txt",System.Threading.CancellationToken.None,300,true).Count!=0 ||
                FindFiles(repo,"nested-secret",System.Threading.CancellationToken.None,300,true).Count!=0 ||
                FindFiles(repo,".env",System.Threading.CancellationToken.None,300,true).Count!=2 ||
                FindFiles(repo,"local.json",System.Threading.CancellationToken.None,300,true).Count!=1)
                throw new Exception("文件树和筛选应显示点文件并排除 Windows 隐藏项 "+String.Join(",",names));
            CheckTreeGrip();
            Check.CaptureElement(Get<Border>("ProjectTree"),"ProjectTreeWider",1.25);
            preferredTreeWidth=null;TreeLayout();panel.Window.UpdateLayout();
            foreach(var name in new[]{"src","views","ProcessManagement"})
            {
                group=group.Items.OfType<TreeViewItem>().Single(x=>caption(x)==name);
                group.IsExpanded=true;
                for(int i=0;i<160 && !group.Items.OfType<TreeViewItem>().Any();i++)await System.Threading.Tasks.Task.Delay(25);
            }
            Console.WriteLine("通过 多层目录和筛选保留点文件与点目录，只隐藏设置了隐藏属性的项");
            changes.IsExpanded=true;
            Check.Snapshot(panel.Window,"Files");
            var item=changes.Items.OfType<TreeViewItem>().Single(x=>(string)x.Tag==source);
            item.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(Root),0,System.Windows.Input.Key.Enter){RoutedEvent=UIElement.KeyDownEvent});
            for(int i=0;i<160 && !Btn("CopyCode").IsEnabled;i++)await System.Threading.Tasks.Task.Delay(25);
            if(!SourceText.Text.Contains("今日计划") || !selectedTab.Changes || SourceText.SyntaxHighlighting==null)throw new Exception("无法显示文件更改 "+SourceText.Text);
            Check.Snapshot(panel.Window,"FileChanges");
            await CheckRevertPrompt(panel,false,"未暂存的修改","FileRevertConfirm");
            string oldDiff=SourceText.Text;
            Btn("CodeChanges").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!Get<Border>("FileLoading").IsVisible || SourceText.Text!=oldDiff)throw new Exception("切换时未保留旧内容或缺少浅色遮罩");
            Check.CaptureElement(Get<Grid>("DocumentArea"),"FileLoading",1);
            for(int i=0;i<160 && Get<Border>("FileLoading").IsVisible;i++)await System.Threading.Tasks.Task.Delay(25);
            if(Get<Border>("FileLoading").IsVisible || SourceText.Text!=after)throw new Exception("切换到源文件后遮罩未关闭");
            Console.WriteLine("通过 差异切换只遮罩文件内容区域");
            var selected=group.Items.OfType<TreeViewItem>().Single(x=>caption(x)=="ProcessModule.vue");
            selected.IsSelected=true;
            panel.Window.UpdateLayout();
            if(activeGuide!=group)throw new Exception("未标识所选文件父级");
            Check.Snapshot(panel.Window,"FileCode");
            var editor=SourceText;
            var visual=editor.TextArea.TextView;
            if(Math.Abs(visual.DefaultLineHeight-19)>.55 || Math.Abs(visual.VisualLines[1].VisualTop-visual.VisualLines[0].VisualTop-19)>.55)
                throw new Exception("代码行距不是 19 像素");
            if(editor.IsReadOnly || editor.Background.ToString()!="#FF202020" || InlinePrompt.Active)
                throw new Exception("源文件未在原位编辑");
            var userEdit=after.Replace("今日计划","今天的任务");
            editor.Document.Replace(after.IndexOf("今日计划"),4,"今天的任务");
            if(selectedTab.UnsavedDot.Visibility!=Visibility.Visible || tree.Items[1]!=unsavedGroup || !unsavedGroup.IsExpanded || !unsaved.ContainsKey(source) ||
                unsavedGroup.Items.Count!=1 || !fileDots[source].All(x=>x.Visibility==Visibility.Visible))
                throw new Exception("未保存文件或圆点缺失");
            Check.Snapshot(panel.Window,"FileEdit");
            selectedTab.Changes=true;await LoadFile(selectedTab,false);
            if(Btn("RevertSource").Visibility==Visibility.Visible)throw new Exception("未保存编辑仍允许回退");
            await CheckRevertPrompt(panel,false,null);
            selectedTab.Changes=false;await LoadFile(selectedTab,false);
            if(editor.Text!=userEdit || !unsaved.ContainsKey(source))throw new Exception("查看更改时未保存编辑丢失");
            EditorShortcut(editor,System.Windows.Input.Key.Z,System.Windows.Input.ModifierKeys.Control);
            if(selectedTab.UnsavedDot.Visibility!=Visibility.Collapsed || unsaved.Any() || editor.Text!=after)throw new Exception("撤销未清除圆点");
            EditorShortcut(editor,System.Windows.Input.Key.Z,System.Windows.Input.ModifierKeys.Control|System.Windows.Input.ModifierKeys.Shift);
            if(editor.Text!=userEdit)throw new Exception("重做异常");
            EditorShortcut(editor,System.Windows.Input.Key.Z,System.Windows.Input.ModifierKeys.Alt);
            if(!editor.WordWrap)throw new Exception("自动换行未开启");
            EditorShortcut(editor,System.Windows.Input.Key.Z,System.Windows.Input.ModifierKeys.Alt);
            var browser=selectedTab;
            browser.Path=Path.Combine(Path.GetDirectoryName(source),"useTasks.ts");browser.Rename("useTasks.ts");
            await LoadFile(browser,false);
            if(browser.UnsavedDot.Visibility!=Visibility.Collapsed || unsaved.Count!=1)throw new Exception("当前文件干净时页签仍有圆点");
            editor.Document.Insert(0,"export const test = 1;");
            if(unsaved.Count!=2 || unsavedGroup.Items.Count!=2 || File.ReadAllText(source)!=after)throw new Exception("切换时丢失未保存文件或自动保存");
            var cancelClose=panel.Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                try
                {
                    Check.Snapshot(panel.Window,"UnsavedClose");
                    foreach(var id in new[]{"DiscardFiles","Dismiss","Confirm"})
                    {
                        var button=(Button)panel.Window.FindName(id);
                        foreach(var name in new[]{"over","focusRing"})
                        {
                            var layer=(Border)button.Template.FindName(name,button);
                            if(layer==null || layer.RenderSize!=button.RenderSize || layer.CornerRadius.TopLeft!=6 ||
                                Math.Abs(button.ActualHeight-32)>1 || button.ActualWidth<67)
                                throw new Exception("弹窗按钮状态层与圆角边缘不一致 "+id);
                        }
                    }
                }
                finally{((Button)panel.Window.FindName("Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            }));
            CloseTab(browser);
            await cancelClose;
            if(browser.UnsavedDot.Visibility!=Visibility.Visible || !sideTabs.Contains(browser) || unsaved.Count!=2)throw new Exception("取消关闭丢失编辑");
            editor.Undo();
            var pending=unsavedGroup.Items.OfType<TreeViewItem>().Single(x=>(string)x.Tag==source);
            pending.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(Root),0,System.Windows.Input.Key.Enter){RoutedEvent=UIElement.KeyDownEvent});
            if(unsaved.Count!=1 || editor.Text!=userEdit)throw new Exception("切回文件时编辑状态异常");
            EditorShortcut(editor,System.Windows.Input.Key.S,System.Windows.Input.ModifierKeys.Control);
            for(int i=0;i<160 && activeSource.Saving;i++)await System.Threading.Tasks.Task.Delay(25);
            if(browser.UnsavedDot.Visibility!=Visibility.Collapsed || unsaved.Count!=0 || File.ReadAllText(source)!=userEdit || editor.IsReadOnly)throw new Exception("保存文件失败");
            editor.Undo();
            if(!unsaved.ContainsKey(source) || editor.Text!=after)throw new Exception("保存后无法撤销");
            if(!await SaveSource(activeSource))throw new Exception("撤销后保存失败");
            Console.WriteLine("通过 原位编辑、跨文件切换、未保存列表与圆点、取消关闭、保存、撤销、重做、自动换行");
            browser.Path=Path.Combine(repo,"index.html");browser.Rename("index.html");
            await LoadFile(browser,false);
            editor.Document.Insert(editor.Document.TextLength,"\n");
            panel.Window.UpdateLayout();
            Check.CaptureElement(Get<DockPanel>("CodePage"),"MarkupPreview",1);
            Check.CaptureElement(browser.Header,"TabDirty",2);
            editor.Undo();
            var large=Path.Combine(repo,"export.log");
            File.WriteAllText(large,String.Concat(Enumerable.Repeat("2026-12-26   INFO    工作区文件索引已更新\n",60000)));
            browser.Path=large;browser.Rename("export.log");
            await LoadFile(browser,false);
            if(!editor.IsReadOnly || !Get<TextBlock>("RevisionHint").Text.Contains("只读") || !Btn("ExternalEditor").IsVisible)
                throw new Exception("大文件只读提示缺失");
            Check.Snapshot(panel.Window,"LargeFile");
            File.Delete(large);
            browser.Path=source;browser.Rename("ProcessModule.vue");
            await LoadFile(browser);
            Console.WriteLine("通过 大文件只读提示和外部打开入口");
            var tools=Get<DockPanel>("CodeTools");
            foreach(int width in new[]{540,426,385,308})
            {
                tools.Width=width;
                panel.Window.UpdateLayout();
                await System.Threading.Tasks.Task.Delay(55);
                Check.CaptureElement(tools,"Toolbar"+width);
                if(!Get<TextBlock>("SourcePath").Text.EndsWith("ProcessModule.vue"))throw new Exception("文件名被提前截断 "+width);
                if(!Btn("OpenTreeEditor").IsVisible || !Btn("TreeEditorMenu").IsVisible || width<500 && !Btn("CodeMore").IsVisible)
                    throw new Exception("工具未按宽度收纳 "+width);
            }
            tools.Width=double.NaN;panel.Window.UpdateLayout();
            Console.WriteLine("通过 文件名优先展示、逐级折叠工具和父目录层级线");
            foreach(string sample in new[]{source,"readme.txt","picture.png","config.json"})
                Console.WriteLine(Path.GetExtension(sample)+" 关联 "+FileApp.Default(sample).Name);
            EditorShortcut(editor,System.Windows.Input.Key.F,System.Windows.Input.ModifierKeys.Control);
            if(fileSearchPanel.IsClosed)throw new Exception("查找面板未打开");
            var find=Check.Visuals<TextBox>(Get<Border>("FindLayer")).First();
            find.Clear();
            await System.Threading.Tasks.Task.Delay(200);
            Check.CaptureElement(Get<DockPanel>("CodePage"),"FindEmpty",1);
            Check.CaptureElement(Get<Border>("FindLayer"),"FindBar",1);
            find.SelectAll();find.SelectedText="item";find.CaretIndex=find.Text.Length;
            await System.Threading.Tasks.Task.Delay(220);
            if(!editor.SelectedText.Equals("item",StringComparison.OrdinalIgnoreCase) || editor.CaretOffset!=editor.SelectionStart+4 || find.CaretIndex!=4)
                throw new Exception("查找未定位匹配项 "+editor.SelectionStart+" / "+editor.SelectionLength+" / "+editor.CaretOffset+" / "+find.CaretIndex+" / "+find.Text);
            int firstMatch=editor.SelectionStart;
            fileSearchPanel.Move(1);
            if(editor.SelectionStart==firstMatch)throw new Exception("查找未切换到下一项");
            fileSearchPanel.Move(-1);
            if(editor.SelectionStart!=firstMatch)throw new Exception("查找未返回上一项");
            Check.CaptureElement(Get<DockPanel>("CodePage"),"EditorFind",1);
            Check.CaptureElement(Get<Border>("FindLayer"),"FindResult",1);
            fileSearchPanel.Open(true);panel.Window.UpdateLayout();
            var findLayer=Get<Border>("FindLayer");
            var replaceBox=Check.Visuals<TextBox>(findLayer).Last();
            var keepButton=Check.Visuals<Button>(findLayer).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("保留大小写"));
            var ab=(System.Windows.Shapes.Path)keepButton.Content;
            var abBounds=ab.Data.Bounds;
            double abCenter=ab.TranslatePoint(new Point(0,abBounds.Top+abBounds.Height/2),findLayer).Y;
            double inputCenter=replaceBox.TranslatePoint(new Point(0,replaceBox.ActualHeight/2),findLayer).Y;
            if(Math.Abs(abCenter-inputCenter)>.51)throw new Exception("替换框 AB 与输入框中心偏移 "+abCenter+" / "+inputCenter);
            Console.WriteLine("通过 替换框 AB 字形垂直居中，偏差 "+Math.Abs(abCenter-inputCenter).ToString("0.##"));
            Check.CaptureElement(Get<Border>("FindLayer"),"ReplacePanel",1);
            fileSearchPanel.Close();
            int wordAt=editor.Text.IndexOf("computed",StringComparison.Ordinal);
            editor.Select(wordAt+2,0);fileSearchPanel.Open();
            if(find.SelectedText!="computed" || editor.SelectionStart!=wordAt || editor.CaretOffset!=wordAt+8)
                throw new Exception("Ctrl+F 没有正确定位当前光标所在的词");
            fileSearchPanel.Close();
            Console.WriteLine("通过 查找光标位置、选词、前后切换与替换栏");
            var fileArrow=Btn("CodeMenu");
            var treeArrow=Btn("TreeEditorMenu");
            if(fileArrow.Style!=treeArrow.Style || fileArrow.ActualWidth!=treeArrow.ActualWidth || fileArrow.ActualHeight!=treeArrow.ActualHeight)
                throw new Exception("打开文件与工作区菜单箭头样式不一致");
            var menu=CodeApplications(source);
            DropMenu.Toggle(menu);
            await System.Threading.Tasks.Task.Delay(240);
            var openColor=fileArrow.Background.ToString();
            if(openColor!="#FFF2F2F2")throw new Exception("文件菜单展开时没有高亮 "+openColor+" / "+menu.IsOpen+" / "+fileArrow.IsVisible);
            if(menu.Items.OfType<MenuItem>().Any(appRow=>appRow.HasItems))throw new Exception("文件菜单不应嵌套工作区入口");
            var editorStart=EditorStart(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName,EditorFolder());
            if(editorStart.UseShellExecute || editorStart.Arguments!="\""+repo+"\"" || editorStart.WorkingDirectory!=repo)
                throw new Exception("未使用实际工作区根目录");
            Check.CaptureElement(menu,"FileApps");
            Check.CaptureElement(tools,"CodeMenuTools");menu.IsOpen=false;
            LaunchTreeEditor(true);
            await System.Threading.Tasks.Task.Delay(170);
            var actualEditors=Btn("TreeEditorMenu").ContextMenu;
            if(treeArrow.Background.ToString()!=openColor || fileArrow.Background.ToString()==openColor)
                throw new Exception("工作区菜单展开状态与文件菜单不一致");
            if(actualEditors==null || !actualEditors.IsOpen || !actualEditors.Items.OfType<MenuItem>().All(appChoice=>Equals(appChoice.ToolTip,repo)))
                throw new Exception("独立工作区菜单未展开");
            Check.CaptureElement(actualEditors,"WorkspaceEditors",1.5);
            Check.CaptureElement(tools,"WorkspaceOpenTools",1.25);
            actualEditors.IsOpen=false;
            Console.WriteLine("通过 当前文件与工作区独立打开，编辑器只接收工作区根目录参数");
            browser.Changes=true;await LoadFile(browser,false);
            var onError=ErrorHandler;
            Exception rejection=null;
            ErrorHandler=(title,error)=>rejection=error;
            try
            {
                // 只操作本次文件浏览器用例创建的临时仓库，模拟确认框打开期间文件和暂存区分别变化。
                await CheckRevertPrompt(panel,true,"未暂存的修改",during:()=>File.AppendAllText(source,"\n外部编辑"));
                if(!(rejection is IOException) || !File.ReadAllText(source).EndsWith("外部编辑"))
                    throw new Exception("确认后未核对磁盘版本");
                File.WriteAllText(source,after,new System.Text.UTF8Encoding(true));
                await LoadFile(browser,false);
                rejection=null;
                await CheckRevertPrompt(panel,true,"未暂存的修改",during:()=>Worktrees.Git(repo,"add","--",source));
                if(!(rejection is IOException) || File.ReadAllText(source)!=after)
                    throw new Exception("确认后未核对暂存区版本");
            }
            finally{ErrorHandler=onError;}
            File.AppendAllText(source,"\n额外修改");
            await LoadFile(browser,false);
            await CheckRevertPrompt(panel,true,"已暂存的内容会保留");
            if(File.ReadAllText(source).Replace("\r\n","\n")!=after)throw new Exception("回退未暂存修改时未保留暂存版本");
            browser.Changes=true;await LoadFile(browser,false);
            await CheckRevertPrompt(panel,false,"已暂存的修改会丢失","FileRevertStaged");
            await CheckRevertPrompt(panel,true,"工作区和暂存区");
            if(ChangedPaths(repo).Length!=1 || !File.ReadAllText(source).Contains("任务列表"))throw new Exception("文件回退范围不正确");
            browser.Path=added;browser.Changes=true;await LoadFile(browser,false);
            await CheckRevertPrompt(panel,false,"备份这个新增文件","FileRevertAdded");
            Worktrees.Git(repo,"add","--",added);
            await LoadFile(browser,false);
            await CheckRevertPrompt(panel,false,"取消暂存");
            var backup=FileRevision.Read(repo,added,true).Revert(Path.Combine(repo,".git","test-backups"));
            if(File.Exists(added) || File.ReadAllText(backup)!="示例++" || ChangedPaths(repo).Length!=0)throw new Exception("新增文件备份或回退异常");
            File.Delete(source);
            browser.Path=source;browser.Changes=true;await LoadFile(browser,false);
            await CheckRevertPrompt(panel,true,"恢复已删除的文件");
            if(!File.Exists(source))throw new Exception("未恢复已删除文件");
            Console.WriteLine("通过 文件回退二次确认、取消无写盘、未保存保护、版本复核和暂存范围");
            var samples=new Dictionary<string,string>
            {
                {"TaskPreview.vue","<template>\n  <div v-loading=\"loading\" ref=\"tableRef\" class=\"task-table\">\n    <vxe-table\n      ref=\"tableRef\"\n      border=\"full\"\n      show-overflow=\"ellipsis\"\n      :height=\"height\"\n      :columns=\"columns\"\n      :checkbox-config=\"checkboxConfig\"\n      @checkbox-change=\"handleCheckChange\"\n    />\n  </div>\n</template>\n\n<script setup lang=\"ts\">\nconst props = defineProps({\n  isSummaryMode: {\n    type: Boolean,\n    default: false,\n  },\n  columns: {\n    type: Array,\n    default: () => [],\n  },\n  params: Object,\n  queryParams: Object,\n  config: {\n    type: Object,\n    default: () => ({}),\n  },\n  // 是否需要显示日期\n  showDate: {\n    type: Boolean,\n    default: true,\n  },\n  syncStatus: String,\n  getSyncStatus: Function,\n  getTitle: {\n    type: Function,\n    default: () => '',\n  },\n})\n</script>\n"},
                {"TaskPreview.ts","interface Task {\n  title: string\n  done: boolean\n  tags?: string[]\n}\n\n// 筛选未完成的任务\nexport function activeTasks(tasks: Task[]): string[] {\n  const result = tasks.filter(task => !task.done)\n  return result.map(({ title }) => title.trim())\n}\n\nconst tasks: Task[] = [\n  { title: '检查文件', done: false },\n  { title: '保存修改', done: true },\n]\nconsole.log(activeTasks(tasks))\n"},
                {"TaskPreview.json","{\n  \"name\": \"task-center\",\n  \"enabled\": true,\n  \"maxItems\": 25,\n  \"tasks\": [\n    { \"id\": 1, \"title\": \"检查文件\", \"done\": false },\n    { \"id\": 2, \"title\": \"保存修改\", \"done\": true }\n  ],\n  \"options\": null\n}\n"},
                {"TaskPreview.css","/* 任务列表 */\n.task-list {\n  display: grid;\n  grid-template-columns: 1fr auto;\n  gap: 12px;\n  color: #35485b;\n}\n\n.task-list > button:hover {\n  background: rgba(0, 128, 255, .1);\n}\n"},
                {"TaskPreview.md","# 编辑器预览\n\n使用 **任务中心** 查看文件。\n\n- 工作区目录\n- 未保存的文件\n- `Ctrl+S` 保存本次修改\n\n[查看文档](./guide.md)\n\n```ts\nconst done = false\n```\n"},
                {"TaskPreview.txt","工作区检查记录\n  2026-12-26    文件读取正常\n  A-101         更新任务列表（已完成）\n  B-203         请核对示例内容\n\nBrackets: { [Task] }, (status) => false.\n无格式内容应保持相同的前景色。\n"},
            };
            browser.Tree=false;TreeLayout();
            foreach(var sample in samples)
            {
                browser.Path=Path.Combine(repo,sample.Key);
                File.WriteAllText(browser.Path,sample.Value);
                browser.Rename(sample.Key);
                await LoadFile(browser,false);
                await System.Threading.Tasks.Task.Delay(90);
                panel.Window.UpdateLayout();
                Check.CaptureElement(Get<DockPanel>("CodePage"),"Editor-"+Path.GetExtension(sample.Key).TrimStart('.'),1);
                if(editor.Text!=sample.Value)throw new Exception("示例显示内容异常 "+sample.Key);
            }
            foreach(bool svg in new[]{true,false})
            {
                if(svg)
                {
                    var example=Path.Combine(repo,"TaskPreview.ts");
                    browser.Path=example;browser.Rename("TaskPreview.ts");
                    await LoadFile(browser,false);
                    var originalText=editor.Text;
                    editor.Select(0,0);
                    fileSearchPanel.Open(true);
                    var findHost=Get<Border>("FindLayer");
                    var scopeButton=Check.Visuals<Button>(findHost).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("在选区中查找"));
                    var term=Check.Visuals<TextBox>(findHost).First();
                    var replacement=Check.Visuals<TextBox>(findHost).Last();
                    term.Text="t";
                    await Task.Delay(200);
                    editor.Select(0,0);
                    if(scopeButton.IsEnabled)throw new Exception("无选区时范围按钮仍然可用");
                    int begin=editor.Document.GetLineByNumber(14).Offset+2;
                    editor.Select(begin,editor.Document.GetLineByNumber(15).Offset+2-begin);
                    scopeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    panel.Window.UpdateLayout();
                    Func<string,bool> counter=value=>Check.Visuals<TextBlock>(findHost).Any(el=>el.Text.EndsWith(" of "+value));
                    if(!counter("5"))throw new Exception("打开查找后重选两行未得到 VS Code 的 5 项匹配");
                    Check.CaptureElement(Get<DockPanel>("CodePage"),"FindInSelection",1);
                    for(int n=0;n<7;n++)fileSearchPanel.Move(1);
                    if(editor.TextArea.Caret.Line<14 || editor.TextArea.Caret.Line>15)throw new Exception("跳出选区");
                    replacement.Text="XYZ";
                    Check.Visuals<Button>(findHost).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("全部替换")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(editor.Text.Split(new[]{"XYZ"},StringSplitOptions.None).Length!=6)throw new Exception("选区替换范围异常");
                    int occurrences=editor.Text.Length;
                    term.Text="XYZ";await Task.Delay(180);
                    if(!counter("5"))throw new Exception("替换后未保持动态范围 "+occurrences);
                    editor.Undo();term.Text="t";await Task.Delay(180);
                    if(originalText!=editor.Text || !counter("5"))throw new Exception("撤销后范围丢失");
                    EditorShortcut(editor,Key.L,System.Windows.Input.ModifierKeys.Alt);
                    if(!counter("38"))throw new Exception("关闭选区未恢复 38 项全文匹配");
                    fileSearchPanel.Close();
                    Console.WriteLine("通过 VS Code 示例选区查找 38→5→38、限定替换和撤销");
                    SearchMode(true);
                    var filter=Get<TextBox>("TreeFilter");
                    filter.Text="neverMatch";filter.Text="activeTasks";
                    for(int n=0;n<200 && tree.Items.Count==0;n++)await Task.Delay(25);
                    var searchRow=tree.Items.OfType<TreeViewItem>().SelectMany(node=>node.Items.OfType<TreeViewItem>()).Select(node=>node.Tag as SearchLine)
                        .FirstOrDefault(hit=>hit!=null && hit.Path==example && hit.Line==17);
                    if(searchRow==null)throw new Exception("未找到跨文件内容匹配");
                    panel.Window.UpdateLayout();
                    if(Get<TextBlock>("TreeBranch").Text!=Worktrees.Git(repo,"branch","--show-current"))
                        throw new Exception("文件树未显示检出的实际分支");
                    Check.CaptureElement(Get<Border>("ProjectTree"),"WorkspaceSearch",1.5);
                    await OpenSearchResult(browser,searchRow);
                    if(editor.SelectedText!="activeTasks" || editor.TextArea.Caret.Line!=17)throw new Exception("点击内容搜索结果未定位至行");
                    editor.Document.Insert(0,"// unsavedNeedle\n");
                    filter.Text="unsavedNeedle";
                    await Task.Delay(480);
                    if(tree.Items.Count!=1)throw new Exception("搜索未包含未保存的编辑器内容");
                    editor.Undo();
                    tree.Items.Clear();
                    for(int n=0;n<900;n++)tree.Items.Add(TreeEntry("File"+n+".ts"));
                    panel.Window.UpdateLayout();await Task.Delay(150);
                    var bar=Check.Visuals<ScrollBar>(tree).First(b=>b.IsVisible && b.Orientation==Orientation.Vertical);
                    var viewer=Check.Visuals<ScrollViewer>(tree).First();
                    double handle=bar.Track.Thumb.ActualHeight;
                    Console.WriteLine("滚动条 轨道 "+bar.Track.ActualHeight+" 范围 "+bar.Maximum+" 视口 "+bar.ViewportSize+" 滑块视口 "+bar.Track.ViewportSize);
                    if(handle<40 || handle>44)throw new Exception("长文件树的滑块高度异常 "+handle);
                    viewer.ScrollToEnd();await Task.Delay(120);
                    if(Math.Abs(viewer.VerticalOffset-viewer.ScrollableHeight)>1)throw new Exception("长文件树无法滚到底部");
                    Console.WriteLine("通过 900 项文件树滑块高度 "+handle+"，可滚到底部");
                    SearchMode(false);browser.Tree=false;TreeLayout();
                    Console.WriteLine("通过 工作区内容搜索分组、快速切换与定位");
                    string localIcon=Environment.GetEnvironmentVariable("TASKCENTER_SVG_SAMPLE");
                    if(!String.IsNullOrEmpty(localIcon))
                    {
                        var iconPath=Path.Combine(repo,"addFavorite.svg");
                        File.Copy(localIcon,iconPath);
                        browser.Path=iconPath;browser.Rename("addFavorite.svg");
                        var cold=System.Diagnostics.Stopwatch.StartNew();
                        await LoadFile(browser,false);
                        for(int n=0;n<180 && !previewReady;n++)await Task.Delay(50);
                        if(!previewReady)throw new Exception("首次 SVG 加载失败");
                        Console.WriteLine("通过 SVG 首次打开 "+cold.ElapsedMilliseconds+" 毫秒");
                        for(int n=0;n<6;n++)
                        {
                            await Task.Delay(45+n*17);
                            ToggleDocumentPreview();ToggleDocumentPreview();
                        }
                        for(int n=0;n<180 && !previewReady;n++)await Task.Delay(50);
                        if(!PreviewVisible || !previewReady || await previewBrowser.CoreWebView2.ExecuteScriptAsync("document.images[0].naturalWidth>0")!="true")
                            throw new Exception("快速切换后未显示预览");
                        Console.WriteLine("通过 addFavorite.svg 连续切换、解码与显示");
                        var warmBrowser=previewBrowser;
                        string secondPath=Path.Combine(repo,"switch.svg");
                        File.WriteAllText(secondPath,"<svg xmlns='http://www.w3.org/2000/svg' width='37' height='37'><rect width='20' height='20'/></svg>");
                        var watch=System.Diagnostics.Stopwatch.StartNew();
                        for(int n=0;n<8;n++)
                        {
                            browser.Path=n%2==0?secondPath:iconPath;
                            var read=LoadFile(browser,false);
                            if(Get<Border>("FileLoading").IsVisible)throw new Exception("切换 SVG 闪烁加载遮罩");
                            await read;
                            for(int tick=0;tick<180 && !previewReady;tick++)await Task.Delay(5);
                            string width=await previewBrowser.CoreWebView2.ExecuteScriptAsync("document.images[0].naturalWidth");
                            if(!previewReady || previewBrowser!=warmBrowser || width!=(n%2==0?"37":"24"))throw new Exception("SVG 复用或内容异常 "+width);
                        }
                        Console.WriteLine("通过 8 次跨 SVG 切换复用同一控件，平均 "+(watch.ElapsedMilliseconds/8)+" 毫秒");
                    }
                }
                browser.Path=Path.Combine(repo,svg?"test.svg":"README.md");
                if(svg)File.WriteAllText(browser.Path,"<svg xmlns='http://www.w3.org/2000/svg'\n     width='16' height='16' viewBox='0 0 16 16'>\n  <circle cx='8' cy='8' r='6' fill='#0077cc'/>\n</svg>");
                browser.Rename(Path.GetFileName(browser.Path));
                await LoadFile(browser,false);
                panel.Window.UpdateLayout();
                bool loaded=false;
                for(int i=0;i<120 && PreviewVisible;i++)
                {
                    await System.Threading.Tasks.Task.Delay(100);
                    if(previewBrowser==null || previewBrowser.CoreWebView2==null)continue;
                    string ready=svg?"document.images.length===1 && document.images[0].naturalWidth===16 && typeof fit==='function'":"document.querySelector('h1')?.textContent==='工作区示例'";
                    if(await previewBrowser.CoreWebView2.ExecuteScriptAsync(ready)=="true"){loaded=true;break;}
                }
                if(!loaded)
                {
                    string state=previewBrowser==null?"控件不可见":previewBrowser.CoreWebView2==null?"尚未初始化":
                        await previewBrowser.CoreWebView2.ExecuteScriptAsync("[location.protocol,document.readyState,document.images.length,document.images[0]?.naturalWidth,typeof fit]");
                    throw new Exception("未加载预览 "+state+" "+browser.Path);
                }
                if(!svg)
                {
                    const string verify=@"(()=>{
                        const $=s=>document.querySelector(s),badge=$('td .md-check'),done=$('input:checked');
                        return badge && badge.textContent==='✅' && done && done.disabled &&
                            getComputedStyle(badge).backgroundColor==='rgb(18, 148, 120)' &&
                            getComputedStyle(done).backgroundImage.includes('data:image/svg+xml') &&
                            $('.md-code-tools button')?.title==='复制代码' && !document.querySelector('pre button') && document.querySelectorAll('pre code span').length>=4 &&
                            $('pre code').textContent.includes('items.filter(row => row.passed)') && document.body.scrollWidth<=innerWidth;
                    })()";
                    if(await previewBrowser.CoreWebView2.ExecuteScriptAsync(verify)!="true")
                        throw new Exception("Markdown 文件预览图标、清单、代码语言或宽度异常");
                    var snapshots=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots");
                    Directory.CreateDirectory(snapshots);
                    using(var output=File.Create(Path.Combine(snapshots,"MarkdownFile.png")))
                        await previewBrowser.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,output);
                }
                if(svg)
                {
                    string script=@"(()=>{
                      const scene=document.querySelector('#scene'),p=document.querySelector('main'),initial=scene.style.transform;
                      p.dispatchEvent(new WheelEvent('wheel',{deltaY:-120,clientX:100,clientY:100}));
                      const zoom=new DOMMatrix(scene.style.transform);
                      p.setPointerCapture=()=>{};
                      p.onpointerdown({button:0,clientX:10,clientY:30});
                      p.onpointermove({clientX:68,clientY:12});p.onpointerup();
                      const drag=new DOMMatrix(scene.style.transform);
                      p.ondblclick();
                      return zoom.a>1 && Math.abs(drag.e-zoom.e-58)<.01 && Math.abs(drag.f-zoom.f+18)<.01 && initial===scene.style.transform;
                    })()";
                    if(await previewBrowser.CoreWebView2.ExecuteScriptAsync(script)!="true")throw new Exception("SVG 缩放拖动复位不正确");
                }
                var toggle=Btn("PreviewToggle");
                var split=Btn("PreviewSplit");
                var area=Get<Grid>("DocumentArea");
                var actions=Get<StackPanel>("PreviewActions");
                Func<string,bool> modeIcon=name=>Get<System.Windows.Shapes.Path>("PreviewMark").Data.ToString()==FindIcons.Get(name).ToString();
                if(!area.IsAncestorOf(toggle) || toggle.Opacity!=0)throw new Exception("预览图标未在预览区按悬停显示");
                toggle.Opacity=split.Opacity=1;
                area.UpdateLayout();
                var point=toggle.TranslatePoint(new Point(),area);
                if(Math.Abs(point.Y-9)>1 || Math.Abs(area.ActualWidth-point.X-(svg?65:39))>1 ||
                    toggle.ActualWidth!=22 || toggle.ActualHeight!=22 || !modeIcon("show-source") ||
                    (split.Visibility==Visibility.Visible)!=svg)throw new Exception("预览图标尺寸、位置或查看源码状态异常 "+point);
                if(svg)
                {
                    var right=split.TranslatePoint(new Point(),area);
                    if(Math.Abs(right.X-point.X-26)>1 || Math.Abs(right.Y-point.Y)>1 || split.ActualWidth!=22 ||
                        Get<System.Windows.Shapes.Path>("SplitMark").Data.ToString()!=FindIcons.Get("open-preview").ToString())
                        throw new Exception("侧边栏预览没有固定在最右侧");
                    var core=previewBrowser.CoreWebView2;
                    string checkTools=@"(()=>{
                        const b=[...document.querySelectorAll('nav button')];
                        if(b.length!==8 || b.some(el=>el.offsetWidth!==22 || el.offsetHeight!==22 || getComputedStyle(el).borderRadius!=='4px'))return false;
                        b[2].click();b[7].click();
                        const r=document.querySelector('#frame').getBoundingClientRect();
                        if(Math.abs(r.width-16)>1 || Math.abs(r.height-16)>1 || !b[2].disabled)return false;
                        b[0].click();
                        if(Math.abs(document.querySelector('#frame').offsetWidth-20)>1)return false;
                        b[7].click();b[3].click();b[4].click();
                        return document.querySelector('#frame').hidden && document.body.className==='dark';
                    })()";
                    if(await core.ExecuteScriptAsync(checkTools)!="true")throw new Exception("SVG 左侧工具、缩放或边界框显示不正确");
                    for(int i=0;i<30 && (string)actions.Tag!="Dark";i++)await Task.Delay(25);
                    if((string)actions.Tag!="Dark")throw new Exception("深色画布的按钮未适配");
                    await core.ExecuteScriptAsync("document.querySelectorAll('[data-bg]')[2].click()");
                    for(int i=0;i<30 && (string)actions.Tag!="Light";i++)await Task.Delay(25);
                    if((string)actions.Tag!="Light")throw new Exception("浅色画布的按钮未适配");
                    Check.CaptureElement(actions,"SvgPreviewActions",4);
                    split.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    area.UpdateLayout();
                    if(!SplitVisible || !modeIcon("show-source") || split.Visibility!=Visibility.Collapsed || actions.ActualWidth!=22 ||
                        Math.Abs(area.ActualWidth-toggle.TranslatePoint(new Point(),area).X-39)>1 || core!=previewBrowser.CoreWebView2)
                        throw new Exception("从预览进入分栏应复用预览且仅保留最右侧查看源码");
                    Check.CaptureElement(actions,"SvgSplitActions",4);
                    Console.WriteLine("通过 SVG 预览进入分栏、单按钮返回源码、工具栏、1:1、边界框及深浅色切换");
                }
                Check.CaptureElement(toggle,"ShowSource",2);
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                area.UpdateLayout();
                if(SplitVisible || !modeIcon("preview") || (split.Visibility==Visibility.Visible)!=svg)
                    throw new Exception("没有返回单栏源码状态");
                if(svg)Check.CaptureElement(actions,"SvgSourceActions",4);
                Check.CaptureElement(toggle,"ShowPreview",2);
                toggle.ClearValue(UIElement.OpacityProperty);
                split.ClearValue(UIElement.OpacityProperty);
                if(PreviewVisible || editor.Text!=File.ReadAllText(browser.Path))throw new Exception("切换源码失败");
                if(svg)
                {
                    PreviewShortcut(Key.K,System.Windows.Input.ModifierKeys.Control);
                    PreviewShortcut(Key.V,System.Windows.Input.ModifierKeys.None);
                    for(int n=0;n<150 && !previewReady;n++)await Task.Delay(60);
                    if(!SplitVisible || !previewReady || !editor.IsVisible || editor.IsReadOnly)throw new Exception("SVG 分栏失败");
                    var live=previewBrowser.CoreWebView2;
                    await live.ExecuteScriptAsync("document.querySelector('#plus').click();window.oldZoom=k;");
                    var edited=editor.Text.Replace("#0077cc","#EF5134");
                    editor.Document.Replace(0,editor.Text.Length,edited);
                    if(!await SaveSource(activeSource))throw new Exception("SVG 分栏保存失败");
                    string updated="atob(document.images[0].src.split(',')[1]).includes('#EF5134') && k===oldZoom && document.images[0].naturalWidth===16";
                    bool refreshed=false;
                    for(int n=0;n<60 && !refreshed;n++){await Task.Delay(50);refreshed=await live.ExecuteScriptAsync(updated)=="true";}
                    if(!refreshed || !File.ReadAllText(browser.Path).Contains("#EF5134"))throw new Exception("保存未刷新右侧 SVG 或丢失缩放");
                    Check.CaptureElement(Get<Grid>("DocumentArea"),"SvgSplit",1);
                    if(split.Visibility!=Visibility.Collapsed || !modeIcon("show-source"))throw new Exception("快捷键分栏状态不正确");
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(PreviewVisible || SplitVisible || editor.Text!=edited)throw new Exception("关闭分栏未保留源码");
                    Console.WriteLine("通过 SVG 分栏、Ctrl+K V、保存刷新与缩放保留");
                }
            }
            await CheckActivityRun();
            Console.WriteLine("通过 WebView2 实际加载 SVG 和 Markdown、滚轮缩放、拖动复位和源码切换");
            Console.WriteLine("通过 目录树、Git 更改、编辑保留编码、冲突保护、查找、外部应用和单文件回退");
        }
    }
    sealed partial class JiraBoard {
        async Task CheckSweepDialog(Workspace w)
        {
            var root=prefs.WorktreeRoot;
            if(SweepBlock(w,root,null)==null)throw new Exception("尚未开始处理的工作树不应被批量移除");
            w.Accepted=true;
            var locked=Worktrees.Plan(w.Repository,w.BaseRef,w.Scope,"APP-992");
            liveIssues[locked.Match]="执行中";
            try
            {
                var items=await System.Threading.Tasks.Task.Run(()=>WorkspaceSweep.Scan(w.WorktreeRoot,new[]{w,locked},
                    new string[0],x=>Root.Dispatcher.Invoke(()=>SweepBlock(x,root,null)),new Entry[0]));
                if(items.Length!=2 || items.Single(i=>i.Work==w).Blocked!=null || items.Single(i=>i.Work==locked).Blocked==null)
                    throw new Exception("可清理和保留项判断不符 "+String.Join("；",items.Select(x=>x.Work.Key+x.Blocked)));
                var win=InlinePrompt.Owner.Window;
                foreach(var action in new[]{"Dismiss","Confirm"})
                {
                    bool checkedDialog=false;
                    var answer=win.Dispatcher.InvokeAsync(()=>{
                        try
                        {
                            win.UpdateLayout();
                            var card=(Border)win.FindName("QuestionCard");
                            checkedDialog=InlinePrompt.Active && Equals(((Button)win.FindName("Confirm")).Content,"确认清理 1 个") &&
                                Check.Visuals<TextBlock>(card).Any(t=>t.Text.StartsWith("将保留"));
                            Check.CaptureElement(card,"WorkspaceCleanupConfirm",1.25);
                        }
                        finally{((Button)win.FindName(action)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                    },DispatcherPriority.Loaded);
                    if(ConfirmSweep(items)!=(action=="Confirm") || !checkedDialog || !Directory.Exists(w.Folder))
                        throw new Exception("清理确认弹窗未解释将保留的工作区或未等待确认");
                    await answer.Task;
                }
                w.NeedsLocalCheck=true;
                if(SweepBlock(w,root,null)==null)throw new Exception("复验期间未拦截工作区清理");
                Console.WriteLine("通过 工作区清理分类、活动保护、确认与取消、确认后重新核查");
            }
            finally{w.Accepted=false;w.NeedsLocalCheck=false;liveIssues.Remove(locked.Match);}
        }
        internal async Task CheckRemovedChat(string home)
        {
            // 只在本次测试新建的目录中模拟本地仓库和远端。每次恢复都通过真实的 Git 命令核对。
            var repo=Directory.CreateDirectory(Path.Combine(home,"source")).FullName;
            var origin=Path.Combine(home,"origin.git");
            Worktrees.Git(repo,"init","-b","base");
            Worktrees.Git(repo,"config","user.name","Demo");
            Worktrees.Git(repo,"config","user.email","test@example.invalid");
            File.WriteAllText(Path.Combine(repo,"demo.txt"),"demo");
            Worktrees.Git(repo,"add","demo.txt");
            Worktrees.Git(repo,"commit","-m","base");
            Worktrees.Git(home,"clone","--bare",repo,origin);
            Worktrees.Git(repo,"remote","add","origin",origin);
            Worktrees.Git(repo,"switch","-c","source-only");
            File.WriteAllText(Path.Combine(repo,"draft.txt"),"未暂存");
            Func<string> sourceState=()=>String.Join("\n",Worktrees.Git(repo,"symbolic-ref","HEAD"),Worktrees.Git(repo,"rev-parse","HEAD"),
                Worktrees.Git(repo,"ls-files","--stage"),Worktrees.Git(repo,"status","--porcelain"));
            string original=sourceState();
            var w=Worktrees.Plan(repo,"refs/heads/base","demo","APP-191");
            Worktrees.Create(w);
            w.AutoManaged=true;w.ThreadId=Guid.NewGuid().ToString();w.TurnId="first";
            book.All.Add(w);
            Worktrees.Git(repo,"worktree","remove","--",w.Folder);
            RecordRemoval(w,true);
            var entry=new Entry{Id=w.ThreadId,Turn=w.TurnId,Title=w.Key,Status="completed",Owned=true,DirectoryPath=w.Folder};
            var view=FindChat("thread:"+entry.Id,entry,w,null);
            current=view;workspace=w;
            if(Directory.Exists(w.Folder))throw new Exception("查看历史不应自动检出工作区");
            await view.CheckResumeSend();
            if(workspace!=w || w.Removed || w.AutoReleased || w.Checking || Worktrees.VerifyForUse(w)!=w.Branch)
                throw new Exception("自动清理后未恢复原分支");
            Console.WriteLine("通过 自动清理后发送消息，保留原会话编号、目录及任务分支，模拟服务收到续聊请求");
            Worktrees.Git(repo,"worktree","remove","--",w.Folder);
            RecordRemoval(w,false);
            if(!w.AutoReleased || prefs.Archived(entry.Id) || Directory.Exists(w.Folder))throw new Exception("移除工单目录后原对话不可用");
            await view.CheckResumeSend();
            if(w.Removed || w.AutoReleased || w.ThreadId!=entry.Id || sourceState()!=original || Worktrees.VerifyForUse(w)!=w.Branch)
                throw new Exception("移除后续聊时工作区、会话或源仓库不一致");
            Console.WriteLine("通过 手动移除工单工作树后续聊恢复目录，不切换源项目");
            await view.CheckAccountContinuation();
            Worktrees.Git(repo,"worktree","remove","--",w.Folder);
            Directory.CreateDirectory(w.Folder);
            string occupied=Path.Combine(w.Folder,"keep.txt");
            File.WriteAllText(occupied,"不要改动");
            await view.CheckResumeSend(true);
            if(File.ReadAllText(occupied)!="不要改动" || w.Checking || view.PreparingTree)throw new Exception("未保护占用目录");
            Console.WriteLine("通过 目标目录被其他文件占用时保留文件和草稿，并解除发送锁定");
            File.Delete(occupied);
            await view.CheckResumeSend();
            if(view.IssueWorkspace!=w || Worktrees.VerifyForUse(w)!=w.Branch)throw new Exception("无法接续已注销登记的空目录");
            Console.WriteLine("通过 登记状态滞后、空目录残留时可重试续聊");
            File.WriteAllText(Path.Combine(w.Folder,"follow.txt"),"保留本地提交");
            Worktrees.Git(w.Folder,"add","follow.txt");Worktrees.Git(w.Folder,"commit","-m","follow");
            string tip=Worktrees.Git(w.Folder,"rev-parse","HEAD");
            // 移走测试目录来模拟磁盘目录已丢失、Git 仍有登记的情况。保留全部测试文件以便排查。
            string old=Path.GetFullPath(w.Folder),moved=Path.GetFullPath(Path.Combine(home,"moved"));
            string root=Path.GetFullPath(home)+Path.DirectorySeparatorChar;
            if(!old.StartsWith(root,StringComparison.OrdinalIgnoreCase) || !moved.StartsWith(root,StringComparison.OrdinalIgnoreCase))
                throw new Exception("测试目录越界");
            Directory.Move(old,moved);
            await view.CheckResumeSend();
            if(workspace==w || !w.Removed || !w.AutoReleased || view.IssueWorkspace!=workspace || workspace.ThreadId!=entry.Id ||
               Worktrees.Git(workspace.Folder,"rev-parse","HEAD")!=tip || Worktrees.Git(repo,"rev-parse","refs/heads/"+w.Branch)!=tip ||
               !File.Exists(Path.Combine(moved,"follow.txt")) || sourceState()!=original)
                throw new Exception("残留登记续聊丢失原提交或影响了源项目");
            Console.WriteLine("通过 工作树目录已丢失但 Git 登记尚在时另建独立目录，保留本地提交和源项目状态");
        }

        internal async System.Threading.Tasks.Task CheckJiraCompletion(string repo)
        {
            var api=client;
            var prior=prefs.DevelopmentStatuses;
            var w=Worktrees.Plan(repo,"refs/heads/customer-b",api.Scope,"APP-991");
            Worktrees.Create(w);w.AutoManaged=true;book.All.Add(w);book.Save();
            await CheckSweepDialog(w);
            var open=new Ticket{Key=w.Key,Status="处理中",StatusId="1"};
            var done=new Ticket{Key=w.Key,Status="开发验收完成",StatusId="991"};
            try
            {
                prefs.DevelopmentStatuses=new Dictionary<string,Dictionary<string,string>>();
                ObserveCompletion(api,new Ticket{Key=w.Key,Status="关闭",Done=true});
                if(w.Checking || w.Removed)throw new Exception("没有明确设置完成状态时禁止清理");
                prefs.DevelopmentStatuses[api.Scope]=new Dictionary<string,string>{{"991",done.Status}};
                if(!CompletionKeys(api).Contains(w.Key))throw new Exception("未监控计划外的 Jira 工作区");
                const string occupied="此工作区仍有终端在使用。";
                RemovalFailed(w,occupied,true);
                var firstRemoval=failures.Single(n=>n.Work==w);
                firstRemoval.Draft="保留意见";
                Func<TaskNotice> jiraNotice=()=>new TaskNotice{Kind="cleanup",Target=w.Tag,Title=w.Key+" · Jira 已完成，工作区已保留"}.ForWorkspace(w);
                RecordFailure(jiraNotice(),occupied+" 请确认后再清理。",true);
                if(failures.Single(n=>n.Work==w)!=firstRemoval || firstRemoval.Draft!="保留意见")
                    throw new Exception("线上验收后 Jira 完成重复提示或丢失清理意见");
                DismissNotice(firstRemoval);
                RecordFailure(jiraNotice(),occupied+" 请确认后再清理。",true);
                if(failures.Any(n=>n.Work==w))throw new Exception("已关闭的线上清理通知被 Jira 同步重新打开");
                RemovalFailed(w,occupied);
                if(!failures.Any(n=>n.Work==w))throw new Exception("手动重试失败也被去重");
                ResolveRemoval(w);
                liveIssues[w.Match]="待回复";
                ObserveCompletion(api,done);
                liveIssues.Remove(w.Match);
                if(w.Checking || w.Removed || !retainedJira.ContainsKey(w.Match))throw new Exception("同工单其他会话等待回复时不应清理");
                var reply=failures.First(x=>x.Work==w && x.Kind=="cleanup");
                reply.Draft="关闭终端后再清理";
                RemovalFailed(w,"还有会话在执行、等待回复或部署。",true);
                if(failures.Single(n=>n.Work==w)!=reply || reply.Draft!="关闭终端后再清理")
                    throw new Exception("Jira 完成后线上验证重复提醒");
                Console.WriteLine("通过 Jira 完成与线上验证双向去重，保留草稿，关闭后不重弹，新原因或手动重试可提示");
                PauseCleanupForReply(reply);
                EndCleanupReply(reply);
                if(cleanupReplies.ContainsKey(w.Match) || String.IsNullOrEmpty(reply.Draft) || !failures.Contains(reply))
                    throw new Exception("发送失败必须保留通知和用户的补充内容");
                retainedJira[w.Match]="此工作区仍有终端在使用。";
                PauseCleanupForReply(reply);CompleteFollowUp(reply);
                liveIssues[w.Match]="AI 执行中";
                ObserveCompletion(api,done);ObserveCompletion(api,done);
                if(failures.Any(x=>x.Work==w) || lastFailure==reply || retainedJira[w.Match]!="此工作区仍有终端在使用。" || w.Removed)
                    throw new Exception("清理回复期间重复弹出会话执行中提示");
                liveIssues.Remove(w.Match);EndCleanupReply(reply);
                Console.WriteLine("通过 清理意见收到回执后关闭原提示，连续 Jira 同步不重复打扰，发送失败仍保留草稿");
                using(var drafting=new ChatView(folder:w.Folder))
                {
                    chats.Add("cleanup-draft",drafting);
                    try
                    {
                        drafting.Draft="还在输入，先不要清理";
                        ObserveCompletion(api,done);ObserveCompletion(api,done);
                        if(w.Checking || w.Removed || failures.Any(x=>x.Work==w) || !Directory.Exists(w.Folder) ||
                           drafting.Draft!="还在输入，先不要清理" || retainedJira[w.Match]!="此工作区仍有终端在使用。")
                            throw new Exception("草稿期间不应启动自动清理、修改输入或弹出新提醒");
                    }
                    finally{chats.Remove("cleanup-draft");}
                }
                Console.WriteLine("通过 连续同步期间静默保护工作区草稿");
                w.ThreadId=Guid.NewGuid().ToString();w.LastState="AI 执行中";
                UpdatePlanAssignees(api,new[]{done});
                if(w.Removed || w.Checking || !retainedJira.ContainsKey(w.Match))throw new Exception("未完成对话没有保留提醒");
                w.ThreadId=null;w.LastState=null;
                var dirty=Path.Combine(w.Folder,"local-note.txt");File.WriteAllText(dirty,"只在临时测试仓库中");
                UpdatePlanAssignees(api,new[]{done});
                while(releasingIssues.Contains(w.Match))await System.Threading.Tasks.Task.Delay(40);
                if(w.Removed || !File.Exists(dirty) || String.IsNullOrEmpty(w.Retained))throw new Exception("未提交文件没有保留提醒");
                File.Delete(dirty);
                UpdatePlanAssignees(api,new[]{open});UpdatePlanAssignees(api,new[]{done});
                while(releasingIssues.Contains(w.Match))await System.Threading.Tasks.Task.Delay(40);
                string reason;
                if(!w.Removed || !w.AutoReleased || Directory.Exists(w.Folder))
                    throw new Exception("Jira 确认完成后未正常释放工作区 "+w.Retained+" "+(retainedJira.TryGetValue(w.Match,out reason)?reason:""));
                if(failures.Any(x=>x.Work==w))throw new Exception("已成功清理却保留了旧失败通知");
                w.Removed=w.AutoReleased=false;w.Retained="工作区已移除或登记不符。";
                RemovalFailed(w,w.Retained);
                if(!await ReconcileMissing(w) || !w.AutoReleased || !w.Removed || w.Retained!=null || failures.Any(x=>x.Work==w))
                    throw new Exception("旧登记未修复，或错误通知未清理");
                Console.WriteLine("通过 校正已注销、磁盘路径已移除的旧登记，同步清除本工作区的历史失败提示");
                Console.WriteLine("通过 Jira 自定义完成状态再次核对、保护未完成会话及未提交内容、仅自动清理安全的独立工作区");
            }
            finally{prefs.DevelopmentStatuses=prior;}
        }
        internal async System.Threading.Tasks.Task CheckQuickRun(ChatView view)
        {
            var preset=Rule(selected.Project);
            if(preset==null || Active || current!=view)throw new Exception("一键运行初始工单有误");
            var section=UI<Expander>("WorkDetails");
            section.IsExpanded=false;
            preset.RunCommand="";UpdateActions();
            if(Btn("PrepareRun").Visibility!=Visibility.Visible || !Btn("PrepareRun").IsEnabled)
                throw new Exception("缺少运行命令时应保留一键运行入口");
            var owner=Window.GetWindow(Root);
            var opened=new List<string>();
            Action<ChatView,string> run=(v,cmd)=>{
                if(view!=v || !Active || workspace.Folder!=v.Folder || v.Folder==preset.Repository || cmd!="pnpm dev")
                    throw new Exception("终端所在工作区或命令有误");
                opened.Add(v.Folder);
            };
            foreach(bool save in new[]{false,true})
            {
                var edit=owner.Dispatcher.InvokeAsync(()=>{
                    var dialog=owner.OwnedWindows.OfType<ConfigDialog>().Single(x=>x.Title=="配置运行命令");
                    try
                    {
                        dialog.Submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if(!dialog.IsVisible)throw new Exception("空命令未拦截");
                        dialog.Fields.Children.OfType<TextBox>().Single().Text="pnpm dev";
                        if(save)dialog.Submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        else dialog.DialogResult=false;
                    }
                    finally{if(dialog.IsVisible)dialog.DialogResult=false;}
                },DispatcherPriority.ApplicationIdle);
                await LaunchIssue(run);await edit.Task;
                if(!save && (Active || opened.Count!=0 || preset.RunCommand!="" || section.IsExpanded))throw new Exception("取消时不应创建或展开工作区、保存或运行");
            }
            if(opened.Count!=1 || Rule(selected.Project).RunCommand!="pnpm dev")throw new Exception("保存命令后没有创建独立工作区并运行");
            if(!section.IsExpanded)throw new Exception("一键运行创建工作区后没有自动展开");
            section.IsExpanded=false;UpdateActions();
            await LaunchIssue(run);
            if(opened.Count!=2 || opened[0]!=opened[1] || section.IsExpanded)throw new Exception("复用工作区运行未保留手动折叠状态");
            CheckBackgroundExpansion(section);
            section.IsExpanded=true;
            Root.UpdateLayout();
            var area=UI<Border>("WorkspaceActions");
            Check.CaptureElement(area,"WorkspaceButtons",1.5);
            var configuredProject=Rule(selected.Project);
            var savedAddress=configuredProject.EnvironmentUrl;
            configuredProject.EnvironmentUrl="https://dev.example.com/bom";
            UpdateActions();UI<Expander>("WorkDetails").IsExpanded=true;Root.UpdateLayout();
            if(UI<DockPanel>("EnvironmentRow").Visibility!=Visibility.Visible || Label("EnvironmentAddress").Text!=configuredProject.EnvironmentUrl)
                throw new Exception("没有部署记录时也应显示已配置的项目开发环境地址");
            Check.CaptureElement(UI<Expander>("WorkDetails"),"WorkspaceWithEnvironment",1.5);
            configuredProject.EnvironmentUrl="";
            UpdateActions();
            if(UI<DockPanel>("EnvironmentRow").Visibility==Visibility.Visible)throw new Exception("空地址应隐藏");
            configuredProject.EnvironmentUrl=savedAddress;
            UpdateActions();
            var editor=Btn("WorkspaceEditor");
            var arrow=Check.Visuals<System.Windows.Shapes.Path>(editor).First();
            var center=arrow.TranslatePoint(new Point(arrow.ActualWidth/2,arrow.ActualHeight/2),editor);
            if(Math.Abs(center.Y-editor.ActualHeight/2)>1 || center.X<editor.ActualWidth-26)
                throw new Exception("在编辑器中打开按钮箭头未居中对齐");
            Console.WriteLine("通过 一键运行常驻、空命令拦截、取消、保存后创建并运行及再次复用");
            await CheckBaseBranchRun(workspace,run);
            if(opened.Count!=3 || opened[2]!=opened[0])throw new Exception("切回基准分支后没有在原工作树运行");
        }
        void CheckBackgroundExpansion(Expander section)
        {
            var prior=workspace;
            var ticket=selected;
            var other=new Ticket{Key="APP-90417",Summary="后台创建",Project=selected.Project};
            var work=new Workspace{Scope=client.Scope,Key=other.Key,Tag=Guid.NewGuid().ToString("N"),
                Repository=prior.Repository,Folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")),
                BaseRef=prior.BaseRef,Branch="codex/APP-90417"};
            // 只模拟手动创建成功的界面回调，不创建目录或运行额外的 Git 命令。
            var draft=new ChatView(work:work);
            try
            {
                var task=BeginTree(draft,other,client.Scope,work.Repository,work.BaseRef,other.Summary,"正在创建独立工作区");
                FinishTree(task,work);
                if(workspace!=prior || section.IsExpanded)throw new Exception("后台创建改变了当前工单的工作区");
                selected=other;workspace=work;
                UpdateWorkspaceInfo(false,false,null,null);
                UpdateWorkspaceInfo(true,false,null,null);
                if(!section.IsExpanded)throw new Exception("回到对应工单后工作区未自动展开");
                section.IsExpanded=false;UpdateWorkspaceInfo(true,false,null,null);
                if(section.IsExpanded)throw new Exception("详情刷新重新展开了手动收起的工作区");
                Console.WriteLine("通过 手动创建完成后只展开对应工单一次，切换期间不改变当前工单");
            }
            finally
            {
                treeTasks.Remove(draft);chats.Remove(Identity(work));draft.Dispose();
                selected=ticket;workspace=prior;Rebuild();UpdateActions();
            }
        }
        async Task CheckBaseBranchRun(Workspace work,Action<ChatView,string> run)
        {
            // 只操作集成测试的临时工作树。模拟终端只记录调用，不启动开发服务。
            var root=Environment.GetEnvironmentVariable("CODEX_HOME");
            var folder=work.Folder;
            string task=work.Branch;
            if(!new DirectoryInfo(root).Name.StartsWith("fixture-") ||
               !String.Equals(work.Repository,Path.Combine(root,"demo repo"),StringComparison.OrdinalIgnoreCase) ||
               !String.Equals(folder,Path.Combine(root,"CodexWorktrees",work.Key+"-"+work.Tag),StringComparison.OrdinalIgnoreCase) ||
               work.BaseRef!="refs/heads/customer-b" || work.RemoteRef!=work.BaseRef || Worktrees.VerifyForUse(work)!=task)
                throw new Exception("基准分支检查仅允许使用临时工单仓库");
            Action<Action,string> blocked=(check,scene)=>{
                try{check();}catch(IOException){return;}
                throw new Exception("未拦截"+scene);
            };
            const string branch="customer-b";
            string main=Worktrees.Git(work.Repository,"rev-parse","HEAD");
            string tip=Worktrees.Git(folder,"rev-parse","HEAD");
            var origin=Path.Combine(root,"mock-origin.git");
            if(Worktrees.Git(origin,"rev-parse",work.RemoteRef)!=tip)throw new Exception("临时工作树起点与模拟远端不一致");
            Worktrees.Git(folder,"switch",branch);
            try
            {
                Worktrees.Git(folder,"merge","--ff-only","refs/heads/"+task);
                var file=Path.Combine(folder,"local-only.txt");
                File.WriteAllText(file,"仅在临时基准分支提交");
                Worktrees.Git(folder,"add","--","local-only.txt");
                Worktrees.Git(folder,"-c","user.name=Demo","-c","user.email=test@example.invalid","commit","-m","local-only");
                string local=Worktrees.Git(folder,"rev-parse","HEAD");
                if(Worktrees.VerifyForUse(work)!=branch || local==tip)throw new Exception("未识别含未推送提交的基准分支");
                await LaunchIssue(run);
                await ChatView.CheckBaseBranchSend(work,branch);
                blocked(()=>Worktrees.Verify(work),"基准分支上的严格校验");
                blocked(()=>Worktrees.Inspect(work),"基准分支上的移除预检");
                blocked(()=>Worktrees.CheckRelease(work),"基准分支上的清理");
                blocked(()=>new DeliveryGit(work,new DeliveryOptions()),"基准分支上的交付");
                if(workspace!=work || work.Branch!=task || work.Folder!=folder || Worktrees.Git(folder,"branch","--show-current")!=branch ||
                   Worktrees.Git(folder,"rev-parse","HEAD")!=local || Worktrees.Git(folder,"rev-parse","refs/heads/"+task)!=tip ||
                   Worktrees.Git(origin,"rev-parse",work.RemoteRef)!=tip || File.ReadAllText(file)!="仅在临时基准分支提交" ||
                   Worktrees.Git(work.Repository,"branch","--show-current")!="main" || Worktrees.Git(work.Repository,"rev-parse","HEAD")!=main)
                    throw new Exception("运行或预检改变了工作树、未推送提交、原仓库或模拟远端");
                var copy=new Workspace{Scope=work.Scope,Key=work.Key,Tag=work.Tag,Folder=folder,Repository=work.Repository,
                    Branch=task,Revision=work.Revision,BaseRef=work.BaseRef,AutoManaged=work.AutoManaged};
                if(Worktrees.VerifyForUse(copy)!=branch)throw new Exception("缺少远端记录时未识别已登记的本地基准分支");
                copy.RemoteName=work.RemoteName;copy.RemoteRef=work.RemoteRef;copy.BaseRef="refs/remotes/origin/customer-b";
                if(Worktrees.VerifyForUse(copy)!=branch)throw new Exception("远端基准未匹配同名本地分支");
                copy.Scope="local";
                blocked(()=>Worktrees.VerifyForUse(copy),"普通工作树切换分支");
                copy.Scope=work.Scope;copy.Repository=Path.Combine(root,"other");
                blocked(()=>Worktrees.VerifyForUse(copy),"同级不同仓库的错误登记");
                Worktrees.Git(folder,"switch","--detach","HEAD");
                blocked(()=>Worktrees.VerifyForUse(work),"分离头指针");
                Worktrees.Git(folder,"switch","-c","unrelated-"+work.Tag);
                blocked(()=>Worktrees.VerifyForUse(work),"提交相同的无关分支");
                // 两个分支都含有登记起点，但基准分支不再包含任务分支的最新提交。
                Worktrees.Git(folder,"switch",task);
                Worktrees.Git(folder,"-c","user.name=Demo","-c","user.email=test@example.invalid","commit","--allow-empty","-m","task-only");
                Worktrees.Git(folder,"switch",branch);
                blocked(()=>Worktrees.VerifyForUse(work),"任务分支与基准分支分叉");
                if(Worktrees.Git(folder,"rev-parse","HEAD")!=local)throw new Exception("分叉校验覆盖了本地提交");
            }
            finally{Worktrees.Git(folder,"switch",task);}
            Worktrees.Verify(work);
            Console.WriteLine("通过 一键运行复用基准分支工作树，保留未推送提交，拒绝错误登记、无关分支、分叉、交付和清理");
        }
        internal async System.Threading.Tasks.Task<ExtraTree[]> CheckExtraRegistration(Workspace parent,ChatView view)
        {
            var repo=parent.Repository;
            var root=Path.GetDirectoryName(parent.Folder);
            var before=Worktrees.TreePaths(repo);
            if(Worktrees.CaptureTree(parent,parent.ThreadId,parent.Folder,before)!=null ||
                Worktrees.AddedPath("git worktree add $folder",repo)!=null ||
                Worktrees.AddedPath("echo git worktree add bad",repo)!=null ||
                Worktrees.AddedPath("git worktree add bad; echo 1",repo)!=null)
                throw new Exception("误认已有目录、变量或非创建命令");
            var found=new List<ExtraTree>();
            foreach(var name in new[]{"agent clean","agent dirty","agent private"})
            {
                var branch=name.Replace(" ","-");
                var path=Path.Combine(root,name);
                Worktrees.Git(repo,"worktree","add","--no-track","-b",branch,path,parent.Revision);
                var command="pwsh.exe -Command \"git -C '"+repo+"' worktree add --no-track -b "+branch+" '"+path+"' "+parent.Revision+"\"";
                string parsed=Worktrees.AddedPath(command,parent.Folder);
                if(parsed!=path)throw new Exception("路径解析失败 "+parsed);
                var captured=Worktrees.CaptureTree(parent,parent.ThreadId,parsed,before);
                if(captured==null)throw new Exception("未记录额外工作区");
                RegisterCreatedTree(parent,captured);
                if(!parent.AddedTrees.Contains(captured))throw new Exception("未绑定至工单会话");
                found.Add(captured);
                if(name=="agent dirty")File.WriteAllText(Path.Combine(path,"draft.local"),"保留");
                if(name=="agent private")Worktrees.Git(path,"commit","--allow-empty","-m","unpublished");
            }
            await System.Threading.Tasks.Task.Yield();
            Console.WriteLine("通过 附加工作树路径、创建前快照、登记归属及含空格的命令解析");
            return found.ToArray();
        }
        internal bool CleaningIssue(string id){return releasingIssues.Contains(id);}
        async Task CheckDeliveryRestart(Workspace w,IssueReview review,DeliveryOptions rule)
        {
            // 这里只读核对本轮已经完成的临时提交，不能接触测试目录以外的仓库。
            var origin=Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME"),"mock-origin.git");
            if(!Directory.Exists(origin) || !String.Equals(Path.GetFullPath(Worktrees.Git(w.Folder,"remote","get-url","--push","origin")),
                Path.GetFullPath(origin),StringComparison.OrdinalIgnoreCase))throw new Exception("恢复测试必须使用本机临时裸仓库");
            var target=review.DeliveryTarget;
            var head=review.DeliveryHead;
            var report=review.DeliveryReport;
            var git=new DeliveryGit(w,rule,w.LocalSnapshot);
            var id=RecoveryId(review);
            if(FindRecovery(id)!=null)throw new Exception("交付完成后仍有待恢复的进度");
            var other=new WorkflowCheckpoint{Id="create-test-"+Guid.NewGuid().ToString("N"),Kind="create",Title="并行创建",Reference="refs/heads/main"};
            try
            {
                SetVerified(w.Match,review,false,false);
                var commit=DeliveryCheckpoint(review,w,"commit",w.Summary,target);
                commit.Head=Worktrees.Git(w.Folder,"rev-parse","HEAD^");commit.RemoteKey=git.RemoteKey;
                commit.Tree=Worktrees.Git(w.Folder,"rev-parse","HEAD^{tree}");
                commit.Subject=Worktrees.Git(w.Folder,"log","-1","--format=%s");
                SaveRecovery(commit);SaveRecovery(other);
                recovery.Remove(id);recovery.Remove(other.Id);ReadRecovery();
                var loaded=FindRecovery(id);
                if(loaded==null || !loaded.Restored || loaded.Kind!="commit" || loaded.Saved!=commit.Saved ||
                    FindRecovery(other.Id)==null || !FindRecovery(other.Id).Restored || FindRecovery(other.Id).Reference!=other.Reference)
                    throw new Exception("重启丢失了提交意图或并行创建记录");
                if(await ReconcileDelivery(loaded,w,review,rule)!=RecoveryResult.Committed || FindRecovery(id).Kind!="review" || !review.Pending ||
                    Worktrees.Git(w.Folder,"rev-parse","HEAD")!=head)throw new Exception("核对本地提交时重复提交或擅自交付");
                SaveDeliveryStep(w,review,w.Summary,target,"push",git);
                recovery.Remove(id);ReadRecovery();
                var pending=FindRecovery(id);
                if(pending==null || !pending.Restored || pending.DeliveryHead!=head || !RecoveryItems().Contains(pending))
                    throw new Exception("重启未保留待核对的推送目标");
                var turn=pending.Turn;
                pending.Turn="other-turn";
                if(RecoveryItems().Contains(pending))throw new Exception("工作流允许恢复其他轮次的交付");
                pending.Turn=turn;
                if(await ReconcileDelivery(pending,w,review,rule)!=RecoveryResult.Published || !review.AwaitDeployment || review.Deployment!=null ||
                    FindRecovery(id)!=null || FindRecovery(other.Id)==null || Worktrees.Git(origin,"rev-parse",w.RemoteRef)!=head ||
                    Worktrees.Git(w.Folder,"rev-parse","HEAD")!=head)throw new Exception("重启核对推送时误改提交、重复部署或丢失其他任务");
                Console.WriteLine("通过 交付意图与并行任务独立恢复、原轮次校验、只读核对本地提交及远程分支，停在待部署");
            }
            finally{ForgetRecovery(other.Id);review.DeliveryReport=report;}
        }
        internal async System.Threading.Tasks.Task SimulateDelivery(Workspace w,bool committed=false)
        {
            var preset=DeliveryProject(w.Scope,w.Key);
            var old=preset.Delivery;
            preset.Delivery=committed?new DeliveryOptions{Target=1}:new DeliveryOptions();
            try
            {
                Worktrees.Git(w.Folder,"config","--local","user.name","Demo");
                Worktrees.Git(w.Folder,"config","--local","user.email","test@example.invalid");
                if(!committed)File.WriteAllText(Path.Combine(w.Folder,"deliver.txt"),"模拟内容\n");
                ChatView.ReviewFixture=prompt=>{
                    var checkpoint=FindRecovery(RecoveryId(ReviewFor(w.Match,w.ThreadId)));
                    if(checkpoint==null || checkpoint.Kind!="review" || checkpoint.WorkspaceTag!=w.Tag || !File.Exists(RecoveryPath))
                        throw new Exception("进入 AI 审查前未持久化原工作区和交付步骤");
                    var progress=UI<Border>("ProgressToast");
                    progress.UpdateLayout();
                    if(progress.Visibility!=Visibility.Visible || !Label("ProgressLabel").Text.Contains("2/5") ||
                        !Label("ProgressLabel").Text.Contains(w.Key) || !Label("DeliveryDestination").Text.Contains("目标分支") ||
                        !Label("DeliveryDetail").Text.Contains(committed?"复核已有提交":"1 个改动文件"))
                        throw new Exception("交付进度没有显示当前工单、步骤和目标分支");
                    Check.CaptureElement(progress,committed?"DeliveryExisting":"DeliveryReview",1.5);
                    if(current==null || !current.Maintaining || projectStrip.IsEnabled || repo.IsEnabled || basis.IsEnabled ||
                        repo.IsDropDownOpen || basis.IsDropDownOpen || !((RichTextBox)current.Root.FindName("Prompt")).IsReadOnly)
                        throw new Exception("交付审查期间仍可修改项目、分支或输入");
                    Check.CaptureElement((StackPanel)current.Root.FindName("StandardComposer"),"ComposerReviewActual",1.5);
                    if(committed)return @"{""approved"":true,""checks"":""模拟复核原提交"",""files"":[]}";
                    if(!prompt.Contains(w.Key) || !prompt.Contains("deliver.txt"))throw new Exception("缺少工单或文件");
                    return @"{""approved"":true,""type"":""fix"",""module"":""表格"",""summary"":""修复行号"",""checks"":""模拟检查通过"",""files"":[""deliver.txt""]}";
                };
                if(!committed)
                {
                    var approve=ChatView.ReviewFixture;
                    var head=Worktrees.Git(w.Folder,"rev-parse","HEAD");
                    var remoteBefore=Worktrees.RemoteFor(w).ReadHead(w.Repository);
                    bool cancelled=false;
                    ChatView.ReviewFixture=prompt=>{
                        if(!prompt.Contains("findings") || !prompt.Contains("committed"))throw new Exception("审查缺少全量清单");
                        if(Btn("StopDeliveryReview").Visibility!=Visibility.Visible || shownDelivery==null || shownDelivery.StopReview==null)
                            throw new Exception("审查阶段没有可操作的停止入口");
                        Btn("StopDeliveryReview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        cancelled=true;
                        return approve(prompt);
                    };
                    Btn("VerifyAi").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for(int i=0;i<900 && w.Checking;i++)await Task.Delay(50);
                    var stopped=ReviewFor(w.Match,w.ThreadId);
                    if(!cancelled || w.Checking || current.Maintaining || !stopped.Pending || stopped.DeliveryError!=null ||
                        FindRecovery(RecoveryId(stopped))!=null || Worktrees.Git(w.Folder,"rev-parse","HEAD")!=head ||
                        Worktrees.RemoteFor(w).ReadHead(w.Repository)!=remoteBefore)
                        throw new Exception("停止后仍采用迟到的通过回执或遗留交付操作 "+stopped.DeliveryError);
                    Console.WriteLine("通过 停止并补充后迟到的审查通过无效，未创建提交或推送，允许原会话继续");
                    ChatView.ReviewFixture=approve;
                    HideToast();
                }
                Btn("VerifyAi").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                int checks=Environment.GetEnvironmentVariable("TASKCENTER_SLOW_CI")=="1"?1800:600;
                for(int i=0;i<checks && w.Checking;i++)await System.Threading.Tasks.Task.Delay(50);
                var review=ReviewFor(w.Match,w.ThreadId);
                if(w.Checking)throw new Exception("模拟交付等待超时，当前阶段 "+w.DeliveryStage);
                if(!review.AwaitDeployment || review.Deployment!=null || w.Removed || !review.RemoteConfirmed ||
                    (!committed && Worktrees.RemoteFor(w).ReadHead(w.Repository)!=review.DeliveryHead))
                    throw new Exception("模拟交付未正确停止在待部署 "+review.Label()+" 远端已确认 "+review.RemoteConfirmed+" "+review.DeliveryError);
                if(!projectStrip.IsEnabled || ((RichTextBox)current.Root.FindName("Prompt")).IsReadOnly)
                    throw new Exception("交付完成后项目选择器或输入框仍被锁定");
                if(!committed)await CheckDeliveryRestart(w,review,preset.Delivery);
                Console.WriteLine("通过 模拟 AI 审查、创建提交、推送临时仓库，等待手动部署，工作区保留");
            }
            finally{ChatView.ReviewFixture=null;preset.Delivery=old;prefs.Save(prefsFile);}
        }
        async Task CheckSingleLocalPass(Workspace work,string name)
        {
            var trigger=Btn(name);
            if(!trigger.IsEnabled || trigger.Visibility!=Visibility.Visible)throw new Exception("缺少本地验证入口 "+name);
            bool duplicate=false;
            var guard=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(35)};
            guard.Tick+=(sender,e)=>{
                if(!InlinePrompt.Active)return;
                duplicate=true;
                ((Button)shell.Window.FindName("Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            guard.Start();
            try
            {
                trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for(int i=0;i<400 && !work.Checking && work.NeedsLocalCheck && !duplicate;i++)await Task.Delay(25);
                for(int i=0;i<1200 && work.Checking;i++)await Task.Delay(50);
                if(duplicate || work.Checking)throw new Exception("本地验证重复弹窗或未完成 "+name);
            }
            finally{guard.Stop();}
        }
        async Task CheckLocalPrompt(Workspace work,string button,Action<Window> inspect)
        {
            var trigger=Btn(button);
            if(!trigger.IsEnabled || trigger.Visibility!=Visibility.Visible)throw new Exception("缺少本地验证入口 "+button);
            var win=shell.Window;
            bool answered=false;
            Exception error=null;
            // 弹窗前可能先异步复核工作区。只响应本次测试的对话框，意外弹窗一律取消。
            var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(35)};
            poll.Tick+=(s,e)=>{
                if(!InlinePrompt.Active)return;
                poll.Stop();
                try
                {
                    if(InlinePrompt.Owner!=shell || ((Button)win.FindName("Dismiss")).Visibility!=Visibility.Visible)
                        throw new Exception("本地验证弹窗宿主不正确或缺少取消入口 "+button);
                    win.UpdateLayout();
                    inspect(win);
                    answered=true;
                }
                catch(Exception ex){error=ex;}
                finally{((Button)win.FindName("Dismiss")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            };
            poll.Start();
            try
            {
                trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for(int i=0;i<400 && !answered && error==null;i++)await Task.Delay(50);
                if(error!=null)throw error;
                if(!answered)throw new Exception("本地验证没有打开对应的对话框 "+button);
                for(int i=0;i<1000 && work.Checking;i++)await Task.Delay(50);
                if(work.Checking)throw new Exception("本地验证后交付未结束 "+button);
            }
            finally{poll.Stop();}
        }
        internal async System.Threading.Tasks.Task CheckContinuedDeployment(Workspace work,Entry entry,Action sync)
        {
            var url=new Uri(client.Url);
            if(!url.IsLoopback)throw new Exception("只允许模拟构建");
            string root=Environment.GetEnvironmentVariable("CODEX_HOME");
            string origin=Path.Combine(root,"mock-origin.git");
            if(!Directory.Exists(origin) || !String.Equals(Path.GetFullPath(Worktrees.Git(work.Folder,"remote","get-url","--push","origin")),
                Path.GetFullPath(origin),StringComparison.OrdinalIgnoreCase))throw new Exception("交付复验只允许使用临时裸仓库");
            var server=new JenkinsServer{Site=url.GetLeftPart(UriPartial.Authority)+"/resume-ci",Id="test",User="demo",Token=true};
            server.Remember("demo");
            JenkinsConfig saved;
            prefs.Jenkins.TryGetValue(work.Scope,out saved);
            var project=DeliveryProject(work.Scope,work.Key);
            var rule=project.Delivery;
            project.Delivery=new DeliveryOptions();
            var settings=new JenkinsConfig();
            settings.Servers.Add(server);
            var binding=new JenkinsBinding{Server="test",Job="repair"};
            settings.Jobs[work.Key.Split('-')[0]]=binding;
            prefs.Jenkins[work.Scope]=settings;
            try
            {
                var prior=ReviewFor(work.Match,entry.Id);
                var target=new DeploymentRecord{Server=server.Id,Site=server.Site,Job=binding.Job,Number=137,Queue=501,Result="FAILURE"};
                prior.Deployment=target;
                var note=new TaskNotice{Kind="build"}.ForReview(prior);
                var plan=PrepareContinuation(note,current,prior);
                if(plan.Confirmed("仍然报错") || plan.Confirmed("好的") || plan.Confirmed(plan.Confirmation+"\n尚未解决") ||
                    !plan.Confirmed("已修复。\n"+plan.Confirmation+"。"))throw new Exception("错误跟进未按最终答复判断");
                binding.Job="another";
                bool blocked=false;
                try{PrepareContinuation(note,current,prior);}catch(IOException){blocked=true;}
                if(!blocked)throw new Exception("错误跟进允许变更 Jenkins 任务");
                binding.Job="repair";
                string file=Path.Combine(work.Folder,"deliver.txt");
                File.AppendAllText(file,"修复构建问题\n");
                entry.Turn="repair-1";entry.Start++;current.LastCompleted=entry.Turn;sync();
                blocked=false;
                try{await ResumeOperation(plan,"other-turn");}catch(IOException){blocked=true;}
                if(!blocked)throw new Exception("跟进接到了其他轮次");
                int reviews=0;
                ChatView.ReviewFixture=prompt=>{reviews++;return @"{""approved"":false,""checks"":""尚需一次修正""}";};
                await ResumeOperation(plan,entry.Turn);
                for(int i=0;i<1000 && work.Checking;i++)await System.Threading.Tasks.Task.Delay(50);
                Action checkPaused=()=>{
                    var waiting=ReviewFor(work.Match,entry.Id);
                    var stored=new WorkspaceBook(Path.Combine(root,"workspaces.json")).All.Single(x=>x.Tag==work.Tag);
                    if(work.Checking || !work.NeedsLocalCheck || !stored.NeedsLocalCheck || stored.TurnId!=entry.Turn ||
                        stored.LocalCheckTurn!=entry.Turn || stored.LocalSnapshot==null || stored.LocalSnapshot.Head!=prior.DeliveryHead ||
                        stored.LocalCheckJob==null || stored.LocalCheckJob.Job!=target.Job || stored.LocalCheckJob.Number!=target.Number ||
                        stored.LocalCheckTarget!=prior.DeliveryTarget || stored.LocalCheckFiles==null || !stored.LocalCheckFiles.Contains("deliver.txt"))
                        throw new Exception("改动后未保存本轮本地复验记录、目标分支或文件 "+work.State);
                    if(reviews!=0 || !waiting.Pending || waiting.Deployment!=null || Deploying(waiting) || work.Accepted ||
                        Worktrees.Git(work.Folder,"rev-parse","HEAD")!=prior.DeliveryHead ||
                        Worktrees.Git(origin,"rev-parse",work.RemoteRef)!=prior.DeliveryHead)
                        throw new Exception("本地复验通过前不应重新审查、提交、推送或部署");
                };
                checkPaused();
                var pause=failures.FirstOrDefault(x=>x.Kind=="local-check" && x.Thread==entry.Id && x.Turn==entry.Turn);
                if(pause==null)throw new Exception("修复后没有对应原工作区的本地验证提示");
                if(lastFailure!=pause){failures.Remove(pause);failures.Insert(0,pause);PresentError();}
                Check.Snapshot(shell.Window,"LocalCheck");
                var localCard=UI<Border>("LocalCheckCard");
                if(localCard.Visibility!=Visibility.Visible || !Label("LocalCheckBranch").Text.Contains(prior.DeliveryTarget) ||
                    !Label("NoticeTitle").Text.Contains("等待本地验证") || Btn("VerifyAi").Visibility!=Visibility.Collapsed ||
                    !Btn("LocalCheckRun").IsEnabled || !Btn("LocalCheckChanges").IsEnabled || !Btn("LocalCheckProblem").IsEnabled)
                    throw new Exception("本地复验卡片缺少操作或仍可绕过确认直接推送");
                Check.CaptureElement(localCard,"LocalCheckCard",1.5);
                Check.CaptureElement(UI<Grid>("ErrorToast"),"LocalCheckToast",1.5);
                if(!Btn("LocalToastPass").IsEnabled)throw new Exception("提醒缺少验证通过入口");
                await CheckLocalPrompt(work,"LocalCheckChanges",win=>{
                    if(!((TextBlock)win.FindName("Question")).Text.Contains("deliver.txt"))
                        throw new Exception("复验详情未显示修复时变更的文件");
                    Check.CaptureElement((Border)win.FindName("QuestionCard"),"LocalCheckChanges",1.5);
                });
                await CheckLocalPrompt(work,"LocalCheckProblem",win=>{
                    var input=((ContentControl)win.FindName("Editor")).Content as TextBox;
                    var send=(Button)win.FindName("Confirm");
                    if(input==null || send.IsEnabled)throw new Exception("反馈问题必须先填写问题说明");
                    input.Text="   ";
                    if(send.IsEnabled)throw new Exception("本地复验问题允许发送空白内容");
                    input.Text="本地验证时仍然无法完成构建。";
                    if(!send.IsEnabled)throw new Exception("填写问题后无法提交反馈");
                    Check.CaptureElement((Border)win.FindName("QuestionCard"),"LocalCheckProblem",1.5);
                });
                checkPaused();
                // 在用户点击后、第二次读取文件前改变内容，确认不能推送尚未验证的版本。
                beforeLocalRecheck=()=>File.AppendAllText(file,"确认期间再次修改\n");
                try{await CheckSingleLocalPass(work,"LocalToastPass");}
                finally{beforeLocalRecheck=null;}
                checkPaused();
                await CheckSingleLocalPass(work,"LocalCheckPass");
                var failed=ReviewFor(work.Match,entry.Id);
                var again=failures.FirstOrDefault(x=>x.Kind=="delivery" && x.Turn==entry.Turn);
                if(reviews!=1 || work.NeedsLocalCheck || again==null || again.ResumeJob==null || again.ResumeJob.Job!=target.Job ||
                    again.ResumeJob.Site!=target.Site || again.ResumeJob.Number!=target.Number || !failed.Pending || failed.Deployment!=null)
                    throw new Exception("续跑中的交付失败未保留原部署目标 "+failed.DeliveryError);
                Console.WriteLine("通过 修复改动暂停交付并保存工作区记录，点击验证通过不重复询问，期间改动不推送，仅最新验证进入复审");
                var retry=PrepareContinuation(again,current,failed);
                entry.Turn="repair-2";entry.Start++;current.LastCompleted=entry.Turn;sync();
                ChatView.ReviewFixture=prompt=>{reviews++;return @"{""approved"":true,""type"":""fix"",""module"":""构建"",""summary"":""更新依赖"",""checks"":""通过"",""files"":[""deliver.txt""]}";};
                await ResumeOperation(retry,entry.Turn);
                var final=ReviewFor(work.Match,entry.Id);
                for(int i=0;i<1400 && (work.Checking || Deploying(final));i++)await System.Threading.Tasks.Task.Delay(50);
                if(reviews!=2 || work.NeedsLocalCheck || !final.AwaitOnline || final.Deployment==null || final.Deployment.Number!=138 || final.Deployment.Queue!=502 ||
                    final.DeliveryHead==prior.DeliveryHead || Worktrees.RemoteFor(work).ReadHead(work.Repository)!=final.DeliveryHead ||
                    !Worktrees.Git(origin,"show",work.RemoteRef+":deliver.txt").Contains("确认期间再次修改"))
                    throw new Exception("未从失败轮次继续交付和部署 "+final.DeliveryError+" "+final.DeploymentError);
                Console.WriteLine("通过 复审失败后仅补充信息且代码不变可续跑，推送已确认版本并同步原部署队列，保留线上验证");
                Root.UpdateLayout();
                var info=UI<StackPanel>("DeployInfo");
                if(info.ActualWidth>0 && info.ActualHeight>0)Check.CaptureElement(info,"DeploymentSuccess",1.25);
                await ShowBuildLog(final);
                await current.CheckConsoleColors();
            }
            finally
            {
                ChatView.ReviewFixture=null;project.Delivery=rule;
                if(saved!=null)prefs.Jenkins[work.Scope]=saved;else prefs.Jenkins.Remove(work.Scope);
                prefs.Save(prefsFile);
            }
        }
        internal void SimulateBuild(string result)
        {
            var r=Btn("DeployJob").Tag as IssueReview;
            if(r==null || !r.AwaitDeployment)throw new Exception("工单未进入待部署");
            r.Deployment=new DeploymentRecord{Site="https://ci.example.invalid",Server="test",Job="app",Number=137,Queue=501};
            FinishDeployment(r,r.Deployment,result);
            var saved=Preferences.Load(prefsFile).ThreadReviews[r.Thread];
            if(saved.OnlineVerified || saved.AwaitOnline!=(result=="SUCCESS") || saved.AwaitDeployment==(result=="SUCCESS"))
                throw new Exception("构建后未正确保留待验证状态");
        }
        internal static void CheckRecommendationQueries(JiraClient api)
        {
            // 仅手动指定只读检查时调用，不打印账号、工单内容或收藏条件。
            var sources=new List<PlanSource>{new PlanSource()};
            api.Login();
            var list=api.Favourites();
            Console.WriteLine("账号保存的筛选器 "+list.Count(f=>f.Owned)+"，收藏总数 "+list.Count);
            var favourite=list.FirstOrDefault(f=>f.Owned && !String.IsNullOrEmpty(f.RemoteId));
            if(favourite!=null)sources.Add(new PlanSource{Id=favourite.RemoteId});
            foreach(var source in sources)
            {
                var pages=DailyGroups(source,DateTime.Today).Select(g=>api.Search(g.Query,0,50)).ToArray();
                var keys=pages.SelectMany(p=>p.Rows).Select(t=>t.Key).ToArray();
                if(keys.Length!=keys.Distinct().Count())throw new Exception("推荐分组存在重复记录");
                Console.WriteLine((source.Id==null?"我的未完成":"收藏")+" 查询成功，分组互斥，数量 "+String.Join(" / ",pages.Select(p=>p.Total)));
            }
        }
        internal void AddDescription()
        {
            if(editMode!="Description" || rich==null || Body.Visibility!=Visibility.Collapsed)throw new Exception("描述未就地展开");
            rich.Input.AppendText("内联说明");
            if(!rich.Changed || !rich.Value.Contains("<img ") || !rich.Value.Contains("<table>"))throw new Exception("富文本原有图片或表格丢失");
        }
        internal string RemarkSample
        {
            get{return rich.Text;}
            set{var box=rich.Input;new System.Windows.Documents.TextRange(box.Document.ContentStart,box.Document.ContentEnd).Text=value;}
        }
        internal void SampleRemote(){BranchList(basis,basis.Items.Cast<string>().Concat(new[]{"remotes/origin/visible-test"}).Concat(Enumerable.Range(0,4000).Select(n=>"remotes/origin/feature-"+n)).ToArray());}
        IEnumerable<Button> GroupButtons(string name)
        {
            return UI<StackPanel>(name).Children.OfType<Expander>().SelectMany(g=>((StackPanel)g.Content).Children.OfType<Button>());
        }
        internal void SampleProject(string root){AddProject(root,"workspace");SelectProject(root);}
        internal async System.Threading.Tasks.Task CheckBinding(JenkinsServer server,string root)
        {
            NewChat();
            string projectRoot=Directory.CreateDirectory(Path.Combine(root,"sample-project")).FullName;
            AddProject(projectRoot,"sample-project");
            SelectProject(projectRoot);NewChat();
            var window=Window.GetWindow(Root);window.UpdateLayout();
            if(!Btn("InitializeGit").IsVisible || basis.IsVisible || current.Folder!=projectRoot)throw new Exception("非仓库项目状态不正确");
            Check.CaptureElement((StackPanel)current.Root.FindName("StandardComposer"),"ProjectInit",1.25);
            await InitializeGit();
            for(int i=0;i<80 && !emptyRepository;i++)await System.Threading.Tasks.Task.Delay(50);
            window.UpdateLayout();
            if(!emptyRepository || !basis.IsVisible || Btn("InitializeGit").IsVisible || Worktrees.Branches(projectRoot).Length!=0)
                throw new Exception("初始化后没有正确显示待首次提交的分支");
            Check.CaptureElement((StackPanel)current.Root.FindName("StandardComposer"),"ProjectChat",1.25);
            current.CheckComposerIcons(window);
            if(!Check.Visuals<TextBlock>(repo).Any(t=>t.Text=="sample-project"))throw new Exception("没有正确呈现所选项目名称");
            BranchList(basis,basis.Items.Cast<string>().Concat(new[]{"feature/branch-test"}).Concat(Enumerable.Range(0,350).Select(n=>"feature/release-"+n)).ToArray());
            basis.IsDropDownOpen=true;
            await System.Threading.Tasks.Task.Delay(120);
            Check.CaptureElement((Border)basis.Template.FindName("Panel",basis),"LongBranchMenu",1.25);
            var remote=(CheckBox)basis.Template.FindName("RemoteChoice",basis);
            remote.IsChecked=true;window.UpdateLayout();
            var remoteTick=remote.Template.FindName("Tick",remote) as System.Windows.Shapes.Path;
            if(remoteTick==null || remoteTick.Data!=ActionIcons.Check || Root.FindName("Switch")!=null)
                throw new Exception("分支菜单勾选或底部操作不正确");
            Check.CaptureElement((Border)basis.Template.FindName("Panel",basis),"BranchChecked",1.25);
            remote.IsChecked=false;
            var branchScroll=Check.Visuals<ScrollBar>((Border)basis.Template.FindName("Panel",basis)).First(b=>b.IsVisible && b.Orientation==Orientation.Vertical);
            if(branchScroll.Track.Thumb.ActualHeight<40)throw new Exception("分支列表滑块太小 "+branchScroll.Track.Thumb.ActualHeight);
            Console.WriteLine("通过 352 条分支弹窗滑块高度 "+branchScroll.Track.Thumb.ActualHeight);
            var term=(TextBox)basis.Template.FindName("SearchTerm",basis);
            term.Focus();term.Text="brtest";
            await System.Threading.Tasks.Task.Delay(160);
            if(basis.Items.Count>2 || basis.Items[0].ToString()!="feature/branch-test" || basis.SelectedItem==null || basis.SelectedItem.ToString()=="feature/branch-test")
                throw new Exception("分支搜索状态异常 "+term.Text+" / "+basis.IsDropDownOpen+" / "+basis.SelectedIndex);
            basis.IsDropDownOpen=false;
            var previousClient=client;
            client=new JiraClient("http://127.0.0.1:2","demo","demo");
            selected=new Ticket{Key="APP-312",Project="APP",Summary="验证基准分支"};
            Worktrees.Git(projectRoot,"-c","user.name=demo","-c","user.email=demo@example.invalid","commit","--allow-empty","-m","initial");
            Worktrees.Git(projectRoot,"branch","feature/branch-test");
            Worktrees.Git(projectRoot,"remote","add","origin",projectRoot);
            Worktrees.Git(projectRoot,"update-ref","refs/remotes/origin/feature-test","HEAD");
            emptyRepository=false;
            var originalView=current;
            var originalHead=Worktrees.Git(projectRoot,"symbolic-ref","HEAD");
            var localRefs=Worktrees.Git(projectRoot,"for-each-ref","refs/heads");
            var draftPath=Path.Combine(projectRoot,"未提交.txt");
            File.WriteAllText(draftPath,"保留");
            Worktrees.Git(projectRoot,"add","未提交.txt");
            File.AppendAllText(draftPath,"改动");
            var initialStatus=Worktrees.Git(projectRoot,"status","--porcelain");
            foreach(string choice in new[]{"feature/branch-test","remotes/origin/feature-test"})
            {
                if(!basis.Items.Contains(choice)){RevealPreset(basis,choice);BranchList(basis,basis.Items.Cast<string>().Concat(new[]{choice}).ToArray());}
                basis.IsDropDownOpen=true;
                await System.Threading.Tasks.Task.Delay(80);
                basis.SelectedItem=choice;basis.IsDropDownOpen=false;
                for(int i=0;i<100 && (!branches.ContainsKey(projectRoot) || branches[projectRoot]!=choice);i++)await System.Threading.Tasks.Task.Delay(60);
                if(!branches.ContainsKey(projectRoot) || branches[projectRoot]!=choice || current!=originalView || Active)
                    throw new Exception("选择基准后没有直接切换或意外创建了工作区 "+choice);
                if(current.ConversationBranch!=choice || Basis()!=(choice.StartsWith("remotes/")?"refs/":"refs/heads/")+choice)
                    throw new Exception("会话没有保留工作区基准分支");
                basis.SelectedItem=null;
                RestoreChatBranch(originalView);
                if(basis.Text!=choice || Worktrees.Git(projectRoot,"symbolic-ref","HEAD")!=originalHead ||
                    Worktrees.Git(projectRoot,"for-each-ref","refs/heads")!=localRefs ||
                    Worktrees.Git(projectRoot,"status","--porcelain")!=initialStatus || File.ReadAllText(draftPath)!="保留改动")
                    throw new Exception("选择或恢复会话基准时改变了源仓库");
            }
            client=previousClient;selected=null;emptyRepository=true;
            Console.WriteLine("通过 本地和远程分支只记入会话，恢复时保留源项目分支、暂存区和未提交改动");
            repo.IsDropDownOpen=true;
            await System.Threading.Tasks.Task.Delay(120);
            Check.CaptureElement((Border)repo.Template.FindName("Panel",repo),"ProjectMenu",1.25);
            Btn("NoProject").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!String.IsNullOrEmpty(Repo) || current.Folder==projectRoot || repo.IsDropDownOpen)throw new Exception("取消项目后对话仍使用原目录");
            Console.WriteLine("通过 项目选择器随输入框显示、初始化空仓库、切换到无项目");
            var package=new Windows.ApplicationModel.DataTransfer.DataPackage();
            var sample=await WindowsShare.ReadFile(typeof(Check).Assembly.Location);
            WindowsShare.Attach(package,sample);
            var handle=new System.Windows.Interop.WindowInteropHelper(Window.GetWindow(Root)).EnsureHandle();
            if(!package.GetView().Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems) || WindowsShare.Manager(handle)==null)
                throw new Exception("无法准备系统文件分享");
            Console.WriteLine("通过 绑定分享窗口并准备文件，不打开分享面板、不发送");
            var cfg=new JenkinsConfig{DefaultId=server.Id};
            cfg.Servers.Add(server);
            jenkinsScope="test";
            prefs.Jenkins[jenkinsScope]=cfg;
            Func<ConfigDialog> open=()=>{
                var dialog=BindingDialog(cfg.Jobs.Count>0?"APP":null);
                dialog.WindowStartupLocation=WindowStartupLocation.Manual;
                dialog.Left=-12000;dialog.Top=0;dialog.ShowActivated=false;dialog.Show();
                return dialog;
            };
            var dlg=open();
            var selectors=dlg.Fields.Children.OfType<ComboBox>().ToArray();
            var view=selectors[2];var job=selectors[3];
            selectors[0].Text="APP";
            for(int i=0;i<100 && view.Items.Count==0;i++)await System.Threading.Tasks.Task.Delay(35);
            if(view.Items.Count!=4 || job.Items.Count!=0 || dlg.Submit.IsEnabled || job.IsVisible)throw new Exception("首次打开未仅显示首页视图");
            view.SelectedIndex=0;
            for(int i=0;i<100 && job.Items.Count==0;i++)await System.Threading.Tasks.Task.Delay(35);
            if(job.Items.Count!=2 || dlg.Submit.IsEnabled)throw new Exception("多个任务不应自动选择");
            var originalJobs=job.ItemsSource;
            job.ItemsSource=new[]{"V3.0-product-server-infs-gateway","V3.0-product-server-workflow-model","V3.0-app-plm-vue-project","V3.0-app-vue-admin"};
            job.SelectedIndex=1;
            job.IsDropDownOpen=true;
            await System.Threading.Tasks.Task.Delay(100);
            var jobQuery=(TextBox)job.Template.FindName("SearchTerm",job);
            Func<int,bool> visibleJob=i=>((ComboBoxItem)job.ItemContainerGenerator.ContainerFromIndex(i)).Visibility==Visibility.Visible;
            jobQuery.Text="vue-";
            await System.Threading.Tasks.Task.Delay(80);
            if(visibleJob(0) || visibleJob(1) || !visibleJob(2) || !visibleJob(3) || job.SelectedIndex!=1)
                throw new Exception("构建任务混入不连续匹配项或改变原选择");
            Check.CaptureElement((Border)job.Template.FindName("ChoiceSurface",job),"JenkinsJobSearch",1.25);
            jobQuery.SelectAll();jobQuery.SelectedText="VUE-  plm";
            await System.Threading.Tasks.Task.Delay(80);
            if(!visibleJob(2) || visibleJob(3))throw new Exception("构建任务多词粘贴或大小写匹配不符");
            jobQuery.Text="vue-nothing";
            await System.Threading.Tasks.Task.Delay(80);
            if(((TextBlock)job.Template.FindName("NoMatches",job)).Visibility!=Visibility.Visible)throw new Exception("缺少无匹配提示");
            jobQuery.Clear();
            await System.Threading.Tasks.Task.Delay(80);
            if(!Enumerable.Range(0,4).All(visibleJob))throw new Exception("清空关键词未恢复列表");
            jobQuery.Text="vue-p";
            job.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(job),0,
                System.Windows.Input.Key.Enter){RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});
            if(job.SelectedIndex!=2 || job.IsDropDownOpen)throw new Exception("回车没有选中筛选后的第一项");
            Console.WriteLine("通过 构建任务 vue- 连续匹配、多词输入、清空、无结果、回车确认和保留原选择");
            job.ItemsSource=originalJobs;
            job.SelectedIndex=1;
            Check.CaptureElement((FrameworkElement)dlg.Content,"JenkinsView",1.25);
            view.SelectedIndex=2;view.SelectedIndex=1;
            for(int i=0;i<100 && !dlg.Submit.IsEnabled;i++)await System.Threading.Tasks.Task.Delay(35);
            if((string)job.SelectedItem!="team/app" || !dlg.Submit.IsEnabled || !dlg.Apply())throw new Exception("视图切换未自动定位唯一任务");
            dlg.Close();
            cfg=prefs.Jenkins[jenkinsScope];
            dlg=open();
            for(int i=0;i<100 && !dlg.Submit.IsEnabled;i++)await System.Threading.Tasks.Task.Delay(35);
            if(!dlg.Submit.IsEnabled || cfg.Jobs["APP"].View!="金轮 机电" || (string)dlg.Fields.Children.OfType<ComboBox>().Last().SelectedItem!="team/app")
                throw new Exception("重新编辑未恢复绑定");
            dlg.Close();
            Console.WriteLine("通过 实际绑定窗口仅列视图、多任务手选、快速切换、单任务自动选择与恢复");
        }
        void CheckRail(string expected)
        {
            var names=new[]{"TableView","Planner","Conversations","Local","Workflow","Archives","Settings"};
            var active=names.Where(id=>Equals(Btn(id).Tag,"Active")).ToArray();
            if(active.Length!=1 || active[0]!=expected)throw new Exception("竖栏选中项应为 "+expected+"，实际为 "+String.Join("、",active));
        }
        void CheckRailOnly(string page)
        {
            CheckRail(page);
            Root.UpdateLayout();
            var layout=UI<Grid>("Actions");
            var columns=layout.ColumnDefinitions;
            if(!RailOnly || UI<GridSplitter>("SideDivider").Visibility!=Visibility.Collapsed ||
                Math.Abs(columns[0].ActualWidth-56)>1 || columns[1].ActualWidth>0 ||
                Math.Abs(columns[2].ActualWidth+56-layout.ActualWidth)>1 || UI<Border>("MainRail").ActualWidth<55 ||
                CanSearchSessions(Btn(page)))throw new Exception(page+" 仍占用会话区、分隔条或拦截会话快捷键");
        }
        void CheckSessionPriority(Window win)
        {
            var previous=latest;
            var sample=new List<Entry>();
            Func<string,Entry> task=title=>{
                var e=new Entry{Id=Guid.NewGuid().ToString(),Turn="v1",Title=title,Owned=true,
                    Issue=new IssueLink{Scope="demo",Key="APP-"+(601+sample.Count),Summary=title},
                    Project="workspace",Start=Store.Now,Updated=Store.Now,Status="completed"};
                sample.Add(e);return e;
            };
            var building=task("更新历史天气导出");building.PendingDeployment=true;
            var active=task("检查工作区命令输出");active.Status="inProgress";
            task("修复列宽保存");
            task("调整任务筛选条件").PendingDeployment=true;
            task("切换城市后刷新天气").PendingVerification=true;
            task("为温度曲线增加日期").PendingOnline=true;
            task("补充天气数据示例").Request="待回复";
            task("整理城市对比结果").Unread=true;
            var job=new DeploymentRecord{SubmittedAt=Store.Now};
            var review=new IssueReview{Verified=true,Status="completed",Thread=building.Id,Turn=building.Turn,Issue="demo|"+building.Issue.Key,Deployment=job};
            var side=UI<ColumnDefinition>("SideWidth");
            var priorWidth=side.Width;
            try
            {
                latest=sample;prefs.ThreadReviews[building.Id]=review;
                Action<string> expect=state=>{
                    string actual=SessionState(building,Store.Now);
                    if(actual!=state)throw new Exception("会话构建阶段不符 "+actual+" / "+state);
                };
                starting.Add(review);expect("提交部署中");starting.Remove(review);expect("同步暂停");
                watching.Add(job);expect("核对队列中");job.Queue=815;expect("排队中");
                foreach(int size in new[]{296,228})
                {
                    side.Width=new GridLength(size);
                    RefreshSessions();win.UpdateLayout();
                    var headers=UI<StackPanel>("Priority").Children.OfType<Expander>().Select(b=>((TextBlock)b.Header).Text.Split(' ')[0]);
                    if(SessionOrder.Last()!="已完成" || !headers.SequenceEqual(new[]{"待回复","待验证","待部署","进行中","部署中","已完成"}) ||
                        GroupButtons("Priority").Count()!=sample.Count || SessionState(sample[4],Store.Now)!="待本地验证" ||
                        SessionState(sample[5],Store.Now)!="待线上验证" || SessionState(sample[7],Store.Now)!="待查看")
                        throw new Exception("会话优先级和细分标签不符 "+String.Join(" ",headers));
                    Check.CaptureElement(UI<Border>("Sidebar"),"SessionPriority"+size,1.25);
                }
                job.Number=35;expect("构建中");
                review.Turn="older";expect("待部署");review.Turn=building.Turn;
                review.Issue="other|"+building.Issue.Key;expect("待部署");review.Issue="demo|"+building.Issue.Key;
                building.Request="待批准权限";expect("待批准");building.Request=null;
                job.Result="FAILURE";expect("部署失败");
                job.Result="ABORTED";expect("部署取消");
                job.Result="SUCCESS";building.PendingDeployment=false;building.PendingOnline=true;expect("待线上验证");
                Console.WriteLine("通过 会话分组优先级、待查看、本地和线上验证、构建阶段及跨账号与跨轮次隔离");
            }
            finally
            {
                starting.Remove(review);watching.Remove(job);
                prefs.ThreadReviews.Remove(building.Id);
                latest=previous;side.Width=priorWidth;RefreshSessions();win.UpdateLayout();
            }
        }
        void CheckSessionBadge(Button button,string state)
        {
            var meta=(DockPanel)((StackPanel)button.Content).Children[1];
            var badge=meta.Children.OfType<StackPanel>().Single();
            var icon=(FrameworkElement)badge.Children[0];
            var caption=badge.Children.OfType<TextBlock>().Single();
            var context=meta.Children.OfType<TextBlock>().Single();
            Func<FrameworkElement,double> center=part=>part.TranslatePoint(new Point(0,part.ActualHeight/2),meta).Y;
            double scale=VisualTreeHelper.GetDpi(meta).DpiScaleY;
            if(caption.Text!=state || (icon is Grid)!=(state=="执行中") || caption.ActualWidth<34 ||
                Math.Abs(center(icon)-center(caption))*scale>1.01 || Math.Abs(center(icon)-center(context))*scale>1.01 ||
                context.TranslatePoint(new Point(context.ActualWidth,0),meta).X>icon.TranslatePoint(new Point(),meta).X ||
                caption.TranslatePoint(new Point(caption.ActualWidth,0),meta).X>meta.ActualWidth+1)
                throw new Exception("侧栏 "+state+" 的图标和文字未居中，或被项目、工单号挤占");
        }
        void CheckPlanList()
        {
            string original=planTab,id=Guid.NewGuid().ToString("D");
            var today=DateTime.Today;
            var serializer=new System.Web.Script.Serialization.JavaScriptSerializer();
            var plan=serializer.Deserialize<PlannedTask>("{\"Title\":\"优化城市搜索速度，避免连续输入时重复发送相同请求\",\"Star\":true}");
            if(String.IsNullOrWhiteSpace(plan.Title) || serializer.Serialize(plan).Contains("\"Star\"") ||
               Root.FindName("PlanStar")!=null || Root.FindName("EditPlanStar")!=null)
                throw new Exception("旧版计划需要保留任务并忽略星标");
            plan.Date=today;plan.Scope="天气示例";plan.Key="DEMO-103";
            var saved=new ArchivedChat{Thread=id,Title=plan.Title,Status="completed",Time=Store.Now,
                Issue=new IssueLink{Scope=plan.Scope,Key=plan.Key}};
            prefs.Archives[id]=saved;
            try
            {
                foreach(string mode in new[]{"PlanDay","PlanWeek"})
                {
                    planTab=mode;
                    var list=new StackPanel{Resources=Root.Resources};
                    var preview=new Border{Child=list,Background=Brushes.White};
                    System.Windows.Documents.TextElement.SetFontFamily(preview,Root.FontFamily);
                    var label=mode=="PlanDay"?"今天要做":"本周安排";
                    var rows=PlanGroup(list,label,4);
                    Func<int,int,Entry> result=(hour,minute)=>new Entry{Status="completed",Start=1,
                        End=new DateTimeOffset(today.AddHours(hour).AddMinutes(minute)).ToUnixTimeSeconds()};
                    PlanRow(rows,new PlannedTask{Title="在首页展示未来七天的天气预报",Date=today,Scope="天气示例",Key="DEMO-101",JiraStatus="处理中"},result(17,25),"待验证");
                    PlanRow(rows,new PlannedTask{Title="切换城市后自动刷新空气质量",Date=today,Scope="天气示例",Key="DEMO-102",JiraStatus="处理中"},result(16,3),"待验证");
                    PlanRow(rows,plan,null,"处理中");
                    PlanRow(rows,new PlannedTask{Title="为降雨提醒增加静音时段",Date=today,Scope="天气示例",Key="DEMO-104"},null,"待办");
                    var completed=PlanGroup(list,"已完成",1);
                    var done=new PlannedTask{Title="修复夜间模式下图标对比度不足的问题",
                        Date=today,Scope="天气示例",Key="DEMO-105",Done=true};
                    PlanRow(completed,done,result(15,52),"已完成");
                    foreach(int width in new[]{1034,430,300,790})
                    {
                        preview.Width=width;
                        preview.Padding=new Thickness(width<660?12:20,12,width<660?12:20,16);
                        for(int pass=0;pass<2;pass++)
                        {
                            preview.Measure(new Size(width,Double.PositiveInfinity));
                            preview.Arrange(new Rect(0,0,width,preview.DesiredSize.Height));preview.UpdateLayout();
                        }
                        var archive=Check.Visuals<Button>(rows).Single(x=>Equals(x.ToolTip,"已归档 · 查看归档对话"));
                        var archiveAt=archive.TranslatePoint(new Point(),preview);
                        var archivedRow=(Grid)rows.Children[2];
                        var headline=(TextBlock)archivedRow.FindName("Title");
                        var titleAt=headline.TranslatePoint(new Point(),preview);
                        if(archiveAt.X<titleAt.X || archiveAt.X+archive.ActualWidth>titleAt.X+headline.ActualWidth+1 ||
                           archiveAt.Y<titleAt.Y-2 || archiveAt.Y+archive.ActualHeight>titleAt.Y+headline.ActualHeight+2)
                            throw new Exception("归档图标应和末尾文字一起换行 "+width);
                        double right=-1;
                        foreach(Grid row in rows.Children)
                        {
                            var action=Check.Visuals<Button>(row).Single(x=>Equals(x.Content,"用 AI 处理") || Equals(x.Content,"去验证"));
                            var tail=action.TranslatePoint(new Point(action.ActualWidth,0),preview).X;
                            if(tail>width || (right>0 && Math.Abs(right-tail)>1))throw new Exception("计划操作按钮未对齐 "+width);
                            right=tail;
                            var status=(ContentControl)row.FindName("State");
                            if((status.Visibility==Visibility.Visible)!=(width>660))throw new Exception("计划状态未随宽度调整 "+width);
                            var tools=(StackPanel)row.FindName("Tools");
                            if(tools.Children.Count!=2 || tools.Children.OfType<Button>().Any(x=>x.Opacity!=0 || x.IsHitTestVisible))
                                throw new Exception("计划操作只能保留悬浮编辑和移出");
                        }
                        var body=Check.Visuals<Button>(completed).Single();
                        var mark=(ContentControl)((Grid)completed.Children[0]).FindName("Marker");
                        if(body.Name!="Open" || mark.IsHitTestVisible || Math.Abs(completed.ActualWidth-body.ActualWidth)>1 ||
                            Math.Abs(completed.ActualHeight-body.ActualHeight)>1 ||
                            Check.Visuals<TextBlock>(completed).Any(t=>t.TextDecorations!=null && t.TextDecorations.Count>0))
                            throw new Exception("已完成任务应整行只读，移除删除线和其他操作");
                        foreach(var point in new[]{new Point(20,22),new Point(70,20),new Point(completed.ActualWidth-10,completed.ActualHeight-10)})
                        {
                            // 离屏控件没有窗口输入源，命中测试需和 WPF 鼠标一样略过纯装饰图形。
                            DependencyObject hit=null;
                            VisualTreeHelper.HitTest(completed,node=>node is UIElement && !((UIElement)node).IsHitTestVisible
                                ?HitTestFilterBehavior.ContinueSkipSelfAndChildren:HitTestFilterBehavior.Continue,
                                resultHit=>{hit=resultHit.VisualHit;return HitTestResultBehavior.Stop;},new PointHitTestParameters(point));
                            while(hit!=null && !(hit is Button))hit=VisualTreeHelper.GetParent(hit);
                            if(hit!=body)throw new Exception("已完成行对勾、标题和右侧空白都应打开详情 "+width+" "+point);
                        }
                        if(mode=="PlanDay" && width!=790)Check.CaptureElement(preview,"PlanList"+width);
                    }
                    var toggle=(Button)((DockPanel)list.Children[0]).Children[0];
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(rows.Visibility!=Visibility.Collapsed || completed.Visibility!=Visibility.Visible ||
                       PlanGroup(new StackPanel(),label,4).Visibility!=Visibility.Collapsed)
                        throw new Exception("计划分组刷新后应保留独立的折叠状态");
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(rows.Visibility!=Visibility.Visible)throw new Exception("折叠分组未展开");
                    var line=(Grid)rows.Children[2];
                    foreach(Button tool in ((StackPanel)line.FindName("Tools")).Children)ActionIcons.ShowRowAction(tool,true);
                    Check.CaptureElement(preview,"PlanHover"+mode.Substring(4),1.25);
                    var archiveButton=Check.Visuals<Button>(rows).Single(x=>Equals(x.ToolTip,"已归档 · 查看归档对话"));
                    archiveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(UI<Border>("ArchivePage").Visibility!=Visibility.Visible ||
                        (plan.Key==null?archivePlan!=plan.Id:archiveKey!=plan.Key))throw new Exception("归档图标未打开对应的归档记录");
                    CloseArchives();
                    saved.Issue=null;saved.Plan=plan.Id;plan.Key=null;plan.Scope=null;
                }
                Console.WriteLine("通过 计划分组、旧星标兼容、标题归档、宽窄切换、悬浮操作和完成行只读");
            }
            finally{planTab=original;prefs.Archives.Remove(id);CloseArchives();}
        }
        internal async System.Threading.Tasks.Task CheckSidebarPreview(Panel panel,string repo)
        {
            NewChat();
            var results=new ChatView(folder:repo);
            try{results.CheckTurnSummary();}finally{results.Dispose();}
            await current.CheckRecording(panel.Window);
            current.CheckQuestions();
            var width=UI<ColumnDefinition>("SideWidth");
            if(width.Width.Value!=296 || UI<Grid>("SessionSearch").Visibility!=Visibility.Collapsed)
                throw new Exception("侧栏宽度或默认搜索状态不符");
            CheckRail("Conversations");
            var list=new List<Entry>();
            foreach(var title in new[]{"检查工作区命令输出","工艺增加行号","修复表格按键刷新","修复列宽保存"})
                list.Add(new Entry{Id=Guid.NewGuid().ToString(),Title=title,DirectoryPath=repo,Project="workspace",Status=list.Count==0?"inProgress":"completed",Start=Store.Now,Updated=Store.Now,Turn="1",Owned=list.Count==1,Originator=list.Count==0 || list.Count==3?"ChatGPT Desktop":null});
            list[1].Issue=new IssueLink{Key="APP-312",Scope="test",Summary=list[1].Title};
            list[1].PendingVerification=true;
            latest=list;Rebuild();
            var groups=UI<StackPanel>("Priority").Children.OfType<Expander>().ToArray();
            if(groups.Length!=3 || GroupButtons("Priority").Count()!=4)throw new Exception("会话未按状态分组");
            var search=Box("Search");
            Func<Expander> doneGroup=()=>{
                var activeGroups=UI<StackPanel>("Priority").Children.OfType<Expander>().ToArray();
                var done=activeGroups.SingleOrDefault(g=>((StackPanel)g.Content).Children.OfType<Button>().Any(b=>Convert.ToString(b.ToolTip).Contains(list[2].Title)));
                if(done==null)throw new Exception("找不到已完成会话。搜索词 "+search.Text+"，分组 "+String.Join("、",activeGroups.Select(g=>((TextBlock)g.Header).Text)));
                return done;
            };
            if(doneGroup().IsExpanded || !foldedStates.Contains("Mine|已完成") || foldedStates.Any(id=>id.EndsWith("|已完成 · 未确认")))
                throw new Exception("已完成默认折叠不应影响未确认的回复");
            panel.Window.UpdateLayout();
            Check.CaptureElement(UI<Border>("Sidebar"),"SessionsCompletedCollapsed",1.25);
            doneGroup().IsExpanded=true;RefreshSessions();
            if(!doneGroup().IsExpanded)throw new Exception("手动展开后刷新又收起了已完成会话");
            doneGroup().IsExpanded=false;search.Text=list[2].Title;RefreshSessions();
            if(!doneGroup().IsExpanded)throw new Exception("搜索时没有展开已完成的匹配项");
            search.Text="";RefreshSessions();
            if(doneGroup().IsExpanded)throw new Exception("清空搜索后未恢复折叠");
            doneGroup().IsExpanded=true;groups=UI<StackPanel>("Priority").Children.OfType<Expander>().ToArray();
            Console.WriteLine("通过 已完成分组默认折叠、手动展开后保持、搜索临时展开并恢复");
            CheckSessionPriority(panel.Window);
            var searchRow=UI<Grid>("SessionSearch");
            var find=Btn("FindSession");
            var add=Btn("New");
            var nav=UI<ScrollViewer>("NavScroll");
            var heading=Label("SessionTitle");
            if(CanSearchSessions(Box("PlanTitle")) || CanSearchSessions(Body) || !CanSearchSessions(Btn("Conversations")))
                throw new Exception("会话搜索快捷键抢占编辑框，或无法从导航使用");
            foreach(int size in new[]{228,296})
            {
                width.Width=new GridLength(size);
                panel.Window.UpdateLayout();
                var sessionBar=UI<Border>("SessionTitleBar");
                var chatBar=(Border)current.Root.FindName("ChatTitleBar");
                if(sessionBar.ActualHeight>=64 || Math.Abs(sessionBar.ActualHeight-chatBar.ActualHeight)>1 ||
                    Math.Abs(chatBar.TranslatePoint(new Point(),sessionBar).Y)>1)
                    throw new Exception("会话栏和聊天标题栏未对齐 "+size+" / "+sessionBar.ActualHeight+" / "+chatBar.ActualHeight);
                var rows=GroupButtons("Priority").ToArray();
                CheckSessionBadge(rows[0],"待本地验证");CheckSessionBadge(rows[1],"执行中");
                Check.CaptureElement(UI<Border>("Sidebar"),"SessionSidebar"+size,1.5);
                Point addAt=add.TranslatePoint(new Point(),Root);
                Point listAt=nav.TranslatePoint(new Point(),Root);
                Point titleAt=heading.TranslatePoint(new Point(),Root);
                double end=find.TranslatePoint(new Point(find.ActualWidth,0),Root).X;
                find.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(SystemParameters.ClientAreaAnimation && !(searchRow.Clip is RectangleGeometry))
                    throw new Exception("搜索框未从按钮位置向左揭开");
                await Task.Delay(180);
                search.Text="app-312";
                panel.Window.UpdateLayout();
                Point start=search.TranslatePoint(new Point(),Root);
                if(searchRow.Visibility!=Visibility.Visible || find.Visibility!=Visibility.Collapsed || heading.Visibility!=Visibility.Collapsed ||
                    Math.Abs(start.Y+search.ActualHeight/2-addAt.Y-add.ActualHeight/2)>1 || start.X>titleAt.X+1 ||
                    Math.Abs(start.X+search.ActualWidth-end)>1 || (add.TranslatePoint(new Point(),Root)-addAt).Length>1 ||
                    (nav.TranslatePoint(new Point(),Root)-listAt).Length>1)
                    throw new Exception("搜索框未在标题行向左展开，或挤动了加号和列表 "+size);
                if(GroupButtons("Priority").Count()!=1 || Label("SessionMatches").Text!=(size==228?"1 条":"1 条匹配的会话") ||
                    !GroupButtons("Priority").Single().ToolTip.ToString().Contains("工艺增加行号"))
                    throw new Exception("工单号搜索或搜索结果数量不正确");
                var close=Btn("ClearSessionSearch");
                var hover=(Border)close.Template.FindName("Hover",close);
                Point center=hover.TranslatePoint(new Point(hover.ActualWidth/2,hover.ActualHeight/2),searchRow);
                if(close.ActualWidth<24 || close.ActualHeight<24 || hover.ActualWidth!=20 || hover.ActualHeight!=20 ||
                    Math.Abs(center.Y-searchRow.ActualHeight/2)>1 || Math.Abs(searchRow.ActualWidth-center.X-15)>1)
                    throw new Exception("关闭搜索图标未居中或悬停背景紧贴输入框");
                Check.CaptureElement(UI<Border>("Sidebar"),size==228?"SessionSearch228":"SessionSearch",1.5);
                if(size==228)Btn("ClearSessionSearch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else
                {
                    var escape=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(search),0,Key.Escape)
                        {RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent};
                    search.RaiseEvent(escape);
                    if(!escape.Handled)throw new Exception("Esc 未被侧栏搜索处理");
                }
                if(search.Text!="" || searchRow.Visibility!=Visibility.Collapsed || heading.Visibility!=Visibility.Visible ||
                    find.Visibility!=Visibility.Visible || GroupButtons("Priority").Count()!=4)
                    throw new Exception("关闭搜索未恢复标题、放大镜及会话");
            }
            Btn("Mine").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckRail("Conversations");
            if(Btn("AddSite").Visibility!=Visibility.Visible || UI<DockPanel>("JiraTools").Visibility!=Visibility.Visible ||
                UI<DockPanel>("Results").Visibility==Visibility.Visible || settings)throw new Exception("未登录时 Jira 筛选应显示账号操作并停留在会话");
            Btn("Chats").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Console.WriteLine("通过 默认与窄栏状态图文对齐、工单号搜索、Esc 收起和未登录筛选");
            await current.VerifyFileBrowser(panel,repo);
            await current.CheckGallery(panel.Window);
            UI<StackPanel>("Priority").Children.OfType<Expander>().Last().IsExpanded=false;Rebuild();
            if(UI<StackPanel>("Priority").Children.OfType<Expander>().Last().IsExpanded)throw new Exception("折叠状态丢失");
            Check.Snapshot(panel.Window,"Folded");
            Console.WriteLine("通过 多来源会话按状态分组和折叠");
            var recent=latest;
            var originalHistory=workspaceHistory;
            try
            {
                Btn("Local").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                CheckRail("Local");
                if(Label("SessionTitle").Text!="工作区" || UI<DockPanel>("SessionFilters").Visibility!=Visibility.Collapsed)
                    throw new Exception("工作区标题或会话筛选显示不符");
                workspaceRequest++;
                var examples=new List<Entry>();
                foreach(var n in Enumerable.Range(0,9))
                {
                    var path=n<7?@"D:\code\uds-plm-vue-project":@"D:\code\uds-plm-vue-project2";
                    examples.Add(new Entry{Id=Guid.NewGuid().ToString(),Turn="1",Title=new[]{"查找 ChatGPT 任务聚合插件","修复 BomView 粘贴行参数数量错误","检查表格排序和折叠","处理批量编辑逻辑","查看当前分支","历史项目说明","工作区记录","修复添加 BOM 行后表格不刷新","同步指定提交"}[n],
                        ProjectRoot=path,DirectoryPath=path+@"\src",Project=Path.GetFileName(path),Updated=Store.Now-n,Start=Store.Now-n,
                        Originator="ChatGPT Desktop",Owned=n!=0,Status=n==0?"inProgress":"completed"});
                }
                examples.Add(new Entry{Id=Guid.NewGuid().ToString(),Title="讨论下周计划",DirectoryPath=Path.Combine(Store.SettingsDir,"Chats"),
                    Updated=Store.Now+20,Status="completed",Owned=true,Turn="1"});
                examples.Add(new Entry{Id=Guid.NewGuid().ToString(),Title="整理会议纪要",DirectoryPath=@"D:\temp\chat",
                    Updated=Store.Now+10,Status="completed",Originator="ChatGPT Desktop",Turn="1"});
                latest=examples.Take(2).ToList();
                workspaceHistory=examples.AsEnumerable().Reverse().ToList();
                Rebuild();
                Check.Snapshot(panel.Window,"WorkspaceThreads");
                Check.CaptureElement(UI<Border>("Sidebar"),"WorkspaceSidebar",1.25);
                var projectGroups=UI<StackPanel>("Issues").Children.OfType<Expander>().ToArray();
                Func<Entry,DockPanel> threadRow=e=>(DockPanel)GroupButtons("Issues").Single(b=>b.Tag==e).Content;
                if(threadRow(examples[0]).Children.Count!=2 || threadRow(examples[1]).Children.Count!=1 ||
                    !(threadRow(examples[1]).Children[0] is TextBlock) || threadRow(examples.Last()).Children.Count!=1)
                    throw new Exception("完成已读的标题应占满整行，执行中应保留动画");
                examples[1].Unread=true;
                Rebuild();
                if(threadRow(examples[1]).Children.Count!=2 || !Equals(((FrameworkElement)threadRow(examples[1]).Children[0]).ToolTip,"待查看"))
                    throw new Exception("工作区没有显示未读提醒");
                examples[1].Unread=false;
                Rebuild();
                var doneBadge=(StackPanel)SessionBadge(examples[1]);
                if(threadRow(examples[1]).Children.Count!=1 || doneBadge.Children.Count!=1 ||
                    doneBadge.Children.OfType<TextBlock>().Single().Text!="已完成")
                    throw new Exception("阅读后工作区提醒未消失，或会话和 Jira 状态文字缺失");
                Console.WriteLine("通过 工作区已读后释放图标宽度，会话和 Jira 只保留已完成文字");
                foreach(var pending in new[]{new Entry{Status="completed",PendingVerification=true},new Entry{Status="completed",PendingOnline=true},
                    new Entry{Status="completed",PendingDeployment=true},new Entry{Request="待批准权限"},new Entry{Request="待回复"},
                    new Entry{Status="interrupted",Unread=true},new Entry{Status="failed",Unread=true}})
                    if(SessionBadge(pending,true)==null)throw new Exception("需要处理或查看的会话缺少提示 "+pending.Label(Store.Now));
                foreach(var quiet in new[]{new Entry{Status="ready"},new Entry{Status="interrupted"},new Entry{Status="failed"},new Entry{Request="可能需要回复"}})
                    if(SessionBadge(quiet,true)!=null)throw new Exception("无需查看的记录不应一直显示提示 "+quiet.Label(Store.Now));
                Console.WriteLine("通过 待验证、部署、审批、回复和未读错误保留提示，已查看的提醒隐藏");
                var buttons=GroupButtons("Issues").Where(b=>b.Tag is Entry).Select(b=>(Entry)b.Tag);
                if(!Equals(Btn("Local").Tag,"Active") || Btn("Chats").Tag!=null || projectGroups.Length!=3 || !Label("ListInfo").Text.EndsWith("工作区 2") ||
                    !UI<WrapPanel>("MetricBar").Children.OfType<Button>().First().Content.ToString().EndsWith("1") ||
                    (string)((DockPanel)projectGroups.Last().Header).ToolTip!="未设置工作区" ||
                    !buttons.SequenceEqual(examples.Take(5).Concat(examples.Skip(7))))throw new Exception("工作区未按项目归类或未将未设置组置后");
                GroupButtons("Issues").Single(b=>b.Content as string=="展开显示").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!GroupButtons("Issues").Where(b=>b.Tag is Entry).Select(b=>(Entry)b.Tag).SequenceEqual(examples))throw new Exception("展开后缺少旧会话");
                Btn("FindSession").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Box("Search").Text="历史项目说明";
                if(GroupButtons("Issues").Single().Tag!=examples[5])throw new Exception("工作区搜索遗漏历史会话");
                Settings(true);CheckRailOnly("Settings");
                Btn("Local").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                panel.Window.UpdateLayout();
                if(RailOnly || search.Text!="历史项目说明" || Math.Abs(width.ActualWidth-296)>1)
                    throw new Exception("从设置返回工作区未还原搜索及宽度");
                OpenPlans();CheckRailOnly("Planner");
                Btn("Local").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                panel.Window.UpdateLayout();
                CheckRail("Local");
                if(RailOnly || Math.Abs(width.ActualWidth-296)>1 || search.Text!="历史项目说明" ||
                    GroupButtons("Issues").Single().Tag!=examples[5])throw new Exception("从计划返回工作区丢失侧栏宽度或搜索条件");
                Console.WriteLine("通过 工作区按原始项目归类、去重、最近五条、展开及搜索历史");
                latest=new List<Entry>{examples[0],examples[1],examples[7],examples[2],examples[8],examples[3]};
                examples[7].Updated=examples[2].Updated;
                examples[2].Updated-=1;
                examples[3].Issue=new IssueLink{Key="APP-316",Scope="test",Summary=examples[3].Title};
                examples[3].PendingVerification=true;
                foldedStates.Remove("Chats|已完成");
                Btn("Conversations").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                CheckRail("Conversations");
                if(search.Text!="" || searchRow.Visibility!=Visibility.Collapsed || Label("SessionTitle").Text!="会话" ||
                    UI<DockPanel>("SessionFilters").Visibility!=Visibility.Visible)throw new Exception("切回会话未重置侧栏搜索和筛选");
                var statusGroups=UI<StackPanel>("Priority").Children.OfType<Expander>().ToArray();
                var ordered=GroupButtons("Priority").Select(b=>b.ToolTip.ToString().Split('\n')[0]).ToArray();
                if(!Equals(Btn("Chats").Tag,"Active") || Btn("Local").Tag!=null || UI<StackPanel>("Issues").Children.Count!=0 ||
                    statusGroups.Length!=3 || !statusGroups.All(g=>g.Header is TextBlock) ||
                    !ordered.SequenceEqual(new[]{3,0,1,2,7,8}.Select(i=>IssueTitle(examples[i]))))
                    throw new Exception("会话应先按状态分组，同一状态内按照工作区和最近活动排列 "+String.Join("|",ordered));
                Check.Snapshot(panel.Window,"ThreadsByStatus");
                Check.CaptureElement(UI<Border>("Sidebar"),"ChatsSidebar",1.25);
                Console.WriteLine("通过 点击工作区和会话切换视图，未设置项置底，状态优先且同项目相邻");
            }
            finally{latest=recent;workspaceHistory=originalHistory;Module("Chats");}
            await CheckIssueTabs(panel.Window,repo);
        }
        async Task CheckIssueTabs(Window window,string folder)
        {
            client=new JiraClient("http://127.0.0.1:2","demo","demo");
            var task=new Ticket{Key="APP-312",Project="APP",Summary="工艺表格增加行号"};
            tickets.Add(task);details[task.Key]=task;
            var link=new IssueLink{Key=task.Key,Summary=task.Summary,Scope=client.Scope};
            var recent=new Entry{Id=Guid.NewGuid().ToString(),Turn="test",Title="检查表格排序和行号",Issue=link,Start=Store.Now-60,Status="completed",Owned=true,DirectoryPath=folder};
            var past=new ArchivedChat{Thread=Guid.NewGuid().ToString(),Title="工艺表格行号初版",Issue=link,Status="completed",Time=Store.Now,LastExchange=Store.Now-500,Folder=folder};
            prefs.Archives.Add(past.Thread,past);
            latest=new List<Entry>{recent};
            Reset();Module("Mine");selected=task;Layout(true);
            var newest=IssueHistoryEntries(task.Key).First();
            if(newest.Id!=recent.Id)throw new Exception("默认对话未按实际消息时间排序");
            MountWork(null,task,newest);
            var first=current;
            Action<string> press=name=>((Button)current.Root.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            press("CloseIssueTab");
            if(Btn("ExpandChat").Visibility!=Visibility.Visible || UI<ContentControl>("ChatHost").Visibility==Visibility.Visible)
                throw new Exception("关闭最后页签未折叠");
            Btn("ExpandChat").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            if(current!=first || current.IssueTabClosed || !ChatVisible)throw new Exception("折叠后未恢复原会话");
            press("IssueHistory");await Task.Delay(100);
            var popup=(Popup)((Button)current.Root.FindName("IssueHistory")).Tag;
            var card=(Border)popup.Child;
            Check.CaptureElement(card,"IssueHistory",1.25);
            var options=((StackPanel)((ScrollViewer)card.Child).Content).Children.OfType<Button>().ToArray();
            if(options.Length!=2)throw new Exception("历史会话列表缺项或重复");
            options[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
            if(!current.Archived || current==first || ((StackPanel)current.Root.FindName("SideTabs")).Children.Count!=2 ||
                !((Button)current.Root.FindName("ForkChat")).IsVisible)throw new Exception("历史未独立打开或缺少归档分支入口");
            Check.CaptureElement((Border)current.Root.FindName("TabBar"),"IssueChatTabs",1.25);
            var branch=new Entry{Id=Guid.NewGuid().ToString(),Title="分支 · 工艺表格行号初版",DirectoryPath=folder,Issue=link,Owned=true,Updated=Store.Now,Status="completed"};
            OpenFork(current,branch);
            if(current.Archived || current.ThreadId!=branch.Id || !prefs.Archived(past.Thread) || prefs.IssueChats[branch.Id].Key!=task.Key)
                throw new Exception("分支未继承正确工单或影响了原归档");
            Console.WriteLine("通过 工单最新会话、关闭折叠和恢复、历史独立标签与归档分支挂载");
            var originalReview=new IssueReview{Thread=recent.Id,Turn=recent.Turn,Issue=IssueId(task.Key),Status="completed"};
            prefs.ThreadReviews[recent.Id]=originalReview;
            var follow=new TaskNotice{Title="APP-312 · 本地提交失败",Kind="delivery"}.ForReview(originalReview);
            if(NoticeReview(follow)!=originalReview || !ReplyCurrent(follow,originalReview))throw new Exception("未关联原任务的交付通知");
            await OpenNoticeConversation(follow,NoticeReview(follow));
            if(current!=first || current.ThreadId!=recent.Id || selected.Key!=task.Key)throw new Exception("通知跳到了同一任务的其他分支");
            originalReview.Turn="updated";
            if(ReplyCurrent(follow,originalReview))throw new Exception("轮次变化后仍允许发送过期指令");
            prefs.ThreadReviews.Remove(recent.Id);
            MountWork(null,task,branch);
            Console.WriteLine("通过 同一工单分支切换后回到通知原对话，过期轮次拒绝发送");
            foreach(var item in new[]{task,new Ticket{Key="APP-483",Project="APP",Summary="前端添加导出收集结果按钮"}})
            {
                details[item.Key]=item;
                var record=new IssueReview{Thread=item==task?recent.Id:branch.Id,Issue=IssueId(item.Key),Verified=true,Status="completed",DeliveryTarget="origin/main",DeliveryHead="abc"};
                prefs.IssueReviews[record.Issue]=record;
            }
            activeMetric="待部署";Counts();window.UpdateLayout();
            if(UI<WrapPanel>("MetricItems").Children.Count!=2 || UI<Grid>("Split").Visibility!=Visibility.Collapsed)
                throw new Exception("待部署卡片数量或隐藏对话异常");
            Check.CaptureElement(UI<DockPanel>("Work"),"DeploymentCards",1);
            Btn("ReturnMetric").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!ChatVisible || current.ThreadId!=branch.Id)throw new Exception("未从卡片恢复当前对话");
            Console.WriteLine("通过 待部署卡片独占内容区、返回恢复当前对话");
            CheckWorktreeCards();
            await current.CheckTabOverflow();
            var another=new Ticket{Key="APP-725",Project="APP",Summary="并行处理历史工单"};
            details[another.Key]=another;
            var shared=new IssueLink{Scope=client.Scope,Key=another.Key,Summary=another.Summary};
            Func<string,Entry> fresh=status=>new Entry{Id=Guid.NewGuid().ToString(),Turn=Guid.NewGuid().ToString(),Status=status,
                Start=Store.Now-80,Title="外部会话",DirectoryPath=folder,Originator="Codex Desktop"};
            var running=fresh("inProgress");running.Issue=shared;
            var child=fresh("ready");child.Issue=shared;child.Title="分支 · 并行处理";
            Reset();Module("Mine");selected=another;Layout(true);latest=new List<Entry>{running};
            MountWork(null,another,running);
            var runningView=current;
            OpenFork(runningView,child);Sync(new List<Entry>{running});window.UpdateLayout();
            Func<string,bool> marked=text=>Check.Visuals<Border>((StackPanel)current.Root.FindName("SideTabs")).Any(b=>
                b.Visibility==Visibility.Visible && System.Windows.Automation.AutomationProperties.GetName(b)==text);
            if(runningView.IssueTabClosed || current.ThreadId!=child.Id || ProgressLabel(IssueId(another.Key))!="处理中" || !marked("对话执行中"))
                throw new Exception("运行中创建分支没有保留活动的后台页签或正确汇总");
            child.Start=Store.Now+1;child.Status="completed";child.Unread=true;
            running.Request="待批准权限";var both=new List<Entry>{running,child};
            ChatView.Sync(both);Sync(both);window.UpdateLayout();
            if(ProgressLabel(IssueId(another.Key))!="待回复" || Btn("VerifyAi").IsVisible)
                throw new Exception("后台请求审批时工单错误地进入验证");
            running.Status="completed";running.Unread=true;running.Request=null;
            ChatView.Sync(both);Sync(both);window.UpdateLayout();
            await Task.Delay(60);window.UpdateLayout();
            if(ProgressLabel(IssueId(another.Key))!="待验证")throw new Exception("并行分支未进入验证，实际状态 "+ProgressLabel(IssueId(another.Key)));
            if(!marked("已完成，未查看"))throw new Exception("后台对话完成后未标记未读 "+runningView.CheckedSignal+"，页签 "+String.Join(" ",Check.Visuals<Border>((StackPanel)current.Root.FindName("SideTabs")).Select(b=>System.Windows.Automation.AutomationProperties.GetName(b))));
            Console.WriteLine("通过 并行工单分支保留双页签，运行、审批和完成未读按两条会话汇总");
            Reset();Module("Chats");
            var idle=fresh("completed");var forked=fresh("ready");
            latest=new List<Entry>{idle};ShowThread(idle);
            var idleView=current;
            OpenFork(idleView,forked);Sync(new List<Entry>{idle});window.UpdateLayout();
            if(!idleView.IssueTabClosed || current.ThreadId!=forked.Id || ScopedEntries().Any(e=>e.Id==idle.Id) ||
                !TabHistory(current).Any(e=>e.Id==idle.Id) || LatestFork(idle).Id!=forked.Id)throw new Exception("外部会话创建分支后没有保留历史并默认展示分支");
            OpenEntry(idle);window.UpdateLayout();
            if(current.ThreadId!=forked.Id)throw new Exception("重新打开已转入历史的入口未进入最新分支");
            Console.WriteLine("通过 外部已结束会话转入历史，刷新与重新进入均展示新分支");
            await CheckWorkspaceMenu(folder);
            Settings(true);
            var oldWidth=window.Width;
            foreach(int w in new[]{1120,530})
            {
                window.Width=w;window.UpdateLayout();
                if(UI<RadioButton>("GeneralTab").IsChecked!=true || !Btn("PickRoot").IsVisible || !Btn("ScanTrees").IsVisible || !Flag("Notify").IsVisible ||
                    UI<DockPanel>("AccountContext").IsVisible)throw new Exception("通用设置没有同时显示两个分组");
                Check.CaptureElement(UI<DockPanel>("Preferences"),"GeneralSettings"+w,1.25);
            }
            window.Width=oldWidth;Settings(false);window.UpdateLayout();
            CheckRequestBadges(folder);
            await CheckDraftGroup(task,recent);
            CheckFirstMessageWorkspace(task,folder);
        }
        void CheckFirstMessageWorkspace(Ticket task,string repo)
        {
            string folder=Directory.CreateDirectory(Path.Combine(repo,"restart-test")).FullName;
            var parent=new Entry{Id=Guid.NewGuid().ToString(),Turn="initial",Title="初次请求",Start=Store.Now-60,
                Owned=true,Status="completed",DirectoryPath=folder,Issue=new IssueLink{Scope=client.Scope,Key=task.Key,Summary=task.Summary}};
            var w=new Workspace{Tag=Guid.NewGuid().ToString("N"),Key=task.Key,Scope=client.Scope,Repository=repo,
                Branch="codex/test",BaseRef="refs/heads/main",Folder=folder,ThreadId=parent.Id,TurnId=parent.Turn,Accepted=true};
            book.All.Add(w);latest=new List<Entry>{parent};
            Reset();Module("Mine");selected=task;workspace=w;Layout(true);
            MountWork(w,task,parent);
            var old=current;
            old.CheckedOutBranch=w.Branch;
            RestartFromFirst(old,"补充验证步骤");
            var next=current;
            if(next==old || next.HasSession || next.UnsentContent!="补充验证步骤" || next.Folder!=folder ||
                next.IssueWorkspace!=w || next.CheckedOutBranch!=w.Branch || next.DraftTicket!=task ||
                w.ThreadId!=parent.Id || !w.Accepted || !HasWorkspaceDraft(w) || !OtherWorkspaceUsers(w))
                throw new Exception("首条编辑未独立建稿或覆盖了原会话");
            parent.Request="待确认";
            bool stopped=false;
            try{next.CheckRestart();}catch(IOException){stopped=true;}
            if(!stopped)throw new Exception("原会话待回复时不应接管工作树");
            parent.Request=null;next.CheckRestart();
            var id=Guid.NewGuid().ToString();
            next.AcceptRestartForCheck(id);
            if(w.ThreadId!=id || w.Accepted || !prefs.HistoryOnly(parent.Id,parent.Turn) || OtherWorkspaceUsers(w))
                throw new Exception("新会话回执后未正确区分历史记录和工作树占用");
            parent.Turn="other";
            if(!OtherWorkspaceUsers(w))throw new Exception("原会话有新进展时未保护目录");
            latest.Clear();
            if(!IssueHistoryEntries(task.Key).Any(e=>e.Id==parent.Id) || !Preferences.Load(prefsFile).Forks.ContainsKey(id))
                throw new Exception("历史会话在列表滚动后丢失");
            old.Draft="其他输入";
            if(!OtherWorkspaceUsers(w))throw new Exception("原会话草稿未保护");
            Console.WriteLine("通过 首条编辑继承 Jira 工作树与分支，发送前保留原记录，回执后历史可找回，其他活动和草稿受保护");
        }
        async Task CheckDraftGroup(Ticket issue,Entry existing)
        {
            ChatView.CheckDraftOrigins(InlinePrompt.Owner.Window,client);
            var side=UI<ColumnDefinition>("SideWidth");
            var initial=side.Width;
            Func<string,Button[]> drafts=panel=>{
                Root.UpdateLayout();
                var group=UI<StackPanel>(panel).Children.OfType<Expander>().FirstOrDefault();
                if(group==null || !((TextBlock)group.Header).Text.StartsWith("草稿"))return new Button[0];
                return ((StackPanel)group.Content).Children.OfType<Grid>().Select(g=>(Button)g.Children[0]).ToArray();
            };
            Action<string,string> choose=(panel,prefix)=>drafts(panel).Single(b=>b.ToolTip.ToString().StartsWith(prefix)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            latest.Add(existing);
            Reset();Module("Mine");selected=issue;Layout(true);
            MountWork(null,issue,existing);
            var history=current;
            history.Draft="继续核对之前的结果";
            StartIssueDraft();
            var first=current;
            if(first.UnsentContent!="")throw new Exception("工单上下文错误计入草稿");
            const string prefill="请处理工单\n参考 @\"./sample.cs\"";
            first.SetSuggestedDraft(prefill);RefreshSessions();
            if(first.UnsentContent!="" || drafts("JiraThreads").Length!=0)throw new Exception("自动预填正文与文件引用误入草稿分组");
            first.Draft=prefill+"，先检查导出";RefreshSessions();
            if(drafts("JiraThreads").Length!=1)throw new Exception("修改预填正文后没有草稿");
            first.Draft=prefill.Replace("\n","\r\n");RefreshSessions();
            if(drafts("JiraThreads").Length!=0)throw new Exception("还原原文或仅改变换行后仍有草稿");
            first.Draft="核对导出表格的字段映射\n保留第二行";
            StartIssueDraft();
            var second=current;
            second.AddDraftFileForCheck();
            NewChat();
            var local=current;
            local.Draft="  ";
            RefreshSessions();
            if(drafts("Priority").Length!=2)throw new Exception("空白、附件或同工单草稿计数不正确 "+drafts("Priority").Length);
            local.Draft="补充工作区的运行命令";
            // 等待真实的侧栏刷新，避免离屏窗口繁忙时固定延时先于后台优先级的计时器完成。
            Func<bool> inFront=()=>drafts("Priority").Length==3 && drafts("Priority")[0].ToolTip.ToString().StartsWith(local.Draft);
            for(int i=0;i<40 && !inFront();i++)await Task.Delay(50);
            if(!inFront())throw new Exception("编辑后草稿未自动置顶 "+drafts("Priority").Length+" "+draftTimer.IsEnabled);
            if(GroupButtons("Priority").Count()!=latest.Count || drafts("Priority").Any(b=>b.ToolTip.ToString().Contains(history.Draft)))
                throw new Exception("已发送过的会话被列为新草稿");
            foreach(int size in new[]{296,228})
            {
                side.Width=new GridLength(size);Root.UpdateLayout();
                Check.CaptureElement(UI<StackPanel>("Priority"),"SessionDrafts"+size,1.5);
            }
            side.Width=initial;
            Module("Mine");RefreshSessions();
            if(drafts("JiraThreads").Length!=2)throw new Exception("Jira 筛选草稿不正确");
            choose("JiraThreads","核对导出");
            if(current!=first || selected.Key!=issue.Key || !current.Draft.Contains("保留第二行"))throw new Exception("同工单草稿串入最新对话");
            choose("JiraThreads","附件");
            if(current!=second || !current.HasManualFiles)throw new Exception("附件草稿未恢复");
            Action<string,string> remove=(prefix,button)=>{
                var row=(Grid)drafts("JiraThreads").Single(b=>b.ToolTip.ToString().StartsWith(prefix)).Parent;
                Root.Dispatcher.BeginInvoke(new Action(()=>((Button)InlinePrompt.Owner.Window.FindName(button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
                ((Button)row.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            remove("附件","Dismiss");
            if(!second.HasManualFiles)throw new Exception("取消后附件草稿丢失");
            remove("附件","Confirm");
            if(second.HasManualFiles || drafts("JiraThreads").Length!=1 || history.Draft!="继续核对之前的结果" ||
                !latest.Contains(existing) || first.Draft.Length==0 || prefs.Archived(existing.Id))throw new Exception("删除草稿影响其他对话或历史");
            remove("核对导出","Confirm");
            if(first.Draft!="" || current!=second)throw new Exception("未清空后台草稿或错误切换会话");
            history.Draft="";Module("Chats");RefreshSessions();
            var work=new Workspace{Scope="local",Tag=Guid.NewGuid().ToString("N")};
            string originalKey=chats.Single(p=>p.Value==local).Key;
            chats.Remove(originalKey);
            BindWorkspaceChat(work,local);
            BindWorkspaceChat(work,history);
            if(chats[Identity(work)]!=history || !chats.ContainsValue(local))throw new Exception("工作区切换会话后草稿失去入口");
            chats.Remove(Identity(work));
            Box("Search").Text="运行命令";RefreshSessions();
            if(drafts("Priority").Length!=1)throw new Exception("草稿搜索错误");
            choose("Priority","补充工作区");
            if(current!=local || selected!=null || local.Draft!="补充工作区的运行命令")throw new Exception("本地草稿丢失");
            current.Draft="";
            for(int i=0;i<40 && drafts("Priority").Length!=0;i++)await Task.Delay(50);
            if(drafts("Priority").Length!=0)throw new Exception("清空后还有草稿分组");
            Console.WriteLine("通过 草稿置顶、同工单多条新草稿、跳过已有会话、附件、搜索、取消与确认删除及保留历史");
            Box("Search").Clear();
            await CheckPausedGroup();
        }
        async Task CheckPausedGroup()
        {
            var prior=latest;
            var side=UI<ColumnDefinition>("SideWidth");
            var width=side.Width;
            var reply=await ChatView.CheckPausedReply(prefs,prefsFile,SaveSessionPause);
            var manual=new Entry{Id=Guid.NewGuid().ToString(),Title="手动暂停",Turn="mine",Owned=true,Status="interrupted",Start=Store.Now};
            var interrupted=new Entry{Id=Guid.NewGuid().ToString(),Turn="other",Title="其他中断",Owned=true,Status="interrupted",Start=Store.Now};
            manual.DirectoryPath=interrupted.DirectoryPath=reply.DirectoryPath;
            var marker=new SessionPause{Turn=manual.Turn,Saved=manual.Start};
            marker.Protect(manual.Id,new PausedInput{Draft="移出后保留的输入"});
            try
            {
                latest=new List<Entry>{manual,reply,interrupted};
                SaveSessionPause(manual.Id,marker);
                if(SessionState(manual,Store.Now)!="已中断")throw new Exception("未确认的停止请求不能算暂停");
                SyncPauses(latest);
                if(SessionState(manual,Store.Now)!="已暂停" || SessionState(interrupted,Store.Now)!="已中断" ||
                   SessionSection(SessionState(reply,Store.Now))!="待回复")throw new Exception("普通中断、主动暂停与未决问题分组错误");
                manual.Owned=false;
                if(SessionState(manual,Store.Now)=="已暂停")throw new Exception("外部会话被当作本机暂停");
                manual.Owned=true;manual.Status="completed";manual.PendingVerification=true;
                if(SessionState(manual,Store.Now)!="待本地验证")throw new Exception("暂停标记影响原验证状态");
                manual.PendingVerification=false;manual.PendingDeployment=true;
                if(SessionState(manual,Store.Now)!="待部署")throw new Exception("暂停标记影响部署状态");
                manual.PendingDeployment=false;manual.Status="interrupted";
                foreach(var request in new[]{"待确认方案","待批准权限","待补充或选择"})
                {
                    reply.Request=request;
                    if(SessionSection(SessionState(reply,Store.Now))!="待回复")throw new Exception("暂停丢失原未决请求 "+request);
                }
                reply.Request=null;
                manual.Issue=new IssueLink{Scope="demo",Key="APP-312",Summary="修复图纸切换后高亮丢失"};
                reply.Issue=new IssueLink{Scope="demo",Key="APP-628",Summary="补充工艺表格导出示例"};
                interrupted.Issue=new IssueLink{Scope="demo",Key="APP-167",Summary="整理项目启动步骤"};
                Func<string,StackPanel> group=name=>(StackPanel)UI<StackPanel>("Priority").Children.OfType<Expander>()
                    .Single(x=>((TextBlock)x.Header).Text.StartsWith(name)).Content;
                foreach(int size in new[]{296,228})
                {
                    side.Width=new GridLength(size);RefreshSessions();Root.UpdateLayout();
                    var pending=group("待回复");
                    var paused=Check.Visuals<TextBlock>(pending).Single(t=>t.Text=="已暂停");
                    Check.CaptureElement(UI<StackPanel>("Priority"),"SessionPaused"+size,1.5);
                    var primary=Check.Visuals<Border>(group("草稿")).Single(t=>System.Windows.Automation.AutomationProperties.GetName(t)=="已暂停");
                    if(Math.Abs(primary.ActualHeight-18)>0.1)throw new Exception("暂停标签高度不一致");
                    Check.BadgeAlignment(primary);
                    if(size==296)Check.BadgeAlignment((Border)((StackPanel)paused.Parent).Parent,17);
                    if((paused.Visibility==Visibility.Visible)!=(size==296) || group("草稿").Children.Count!=1 ||
                       !Check.Visuals<TextBlock>(pending).Any(t=>t.Text=="待回复"))
                        throw new Exception("暂停问题应保留原标签且只在宽栏显示次要文字 "+size+"/"+side.ActualWidth+"/"+paused.Visibility);
                }
                manual.Issue=reply.Issue=interrupted.Issue=null;
                Action<string> remove=answer=>{
                    var row=(Grid)group("草稿").Children[0];
                    Root.Dispatcher.BeginInvoke(new Action(()=>((Button)InlinePrompt.Owner.Window.FindName(answer)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
                    ((Button)row.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                remove("Dismiss");
                if(!prefs.Paused(manual))throw new Exception("取消移出后丢失暂停标记");
                remove("Confirm");
                if(prefs.Paused(manual) || !latest.Contains(manual) || prefs.Archived(manual.Id) || !prefs.Paused(reply))
                    throw new Exception("移出暂停项影响原会话历史或其他任务");
                var reopened=Preferences.Load(prefsFile);
                using(var view=new ChatView(manual,defaults:reopened))
                {
                    view.BindSessionPause(SaveSessionPause);
                    if(reopened.Paused(manual) || view.Draft!="移出后保留的输入")throw new Exception("移出后重开应保留未发文字，不能重新标记暂停");
                }
                reply.Status="inProgress";reply.Turn="continued";reply.Start=Store.Now+1;
                SyncPauses(latest);
                if(prefs.Pauses.ContainsKey(reply.Id) || SessionState(reply,Store.Now)!="执行中")
                    throw new Exception("开始下一轮没有移除原暂停标记");
                Console.WriteLine("通过 已暂停草稿、未决请求双标签、窄栏图标、恢复执行和移出时保留历史，外部中断与交付阶段不变");
            }
            finally
            {
                prefs.Pauses.Remove(manual.Id);prefs.Pauses.Remove(reply.Id);
                latest=prior;side.Width=width;RefreshSessions();
            }
        }
        void CheckRequestBadges(string folder)
        {
            Btn("Conversations").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var side=UI<ColumnDefinition>("SideWidth");
            var before=side.Width;
            var confirm=new Entry{Id=Guid.NewGuid().ToString(),Title="独立工作树卡片布局调整",Status="inProgress",Turn="new",
                Originator="ChatGPT Desktop",Request=Store.QuestionRequest("是否按预览实现？"),DirectoryPath=folder,Start=Store.Now};
            var input=new Entry{Id=Guid.NewGuid().ToString(),Title="补充工艺表格导出示例",Status="inProgress",Turn="ask",
                Issue=new IssueLink{Scope=client.Scope,Key="APP-628",Summary="补充工艺表格导出示例"},Owned=true,DirectoryPath=folder,Start=Store.Now-1};
            var permission=new Entry{Id=Guid.NewGuid().ToString(),Title="核对工作区分支和运行命令",Status="inProgress",
                Request="待批准权限",Owned=true,DirectoryPath=folder,Start=Store.Now-2};
            latest=new List<Entry>{confirm,input,permission};
            chosen=confirm.Id;
            Func<string,string[]> badges=name=>{
                Root.UpdateLayout();
                return Check.Visuals<Border>(UI<StackPanel>(name)).Where(b=>b.Child is StackPanel && b.ToolTip is string)
                    .Select(b=>System.Windows.Automation.AutomationProperties.GetName(b)).Where(x=>!String.IsNullOrEmpty(x)).ToArray();
            };
            try
            {
                shell.LocalRequest(input.Id,Store.QuestionRequest("请提供一个表格示例"),input.Title,folder);
                foreach(int size in new[]{296,228})
                {
                    side.Width=new GridLength(size);
                    if(!badges("Priority").SequenceEqual(new[]{"待确认","待回复","待批准"}) || GroupButtons("Priority").Count()!=3)
                        throw new Exception("会话等待标签缺失或重复 "+String.Join(",",badges("Priority")));
                    foreach(var badge in Check.Visuals<Border>(UI<StackPanel>("Priority")).Where(b=>b.ToolTip is string && b.Child is StackPanel))
                    {
                        if(badge.ActualWidth<66 || Math.Abs(badge.ActualHeight-18)>0.1)throw new Exception("窄栏等待标签被挤压");
                        if(size==296)Check.BadgeAlignment(badge);
                    }
                    Check.CaptureElement(UI<StackPanel>("Priority"),"SessionRequests"+size,1.5);
                }
                module="Mine";RefreshSessions();
                if(!badges("JiraThreads").SequenceEqual(new[]{"待回复"}))throw new Exception("Jira 会话等待标签异常");
                module="Local";RefreshSessions();
                if(!badges("Issues").Contains("待回复"))throw new Exception("工作区会话缺少文字标签");
                module="Chats";RefreshSessions();
                input.Request="待补充或选择";input.RequestId="12";shell.Draw(latest,Store.Now);
                shell.LocalRequest(input.Id,null,null);
                if(badges("Priority").Contains("待回复") || !badges("Priority").Contains("待确认"))
                    throw new Exception("回复后标签未清除或影响其他会话");
                confirm.Request=null;permission.Request=null;RefreshSessions();
                if(badges("Priority").Length!=0)throw new Exception("确认后残留标签");
                Console.WriteLine("通过 全部、Jira、工作区会话显示待确认、待回复和待批准标签，窄栏保留文字、答复后独立清除");
            }
            finally{side.Width=before;shell.LocalRequest(input.Id,null,null);}
        }
        async Task CheckWorkspaceMenu(string folder)
        {
            Reset();Module("Local");Layout(true);
            workspace=new Workspace{Key="APP-401",Tag="menu",Scope="local",Repository=folder,Folder=folder,
                BaseRef="refs/heads/main",Branch="codex/APP-401"};
            UpdateActions();Root.UpdateLayout();
            var panel=UI<Grid>("WorkspacePanel");
            var details=UI<Expander>("WorkDetails");
            var more=Btn("WorkspaceMore");
            var popup=UI<Popup>("WorkspacePopup");
            var toggle=Check.Visuals<ToggleButton>(details).First();
            foreach(bool expanded in new[]{false,true})
            {
                details.IsExpanded=expanded;Root.UpdateLayout();
                var point=more.TranslatePoint(new Point(more.ActualWidth/2,more.ActualHeight/2),panel);
                Func<DependencyObject> hit=()=>panel.InputHitTest(point) as DependencyObject;
                if(hit()==null || hit()!=more && !more.IsAncestorOf(hit()))throw new Exception("更多按钮未命中");
                more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                try
                {
                    if(!popup.IsOpen || details.IsExpanded!=expanded)throw new Exception("打开菜单切换了工作区");
                    var target=hit();
                    if(target==toggle || target!=null && toggle.IsAncestorOf(target))
                        throw new Exception("菜单展开时再次点击更多会穿透到折叠标题");
                    UpdateActions();
                    if(details.IsExpanded!=expanded)throw new Exception("后台刷新改变了工作区展开状态");
                }
                finally{popup.IsOpen=false;}
                await Root.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Background);
                if(!more.IsHitTestVisible || details.IsExpanded!=expanded)throw new Exception("关闭菜单后按钮或工作区状态异常");
                toggle.IsChecked=!expanded;
                if(details.IsExpanded==expanded)throw new Exception("标题不能切换工作区展开状态");
            }
            Console.WriteLine("通过 独立工作区更多菜单开关、再次点击和后台刷新保留原展开状态，标题可正常切换");
        }
        internal void CheckSortMarks(ListView table)
        {
            foreach(bool down in new[]{false,true})
            {
                MarkOrder(table,new IssueFilter{Jql="ORDER BY priority "+(down?"DESC":"ASC")});
                table.UpdateLayout();
                var mark=Check.Visuals<System.Windows.Shapes.Path>(table).Single(p=>p.Data==(down?ActionIcons.RankDown:ActionIcons.RankUp));
                if(mark.ActualWidth!=16 || !mark.IsVisible)throw new Exception("排序图标未正常显示");
            }
            MarkOrder(table);table.UpdateLayout();
            Console.WriteLine("通过 Jira 排序列按方向显示指定的升序和降序图标");
        }
        void CheckWorktreeCards()
        {
            var scroll=UI<ScrollViewer>("MetricScroll");
            var items=UI<WrapPanel>("MetricItems");
            var saved=book.All;
            string previous=module;
            double width=scroll.Width;
            var active=new Workspace{Scope="天气示例",Key="DEMO-102",Tag="a",Branch="codex/DEMO-102-0000000002",
                Summary="切换城市后自动刷新空气质量",LastState="AI 执行中"};
            var verify=new Workspace{Scope="天气示例",Key="DEMO-106",Tag="b",Branch="codex/DEMO-106-0000000006",
                Summary="工艺增加行号",LastState="待验收",ThreadId="verify",TurnId="turn"};
            var deploy=new Workspace{Scope="天气示例",Key="DEMO-107",Tag="c",Branch="codex/DEMO-107-0000000007",
                Summary="【前端】添加导出比较结果按钮",AwaitDeployment=true,ThreadId="deploy",TurnId="turn"};
            try
            {
                book.All=new List<Workspace>{active,verify,deploy};
                prefs.IssueReviews[verify.Match]=new IssueReview{Issue=verify.Match,Thread=verify.ThreadId,Turn=verify.TurnId,Status="completed"};
                prefs.IssueReviews[deploy.Match]=new IssueReview{Issue=deploy.Match,Thread=deploy.ThreadId,Turn=deploy.TurnId,
                    Status="completed",Verified=true,DeliveryTarget="origin/main",DeliveryHead="abc"};
                module="Local";activeMetric=WorktreeMetric;
                foreach(int size in new[]{1040,338})
                {
                    scroll.Width=size;Counts(new List<Entry>());Root.UpdateLayout();
                    var cards=items.Children.OfType<Border>().ToList();
                    int cols=size>900?3:1;
                    if(metricColumns!=cols || cards.Count!=3 || cards.Any(c=>c.ActualWidth<304 || Math.Abs(c.ActualHeight-145)>1) ||
                        cards.Select(c=>c.TranslatePoint(new Point(),items).Y).Distinct().Count()!=3/cols ||
                        Check.Visuals<Button>(items).Count(b=>b.Name=="MetricAction")!=2)
                        throw new Exception("工作树卡片布局或操作不符 "+metricColumns+" 列，"+cards.Count+" 个，"+items.ActualWidth+" 宽");
                    Check.CaptureElement(items,cols==3?"WorktreeCardsWide":"WorktreeCardsThin",1.25);
                }
                Console.WriteLine("通过 独立工作树宽屏三列、窄屏单列，按工单轮次提供操作");
            }
            finally
            {
                prefs.IssueReviews.Remove(verify.Match);prefs.IssueReviews.Remove(deploy.Match);
                book.All=saved;scroll.Width=width;module=previous;activeMetric=null;Counts();Root.UpdateLayout();
            }
        }
        void CheckMetricWindow()
        {
            var scroll=UI<ScrollViewer>("MetricScroll");
            var items=UI<WrapPanel>("MetricItems");
            var button=UI<WrapPanel>("MetricBar").Children.OfType<Button>().Single(b=>(string)b.Tag=="已完成");
            string previous=module;
            double width=scroll.Width;
            long now=Store.Now;
            var entries=Enumerable.Range(0,537).Select(i=>new Entry{Id=Guid.NewGuid().ToString(),Title="已完成任务 "+(i+1),
                Status="completed",Start=now-i,Project="示例项目",ProjectRoot=Repo}).ToList();
            Action verify=()=>{
                int limit=metricColumns*((int)Math.Ceiling(scroll.ViewportHeight/items.ItemHeight)+3);
                if(metricRows.Count!=537 || !button.Content.ToString().EndsWith("537") || items.Children.Count==0 ||
                    items.Children.Count>limit || metricTiles.Count!=items.Children.Count || scroll.ScrollableHeight<=0)
                    throw new Exception("统计总数或已挂载的卡片数量异常 "+button.Content+" / "+items.Children.Count+" / "+limit);
            };
            try
            {
                module="Local";activeMetric="已完成";
                Counts(entries);Root.UpdateLayout();verify();
                int initial=items.Children.Count;
                if(metricTiles[0].Index!=0)throw new Exception("首屏未从第一项开始");
                var nextRow=items.Children[metricColumns];
                scroll.ScrollToVerticalOffset(items.ItemHeight*2);Root.UpdateLayout();verify();
                if(items.Children[0]!=nextRow)throw new Exception("连续下滚重复创建相邻行");
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight*.5);Root.UpdateLayout();verify();
                double middle=scroll.VerticalOffset;
                var cards=items.Children.Cast<UIElement>().ToArray();
                entries=entries.Select(e=>new Entry{Id=e.Id,Title=e.Title,Status=e.Status,Start=e.Start,Project=e.Project,ProjectRoot=e.ProjectRoot}).ToList();
                Counts(entries);Root.UpdateLayout();verify();
                if(metricTiles[0].Index<=0 || !cards.SequenceEqual(items.Children.Cast<UIElement>()) || Math.Abs(middle-scroll.VerticalOffset)>1)
                    throw new Exception("后台刷新重复创建已完成卡片或重置了滚动位置");
                var anchor=(int)(middle/items.ItemHeight)*metricColumns;
                int changed=anchor-metricTiles[0].Index;
                entries[anchor].Title="更新后的任务名称";
                Counts(entries);Root.UpdateLayout();verify();
                if(metricTiles[changed].Title!=entries[anchor].Title || cards[changed]==items.Children[changed] ||
                    cards.Where((card,i)=>i!=changed && card!=items.Children[i]).Any())
                    throw new Exception("单条记录变更时未按需刷新对应卡片");
                scroll.Width=Math.Max(items.ItemWidth+16,scroll.ActualWidth-items.ItemWidth);
                Root.UpdateLayout();verify();
                int first=(int)(scroll.VerticalOffset/items.ItemHeight)*metricColumns;
                if(first>anchor || first+metricColumns<=anchor)throw new Exception("改变列数后首行丢失原可见卡片");
                scroll.ScrollToBottom();Root.UpdateLayout();verify();
                if(metricTiles.Last().Index!=536 || metricTiles.Last().Title!=entries.Last().Title ||
                    items.Children[items.Children.Count-1].TranslatePoint(new Point(),scroll).Y>=scroll.ViewportHeight)
                    throw new Exception("滚动到底部没有显示最后一张卡片");
                scroll.ScrollToTop();Root.UpdateLayout();verify();
                if(metricTiles[0].Index!=0)throw new Exception("向上滚动未恢复首屏");
                scroll.ScrollToBottom();Root.UpdateLayout();
                activeMetric="处理中";Counts(entries);Root.UpdateLayout();
                if(items.Children.Count!=0 || Label("MetricEmpty").Visibility!=Visibility.Visible)
                    throw new Exception("切换到空分类后保留了上一组卡片");
                activeMetric="已完成";Counts(entries);Root.UpdateLayout();verify();
                if(scroll.VerticalOffset!=0 || metricTiles[0].Index!=0 || Label("MetricEmpty").Visibility!=Visibility.Collapsed)
                    throw new Exception("从空分类切回时未恢复首屏");
                Console.WriteLine("通过 已完成 537 项按可见行加载，首屏 "+initial+" 张，刷新复用、宽度变化、到底、回滚及空分类");
            }
            finally
            {
                scroll.Width=width;module=previous;activeMetric=null;Counts();Root.UpdateLayout();
            }
        }
        void CheckNoticeDrag(Window window,FrameworkElement host,ScrollViewer viewport,Action zoom)
        {
            var header=UI<Grid>("NoticeDragHeader");
            var title=Btn("NoticeOpen");
            var original=title.Tag;
            var other=new TaskNotice{Title="APP-108 · 读取附件失败",Kind="detail"};
            int opened=0;
            title.Tag=(Action)(()=>opened++);
            Func<Point> corner=()=>viewport.TranslatePoint(new Point(),host);
            Func<Point> lowerRight=()=>viewport.TranslatePoint(new Point(viewport.ActualWidth,viewport.ActualHeight),host);
            Action bounds=()=>{
                window.UpdateLayout();
                var pos=corner();
                if(pos.X< -1 || pos.Y< -1 || pos.X+viewport.ActualWidth>host.ActualWidth+1 || pos.Y+viewport.ActualHeight>host.ActualHeight+1)
                    throw new Exception("拖动或展开通知超出窗口 "+pos+" / "+viewport.RenderSize+" / "+host.RenderSize);
            };
            Action<FrameworkElement,Button,double,double> drag=(area,button,x,y)=>{
                var at=area.TranslatePoint(new Point(7,10),host);
                if(!noticeDrag.Begin(area,button,area,at))throw new Exception("无法拖动通知标题 "+area.Name);
                var end=at+(new Point(x,y)-corner());
                noticeDrag.Move(end);
                noticeDrag.Finish(end);
                if(noticeDrag.Active || noticeDrag.Dragging || viewport.IsMouseCaptured)throw new Exception("拖动结束仍持有鼠标");
                bounds();
            };
            Action<string> click=id=>{Btn(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));bounds();};
            try
            {
                var point=title.TranslatePoint(new Point(title.ActualWidth/2,title.ActualHeight/2),host);
                if(!noticeDrag.Begin(header,title,title,point))throw new Exception("通知标题无法点击");
                noticeDrag.Move(point+new Vector(1,0));noticeDrag.Finish(point);
                if(opened!=1)throw new Exception("短按标题未保留原对话链接");
                foreach(string key in new[]{"DismissToast","NoticeZoom","NoticeTip","FollowUpSend","FollowUpText","ToastDetails","ToggleNotices"})
                    if(noticeDrag.Begin(header,title,UI<FrameworkElement>(key),point))throw new Exception("拖动区域误占用控件 "+key);
                noticeDrag.Begin(header,title,title,point);
                noticeDrag.Move(point-new Vector(50,20));noticeDrag.Finish(point);
                if(opened!=1 || noticeDrag.Active)throw new Exception("拖回原位置错误打开标题链接");
                noticeDrag.Begin(header,title,title,point);
                if(noticeDrag.Capture())viewport.ReleaseMouseCapture();else noticeDrag.Cancel();
                if(noticeDrag.Active || viewport.IsMouseCaptured)throw new Exception("失去捕获后仍拖动通知");
                drag(header,title,-9999,-9999);
                if((corner()-new Point()).Length>1)throw new Exception("左上边界失效");
                Check.Snapshot(window,"NoticeDragTopLeft");
                zoom();bounds();
                if((corner()-new Point()).Length>1)throw new Exception("左上角放大改变了锚点");
                Check.Snapshot(window,"NoticeDragExpanded");
                var adjusted=lowerRight();
                click("NoticeTip");click("NoticeTip");
                if((lowerRight()-adjusted).Length>1)throw new Exception("详情切换没有保留贴边后的右下角");
                zoom();bounds();
                if((lowerRight()-adjusted).Length>1)throw new Exception("缩小没有保留贴边后的右下角");
                drag(header,title,354,12);
                var anchored=lowerRight();
                zoom();bounds();
                if(Math.Abs(lowerRight().X-anchored.X)>1 || lowerRight().Y+1<anchored.Y)
                    throw new Exception("纵向越界误改水平位置");
                var afterFit=lowerRight();
                zoom();bounds();
                if((lowerRight()-afterFit).Length>1)throw new Exception("缩小后右下角发生跳动");
                drag(header,title,370,host.ActualHeight-viewport.ActualHeight-12);
                anchored=lowerRight();zoom();bounds();
                if((lowerRight()-anchored).Length>1)throw new Exception("空间充足时放大改变了右下角");
                zoom();bounds();
                if((lowerRight()-anchored).Length>1)throw new Exception("空间充足时缩小改变了右下角");
                RecordFailure(other,"连接超时，请稍后重试。");
                using(var progress=new DeliveryProgress(this,"APP-109"))
                {
                    bounds();
                    var area=UI<DockPanel>("ProgressDragHeader");
                    if(noticeDrag.Begin(area,Btn("ProgressOpen"),Btn("DismissProgress"),point))throw new Exception("进度关闭按钮误触发拖动");
                    drag(area,Btn("ProgressOpen"),9999,9999);
                    click("ToggleNotices");
                    if(!groupExpanded || Math.Abs(corner().X+viewport.ActualWidth-host.ActualWidth)>1 ||
                        Math.Abs(corner().Y+viewport.ActualHeight-host.ActualHeight)>1)throw new Exception("展开其他提示改变了右下角锚点");
                    Check.Snapshot(window,"NoticeDragGroup");
                    zoom();bounds();
                    if(groupExpanded || !toastWide || !toastExpanded || UI<Border>("ProgressToast").ActualWidth>405 ||
                        UI<Border>("NoticeGroup").ActualWidth>405 || UI<Grid>("ErrorToast").ActualWidth<710 ||
                        Math.Abs(corner().X+viewport.ActualWidth-host.ActualWidth)>1 ||
                        Math.Abs(corner().Y+viewport.ActualHeight-host.ActualHeight)>1 ||
                        Box("FollowUpText").Text!="请补充多层树的回归测试。")
                        throw new Exception("多个通知同时存在时，放大提示误改相邻卡片、草稿或锚点");
                    Check.CaptureElement(viewport,"NoticeGroupZoom",1.25);
                    click("ToggleNotices");
                    Check.CaptureElement(viewport,"NoticeGroupZoomList",1.25);
                    host.Width=358;host.Height=512;bounds();
                    Check.CaptureElement(host,"NoticeGroupZoomNarrow",1.25);
                    host.ClearValue(FrameworkElement.WidthProperty);host.ClearValue(FrameworkElement.HeightProperty);bounds();
                    zoom();bounds();
                    if(toastExpanded)click("NoticeTip");
                    if(!groupExpanded)click("ToggleNotices");
                    Check.CaptureElement(viewport,"NoticeGroupBeforeZoom",1.25);
                    Console.WriteLine("通过 多通知只放大当前提示、其他条目独立展示、缩放保留草稿且不越界");
                    host.Width=358;host.Height=512;bounds();
                    Check.CaptureElement(host,"NoticeDragNarrow",1.5);
                    host.Height=196;bounds();
                    if(viewport.ScrollableHeight<=0)throw new Exception("极矮窗口的通知未能滚动");
                    host.ClearValue(FrameworkElement.WidthProperty);host.ClearValue(FrameworkElement.HeightProperty);bounds();
                    click("ToggleNotices");
                }
                if(!toastExpanded)click("NoticeTip");
                if(opened!=1)throw new Exception("拖动期间触发了原会话链接");
            }
            finally
            {
                noticeDrag.Cancel();
                host.ClearValue(FrameworkElement.WidthProperty);host.ClearValue(FrameworkElement.HeightProperty);
                if(failures.Contains(other))DismissNotice(other);
                title.Tag=original;window.UpdateLayout();
            }
            Console.WriteLine("通过 通知标题短按与拖动区分、释放捕获、四边限制、放大还原、展开详情和其他提示及窄窗口滚动");
        }
        void CheckNoticeZoom(Window window)
        {
            var note=new TaskNotice{Title="APP-106 · AI 审查失败  2/5",Kind="delivery",Issue="fixture|APP-106",Thread="zoom",Turn="review",RetryLabel="重新审查"};
            RecordFailure(note,"本次只读审查发现以下问题，已暂停交付。\n\n"+String.Join("\n\n",Enumerable.Range(1,32).Select(n=>
                n+" · 请检查多层 BOM 树第 "+n+" 行。隐藏一个零件后切换页签，确认其余零件仍然可见，父节点的半选状态与视图保持一致。")));
            var viewport=UI<ScrollViewer>("NoticeViewport");
            var host=(FrameworkElement)viewport.Parent;
            var stack=UI<StackPanel>("NoticeStack");
            var card=UI<Grid>("ErrorToast");
            var zoom=Btn("NoticeZoom");
            var icon=UI<System.Windows.Shapes.Path>("NoticeZoomIcon");
            var input=Box("FollowUpText");
            var details=Box("ToastDetails");
            var reply=UI<Grid>("ReplyArea");
            Action toggle=()=>{zoom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();};
            Action checkCorner=()=>{
                var point=card.TranslatePoint(new Point(card.ActualWidth,card.ActualHeight),host);
                if(Math.Abs(host.ActualWidth-stack.Margin.Right-point.X)>1 || Math.Abs(host.ActualHeight-stack.Margin.Bottom-point.Y)>1)
                    throw new Exception("缩放提示改变了右下角位置 "+point+" / "+host.RenderSize);
            };
            window.UpdateLayout();
            var expandPath=icon.Data.ToString();
            if(!zoom.IsVisible || !Btn("NoticeTip").IsVisible || !Equals(zoom.ToolTip,"放大提示") ||
                Math.Abs(card.ActualWidth-404)>1 || Math.Abs(reply.ActualHeight-58)>1)throw new Exception("错误提示默认尺寸或放大入口不正确");
            checkCorner();
            input.Text="请补充多层树的回归测试。";
            var include=Flag("FollowUpInclude");
            include.IsChecked=false;include.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            toggle();checkCorner();
            if(!details.IsVisible || !Equals(zoom.ToolTip,"还原提示") || icon.Data.ToString()==expandPath ||
                Math.Abs(card.ActualWidth-720)>1 || Math.Abs(reply.ActualHeight-82)>1 || details.ActualHeight<=230 || details.ActualHeight>423 ||
                input.Text!=note.Draft || include.IsChecked!=false || note.IncludeReason || Flag("FollowUpContinue").IsChecked!=true)
                throw new Exception("放大提示未展开完整详情、保留草稿或调整输入区 "+card.RenderSize+" / "+details.RenderSize+" / "+reply.RenderSize);
            Check.CaptureElement(card,"NoticeExpanded",1.5);
            details.ScrollToVerticalOffset(240);window.UpdateLayout();
            int anchor=details.GetCharacterIndexFromLineIndex(details.GetFirstVisibleLineIndex());
            toggle();checkCorner();
            var location=details.GetRectFromCharacterIndex(anchor);
            if(anchor<=0 || location.IsEmpty || Math.Abs(location.Top)>30 || !details.IsVisible || details.ActualHeight>231 ||
                Math.Abs(card.ActualWidth-404)>1 || Math.Abs(reply.ActualHeight-58)>1 || icon.Data.ToString()!=expandPath ||
                include.IsChecked!=false || input.Text!="请补充多层树的回归测试。")throw new Exception("还原提示丢失阅读位置或草稿 "+anchor+" / "+location);
            details.ScrollToEnd();window.UpdateLayout();
            double bottom=details.VerticalOffset;
            toggle();toggle();
            if(Math.Abs(details.VerticalOffset-bottom)>1)throw new Exception("放大后立即还原未保留页尾阅读位置");
            details.ScrollToHome();window.UpdateLayout();
            CheckNoticeDrag(window,host,viewport,toggle);
            toggle();
            try
            {
                host.Width=358;host.Height=560;window.UpdateLayout();
                checkCorner();
                if(Math.Abs(card.ActualWidth-324)>1 || details.ActualHeight<48 || details.ActualHeight>=422 || viewport.ScrollableHeight>1)
                    throw new Exception("窄窗口放大提示越界 "+card.RenderSize+" / "+details.RenderSize);
                Check.CaptureElement(card,"NoticeExpandedNarrow",1.5);
                ReportError("读取附件失败",new IOException("请求超时，请稍后重试。"));
                using(var progress=new DeliveryProgress(this,"APP-107"))
                {
                    window.UpdateLayout();checkCorner();
                    if(!UI<Border>("ProgressToast").IsVisible || !UI<Border>("NoticeGroup").IsVisible ||
                        details.ActualHeight<47 || viewport.ScrollableHeight>1)throw new Exception("多条通知没有按剩余高度调整详情 "+stack.RenderSize);
                    host.Height=268;window.UpdateLayout();
                    if(viewport.ScrollableHeight<=0 || viewport.ActualHeight>host.ActualHeight+1 ||
                        Btn("FollowUpSend").TranslatePoint(new Point(),host).Y<0)throw new Exception("极矮窗口无法滚动至提示底栏");
                    checkCorner();
                }
            }
            finally{host.ClearValue(FrameworkElement.WidthProperty);host.ClearValue(FrameworkElement.HeightProperty);window.UpdateLayout();}
            Btn("DismissToast").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
            if(lastFailure==note || !Equals(zoom.ToolTip,"放大提示") || Math.Abs(card.ActualWidth-404)>1 || details.IsVisible || input.Text!="")
                throw new Exception("切换提示时沿用了上一条的放大或输入状态");
            HideToast();
            Console.WriteLine("通过 错误提示放大还原、右下角定位、阅读位置、跟进草稿及窄窗口多条提示布局");
        }
        void CheckPendingNotices(Window window)
        {
            var works=new[]{
                new Workspace{Key="DEMO-102",Summary="切换城市后自动刷新空气质量"},
                new Workspace{Key="DEMO-108",Summary="增加常用城市同步功能"},
                new Workspace{Key="DEMO-109",Summary="修复天气卡片显示异常",NeedsLocalCheck=true,LocalCheckTarget="origin/main"}
            };
            foreach(var w in works)
            {
                w.Scope="notice-fixture";w.Tag=Guid.NewGuid().ToString("N");w.ThreadId="thread-"+w.Tag;w.TurnId="turn-"+w.Tag;
                book.All.Add(w);
            }
            var review=new IssueReview{Issue=works[2].Match,Thread=works[2].ThreadId,Turn=works[2].TurnId,Status="completed"};
            prefs.ThreadReviews.Add(review.Thread,review);
            var ask=new TaskNotice{Kind="delivery",Title="DEMO-102 · AI 审查失败  2/5",RetryLabel="重新审查"}.ForWorkspace(works[0]);
            var build=new TaskNotice{Kind="build",Title="DEMO-108 · 构建失败",RetryLabel="查看日志",Retry=()=>{},
                Draft="请先核对依赖版本和仓库连接。",ContinueAfterFix=false,Build=new DeploymentRecord{Number=38,Result="FAILURE"}}.ForWorkspace(works[1]);
            var local=LocalCheckNotice(works[2],review);
            var other=new TaskNotice{Kind="delivery",Title="DEMO-108 · 推送失败",IncludeReason=false}.ForWorkspace(works[1]);
            var info=new TaskNotice{Kind="other",Title="附件读取失败",Target=Guid.NewGuid().ToString("N")};
            var viewport=UI<ScrollViewer>("NoticeViewport");
            var host=(FrameworkElement)viewport.Parent;
            var rows=UI<StackPanel>("NoticeRows");
            var input=Box("FollowUpText");
            var details=Box("ToastDetails");
            Action<Button> click=b=>{b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();};
            Func<TaskNotice,Button> row=n=>Check.Visuals<Button>(rows).Single(b=>b.Tag==n);
            Func<TaskNotice,string> caption=n=>System.Windows.Automation.AutomationProperties.GetName(row(n));
            try
            {
                RecordFailure(ask,"本次只读审查发现以下问题，已暂停交付。\n"+
                    String.Join("\n",Enumerable.Range(1,65).Select(i=>i+" · 请确认切换三维页签后的模型和属性一致。")));
                RecordFailure(build,"项目构建 #38 · FAILURE，任务保留在待部署。");
                RecordFailure(local,"审查后有 2 个文件发生变化，请先在本地验证。通过后将再次确认提交和推送。");
                window.UpdateLayout();
                if(lastFailure!=ask || !groupExpanded || rows.Children.Count!=2 || !Label("GroupLabel").Text.Contains("2 个对话待处理") ||
                    !caption(build).Contains("待补充") || !caption(build).Contains("有草稿") || !caption(build).Contains("#38") ||
                    !caption(local).Contains("待确认") || !caption(local).Contains(works[2].Key))
                    throw new Exception("待补充和待确认没有按会话展开或缺少工单、阶段和草稿标识");
                Check.CaptureElement(viewport,"NoticeMixedAsk",1.25);
                click(Btn("NoticeZoom"));
                input.Text="请先核对当前模型的页签。";input.Focus();input.Select(2,3);
                Flag("FollowUpContinue").IsChecked=false;Flag("FollowUpContinue").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                details.ScrollToVerticalOffset(180);window.UpdateLayout();
                int anchor=details.GetCharacterIndexFromLineIndex(details.GetFirstVisibleLineIndex());
                bool focused=input.IsKeyboardFocused;
                RecordFailure(other,"同一会话的另一阶段。");
                RecordFailure(info,"附件连接超时。");
                RecordFailure(LocalCheckNotice(works[2],review),local.Reason,true);
                window.UpdateLayout();
                if(lastFailure!=ask || !toastWide || !toastExpanded || input.SelectionStart!=2 || input.SelectionLength!=3 ||
                    focused!=input.IsKeyboardFocused || !Label("GroupLabel").Text.Contains("2 个对话待处理 · 1 条提示"))
                    throw new Exception("新通知抢占输入、重复计算同一会话或把普通提示算成待处理");
                if(!groupExpanded)click(Btn("ToggleNotices"));
                if(rows.Children.Count!=3 || !toastExpanded)throw new Exception("查看待处理列表时改变了当前错误详情或重复列出相同会话");
                DismissNotice(other);DismissNotice(info);window.UpdateLayout();
                click(row(local));
                if(lastFailure!=local || toastWide || toastExpanded || !Btn("LocalToastPass").IsVisible || Btn("FollowUpSend").IsVisible ||
                    !caption(ask).Contains("有草稿") || !caption(build).Contains("有草稿") || !works[2].NeedsLocalCheck || review.Verified)
                    throw new Exception("切到待确认卡片时错误继承输入或直接跳过了本地验证");
                if(Btn("LocalToastOpen").ActualWidth<70 || Btn("LocalToastOpen").ActualHeight<24 ||
                    Label("NoticeCategoryLabel").Text!="待确认" || !Check.Visuals<TextBlock>(Btn("LocalToastOpen")).Any(t=>t.Text=="打开原对话"))
                    throw new Exception("本地验证通知缺少可用的原对话入口或确认标记");
                Check.CaptureElement(viewport,"NoticeMixedCheck",1.25);
                host.Width=384;host.Height=550;window.UpdateLayout();
                if(rows.ActualWidth>350 || Btn("LocalToastPass").TranslatePoint(new Point(),host).Y<0)
                    throw new Exception("窄窗口混合通知列表越界或缺少确认入口");
                Check.CaptureElement(host,"NoticeMixedNarrow",1.25);
                host.ClearValue(FrameworkElement.WidthProperty);host.ClearValue(FrameworkElement.HeightProperty);window.UpdateLayout();
                RecordFailure(info,"下载超时。");
                if(lastFailure!=local)throw new Exception("新提示打断了正在查看的待确认卡片");
                DismissNotice(info);window.UpdateLayout();
                click(row(build));
                if(input.Text!=build.Draft || toastExpanded || toastWide || Flag("FollowUpContinue").IsChecked!=false)
                    throw new Exception("构建通知的独立选项或草稿未恢复");
                Flag("FollowUpInclude").IsChecked=false;Flag("FollowUpInclude").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                // 让真实发送入口因版本状态变化而安全拒绝，不连接任何服务。
                works[1].Checking=true;
                click(Btn("FollowUpSend"));
                works[1].Checking=false;
                if(String.IsNullOrEmpty(build.ReplyHint) || build.Sent || build.Sending || FollowUpMessage(build)!="请先核对依赖版本和仓库连接。")
                    throw new Exception("发送失败丢失草稿或附上了其他会话的错误");
                click(row(ask));
                var rect=details.GetRectFromCharacterIndex(anchor);
                if(!toastWide || !toastExpanded || anchor<=0 || rect.IsEmpty || Math.Abs(rect.Top)>30 || input.SelectionStart!=2 ||
                    input.SelectionLength!=3 || input.Text!="请先核对当前模型的页签。" || !ask.IncludeReason || ask.ContinueAfterFix ||
                    Label("FollowUpStatus").Text!="" || !FollowUpMessage(ask).Contains(ask.Reason) || FollowUpMessage(ask).Contains(build.Reason))
                    throw new Exception("切回待补充对话未恢复放大、阅读位置、选区和选项，或混入其他会话错误");
                click(row(build));
                if(Label("FollowUpStatus").Text!=build.ReplyHint || Flag("FollowUpInclude").IsChecked!=false)
                    throw new Exception("切回发送失败的会话时提示或勾选项丢失");
                build.Sending=true;UpdateReplyActions(build);
                click(row(local));
                CompleteFollowUp(build);build.Sending=false;window.UpdateLayout();
                if(lastFailure!=local || failures.Contains(build) || !build.Sent || build.Draft!=null || !caption(ask).Contains("有草稿"))
                    throw new Exception("后台收到发送回执时误关其他对话或清空其他草稿");
                click(Btn("DismissToast"));
                if(lastFailure!=ask || input.Text!=ask.Draft || LocalCheckWork(review)!=works[2])
                    throw new Exception("关闭待确认提示影响了另一会话或取消了原工单的验证要求");
                RecordFailure(other,"新的独立失败。");window.UpdateLayout();input.Focus();
                CompleteFollowUp(ask);window.UpdateLayout();
                if(lastFailure!=other || input.IsKeyboardFocused || other.Sending || other.Sent)throw new Exception("发送后下一条自动获得了发送焦点");
                var enter=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(input),
                    Environment.TickCount,Key.Enter){RoutedEvent=UIElement.PreviewKeyDownEvent};
                input.RaiseEvent(enter);
                if(!enter.Handled || other.ReplyHint!=null || other.Sending || other.Sent)
                    throw new Exception("连续按回车触发了下一条通知的发送");
            }
            finally
            {
                host.ClearValue(FrameworkElement.WidthProperty);host.ClearValue(FrameworkElement.HeightProperty);
                foreach(var note in new[]{ask,build,other,local,info})
                {
                    if(failures.Contains(note))DismissNotice(note);
                    failureReplies.Remove(note);
                }
                prefs.ThreadReviews.Remove(review.Thread);
                foreach(var w in works)book.All.Remove(w);
                window.UpdateLayout();
            }
            Console.WriteLine("通过 待补充和待确认会话去重与切换、独立选项和草稿、阅读位置、发送失败和异步回执、连续回车保护");
        }
        internal void CheckReviewFindings(Panel owner)
        {
            var note=new TaskNotice{Title="APP-102 · AI 审查失败  2/5",Kind="delivery",Issue="fixture|APP-102",Thread="fixture",Turn="test-review",RetryLabel="重新审查"};
            try
            {
                DeliveryReview.Parse(@"{""approved"":true,""checks"":""已检查全部文件"",""findings"":[
                {""title"":""切换城市后仍显示上次的天气"",""location"":""src/views/Forecast.vue:216, src/hooks/useForecast.ts:97-103, src/services/weather.ts:28"",""impact"":""快速切换城市时，较早的请求可能覆盖当前结果，导致页面展示其他城市的天气。"",""fix"":""切换时清空旧数据，核对当前城市标识，只接收最新请求的结果。""},
                {""title"":""空节点可能导致刷新中断"",""location"":""src/utils/tree.ts:88"",""impact"":""节点被删除时仍访问了父级。"",""fix"":""补齐空节点处理和回归用例。""},
                {""title"":""重复加载未清除事件监听"",""location"":""src/services/weather.ts:74"",""impact"":""一次更新触发多次刷新。"",""fix"":""卸载前清理监听器。""}]}");
                throw new Exception("不能允许带有未解决问题的审查通过");
            }
            catch(ReviewBlocked ex)
            {
                note.Findings=ex.Items;
                note.Reason=ex.Message+"\n目标分支 origin/main\n本地提交 a1b2c3d\n本次尚未推送。";
            }
            if(note.Findings.Length!=3 || FollowUpMessage(note)!="" || note.SelectedFindings.Count!=0 ||
                ReviewFinding.Numbered("问题如下 ① 第一项。问题说明 ② 第二项。问题说明").Length!=2)throw new Exception("审查清单不全");
            var panel=FailureReplyPanel(note,false);
            var content=(ContentControl)panel.FindName("FailureIssues");
            if(content.Visibility!=Visibility.Visible || !Equals(((Button)panel.FindName("FailureSend")).Content,"发送"))
                throw new Exception("工作流未显示审查清单");
            var list=(StackPanel)((ScrollViewer)content.Content).Content;
            var header=(DockPanel)list.Children[0];
            var all=(Button)header.Children[0];
            var selectAll=(CheckBox)header.Children[1];
            var pick=(CheckBox)((DockPanel)((StackPanel)((Border)list.Children[2]).Child).Children[0]).Children[0];
            Action<CheckBox,bool> choose=(box,on)=>{box.IsChecked=on;box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
            if(selectAll.IsChecked!=false || pick.IsChecked!=false)throw new Exception("审查项默认不应勾选");
            choose(pick,true);
            var chosen=FollowUpMessage(note);
            if(selectAll.IsChecked!=null || !chosen.Contains("2. 空节点") || chosen.Contains("切换城市") || chosen.Contains("清理监听器"))
                throw new Exception("只选第 2 项时发送了其他问题");
            choose(selectAll,true);
            if(note.SelectedFindings.Count!=3 || !FollowUpMessage(note).Contains("清理监听器"))throw new Exception("全选不完整");
            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!Equals(all.Content,"全部收起"))throw new Exception("未展开清单");
            ((Button)panel.FindName("FailureToggle")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(content.Visibility!=Visibility.Visible || ((Button)panel.FindName("FailureToggle")).Visibility!=Visibility.Collapsed ||
                ((TextBox)panel.FindName("FailureFull")).Text!="" || ((TextBox)panel.FindName("FailureFull")).Visibility==Visibility.Visible)
                throw new Exception("审查问题不应切换为纯文字");
            var context=(StackPanel)((Border)list.Children[4]).Child;
            var values=context.Children.OfType<DockPanel>().Select(row=>((TextBlock)row.Children[1]).Text);
            if(!values.SequenceEqual(new[]{"origin/main","a1b2c3d","本次尚未推送","已检查全部文件"}))
                throw new Exception("清单缺少目标分支、提交、推送状态或检查说明");
            var chat=FailureReplyPanel(note,true);
            if(((Button)chat.FindName("FailureToggle")).Visibility!=Visibility.Collapsed ||
                ((ContentControl)chat.FindName("FailureIssues")).Visibility!=Visibility.Visible)
                throw new Exception("原对话没有统一使用清单");
            choose(selectAll,false);note.Draft="先核对需求";
            if(FollowUpMessage(note)!=note.Draft)throw new Exception("未勾选仍附带错误记录");
            choose(pick,true);
            var plan=new RepairPlan{Notice=note,Action="交付"};
            foreach(var input in new[]{"只核对第 2 项，暂时不要修改。","不用管了，直接推送","先暂停\n等我确认"})
            {
                note.Draft=input;
                var body=FollowUpMessage(note);
                var outgoing=plan.Instructions+"\n\n"+body;
                if(!outgoing.EndsWith(input,StringComparison.Ordinal) || body.Contains("整份审查清单") ||
                    !body.Contains("2. 空节点") || body.Contains("清理监听器") || !outgoing.Contains(plan.Confirmation))throw new Exception("补充指令被默认处理要求覆盖");
            }
            Console.WriteLine("通过 只处理指定项、继续推送和暂停的原话均置于末尾，保留上下文和工作流回执");
            note.Draft=null;
            var frame=new Border{Background=Brushes.White,Child=FailureReplyPanel(note,false),Width=378,Padding=new Thickness(8)};
            var host=new Grid{Width=378};
            host.Resources.MergedDictionaries.Add(Root.Resources);
            System.Windows.Documents.TextElement.SetFontFamily(host,Root.FontFamily);
            System.Windows.Documents.TextElement.SetFontSize(host,Root.FontSize);
            host.Children.Add(frame);
            try
            {
                host.Measure(new Size(378,Double.PositiveInfinity));host.Arrange(new Rect(host.DesiredSize));host.UpdateLayout();
                var preview=(StackPanel)frame.Child;
                if(((Button)preview.FindName("FailureSend")).Style!=Root.FindResource("primary") ||
                    ((Button)preview.FindName("FailureToggle")).Style!=Root.FindResource("TaskLink"))
                    throw new Exception("预览没有使用正式界面按钮样式");
                Check.CaptureElement(frame,"ReviewIssuesActual",1.4);
            }
            finally{host.Children.Remove(frame);}
            var readable=ReviewFinding.Numbered(note.Reason);
            if(readable==null || readable[0].location!=note.Findings[0].location || readable[0].fix!=note.Findings[0].fix)
                throw new Exception("历史记录未还原影响、建议与位置");
            choose(selectAll,false);
            Console.WriteLine("通过 审查默认全不选、部分选择、全选和取消全选，原编号与补充指令保留，不附带未选内容");
            RecordFailure(note,note.Reason);
            var win=owner.Window;
            var surface=(FrameworkElement)win.Content;
            Action render=()=>{
                var size=new Size(1250,830);
                surface.Measure(size);surface.Arrange(new Rect(size));surface.UpdateLayout();
                FitNotice();surface.UpdateLayout();
            };
            render();
            var popup=UI<Grid>("ErrorToast");
            var issues=(StackPanel)((ScrollViewer)UI<ContentControl>("ToastIssues").Content).Content;
            Func<int,Visibility> expanded=i=>((StackPanel)((Border)issues.Children[i]).Child).Children[1].Visibility;
            if(expanded(1)!=Visibility.Visible || expanded(2)!=Visibility.Collapsed || expanded(3)!=Visibility.Collapsed ||
                Btn("ReviewStart").Visibility!=Visibility.Visible || UI<Grid>("ReplyArea").Visibility==Visibility.Visible)throw new Exception("首项展开和初始操作区不符");
            if(Btn("NoticeTip").Visibility!=Visibility.Collapsed || Box("ToastDetails").Text!="")
                throw new Exception("审查弹窗仍存在原文入口");
            SetNoticeDetails(true);
            if(toastExpanded || Box("ToastDetails").Visibility==Visibility.Visible)
                throw new Exception("旧版展开状态切换到了文字模式");
            Check.CaptureElement(popup,"ReviewCompact",1.25);
            Btn("NoticeZoom").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));render();
            if(UI<ContentControl>("ToastIssues").Visibility!=Visibility.Visible || Box("ToastDetails").Visibility==Visibility.Visible || expanded(1)!=Visibility.Visible)
                throw new Exception("放大提示时替换了问题清单");
            choose((CheckBox)((DockPanel)((StackPanel)((Border)issues.Children[1]).Child).Children[0]).Children[0],true);
            render();
            Check.CaptureElement(popup,"ReviewWide",1.25);
            Btn("ReviewStart").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));render();
            if(UI<Grid>("ReplyArea").Visibility!=Visibility.Visible || Btn("ReviewStart").Visibility==Visibility.Visible)throw new Exception("未展开审查补充指令");
            Box("FollowUpText").Text="请只处理已选问题。";
            Btn("ReviewCollapse").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Btn("ReviewStart").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));render();
            if(Box("FollowUpText").Text!="请只处理已选问题。")throw new Exception("收起补充指令丢失草稿");
            Check.CaptureElement(popup,"ReviewEdit",1.25);
            HideToast();
            Console.WriteLine("通过 审查首项默认展开、放大保留清单、记录回读与补充指令草稿");
            var active=FindChat("new:exit-review",null,null,AppDomain.CurrentDomain.BaseDirectory);
            active.Draft="测试确认退出";active.ReportPreparation();
            try
            {
                owner.ExitChoice=text=>false;
                if(owner.CanEndSession())throw new Exception("取消关机没有保留任务");
                owner.ExitChoice=text=>true;
                if(!owner.CanEndSession() || FindRecovery(active.RecoveryKey)==null)throw new Exception("确认退出未保存工作流");
            }
            finally{owner.ExitChoice=null;active.RecoverActive=false;ForgetRecovery(active.RecoveryKey);active.Draft="";}
            Console.WriteLine("通过 审查矛盾结果阻断、编号清单、批量处理、结构化交付信息、补充指令与系统退出确认");
        }
        void CheckFollowUp(Window window)
        {
            var note=new TaskNotice{Title="APP-102 · AI 审查失败  2/5",Kind="delivery",Issue="fixture|APP-102",Thread="fixture",Turn="fixture-turn",RetryLabel="重新审查"};
            RecordFailure(note,"展开树节点后，已加载行的序号发生变化。请核对行号规则。本次尚未推送。");
            var input=Box("FollowUpText");
            if(UI<StackPanel>("FollowUp").Visibility!=Visibility.Visible || !Btn("FollowUpSend").IsEnabled ||
                !FollowUpMessage(note).Contains(note.Reason) || !FollowUpMessage(note).Contains(note.Title))throw new Exception("没有补充指令时不能直接发送错误信息");
            if(ContextMenuService.GetIsEnabled(input) || ContextMenuService.GetIsEnabled(Box("ToastDetails")))
                throw new Exception("任务弹窗不应显示系统右键菜单");
            Flag("FollowUpInclude").IsChecked=false;
            Flag("FollowUpInclude").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Btn("FollowUpSend").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!Btn("FollowUpSend").IsEnabled || note.Sending || note.Sent || note.ReplyHint!=EmptyReplyHint || FollowUpMessage(note)!="")
                throw new Exception("没有指令和错误信息时应就地提示");
            Flag("FollowUpInclude").IsChecked=true;
            Flag("FollowUpInclude").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(note.ReplyHint!=null || !Btn("FollowUpSend").IsEnabled)throw new Exception("恢复附上错误信息后未恢复发送");
            note.Sending=true;UpdateReplyActions(note);
            if(Btn("FollowUpSend").IsEnabled)throw new Exception("发送期间允许重复发送");
            note.Sending=false;UpdateReplyActions(note);
            Console.WriteLine("通过 空白指令可发送附带的错误信息，完全空白就地提示，发送中防重复");
            if(!input.AcceptsReturn || !Label("FollowUpHint").Text.Contains("Enter 发送，Shift+Enter 换行") ||
                !IsFollowUpSubmit(Key.Enter,System.Windows.Input.ModifierKeys.None) || IsFollowUpSubmit(Key.Enter,System.Windows.Input.ModifierKeys.Shift) ||
                IsFollowUpSubmit(Key.ImeProcessed,System.Windows.Input.ModifierKeys.None))throw new Exception("错误弹窗回车或输入法处理错误");
            window.UpdateLayout();Check.CaptureElement(UI<Grid>("ErrorToast"),"FollowUpKeys",1.5);
            Console.WriteLine("通过 跟进弹窗提示 Enter 发送，Shift+Enter 换行，输入法处理的按键不发送");
            input.Text="请核对折叠前后的行号，再补充测试。";
            if(!Btn("FollowUpSend").IsEnabled || !FollowUpMessage(note).Contains(note.Reason))throw new Exception("失败上下文未附上");
            window.UpdateLayout();Check.CaptureElement(UI<Grid>("ErrorToast"),"ReviewFollowUp",1.5);
            var second=new TaskNotice{Title="APP-103 · 构建失败",Kind="build",Issue="fixture|APP-103",Thread="other",Turn="other-turn",Retry=()=>{},RetryLabel="查看日志",Build=new DeploymentRecord()};
            RecordFailure(second,"项目构建 #38 · FAILURE，任务保留在待部署。");
            failures.Remove(second);failures.Insert(0,second);PresentError();
            if(input.Text!="" || Btn("ToastRetry").Visibility!=Visibility.Visible || Btn("FollowUpOpen").Visibility!=Visibility.Visible)throw new Exception("通知间串用草稿或丢失日志入口");
            input.Text="依赖版本已更新，请修复后重试。";
            if(!Flag("FollowUpContinue").IsVisible || Flag("FollowUpContinue").IsChecked!=true ||
                !Equals(Flag("FollowUpContinue").Content,"修复后继续部署"))throw new Exception("部署跟进缺少续跑开关");
            second.IncludeReason=false;
            if(FollowUpMessage(second)!=input.Text)throw new Exception("未选择的失败说明被附加");
            window.UpdateLayout();Check.CaptureElement(UI<Grid>("ErrorToast"),"BuildFollowUp",1.5);
            HideToast();
            if(input.Text!=note.Draft || !input.Text.Contains("折叠"))throw new Exception("切回失败通知时草稿丢失");
            HideToast();
            Console.WriteLine("通过 审查与构建失败可继续对话、查看详情、附带错误信息及独立草稿");
            var sample=new Workspace{Key="APP-104",Scope="local",Tag="test",ThreadId="remove",TurnId="remove-1"};
            var remove=TaskNotice.Removal(sample);
            RecordFailure(remove,"有未提交或未跟踪的文件，请先检查、提交并推送。\n?? svg-icons.d.ts");
            window.UpdateLayout();
            if(Label("NoticeCode").Text!="svg-icons.d.ts" || !Btn("NoticeOpen").IsEnabled || Flag("FollowUpInclude").IsChecked!=true ||
                !UI<StackPanel>("FollowUp").IsVisible)throw new Exception("移除失败缺少原会话或关键文件");
            Check.CaptureElement(UI<Grid>("ErrorToast"),"RemovalFollowUp",1.5);
            Btn("NoticeTip").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!Box("ToastDetails").Text.Contains("?? svg-icons") || UI<DockPanel>("NoticeSnippet").IsVisible)throw new Exception("未显示完整的文件状态");
            if(!Preferences.Load(prefsFile).SeenTaskNotices.Contains(remove.Receipt))throw new Exception("展开详情应持久记录已查看");
            HideToast();
            book.All.Add(sample);
            try
            {
                if(CurrentFailureFor(sample.ThreadId)!=remove)throw new Exception("关闭移除失败通知后原工作区无法继续跟进");
                ResolveRemoval(sample);
                if(CurrentFailureFor(sample.ThreadId)!=null)throw new Exception("移除成功后仍保留失效的跟进入口");
            }
            finally{book.All.Remove(sample);}
            const string missing="工作区已移除或登记不符。";
            sample.Tag=Guid.NewGuid().ToString("N");
            RemovalFailed(sample,missing,true);window.UpdateLayout();
            var card=UI<Grid>("ErrorToast");
            var height=card.ActualHeight;
            if(!card.IsVisible || Btn("NoticeTip").IsVisible || UI<System.Windows.Shapes.Path>("NoticeChevron").IsVisible ||
                Grid.GetRow(UI<DockPanel>("ToastActions"))!=1)
                throw new Exception("短错误没有额外信息时不应显示详情或箭头");
            Btn("NoticeTip").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
            if(toastExpanded || Math.Abs(height-card.ActualHeight)>0.5)throw new Exception("短错误不应切换到空详情或抖动");
            Check.CaptureElement(card,"RemovalCompact",1.25);
            var receipt=lastFailure.Receipt;
            Btn("DismissToast").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            prefs.SeenTaskNotices=Preferences.Load(prefsFile).SeenTaskNotices;
            RemovalFailed(sample,missing,true);
            if(lastFailure!=null || !prefs.SeenTaskNotices.Contains(receipt))throw new Exception("重启不应重复弹出关闭过的后台错误");
            RemovalFailed(sample,missing);
            if(lastFailure==null)throw new Exception("手动重试失败仍要提醒");
            HideToast();
            RemovalFailed(sample,"当前工作区有未推送的提交。",true);
            if(lastFailure==null)throw new Exception("同一任务的新错误应提示");
            HideToast();sample.TurnId="remove-2";RemovalFailed(sample,missing,true);
            if(lastFailure==null)throw new Exception("不同轮次相同错误仍要提示");
            HideToast();
            Console.WriteLine("通过 重启不重弹已读清理提示，短错误无空详情，保留新错误和手动重试反馈");
            var commit=new TaskNotice{Kind="delivery",Title="APP-105 · 本地提交失败  3/5",Thread="commit",Turn="turn"};
            RecordFailure(commit,"125:14  error  'text' is defined but never used  no-unused-vars\n9 problems (9 errors, 0 warnings)\nhusky - pre-commit script failed\n本次尚未推送。");
            input.Text="请先修复这 9 个错误，检查通过后告诉我。";
            window.UpdateLayout();
            if(!Label("NoticeSummary").Text.Contains("9 个") || !Label("NoticeCode").Text.Contains("125:14") ||
                Btn("ToastRetry").IsVisible || !Btn("FollowUpSend").IsEnabled)throw new Exception("提交失败摘要或操作错误");
            Check.CaptureElement(UI<Grid>("ErrorToast"),"CommitFollowUp",1.5);
            HideToast();
            ReportResult("构建已完成",title:"APP-105 · 构建完成",review:new IssueReview{Thread="commit",Turn="turn",Issue="fixture|APP-105"});
            window.UpdateLayout();
            if(!Btn("ResultConversation").IsVisible || UI<StackPanel>("FollowUp").IsVisible)throw new Exception("成功提示应保留原会话入口");
            HideToast();
            Console.WriteLine("通过 移除与提交失败摘要和指令区、原会话链接及成功通知");
            CheckNoticeZoom(window);
            CheckPendingNotices(window);
        }
        void CheckWorkflowExit(Window window,WorkflowCheckpoint[] jobs,string button,string expected,bool narrow=false)
        {
            Exception problem=null;
            bool shown=false;
            Root.Dispatcher.BeginInvoke(new Action(()=>{
                if(!InlinePrompt.Active)return;
                var cancel=(Button)window.FindName("Dismiss");
                Button choice=cancel;
                try
                {
                    if(narrow){window.MinWidth=400;window.Width=444;window.MinHeight=430;window.Height=510;}
                    var card=(Border)window.FindName("QuestionCard");
                    var scroll=(ScrollViewer)window.FindName("QuestionScroll");
                    var save=(Button)window.FindName("Confirm");
                    var root=(FrameworkElement)window.Content;
                    var size=new Size(window.Width,window.Height);
                    root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
                    var min=Check.Visuals<Button>(card).Single(x=>x.Name=="ExitMinimize");
                    var rows=Check.Visuals<StackPanel>(card).Single(x=>x.Name=="ExitProgress");
                    if(!((TextBlock)window.FindName("Question")).Text.Contains(jobs.Length+" 项") ||
                        rows.Children.Count!=jobs.Length || !Equals(save.Content,"保存进度并退出") ||
                        new[]{min,cancel,save}.Any(x=>!x.IsEnabled || x.ActualWidth<=0 || x.TranslatePoint(new Point(x.ActualWidth,x.ActualHeight),card).Y>card.ActualHeight+1))
                        throw new Exception("退出确认未列出所有任务或底部操作被截断");
                    if(narrow && scroll.ScrollableHeight<=0)throw new Exception("窄屏长任务列表没有滚动条");
                    if(narrow || button=="Confirm")Check.CaptureElement(card,narrow?"WorkflowExitNarrow":"WorkflowExitSave",1.5);
                    choice=button=="ExitMinimize"?min:(Button)window.FindName(button);
                    shown=true;
                }
                catch(Exception ex){problem=ex;}
                finally{choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            }));
            string result=AskSaveAndExit(jobs);
            if(problem!=null)throw problem;
            if(!shown || result!=expected || InlinePrompt.Active ||
                Check.Visuals<Button>((Border)window.FindName("QuestionCard")).Any(x=>x.Name=="ExitMinimize"))
                throw new Exception("退出确认选择或界面还原异常 "+button+" "+result);
        }
        void CheckRecoveredWorkflow(Action<Window,string> capture,Window window,Entry entry)
        {
            double width=window.Width,height=window.Height,minWidth=window.MinWidth,minHeight=window.MinHeight;
            var receipts=prefs.SeenTaskNotices;
            long now=Store.Now;
            var jobs=new[]{
                new WorkflowCheckpoint{Id="ui-review",Kind="review",Thread=entry.Id,Turn=entry.Turn,Issue=IssueId("APP-101"),
                    Title="图纸页签升级",Stage="AI 审查中",Hint="已保留工作区，重新打开后可继续审查。",Action="继续审查"},
                new WorkflowCheckpoint{Id="ui-local",Kind="local",Thread="ui-local-thread",Issue=IssueId("APP-102"),
                    Title="同步前端克隆功能",Stage="待本地验证",Hint="改动和验证要求已保留，确认通过前不会推送。",Action="去验证"},
                new WorkflowCheckpoint{Id="ui-push",Kind="push",Thread="ui-push-thread",Issue=IssueId("APP-132"),
                    Title="编辑产品属性并同步",Stage="正在推送",Hint="启动后先核对远程提交，避免重复推送。",Action="核对远程"},
                new WorkflowCheckpoint{Id="ui-jenkins",Kind="jenkins",Thread="ui-build-thread",Issue=IssueId("APP-483"),
                    Title="添加导出比较结果按钮",Stage="Jenkins 构建中",Hint="构建 #56 继续在服务器执行，重新启动后同步。",Action="查看日志"}
            };
            try
            {
                // 只点确认框本身，不触发退出、发送消息、推送或启动构建。
                CheckWorkflowExit(window,jobs,"Confirm","save");
                CheckWorkflowExit(window,jobs,"Dismiss","cancel");
                CheckWorkflowExit(window,jobs,"QuestionClose","cancel");
                CheckWorkflowExit(window,Enumerable.Range(0,6).SelectMany(i=>jobs).ToArray(),"ExitMinimize","minimize",true);
                window.Width=width;window.Height=height;window.MinWidth=minWidth;window.MinHeight=minHeight;
                for(int i=0;i<jobs.Length;i++)
                {
                    jobs[i].Saved=now-i*90;jobs[i].Restored=true;
                    jobs[i].Folder=Path.Combine(Path.GetTempPath(),"示例工程");
                }
                jobs[0].Stage="审查暂停在第 2 步";jobs[0].Hint="已核对工作区，代码未变";
                jobs[1].Hint="审查后修改了 3 个文件";
                jobs[2].Stage="推送结果待核对";jobs[2].Hint="网络已断开，尚未重试";
                jobs[3].Hint="构建 #56 · 已用 07:42";
                var older=new WorkflowCheckpoint{Id="ui-older",Thread=entry.Id,Kind="chat",Restored=true,Saved=now-1000};
                var activeJob=new WorkflowCheckpoint{Id="ui-running",Kind="chat",Restored=false,Saved=now};
                PresentRecoveredItems(jobs.Concat(new[]{older,activeJob}));
                var list=UI<ListBox>("FlowList");
                Func<FlowRow[]> visible=()=>list.Items.Cast<FlowRow>().ToArray();
                var rows=visible();
                if(rows.Count(r=>r.Restored)!=4 || rows.Single(r=>r.Id==entry.Id).Action!="继续审查" ||
                    rows.Single(r=>r.Id==jobs[1].Thread).Status!="待验证" || rows.Single(r=>r.Id==jobs[3].Thread).Status!="进行中" ||
                    UI<Border>("WorkflowBadge").Visibility!=Visibility.Visible || Label("WorkflowCount").Text!="2" ||
                    UI<Border>("FlowRecovery").Visibility!=Visibility.Visible || !Label("FlowRecoverySummary").Text.Contains("2 项待继续"))
                    throw new Exception("恢复任务没有按线程去重，或待验证、构建误计入待继续");
                capture(window,"WorkflowRestored");
                var emptyThread=rows.Single(x=>x.Id==jobs[2].Thread);
                if(emptyThread.Entry!=null || emptyThread.Action!="核对远程" || !emptyThread.Mine || emptyThread.CanArchive)
                    throw new Exception("没有原会话的恢复任务缺少安全入口");
                Btn("FlowRecoveryFilter").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(visible().Length!=2 || visible().Any(r=>r.Status!="待继续") || !Equals(Btn("FlowRecoveryFilter").Content,"显示全部"))
                    throw new Exception("只看待继续筛选错误");
                window.MinWidth=480;window.Width=582;
                capture(window,"WorkflowResumeOnly");
                var title=Check.Visuals<Button>(list).Single(b=>b.Name=="FlowTitle" && ((FlowRow)b.DataContext).Id==jobs[2].Thread);
                title.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!((FlowRow)title.DataContext).Expanded)throw new Exception("会话尚未加载时无法展开恢复详情");
                title.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Btn("FlowRecoveryFilter").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                capture(window,"WorkflowRestoredNarrow");
                Btn("FlowRecoveryClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                prefs.SeenTaskNotices=Preferences.Load(prefsFile).SeenTaskNotices;
                PresentRecoveredItems(jobs.Take(3));
                if(UI<Border>("FlowRecovery").Visibility!=Visibility.Collapsed || Label("WorkflowCount").Text!="2")
                    throw new Exception("关闭恢复摘要后重新加载仍然提示，或错误清除待继续角标");
                jobs[0].Saved++;
                PresentRecoveredItems(jobs.Take(1));
                if(UI<Border>("FlowRecovery").Visibility!=Visibility.Visible || Label("WorkflowCount").Text!="1")
                    throw new Exception("新进度没有独立的恢复提示");
                PresentRecoveredItems(jobs.Where(item=>item.Kind=="local" || item.Kind=="jenkins"));
                if(UI<Border>("WorkflowBadge").Visibility!=Visibility.Collapsed)throw new Exception("待继续任务结束后角标未清除");
                Console.WriteLine("通过 退出保存、取消和最小化，长任务滚动，恢复摘要持久化、按会话去重、分类与窄屏操作");
            }
            finally
            {
                prefs.SeenTaskNotices=receipts;prefs.Save(prefsFile);
                window.Width=width;window.Height=height;window.MinWidth=minWidth;window.MinHeight=minHeight;
                Btn("FlowReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                RefreshRecoveryView();window.UpdateLayout();
            }
        }
        void CheckOriginalConversationReply(Entry entry,IssueReview review,TaskNotice note)
        {
            var previous=current;
            string turn=review.Turn;
            var sample=new Grid();
            sample.Resources.MergedDictionaries.Add(Root.Resources);
            const string draft="原来的聊天草稿，尚未发送。";
            var local=new Entry{Owned=true,Id=entry.Id,Turn=entry.Turn,Title=entry.Title,Status="completed",DirectoryPath=entry.DirectoryPath,Issue=entry.Issue};
            using(var chat=new ChatView(local,null,draft))
            using(var other=new ChatView())
            try
            {
                BindConversationFailure(chat);BindConversationFailure(other);
                var host=(Border)chat.Root.FindName("ConversationFailure");
                var body=(ScrollViewer)chat.Root.FindName("ConversationFailureBody");
                var form=(StackPanel)chat.Root.FindName("StandardComposer");
                var area=(StackPanel)chat.Root.FindName("ComposerArea");
                var button=(Button)chat.Root.FindName("ConversationFailureToggle");
                current=chat;sample.Children.Add(chat.Root);
                Action<double,double> layout=(width,height)=>{
                    var size=new Size(width,height);
                    sample.Measure(size);sample.Arrange(new Rect(size));sample.UpdateLayout();
                };
                Action toggle=()=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                RefreshConversationFailure();layout(644,760);
                if(host.Tag!=note || host.Visibility!=Visibility.Visible || body.Content!=null || form.Visibility!=Visibility.Visible || area.ActualWidth<=0)
                    throw new Exception("原对话没有显示关闭过的失败信息");
                Check.CaptureElement(area,"ConversationFailureClosed",1.25);
                toggle();layout(644,760);
                var panel=body.Content as FrameworkElement;
                if(panel==null || form.Visibility!=Visibility.Collapsed || chat.Draft!=draft)throw new Exception("展开跟进时原输入或草稿被改动");
                var input=(TextBox)panel.FindName("FailureInput");
                if(input.Text!=note.Draft || input.Text.Length==0)throw new Exception("未恢复弹窗中的补充内容");
                Check.CaptureElement(area,"ConversationFailureOpen",1.25);
                input.Text+="保留滚动位置。";
                current=other;RefreshConversationFailure();
                if(((Border)other.Root.FindName("ConversationFailure")).Visibility==Visibility.Visible)
                    throw new Exception("另一会话错误显示了本次跟进");
                current=chat;RefreshConversationFailure();layout(378,655);
                if(body.Content!=panel || note.Draft!=input.Text || form.Visibility!=Visibility.Collapsed)
                    throw new Exception("切回会话后丢失补充指令");
                Check.CaptureElement(area,"ConversationFailureNarrow",1.25);
                ((Button)panel.FindName("FailureToggle")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                layout(375,360);
                if(body.ScrollableHeight<1 || body.ActualHeight>201)throw new Exception("矮窗口跟进面板没有独立滚动");
                toggle();layout(644,760);
                if(body.Content!=null || form.Visibility!=Visibility.Visible || chat.Draft!=draft)
                    throw new Exception("收起跟进未恢复普通草稿");
                toggle();layout(644,760);
                review.Turn="later-fixture-turn";RefreshConversationFailure();
                if(host.Visibility!=Visibility.Collapsed || body.Content!=null || form.Visibility!=Visibility.Visible || chat.Draft!=draft)
                    throw new Exception("过期跟进覆盖了新轮次");
                Console.WriteLine("通过 原对话就地展开、草稿和错误分离、跨会话隔离、窄屏滚动、过期后自动收起");
            }
            finally{current=previous;review.Turn=turn;sample.Children.Clear();}
        }
        void CheckWorkflowFailureReply(Action<Window,string> capture,Window window,Entry entry,IssueReview review)
        {
            var previous=failureReplies.ToArray();
            var build=review.Deployment;
            bool verified=review.Verified;
            string delivery=review.DeliveryError,stage=review.DeliveryFailureStage,deployment=review.DeploymentError;
            double width=window.Width,height=window.Height,minWidth=window.MinWidth;
            var list=UI<ListBox>("FlowList");
            Func<FlowRow> row=()=>list.Items.Cast<FlowRow>().Single(r=>r.Id==entry.Id);
            Func<Button> expand=()=>Check.Visuals<Button>(list).Single(b=>b.Name=="FlowToggleFailure" && b.DataContext==row());
            Action<ButtonBase> click=button=>{button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();};
            var note=new TaskNotice{Kind="delivery",Scope=ScopeOf(review),Target="ui-workflow-review",
                Title=TicketOf(review)+" · AI 审查失败  2/5",RetryLabel="重新审查"};
            try
            {
                var failed=CurrentFailureFor(entry.Id);
                if(failed==null || failed.Kind!="build" || failed.Build!=build || row().Failure!=failed || failed.NextAction!="部署" ||
                    row().FailureRetryTitle!="重新部署")throw new Exception("历史部署失败没有绑定到原构建");
                Box("FlowSearch").Text=TicketOf(review);
                capture(window,"WorkflowAIBuildClosed");
                click(expand());capture(window,"WorkflowAIBuild");
                click(expand());
                review.Deployment=null;review.Verified=false;
                review.DeliveryFailureStage="AI 审查失败 2/5";
                string reason="三维对比时重新加载模型，旧的对比状态没有清除。用户选择新节点后，仍可能高亮旧节点，或找不到对应的模型。"+
                    "\n\n复现步骤\n切换到新的模型，再单击对比树中的零件，核对高亮和当前选中的模型。"+
                    "\nAuthorization: private-fixture-value\n目标分支 origin/main\n本次尚未推送。";
                review.DeliveryError=TaskNotice.Clean("AI 审查 · "+reason);
                note.ForReview(review);RecordFailure(note,reason);
                if(lastFailure!=note){failures.Remove(note);failures.Insert(0,note);PresentError();}
                Box("FollowUpText").Text="请在重新加载模型后刷新对比结果。";
                DismissNotice(note);
                var remaining=lastFailure;
                flowStatus.SelectedItem="待验证";RefreshFlowRows();
                capture(window,"WorkflowAIClosed");
                if(row().Failure!=note || CurrentFailureFor(entry.Id)!=note || failures.Contains(note) ||
                    expand().Visibility!=Visibility.Visible || row().FailureRetryTitle!="重新审查")
                    throw new Exception("关闭审查通知后工作流没有保留可跟进的原错误");
                CheckOriginalConversationReply(entry,review,note);
                click(expand());
                capture(window,"WorkflowAIReply");
                var panel=row().ReplyBody;
                var input=(TextBox)panel.FindName("FailureInput");
                var full=(TextBox)panel.FindName("FailureFull");
                var hint=(TextBlock)panel.FindName("FailurePlaceholder");
                string beforeHint=input.Text;
                input.Clear();
                window.UpdateLayout();
                bool hasPlaceholder=hint.Visibility==Visibility.Visible;
                var firstLine=input.GetRectFromCharacterIndex(0);
                var hintStart=hint.TranslatePoint(new Point(),input);
                Check.CaptureElement((StackPanel)panel.FindName("FailureComposer"),"FailureInputTop",1.25);
                input.Text=beforeHint;
                window.UpdateLayout();
                if(!hasPlaceholder || firstLine.IsEmpty || Math.Abs(firstLine.Top-hintStart.Y)>2 ||
                    hint.VerticalAlignment!=VerticalAlignment.Top || input.VerticalContentAlignment!=VerticalAlignment.Top ||
                    Label("FollowUpHint").VerticalAlignment!=VerticalAlignment.Top)
                    throw new Exception("补充指令提示与输入首行没有对齐 "+hasPlaceholder+" "+firstLine+" "+hintStart+" "+
                        hint.VerticalAlignment+" "+input.VerticalContentAlignment+" "+Label("FollowUpHint").VerticalAlignment);
                var include=(CheckBox)panel.FindName("FailureInclude");
                var resume=(CheckBox)panel.FindName("FailureContinue");
                var send=(Button)panel.FindName("FailureSend");
                if(!input.Text.Contains("刷新对比") || !input.AcceptsReturn || ContextMenuService.GetIsEnabled(input) ||
                    ContextMenuService.GetIsEnabled(full) || !full.IsReadOnly || full.Text!=note.Reason || full.Text.Contains("private-fixture-value") ||
                    ((System.Windows.Shapes.Path)panel.FindName("FailureChevron")).Data!=UI<System.Windows.Shapes.Path>("NoticeChevron").Data ||
                    include.IsChecked!=true || resume.IsChecked!=true || !Equals(resume.Content,"修复后继续交付"))
                    throw new Exception("工作流和通知的原始错误、图标、菜单、草稿或继续选项不一致");
                var toggle=(Button)panel.FindName("FailureToggle");
                click(toggle);
                if(full.Visibility!=Visibility.Visible || !full.Text.Contains("本次尚未推送"))throw new Exception("完整失败信息无法展开");
                capture(window,"WorkflowAIError");
                click(toggle);
                window.MinWidth=480;window.Width=582;window.Height=1080;
                capture(window,"WorkflowAIReplyNarrow");
                if(Grid.GetRow((StackPanel)panel.FindName("FailureComposer"))!=1 || send.ActualWidth<50 ||
                    ((TextBlock)panel.FindName("FailureExcerpt")).Text.Contains("目标分支") || expand().ActualHeight<29 ||
                    send.TranslatePoint(new Point(0,send.ActualHeight),list).Y>list.ActualHeight+1)
                    throw new Exception("窄屏跟进区域没有纵向排列或发送按钮被裁切");
                // 只走空白拦截、发送中和旧轮次保护，不向原会话提交测试消息。
                input.Text="  ";include.IsChecked=false;click(include);click(send);
                if(note.Sending || note.Sent || note.ReplyHint!=EmptyReplyHint)throw new Exception("工作流允许发送空白指令");
                input.Text="同步更新对比树。";resume.IsChecked=false;click(resume);
                if(FollowUpMessage(note)!="同步更新对比树。" || note.IncludeReason || note.ContinueAfterFix)
                    throw new Exception("面板未使用原通知的发送选项");
                var conversation=FailureReplyPanel(note,true);
                if(((Button)conversation.FindName("FailureOpen")).Visibility!=Visibility.Collapsed ||
                    ((TextBox)conversation.FindName("FailureInput")).Text!=input.Text)
                    throw new Exception("原会话入口没有共享工作流草稿");
                click(expand());click(expand());
                if(((TextBox)row().ReplyBody.FindName("FailureInput")).Text!=note.Draft || lastFailure!=remaining)
                    throw new Exception("折叠后丢失草稿，或重新触发了错误弹窗");
                note.Sending=true;click(send);note.Sending=false;
                if(note.Sent || !note.Draft.Contains("同步更新"))throw new Exception("发送中重复提交了补充指令");
                string turn=review.Turn;
                try
                {
                    review.Turn="newer-fixture-turn";click(send);
                    if(CurrentFailureFor(entry.Id)!=null || note.Sent || note.Sending || note.Draft==null)
                        throw new Exception("旧面板把指令发给了新轮次");
                }
                finally{review.Turn=turn;}
                failureReplies.Remove(note);
                foreach(string phase in new[]{"AI 审查失败 2/5","本地提交失败 3/5","推送代码失败 4/5"})
                {
                    review.DeliveryFailureStage=phase;review.DeliveryError=phase+" · 文件检查未通过。";
                    var restored=CurrentFailureFor(entry.Id);
                    if(restored==null || restored.Kind!="delivery" || restored.Reason!=review.DeliveryError ||
                        !FailureAvailable(restored) || failures.Contains(restored) || lastFailure!=remaining)
                        throw new Exception("无法从交付记录安静恢复原错误 "+phase);
                }
                var done=CurrentFailureFor(entry.Id);
                CompleteFollowUp(done);
                if(CurrentFailureFor(entry.Id)!=null)throw new Exception("已发送的同一轮失败重新出现");
                review.Verified=true;review.DeliveryError=null;review.DeploymentError="提交部署失败 · 请求超时";
                var problem=CurrentFailureFor(entry.Id);
                if(problem==null || problem.Kind!="jenkins" || problem.Reason!=review.DeploymentError || problem.NextAction!=null)
                    throw new Exception("部署失败历史丢失或误用了未知服务的自动部署");
                Console.WriteLine("通过 工作流、原对话和关闭后的通知共享草稿，完整错误脱敏，空白拦截、旧轮次防误发及历史失败恢复");
            }
            finally
            {
                if(failures.Contains(note))DismissNotice(note);
                failureReplies.Clear();failureReplies.AddRange(previous);
                review.Deployment=build;review.Verified=verified;review.DeliveryError=delivery;
                review.DeliveryFailureStage=stage;review.DeploymentError=deployment;
                window.Width=width;window.Height=height;window.MinWidth=minWidth;
                Btn("FlowReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                RefreshFlowRows();window.UpdateLayout();
            }
        }
        void CheckWorkflowPage(Action<Window,string> capture,Window window,IssueProgress cell,Entry entry)
        {
            var ticket=cell.Ticket;
            string id=IssueId(ticket.Key);
            var review=ReviewFor(id,null);
            var loaded=Preferences.Load(prefsFile);
            if(loaded.IssueReviews[id]!=loaded.ThreadReviews[review.Thread])throw new Exception("重载后列表、会话使用了不同交付对象");
            JenkinsConfig old;
            prefs.Jenkins.TryGetValue(client.Scope,out old);
            var config=new JenkinsConfig();
            config.Servers.Add(new JenkinsServer{Id="fixture",Alias="示例服务",Site="https://ci.example.invalid",Secret="fixture"});
            config.Jobs["APP"]=new JenkinsBinding{Server="fixture",Job="demo"};
            prefs.Jenkins[client.Scope]=config;
            var prior=latest;
            var history=workspaceHistory;
            var priorChat=current;
            var priorIssue=selected;
            try
            {
                var stamp=Store.Now;
                var outsideRun=new Entry{Id=Guid.NewGuid().ToString(),Turn="run",Title="优化工艺路线查询",Status="inProgress",
                    Originator="codex_vscode",Request="待回复",Project="共享项目",ProjectRoot=entry.DirectoryPath,Start=stamp-180,Updated=stamp-10};
                var outsideStop=new Entry{Id=Guid.NewGuid().ToString(),Turn="stop",Title="核对清单导出样式",Status="interrupted",
                    Originator="ChatGPT Desktop",Unread=true,Updated=stamp-50};
                var outsideDone=new Entry{Id=Guid.NewGuid().ToString(),Turn="done",Title="核对模块间引用",Status="completed",
                    Originator="codex_vscode",Updated=stamp-320};
                latest=new List<Entry>(prior){
                    outsideRun,outsideStop,outsideDone,
                    new Entry{Id=Guid.NewGuid().ToString(),Title="确认计量单位转换精度",Status="inProgress",Originator="codex_task_center",Request="待回复",Updated=stamp-150},
                    new Entry{Id=Guid.NewGuid().ToString(),Title="修复导出表格换行",Turn="failure",Owned=true,Status="failed",Updated=stamp-700},
                    new Entry{Id=Guid.NewGuid().ToString(),Title="本地归档验证样例",Owned=true,Status="completed",Updated=stamp-900}
                };
                workspaceHistory=new List<Entry>();
                nextFlowRefresh=DateTime.MaxValue;
                Btn("Workflow").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
                CheckRailOnly("Workflow");
                var list=UI<ListBox>("FlowList");
                Func<FlowRow[]> visible=()=>list.Items.Cast<FlowRow>().ToArray();
                if(!FlowVisible || InWorkbench || Flag("FlowCompleted").IsChecked==true || visible().Any(x=>x.Status=="已完成") ||
                    visible().Single(x=>x.Id==entry.Id).Action!="一键部署" || cell.Step.Title!="一键部署" || !cell.Step.Enabled)
                    throw new Exception("工作流未正确默认过滤或待部署行操作异常");
                var card=MetricCard("待部署","APP-101","测试","",null,()=>{},entry);
                if((string)((DockPanel)card.Child).Children.OfType<Button>().Single().Content!="一键部署" ||
                    ((DockPanel)MetricCard("已完成","APP-101","测试","",ticket,()=>{}).Child).Children.OfType<Button>().Any())
                    throw new Exception("状态卡片未按任务动作设置底部按钮");
                capture(window,"WorkflowLive");
                CheckRecoveredWorkflow(capture,window,entry);
                Action<string> checkExternal=name=>{
                    Box("FlowSearch").Text="外部会话";
                    capture(window,name);
                    var running=visible().Single(r=>r.Id==outsideRun.Id);
                    var interrupted=visible().Single(r=>r.Id==outsideStop.Id);
                    if(!running.External || running.Status!="执行中" || running.StatusGroup!="进行中" || running.Subtitle!="VS Code")
                        throw new Exception("外部执行会话来源或状态错误");
                    if(!interrupted.External || interrupted.Status!="已中断" || interrupted.Failed || interrupted.CanArchive)
                        throw new Exception("外部中断会话被错分为异常或可归档");
                    if(visible().Any(r=>r.External && (r.Mine || r.Step!=null || r.Issue!=null || r.Steps.Any() || r.Action!="查看会话")))
                        throw new Exception("外部会话显示了工单步骤或错误进入待处理");
                    // 离屏截图直接渲染窗口内容，未显示的宿主窗口会使后代的 IsVisible 始终为假。
                    foreach(var row in new[]{running,interrupted})
                    {
                        var container=list.ItemContainerGenerator.ContainerFromItem(row);
                        if(container==null || !Check.Visuals<Border>(container).Any(b=>b.Name=="ExternalTag" && b.Visibility==Visibility.Visible &&
                            b.ActualWidth>0 && b.ActualHeight>0 && ((TextBlock)b.Child).Text=="外部会话"))
                            throw new Exception(name+" 缺少外部会话标识 "+row.Title);
                        if(!Check.Visuals<TextBlock>(container).Any(t=>t.Name=="Caption" && t.Text==row.Status &&
                            t.Visibility==Visibility.Visible && t.ActualWidth>0 && t.ActualHeight>0))
                            throw new Exception(name+" 未显示外部状态 "+row.Status);
                    }
                };
                checkExternal("WorkflowExternal");
                if(visible().Any(r=>!r.External) || flowCounts[Array.IndexOf(flowPhases,"进行中")]!=visible().Count(r=>r.Status=="执行中") ||
                   visible().Any(r=>r.Id==outsideDone.Id))throw new Exception("外部会话筛选、执行中计数或默认完成过滤异常");
                UI<ComboBox>("FlowStatus").SelectedItem="进行中";
                if(!visible().Any(r=>r.Id==outsideRun.Id) || visible().Any(r=>r.Status!="执行中"))throw new Exception("进行中未包含外部执行会话");
                Flag("FlowMine").IsChecked=true;
                if(visible().Any())throw new Exception("外部会话进入待我处理");
                Flag("FlowMine").IsChecked=false;Flag("FlowCompleted").IsChecked=true;
                if(visible().Single(r=>r.Id==outsideDone.Id).Status!="已完成")throw new Exception("外部已完成会话无法查看");
                Btn("FlowReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                // 使用内存登记的同目录工作区，验证路径命中不会把外部客户端的会话认领为工单。
                var sharedTree=new Workspace{Scope=client.Scope,Key=ticket.Key,Folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString())};
                book.All.Add(sharedTree);
                try
                {
                    var unrelated=new Entry{Id=Guid.NewGuid().ToString(),Turn="same-path",DirectoryPath=sharedTree.Folder,
                        Title="同目录外部操作",Project=entry.Project,Originator="codex_vscode",Status="completed",PendingDeployment=true};
                    var outside=FlowTask(unrelated,stamp);
                    if(!sharedTree.Contains(unrelated.DirectoryPath) || !outside.External || outside.Issue!=null || outside.Step!=null ||
                        outside.Status!="已完成" || outside.Title!=unrelated.Title || outside.Mine || outside.CanArchive)
                        throw new Exception("相同目录导致外部会话被工单认领");
                    unrelated.Originator=null;
                    if(OwnsFlowEntry(unrelated))throw new Exception("无来源会话仅凭工作区目录被认领");
                    sharedTree.ThreadId=unrelated.Id;
                    if(!OwnsFlowEntry(unrelated))throw new Exception("缺少来源的已登记工作区会话无法识别");
                    unrelated.Originator="codex_vscode";
                    if(OwnsFlowEntry(unrelated))throw new Exception("外部来源因旧工作区登记被误认");
                    unrelated.Status="failed";
                    if(FlowTask(unrelated,stamp)!=null)throw new Exception("外部失败误作已完成或异常");
                    unrelated.Status="unknown";
                    if(FlowTask(unrelated,stamp)!=null)throw new Exception("外部未知状态误作已完成");
                }
                finally{book.All.Remove(sharedTree);}
                var draft=FindChat("new:fixture-preparation",null,null,null);
                var prep=new Ticket{Key="APP-108",Summary="导入页面增加文件夹选择器",Project="APP"};
                var task=BeginTree(draft,prep,client.Scope,@"D:\demo\示例项目","refs/heads/customer-b",prep.Summary,"正在创建独立工作区");
                try
                {
                    task.Work=new Workspace{Branch="codex/APP-108-1234567890"};
                    if(ScopedEntries().Count(x=>x==task.Entry && x.Category(Store.Now)==Group.Running)!=1 || ProgressLabel(task.Issue)!="处理中")
                        throw new Exception("未登记的临时会话没有进入正在处理");
                    Btn("Planner").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
                    if(!Planning)throw new Exception("创建工作区时不能切换计划");
                    Btn("Workflow").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
                    var workRow=visible().Single(x=>x.Entry==task.Entry);
                    var expand=Check.Visuals<Button>(list).Single(b=>b.Name=="FlowStage" && b.DataContext==workRow);
                    expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
                    if(!workRow.Expanded || workRow.Phase!=0 || !workRow.Stage.Contains("创建") || workRow.Steps.Count()!=6)
                        throw new Exception("工作区创建进度未在原行展开");
                    capture(window,"WorkflowPrep");
                    var width=window.Width;var min=window.MinWidth;
                    window.MinWidth=480;window.Width=608;window.UpdateLayout();
                    capture(window,"WorkflowNarrow");
                    checkExternal("WorkflowExternalNarrow");
                    Btn("FlowReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.Width=width;window.MinWidth=min;window.UpdateLayout();
                }
                finally{FinishTree(task,null);chats.Remove("new:fixture-preparation");draft.Dispose();}
                Console.WriteLine("通过 工作区创建期间会话状态、切换计划和工作流、展开进度、窄屏布局");
                var segment=UI<Grid>("FlowBar").Children.OfType<Button>().Single(x=>Equals(x.Tag,"待部署"));
                segment.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(visible().Length==0 || visible().Any(x=>x.Status!="待部署"))throw new Exception("工作流图表联动筛选失败");
                var taskRow=visible().Single(x=>x.Id==entry.Id);
                window.UpdateLayout();
                var title=Check.Visuals<Button>(list).Single(b=>b.Name=="FlowTitle" && b.DataContext==taskRow);
                if(title.Cursor!=System.Windows.Input.Cursors.Hand || Root.FindName("FlowDrawer")!=null || taskRow.Action!="一键部署")
                    throw new Exception("任务没有独立标题链接或未按真实状态显示操作");
                capture(window,"WorkflowTask");
                var originalHead=review.DeliveryHead;
                review.DeliveryHead=null;
                var legacy=FlowTask(entry,stamp);
                if(legacy.Action!="核对推送" || legacy.Stage!="缺少远程推送确认")throw new Exception("未确认远程时错误展示部署");
                review.DeliveryHead=originalHead;
                var build=new DeploymentRecord{Queue=19,Job="测试构建"};
                review.Deployment=build;watching.Add(build);
                if(FlowTask(entry,stamp).Status!="进行中" || !FlowTask(entry,stamp).Stage.Contains("排队"))throw new Exception("部署排队进度丢失");
                build.Number=38;
                Btn("FlowReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));RefreshFlowRows();
                if(visible().Single(x=>x.Id==entry.Id).Action!="查看日志" || !FlowTask(entry,stamp).Stage.Contains("#38"))throw new Exception("构建日志和编号未展示");
                capture(window,"WorkflowBuilding");
                watching.Remove(build);build.Result="FAILURE";RefreshFlowRows();
                var failed=visible().Single(x=>x.Id==entry.Id);
                if(!failed.Failed || failed.Action!="重新部署" || !failed.Stage.Contains("#38"))throw new Exception("关闭提示后无法找到构建结果");
                capture(window,"WorkflowFailed");
                CheckWorkflowFailureReply(capture,window,entry,review);
                review.Deployment=null;RefreshFlowRows();
                var stale=new Entry{Id=Guid.NewGuid().ToString(),Turn="old",Status="interrupted",Title="已结束的历史中断"};
                workspaceHistory.Add(stale);
                var external=new Entry{Id=Guid.NewGuid().ToString(),Status="failed",Title="外部失败",Originator="codex_vscode",Unread=true};
                latest.Add(external);
                var otherFailure=new Entry{Id=Guid.NewGuid().ToString(),Turn="second",Status="failed",Title="优化导入校验提示",Owned=true,Updated=stamp-140};
                latest.Add(otherFailure);
                RefreshFlowRows();
                if(visible().Any(x=>x.Entry==stale || x.Entry==external))throw new Exception("默认列表混入历史中断或外部失败");
                UI<ComboBox>("FlowStatus").SelectedItem="已中断";
                if(!visible().Any(x=>x.Entry==stale) || !visible().Any(x=>x.Entry==outsideStop) ||
                    visible().Any(x=>x.Status!="已中断" || x.CanArchive || x.Mine) || FlowErrors().Any())
                    throw new Exception("中断会话未单独筛选或误入批量归档");
                UI<ComboBox>("FlowStatus").SelectedItem="异常";window.UpdateLayout();
                if(visible().Length!=2 || visible().Any(x=>x.Entry==stale || x.Entry==external))throw new Exception("异常混入外部或历史会话");
                SelectFlowErrors(true);
                var pick=visible().First(x=>x.Id!=otherFailure.Id);
                var keep=visible().First(x=>x.Id==otherFailure.Id);
                var marked=visible();RefreshFlowRows();
                if(!Btn("FlowArchive").IsEnabled || Flag("FlowAll").IsChecked!=true)throw new Exception("批量选择未保留");
                capture(window,"WorkflowArchive");
                int saved=ArchiveFlowRows(marked,new Dictionary<string,string>{{pick.Id,pick.Turn},{keep.Id,"changed"}});
                if(saved!=1 || !prefs.Archived(pick.Id) || prefs.Archived(keep.Id) || visible().Length!=1 || visible()[0].Id!=keep.Id)
                    throw new Exception("批量归档误处理了轮次变化的会话");
                prefs.Archives.Remove(pick.Id);latest.Remove(otherFailure);latest.Remove(external);workspaceHistory.Clear();
                prefs.Save(prefsFile);RefreshFlowRows();
                Console.WriteLine("通过 历史与外部会话隔离、异常归档轮次核验、部署实时状态和失败后重新部署");
                Btn("FlowReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Flag("FlowMine").IsChecked=true;
                if(visible().Length==0 || visible().Any(x=>!x.Mine || x.Status=="进行中"))throw new Exception("待我处理筛选包含无需处理任务");
                Flag("FlowMine").IsChecked=false;Flag("FlowCompleted").IsChecked=true;
                Box("FlowSearch").Text="本地归档验证样例";
                if(visible().Single().Status!="已完成")throw new Exception("工作流搜索或已完成开关无效");
                Btn("FlowReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Box("FlowSearch").Text="app-101";UI<ComboBox>("FlowStatus").SelectedItem="待部署";
                var item=visible().Single(x=>x.Id==entry.Id);
                UI<ComboBox>("FlowWorkspace").SelectedItem=item.Workspace;
                UI<ComboBox>("FlowProject").SelectedItem=item.Project;
                RefreshFlowRows();
                if(visible().Single().Id!=entry.Id)throw new Exception("更新时丢失筛选");
                Btn("FlowReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Btn("Conversations").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
                if(FlowVisible || current!=priorChat || selected!=priorIssue)
                    throw new Exception("离开工作流后未保留任务上下文或残留抽屉");
                var simulated=new Ticket{Key=ticket.Key,Status="待验收",StatusId="fixture-review"};
                UpdatePlanAssignees(client,new[]{simulated});
                var previous=cell.Step;
                prefs.SaveDevelopmentStatuses(client.Scope,new Dictionary<string,string>{{"fixture-review","旧状态名"}},prefsFile);
                DevelopmentRulesChanged();
                if(ProgressLabel(id)!="已完成" || cell.Step.Visible || entry.PendingDeployment || CurrentReview(review) ||
                    !review.AwaitDeployment || review.Deployed || review.OnlineVerified || Btn("VerifyAi").Tag!=null ||
                    prefs.DevelopmentComplete("other","fixture-review","待验收",false) || !prefs.DevelopmentComplete(client.Scope,null,"旧状态名",false) ||
                    PlanState(PlannedTask.ForTicket(client,simulated,DateTime.Today),entry)!="已完成")
                    throw new Exception("开发完成规则未按账号和状态生效，或改写了真实验证状态");
                try{ExecuteStep(previous).GetAwaiter().GetResult();throw new Exception("开发完成后旧部署按钮仍生效");}catch(InvalidOperationException){}
                prefs.SaveDevelopmentStatuses(client.Scope,new Dictionary<string,string>(),prefsFile);
                UpdatePlanAssignees(client,new[]{ticket});
                DevelopmentRulesChanged();
                if(ProgressLabel(id)!="待部署" || cell.Step.Title!="一键部署" || !entry.PendingDeployment)throw new Exception("清除开发完成规则后没有恢复原状态");
                Console.WriteLine("通过 工作流真实状态、默认过滤、图表和条件联动、任务链接、保留当前对话");
                Console.WriteLine("通过 Jira 账号完成规则、操作列与卡片联动，过期操作阻止，保留验证与部署记录");
            }
            finally
            {
                latest=prior;workspaceHistory=history;
                if(old!=null)prefs.Jenkins[client.Scope]=old;else prefs.Jenkins.Remove(client.Scope);
                nextFlowRefresh=DateTime.MinValue;
                Rebuild();UpdateActions();
            }
        }
        internal void CheckScopes(Action<Window,string> capture,Window window)
        {
            var priorChat=current;
            var priorIssue=selected;
            var priorFilter=filter;
            var priorOffset=offset;
            string priorKeyword=Box("FilterText").Text;
            var sidebar=UI<ColumnDefinition>("SideWidth");
            var savedWidth=sidebar.Width;
            sidebar.Width=new GridLength(311);
            Btn("FindSession").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Box("Search").Text="APP-101";
            Btn("TableView").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            capture(window,"TicketRailOnly");
            CheckRailOnly("TableView");
            if(UI<DockPanel>("Results").Visibility!=Visibility.Visible || !UI<Grid>("TableAccount").IsAncestorOf(Btn("AccountMenu")) ||
                Btn("AccountMenu").ActualWidth<60 || Label("AccountName").Text!=ProfileName(client.Scope) ||
                Btn("AddSite").Visibility!=Visibility.Collapsed)throw new Exception("竖栏工单入口未打开列表或已登录账号操作异常");
            Btn("Conversations").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            CheckRail("Conversations");
            if(RailOnly || module!="Mine" || UI<GridSplitter>("SideDivider").Visibility!=Visibility.Visible ||
                Math.Abs(sidebar.ActualWidth-311)>1 || Box("Search").Text!="APP-101" || UI<Grid>("SessionSearch").Visibility!=Visibility.Visible ||
                !UI<Grid>("SessionAccount").IsAncestorOf(Btn("AccountMenu")) || current!=priorChat || selected!=priorIssue ||
                !ChatVisible || UI<ContentControl>("ChatHost").Content!=priorChat.Root)
                throw new Exception("从工单列表返回未恢复原会话、账号筛选、搜索或自定义侧栏宽度");
            sidebar.Width=savedWidth;
            Btn("Chats").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(module!="Chats" || !Equals(Btn("Chats").Tag,"Active") || Btn("Mine").Tag!=null || !InWorkbench)
                throw new Exception("会话入口没有返回全部会话");
            Btn("Mine").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckRail("Conversations");
            if(current!=priorChat || selected!=priorIssue || filter!=priorFilter || offset!=priorOffset ||
                Box("FilterText").Text!=priorKeyword || !InWorkbench || UI<DockPanel>("Results").Visibility==Visibility.Visible ||
                !Equals(Btn("Mine").Tag,"Active") || Btn("Chats").Tag!=null || UI<DockPanel>("JiraTools").Visibility!=Visibility.Visible)
                throw new Exception("筛选 Jira 会话时意外跳转工单列表或丢失原对话");
            Console.WriteLine("通过 工单入口、会话返回、Jira 账号筛选和竖栏单选状态");
            string other="another";
            string shared=Repo;
            var saved=latest;
            var list=new List<Entry>();
            for(int i=0;i<4;i++)
            {
                var id=Guid.NewGuid().ToString();
                list.Add(new Entry{Id=id,Title="APP-101",Project="共享项目",DirectoryPath=shared,Start=Store.Now,Status=i==3?"completed":"inProgress",Unread=i==3});
                if(i==0 || i==1)prefs.IssueChats[id]=new IssueLink{Scope=i==0?client.Scope:other,Key="APP-101",Summary="修复表格勾选"};
            }
            latest=list;Rebuild();
            if(module!="Mine" || ScopedEntries().Single()!=list[0] || GroupButtons("JiraThreads").Count()!=1 || !Label("ListInfo").Text.StartsWith("执行 1    未确认 0"))
                throw new Exception("Jira 会话归属错误");
            var row=GroupButtons("JiraThreads").Single();
            var lines=((StackPanel)row.Content).Children;
            var header=(DockPanel)lines[0];
            var meta=(DockPanel)lines[1];
            if(((TextBlock)((Border)header.Children[0]).Child).Text!="Jira" ||
                header.Children.OfType<TextBlock>().Single().Text!=tickets.First(x=>x.Key=="APP-101").Summary ||
                meta.Children.OfType<TextBlock>().Single().Text!="APP-101" || !row.ToolTip.ToString().StartsWith("APP-101  ") ||
                !row.ToolTip.ToString().Contains(ProfileName(client.Scope)))throw new Exception("Jira 标题、工单号分行或账号提示不完整");
            prefs.IssueChats[list[3].Id]=new IssueLink{Scope=client.Scope,Key="APP-102",Summary="模拟已完成会话"};
            Rebuild();
            var jiraRows=UI<StackPanel>("JiraThreads").Children;
            if(GroupButtons("JiraThreads").Count()!=2 || Root.FindName("ChatCount")!=null ||
                !jiraRows.OfType<Expander>().Any(t=>((TextBlock)t.Header).Text.StartsWith("进行中")) || Root.FindName("JiraTasks")!=null || Root.FindName("TicketRows")!=null)throw new Exception("会话筛选或分组异常");
            capture(window,"JiraStatusGroups");
            Check.CaptureElement(UI<Border>("Sidebar"),"JiraSidebar",1.25);
            jiraRows.OfType<Expander>().First().IsExpanded=false;
            Rebuild();
            if(jiraRows.OfType<Expander>().First().IsExpanded)throw new Exception("刷新后未保持折叠");
            jiraRows.OfType<Expander>().First().IsExpanded=true;
            var issue=IssueId("APP-101");
            list[0].Turn="turn-1";
            if(ProgressLabel(issue)!="处理中")throw new Exception("AI 处理中标识缺失");
            var running=UI<WrapPanel>("MetricBar").Children.OfType<Button>().First();
            running.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
            if(UI<WrapPanel>("MetricItems").Children.Count!=1 || !running.Content.ToString().EndsWith("1") || UI<Grid>("Split").Visibility!=Visibility.Collapsed)
                throw new Exception("状态卡片和统计不一致或对话未隐藏");
            capture(window,"MetricDetail");
            Btn("ReturnMetric").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(UI<Border>("MetricDetails").Visibility!=Visibility.Collapsed || UI<Grid>("Split").Visibility!=Visibility.Visible)throw new Exception("统计明细未收起");
            CheckMetricWindow();
            list[0].Status="completed";list[0].Unread=false;
            Rebuild();UpdateActions();
            if(ProgressLabel(issue)!="待验证" || Btn("VerifyAi").Visibility!=Visibility.Visible)throw new Exception("AI 完成未进入待验证");
            if(!Label("VerifyHint").Text.Contains("本地验证"))throw new Exception("本地验证缺少下一步提示");
            var simulated=ReviewFor(issue,list[0].Id);
            var phaseCell=BindProgress(tickets.First(x=>x.Key=="APP-101"));
            if(phaseCell.Step.Action!=WorkflowStep.Kind.Deliver)throw new Exception("待验证缺少推送操作");
            try{SetVerified(issue,simulated,true);throw new Exception("未确认远端却通过验证");}catch(InvalidOperationException){}
            simulated.DeliveryHead=new string('a',40);simulated.DeliveryTarget="origin/main";
            SetVerified(issue,simulated,true);
            if(phaseCell.Step.Action!=WorkflowStep.Kind.Deploy)throw new Exception("待部署缺少部署操作");
            if(ProgressLabel(issue)!="待部署" || !Preferences.Load(prefsFile).IssueReviews[issue].Verified)throw new Exception("本地验证未保留 "+ProgressLabel(issue));
            CheckWorkflowPage(capture,window,phaseCell,list[0]);
            SimulateBuild("FAILURE");
            SimulateBuild("SUCCESS");
            if(ProgressLabel(issue)!="待验证" || !Label("VerifyHint").Text.Contains("开发环境") || (string)Btn("VerifyAi").Content!="线上验证通过")
                throw new Exception("构建成功必须仍显示待验证，并切换为线上验证操作与提示");
            if(phaseCell.Step.Action!=WorkflowStep.Kind.Confirm)throw new Exception("待线上验证缺少验证操作");
            ExecuteStep(phaseCell.Step).GetAwaiter().GetResult();
            if(ProgressLabel(issue)!="已完成" || !Preferences.Load(prefsFile).IssueReviews[issue].OnlineVerified)throw new Exception("线上验证完成未保留 "+ProgressLabel(issue));
            list[0].Turn="turn-2";list[0].Status="inProgress";
            Rebuild();UpdateActions();
            if(ProgressLabel(issue)!="处理中")throw new Exception("新一轮未重置验证");
            list[0].Status="completed";Rebuild();UpdateActions();
            if(ProgressLabel(issue)!="待验证")throw new Exception("新一轮未重新验证");
            capture(window,"AiVerify");
            TableView();capture(window,"AiProgress");
            var planned=tickets.First(t=>t.Key=="APP-101");
            var schedule=Check.Visuals<Button>(UI<ListView>("IssueTable")).Single(b=>b.Name=="RowSchedule" && b.Tag==planned);
            Check.CalendarAlignment(schedule,"列表加入计划",13);
            foreach(var field in new[]{"FilterText","PickFilterText","Search"})
                if(Box(field).ToolTip!=null || String.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(Box(field))))
                    throw new Exception("搜索框提示重复或缺少无障碍名称 "+field);
            var noticeCount=failures.Count;
            schedule.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var calendar=(Calendar)((Border)rowCalendar.Child).Child;
            calendar.Measure(new Size(300,320));calendar.Arrange(new Rect(calendar.DesiredSize));calendar.UpdateLayout();
            if(calendar.SelectedDate!=DateTime.Today || FindPlan(planned)!=null)throw new Exception("默认今天或打开日历不应写入");
            var days=Check.Visuals<System.Windows.Controls.Primitives.CalendarDayButton>(calendar).ToList();
            var past=days.FirstOrDefault(b=>b.DataContext is DateTime && (DateTime)b.DataContext<DateTime.Today);
            if(!calendar.BlackoutDates.Contains(DateTime.Today.AddDays(-1)) || calendar.BlackoutDates.Contains(DateTime.Today) ||
               calendar.BlackoutDates.Contains(DateTime.Today.AddDays(1)) || past==null || !past.IsBlackedOut || past.IsHitTestVisible)
                throw new Exception("行内日历未置灰过去日期或限制了今天以后的日期");
            past.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ScheduleRow(planned,DateTime.Today.AddDays(-1));
            if(!rowCalendar.IsOpen || FindPlan(planned)!=null)throw new Exception("过去的日期可以加入计划");
            var day=days.FirstOrDefault(b=>b.IsSelected);
            if(day==null)throw new Exception("找不到默认日期，日历格数 "+days.Count+"，弹窗 "+rowCalendar.IsOpen);
            var preview=new RenderTargetBitmap((int)calendar.ActualWidth,(int)calendar.ActualHeight,96,96,PixelFormats.Pbgra32);
            preview.Render(calendar);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(preview));
            using(var file=File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots","RowCalendar.png")))png.Save(file);
            day.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var accepted=FindPlan(planned);
            if(noticeCount!=failures.Count)throw new Exception("行内已显示日期，仍重复弹出提示");
            if(accepted==null || accepted.Date!=DateTime.Today || !schedule.IsEnabled || PlanState(accepted,PlanEntry(accepted))!="待验证")
                throw new Exception("Jira 已选工单未正确加入计划或缺少待验证状态");
            ScheduleRow(planned,DateTime.Today.AddDays(3));
            schedule.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            calendar=(Calendar)((Border)rowCalendar.Child).Child;
            if(calendar.SelectedDate!=accepted.Date || accepted.Date!=DateTime.Today.AddDays(3))throw new Exception("行内改期失败");
            rowCalendar.IsOpen=false;
            if(Planning || Root.FindName("PlanTableTools")!=null || Root.FindName("PlanIssue")!=null)throw new Exception("行内操作离开列表或仍有重复的计划入口");
            if(prefs.Plans.Count(p=>p.Issue==issue)!=1)throw new Exception("同一账号工单重复加入");
            var scheduledDate=accepted.Date;
            accepted.JiraStatus="已完成";accepted.JiraDone=true;
            ScheduleRow(planned,scheduledDate.AddDays(1));
            schedule.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(accepted.Date!=scheduledDate || rowCalendar!=null && rowCalendar.IsOpen ||
                UI<Grid>("PlanDetailLayer").Visibility!=Visibility.Visible || Label("PlanDetailTitle").Text!=accepted.Title)
                throw new Exception("已完成计划不能从工单表格再次改期");
            capture(window,"PlanJiraReadOnly");ClosePlanDetail();
            prefs.Plans.Remove(accepted);PersistPlan();
            Console.WriteLine("通过 单一日历按钮默认今天、点击当天、改期回显、关联待验证与去重");
            Btn("BackToIssue").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(RailOnly || current!=priorChat || selected!=priorIssue || !ChatVisible)
                throw new Exception("工单列表返回详情未恢复会话栏和原工单对话");
            list[0].Status="failed";Rebuild();
            if(progressRows[issue].Label!="执行失败")throw new Exception("执行失败被误记为完成");
            list[0].Status="completed";list[0].Request="待回复";Rebuild();
            if(progressRows[issue].Label!="待回复")throw new Exception("待处理请求被误记为完成");
            list[0].Request=null;Rebuild();
            if(progressRows[issue].Label!="待验证")throw new Exception("验证标记未同步到列表");
            Console.WriteLine("通过 AI 处理中、待验证、用户确认完成和下一轮重置");
            capture(window,"JiraTag");
            Check.CaptureElement(UI<ScrollViewer>("NavScroll"),"JiraGroups",1);
            Console.WriteLine("通过 Jira 会话直接按状态分组，无额外标题或工单行");
            foreach(var item in list)prefs.IssueChats.Remove(item.Id);
            latest=saved;Rebuild();
            Console.WriteLine("通过 Jira 只显示本站点本账号的关联会话，排除同名、同目录和其他账号");
        }
        internal void CheckMigration(string key,string id)
        {
            var item=ArchivedFor("sample",key).Single();
            if(item.Thread!=id || !Preferences.Load(prefsFile).Archived(id))throw new Exception("无法恢复旧工作区的归档索引");
            OpenArchived(item);
            if(!current.Archived || current.ThreadId!=id || !((RichTextBox)current.Root.FindName("Prompt")).IsReadOnly)
                throw new Exception("归档未恢复为只读对话");
            var rows=FlowItem.History(current.ThreadId);
            if(rows.Count==0)throw new Exception("找不到此对话的历史消息");
            Console.WriteLine("通过 旧工作区恢复、归档只读视图、原会话可见记录 "+rows.Count+" 条，轮次 "+rows.Select(row=>row.Turn).Distinct().Count());
        }
        internal async System.Threading.Tasks.Task CheckRelations(Panel panel)
        {
            var links=UI<StackPanel>("IssueLinkRows");
            if(links.Children.Count!=4 || Label("Trail").Inlines.OfType<System.Windows.Documents.Hyperlink>().Count()!=3 ||
                UI<Expander>("IssueLinks").Visibility!=Visibility.Visible)throw new Exception("工单链接或面包屑缺失");
            var t=current;
            var original=selected;
            var draft=t.Draft;
            var childText=t.CheckAttachedIssue(details[original.Key],false);
            var parent=Label("Trail").Inlines.OfType<System.Windows.Documents.Hyperlink>().ElementAt(1);
            parent.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
            for(int i=0;i<150 && (current==null || selected.Key!="APP-102");i++)await System.Threading.Tasks.Task.Delay(30);
            if(selected.Key!="APP-102" || current==null || current==t || !details["APP-102"].Description.Contains("空行"))
                throw new Exception("点击面包屑未加载父工单");
            panel.Window.UpdateLayout();
            current.CheckAttachedIssue(details["APP-102"],true);
            Check.Snapshot(panel.Window,"CrumbText");
            var children=details["APP-102"].Subtasks;
            var section=UI<Expander>("SubtaskSection");
            var rows=UI<StackPanel>("SubtaskRows");
            if(!section.IsVisible || rows.Children.Count!=2 || children.Count!=2 || children[0].Assignee!="示例开发" ||
                children[1].Assignee!="未分配" || children[0].Key!="APP-101")throw new Exception("子任务分组、去重或批量补查经办人失败");
            Check.CaptureElement(section,"Subtasks",1.5);
            var attachment=UI<Expander>("Attachments");
            var container=(StackPanel)section.Parent;
            if(container.Children.IndexOf(attachment)+1!=container.Children.IndexOf(section) ||
                container.Children.IndexOf(section)+1!=container.Children.IndexOf(UI<Expander>("IssueLinks")))
                throw new Exception("子任务应紧跟附件、位于问题链接之前");
            var detail=UI<ScrollViewer>("DetailScroll");
            detail.ScrollToBottom();panel.Window.UpdateLayout();
            Check.CaptureElement(detail,"SubtasksAfterAttachments",1.5);
            var first=(Grid)((Border)rows.Children[0]).Child;
            var sublink=((TextBlock)first.Children[1]).Inlines.OfType<System.Windows.Documents.Hyperlink>().Single();
            sublink.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
            for(int i=0;i<100 && (current==null || selected.Key!="APP-101");i++)await System.Threading.Tasks.Task.Delay(30);
            if(selected.Key!="APP-101" || section.Visibility!=Visibility.Collapsed)throw new Exception("子任务跳转或空分组隐藏错误");
            Btn("PreviousIssue").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && (current==null || selected.Key!="APP-102");i++)await System.Threading.Tasks.Task.Delay(30);
            if(selected.Key!="APP-102" || children.Count!=2 || rows.Children.Count!=2)throw new Exception("子任务返回失败");
            Console.WriteLine("通过 Jira 子任务分组、经办人补查、无效项去重、点击跳转和返回");
            Btn("PreviousIssue").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && current!=t;i++)await System.Threading.Tasks.Task.Delay(30);
            if(selected!=original || current!=t || draft!=current.Draft)throw new Exception("面包屑返回后丢失原工单草稿");
            if(childText!=current.CheckAttachedIssue(details[original.Key],false))throw new Exception("返回时覆盖了工单附件草稿");
            Console.WriteLine("通过 面包屑导航，纯文字父工单自动附上 TXT，返回后恢复原工单资料");
            UI<Expander>("IssueLinks").BringIntoView();
            panel.Window.UpdateLayout();
            Check.Snapshot(panel.Window,"Related");
            ((Button)((Border)links.Children[1]).Child).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && (current==null || !details.ContainsKey("APP-102"));i++)await System.Threading.Tasks.Task.Delay(30);
            current.CheckAttachedIssue(details["APP-102"],true);
            if(selected.Key!="APP-102" || Btn("PreviousIssue").Visibility!=Visibility.Visible || UI<Expander>("IssueLinks").Visibility!=Visibility.Collapsed)throw new Exception("关联导航未切换");
            Btn("PreviousIssue").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && current!=t;i++)await System.Threading.Tasks.Task.Delay(30);
            if(selected!=original || current!=t || draft!=current.Draft)throw new Exception("返回后丢失工单草稿");
            Console.WriteLine("通过 面包屑、正反向问题链接、原位跳转与返回工单");
        }
        internal async System.Threading.Tasks.Task CheckAttachmentButton()
        {
            var ticket=details[selected.Key];
            if(Root.FindName("Draft")!=null || Btn("Create").Content.ToString()!="手动创建工作区" ||
                Btn("PrepareRun").Height!=Btn("Folder").Height || !(Btn("CopyRun").Content is System.Windows.Shapes.Path))
                throw new Exception("工单工作区按钮异常");
            string folder=Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME"),"test-download");
            Directory.CreateDirectory(folder);
            var dialog=DownloadDialog.Create("report.txt","另存附件");
            if(dialog.FileName!="report.txt" || !dialog.OverwritePrompt || !dialog.AddExtension)throw new Exception("下载未保留原文件名和覆盖确认");
            bool cancelled=true;
            string target=Path.Combine(folder,"用户自选名称.txt");
            ShowFiles(ticket,name=>cancelled?null:target);
            var index=ticket.Files.ToList().FindIndex(x=>x.Id=="556");
            var card=(Border)UI<WrapPanel>("Files").Children[index];
            var row=(Button)((DockPanel)((StackPanel)card.Child).Children[1]).Children[0];
            version++;
            string before=Path.Combine(folder,"report.txt");
            File.WriteAllText(before,"保留旧文件");
            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!row.IsEnabled || File.Exists(target) || Directory.GetFiles(folder).Length!=1)throw new Exception("取消选择后仍然下载");
            cancelled=false;
            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<200 && !row.IsEnabled;i++)await System.Threading.Tasks.Task.Delay(20);
            if(!File.Exists(target) || File.ReadAllText(target)!="test attachment" ||
                File.ReadAllText(before)!="保留旧文件" || row.ToolTip.ToString()!="打开所在文件夹")throw new Exception("切换对话后附件下载按钮失效");
            var sample=new Ticket{Key=ticket.Key,RichDescription="<img src='/jira/secure/attachment/555/demo.png'/>"+
                "<table><tr><td><img src='/jira/plugins/servlet/jeditor_file_provider?imgId=42&amp;fileName=note.png' alt='note.png'/></td></tr></table>"};
            sample.Files.AddRange(ticket.Files);
            sample.Files.Add(client.ResolveImage(sample,"/jira/plugins/servlet/jeditor_file_provider?imgId=43&fileName=other.png","","other.png"));
            ShowFiles(sample);
            var cards=Check.Visuals<ImageTile>(UI<WrapPanel>("Files")).ToArray();
            var body=new RichTextBox();
            JiraRich.Display(body,sample,client);
            var inline=body.Document.Blocks.OfType<System.Windows.Documents.BlockUIContainer>().Select(b=>b.Child).OfType<ImageTile>().ToArray();
            await Task.WhenAll(cards.Concat(inline).Select(x=>x.Loading));
            var win=InlinePrompt.Owner.Window;
            foreach(var pair in new[]{cards,inline})
            {
                if(pair.Length!=2 || !pair[0].Group.SequenceEqual(pair))throw new Exception("工单图片分组错误");
                pair[0].Preview();
                ((Button)win.FindName("ImageNext")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var photo=(Image)win.FindName("ImagePreview");
                for(int i=0;i<100 && photo.Source==null;i++)await Task.Delay(25);
                if(photo.Source==null || ((TextBlock)win.FindName("GalleryPosition")).Text!="第 2 张，共 2 张" ||
                    (string)((Button)win.FindName("PictureInfo")).ToolTip!=(pair==cards?"other.png":"note.png"))
                    throw new Exception("工单图片翻页显示了其他组的图片");
                ((Button)win.FindName("ImageClose")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Console.WriteLine("通过 模拟 Jira 附件与正文图片各自翻页，表格内图片保持阅读顺序");
            ShowFiles(ticket);
            if(lastFailure!=null)HideToast();
            Console.WriteLine("通过 下载可取消，并能在切换对话后保存至自选路径及文件名");
        }
        internal async System.Threading.Tasks.Task CheckSavedFilter(Panel panel)
        {
            var previous=filter;
            var oldOffset=offset;
            TableView();
            while(lastFailure!=null)HideToast();
            var progress=UI<Border>("ProgressToast");
            using(Track("瞬时查询")){}
            if(progress.Visibility!=Visibility.Collapsed)throw new Exception("瞬时请求造成提示闪烁");
            using(Track("正在查询 Jira 工单"))
            {
                using(Track("正在下载附件"))
                {
                    await System.Threading.Tasks.Task.Delay(400);
                    if(UI<Border>("NoticeGroup").Visibility!=Visibility.Visible || groupExpanded)throw new Exception("并行进度未折叠");
                    if(progress.Visibility!=Visibility.Visible || !Label("ProgressLabel").Text.Contains("下载附件") ||
                       !Root.IsEnabled || !Root.IsHitTestVisible || UI<Border>("PickLoading").Visibility==Visibility.Visible)
                        throw new Exception("进度提示缺失或拦截界面");
                }
                if(!Label("ProgressLabel").Text.Contains("查询 Jira"))throw new Exception("并行请求提前隐藏进度");
                Check.Snapshot(panel.Window,"OperationProgress");
                Btn("DismissProgress").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(progress.Visibility!=Visibility.Collapsed)throw new Exception("关闭进度未立即生效");
            }
            if(activeOperations.Count!=0)throw new Exception("已结束的进度未清理");
            using(var push=new DeliveryProgress(this,"APP-101"))
            {
                push.Target="origin/customer-b";push.Revision="2a6029a5d";
                push.Advance(3,"正在推送本地提交，请等待远程仓库响应…");
                using(Track("正在刷新工单"))
                {
                    await System.Threading.Tasks.Task.Delay(360);
                    if(shownDelivery!=push || !Label("ProgressLabel").Text.Contains("4/5") ||
                       !Label("DeliveryClock").Text.StartsWith("已用 ") ||
                       UI<System.Windows.Controls.Primitives.UniformGrid>("DeliverySteps").Children.Count!=5)
                        throw new Exception("后台请求遮挡交付进度或步骤不完整");
                    progress.UpdateLayout();Check.CaptureElement(progress,"DeliveryPush",1.5);
                    Btn("DismissProgress").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    push.Advance(4,"正在核对远程提交…");
                    if(shownDelivery!=null || deliveryClock.IsEnabled)throw new Exception("关闭后交付进度或计时器再次出现");
                }
            }
            Console.WriteLine("通过 交付分步进度、并发请求优先级和手动关闭");
            Console.WriteLine("通过 短请求不闪烁、并发进度、手动关闭和后台交互");
            bool openedTask=false;
            using(Track("正在创建独立工作区","APP-108 · 导入页面增加文件夹选择器",()=>openedTask=true))
            {
                for(int n=0;n<120 && !Label("ProgressTask").Text.Contains("APP-108");n++)await System.Threading.Tasks.Task.Delay(25);
                panel.Window.UpdateLayout();
                if(!Label("ProgressTask").Text.Contains("APP-108"))throw new Exception("缺少工作区任务标题");
                Btn("ProgressOpen").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!openedTask)throw new Exception("点击准备进度未定位任务");
                Check.CaptureElement(UI<Border>("ProgressToast"),"WorkspacePreparing",1.5);
            }
            CheckFollowUp(panel.Window);
            ReportError("读取附件失败",new IOException("连接超时，请稍后重试。"));
            ReportResult("附件已保存到下载目录");
            var retry=new TaskNotice{Title="读取项目失败",Kind="test",Retry=()=>{}};
            RecordFailure(retry,"请求超时");
            if(!Label("GroupLabel").Text.Contains("2") || groupExpanded)throw new Exception("多条通知没有折叠计数");
            Check.Snapshot(panel.Window,"NoticesFolded");
            Btn("ToggleNotices").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!groupExpanded || toastTimer.IsEnabled || UI<StackPanel>("NoticeRows").Children.Count!=2)throw new Exception("未展开通知或仍在计时");
            Check.Snapshot(panel.Window,"NoticesExpanded");
            var retryRow=Check.Visuals<Button>(UI<StackPanel>("NoticeRows")).Single(b=>b.Tag!=null && b.Tag.ToString().Contains("读取项目失败"));
            retryRow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(lastFailure!=retry || groupExpanded || Btn("ToastRetry").Visibility!=Visibility.Visible)throw new Exception("选择通知丢失重试");
            Btn("ToggleNotices").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)((DockPanel)UI<StackPanel>("NoticeRows").Children[0]).Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(failures.Count!=2 || lastFailure!=retry)throw new Exception("逐条关闭出错");
            while(lastFailure!=null)HideToast();
            if(UI<Border>("NoticeGroup").Visibility==Visibility.Visible)throw new Exception("关闭后仍占位置");
            Console.WriteLine("通过 右下角通知分组、展开收起、选择重试、逐条关闭");
            var account=Btn("AccountMenu");
            panel.Window.UpdateLayout();
            for(int n=0;n<2;n++)
            {
                account.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(account.ContextMenu==null || !account.ContextMenu.IsOpen)throw new Exception("账号菜单未展开");
                account.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                for(int i=0;i<40 && account.ContextMenu!=null;i++)await System.Threading.Tasks.Task.Delay(20);
                if(account.ContextMenu!=null || !account.IsHitTestVisible)throw new Exception("重复单击账号菜单未收起");
            }
            Console.WriteLine("通过 Jira 账号菜单反复展开和收起");
            var work=UI<DockPanel>("Work");
            bool flashed=false;
            DependencyPropertyChangedEventHandler watch=(s,e)=>{if((bool)e.NewValue)flashed=true;};
            work.IsVisibleChanged+=watch;
            if(Filters.Items.Count!=2 || Filters.Items.OfType<IssueFilter>().Any(f=>!f.Owned || !f.Favourite) ||
                Filters.FontSize!=13 || Filters.FontWeight!=FontWeights.Normal)throw new Exception("筛选器混入非本人保存选项或字体过粗");
            Console.WriteLine("通过 主列表仅展示本人保存的 Jira 筛选器并使用常规字重");
            var own=Filters.Items.OfType<IssueFilter>().Single(f=>f.RemoteId=="10002");
            Filters.SelectedItem=own;
            for(int i=0;i<200 && Busy;i++)await System.Threading.Tasks.Task.Delay(20);
            work.IsVisibleChanged-=watch;
            if(flashed || filter!=own || !own.Owned || BuildBasic("").Jql!=own.Jql || !controls["FilterStatus"].Values.SequenceEqual(new[]{"23","17","127"}) ||
                controls["FilterUser"].Values.Single()!="demo" || controls["Resolution"].Values.Single()!=FilterOption.Empty)
                throw new Exception("收藏切换时闪回详情或未按原条件回填");
            panel.Window.UpdateLayout();
            Check.Snapshot(panel.Window,"SavedFilter");
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots","SavedFilter.png");
            var sample=ChatImages.Decode(path,int.MaxValue);
            var original=File.ReadAllBytes(path);
            Action<string> store=file=>File.WriteAllBytes(file,original);
            string copy=ChatImages.PreviewCopy("示例.png",store,Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME"),"preview"));
            if(!File.ReadAllBytes(copy).SequenceEqual(original) || Path.GetExtension(copy)!=".png")throw new Exception("临时预览与原件不一致");
            ChatImages.Open(sample,null,"示例.png",null,store);
            Check.Snapshot(panel.Window,"ImageFit");
            var layer=(Grid)panel.Window.FindName("ImageLayer");
            var picture=(Image)panel.Window.FindName("ImagePreview");
            if(((RectangleGeometry)picture.Clip).RadiusX<=0 || !((Button)panel.Window.FindName("DefaultOpen")).IsEnabled)throw new Exception("未应用圆角或缺少打开入口");
            var click=new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseDownEvent};
            layer.RaiseEvent(click);
            if(!click.Handled || !layer.IsVisible || ((Grid)panel.Window.FindName("Shell")).IsEnabled)
                throw new Exception("遮罩在松开之前已经放行底层事件");
            var release=new System.Windows.Input.MouseButtonEventArgs(Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                {RoutedEvent=Mouse.PreviewMouseUpEvent};
            layer.RaiseEvent(release);
            if(!release.Handled || layer.IsMouseCaptured)throw new Exception("遮罩没有消费松开事件或残留鼠标捕获");
            if(layer.IsVisible || picture.Source!=null || !((Grid)panel.Window.FindName("Shell")).IsEnabled)throw new Exception("点击空白后未关闭预览");
            Console.WriteLine("通过 默认打开临时原图的文件内容、圆角和点击空白退出");
            controls["FilterStatus"].Restore(new FilterOption("127","待办"));
            await LoadPage(BuildBasic(""),0);
            if(!own.Jql.Contains("Reopened") || filter.Jql.Contains("Reopened") || filter.Jql.Contains("23") ||
                !filter.Jql.EndsWith("priority DESC, updated DESC") || Btn("SaveChanges").Visibility!=Visibility.Visible)
                throw new Exception("修改收藏未替换旧条件或搜索时直接写入");
            await SaveChanges();
            var fresh=await System.Threading.Tasks.Task.Run(()=>client.Favourites().Single(f=>f.RemoteId=="10002"));
            if(fresh.Jql!=own.Jql || !fresh.Jql.Contains("(127)") || Btn("SaveChanges").Visibility!=Visibility.Collapsed)
                throw new Exception("模拟 Jira 保存失败");
            Box("FilterText").Text="临时";
            if(Btn("SaveChanges").Visibility!=Visibility.Visible)throw new Exception("编辑后未显示保存");
            Check.Snapshot(panel.Window,"ModifiedFilter");
            var filterMore=Btn("FilterMore");
            filterMore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var more=filterMore.ContextMenu;
            if(more==null || !more.IsOpen || !more.Items.OfType<MenuItem>().Select(m=>m.Header.ToString()).SequenceEqual(new[]{"保存为","放弃修改"}))
                throw new Exception("筛选器更多菜单不正确");
            more.IsOpen=false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if(filterMore.ContextMenu!=null || !filterMore.IsHitTestVisible ||
                filterMore.Template.Triggers.OfType<Trigger>().Any(t=>t.Property==UIElement.IsKeyboardFocusedProperty))
                throw new Exception("关闭筛选器菜单后仍拦截点击或随焦点恢复绘制外框");
            if(!filterMore.Focusable || !filterMore.IsTabStop || filterMore.FocusVisualStyle==null)
                throw new Exception("筛选器更多按钮缺少 Tab 焦点提示");
            filterMore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((MenuItem)filterMore.ContextMenu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            for(int i=0;i<200 && Busy;i++)await System.Threading.Tasks.Task.Delay(20);
            if(Box("FilterText").Text!="" || filter!=own || Label("FilterHint")==null)throw new Exception("放弃修改没有恢复原筛选器");
            NameFilter();Box("FilterName").Text="取消";
            Btn("CancelFilter").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(namingFilter || filter!=own || UI<Border>("SaveBar").Visibility!=Visibility.Collapsed)throw new Exception("取消不应改变收藏");
            NameFilter();
            if(Btn("SaveFilter").IsEnabled || Box("FilterName").Text!="")throw new Exception("筛选器名称未重置");
            Box("FilterName").Text="副本";
            Check.Snapshot(panel.Window,"SaveFilterModal");
            await SaveAs();
            if(namingFilter || filter.RemoteId!="10003" || filter.Jql!=own.Jql)
                throw new Exception("模拟 Jira 另存为失败 "+Label("FilterHint").Text);
            Console.WriteLine("通过 筛选器放弃修改、取消、名称校验与保存为独立收藏");
            await LoadPage(previous,oldOffset,0,false,true);
            Settings(false);
            Console.WriteLine("通过 收藏条件真实回填、替换、排序、显式保存与切换不闪回详情");
        }
        internal async System.Threading.Tasks.Task CheckPlanPicker(Panel panel)
        {
            var original=selected;
            var query=filter;
            int start=offset;
            double width=panel.Window.Width,height=panel.Window.Height;
            // 为竖栏和固定列预留空间，保证宽屏用例中概要确实有余量可填。
            panel.Resize(new Rect(0,0,1880,830));
            TableView();
            await System.Threading.Tasks.Task.Delay(80);
            var table=UI<ListView>("IssueTable");
            Check.Snapshot(panel.Window,"RowPlans");
            var mainRows=table.ItemsSource;
            CheckFluidTable(table);
            var before=prefs.Plans.ToList();
            OpenPlans();
            Box("PlanTitle").Text="未完成的本机任务";
            await OpenPlanPicker();
            if(pickSize!=10)await LoadPickPage(pickQuery,0,10);
            await System.Threading.Tasks.Task.Delay(100);
            if(pickRows.Count!=10 || !Picking || !Planning)throw new Exception("计划选择弹窗未加载 "+Label("NoticeSummary").Text);
            Check.Snapshot(panel.Window,"PlanPickerStart");
            Check.CalendarAlignment(PickDate,"从 Jira 选择",14);
            CheckFluidTable(PickTable);
            CheckRowMove(PickTable);
            var strip=UI<WrapPanel>("PickSaved");
            if(PickFilter.Items.OfType<IssueFilter>().Any(f=>!f.Owned || !f.Favourite) ||
                strip.Children.OfType<Button>().Any(b=>b.Tag is IssueFilter && !((IssueFilter)b.Tag).Owned))throw new Exception("计划选择器出现他人或内置筛选项");
            var savedButton=strip.Children.OfType<Button>().First(b=>b.Tag is IssueFilter && ((IssueFilter)b.Tag).Name=="★  待办");
            savedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && pickLoading;i++)await System.Threading.Tasks.Task.Delay(25);
            if(pickQuery.Jql!="filter = 10001" || PickFilter.SelectedItem!=savedButton.Tag)throw new Exception("点击收藏未同步到下拉框");
            panel.Window.UpdateLayout();
            Console.WriteLine("通过 计划选择器独立加载并应用 Jira 收藏");
            var check=Check.Visuals<CheckBox>(PickTable).First(b=>b!=pickAll && b.IsEnabled);
            check.SetCurrentValue(CheckBox.IsCheckedProperty,true);
            if(picked.Count!=1)throw new Exception("工单勾选未绑定");
            string first=picked.Keys.Single();
            var unchanged=pickPage;
            Box("PickFilterText").Text="待修改的查询";
            await LoadPickPage(new IssueFilter{Name="错误状态",Jql="status in (\"待办\")"},0,10);
            if(!PickErrorVisible || !Label("NoticeSummary").Text.Contains("status"))throw new Exception("未显示真实查询错误");
            Check.Snapshot(panel.Window,"PickError");
            Btn("DismissToast").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(PickErrorVisible || failures.Any(n=>n.Kind=="pick") || !Picking || pickPage!=unchanged || picked.Count!=1 ||
                Box("PickFilterText").Text!="待修改的查询" || !Btn("PickAdd").IsEnabled)throw new Exception("取消错误改变选择或草稿");
            Console.WriteLine("通过 取消错误只收起提示，保留当前页、草稿、勾选和添加操作");
            Box("PickFilterText").Clear();
            await LoadPickPage(new IssueFilter{Name="错误查询",Jql="invalidPickQuery"},0,10);
            if(pickPage!=unchanged || picked.Count!=1 || !PickErrorVisible)
                throw new Exception("查询失败丢失原有选择或分页");
            Btn("ToastRetry").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && pickLoading;i++)await System.Threading.Tasks.Task.Delay(25);
            if(pickPage==unchanged || pickRows.Count!=10 || !pickRows[0].Selected || PickErrorVisible)
                throw new Exception("弹窗内重试失败");
            Console.WriteLine("通过 弹窗查询失败保留工单与勾选，原地重试");
            if(mainRows!=table.ItemsSource)throw new Exception("弹窗查询覆盖原列表");
            await LoadPickPage(pickQuery,10,10);
            pickRows[1].Selected=true;
            await LoadPickPage(pickQuery,0,10);
            var date=DateTime.Today.AddDays(8);
            PickDate.SelectedDate=date;
            Check.Snapshot(panel.Window,"PlanPicker");
            if(picked.Count!=2 || !pickRows.Single(c=>c.Ticket.Key==first).Selected)throw new Exception("跨页勾选丢失");
            Btn("PickAdd").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!Planning || Picking || !UI<DockPanel>("MainArea").IsEnabled || Box("PlanTitle").Text!="未完成的本机任务" ||
                prefs.Plans.Except(before).Count(p=>p.Date==date && p.Scope==client.Scope)!=2 || week!=Monday(date))
                throw new Exception("批量计划日期、账号、草稿或周视图有误");
            await OpenPlanPicker();
            if(pickSize!=10)await LoadPickPage(pickQuery,0,10);
            var done=pickRows.Single(c=>c.Ticket.Key==first);
            if(done.Available || !done.Selected)throw new Exception("已计划工单仍可重复添加");
            SelectPage(true);
            if(picked.Count!=9)throw new Exception("全选未跳过现有计划");
            panel.Resize(new Rect(0,0,900,600));
            Check.Snapshot(panel.Window,"PickSmall");
            CheckColumnScroll(PickTable);
            if(PickTable.ActualHeight<115)throw new Exception("窄窗口无法勾选工单");
            var pending=LoadPickPage(pickQuery,20,10);
            Btn("PickCancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await pending;
            if(selected!=original || filter!=query || offset!=start || picked.Count!=0 || pickRows.Count!=0 || prefs.Plans.Count!=before.Count+2)
                throw new Exception("取消选择改变了工单列表或计划");
            Box("PlanTitle").Clear();
            prefs.Plans.RemoveAll(p=>!before.Contains(p));
            PersistPlan();
            panel.Resize(new Rect(0,0,width,height));
            Settings(false);
            Console.WriteLine("通过 计划弹窗跨页勾选、批量选日期、保留草稿、去重、窄窗口和取消在途查询");
        }
        internal static void CheckRowMove(ListView table)
        {
            table.UpdateLayout();
            var data=(System.Collections.ObjectModel.ObservableCollection<object>)table.ItemsSource;
            var scroll=Check.Visuals<ScrollViewer>(table).First();
            var offset=new Vector(scroll.HorizontalOffset,scroll.VerticalOffset);
            var drag=new IssueRowDrag(table);
            var head=Check.Visuals<GridViewColumnHeader>(table).First();
            if(drag.Begin(head,new Point()))throw new Exception("表头触发行拖动");
            var original=data.ToArray();
            Func<int,ListViewItem> row=i=>(ListViewItem)table.ItemContainerGenerator.ContainerFromIndex(i);
            Func<int,double,Point> at=(i,y)=>row(i).TranslatePoint(new Point(64,row(i).ActualHeight*y),table);
            int moves=0,clicks=0;
            Action<int,int> move=(from,to)=>moves++;
            Action<int> click=i=>clicks++;
            var start=at(0,0.5);var bottom=at(2,0.8);
            var hit=table.IsVisible?table.InputHitTest(start) as DependencyObject:row(0);
            if(!drag.Begin(hit,start))throw new Exception(table.Name+" 无法开始拖动 "+start+" 命中 "+hit+" 可交互 "+table.IsHitTestVisible+" "+table.IsEnabled+" 可见 "+table.IsVisible+" "+Window.GetWindow(table).WindowState);
            if(table.IsVisible && (!drag.Capture() || drag.CapturedRow!=row(0)))throw new Exception("起始行未捕获鼠标");
            drag.Update(bottom);
            table.UpdateLayout();
            if(!drag.Dragging || row(0).RenderTransform.Value.OffsetY<1 || row(1).RenderTransform.Value.OffsetY>=0 ||
               !original.SequenceEqual(data))throw new Exception("提起行未跟随鼠标、相邻行未让位或提前提交");
            if(table.Name=="IssueTable")Check.Snapshot(Window.GetWindow(table),"RowDrag");
            drag.Finish(bottom,move,click);
            table.UpdateLayout();
            if(drag.CapturedRow!=null || moves!=1 || clicks!=0 || data[2]!=original[0] || data[0]!=original[1] ||
               scroll.VerticalOffset!=offset.Y || scroll.HorizontalOffset!=offset.X)
                throw new Exception(table.Name+" 行拖动异常 "+moves+" / "+clicks+" / "+scroll.VerticalOffset+" / "+offset.Y);
            bottom=at(2,.55);start=at(0,.15);
            var summary=Check.Visuals<Button>(row(2)).First(x=>x.Name=="IssueSummary");
            drag.Begin(summary,summary.TranslatePoint(new Point(4,4),table));
            drag.Update(start);drag.Finish(start,move,click);
            table.UpdateLayout();
            if(moves!=2 || clicks!=0 || !original.SequenceEqual(data))throw new Exception("从概要拖动后顺序错误或触发点击");
            drag.Begin(row(0),start);drag.Update(bottom);drag.Cancel();drag.Finish(bottom,move,click);
            if(moves!=2 || clicks!=0 || !original.SequenceEqual(data))throw new Exception("取消拖动改变列表");
            drag.Begin(row(0),start);drag.Update(bottom);drag.Finish(new Point(60,6),move,click);
            if(moves!=2 || !original.SequenceEqual(data) || !row(0).RenderTransform.Value.IsIdentity ||
                row(0).Effect!=null || !row(1).RenderTransform.Value.IsIdentity)throw new Exception("拖至表头未取消并还原预览");
            Console.WriteLine("通过 "+table.Name+" 实时跟随、相邻行让位及边界取消");
            // 未挂载到窗口的控件无法进行鼠标命中测试。真实窗口还要验证按下和松开在同一行。
            if(table.IsVisible)
            {
                drag.Begin(row(0),start);drag.Finish(start,move,click);
                if(clicks!=1 || moves!=2)throw new Exception("普通单击未保留行操作");
                Console.WriteLine("通过 "+table.Name+" 真实窗口捕获后单击仍触发行操作");
            }
            var action=Check.Visuals<ButtonBase>(row(0)).FirstOrDefault(b=>b.Name=="RowSchedule" || b is CheckBox);
            if(action!=null && drag.Begin(action,start))throw new Exception("按钮误触发行拖动");
            var cached=new RowOrder();
            var page=new IssuePage{Rows=new List<Ticket>{new Ticket{Key="T-1"},new Ticket{Key="T-2"}}};
            cached.Apply("demo","q",10,page);MoveRow(page.Rows,0,1);cached.Save(0,page.Rows);
            page.Rows.Reverse();cached.Apply("demo","q",10,page);
            if(page.Rows[0].Key!="T-2")throw new Exception("同一账号同一查询失去行序");
            page.Rows.Reverse();cached.Apply("other","q",10,page);
            if(page.Rows[0].Key!="T-1")throw new Exception("其他账号沿用原行序");
            if(!Check.Visuals<TextBlock>(table).Any(b=>PersonCard.Get(b)!=null))throw new Exception("列表未绑定可交互人员卡片");
            Console.WriteLine("通过 "+table.Name+" 上下拖动工单行、取消、表头隔离、滚动位置不变与人员悬停绑定");
        }
        internal static void CheckColumnScroll(ListView table)
        {
            var viewer=Check.Visuals<ScrollViewer>(table).First();
            var header=Check.Visuals<GridViewColumnHeader>(table).First(c=>c.Column!=null && ColumnName(c.Column)=="概要");
            var item=(ListViewItem)table.ItemContainerGenerator.ContainerFromIndex(0);
            var cell=Check.Visuals<Button>(item).First(c=>c.Name=="IssueSummary");
            Func<FrameworkElement,double> left=element=>element.TranslatePoint(new Point(),table).X;
            double start=viewer.HorizontalOffset,original=left(header)-left(cell);
            var capture=table.Name=="IssueTable"?(FrameworkElement)table.Parent:table;
            if(viewer.ScrollableWidth<5)throw new Exception(table.Name+" 缺少横向溢出");
            var vertical=(ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar",viewer);
            if(vertical.IsVisible && vertical.TranslatePoint(new Point(),table).Y<header.TranslatePoint(new Point(),table).Y+header.ActualHeight-.5)
                throw new Exception(table.Name+" 竖向滚动条越过表头底部");
            var end=viewer.ScrollableWidth;
            var stops=Enumerable.Range(0,12).Select(i=>end-24*i).Where(x=>x>=0).ToArray();
            var positions=new[]{end*.5}.Concat(stops.Reverse()).Concat(new[]{end-1,end}).Concat(stops).Concat(new[]{0,start});
            foreach(double x in positions)
            {
                viewer.ScrollToHorizontalOffset(x);table.UpdateLayout();
                if(Math.Abs(viewer.HorizontalOffset-x)>1 || Math.Abs(left(header)-left(cell)-original)>1)
                    throw new Exception(table.Name+" 表头或正文未到达目标位置 "+x+"，实际 "+viewer.HorizontalOffset+"，偏差 "+(left(header)-left(cell)-original));
                if(table.Name=="IssueTable")CheckPinnedColumns(table,viewer,item);
            }
            viewer.ScrollToRightEnd();table.UpdateLayout();
            Check.CaptureElement(capture,table.Name+"Right",1.25);
            viewer.ScrollToHorizontalOffset(start);table.UpdateLayout();
            Console.WriteLine("通过 "+table.Name+" 表头与内容横向同步，覆盖中间、末三列连续往返、距最右 1 像素与回滚");
        }
        static void CheckPinnedColumns(ListView table,ScrollViewer viewer,ListViewItem item)
        {
            Func<FrameworkElement,double> left=element=>element.TranslatePoint(new Point(),table).X;
            var head=Check.Visuals<Grid>(table.Parent).Single(g=>g.Name=="FixedHead");
            var divider=head.Children.OfType<Border>().Single(b=>b.Name=="FixedDivider");
            var cells=(Grid)item.Template.FindName("PinnedCells",item);
            var titles=head.Children.OfType<TextBlock>();
            double width=viewer.ViewportWidth-head.ActualWidth,edge=left(viewer)+width;
            if(Math.Abs(left(divider)-edge)>1 || Math.Abs(left(cells)-edge)>1 ||
                Math.Abs(left(titles.Single(t=>t.Text=="计划安排"))-left((Button)item.Template.FindName("RowSchedule",item)))>1 ||
                Math.Abs(left(titles.Single(t=>t.Text=="操作"))-left((Button)item.Template.FindName("RowWorkflow",item)))>1)
                throw new Exception("固定列表头、分隔线与行内按钮未对齐 "+edge+" / "+left(divider)+" / "+left(cells));
            if(viewer.HorizontalOffset==viewer.ScrollableWidth)
            {
                var last=((GridView)table.View).Columns.Last();
                var header=Check.Visuals<GridViewColumnHeader>(table).First(h=>h.Column==last);
                var line=Check.Visuals<Border>(header).Single(b=>b.Name=="ResizeLine");
                // 固定区会裁掉伸入其下方的拖动热区，左侧不应再露出第二条短线。
                if(left(line)+line.ActualWidth<edge-1)
                    throw new Exception(ColumnName(last)+" 右侧分隔线偏离固定区 "+left(line)+" / "+edge);
            }
            if(viewer.ScrollableWidth<=0)return;
            var bar=(ScrollBar)viewer.Template.FindName("PART_HorizontalScrollBar",viewer);
            var track=bar.Track;
            double minimum=Math.Min(42,track.ActualWidth*.35);
            double expected=Math.Max(minimum,width/(viewer.ExtentWidth-head.ActualWidth)*track.ActualWidth);
            if(Math.Abs(left(track)+track.ActualWidth-edge)>1 || Math.Abs(bar.ViewportSize-width)>1 ||
                Math.Abs(track.Thumb.ActualWidth-expected)>1)
                throw new Exception("横向轨道或滑块包含固定列宽度 "+track.ActualWidth+" / "+width+"，滑块 "+track.Thumb.ActualWidth+" / "+expected);
        }
        static void CheckFluidTable(ListView table)
        {
            var view=(GridView)table.View;
            var scroll=Check.Visuals<ScrollViewer>(table).First();
            double gap=scroll.ViewportWidth-view.Columns.Sum(c=>c.ActualWidth)-(table.Name=="IssueTable"?216:0);
            if(gap>7 || gap<0 || scroll.ScrollableWidth>0)throw new Exception(table.Name+" 概要未填满剩余宽度 "+gap+" 视口 "+scroll.ViewportWidth+" 溢出 "+scroll.ScrollableWidth);
            var status=view.Columns.First(c=>ColumnName(c)=="状态");
            var summary=view.Columns.First(c=>ColumnName(c)=="概要");
            if(view.Columns.Any(c=>ColumnName(c)=="计划安排" || ColumnName(c)=="工作流" || ColumnName(c)=="操作"))
                throw new Exception("固定表头混入可重排列");
            if(table.Name=="IssueTable")
            {
                var item=(ListViewItem)table.ItemContainerGenerator.ContainerFromIndex(0);
                CheckPinnedColumns(table,scroll,item);
                var buttons=Check.Visuals<Button>(item);
                var plan=buttons.First(x=>x.Name=="RowSchedule");
                var action=buttons.First(x=>x.Name=="RowWorkflow");
                Func<Button,double> xPos=b=>b.TranslatePoint(new Point(),table).X;
                double right=xPos(action);
                if(Math.Abs(right-scroll.ViewportWidth+108)>2 || Math.Abs(right-xPos(plan)-99)>2)
                    throw new Exception("固定列位置异常 "+xPos(plan)+"/"+right+"/"+scroll.ViewportWidth);
                var first=view.Columns[0];double old=first.Width;
                first.Width+=scroll.ViewportWidth;table.UpdateLayout();
                scroll.ScrollToRightEnd();table.UpdateLayout();
                CheckPinnedColumns(table,scroll,item);
                if(scroll.HorizontalOffset<80 || Math.Abs(right-xPos(action))>2 || Math.Abs(right-xPos(plan)-99)>2)
                    throw new Exception("横向滚动时按钮偏移 "+right+" / "+xPos(action)+" / "+scroll.HorizontalOffset);
                first.Width=old;scroll.ScrollToLeftEnd();table.UpdateLayout();
                Console.WriteLine("通过 横向滚动后计划安排和工作流仍锁定在右侧且顺序不变");
            }
            double original=summary.Width;
            status.Width+=20;
            if(Math.Abs(summary.Width-original+20)>1)throw new Exception("调整状态列后概要未随动");
            status.Width-=20;
            Console.WriteLine("通过 "+table.Name+" 宽窗口概要填充余量与拖列联动");
        }
        internal async System.Threading.Tasks.Task CheckFieldChoices(Panel panel)
        {
            string key=selected.Key;
            if(panel.Window.IsVisible)
            {
                var statusButton=UI<StackPanel>("StateValues").Children.OfType<DockPanel>()
                    .SelectMany(x=>x.Children.OfType<Button>()).Single(x=>Equals(x.Tag,"状态"));
                statusButton.UpdateLayout();
                var statusBadge=(Border)Check.Visuals<TextBlock>(statusButton).First().Parent;
                if(statusButton.ActualWidth<=0 || Math.Abs(statusButton.ActualWidth-statusBadge.ActualWidth-8)>1)
                    throw new Exception("状态按钮需跟随 Jira 标签宽度并左右各留 4 像素");
                statusButton.Background=new SolidColorBrush(Color.FromRgb(241,243,245));
                Check.CaptureElement(UI<StackPanel>("StateValues"),"IssueStatusCompact",1.5);
                statusButton.Background=Brushes.Transparent;
                await PickField("状态",statusButton);
                var statusMenu=fieldPicker;
                if(statusMenu==null || !statusMenu.IsOpen)throw new Exception("Jira 状态菜单未打开");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var statuses=statusMenu.Items.Cast<MenuItem>().ToList();
                if(!statuses.Select(x=>x.Header as string).SequenceEqual(new[]{"待办","处理中","待验收","已关闭","已解决"}))
                    throw new Exception("详情状态菜单应仅显示 Jira 目标状态名称");
                Check.CaptureElement(statusMenu,"JiraStatusOnly",1.5);
                statusMenu.IsOpen=false;
                statuses.Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                for(int attempt=0;attempt<150 && Busy;attempt++)await Task.Delay(20);
                if(editChoice==null || editChoice.Id!="22" || editChoice.Name!="完成" || !editChoice.Fields.Single().Required)
                    throw new Exception("选择状态未保留原流转动作或必填字段");
                CloseEditor();
                Console.WriteLine("通过 Jira 详情只显示目标状态，操作名不同仍保留流转编号和必填字段");
            }
            var meta=client.Editable(key);
            var chat=current;
            var oldDraft=chat.Draft;
            var list=tickets.ToArray();
            var body=Body.Document;
            var scroll=UI<ScrollViewer>("DetailScroll");
            var host=UI<ContentControl>("ChatHost");
            var editor=UI<StackPanel>("KeyValues");
            var tabs=(Button)chat.Root.FindName("AddTab");
            var issueTab=(Button)chat.Root.FindName("IssueTab");
            var expanded=UI<Expander>("Attachments");expanded.IsExpanded=false;
            chat.Draft="继续处理这项需求";tabs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var tool=((DockPanel)chat.Root.FindName("SourcePane"));
            panel.Window.UpdateLayout();scroll.ScrollToVerticalOffset(76);scroll.UpdateLayout();
            double offsetBefore=scroll.VerticalOffset;
            foreach(string label in new[]{"是否为产品功能","发布内容清单"})
            {
                var anchor=editor.Children.Cast<DockPanel>().SelectMany(x=>x.Children.OfType<Button>()).Single(x=>(string)x.Tag==label);
                var field=meta.Values.OfType<ExtraField>().Single(x=>x.Label==label);
                var menu=FieldChoices(client,details[key],field,anchor,version);
                var rows=menu.Items.Cast<MenuItem>().ToList();
                if(rows.Any(x=>!(x.Header is TextBlock) || x.StaysOpenOnClick!=field.Multiple) || rows.Count(x=>x.IsChecked)!=1)
                    throw new Exception("工单下拉内容或选中项异常");
                var example=new StackPanel{Background=Brushes.White};
                foreach(var row in rows)example.Children.Add(new MenuItem{Style=row.Style,Header=((TextBlock)row.Header).Text,
                    IsChecked=row.IsChecked,IsCheckable=row.IsCheckable});
                var sample=new Window{Content=new Border{Background=Brushes.White,Child=example,Padding=new Thickness(5),BorderThickness=new Thickness(1),BorderBrush=Brushes.Gainsboro,CornerRadius=new CornerRadius(9)},
                    Width=field.Multiple?220:148,Height=rows.Count*34+12};
                Check.Snapshot(sample,field.Multiple?"FieldMulti":"FieldSingle");sample.Content=null;sample.Close();
                if(field.Multiple)
                {
                    rows[1].IsChecked=true;rows[0].IsChecked=false;rows[0].IsChecked=true;
                    menu.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent));
                }
                else rows.Single(x=>((Choice)x.Tag).Name=="是").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if(!Root.IsEnabled || !Busy)throw new Exception("快捷编辑锁住整个工作台或没有提交");
                for(int i=0;Busy && i<200;i++)await System.Threading.Tasks.Task.Delay(25);
                scroll.UpdateLayout();
                if(Busy || details[key].Product!="是" || (field.Multiple && !details[key].Release.Contains("后端")))
                    throw new Exception("工单字段未更新 "+Label("NoticeSummary").Text);
                if(current!=chat || host.Content!=chat.Root || chat.Draft!="继续处理这项需求" || tool.Visibility!=Visibility.Visible ||
                   Body.Document!=body || Math.Abs(scroll.VerticalOffset-offsetBefore)>1 || expanded.IsExpanded || !tickets.Where(x=>x.Key!=key).SequenceEqual(list.Where(x=>x.Key!=key)))
                    throw new Exception("更新字段导致页面、工单、滚动位置或对话状态丢失");
            }
            issueTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            chat.Draft=oldDraft;
            Console.WriteLine("通过 单选直接写入、多选收起合并提交，保留右侧标签、草稿、详情滚动和筛选列表");
        }
        internal async System.Threading.Tasks.Task CheckFolder(string folder)
        {
            SetTreeRoot(folder);
            if(Preferences.Load(prefsFile).WorktreeRoot!=folder || Label("TreePath").Text!=folder)throw new Exception("Worktree 目录未自动保存");
            Btn("DefaultRoot").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(Preferences.Load(prefsFile).WorktreeRoot!=null || Btn("DefaultRoot").IsEnabled)throw new Exception("恢复默认目录失败");
            Console.WriteLine("通过 设置页修改工作区目录、自动生效与恢复默认");
            AddProject(folder,null);
            SelectProject(folder);NewChat();
            await current.EnsureWorkspace();
            if(basis.IsEnabled || current.Folder!=folder || Active)throw new Exception("普通文件夹不应要求 Git");
            Console.WriteLine("通过 无 Git 目录直接选择、切换、新对话");
        }
        internal void CheckIssueAlignment(Panel panel)
        {
            var old=new Rect(0,0,panel.Window.Width,panel.Window.Height);
            var t=details[selected.Key];
            string previous=t.Status;
            var info=UI<Grid>("IssueInfo");
            var person=UI<Expander>("PersonDetail");
            var dates=UI<Expander>("DateDetail");
            var facts=UI<Expander>("FactsSection");
            var work=UI<Expander>("WorkDetails");
            try
            {
                t.Status="开发环境-待验证";
                ShowFacts(t,false,false);
                foreach(int width in new[]{1680,1280,932})
                {
                    panel.Resize(new Rect(0,0,width,790));
                    Check.Snapshot(panel.Window,"Aligned"+width);
                    var badge=Check.Visuals<TextBlock>(UI<StackPanel>("StateValues")).Single(x=>x.Text==t.Status);
                    // 用窗口里的同一个标签测量原始所需尺寸，保持字体格式和显示器缩放一致。
                    var allocated=badge.RenderSize;
                    badge.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
                    if(allocated.Width+1<badge.DesiredSize.Width || allocated.Height+1<badge.DesiredSize.Height ||
                       badge.TranslatePoint(new Point(badge.ActualWidth,0),facts).X>facts.ActualWidth+1)
                        throw new Exception("状态标签裁切 "+width+" "+allocated+" "+badge.DesiredSize+" 区域 "+info.RenderSize);
                    if(!person.IsExpanded || !dates.IsExpanded)throw new Exception("缩放隐藏人员或日期");
                    if(info.ActualWidth<730 && (person.TranslatePoint(new Point(),work).Y<work.ActualHeight-1 ||
                       dates.TranslatePoint(new Point(0,dates.ActualHeight),facts).Y>1))throw new Exception("窄屏人员与日期顺序不正确");
                    var first=(DockPanel)UI<StackPanel>("KeyValues").Children[0];
                    if(Math.Abs(first.TranslatePoint(new Point(),facts).X-23)>1 ||
                       Math.Abs(first.Children[0].TranslatePoint(new Point(0,first.Children[0].RenderSize.Height/2),first).Y-first.ActualHeight/2)>1)
                        throw new Exception("字段未与标题及字段值对齐");
                    Console.WriteLine("通过 工单宽度 "+info.ActualWidth+" 人员日期可见，长状态完整，字段与标题对齐");
                }
            }
            finally{t.Status=previous;ShowFacts(t,false,false);panel.Resize(old);}
        }
        internal async System.Threading.Tasks.Task CheckBackgroundRemove(Panel panel,string repo)
        {
            var w=Worktrees.Plan(repo,"refs/heads/main","local","LOCAL-401");
            Worktrees.Create(w);book.All.Add(w);book.Save();
            OpenWorkspace(w,null);
            var trigger=Btn("Delete");
            panel.Window.UpdateLayout();
            var area=UI<StackPanel>("WorkspaceArea");
            if(Label("PathInfo").Text!=w.Folder || Label("WorkspaceBranch").Text!=w.Branch ||
                Label("WorkspaceBase").Text!=Pretty(w.BaseRef) || !UI<Expander>("WorkDetails").IsExpanded ||
                Btn("WorkspaceMore").Visibility!=Visibility.Visible || trigger.IsVisible ||
                UI<Expander>("WorkDetails").Style!=UI<Expander>("FactsSection").Style ||
                Math.Abs(UI<DockPanel>("BaseLine").TranslatePoint(new Point(),area).X-23)>1)
                throw new Exception("工作区分支、目录或移除入口不一致");
            Check.CaptureElement(area,"WorkspaceActions",1.5);
            Console.WriteLine("通过 独立工作区分支、目录与操作分行，移除隐藏在更多菜单");
            var entry=new Entry{Id=Guid.NewGuid().ToString(),Turn="run",Title="检查占用",Project="demo",Status="inProgress",DirectoryPath=w.Folder};
            var rows=new List<Entry>{entry};
            Sync(rows);
            var workspaceRows=GroupButtons("Issues").Where(b=>b.Tag==entry).ToArray();
            if(workspaceRows.Length!=1 || GroupButtons("Priority").Any() || ConversationProject(entry)!=w.Repository)throw new Exception("独立工作树的会话应归到原项目且只出现一次");
            workspaceRows[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(module!="Local" || workspace!=w)throw new Exception("工作区点击后未保留页签");
            Console.WriteLine("通过 工作区单条展示和点击后保留页签");
            if(!trigger.IsEnabled)throw new Exception("占用期间无法查看移除原因");
            Action<string> answer=choice=>panel.Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                try{if(choice=="Dismiss")Check.Snapshot(panel.Window,"RemoveConfirm");}
                finally{((Button)panel.Window.FindName(choice)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            }));
            answer("Confirm");trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(w.Checking || w.Removed)throw new Exception("正在执行时不应移除");
            entry.Request="等待回复";entry.Status="completed";Sync(rows);
            if(!trigger.IsEnabled || RemovalBlock(w)==null)throw new Exception("待回复时仍可移除");
            entry.Request=null;Sync(rows);
            if(!trigger.IsEnabled)throw new Exception("工作区空闲后没有恢复按钮");
            answer("Dismiss");trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(w.Checking || w.Removed || !Directory.Exists(w.Folder))throw new Exception("取消移除后工作区异常");
            var scratch=Path.Combine(w.Folder,"keep.tmp");
            File.WriteAllText(scratch,"keep");
            answer("Confirm");
            trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!w.Checking || Busy || !Root.IsEnabled || trigger.IsEnabled || InlinePrompt.Active ||
                !Equals(UI<ContentControl>("RemoveIcon").Tag,true) || UI<ContentControl>("RemoveIcon").Content==null ||
                Label("RemoveCaption").Text!="移除中…" || !Equals(Btn("WorkspaceMore").ToolTip,"正在移除工作区"))
                throw new Exception("移除过程中整窗被禁用或进度缺失");
            OpenPlans();
            for(int i=0;i<180 && w.Checking;i++)await System.Threading.Tasks.Task.Delay(50);
            var note=failures.Single(n=>n.Target==w.Tag);
            if(w.Checking || !Planning || !File.Exists(scratch) || w.Removed || !note.Reason.Contains("未提交"))
                throw new Exception("后台失败后页面、文件或通知不正确");
            Console.WriteLine("通过 手动移除期间按钮显示进度，保留工作台交互和未提交文件");
            // 测试窗口已隐藏，前序模拟错误不会计时消失，逐条验证关闭后能看到下一条。
            int queued=failures.Count;
            while(lastFailure!=null && lastFailure!=note && queued-->0)
            {
                var head=lastFailure;
                if(String.IsNullOrWhiteSpace(Label("NoticeSummary").Text))throw new Exception("队列中存在无原因的错误");
                Console.WriteLine("前序弹窗 "+head.Title+" "+head.Reason.Substring(0,Math.Min(70,head.Reason.Length)));
                Btn("DismissToast").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(lastFailure==head)throw new Exception("无法关闭上一条错误");
            }
            if(note!=lastFailure || !Label("NoticeSummary").Text.Contains("未提交") || Btn("ToastRetry").Visibility!=Visibility.Visible)
                throw new Exception("工作区错误未在右下角显示原因及重试按钮");
            Check.Snapshot(panel.Window,"RemovalToast");
            File.Delete(scratch);
            answer("Confirm");
            Btn("ToastRetry").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<300 && w.Checking;i++)await System.Threading.Tasks.Task.Delay(50);
            if(!w.Removed || Directory.Exists(w.Folder) || failures.Contains(note) || lastFailure==note || !Planning || !Worktrees.Branches(repo).Contains("refs/heads/"+w.Branch))
                throw new Exception("按原目标重试失败或切换了用户页面 "+note.Reason);
            if(!prefs.Archived(entry.Id) || !Preferences.Load(prefsFile).Archived(entry.Id) || latest.Any(x=>x.Id==entry.Id))
                throw new Exception("移除后会话未正确归档");
            var chat=new Entry{Id=Guid.NewGuid().ToString(),Title="核对导出样例",Status="completed",Request="可能需要回复",Project="表格",DirectoryPath=repo,Turn="1"};
            Sync(new List<Entry>{chat});
            OpenEntry(chat);
            var beforeVersion=version;var visibleChat=current;
            OpenEntry(chat,true);
            if(version!=beforeVersion || current!=visibleChat)throw new Exception("重复选择当前会话时重新加载");
            Console.WriteLine("通过 重复点击当前会话保留视图与请求");
            OpenPlans();
            if(!Planning || ChatVisible)throw new Exception("计划页误判为会话");
            OpenEntry(chat,true);
            if(Planning || !ChatVisible || current!=visibleChat)throw new Exception("计划页未能重新进入原会话");
            Show("Results",true);Show("Work",false);
            OpenEntry(chat,true);
            if(!ChatVisible || current!=visibleChat || UI<DockPanel>("Results").Visibility==Visibility.Visible)
                throw new Exception("工单列表未能重新进入原会话");
            Console.WriteLine("通过 从计划和工单列表重新打开原会话");
            if(!((Button)current.Root.FindName("ArchiveChat")).IsEnabled)throw new Exception("已结束的会话应可直接归档");
            ((Button)current.Root.FindName("ArchiveChat")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!current.Archived || latest.Any() || !prefs.Archived(chat.Id))throw new Exception("普通会话未归档");
            if(ProgressLabel(w.Match)=="待验证")throw new Exception("归档后仍提示待验证");
            OpenArchives();Box("ArchiveSearch").Text="导出样例";
            if(UI<StackPanel>("ArchiveRows").Children.OfType<Button>().Count()!=1)throw new Exception("归档搜索错误");
            Check.Snapshot(panel.Window,"Archive");CloseArchives();
            Console.WriteLine("通过 从右下角重试、工作区归档、普通会话手动归档、持久化与搜索");
        }
        internal async System.Threading.Tasks.Task CheckArchiveWorktrees(Panel panel,string repo)
        {
            // 同一工单两条独立对话，在临时 Git 远端验证不会误清理另一条。
            var scope="demo-archive";
            var works=new List<Workspace>();
            var entries=new List<Entry>();
            foreach(string title in new[]{"第一条","第二条"})
            {
                var w=Worktrees.Plan(repo,"refs/heads/main",scope,"APP-401");
                Worktrees.Create(w);
                w.ThreadId=Guid.NewGuid().ToString();w.TurnId="one";w.Summary=title;
                book.All.Add(w);works.Add(w);
                entries.Add(new Entry{Id=w.ThreadId,Turn="one",Title=title,Status="completed",Project="demo",DirectoryPath=w.Folder,
                    Issue=new IssueLink{Scope=scope,Key=w.Key,Summary=title}});
            }
            book.Save();Sync(entries);
            var first=works[0];var second=works[1];
            var menuRow=new Button();
            ArchiveMenu(menuRow,entries[0]);
            ((MenuItem)menuRow.ContextMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if(!prefs.Archived(first.ThreadId) || first.Checking || Busy || !Root.IsEnabled)throw new Exception("归档不应触发工作区清理");
            if(first.Removed || !Directory.Exists(first.Folder) || !Directory.Exists(second.Folder) || second.Removed ||
                prefs.Archived(second.ThreadId) || !Worktrees.Branches(repo).Contains("refs/heads/"+first.Branch))
                throw new Exception("归档没有隔离同工单的工作区 "+first.Retained);
            if(failures.Any(n=>n.Target==first.Tag))throw new Exception("成功归档产生多余提示");
            Console.WriteLine("通过 侧栏归档保留工作区、分支与同工单的其他会话");
            Worktrees.Git(second.Folder,"-c","user.name=Demo","-c","user.email=test@example.invalid","commit","--allow-empty","-m","archive");
            var view=new ChatView(entries[1],second);
            try
            {
                view.ArchiveRequest=ArchiveView;
                ((Button)view.Root.FindName("ArchiveChat")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(second.Checking || second.Removed || failures.Any(n=>n.Target==second.Tag))throw new Exception("不应因归档开始清理");
                string head=Worktrees.Git(second.Folder,"rev-parse","HEAD");
                foreach(bool proceed in new[]{false,true})
                {
                    bool warned=false;
                    var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};
                    timer.Tick+=(s,a)=>{
                        if(!InlinePrompt.Active)return;
                        bool risk=((TextBlock)panel.Window.FindName("QuestionTitle")).Text.Contains("尚未确认推送");
                        if(risk)warned=((TextBlock)panel.Window.FindName("Question")).Text.Contains(head.Substring(0,10));
                        ((Button)panel.Window.FindName(risk && !proceed?"Dismiss":"Confirm")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    };
                    timer.Start();
                    try{await RemoveLocal(second);}finally{timer.Stop();}
                    if(!warned || !view.Archived || second.Removed!=proceed || Directory.Exists(second.Folder)==proceed ||
                        Worktrees.Git(repo,"rev-parse","refs/heads/"+second.Branch)!=head)
                        throw new Exception("未推送时手动确认或保留本地分支失败");
                }
                Console.WriteLine("通过 手动移除未推送工作区需二次确认，取消保留目录，继续保留本地分支和提交");
            }
            finally{view.Dispose();}
        }
        internal async System.Threading.Tasks.Task CheckQueryNotice()
        {
            if(lastFailure==null || !lastFailure.Retired || lastFailure.Start!=10 || toastTimer.IsEnabled || Btn("ToastRetry").Visibility==Visibility.Visible)
                throw new Exception("重试后未保留原错误或仍有过期重试操作");
            Btn("DismissToast").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var another=TaskNotice.Page(client,filter,20,10);
            RecordFailure(another,"模拟 Jira 查询错误");
            RecordFailure(TaskNotice.Page(client,filter,20,10),"模拟 Jira 查询错误");
            if(failures.Count(n=>n.Same(another))!=1)throw new Exception("同一查询产生了重复提示");
            Btn("ToastRetry").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<300 && Busy;i++)await System.Threading.Tasks.Task.Delay(50);
            if(offset!=20 || !failures.Any(n=>n.Same(another) && n.Retired))throw new Exception("重试时未回到原分页或丢失历史错误");
            Btn("DismissToast").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(failures.Any(n=>n.Same(another)))throw new Exception("手动关闭错误失败");
            Console.WriteLine("通过 Jira 查询失败去重、弹窗重试保留筛选和分页");
        }
        internal void CheckPendingLink()
        {
            var entry=new Entry{Id=Guid.NewGuid().ToString("D"),Turn="turn1",Start=Store.Now-40,End=Store.Now,
                Title="Jira   APP-410  历史验证",Owned=true,Status="completed",DirectoryPath=Path.GetTempPath(),
                Issue=new IssueLink{Key="APP-410",Summary="历史验证"},Project="Chats"};
            sessions.Clear();
            client=null;
            OpenPlans();
            Sync(new List<Entry>{entry});
            var row=GroupButtons("Priority").Single();
            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // 让异步事件中的异常回到实际的 WPF 事件队列。
            Root.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            if(!Planning || !Label("NoticeSummary").Text.Contains("关联不完整") || prefs.IssueChats.ContainsKey(entry.Id))
                throw new Exception("错误的工单关联被接受或自动绑定");
            HideToast();
            Console.WriteLine("通过 账号标识为空时拒绝查询，不崩溃、不推断账号");

            var scope=new JiraClient("http://127.0.0.1:2","demo","demo").Scope;
            prefs.IssueChats[entry.Id]=new IssueLink{Scope=scope,Key=entry.Issue.Key,Summary=entry.Issue.Summary};
            Rebuild();
            var restored=Preferences.Load(prefsFile);
            if(restored.IssueChats[entry.Id].Scope!=scope || !restored.ThreadReviews[entry.Id].Matches(entry.Id,entry.Turn) ||
                !restored.IssueReviews[scope+"|"+entry.Issue.Key].Pending)throw new Exception("标准工单会话与验证记录未正确保存");
            GroupButtons("Priority").Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Root.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            if(Planning || current==null || current.ThreadId!=entry.Id || !entry.PendingVerification)
                throw new Exception("点击待验证未打开原对话，或误标为完成");
            Console.WriteLine("通过 账号离线时点击标准待验证工单进入原对话并保留验证状态");
        }
        internal void CheckGptPresentation(Window window)
        {
            ChatView.CheckAccountRefreshIsolation();
            // 先注入完整的离线快照，再测量窗口。测试只打开菜单和设置，不提交登录、切换或重置。
            var today=DateTime.Today;
            var first=new GptIdentity{Id="demo-pro",Name="演示账号",Initials="演",Plan="Pro",Email="de••••••@example.com",ChatGpt=true};
            var second=new GptIdentity{Id="demo-plus",Name="测试账号",Initials="测",Plan="Plus",Email="st••••@example.com",ChatGpt=true};
            var accounts=new[]{first,second};
            var weekly=new GptLimit{Label="每周限额",Remaining=78,ResetText="6 天 20 小时后重置"};
            var usage=new[]{18,29,34,21,12,3,0,31,32,30,17,21,6,4,26,31,47,26,19,28,22,16,25,46,57,39,12,7,6,24}
                .Select((value,i)=>new GptSample{Date=today.AddDays(i-29),Tokens=value*1000L}).ToArray();
            var used=new[]{4,16,28}.Select(days=>new GptCredit{Id="used-"+days,Title="套餐限额重置卡",Status="已使用",
                DateText="使用时间 "+today.AddDays(-days).ToString("M月d日")+"  12:30"}).ToArray();
            var guest=new GptSnapshot{Accounts=new GptIdentity[0],Limits=new GptLimit[0],Credits=new GptCredit[0],Usage=new GptSample[0]};
            var surface=(FrameworkElement)window.Content;
            var previous=surface.RenderSize;
            if(previous.Width<=0 || previous.Height<=0)previous=new Size(window.Width,window.Height);
            var previousTab=UI<WrapPanel>("SettingsTabs").Children.OfType<RadioButton>().FirstOrDefault(tab=>tab.IsChecked==true);
            bool wasSettings=settings;
            var previousResults=UI<DockPanel>("Results").Visibility;
            var previousWork=UI<FrameworkElement>("Work").Visibility;
            Action<Size> layout=size=>{surface.Measure(size);surface.Arrange(new Rect(size));surface.UpdateLayout();};
            Action<string> menuShot=name=>{
                // 不显示原生弹窗，保留菜单自身的模板、资源和阴影容器进行离屏排列。
                var menu=(FrameworkElement)UI<Popup>("GptMenu").Child;
                menu.Measure(new Size(326,720));menu.Arrange(new Rect(menu.DesiredSize));menu.UpdateLayout();
                var card=UI<Border>("GptMenuCard");
                if(Math.Abs(card.ActualWidth-302)>1 || card.ActualHeight<90 || UI<ScrollViewer>("GptMenuScroll").ScrollableHeight>1)
                    throw new Exception("账号菜单未完整呈现 "+card.RenderSize);
                Check.CaptureElement(card,name,1.5);
            };
            var desktop=new Size(1110,1170);
            try
            {
                gpt.SetPreview(new GptSnapshot{Current=first,Accounts=accounts,Limits=new[]{weekly},Available=0,
                    Credits=used,Usage=usage,SupportsSwitch=true});
                layout(desktop);
                if(Label("GptProfileInitials").Text!="演" || Label("GptMenuName").Text!=first.Name || Label("GptMenuPlan").Text!="Pro" ||
                    !Label("GptMenuBalance").Text.Contains("0 张") || UI<StackPanel>("GptMenuLimits").Children.Count!=1 ||
                    Btn("GptMenuLogin").Visibility!=Visibility.Collapsed || Btn("GptMenuLogout").Visibility!=Visibility.Visible)
                    throw new Exception("账号菜单未同步头像、套餐、额度或登录状态");
                menuShot("GptMenuCard");
                Btn("GptMenuQuota").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                layout(desktop);
                Func<string,FrameworkElement> find=name=>(FrameworkElement)gptPage.FindName(name);
                var bars=(UniformGrid)find("GptBars");
                var history=(RadioButton)find("GptHistory");
                var balance=(RadioButton)find("GptBalance");
                var cards=(StackPanel)find("GptCredits");
                var chart=(TextBlock)find("UsageNumber");
                if(!settings || gptPage.ActualWidth<700 || UI<DockPanel>("AccountContext").Visibility!=Visibility.Collapsed ||
                    cards.Children.Count!=3 || history.IsChecked!=true || find("GptReset").Visibility!=Visibility.Collapsed ||
                    bars.Children.Count!=30 || !chart.Text.Contains("24,000 Token") ||
                    !Check.Visuals<TextBlock>(find("GptLimits")).Any(t=>t.Text=="剩余 78%"))
                    throw new Exception("从账号菜单进入设置后套餐、用量或重置卡历史不正确");
                Check.CaptureElement(Root,"GptSettings",1);
                bars.Children[0].RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=UIElement.MouseEnterEvent});
                if(!chart.Text.Contains("18,000 Token"))throw new Exception("指向每日用量时没有显示当天的 Token 数");
                bars.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=UIElement.MouseLeaveEvent});
                if(!chart.Text.Contains("24,000 Token"))throw new Exception("移出图表后没有恢复最近用量");
                if(!gpt.SupportsSwitch)throw new Exception("模拟数据未启用账号选择");
                var change=(Button)find("GptSwitch");
                change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));layout(desktop);
                var chooser=(Border)find("GptChooser");
                var corner=chooser.TranslatePoint(new Point(chooser.ActualWidth,chooser.ActualHeight),gptPage);
                if(find("ChooserLayer").Visibility!=Visibility.Visible || ((StackPanel)find("GptAccounts")).Children.Count!=2 ||
                    Math.Abs(chooser.ActualWidth-432)>1 || corner.X>gptPage.ActualWidth+1 || corner.Y>gptPage.ActualHeight+1 ||
                    !Check.Visuals<TextBlock>(chooser).Any(t=>t.Text==second.Email))
                    throw new Exception("切换菜单的账号、脱敏邮箱或边界不正确");
                Check.CaptureElement(Root,"GptSwitch",1);
                Btn("GptMenuResets").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));layout(desktop);
                if(balance.IsChecked!=true || find("ChooserLayer").Visibility!=Visibility.Collapsed ||
                    !Check.Visuals<TextBlock>(cards).Any(t=>t.Text.Contains("暂无可用")))
                    throw new Exception("菜单没有定位到可用重置卡或未提示可用数量为零");
                gptPage.Activate();
                double width=gptPage.Width;
                try
                {
                    gptPage.Width=346;layout(desktop);
                    var login=(Button)find("GptLogin");
                    var header=find("GptHeaderIdentity");
                    if(Math.Abs(gptPage.ActualWidth-346)>1 || login.TranslatePoint(new Point(),gptPage).Y<
                        header.TranslatePoint(new Point(0,header.ActualHeight),gptPage).Y ||
                        change.TranslatePoint(new Point(change.ActualWidth,0),gptPage).X>gptPage.ActualWidth+1 ||
                        ((ScrollViewer)find("GptScroll")).ScrollableWidth>1)
                        throw new Exception("窄窗口下账号信息和操作按钮重叠或越界");
                    Check.CaptureElement(gptPage,"GptNarrow",1.5);
                }
                finally{gptPage.Width=width;layout(desktop);}
                var state=new GptSnapshot{Current=second,Accounts=accounts,SupportsSwitch=true,Usage=usage,Available=2,
                    Limits=new[]{new GptLimit{Label="5 小时限额",Remaining=16,ResetText="2 小时 15 分钟后重置"},weekly},
                    Credits=new[]{new GptCredit{Id="short",Available=true,Title="5 小时限额重置卡",Status="可用"},
                        new GptCredit{Id="week",Available=true,Title="每周限额重置卡",Status="可用"},used[0]}};
                gpt.SetPreview(state);gptPage.Activate(true);layout(desktop);
                if(Label("GptProfileInitials").Text!="测" || UI<StackPanel>("GptMenuLimits").Children.Count!=2 ||
                    ((StackPanel)find("GptLimits")).Children.Count!=2 || balance.IsChecked!=true ||
                    cards.Children.Count!=2 || Check.Visuals<Button>(cards).Count(b=>Equals(b.Content,"使用"))!=2)
                    throw new Exception("切换预览账号后未同步两种限额和可用重置卡");
                Check.CaptureElement(find("ResetSection"),"GptCredits",1.5);
                history.IsChecked=true;history.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));layout(desktop);
                if(cards.Children.Count!=1 || !Check.Visuals<TextBlock>(cards).Any(t=>t.Text==used[0].DateText))
                    throw new Exception("重置卡历史未按服务返回的状态和日期显示");
                state.Available=1;state.Credits=new GptCredit[0];
                gpt.SetPreview(state);gptPage.Activate(true);layout(desktop);
                if(find("GptReset").Visibility!=Visibility.Visible || !find("GptReset").IsEnabled)
                    throw new Exception("仅返回可用张数时没有重置入口");
                state.Available=null;state.Usage=new GptSample[0];state.Limits=new GptLimit[0];state.Message="暂时无法获取套餐数据。";
                gpt.SetPreview(state);gptPage.Activate(true);layout(desktop);
                if(find("GptStatus").Visibility!=Visibility.Visible || find("GptReset").Visibility==Visibility.Visible ||
                    find("UsageChart").Visibility==Visibility.Visible || !Check.Visuals<TextBlock>(cards).Any(t=>t.Text.Contains("暂不可用")))
                    throw new Exception("缺失的额度、重置卡或用量被误报为零");
                state.SupportsSwitch=false;state.Accounts=new[]{second};
                gpt.SetPreview(state);gptPage.Activate();layout(desktop);
                change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));layout(desktop);
                if(find("ChooserLayer").Visibility!=Visibility.Visible || find("GptOtherHint").Visibility!=Visibility.Visible ||
                    find("GptOther").Visibility!=Visibility.Visible || ((StackPanel)find("GptAccounts")).Children.Count!=1)
                    throw new Exception("不支持直接切换时必须明确提供重新登录入口");
                gpt.SetPreview(guest);gptPage.Activate();layout(new Size(1110,425));
                if(find("GptData").Visibility!=Visibility.Collapsed || find("GptLogin").Visibility!=Visibility.Visible ||
                    Btn("GptMenuLogin").Visibility!=Visibility.Visible || Btn("GptMenuLogout").Visibility!=Visibility.Collapsed ||
                    UI<StackPanel>("GptMenuUsage").Visibility!=Visibility.Collapsed || Label("GptProfileInitials").Text!="")
                    throw new Exception("退出预览后仍显示原账号资料或缺少登录入口");
                Check.CaptureElement(Root,"GptGuest",1);menuShot("GptMenuGuest");
                ((Button)find("GptLogin")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                layout(desktop);
                if(find("LoginLayer").Visibility!=Visibility.Visible || find("GptScroll").IsEnabled ||
                    find("GptPane").IsAncestorOf(find("LoginPanel")))throw new Exception("登录没有使用独立弹窗");
                Check.CaptureElement(gptPage,"AccountLoginDialog",1);
                ((RadioButton)find("KeyMethod")).IsChecked=true;
                var secret=(PasswordBox)find("KeyValue");
                secret.Password="sample-masked-value";
                layout(desktop);
                Check.CaptureElement(find("LoginPanel"),"GptKeyLogin",1.25);
                ((RadioButton)find("ImportMethod")).IsChecked=true;
                layout(desktop);
                if(secret.Password.Length!=0 || find("ImportArea").Visibility!=Visibility.Visible ||
                    ((StackPanel)find("ImportRows")).Children.Count!=2 || find("KeyArea").Visibility!=Visibility.Collapsed)
                    throw new Exception("导入面板、账号数量或密码清理错误");
                Check.CaptureElement(find("LoginPanel"),"CcSwitchImport",1.25);
                ((RadioButton)find("WebMethod")).IsChecked=true;
                if(secret.Password.Length>0 || find("KeyArea").Visibility!=Visibility.Collapsed)
                    throw new Exception("切换登录方式后仍然保留密钥");
                ((RadioButton)find("KeyMethod")).IsChecked=true;
                secret.Password="  ";
                ((Button)find("LoginAccept")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(find("KeyWarning").Visibility!=Visibility.Visible)throw new Exception("允许了空密钥");
                ((Button)find("LoginCancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                gpt.SetPreview(new GptSnapshot{Current=new GptIdentity{Id="apiKey",Name="OpenAI API Key",Plan="按量计费",Initials="AI"}});
                gptPage.Activate();layout(desktop);
                if(find("GptLogout").Visibility!=Visibility.Visible || Btn("GptMenuLogout").Visibility!=Visibility.Visible ||
                    find("UsageSection").Visibility!=Visibility.Collapsed || find("ResetSection").Visibility!=Visibility.Collapsed ||
                    UI<StackPanel>("GptMenuUsage").Visibility!=Visibility.Collapsed || secret.Password.Length!=0)
                    throw new Exception("API 账号退出位置或套餐信息异常");
                Check.CaptureElement(find("GptPane"),"GptKeyActive",1.25);
                first.UserId="f";first.SessionId="s1";first.WorkspaceId="example1";
                second.UserId="s";second.SessionId="s2";second.WorkspaceId="example2";
                gpt.SetPreview(new GptSnapshot{Current=first,Accounts=accounts,SupportsSwitch=true});
                gptPage.Activate();gptPage.Width=346;
                gptPage.OpenLogin();
                ((RadioButton)find("KeyMethod")).IsChecked=true;
                layout(desktop);
                var exit=find("GptLogout");
                var backup=(ToggleButton)find("AutoSwitch");
                if(backup.Visibility!=Visibility.Visible || backup.IsChecked==true || exit.TranslatePoint(new Point(),gptPage).X<change.TranslatePoint(new Point(change.ActualWidth,0),gptPage).X ||
                    ((ScrollViewer)find("GptScroll")).ScrollableWidth>1)throw new Exception("工作区备选账号未显示或操作区重叠");
                Check.CaptureElement(find("LoginPanel"),"GptKeyNarrow",1.5);
                var testApi=ApiProfile.Create("项目接口","https://api.example.org/v1","sample-only").Identity();
                gpt.SetPreview(new GptSnapshot{Current=first,Accounts=new[]{second,first,testApi},SupportsSwitch=true});
                change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));layout(desktop);
                if(chooser.ActualWidth>346 || !Check.Visuals<TextBlock>(chooser).Any(t=>t.Text=="API Key") ||
                    !Check.Visuals<TextBlock>(chooser).Any(t=>t.Text=="当前"))throw new Exception("窄窗口账号标识异常");
                Check.CaptureElement(chooser,"AccountSwitchNarrow",1.4);
                var list=(StackPanel)find("GptAccounts");
                var slots=list.Children.Cast<Border>().ToArray();
                var accountScroll=(ScrollViewer)find("ChooserScroll");
                var profiles=slots.Select(r=>(DockPanel)r.Child).ToArray();
                var profileButtons=profiles.Select(p=>p.Children.OfType<Button>().Single()).ToArray();
                if(profiles.Any(p=>p.Children.Count!=2) || profileButtons.Select(b=>b.TranslatePoint(new Point(),list).X).Distinct().Count()!=1 ||
                    slots[0].Cursor==System.Windows.Input.Cursors.SizeAll || slots.Skip(1).Any(r=>r.Cursor!=System.Windows.Input.Cursors.SizeAll) ||
                    profileButtons.Skip(1).Any(b=>b.Cursor!=System.Windows.Input.Cursors.SizeAll) ||
                    profiles.SelectMany(p=>((StackPanel)p.Children[0]).Children.OfType<Button>()).Any(b=>b.Cursor!=System.Windows.Input.Cursors.Hand))
                    throw new Exception("账号头像没有左对齐，或拖动光标与操作按钮冲突");
                var startPoint=slots[2].TranslatePoint(new Point(38,slots[2].ActualHeight/2),list);
                var position=slots[1].TranslatePoint(new Point(38,slots[1].ActualHeight/2),list);
                var drag=new AccountRowDrag(list,accountScroll,slots[2],1,startPoint);
                drag.Track(new Point(38,startPoint.Y-2));
                if(drag.Moving)throw new Exception("点击账号时误触发拖动");
                drag.Track(position);layout(desktop);
                if(!drag.Moving || slots[0].RenderTransform.Value.OffsetY!=0 || slots[1].RenderTransform.Value.OffsetY<=0)
                    throw new Exception("拖动未让位或移动了当前账号");
                Check.CaptureElement(chooser,"AccountDrag",1.4);
                if(drag.Finish()!=-1 || slots.Any(r=>r.RenderTransform.Value.OffsetY!=0))
                    throw new Exception("结束拖动后账号错位");
                var cancelDrag=new AccountRowDrag(list,accountScroll,slots[2],1,startPoint);
                cancelDrag.Track(position);cancelDrag.Track(new Point(-4,position.Y));
                if(cancelDrag.Finish()!=0 || slots[2].Cursor!=System.Windows.Input.Cursors.SizeAll || slots[2].ForceCursor)
                    throw new Exception("拖出账号列表后排序或光标状态异常");
                Console.WriteLine("通过 账号头像对齐、悬停光标、拖动跨行让位、置顶保护、越界松手还原和单击阈值");
                var editApi=Check.Visuals<Button>(chooser).Single(b=>Equals(b.ToolTip,"编辑 项目接口"));
                editApi.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));layout(desktop);
                if(find("LoginLayer").Visibility!=Visibility.Visible || !((TextBox)find("KeyAddress")).IsReadOnly ||
                    secret.Password!=testApi.Profile.Key || secret.PasswordChar!='●' || ((TextBox)find("KeyName")).Text!=testApi.Name || find("LoginMethods").Visibility!=Visibility.Collapsed)
                    throw new Exception("未固定服务或未以密码框填入已有密钥");
                Check.CaptureElement(find("LoginPanel"),"AccountKeyEdit",1.4);
                secret.Password="temporary-test";
                ((Button)find("LoginCancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(secret.Password!="" || !find("GptScroll").IsEnabled)throw new Exception("取消编辑后仍保留密钥或页面被锁");
                Console.WriteLine("通过 登录居中弹窗，编辑备用 API 账号以圆点预填密钥，取消后清空");
                gptPage.Width=780;layout(desktop);
                change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));layout(desktop);
                Check.CaptureElement(chooser,"AccountSwitchActual",1.4);
                gptPage.Width=width;
                Console.WriteLine("通过 登录切换清空密钥、统一退出入口、隐藏无关额度和窄屏备用账号");
                Console.WriteLine("通过 GPT 账号菜单、套餐、每日用量、切换菜单、重置卡、窄窗口、缺失数据和未登录状态");
                string manifest=new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new{
                    tag_name="v3.26.0",draft=false,prerelease=false,published_at="2026-12-29T04:00:00Z",
                    body="改进多账号切换和会话表格排版。\n支持在账号列表中直接拖动调整尝试顺序。",
                    assets=new[]{new{name="CodexTaskCenter-3.26.0-win-x64.zip",state="uploaded",size=3,
                        digest="sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                        browser_download_url=SoftwareRelease.History+"/download/v3.26.0/CodexTaskCenter-3.26.0-win-x64.zip"}}});
                var latest=SoftwareRelease.Parse(manifest);
                string zip=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".zip");
                try
                {
                    latest.Save(new MemoryStream(new byte[]{97,98,99}),zip,null);
                    try{latest.Save(new MemoryStream(new byte[]{97,98,100}),zip,null);throw new Exception("未拦截错误摘要");}
                    catch(InvalidDataException){}
                    if(File.ReadAllText(zip)!="abc")throw new Exception("校验失败污染了已保存文件");
                    try{SoftwareRelease.Parse(manifest.Replace("github.com","example.org"));throw new Exception("接受了第三方安装包");}
                    catch(InvalidDataException){}
                }
                finally{File.Delete(zip);}
                latest.Bytes=1981234;
                ShowRelease(latest);
                SelectSettingsPage("SoftwarePage");
                Label("InstalledVersion").Text="当前版本 3.25.0  ·  Windows x64";
                var updatePage=UI<ScrollViewer>("SoftwarePage");
                foreach(var pageWidth in new[]{780,340})
                {
                    updatePage.Width=pageWidth;layout(desktop);
                    if(updatePage.Visibility!=Visibility.Visible || UI<FrameworkElement>("AccountContext").Visibility!=Visibility.Collapsed ||
                       updatePage.ScrollableWidth>1 || !Btn("SaveUpdate").IsEnabled || !Label("ReleaseVersion").Text.Contains("3.26.0"))
                        throw new Exception("更新页信息或操作异常");
                    Check.CaptureElement((StackPanel)updatePage.Content,"UpdatePage"+pageWidth,1.25);
                }
                updatePage.ClearValue(FrameworkElement.WidthProperty);
                Console.WriteLine("通过 版本解析、拒绝外部地址、保存校验、校验失败保留原文件和宽窄更新页");
            }
            finally
            {
                gpt.SetPreview(guest);
                Settings(wasSettings);
                if(wasSettings && previousTab!=null)SelectSettingsPage((string)previousTab.Tag);
                UI<DockPanel>("Results").Visibility=previousResults;
                UI<FrameworkElement>("Work").Visibility=previousWork;
                layout(previous);
            }
        }
        internal static void CheckConversationRecovery(string home)
        {
            // 使用本次离线测试创建的目录和两次独立的工作台实例，不连接服务或发送消息。
            var folder=Directory.CreateDirectory(Path.Combine(home,"resume")).FullName;
            var path=Path.Combine(folder,"workspaces.json");
            var text="unsent-"+Guid.NewGuid().ToString("N")+" 请核对后再发送";
            var live=new Entry{Id=Guid.NewGuid().ToString("N"),Turn="saved-turn",Status="interrupted",Title="本地测试对话",
                DirectoryPath=folder,Owned=true,Start=Store.Now-30};
            string draftId,turnId,sideId,pausedId;
            var sideText="侧边聊天 "+text;
            var pausedText="暂停后继续编辑 "+text;
            var first=new JiraBoard(path);
            try
            {
                var draft=first.FindChat("new:test-recovery",null,null,folder);
                draftId=draft.RecoveryKey;
                draft.Draft=text;draft.ConversationBranch="main";draft.ReportPreparation();
                var active=first.FindChat("thread:"+live.Id,live,null,null);
                turnId=active.RecoveryKey;
                active.RecoverActive=true;active.RecoverTurn=live.Turn;first.RecordChatState(active);
                if(!first.SaveBeforeExit())throw new Exception("退出前未能写入工作流恢复文件");
                if(first.CurrentJobs().Length!=2)throw new Exception("退出前没有记录两条独立的对话");
                var item=first.FindRecovery(draftId);
                if(item==null || String.IsNullOrEmpty(item.ProtectedInput) || DecodeDraft(item.ProtectedInput)!=text ||
                    File.ReadAllText(first.RecoveryPath).Contains(text.Split(' ')[0]) || first.FindRecovery(turnId).ProtectedInput!=null)
                    throw new Exception("未发送的草稿需要加密，已取得轮次回执的会话不能保存输入内容");
                using(var locked=File.Open(first.RecoveryPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                    if(first.SaveBeforeExit())throw new Exception("保存工作流失败时不可同意退出");
                if(!first.SaveBeforeExit() || first.FindRecovery(draftId)!=item)throw new Exception("解除锁定后没有保留原进度并重新保存");

                var side=draft.OpenRecoverySideChat();
                sideId=side.RecoveryKey;
                side.Draft=sideText;side.ReportPreparation();
                if(first.FindRecovery(sideId)==null || first.CurrentJobs().Length!=3)
                    throw new Exception("主会话和侧边聊天没有分别记录工作进度");
                // 模拟首次写入后仍有变化，退出时需同步刷入未等到定时器的内容。
                sideText+=" 最新";
                side.RecoverText=sideText;
                pausedId=draft.OpenRecoverySideChat().PrepareSidePause(pausedText);
                if(!first.SaveBeforeExit() || File.ReadAllText(first.RecoveryPath).Contains(text.Split(' ')[0]) ||
                   File.ReadAllText(first.prefsFile).Contains(text.Split(' ')[0]))
                    throw new Exception("侧边聊天未能保存或草稿以明文落盘");
            }
            finally{first.Dispose();}

            var reopened=new JiraBoard(path);
            try
            {
                var draft=reopened.FindRecovery(draftId);
                var saved=reopened.FindRecovery(turnId);
                var side=reopened.FindRecovery(sideId);
                SessionPause pause;
                if(side==null || !side.Restored || DecodeDraft(side.ProtectedInput)!=sideText ||
                    !Preferences.Load(reopened.prefsFile).Pauses.TryGetValue(pausedId,out pause) || pause.Read(pausedId).Draft!=pausedText)
                    throw new Exception("侧边聊天保存时漏掉最新输入或暂停草稿");
                var original=reopened.current;
                if(draft==null || saved==null || !draft.Restored || !saved.Restored || reopened.CurrentJobs().Length!=0 ||
                    reopened.chats.Values.Any(c=>c.HasSession || c.RecoverActive || c.Draft.Length>0))
                    throw new Exception("重新打开软件时不允许自动发送、恢复输入或启动原对话");
                original.Draft="另一条新对话的草稿";
                reopened.ResumeRecovery(draft).GetAwaiter().GetResult();
                var restored=reopened.current;
                if(restored==original || original.Draft!="另一条新对话的草稿" || restored.Draft!=text || restored.Folder!=folder ||
                    restored.ConversationBranch!="main" || restored.HasSession || restored.ArchiveBlocked || restored.RecoverActive ||
                    reopened.FindRecovery(draftId)!=null || reopened.FindRecovery(turnId)!=saved ||
                    BranchName("refs/heads/topic")!="topic" || BranchName("topic")!="topic")
                    throw new Exception("手动恢复必须保留分支、目录及其他对话，只恢复输入框");
                reopened.latest.Add(live);
                reopened.ReconcileSavedConversations();
                var before=reopened.restoredFlowItems;
                reopened.ReconcileSavedConversations();
                if(before!=reopened.restoredFlowItems || !before.Contains(saved))throw new Exception("重复同步无变化的工作流不应重新绘制");
                live.Turn="earlier";
                reopened.ReconcileSavedConversations();
                bool blocked=false;
                try{reopened.ResumeRecovery(saved).GetAwaiter().GetResult();}catch(IOException){blocked=true;}
                if(!blocked || reopened.current!=restored || reopened.RecoveryItems().Contains(saved) || reopened.FindRecovery(turnId)!=saved)
                    throw new Exception("旧轮次同名会话不可抢占当前会话或丢弃待同步记录");
                live.Turn=saved.Turn;live.Status="completed";reopened.ReconcileSavedConversations();
                if(reopened.FindRecovery(turnId)!=null)throw new Exception("已完成轮次仍留在待继续列表");

                var pending=new WorkflowCheckpoint{Id="pending:"+live.Id,Kind="chat",Folder=folder,Thread=live.Id,
                    Title="等待回执",Restored=true,ProtectedInput=EncodeDraft(text)};
                reopened.SaveRecovery(pending);
                var existing=reopened.FindChat("thread:"+live.Id,live,null,null);
                existing.Draft="不同的未发送文字";
                blocked=false;
                try{reopened.ResumeRecovery(pending).GetAwaiter().GetResult();}catch(IOException){blocked=true;}
                if(!blocked || existing.Draft!="不同的未发送文字" || reopened.FindRecovery(pending.Id)!=pending)
                    throw new Exception("已有草稿时覆盖了原内容或移除了待恢复文字");
                existing.Draft="";
                reopened.ResumeRecovery(pending).GetAwaiter().GetResult();
                if(reopened.current!=existing || existing.Draft!=text || existing.ArchiveBlocked || existing.RecoverActive ||
                    reopened.FindRecovery(pending.Id)!=null || !reopened.SaveBeforeExit())
                    throw new Exception("只有线程、没有轮次回执的输入应手动恢复到原会话");
                Console.WriteLine("通过 普通会话草稿加密、保存失败禁止退出、手动恢复不重发、保留分支、草稿冲突和旧轮次隔离");
                reopened.ResumeRecovery(side).GetAwaiter().GetResult();
                if(reopened.current==existing || reopened.current.Draft!=sideText || existing.Draft!=text ||
                    reopened.current.HasSession || reopened.FindRecovery(sideId)!=null)
                    throw new Exception("侧边聊天恢复时覆盖了主会话或自动发送了消息");
                Console.WriteLine("通过 侧边聊天独立保存进度、退出前同步暂停草稿、重启后按需恢复");
            }
            finally{reopened.Dispose();}
        }
        internal static Grid BadgePreview(ImageSource icon,int count)
        {
            var tile=new Grid{Width=32,Height=32,Margin=new Thickness(8)};
            tile.Children.Add(new Image{Source=icon,Width=27,Height=27});
            tile.Children.Add(new Image{Source=Panel.CountIcon(count),Width=16,Height=16,
                VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Right});
            return tile;
        }
        internal void CheckConversationCount()
        {
            var bar=new StackPanel{Orientation=Orientation.Horizontal,Background=JiraBoard.Ink("#E3EEF9")};
            using(var stream=File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","obj","TaskCenterBlue.ico")))
            {
                var image=new System.Windows.Media.Imaging.IconBitmapDecoder(stream,System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.Last();
                foreach(int amount in new[]{0,1,4,12,100})
                    bar.Children.Add(BadgePreview(image,amount));
            }
            bar.Measure(new Size(320,64));bar.Arrange(new Rect(bar.DesiredSize));bar.UpdateLayout();
            Check.CaptureElement(bar,"TaskbarBadgeActual",1);
            Check.CaptureElement(bar,"TaskbarBadgeZoom",3);
            var mini=(Border)shell.Window.FindName("Badge");
            var rail=UI<Border>("ConversationBadge");
            var original=new DrawingImage(new GeometryDrawing(Brushes.SteelBlue,null,new RectangleGeometry(new Rect(0,0,32,32))));
            shell.Window.Icon=original;
            var result=new Entry{Id=Guid.NewGuid().ToString(),Turn="one",Title="检查列表筛选",Status="completed",Unread=true,
                Issue=new IssueLink{Scope="sample",Key="APP-312",Summary="检查列表筛选"}};
            var active=new Entry{Id=Guid.NewGuid().ToString(),Turn="two",Status="inProgress",Start=Store.Now};
            var data=new List<Entry>{result,active};
            Action<int> check=count=>{
                Root.UpdateLayout();
                string value=count>99?"99+":count.ToString();
                if(mini.Visibility!=rail.Visibility || (rail.Visibility==Visibility.Visible)!=(count>0) ||
                    UI<TextBlock>("ConversationCount").Text!=value || ((TextBlock)mini.Child).Text!=value ||
                    shell.Window.Icon!=original || (shell.Window.TaskbarItemInfo.Overlay!=null)!=(count>0) ||
                    (count>0 && !shell.Window.TaskbarItemInfo.Description.Contains(count+" 条")))throw new Exception("会话、小方块和任务栏提醒不一致 "+value);
            };
            shell.Draw(data,Store.Now);check(1);
            shell.LocalRequest(active.Id,"待补充或选择","确认展示方式");check(2);
            active.Request="待补充或选择";shell.Draw(data,Store.Now);check(2);
            Check.Snapshot(shell.Window,"ConversationCountPanel");
            Check.CaptureElement(UI<Border>("MainRail"),"ConversationBadge",1.5);
            active.Request=null;shell.LocalRequest(active.Id,null,null);check(1);
            result.Unread=false;shell.UpdateAttention();check(0);
            active.Request="待确认";active.RequestId="77";
            shell.Draw(data,Store.Now);check(1);
            shell.LocalRequest(active.Id,"待确认","是否继续？");check(1);
            shell.LocalRequest(active.Id,null,null);check(0);
            if(!result.AwaitingVerification)throw new Exception("已查看最新结果不应清除验证流程");
            result.Turn="next";result.Unread=true;shell.Draw(data,Store.Now);check(1);
            shell.Draw(Enumerable.Range(0,102).Select(i=>new Entry{Id=Guid.NewGuid().ToString(),Status="completed",Unread=true,Title="示例"}).ToList(),Store.Now);
            check(102);
            shell.Draw(new List<Entry>(),Store.Now);check(0);
            Console.WriteLine("通过 会话、小方块和任务栏按会话去重，已读仍待验证时清零，新一轮、权限请求和 99+ 同步");
        }
        internal void CheckPlans(Window window,Action<Window,string> capture)
        {
            CheckPlanList();
            OpenPlans();
            CheckRail("Planner");
            if(UI<Border>("PlanBadge").Visibility!=Visibility.Collapsed)throw new Exception("今日未完成为零时应隐藏角标");
            PlanBadge(123);
            if(Label("PlannerCount").Text!="99+" || !Btn("Planner").ToolTip.ToString().Contains("今天 123 项"))
                throw new Exception("计划角标未保留超过 99 项的完整提示");
            RefreshPlans();
            // 此测试的窗口没有显示，首次测量并排列后才能验证侧栏实际占用的宽度。
            capture(window,"PlanEmpty");
            OpenArchives();CheckRailOnly("Archives");CloseArchives();CheckRailOnly("Planner");
            Settings(true);CheckRailOnly("Settings");OpenPlans();CheckRailOnly("Planner");
            var today=DateTime.Today;
            CheckRailOnly("Planner");
            Box("PlanTitle").Text="修复表格切换分页后选中行丢失";
            Box("PlanNotes").Text="切换分页、调整筛选后验证，确认原有勾选仍然保留";
            Btn("PlanAdd").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var first=prefs.Plans.Single();
            if(first.Date!=today || !Planning || PlanState(first,null)!="待办")throw new Exception("创建计划失败");
            OpenPlanned(first,null);
            if(Planning || RailOnly || current==null || current.HasSession || !current.Draft.Contains(first.Goal))throw new Exception("任务没有进入可编辑的会话草稿");
            string id=Guid.NewGuid().ToString();
            current.BindTestThread(id);
            var result=new Entry{Id=id,Title=first.Title,Project="产品体验",Status="completed",Turn="1",Start=Store.Now,End=Store.Now};
            var active=new Entry{Id=Guid.NewGuid().ToString(),Title="检查移动端提醒时间的边界条件",Project="日程管理",Status="inProgress",Turn="1",Start=Store.Now};
            var ask=new Entry{Id=Guid.NewGuid().ToString(),Title="调整导出文件的命名规则",Project="报表中心",Status="inProgress",Request="待补充或选择",Turn="1",Start=Store.Now};
            Sync(new List<Entry>{result,active,ask});
            var verify=(Button)current.Root.FindName("VerifyPlan");
            if(!result.PendingVerification || verify.Visibility!=Visibility.Visible)throw new Exception("本地计划结果没有等待用户验证");
            verify.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(result.PendingVerification || !first.Done || first.DoneTurn!="1")throw new Exception("本地计划验证未保存");
            result.Turn="2";Sync(latest);
            if(!result.PendingVerification || PlanState(first,result)!="待验证")throw new Exception("新一轮未恢复验证");
            Console.WriteLine("通过 手动计划生成草稿、关联对话、用户验证和新一轮复核");
            OpenPlans();
            var second=new PlannedTask{Title="准备周五的需求评审",Date=today};
            prefs.Plans.Add(second);
            Box("PlanTitle").Text="尚未添加的草稿";
            EditPlan(second);
            Box("EditPlanTitle").Text="临时修改";
            Btn("EditPlanCancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(second.Title=="临时修改" || editing!=null || Box("PlanTitle").Text!="尚未添加的草稿")
                throw new Exception("取消编辑不能更改原任务或覆盖快速新增草稿");
            EditPlan(second);EditDate.SelectedDate=today.AddDays(8);
            Box("EditPlanNotes").Text="对齐验收标准，确定下一步安排。";
            capture(window,"EditPlanOverlay");
            Check.CaptureElement(UI<Border>("PlanEditCard"),"EditPlanCard",1.25);
            double editWidth=window.Width;
            window.Width=392;
            capture(window,"EditPlanNarrow");
            window.Width=editWidth;
            window.UpdateLayout();
            Btn("EditPlanSave").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(editing!=null || !second.Goal.Contains("验收标准") || Box("PlanTitle").Text!="尚未添加的草稿")
                throw new Exception("弹窗保存失败或覆盖快速新增草稿");
            ClearQuickPlan();
            if(planTab!="PlanWeek" || week!=Monday(second.Date))throw new Exception("跨周改期没有定位到所在周");
            Action<string> choose=button=>window.Dispatcher.BeginInvoke(new Action(()=>
                ((Button)InlinePrompt.Owner.Window.FindName(button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
            choose("Dismiss");RemovePlan(second);
            if(!prefs.Plans.Contains(second))throw new Exception("取消移出计划时应保留原任务");
            choose("Confirm");RemovePlan(second);
            if(prefs.Plans.Contains(second))throw new Exception("移出计划失败");
            if((string)Btn("ToastRetry").Content!="撤销" || Root.FindName("PlanFeedback")!=null)throw new Exception("移除计划未使用右下角撤销");
            ReportResult("已复制工单编号");
            if(lastFailure.Retry==null || toastTimer.Interval.TotalSeconds!=10)throw new Exception("普通结果挤掉了撤销");
            capture(window,"UndoPlanToast");
            Btn("ToastRetry").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!Preferences.Load(prefsFile).Plans.Any(p=>p.Id==second.Id && p.Date==today.AddDays(8)))throw new Exception("撤销移出或改期保存失败");
            Console.WriteLine("通过 跨周改期、移出、撤销、重新加载本机计划");
            prefs.Plans.Add(new PlannedTask{Title="确认新接口的返回字段",Date=today.AddDays(-1)});
            prefs.Plans.Add(new PlannedTask{Title=active.Title,Date=today,Thread=active.Id});
            prefs.Plans.Add(new PlannedTask{Title="整理本次发布的回归清单",Date=today,Goal="记录浏览器兼容性与异常用例"});
            prefs.Plans.Add(new PlannedTask{Title="核对本周上线范围",Date=today,Done=true});
            prefs.Plans.Add(new PlannedTask{Title="更新开发环境使用手册",Date=Monday(today).AddDays(5)});
            OpenPlans();
            int remaining=4+(Monday(today).AddDays(5)<=today?1:0);
            if(Label("PlannerCount").Text!=remaining.ToString() || UI<Border>("PlanBadge").Visibility!=Visibility.Visible ||
                !Btn("Planner").ToolTip.ToString().Contains("今天 "+remaining+" 项"))throw new Exception("今日未完成统计不符");
            capture(window,"PlanToday");
            var finished=prefs.Plans.Single(p=>p.Title=="核对本周上线范围");
            var beforeView=current;
            var openDone=Check.Visuals<Button>(UI<StackPanel>("PlanRows")).Single(b=>
                System.Windows.Automation.AutomationProperties.GetName(b)==finished.Title+"，已完成");
            openDone.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(UI<Grid>("PlanDetailLayer").Visibility!=Visibility.Visible || Label("PlanDetailTitle").Text!=finished.Title ||
               Check.Visuals<Button>(UI<Grid>("PlanDetailLayer")).Single()!=Btn("PlanDetailClose") || current!=beforeView || !Planning)
                throw new Exception("点击已完成的本地任务应仅打开只读计划详情");
            capture(window,"PlanReadOnly");
            Btn("PlanDetailClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            RemovePlan(finished);CompletePlan(finished,null,"已完成");
            if(!prefs.Plans.Contains(finished) || !finished.Done)throw new Exception("已完成任务不能移出或重新打开");
            var changing=new PlannedTask{Title="同步中",Date=today};
            prefs.Plans.Add(changing);EditPlan(changing);
            Box("EditPlanTitle").Text="不应覆盖";changing.Done=true;
            SavePlan();
            if(changing.Title!="同步中" || editing!=null || UI<Grid>("PlanDetailLayer").Visibility!=Visibility.Visible)
                throw new Exception("编辑期间完成的任务仍可被修改");
            ClosePlanDetail();prefs.Plans.Remove(changing);
            var localTask=new PlannedTask{Title="手动确认完成",Date=today};
            prefs.Plans.Add(localTask);
            choose("Dismiss");CompletePlan(localTask,null,"待办");
            if(localTask.Done)throw new Exception("取消完成后任务应仍可编辑");
            choose("Confirm");CompletePlan(localTask,null,"待办");
            if(!localTask.Done || !CompletedPlan(localTask))throw new Exception("确认完成后本地计划应只读");
            OpenPlanned(localTask,null);
            if(current!=beforeView || UI<Grid>("PlanDetailLayer").Visibility!=Visibility.Visible)throw new Exception("打开已完成任务不应创建会话");
            ClosePlanDetail();prefs.Plans.Remove(localTask);PersistPlan();
            Console.WriteLine("通过 已完成计划只读详情、禁用移出和重开、编辑中完成保护");
            Check.CalendarAlignment(PlanDate,"今天",14);
            Check.CalendarAlignment(Btn("Planner"),"我的计划",18);
            ReportResult("已复制工单链接");
            if(!lastFailure.IsResult || Label("NoticeTitle").Text!="已复制工单链接" || toastTimer.Interval.TotalSeconds!=3)throw new Exception("操作结果提示未更新");
            capture(window,"ResultToast");
            Fail(new IOException("无法加载 Jira 工单",new IOException("连接超时，请检查网络后重试。")));
            ReportResult("已复制工单编号");
            if(lastFailure.IsResult)throw new Exception("普通结果覆盖正在查看的错误");
            capture(window,"FailureToast");
            StartToastTimer();
            if(toastTimer.IsEnabled)throw new Exception("错误提示不能启动关闭计时器");
            ExpireResult();
            if(lastFailure==null || lastFailure.IsResult)throw new Exception("旧计时回调误关错误");
            Console.WriteLine("通过 普通结果的到期回调不会关闭错误，重新计时也不会自动关闭错误");
            var toast=UI<Grid>("ErrorToast");
            var corner=toast.TranslatePoint(new Point(toast.ActualWidth,toast.ActualHeight),Root);
            if(toast.Visibility!=Visibility.Visible || !Label("NoticeSummary").Text.Contains("连接超时") ||
                Btn("NoticeTip").Visibility!=Visibility.Collapsed || Btn("ToastRetry").Visibility!=Visibility.Collapsed ||
                Math.Abs(Root.ActualWidth-corner.X-18)>2 || Math.Abs(Root.ActualHeight-corner.Y-18)>2 ||
                Root.FindName("Notifications")!=null)throw new Exception("错误原因或右下角布局异常 "+corner+" "+Root.RenderSize);
            Console.WriteLine("通过 右下角短错误包含内层异常，没有多余详情和侧栏入口");
            string reason="同步工作区失败，已保留所有本地修改。请检查远端连接、访问权限和代理配置，确认可访问远端仓库。\n"+
                "无法获取远端分支 main。远端服务器在响应前关闭了连接。\n"+new string('A',4100)+"\ntoken=private\n完整内容末尾";
            Fail(new IOException(reason));
            if(!Label("NoticeSummary").Text.Contains("连接超时"))throw new Exception("后续异常覆盖正在阅读的错误");
            Btn("DismissToast").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            capture(window,"LongError");
            if(Btn("NoticeTip").Visibility!=Visibility.Visible || Label("NoticeSummary").ActualHeight>41 || !Label("NoticeSummary").Text.EndsWith("…"))throw new Exception("长错误缺少省略或详情按钮");
            Btn("NoticeTip").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            capture(window,"ErrorDetails");
            if(!Box("ToastDetails").Text.EndsWith("完整内容末尾") || Box("ToastDetails").Text.Contains("private") ||
               !Box("ToastDetails").IsReadOnly || toastTimer.IsEnabled)throw new Exception("详情截断、泄露密钥或自动关闭");
            Btn("DismissToast").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(lastFailure==null || !lastFailure.IsResult || Label("NoticeTitle").Text!="已复制工单编号")throw new Exception("错误后没有恢复最新的操作结果");
            Btn("DismissToast").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // 查看过的提示关闭后，只留下折叠区内其余的普通结果。
            if(failures.Count>2 || failures.Any(n=>!n.IsResult || n.Retry!=null))throw new Exception("关闭错误提示后仍残留已处理的内容");
            int left=failures.Count;
            while(left-->0)Btn("DismissToast").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(lastFailure!=null || toast.Visibility!=Visibility.Collapsed)throw new Exception("手动关闭失败");
            Console.WriteLine("通过 多错误依次显示，长错误省略、完整详情与脱敏、暂停计时及手动关闭");
            var api=new JiraClient("http://127.0.0.1:1","demo","demo");
            suggestionSource=api;suggestionTime=DateTime.Now;
            prefs.Choose(new LoginProfile{Alias="示例项目",Site=api.Url,User=api.User});
            sessions[api.Scope]=new Session{Client=api};
            var due=new Ticket{Key="APP-158",Summary="验证工单附件的图片清晰度",Priority="High",Due=today.ToString("yyyy-MM-dd")};
            var stale=new Ticket{Key="APP-100",Due=today.AddDays(-35).ToString("yyyy-MM-dd"),Summary="补充接口联调记录",Priority="High"};
            var savedSource=new PlanSource{Id="10001",Name="待办"};
            var fromStar=DailyGroups(savedSource,today);
            if(!fromStar.All(g=>g.Query.StartsWith("filter = 10001 AND ")) || fromStar.Take(2).Any(g=>g.Query.Contains("currentUser()")) ||
               !fromStar[2].Query.Contains("AND assignee = currentUser() AND "))throw new Exception("收藏范围应与本周指派给本人取交集，其他分组不变");
            SetSuggestionFilter("other",savedSource);
            if(Preferences.Load(prefsFile).PlanSources["other"].Id!="10001" || SuggestionFilter(api.Scope).Id!=null)throw new Exception("来源未按账号保存");
            Console.WriteLine("通过 推荐来源引用 Jira 收藏编号，跨账号隔离且持久化");
            suggestions=DailyGroups(new PlanSource(),today);
            if(!suggestions.All(g=>g.Query.StartsWith("assignee = currentUser()") && g.Query.Contains("statusCategory != Done")) ||
              !suggestions[0].Query.Contains("duedate <") || !suggestions[1].Query.Contains("duedate =") || !suggestions[2].Query.Contains("duedate IS EMPTY"))
                throw new Exception("推荐日期分组或默认来源有误");
            // 用跨年周检查本周一零点，避免把周日当作一周的开始，或将最近更新当作经办人变更。
            var sunday=DailyGroups(new PlanSource(),new DateTime(2027,1,3));
            var monday=DailyGroups(savedSource,new DateTime(2027,1,4));
            if(sunday.Take(2).Any(g=>g.AssignedThisWeek || g.Query.Contains("CHANGED")) ||
               !sunday[2].AssignedThisWeek || !sunday[2].Query.Contains("((created >= \"2026-12-28 00:00\" AND created <= now()) OR assignee CHANGED DURING (\"2026-12-28 00:00\", now()))") ||
               !monday[2].Query.Contains("created >= \"2027-01-04 00:00\"") || !monday[2].Query.Contains("assignee CHANGED DURING (\"2027-01-04 00:00\", now())") ||
               monday[2].Query.Contains("updated") || !monday[2].Query.EndsWith("ORDER BY priority DESC, key DESC"))
                throw new Exception("本周推荐应包含新建即指派和本周转回，不能按更新时间筛选");
            Console.WriteLine("通过 本周一至今的直接指派、经办人变更与当前本人取交集，跨年周边界、收藏范围和优先级排序");
            suggestions[0].Tickets.Add(stale);suggestions[1].Tickets.Add(due);
            var oldLow=new Ticket{Key="APP-1111",Priority="Low",Due=today.AddDays(-31).ToString("yyyy-MM-dd")};
            if(!StaleLowPriority(oldLow,today) || StaleLowPriority(oldLow,today.AddDays(-1)) || StaleLowPriority(stale,today) ||
               !StaleLowPriority(new Ticket{Priority="Lowest",Updated=today.AddYears(-1).ToString("yyyy-MM-dd HH:mm")},today) ||
               StaleLowPriority(new Ticket{Priority="低",Due=today.ToString("yyyy-MM-dd"),Updated="2020-01-01"},today))
                throw new Exception("低优先级推荐的日期边界不正确");
            suggestions[0].Tickets.Add(oldLow);
            Console.WriteLine("通过 今日推荐隐藏超过 30 天的低优先级工单，保留近期、有近期到期日及高优先级工单");
            var labels=new[]{"检查切换项目时的列表排序","更新搜索输入框的键盘操作","核对验收环境的权限设置","整理工作区使用说明","补充上传失败时的错误提示"};
            var next=suggestions[2];
            // 模拟服务端两页结果，包含新建直接分配和旧工单本周转回，故意让第二页出现更高优先级。
            var priority=new[]{"Low","Highest","Medium","高","最低"};
            var incoming=labels.Select((name,n)=>new Ticket{Key="APP-"+(180+n),Summary=name,Priority=priority[n],AssignmentKnown=true,
                AssigneeId="DEMO",Created=n==1?today.ToString("yyyy-MM-dd"):"2024-01-02",Updated=n==4?"2024-01-03":today.ToString("yyyy-MM-dd")}).ToArray();
            next.Append(new IssuePage{Offset=0,Total=5,Rows=incoming.Take(3).ToList()});
            if(!next.More || next.Offset!=3)throw new Exception("推荐分页偏移有误");
            next.Append(new IssuePage{Offset=3,Total=5,Rows=incoming.Skip(3).ToList()});
            next.Tickets.AddRange(new[]{due,incoming[1],new Ticket{Key="APP-111",Done=true},new Ticket{Key="APP-112",ResolutionId="1"},
                new Ticket{Key="APP-113",Status="已关闭"},new Ticket{Key="APP-114",AssignmentKnown=true,AssigneeId="other"},
                new Ticket{Key="APP-115",AssignmentKnown=true,AssigneeId=""},new Ticket{Key="APP-116"},new Ticket{Key="APP-117"}});
            liveIssues[api.Scope+"|APP-116"]="已完成";
            liveIssues[api.Scope+"|APP-180"]="处理中";
            liveIssues[api.Scope+"|APP-184"]="待验证";
            var futurePlan=new PlannedTask{Scope=api.Scope,Key="APP-117",Title="本周已安排",Date=today.AddDays(8)};
            var otherPlan=new PlannedTask{Scope="other",Key="APP-181",Title="同号不同账号",Date=today.AddDays(8)};
            prefs.Plans.Add(futurePlan);prefs.Plans.Add(otherPlan);
            RefreshPlans();
            var taskList=UI<StackPanel>("PlanRows");
            Func<List<DockPanel>> choices=()=>suggestionRows.Children.OfType<DockPanel>().Where(row=>row.Children.Count>0 && row.Children[0] is Button &&
                Object.Equals(((Button)row.Children[0]).Content,"加入今天")).ToList();
            Func<Button> toggle=()=>suggestionRows.Children.OfType<DockPanel>().SelectMany(row=>row.Children.OfType<Button>()).Single(b=>b.Content.ToString().StartsWith("展开其余") || b.Content.ToString()=="收起");
            if(choices().Count!=5 || !toggle().Content.ToString().Contains("2 条"))throw new Exception("推荐工单未分组、去重或遗漏尚未完成的对话");
            var existingPlan=taskList.Children[0];
            toggle().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(taskList.Children[0]!=existingPlan)throw new Exception("展开推荐时重建了上方计划列表");
            if(choices().Count!=7 || !choices().Skip(2).Select(row=>((Button)row.Children[1]).ToolTip.ToString().Split(' ')[0])
                .SequenceEqual(new[]{"APP-181","APP-183","APP-182","APP-180","APP-184"}))
                throw new Exception("本周推荐应按优先级降序保留处理中的未计划工单，排除已完成、已转交、未分配、已计划和重复项");
            prefs.Plans.Remove(futurePlan);prefs.Plans.Remove(otherPlan);
            next.Tickets.RemoveAll(t=>t.Key=="APP-117");
            toggle().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UI<ScrollViewer>("PlanScroll").ScrollToEnd();
            capture(window,"PlanSuggestions");
            double fullPlanWidth=window.Width;
            window.Width=392;
            capture(window,"PlanSuggestionsNarrow");
            var reasons=Check.Visuals<TextBlock>(suggestionRows).Where(t=>t.Text=="本周指派给我").ToArray();
            if(reasons.Length!=3 || reasons.Any(t=>t.ActualWidth<60 || t.TranslatePoint(new Point(t.ActualWidth,0),suggestionRows).X>suggestionRows.ActualWidth+1))
                throw new Exception("窄窗口下本周指派说明应完整显示");
            window.Width=fullPlanWidth;window.UpdateLayout();
            Console.WriteLine("通过 本周指派跨页排序、未完成对话、转交及未分配过滤、跨账号计划隔离，逾期与今日到期分组去重");
            var add=(Button)choices()[1].Children[0];
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(prefs.Plans.Count(p=>p.Scope==api.Scope && p.Key=="APP-158")!=1 || choices().Count!=4)throw new Exception("加入计划后推荐未立即移除或重复添加");
            Console.WriteLine("通过 推荐可一键加入且不会重复");
            UI<ScrollViewer>("PlanScroll").ScrollToTop();
            var planned=prefs.Plans.Single(p=>p.Scope==api.Scope && p.Key==due.Key);
            var revisions=new Dictionary<PlannedTask,int>{{planned,planned.AssignmentRevision}};
            var other=new Ticket{Key=due.Key,AssignmentKnown=true,AssigneeId="staff",Assignee="示例同事"};
            UpdatePlanAssignees(api,new[]{other});
            var mine=new Ticket{Key=due.Key,AssignmentKnown=true,AssigneeId="DEMO",Assignee="示例同事"};
            UpdatePlanAssignees(api,new[]{mine},revisions);
            UpdatePlanAssignees(new JiraClient(api.Url,"other","test"),new[]{mine});
            UpdatePlanAssignees(api,new[]{new Ticket{Key=due.Key}});
            if(planned.AssignmentLabel!="已转交 · 示例同事" ||
               Preferences.Load(prefsFile).Plans.Single(t=>t.Id==planned.Id).AssignmentLabel!=planned.AssignmentLabel)
                throw new Exception("经办人标记丢失或被旧的查询覆盖");
            capture(window,"PlanJira");
            if(Check.Visuals<TextBlock>(taskList).Any(label=>label.Text==planned.AssignmentLabel || label.Text==planned.Title) ||
                !prefs.Transferred(planned.Issue) || PlanState(planned,new Entry{PendingVerification=true})=="待验证")
                throw new Exception("已转交任务仍显示在我的计划或待验证中");
            UpdatePlanAssignees(api,new[]{new Ticket{Key=due.Key,AssignmentKnown=true,AssigneeId=""}});
            if(planned.AssignmentLabel!="未分配")throw new Exception("未分配没有标记");
            UpdatePlanAssignees(api,new[]{mine});
            if(planned.AssignmentLabel!=null || !prefs.Plans.Contains(planned) || planned.Date!=today || planned.Title!=due.Summary)
                throw new Exception("重新指派给本人后计划异常");
            Console.WriteLine("通过 转交、未分配、转回、账号隔离、过期结果和计划保留");
            var stageTask=PlannedTask.ForTicket(api,new Ticket{Key="APP-777",Status="关闭"},today);
            foreach(var pair in new[]{new[]{"关闭","已完成"},new[]{"已解决","已完成"},new[]{"开发环境-待验证","待验证"},new[]{"暂缓","暂缓"},new[]{"重新打开","重新打开"}})
            {
                stageTask.ApplyAssignment(api,new Ticket{Key=stageTask.Key,Status=pair[0]});
                if(PlanState(stageTask,null)!=pair[1] || PlanState(stageTask,active)!="执行中")throw new Exception("计划状态不匹配 "+pair[0]);
            }
            var onlineTask=new Entry{Status="completed",PendingOnline=true};
            if(PlanState(stageTask,onlineTask)!="待验证" || onlineTask.Label(Store.Now)!="待验证" || onlineTask.Category(Store.Now)!=Group.Verify)
                throw new Exception("线上和本地验证未合并显示");
            Console.WriteLine("通过 综合 Jira 流程与当前 AI 状态，验证阶段统一显示");
            UpdatePlanAssignees(api,new[]{other});
            SwitchPlan("PlanWeek");capture(window,"PlanWeek");
            Check.CalendarAlignment(PlanDate,"周计划",14);
            shell.Resize(new Rect(0,0,900,600));
            capture(window,"PlanCompact");
            if(Btn("PlanVerify").ActualWidth<60 || Box("PlanTitle").ActualWidth<160)throw new Exception("窄窗口计划输入或验证标签被挤压");
            shell.Resize(new Rect(0,0,1250,790));
            var picker=UI<System.Windows.Controls.Primitives.UniformGrid>("WeekDays");
            ((Button)picker.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(dayFilter!=Monday(today).AddDays(1) || PlanDate.SelectedDate!=Upcoming(dayFilter.Value))throw new Exception("切换周中日期失败");
            ChangeWeek(Monday(today).AddDays(-7));
            if(PlanDate.SelectedDate!=today)throw new Exception("查看历史周时新增任务未从今天开始");
            foreach(var input in new[]{PlanDate,PickDate})
                if(!input.BlackoutDates.Contains(today.AddDays(-1)) || !input.BlackoutDates.Contains(today.AddMonths(-1)) ||
                   input.BlackoutDates.Contains(today) || input.BlackoutDates.Contains(today.AddDays(1)))
                    throw new Exception("计划日期限制不正确 "+input.Name);
            var overdue=prefs.Plans.First(p=>p.Date<today);
            var oldDate=overdue.Date;
            EditPlan(overdue);
            if(EditDate.SelectedDate!=null || EditDate.DisplayDate!=today)throw new Exception("逾期任务改期未从今天开始");
            Box("EditPlanNotes").Text="过期保留";SavePlan();HideToast();
            if(overdue.Date!=oldDate || overdue.Goal!="过期保留")throw new Exception("只改备注时逾期日期发生改变");
            Console.WriteLine("通过 日期置灰、今天与未来可选、历史周和逾期任务编辑");
            SwitchPlan("PlanRun");capture(window,"PlanRunning");
            if((string)Btn("PlanRun").Content!="执行中  1" || (string)Btn("PlanReply").Content!="待处理  0")throw new Exception("非计划对话混入统计");
            prefs.Plans.Add(new PlannedTask{Title=ask.Title,Date=today,Thread=ask.Id});
            if(UI<StackPanel>("PlanRows").Children.Count!=1)throw new Exception("计划中的执行状态筛选不正确");
            SwitchPlan("PlanReply");
            if(UI<StackPanel>("PlanRows").Children.Count!=1 || (string)Btn("PlanReply").Content!="待处理  1")throw new Exception("待回复任务不正确");
            SwitchPlan("PlanVerify");
            if(UI<StackPanel>("PlanRows").Children.Count!=1)throw new Exception("计划中的待验证筛选不正确");
            Console.WriteLine("通过 今日逾期结转、周内日期、执行中、待处理和待验证分组");
        }
        internal void CheckAccountDeletion(ChatView background)
        {
            var target=editingAccount;
            string scope=target.Identity;
            var saved=latest;
            var link=new IssueLink{Scope=scope,Key="APP-101"};
            var entry=new Entry{Id=Guid.NewGuid().ToString(),Status="inProgress",Issue=link};
            var work=new Workspace{Scope=scope,Key=link.Key,Folder=@"C:\模拟工作树",ThreadId="other"};
            try
            {
                latest=new List<Entry>();
                current.CheckAccountActivity(AccountInUse,background.DraftScope);
                background.CheckAccountActivity(AccountInUse,current.DraftScope);
                treeTasks.Add(background,new TreeTask{View=background,Entry=entry});
                try
                {
                    if(!AccountInUse(scope))throw new Exception("漏掉正在准备工作区的工单对话");
                    entry.Status="ready";
                    if(AccountInUse(scope))throw new Exception("工作区已就绪的草稿误拦删除");
                }
                finally{treeTasks.Remove(background);}
                entry.Status="inProgress";
                latest.Add(entry);
                if(!AccountInUse(scope) || AccountInUse(current.DraftScope) || AccountInUse(background.DraftScope))
                    throw new Exception("不同账号的相同工单号混淆");
                entry.Status="completed";entry.Request="待确认方案";
                if(!AccountInUse(scope))throw new Exception("未保护等待用户确认的对话");
                entry.Request="可能需要回复";entry.Unread=true;
                if(AccountInUse(scope))throw new Exception("已结束对话的未读或问句提示误拦删除");
                entry.Request=null;entry.Status="inProgress";entry.Issue=null;
                book.All.Add(work);entry.DirectoryPath=work.Folder+@"\src";
                if(!AccountInUse(scope))throw new Exception("漏掉正在使用账号工作树的其他会话");
                work.Removed=true;
                if(AccountInUse(scope))throw new Exception("历史工作树登记误拦删除");
                work.AddedTrees.Add(new ExtraTree{Folder=entry.DirectoryPath,Issue=work.Match,Thread=work.ThreadId});
                if(!AccountInUse(scope))throw new Exception("漏掉仍在使用的附加工作树");
                book.All.Remove(work);
                latest.Clear();
                prefs.IssueChats[entry.Id]=link;
                var win=shell.Window;
                var yes=(Button)win.FindName("Confirm");
                var no=(Button)win.FindName("Dismiss");
                Action wait=()=>shell.LocalRequest(entry.Id,"待批准权限","模拟对话");
                foreach(bool late in new[]{false,true})
                {
                    bool asked=false;
                    if(!late)wait();
                    else win.Dispatcher.InvokeAsync(()=>{
                        asked=Equals(yes.Content,"删除") && no.Visibility==Visibility.Visible;
                        try{wait();}finally{yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                    },DispatcherPriority.Loaded);
                    var warning=win.Dispatcher.InvokeAsync(()=>{
                        try
                        {
                            if(!InlinePrompt.Active || ((TextBlock)win.FindName("QuestionTitle")).Text!="暂时无法删除账号" ||
                                !((TextBlock)win.FindName("Question")).Text.Contains(ProfileName(scope)) ||
                                !Equals(yes.Content,"知道了") || no.Visibility!=Visibility.Collapsed)
                                throw new Exception("账号占用时没有显示单按钮提醒");
                            if(!late)Check.Snapshot(win,"AccountInUse");
                        }
                        finally{(late?no:yes).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                    },DispatcherPriority.Loaded);
                    Btn("DeleteProfile").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(!warning.Task.IsCompleted){warning.Abort();throw new Exception("删除前或确认后未检查账号占用");}
                    warning.Task.GetAwaiter().GetResult();
                    shell.LocalRequest(entry.Id,null,null);
                    if(asked!=late || editingAccount!=target || no.Visibility!=Visibility.Visible || Online!=2 ||
                        !Preferences.Load(prefsFile).Accounts.Any(p=>p.Identity==scope))
                        throw new Exception("账号保护后凭据、连接或确认框状态异常");
                }
                Console.WriteLine("通过 Jira 账号删除前与确认后的占用保护、后台排队、等待回复、工作树和跨账号隔离");
            }
            finally
            {
                latest=saved;book.All.Remove(work);prefs.IssueChats.Remove(entry.Id);
                shell.LocalRequest(entry.Id,null,null);
            }
        }
        internal async Task CheckDirectJiraOpen(JiraClient api,bool cached)
        {
            var profile=new LoginProfile{Site=api.Url,User="demo",Alias="演示账号"};
            profile.Remember("demo");prefs.Choose(profile);
            if(cached)sessions[api.Scope]=new Session{Client=api};
            var entry=new Entry{Id=Guid.NewGuid().ToString(),Title="演示工单",Status="completed",Turn="1",
                Issue=new IssueLink{Scope=api.Scope,Key="APP-101",Summary="演示工单"}};
            Sync(new List<Entry>{entry});
            Module(cached?"Mine":"Chats");
            var table=UI<DockPanel>("Results");
            var descriptor=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty,typeof(DockPanel));
            bool flashed=false;
            EventHandler observe=(s,e)=>{if(((UIElement)s).Visibility==Visibility.Visible)flashed=true;};
            var settingsPage=(UIElement)Root.FindName("Preferences");
            descriptor.AddValueChanged(table,observe);
            descriptor.AddValueChanged(settingsPage,observe);
            try
            {
                OpenEntry(entry,true);
                for(int n=0;n<240 && (Busy || selected==null || loadingTicketVersion>=0);n++)await Task.Delay(40);
                if(flashed || selected==null || selected.Key!="APP-101" || !ChatVisible || current.ThreadId!=entry.Id ||
                    tickets.Count!=0 || !issueListPending || module!=(cached?"Mine":"Chats"))
                    throw new Exception("首次进入 Jira 会话经过了列表或未直达原会话 "+cached+" "+flashed+" "+module+" "+(selected==null?"":selected.Key)+" "+ChatVisible+" "+tickets.Count+" "+Label("NoticeSummary").Text);
            }
            finally
            {
                descriptor.RemoveValueChanged(table,observe);
                descriptor.RemoveValueChanged(settingsPage,observe);
            }
            Btn("ReturnResults").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int n=0;n<240 && Busy;n++)await Task.Delay(40);
            if(table.Visibility!=Visibility.Visible || tickets.Count==0 || issueListPending)
                throw new Exception("从会话返回工单列表后未加载数据");
            Console.WriteLine("通过 "+(cached?"预登录":"保存凭据")+"首次打开 Jira 会话无列表或设置页闪烁，返回搜索再加载");
        }
        internal System.Threading.Tasks.Task OpenAccountTicket()
        {
            if(current!=null || selected!=null || UI<DockPanel>("Results").Visibility!=Visibility.Visible)
                throw new Exception("切换账号时自动跳到了工单详情");
            return SelectTicket(tickets.FirstOrDefault(t=>t.Key==jiraKey)??tickets.First(),null);
        }
        internal Workspace TestWorkspace {get{return workspace;}}}
    sealed partial class GptController
    {
        internal static void CheckKeyEdit(string folder,ApiProfile active,ApiProfile backup)
        {
            using(var controller=new GptController(true,()=>false))
            {
                controller.keyPath=Path.Combine(folder,"key-edit.bin");
                string valid=active.Key;
                active.Key="expired-key";
                controller.SetKeys(active,active);
                controller.SetKeys(active,backup);
                controller.SetPreview(controller.WithKeys(new GptSnapshot()));
                Func<ApiProfile,string,string,bool> edit=(account,name,newKey)=>controller.EditApiAccount(account,name,newKey).GetAwaiter().GetResult();
                var before=File.ReadAllBytes(controller.keyPath);
                if(edit(active,"错误账号","invalid") || !before.SequenceEqual(File.ReadAllBytes(controller.keyPath)) ||
                    ApiProfile.Selected!=active || controller.Version!=0)throw new Exception("验证失败覆盖了原密钥");
                if(!edit(backup,"备用修改","") || controller.Current.Profile!=active || controller.keys.Items[1].Key!=backup.Key ||
                    controller.keys.Items[1].Name!="备用修改" || controller.Version!=0)throw new Exception("编辑备用账号误切换或覆盖密钥");
                if(!edit(active,"已更新",valid))throw new Exception("更新密钥失败 "+controller.Message);
                var saved=ApiProfiles.Load(controller.keyPath);
                if(saved.Items.Count!=2 || saved.Items[0]!=saved.Current || saved.Current.Id!=active.Id || saved.Current.Key!=valid ||
                    saved.Current.Address!=active.Address || saved.Current.PreferredModel!=active.PreferredModel ||
                    controller.Current.Profile!=ApiProfile.Selected || controller.Current.Name!="已更新" || controller.Version!=1 ||
                    File.ReadAllText(controller.keyPath).Contains(valid))throw new Exception("更新密钥后顺序、加密保存或刷新错误");
                Console.WriteLine("通过 API 账号改名与密钥更新，失败不覆盖、空值保留、加密存储、保留顺序与模型、当前账号刷新");
            }
            ApiProfile.Selected=null;
        }
    }
    static class Check
    {
        static void CheckAccountProtocol()
        {
            var service=new Uri("http://localhost:8092/");
            Assert(ExternalRunBrowser.SameRunAddress(service,"localhost:8092/home#/tab") &&
                !ExternalRunBrowser.SameRunAddress(service,"http://localhost:8093/") &&
                !ExternalRunBrowser.SameRunAddress(service,"https://localhost:8092/") &&
                !ExternalRunBrowser.SameRunAddress(service,"http://localhost:8092@other.example/") &&
                !ExternalRunBrowser.SameRunAddress(service,"localhost.example:8092") &&
                !ExternalRunBrowser.SameRunAddress(new Uri("http://localhost:8092/app"),"localhost:8092/app2"),
                "运行地址跳转只匹配相同服务和应用路径，忽略子路由");
            var data=new System.Web.Script.Serialization.JavaScriptSerializer();
            Func<object,Dictionary<string,object>> json=item=>data.Deserialize<Dictionary<string,object>>(data.Serialize(item));
            var user=json(new{userId="user",account=new{type="chatgpt",email="alex@example.com",planType="pro"}});
            var sessions=json(new{activeSessionId="one",supportsChatgptAccountSwitching=true,sessions=new object[]{
                new{sessionId="one",isActive=true,userId="user",displayName="Alex",selectedWorkspaceAccountId="a",workspaces=new[]{new{accountId="a"}}},
                new{sessionId="two",displayName="Other",selectedWorkspaceAccountId="b",workspaces=new[]{new{accountId="b"}}},
                new{sessionId="no",selectedWorkspaceAccountId="off",workspaces=new[]{new{accountId="off",isDeactivated=true}}}
            }});
            var limits=json(new{accountId="a",rateLimits=new{primary=new{usedPercent=101,windowDurationMins=300},secondary=new{usedPercent=22,windowDurationMins=10080}},
                rateLimitResetCredits=new{availableCount=2,credits=new[]{new{id="abc",status="available",resetType="codexRateLimits"}}}});
            var usage=json(new{dailyUsageBuckets=new[]{new{startDate=DateTime.Today.ToString("yyyy-MM-dd"),tokens=3456789012L},new{startDate="invalid",tokens=1L}}});
            Func<string,object,Dictionary<string,object>> read=(method,p)=>{
                switch(method)
                {
                    case "account/read":return user;
                    case "accountSession/list":return sessions;
                    case "account/rateLimits/read":return limits;
                    case "account/usage/read":return usage;
                    default:throw new Exception("读取资料时不允许发送写入请求");
                }
            };
            var first=GptSnapshot.Read(read);
            Assert(first.Current.Name=="Alex" && first.Current.Email!="alex@example.com" && first.Current.Initials=="AL" &&
                first.Current.Plan=="Pro" && first.SupportsSwitch && first.Accounts.Length==2 && first.Accounts[1].WorkspaceId=="b","官方账号协议解析、脱敏、切换与停用工作区过滤");
            Assert(first.Limits.First().Remaining==0 && first.Limits.Last().Remaining==78 && first.Available==2 &&
                first.Credits.Single().Available && first.Usage.Single().Tokens==3456789012L,"真实额度换算、重置卡数量与明细分离、每日用量过滤");
            var probe=GptSnapshot.Read((m,p)=>{
                if(m!="account/read" && m!="accountSession/list")throw new Exception("重复拉取限额或用量");
                return read(m,p);
            },first);
            Assert(probe.ReusedUsage && probe.Available==first.Available && probe.Limits==first.Limits && probe.Usage==first.Usage,
                "重新激活窗口时只核对本机账号，保留同一账号的额度和历史");
            bool mismatched=false;
            try{GptSnapshot.Read((m,p)=>m=="account/rateLimits/read"?json(new{accountId="another"}):read(m,p));}catch(IOException){mismatched=true;}
            Assert(mismatched,"切换期间丢弃不属于当前账号的套餐数据");
            var old=GptSnapshot.Read((m,p)=>{if(m=="account/read")return user;var error=new IOException();error.Data["code"]=-32601;throw error;});
            Assert(old.Current.ChatGpt && !old.SupportsSwitch && !old.Available.HasValue && old.Limits.Length==0 && old.Usage==null,"旧服务不臆测额度和用量");
            var mockKey="test-key-not-a-secret";
            string callType=null;
            GptTransport.KeyLogin(mockKey,(method,payload)=>{
                var request=json(payload);
                if(method!="account/login/start" || (string)request["apiKey"]!=mockKey)throw new Exception("错误的 API 登录请求");
                callType=(string)request["type"];return json(new{type="apiKey"});
            });
            var activeKey=GptSnapshot.Read((method,payload)=>{
                if(method!="account/read")throw new Exception("API 登录不应请求 ChatGPT 套餐");
                return json(new{account=new{type="apiKey",apiKey=mockKey}});
            });
            Assert(callType=="apiKey" && activeKey.Current.ApiKey && activeKey.Current.Name=="OpenAI API Key" &&
                !activeKey.Available.HasValue && activeKey.Limits.Length==0,"API Key 登录使用官方字段，账号界面不保存密钥或伪造套餐额度");
            bool loggedOut=false;
            GptTransport.EndLogin(activeKey.Current,(method,payload)=>{
                if(method=="account/logout"){loggedOut=true;return json(new{});}
                return loggedOut?json(new{account=(object)null}):json(new{account=new{type="apiKey"}});
            },()=>{throw new Exception("API 账号不应依赖 ChatGPT 的会话编号");});
            Assert(loggedOut,"API Key 从统一入口退出并回读登录状态");
            bool protectedLogin=false;
            try{GptTransport.EndLogin(activeKey.Current,(method,payload)=>{
                if(method=="account/logout")throw new Exception("不能退出另一个登录方式");
                return user;
            },()=>{});}
            catch(IOException){protectedLogin=true;}
            Assert(protectedLogin,"外部换号后不退出别人的账号");
            VerifyAccountRecovery();
            Assert(GptTransport.IsLoginUrl("https://auth.openai.com/authorize") && !GptTransport.IsLoginUrl("https://openai.com.invalid/path") &&
                !GptTransport.IsLoginUrl("https://user@chatgpt.com") && !GptTransport.IsLoginUrl("http://chatgpt.com") &&
                !GptPortrait.IsAllowed("file:///local") && !GptPortrait.IsAllowed("https://example.com/p.png"),"拒绝异常登录链接和非受信任头像");
        }
        static int AccountRouteProbe(string port)
        {
            int number;
            if(!Int32.TryParse(port,out number) || number<1024 || number>65535)return 1;
            string home=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"task-center-routes-"+Guid.NewGuid().ToString("N"))).FullName;
            Environment.SetEnvironmentVariable("CODEX_HOME",home);
            var fixture=Environment.GetEnvironmentVariable("TASKCENTER_CC_FIXTURE");
            var items=CcSwitchSource.List(fixture);
            if(items.Count!=3 || items[0].Name!="测试 1" || items[1].Model!="gpt-5.2" || items[2].WireApi!="chat")throw new Exception("未正确读取 Codex 来源及协议");
            var sample=items[0];
            string firstAddress=sample.Address;
            sample.Address=items[1].Address;
            bool refused=false;
            try{sample.ReadSelected(fixture);}catch(IOException){refused=true;}
            if(!refused)throw new Exception("未拒绝变动的接口地址");
            sample.Address=firstAddress;
            Console.WriteLine("通过只读读取 Codex 配置，忽略其他客户端和无密钥记录，保留中转站协议，地址变动阻止导入");
            try{ApiProfile.Create("测试",firstAddress,"invalid").Verify(false);throw new Exception("未识别过期密钥");}
            catch(InvalidLoginException ex){if(!ex.Message.Contains("API Key"))throw;}
            Console.WriteLine("通过 API 401 明确提示检查密钥");
            GptController.CheckKeyEdit(home,items[0].ReadSelected(fixture),items[1].ReadSelected(fixture));
            string original=null;
            for(int i=1;i<=2;i++)
            {
                var profile=items[i-1].ReadSelected(fixture);
                if(profile.Address!="http://127.0.0.1:"+number+"/a"+i || profile.PreferredModel!="gpt-5."+i)
                    throw new Exception("导入服务地址或首选模型有误");
                profile.Verify(i==2);
                ApiProfile.Selected=profile;
                var frame=new DispatcherFrame();
                var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(50)};
                timer.Tick+=(s,e)=>frame.Continue=false;
                string status=null;
                using(var session=new Conversation(Dispatcher.CurrentDispatcher,home,false,original,(a,b,c)=>{},
                    (busy,message)=>{if(!busy){status=message;frame.Continue=false;}},(a,b)=>null))
                {
                    timer.Start();
                    var receipt=session.Send(new object[]{new{type="text",text=i==1?"first-message-probe":"next-message",text_elements=new object[0]}},"gpt-unavailable","high","priority");
                    Dispatcher.PushFrame(frame);timer.Stop();
                    if(!receipt.IsCompleted || receipt.IsFaulted || status!="本轮已完成")throw new Exception("本地测试失败 "+status);
                    if(i==1)original=session.ThreadId;
                    else if(String.IsNullOrEmpty(original) || original!=session.ThreadId)throw new Exception("切换后未沿用原对话");
                    Console.WriteLine("通过 本地模拟接口 "+i+" 使用正确身份在原线程完成");
                }
            }
            ApiProfile.Selected=null;
            return 0;
        }
        static void VerifyAccountRecovery()
        {
            var a=new GptIdentity{ChatGpt=true,Id="a",Name="甲",UserId="1",SessionId="first",WorkspaceId="one"};
            var b=new GptIdentity{ChatGpt=true,Id="b",Name="乙",UserId="2",SessionId="second",WorkspaceId="two"};
            var c=ApiProfile.Create("测试接口","https://example.org/v1","unit-only").Identity();
            var people=new[]{b,a,c};
            var first=new GptSnapshot{Current=a,Accounts=people,SupportsSwitch=true};
            var second=new GptSnapshot{Current=b,Accounts=people,SupportsSwitch=true};
            int authorizationCount=0;
            Action authorize=()=>authorizationCount++;
            Assert(GptController.ValidateChat(()=>second,false,authorize)==second && authorizationCount==0,"有效账号直接切换，无需调用登录");
            try{GptController.ValidateChat(()=>{throw new IOException("网络失败");},false,authorize);}catch(IOException){}
            try{GptController.ValidateChat(()=>{throw new InvalidLoginException();},true,authorize);}catch(InvalidLoginException){}
            Assert(authorizationCount==0,"连接异常和自动切换无效账号均不触发网页登录");
            Assert(GptController.ValidateChat(()=>{if(authorizationCount==0)throw new InvalidLoginException();return first;},false,authorize)==first &&
                authorizationCount==1,"仅手动选择失效的 ChatGPT 账号时重新授权并核对身份");
            bool busy=false;
            using(var manager=new GptController(true,()=>busy))
            {
                var prefs=new Preferences();
                string notice=null;
                int changes=0;
                manager.Watch(null,prefs,()=>{},s=>notice=s);
                manager.SetPreview(first);
                Assert(!manager.AutoSwitch && manager.BackupFor("a",DateTime.UtcNow)==null,"默认不自动切换");
                manager.SetAutoSwitch(true);
                manager.MoveAccount(c,-1);manager.MoveAccount(c,-1);manager.MoveAccount(a,1);
                Assert(manager.OrderedAccounts().First()==a && manager.BackupFor("a",DateTime.UtcNow)==c,"当前账号固定首行，API 账号可调至备用首位");
                manager.MoveAccount(c,-2);
                if(manager.OrderedAccounts().First()!=a || manager.OrderedAccounts()[1]!=c)throw new Exception("拖动账号越过了当前账号");
                manager.MoveAccount(b,-1);
                if(prefs.GptBackups.Count!=3 || manager.BackupFor("a",DateTime.UtcNow)!=b || prefs.GptBackups.Contains("second"))
                    throw new Exception("没有按账号保存切换顺序");
                var actual=first;
                Action<string> sync=error=>{
                    var done=manager.PreviewSync(error,()=>Task.FromResult(actual),(old,next)=>{
                        changes++;
                        actual=next==b?second:first;
                    });
                    if(!done.IsCompleted)
                    {
                        var frame=new DispatcherFrame();
                        done.ContinueWith(t=>frame.Continue=false);
                        Dispatcher.PushFrame(frame);
                    }
                    done.GetAwaiter().GetResult();
                };
                foreach(string status in new[]{"429 usage limit","security verification","rate_limit_exceeded","503","quota exceeded","未登录","unauthorized 403","login expired, please complete MFA"})sync(status);
                Assert(changes==0,"不因额度耗尽、限流、风控、网络波动或普通退出轮换账号");
                first.Limits=new[]{new GptLimit{Remaining=0}};
                sync("login expired");
                Assert(changes==0,"已知套餐额度耗尽时不自动切换");
                first.Limits=new GptLimit[0];
                actual=second;
                sync("session expired");
                Assert(changes==0 && manager.Current==b && notice.Contains("同步") && manager.Version>0,"外部登录优先，原账号过期时不重复切换");
                busy=true;sync("refresh_token_revoked");busy=false;
                Assert(changes==0,"有活动对话时不自动切换");
                sync("refresh_token_revoked");
                Assert(changes==1 && manager.Current==a && notice.Contains("备用账号"),"登录失效时切换到预先选择的账号并回读提示"+(changes==1 && manager.Current==a?"":" "+changes+" "+manager.Message+" "+notice));
                sync("session expired");
                Assert(changes==1,"备用账号再次失效也不连续尝试");
                using(var restart=new GptController(true,()=>false))
                {
                    restart.Watch(null,prefs,()=>{},s=>notice=s);
                    restart.SetPreview(first);
                    Assert(restart.BackupFor("a",DateTime.UtcNow)==null && restart.BackupFor("a",DateTime.UtcNow.AddMinutes(11))==b,
                        "重启后继续遵守自动切换间隔，期满才允许使用预设备用账号");
                }
                actual=new GptSnapshot();
                sync(null);
                Assert(manager.Current==null && changes==1 && notice.Contains("退出"),"用户主动外部退出不触发自动登录");
                manager.SetPreview(first);actual=first;prefs.GptNextBackupUtcTicks=0;
                var tried=new List<string>();
                var fromApi=new GptSnapshot{Current=c,Accounts=people,SupportsSwitch=true};
                var attempt=manager.PreviewSync("invalid_api_key",()=>Task.FromResult(actual),(old,next)=>{
                    tried.Add(next.Id);
                    if(next==b)throw new InvalidLoginException();
                    actual=fromApi;
                });
                var pump=new DispatcherFrame();
                attempt.ContinueWith(t=>pump.Continue=false);Dispatcher.PushFrame(pump);
                attempt.GetAwaiter().GetResult();
                Assert(tried.SequenceEqual(new[]{b.Id,c.Id}) && manager.Current==c,"失效时按优先级跳过确定失效的授权，切换到 API 账号后停止");
                manager.ForgetRecord(b);
                Assert(!manager.OrderedAccounts().Contains(b) && manager.Current==c,"移除本机账号记录不退出当前账号");
                var api=c.Profile;
                var info=new System.Diagnostics.ProcessStartInfo("codex.exe","app-server"){UseShellExecute=false};
                api.Configure(info);
                Func<string,string,bool,bool> matches=(url,wire,sockets)=>api.Matches(new Dictionary<string,object>{
                    {"model_provider",api.ModelProvider},{"cli_auth_credentials_store","ephemeral"},
                    {"model_providers",new Dictionary<string,object>{{api.ModelProvider,new Dictionary<string,object>{
                        {"base_url",url},{"wire_api",wire},{"requires_openai_auth",true},{"supports_websockets",sockets}}}}}});
                Assert(!info.Arguments.Contains(api.Key) && info.Arguments.Contains(api.Address) &&
                    !info.EnvironmentVariables.ContainsKey("OPENAI_API_KEY") && info.Arguments.Contains("ephemeral") &&
                    matches(api.Address,"responses",false) && !matches(api.Address,"chat",true) && !matches(api.Address,"responses",true) && !matches("https://wrong.example","responses",false),
                    "独立进程先验证接口地址和临时存储，密钥不进入命令行与环境变量");
                foreach(var bad in new[]{"http://example.org/v1","https://user@host/v1","https://example.org/?token=value","https://example.org/v1/responses"})
                {
                    try{ApiProfile.Endpoint(bad);throw new Exception("危险的服务地址未拒绝");}catch(IOException){}
                }
                var vault=new ApiProfiles{Items=new List<ApiProfile>{api},Active=api.Id};
                var path=Path.Combine(Path.GetTempPath(),"api-"+Guid.NewGuid().ToString("N")+".bin");
                try
                {
                    vault.Save(path);
                    Assert(ApiProfiles.Load(path).Current.Key==api.Key && !File.ReadAllText(path).Contains(api.Key),"本机加密保存与恢复 API 账号");
                }
                finally{if(File.Exists(path))File.Delete(path);}
            }
        }
        internal static void ClickThumbnail(UIElement target)
        {
            Func<RoutedEvent,System.Windows.Input.MouseButtonEventArgs> make=ev=>
                new System.Windows.Input.MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,System.Windows.Input.MouseButton.Left){RoutedEvent=ev};
            var orphan=make(UIElement.MouseLeftButtonUpEvent);
            target.RaiseEvent(orphan);
            if(orphan.Handled)throw new Exception("只松开鼠标就重新打开了底层缩略图");
            target.RaiseEvent(make(UIElement.MouseLeftButtonDownEvent));
            target.RaiseEvent(make(UIElement.MouseLeftButtonUpEvent));
        }
        [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="GetWindowLongW")]
        static extern int WindowStyleBits(IntPtr window,int index);
        static void Assert(bool ok,string what)
        {
            if(!ok) throw new Exception("检查未通过：" + what);
            Console.WriteLine("通过 " + what);
        }
        internal static void CalendarAlignment(FrameworkElement host,string name,int size)
        {
            var button=host as Button??Visuals<Button>(host).Single(b=>b.Name=="PART_Button");
            var icon=Visuals<System.Windows.Shapes.Path>(button).Single();
            var label=Visuals<TextBlock>(button).First(t=>!String.IsNullOrWhiteSpace(t.Text));
            bool vertical=button.Name=="Planner";
            Func<FrameworkElement,double> center=e=>vertical?e.TranslatePoint(new Point(e.ActualWidth/2,0),button).X:
                e.TranslatePoint(new Point(0,e.ActualHeight/2),button).Y;
            double scale=VisualTreeHelper.GetDpi(button).DpiScaleY;
            double delta=Math.Abs(center(icon)-center(label))*scale;
            double fromButton=Math.Abs(center(icon)-(vertical?button.ActualWidth:button.ActualHeight)/2)*scale;
            Assert(icon.Stroke!=null && Math.Abs(icon.ActualHeight-size)*scale<=.6 && Math.Abs(icon.ActualWidth-size)*scale<=.6 &&
                fromButton<=1.01 && delta<=1.01,
                name+" 日历 "+icon.ActualWidth+" × "+icon.ActualHeight+"，距按钮和文字中心 "+fromButton.ToString("F1")+" / "+delta.ToString("F1")+" 像素");
        }

        internal static void Snapshot(Window w,string name)
        {
            var view=(FrameworkElement)w.Content;
            var size=new Size(w.Width,w.Height);
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
            double factor=name=="ImageFit" || name=="ImageTab" || name=="ImageGallery"?VisualTreeHelper.GetDpi(view).DpiScaleX:w.Width>800?1:2;
            var target=new RenderTargetBitmap((int)Math.Round(w.Width*factor),(int)Math.Round(w.Height*factor),96*factor,96*factor,PixelFormats.Pbgra32);
            target.Render(view);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(target));
            var snapshots=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots");
            Directory.CreateDirectory(snapshots);
            using(var stream=File.Create(Path.Combine(snapshots,name+".png")))png.Save(stream);
        }
        internal static void BadgeAlignment(Border tag,double divider=23)
        {
            foreach(double scale in new[]{1.0,1.25,1.5,2.0})
            {
                var image=RenderElement(tag,scale);
                int w=image.PixelWidth,h=image.PixelHeight;
                var pixels=new int[w*h];
                image.CopyPixels(pixels,4*w,0);
                Func<int,int,double> center=(start,end)=>{
                    // 125% 缩放时 18 像素高的标签末行只覆盖半个像素。按实际透明度还原前景色。
                    var ink=Enumerable.Range(0,h).Where(y=>Enumerable.Range(start,end-start).Any(x=>{
                        int pixel=pixels[y*w+x];
                        return ((pixel>>16)&255)*255<((uint)pixel>>24)*185;
                    })).ToArray();
                    return (ink.First()+ink.Last()+1-h)/2.0;
                };
                int split=(int)(divider*scale);
                double icon=center(0,split),text=center(split,w);
                if(Math.Abs(icon)>1 || Math.Abs(text)>1 || Math.Abs(icon-text)>1)
                    throw new Exception("标签未居中 "+tag.ToolTip+" "+scale+" 图标 "+icon+" 文字 "+text);
            }
        }
        static RenderTargetBitmap RenderElement(FrameworkElement view,double scale)
        {
            view.UpdateLayout();
            var target=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth*scale),(int)Math.Ceiling(view.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
            var visual=new DrawingVisual();
            var rect=new Rect(0,0,view.ActualWidth,view.ActualHeight);
            using(var drawing=visual.RenderOpen())
            {
                drawing.DrawRectangle(Brushes.White,null,rect);
                var location=VisualTreeHelper.GetOffset(view);
                drawing.DrawRectangle(new VisualBrush(view){ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect(location.X,location.Y,view.ActualWidth,view.ActualHeight)},null,rect);
            }
            target.Render(visual);
            return target;
        }
        internal static void CaptureElement(FrameworkElement view,string name,double scale=1.5)
        {
            var target=RenderElement(view,scale);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(target));
            var snapshots=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots");
            Directory.CreateDirectory(snapshots);
            using(var stream=File.Create(Path.Combine(snapshots,name+".png")))png.Save(stream);
        }

        internal static void CheckDrag(Window window,UserControl host,string id)
        {
            var grip=(GridSplitter)host.FindName(id);
            var cols=((Grid)grip.Parent).ColumnDefinitions;
            var left=cols[0].Width;var right=cols[2].Width;
            var root=(FrameworkElement)window.Content;
            Action layout=()=>{
                var size=new Size(window.Width,window.Height);
                root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
            };
            layout();
            Assert(!grip.ShowsPreview,id+" 默认实时显示布局");
            foreach(bool preview in new[]{false,true})
            {
                grip.ShowsPreview=preview;layout();
                var start=cols[0].ActualWidth;
                int changes=0;
                grip.RaiseEvent(new DragStartedEventArgs(0,0){RoutedEvent=Thumb.DragStartedEvent});
                var clock=System.Diagnostics.Stopwatch.StartNew();
                for(int i=1;i<=30;i++)
                {
                    grip.RaiseEvent(new DragDeltaEventArgs(preview?i*2:2,0){RoutedEvent=Thumb.DragDeltaEvent});
                    layout();
                    if(Math.Abs(cols[0].ActualWidth-start)>0.5)changes++;
                }
                clock.Stop();
                grip.RaiseEvent(new DragCompletedEventArgs(60,0,false){RoutedEvent=Thumb.DragCompletedEvent});
                layout();
                var drift=cols[0].ActualWidth-start;
                Console.WriteLine("分区测试 "+id+" 预览 "+preview+" 宽度变化次数 "+changes+" 位移 "+drift+" 毫秒 "+clock.ElapsedMilliseconds);
                if(!preview)Assert(changes==30 && Math.Abs(drift-60)<2,id+" 拖动过程实时改变分区宽度");
                cols[0].Width=left;cols[2].Width=right;layout();
            }
            grip.ClearValue(GridSplitter.ShowsPreviewProperty);
            if(id=="SideDivider")
            {
                grip.RaiseEvent(new DragStartedEventArgs(0,0){RoutedEvent=Thumb.DragStartedEvent});
                grip.RaiseEvent(new DragDeltaEventArgs(2000,0){RoutedEvent=Thumb.DragDeltaEvent});
                grip.RaiseEvent(new DragCompletedEventArgs(2000,0,false){RoutedEvent=Thumb.DragCompletedEvent});
                layout();
                Assert(cols[0].ActualWidth>600 && cols[2].ActualWidth>=cols[2].MinWidth-1 &&
                    Math.Abs(cols[0].ActualWidth-cols[0].MaxWidth)<2,"侧栏可拖至 "+cols[0].ActualWidth+"，保留主区 "+cols[2].ActualWidth);
                Snapshot(window,"WideSidebar");
                grip.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                    {RoutedEvent=Control.MouseDoubleClickEvent});
                layout();
                Assert(Math.Abs(cols[0].ActualWidth-296)<1,"双击侧栏分隔线恢复 296 默认宽度");
                cols[0].Width=left;cols[2].Width=right;layout();
            }
        }
        static void CheckLabelStyles(JiraBoard ui)
        {
            var template=(DataTemplate)ui.Root.FindResource("StatusTemplate");
            foreach(string status in new[]{"待办","关闭","处理中","待验证","已解决"})
            {
                var host=new ContentPresenter{Content=status,ContentTemplate=template};
                host.ApplyTemplate();
                host.Measure(new Size(180,40));
                var badge=(Border)template.FindName("Badge",host);
                string color=status=="待办"?"#FF4A6785":status=="关闭"?"#FF14892C":"#FFFFD351";
                Assert(badge.Background.ToString()==color,"工单状态配色 "+status);
            }
            var all=(Button)ui.Root.FindName("AllActivity");
            var line=(Border)all.Template.FindName("Line",all);
            var title=(ContentPresenter)all.Template.FindName("Caption",all);
            Assert(line.Background.ToString()=="#FF0052CC" && Math.Abs(line.ActualWidth-title.ActualWidth)<1 && line.ActualWidth>0,"页签下划线与选中文字同宽");
        }

        // 模拟没有同步上下文的启动阶段，分别覆盖读取失败和恢复后的首次绘制。
        static void CheckStartup()
        {
            new Application();
            Conversation.WithoutClient=true;
            Assert(!Conversation.Desktop,"未安装桌面客户端时关闭跳转");
            var panel=new Panel();
            var text=(TextBlock)panel.Window.FindName("Sync");
            string home=Environment.GetEnvironmentVariable("CODEX_HOME");
            foreach(bool missing in new[]{true,false})
            {
                Environment.SetEnvironmentVariable("CODEX_HOME",missing ? Path.Combine(home,"missing") : home);
                text.Text="";
                var frame=new DispatcherFrame();
                var deadline=DateTime.UtcNow.AddSeconds(5);
                var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(25) };
                timer.Tick+=(s,e)=>{ if(text.Text!="" || DateTime.UtcNow>=deadline) frame.Continue=false; };
                timer.Start();
                System.Threading.SynchronizationContext.SetSynchronizationContext(null);
                panel.Refresh();
                Dispatcher.PushFrame(frame);
                timer.Stop();
                Assert(text.Text.StartsWith(missing ? "本地会话库未连接" : "每 3"),missing ? "首次读取失败时安全更新界面" : "恢复后在窗口线程刷新列表");
            }
        }

        static string ReadDoc(JiraBoard ui,string name)
        {
            var doc=((RichTextBox)ui.Root.FindName(name)).Document;
            return new System.Windows.Documents.TextRange(doc.ContentStart,doc.ContentEnd).Text;
        }
        static void Click(JiraBoard ui,string id)
        {
            ((Button)ui.Root.FindName(id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static async System.Threading.Tasks.Task WaitJob(JiraBoard ui)
        {
            for(int i=0;i<200 && ui.Busy;i++)await System.Threading.Tasks.Task.Delay(25);
            Assert(!ui.Busy,"界面操作完成");
        }
        // 只在临时测试库、回环模拟 Jira 中走界面提交路径，并检查取消时没有请求。
        internal static IEnumerable<T> Visuals<T>(DependencyObject node) where T:DependencyObject
        {
            for(int index=0;index<VisualTreeHelper.GetChildrenCount(node);index++)
            {
                var child=VisualTreeHelper.GetChild(node,index);
                if(child is T)yield return (T)child;
                foreach(var nested in Visuals<T>(child))yield return nested;
            }
        }
        static int TestPickers()
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var frame=new DispatcherFrame();
            int code=1;
            app.Dispatcher.BeginInvoke(new Action(async()=>{
                try{await CheckPickers();code=0;}
                catch(Exception ex){Console.WriteLine(ex);}
                finally{frame.Continue=false;}
            }));
            Dispatcher.PushFrame(frame);
            return code;
        }
        static async System.Threading.Tasks.Task CheckPickers()
        {
            ImePlacement.Install();
            UserControl source;
            using(var stream=typeof(JiraBoard).Assembly.GetManifestResourceStream("JiraBoard.xaml"))
                source=(UserControl)System.Windows.Markup.XamlReader.Load(stream);
            var bar=(Grid)source.FindName("BasicBar");
            bar.Width=1060;
            ((StackPanel)bar.Parent).Children.Remove(bar);
            var row=new StackPanel();
            row.Resources=source.Resources;
            row.Children.Add(bar);
            var choices=new List<ComboBox>();
            var multi=new Dictionary<ComboBox,JiraMultiSelect>();
            foreach(string name in new[]{"FilterProject","FilterType","FilterStatus","FilterUser","Resolution","PresetRepo","PresetBase","JiraCode"})
            {
                var box=(ComboBox)source.FindName(name)??JiraBoard.PresetChoice(name);
                if(!bar.IsAncestorOf(box))
                {
                    if(box.Parent!=null)((System.Windows.Controls.Panel)box.Parent).Children.Remove(box);
                    box.DisplayMemberPath="";
                    box.Width=210;row.Children.Add(box);
                }
                if(name.StartsWith("Filter") || name=="Resolution")
                {
                    var menu=new JiraMultiSelect(box,name.Replace("Filter",""),name,()=>null);
                    menu.Page(new[]{new FilterOption("1","main"),new FilterOption("2","开发"),new FilterOption("3","测试")});
                    multi[box]=menu;
                }
                else
                {
                    new SearchPicker(box);
                    box.Items.Add("main");box.Items.Add("feature/开发");box.Items.Add("release/测试");
                    if(!box.IsEditable)box.SelectedIndex=0;
                }
                choices.Add(box);
            }
            var window=new Window{Content=row,ShowActivated=false,ShowInTaskbar=false,Left=-20000,Top=-20000,
                WindowStyle=WindowStyle.None,Width=1080,Height=420};
            Func<FrameworkElement,Point> middle=c=>c.TranslatePoint(new Point(c.ActualWidth/2,c.ActualHeight/2),window);
            Func<ComboBox,TextBox> field=c=>(TextBox)c.Template.FindName(c.IsEditable?"PART_EditableTextBox":"SearchTerm",c);
            try
            {
                window.Show();window.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                foreach(var c in choices)
                {
                    var popup=(Popup)c.Template.FindName("PART_Popup",c);
                    popup.Child.Opacity=0;
                }
                ComboBox prior=null;
                foreach(var box in choices.Concat(new[]{choices[0]}))
                {
                    if(prior==null)
                    {
                        var target=(UIElement)window.InputHitTest(middle(box));
                        target.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                            {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseDownEvent});
                    }
                    else Assert(SearchPicker.Transfer(prior,window,middle(box)) && !prior.IsDropDownOpen,"单击切换 "+prior.Name+" → "+box.Name);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var text=field(box);
                    Assert(box.IsDropDownOpen && text.IsKeyboardFocused,"展开并聚焦 "+box.Name+" "+box.IsDropDownOpen+" / "+text.IsKeyboardFocused);
                    Action hitBox=()=>((UIElement)window.InputHitTest(middle(box))).RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                        {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseDownEvent});
                    hitBox();
                    Assert(!box.IsDropDownOpen,"再次点击框体收起 "+box.Name);
                    hitBox();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    text=field(box);
                    Assert(box.IsDropDownOpen && text.IsKeyboardFocused,"再次打开可直接搜索 "+box.Name);
                    CheckImeAnchor(window,text,box.Name);
                    if(multi.ContainsKey(box))
                    {
                        var hint=(TextBlock)box.Template.FindName("Hint",box);
                        var icon=(FrameworkElement)box.Template.FindName("Lens",box);
                        var start=hint.TranslatePoint(new Point(0,hint.ActualHeight/2),text);
                        var end=icon.TranslatePoint(new Point(0,icon.ActualHeight/2),text);
                        Assert(Math.Abs(start.Y-text.ActualHeight/2)<2 && Math.Abs(end.Y-start.Y)<2 && end.X>text.ActualWidth-30 && start.X+hint.ActualWidth<end.X,"搜索图标、占位字与输入区居中 "+box.Name);
                        var list=(StackPanel)box.Template.FindName("Choices",box);
                        Action click=()=>{
                            var choice=(CheckBox)list.Children[0];choice.IsChecked=true;
                            choice.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                        };
                        text.Text="开发";Assert(list.Children.Count==1,"中文筛选 "+box.Name);click();
                        text.Text="xyz";Assert(list.Children.Count==0,"无匹配项 "+box.Name);
                        text.Text="测试";click();text.Clear();
                        Assert(box.IsDropDownOpen && multi[box].Values.SequenceEqual(new[]{"2","3"}) && list.Children.Count==3,"搜索和连续勾选 "+box.Name+" "+box.IsDropDownOpen+" "+String.Join(",",multi[box].Values)+" "+list.Children.Count);
                        var caption=(TextBlock)box.Template.FindName("Value",box);
                        Assert(caption.Text.EndsWith("开发, 测试") && caption.TextTrimming==TextTrimming.CharacterEllipsis,"并列显示多选名称并按可用宽度省略 "+box.Name);
                        ((Button)box.Template.FindName("Reset",box)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert(multi[box].Values.Length==0 && box.IsDropDownOpen,"清空选择 "+box.Name);
                    }
                    else
                    {
                        text.Text="开发";
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Func<int,Visibility> visible=i=>((ComboBoxItem)box.ItemContainerGenerator.ContainerFromIndex(i)).Visibility;
                        Assert(visible(0)==Visibility.Collapsed && visible(1)==Visibility.Visible && visible(2)==Visibility.Collapsed,"中文即时筛选 "+box.Name);
                        text.Text="xyz";
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Assert(((TextBlock)box.Template.FindName("NoMatches",box)).Visibility==Visibility.Visible,"无匹配提示 "+box.Name);
                        text.Clear();
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Assert(visible(0)==Visibility.Visible && visible(2)==Visibility.Visible && (box.IsEditable || box.SelectedIndex==0),"清空恢复选项，不改变既有预设 "+box.Name);
                    }
                    prior=box;
                }
                var keyword=(TextBox)source.FindName("FilterText");
                Assert(SearchPicker.Transfer(prior,window,middle(keyword)) && keyword.IsKeyboardFocused && !prior.IsDropDownOpen,"从下拉框单击切到普通文本框");
                choices[2].IsDropDownOpen=true;
                Assert(SearchPicker.Transfer(choices[2],window,new Point(20,400)) && !choices[2].IsDropDownOpen,"单击空白处收起多选菜单");
                var repo=choices[5];
                Action<System.Windows.Input.Key> key=k=>field(repo).RaiseEvent(new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(repo),0,k)
                    {RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});
                foreach(double x in new[]{12.0,repo.ActualWidth/2,repo.ActualWidth-12})
                {
                    var hit=(UIElement)window.InputHitTest(repo.TranslatePoint(new Point(x,repo.ActualHeight/2),window));
                    hit.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                        {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseDownEvent});
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert(repo.IsDropDownOpen && field(repo).IsKeyboardFocused && repo.IsMouseCaptured,"单击文字、空白和箭头均可输入 "+x);
                    field(repo).Text="开发";
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    key(System.Windows.Input.Key.Escape);
                    Assert(!repo.IsDropDownOpen && repo.SelectedIndex==0,"Esc 取消筛选且保留选择");
                }
                repo.IsDropDownOpen=true;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                key(System.Windows.Input.Key.Down);key(System.Windows.Input.Key.Enter);
                Assert(!repo.IsDropDownOpen && repo.SelectedIndex==1,"方向键和回车切换本地项目");
                var date=(DatePicker)source.FindName("PlanDate");
                ((DockPanel)date.Parent).Children.Remove(date);
                date.SelectedDate=DateTime.Today;
                row.Children.Add(date);
                window.UpdateLayout();
                var trigger=(Button)date.Template.FindName("PART_Button",date);
                CalendarAlignment(trigger,"日期选择器",14);
                trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var datePopup=(System.Windows.Controls.Primitives.Popup)date.Template.FindName("PART_Popup",date);
                Assert(datePopup.IsOpen && datePopup.Child is System.Windows.Controls.Calendar,"计划日期整块可点击，弹出日历");
                ((System.Windows.Controls.Calendar)datePopup.Child).SelectedDate=DateTime.Today.AddDays(2);
                date.IsDropDownOpen=false;
                Assert(date.SelectedDate==DateTime.Today.AddDays(2),"选择日历日期后用于新任务");
                var sidebar=(TextBox)source.FindName("Search");
                var searchRow=(Grid)sidebar.Parent;
                ((System.Windows.Controls.Panel)searchRow.Parent).Children.Remove(searchRow);
                searchRow.Visibility=Visibility.Visible;
                row.Children.Add(searchRow);
                window.UpdateLayout();
                sidebar.Focus();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                CheckImeAnchor(window,sidebar,"侧栏搜索");
                sidebar.Text="查找任务";sidebar.CaretIndex=2;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                CheckImeAnchor(window,sidebar,"侧栏文字中间");
            }
            finally{window.Close();}
        }
        static void CheckImeAnchor(Window window,TextBox text,string field)
        {
            var handle=new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var pos=ImePlacement.Anchor(text,handle);
            var expected=text.PointToScreen(new Point())-window.PointToScreen(new Point());
            var dpi=VisualTreeHelper.GetDpi(text);
            Assert(text.IsKeyboardFocused && !pos.IsEmpty && pos.Height>0 && pos.X>=expected.X-1 && pos.Y>=expected.Y-1 &&
                pos.X<=expected.X+text.ActualWidth*dpi.DpiScaleX+1 && pos.Bottom<=expected.Y+text.ActualHeight*dpi.DpiScaleY+2,
                field+" 输入法光标位于输入区域 "+pos);
        }
        static async System.Threading.Tasks.Task CheckPager(Panel panel,JiraBoard ui)
        {
            Click(ui,"TableView");
            var table=(ListView)ui.Root.FindName("IssueTable");
            var grid=(GridView)table.View;
            var size=(ComboBox)ui.Root.FindName("RowsPerPage");
            var progress=(Border)ui.Root.FindName("ProgressToast");
            var title=(TextBlock)ui.Root.FindName("PageTitle");
            var status=(Border)ui.Root.FindName("StatusStrip");
            var handle=new System.Windows.Interop.WindowInteropHelper(panel.Window).EnsureHandle();
            Assert((WindowStyleBits(handle,-16)&0x20000)!=0,"主窗口原生样式包含 WS_MINIMIZEBOX");
            Assert(grid.Columns[0].Header.ToString()=="AI 工作流" && grid.AllowsColumnReorder,"AI 首列及表头拖动");
            ui.CheckSortMarks(table);
            Snapshot(panel.Window,"ListHeader");
            var root=(FrameworkElement)panel.Window.Content;
            var shot=new RenderTargetBitmap((int)panel.Window.Width,(int)panel.Window.Height,96,96,PixelFormats.Pbgra32);
            shot.Render(root);
            var corner=table.TranslatePoint(new Point(),root)+VisualTreeHelper.GetOffset(root);
            var scan=new int[(int)table.ActualWidth-12];
            foreach(int y in new[]{4,8,30,35})
            {
                shot.CopyPixels(new Int32Rect((int)corner.X+6,(int)corner.Y+y,scan.Length,1),scan,scan.Length*4,0);
                Assert(scan.All(pixel=>pixel==unchecked((int)0xfff1f5fa)),"表头跨列底色连续，无白线 "+y+" "+String.Join(",",scan.Distinct().Take(3).Select(x=>x.ToString("X8"))));
            }
            var grips=Visuals<System.Windows.Controls.Primitives.Thumb>(table).Where(x=>x.Name=="PART_HeaderGripper").ToList();
            Assert(grips.Count>=grid.Columns.Count && grips.All(x=>x.Width==12 && x.ForceCursor),"所有列统一调整光标与 12 像素热区 "+grips.Count);
            foreach(var grip in grips)
            {
                var query=new System.Windows.Input.QueryCursorEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0){RoutedEvent=System.Windows.Input.Mouse.QueryCursorEvent};
                grip.RaiseEvent(query);
                Assert(query.Cursor==System.Windows.Input.Cursors.SizeWE,"分隔线光标 "+query.Cursor);
            }
            var summary=Visuals<Button>(table).First(x=>x.Name=="IssueSummary");
            Assert(summary.ActualWidth<grid.Columns.First(c=>(c.Header as GridViewColumnHeader)!=null && ((GridViewColumnHeader)c.Header).Tag.ToString()=="概要").ActualWidth,"只有概要文字可点击，热区不填满整列");
            var summaryText=(TextBlock)summary.Template.FindName("SummaryText",summary);
            string oldSummary=(string)summary.Content;
            summary.Content=String.Concat(Enumerable.Repeat("超长概要包含中英文和数字 Demo123，",60));
            panel.Window.UpdateLayout();
            Assert(summaryText.TextWrapping==TextWrapping.Wrap && summaryText.TextTrimming==TextTrimming.CharacterEllipsis &&
                Math.Abs(summaryText.ActualHeight-80)<1 && summaryText.LineHeight==20,"超长概要自动换行，第四行末尾省略");
            Check.Snapshot(panel.Window,"WrappedSummary");
            summary.Content=oldSummary;panel.Window.UpdateLayout();
            size.SelectedItem=10;await WaitJob(ui);
            var priorSize=new Rect(0,0,panel.Window.Width,panel.Window.Height);
            panel.Resize(new Rect(0,0,1160,545));Snapshot(panel.Window,"IssueShort");
            var gridScroll=Visuals<ScrollViewer>(table).First();
            var vertical=(ScrollBar)gridScroll.Template.FindName("PART_VerticalScrollBar",gridScroll);
            var horizontal=(ScrollBar)gridScroll.Template.FindName("PART_HorizontalScrollBar",gridScroll);
            CaptureElement((FrameworkElement)table.Parent,"JiraListScroll",1.25);
            JiraBoard.CheckColumnScroll(table);
            Assert(vertical.IsVisible && horizontal.IsVisible && vertical.TranslatePoint(new Point(),table).Y>=36 &&
                Math.Abs(Visuals<Border>(vertical).Single(b=>b.Name=="Rail").ActualWidth-5)<.6 &&
                Math.Abs(Visuals<Border>(horizontal).Single(b=>b.Name=="Rail").ActualHeight-5)<.6 &&
                Math.Abs(vertical.ActualWidth-horizontal.ActualHeight)<.1,"Jira 纵向滚动条从表头下方开始，两轴轨道同宽 "+vertical.TranslatePoint(new Point(),table)+" "+vertical.ActualWidth+"/"+horizontal.ActualHeight);
            panel.Resize(priorSize);
            Snapshot(panel.Window,"PaginationNew");
            Assert(table.Items.Count==10,"在多行分页中检查选中样式");
            JiraBoard.CheckRowMove(table);
            table.SelectedIndex=1;
            Snapshot(panel.Window,"SelectedRow");
            var before=(ListViewItem)table.ItemContainerGenerator.ContainerFromIndex(0);
            var chosen=(ListViewItem)table.ItemContainerGenerator.ContainerFromIndex(1);
            var mark=(Border)chosen.Template.FindName("SelectionMark",chosen);
            double gap=VisualTreeHelper.GetOffset(chosen).Y-VisualTreeHelper.GetOffset(before).Y-before.ActualHeight;
            Assert(Math.Abs(gap)<.01 && chosen.Padding.Top==0 && chosen.Padding.Bottom==0,"相邻数据行无额外间距，间隙 "+gap+"，内边距 "+chosen.Padding);
            Assert(chosen.Background.ToString()=="#FFDEEBFF" && mark.Visibility==Visibility.Visible && before.Background.ToString()=="#FFFFFFFF","仅选中行有浅蓝底色与蓝色标记");
            Assert(((DockPanel)ui.Root.FindName("Results")).Visibility==Visibility.Visible,"选择普通单元格保留列表");
            var data=table.ItemsSource;
            foreach(bool retry in new[]{false,true})
            {
                Click(ui,"TableNext");
                bool interactive=ui.Root.IsEnabled && ui.Root.IsHitTestVisible && data==table.ItemsSource && ((Border)ui.Root.FindName("PageLoading")).Visibility==Visibility.Visible &&
                    !((Border)ui.Root.FindName("PageLoading")).IsHitTestVisible && status==null;
                Snapshot(panel.Window,"ListRefresh");
                await WaitJob(ui);
                var toast=(Grid)ui.Root.FindName("ErrorToast");
                Snapshot(panel.Window,"PageError");
                Assert(interactive && toast.Visibility==Visibility.Visible && !InlinePrompt.Active &&
                    ((TextBlock)ui.Root.FindName("NoticeSummary")).Text.Contains("503") && title.Text.StartsWith("1–10") &&
                    data==table.ItemsSource && progress.Visibility==Visibility.Collapsed &&
                    ((Border)ui.Root.FindName("PageLoading")).Visibility==Visibility.Collapsed,"列表局部刷新且不锁工作台，右下角显示 HTTP 503 并保留原页");
                Click(ui,retry?"ToastRetry":"DismissToast");
                await WaitJob(ui);
                Assert(title.Text.StartsWith(retry?"11–20":"1–10") && progress.Visibility==Visibility.Collapsed,retry?"重试跳转到原目标页":"取消仍在原页");
            }
            await ui.CheckQueryNotice();
            var filterQuery=(TextBox)ui.Root.FindName("FilterText");
            var filters=(ComboBox)ui.Root.FindName("FilterList");
            var priorFilter=filters.SelectedItem;
            string priorQuery=filterQuery.Text;
            int priorIndex=table.SelectedIndex;
            filterQuery.Text="保留尚未提交的筛选词";
            table.SelectedIndex=2;
            Click(ui,"Conversations");Click(ui,"Mine");Click(ui,"TableView");
            Assert(title.Text.StartsWith("21–30") && (int)size.SelectedItem==10 && filters.SelectedItem==priorFilter &&
                filterQuery.Text=="保留尚未提交的筛选词" && table.SelectedIndex==2 && !ui.Busy,
                "从会话和 Jira 筛选返回工单时保留第三页、每页数量、选中行和查询条件");
            filterQuery.Text=priorQuery;
            table.SelectedIndex=priorIndex;
            size.SelectedItem=50;await WaitJob(ui);
            Snapshot(panel.Window,"ResultsAfterRetry");
            summary=Visuals<Button>(table).First(x=>x.Name=="IssueSummary");
            summary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitJob(ui);
            Assert(((DockPanel)ui.Root.FindName("Results")).Visibility==Visibility.Collapsed,"单击概要文字打开工单");
            Click(ui,"ReturnResults");
            Assert(table.SelectedIndex==0,"返回列表时仍选中刚查看的工单");
            Click(ui,"BackToIssue");
        }
        static async System.Threading.Tasks.Task MockEdits(Panel panel,JiraBoard ui)
        {
            await ui.CheckRelations(panel);
            await CheckPager(panel,ui);
            await ui.CheckSavedFilter(panel);
            await ui.CheckPlanPicker(panel);
            await ui.CheckFieldChoices(panel);
            if(panel.Window.IsVisible)
            {
                var host=(ContentControl)ui.Root.FindName("ChatHost");
                var previous=host.Content;
                var test=new ChatView(folder:Directory.GetCurrentDirectory());
                host.Content=test.Root;
                try{ChatView.CheckNewPermissions();await test.CheckPictures(panel);await test.CheckComposer(panel.Window,Snapshot);}
                finally{test.Dispose();host.Content=previous;}
                Click(ui,"TableView");
                var size=(ComboBox)ui.Root.FindName("RowsPerPage");
                var links=(StackPanel)ui.Root.FindName("PageLinks");
                size.SelectedItem=10;await WaitJob(ui);
                Assert(links.Children.Count==5 && ((ListView)ui.Root.FindName("IssueTable")).Items.Count==10,"Jira 每页数量提交到服务器");
                ((Button)links.Children[4]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await WaitJob(ui);
                Assert(((TextBlock)ui.Root.FindName("PageTitle")).Text.StartsWith("41–50"),"直接跳到第 5 页");
                Snapshot(panel.Window,"Pagination");
                Click(ui,"TablePrev");await WaitJob(ui);
                Assert(((TextBlock)ui.Root.FindName("PageTitle")).Text.StartsWith("31–40"),"跳页后上一页");
                size.SelectedItem=50;await WaitJob(ui);
                Click(ui,"BackToIssue");
                var picker=(ComboBox)ui.Root.FindName("Base");
                // 返回工单后会异步读取本地分支，必须等分支和弹层的可视项就绪再验证过滤行为。
                for(int i=0;i<200 && (!picker.Items.Contains("customer-b") || !picker.Items.Contains("main"));i++)
                    await System.Threading.Tasks.Task.Delay(25);
                Assert(picker.Items.Contains("customer-b") && picker.Items.Contains("main"),"已读取测试仓库的本地分支");
                if(panel.Window.IsVisible && !panel.Window.IsActive)panel.Window.Activate();
                ui.SampleRemote();
                picker.IsDropDownOpen=true;
                for(int i=0;i<80 && picker.ItemContainerGenerator.ContainerFromItem("customer-b")==null;i++)
                    await System.Threading.Tasks.Task.Delay(25);
                Assert(picker.IsDropDownOpen && picker.ItemContainerGenerator.ContainerFromItem("main")!=null &&
                    picker.ItemContainerGenerator.ContainerFromItem("customer-b")!=null,"分支选项生成完成");
                var find=(TextBox)picker.Template.FindName("SearchTerm",picker);
                CaptureElement((Border)picker.Template.FindName("Panel",picker),"BranchMenu",1.25);
                var was=picker.SelectedItem;
                find.Focus();find.Text="stom";
                await System.Threading.Tasks.Task.Delay(120);
                Func<string,bool> shown=name=>{var item=picker.ItemContainerGenerator.ContainerFromItem(name) as ComboBoxItem;return item!=null && item.IsVisible;};
                CaptureElement((Border)picker.Template.FindName("Panel",picker),"BranchFiltered",1.25);
                Assert(shown("customer-b") && !shown("main") && Object.Equals(was,picker.SelectedItem),"分支模糊搜索即时过滤，不改已选项 "+find.Text+" / "+picker.IsDropDownOpen+" / "+was+" → "+picker.SelectedItem+" / "+shown("customer-b")+" / "+shown("main")+" / "+picker.Items.Count);
                find.Clear();await System.Threading.Tasks.Task.Delay(100);
                Assert(shown("main") && SearchPicker.Match("User-Interface Demo","uif de"),"清除搜索恢复全部，支持多关键词");
                var toggle=(CheckBox)picker.Template.FindName("RemoteChoice",picker);
                Assert(toggle.IsVisible && !picker.Items.Cast<object>().Contains("remotes/origin/visible-test"),"默认只看本地分支 "+toggle.IsVisible+" / "+picker.IsDropDownOpen+" / "+picker.IsEnabled+" / "+picker.Items.Count+" / "+toggle.IsChecked);
                var loading=(Control)picker.Template.FindName("BranchLoading",picker);
                Action<bool> changeRemote=value=>{toggle.IsChecked=value;toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
                changeRemote(true);
                Assert(loading.IsVisible && toggle.IsEnabled && toggle.IsChecked==true && find.IsEnabled,"勾选立即生效，仅分支结果区显示加载动画");
                for(int i=0;i<100 && loading.IsVisible;i++)await System.Threading.Tasks.Task.Delay(20);
                Assert(!loading.IsVisible && picker.Items.Contains("remotes/origin/visible-test") && picker.Items.Count>4000 && Object.Equals(picker.SelectedItem,was) && picker.IsDropDownOpen,"勾选显示远程分支，保留原选择");
                var menuPanel=(Border)picker.Template.FindName("Panel",picker);
                int rendered=Visuals<ComboBoxItem>(menuPanel).Count();
                Assert(rendered>0 && rendered<80,"四千条远程分支只创建可见行及缓冲行 "+rendered);
                var results=(ScrollViewer)picker.Template.FindName("ResultScroll",picker);
                find.Focus();results.ScrollToVerticalOffset(160);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                // 先确保测试窗口已获得键盘焦点，再判断悬停是否抢走焦点。
                for(int i=0;i<20 && !find.IsKeyboardFocused;i++)
                {
                    System.Windows.Input.Keyboard.Focus(find);
                    await System.Threading.Tasks.Task.Delay(50);
                }
                Assert(find.IsKeyboardFocused,"悬停前远程分支搜索框已获得键盘焦点");
                double top=results.VerticalOffset;
                var edge=(ComboBoxItem)picker.ItemContainerGenerator.ContainerFromIndex((int)(top+results.ViewportHeight));
                Assert(top>0 && edge!=null,"滚动到分支列表中部，末行部分可见");
                // WPF 只响应相对位置变化后的悬停。移动测试控件一像素，避免移动系统鼠标。
                var previousTransform=picker.RenderTransform;
                try
                {
                    picker.RenderTransform=new TranslateTransform(0,1);picker.UpdateLayout();
                    edge.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseEnterEvent});
                }
                finally{picker.RenderTransform=previousTransform;}
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert(edge.IsHighlighted && find.IsKeyboardFocused && results.VerticalOffset==top && Object.Equals(picker.SelectedItem,was),
                    "悬停半露的分支行只高亮，滚动位置、搜索焦点和当前分支不变 "+edge.IsHighlighted+"/"+find.IsKeyboardFocused+"/"+top+"→"+results.VerticalOffset+"/"+Object.Equals(picker.SelectedItem,was));
                find.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(find),Environment.TickCount,Key.Down){RoutedEvent=UIElement.PreviewKeyDownEvent});
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert(results.VerticalOffset<top && Object.Equals(picker.SelectedItem,was),"方向键仍可定位屏幕外分支，确认前不切换");
                find.Focus();find.Text="visible-test";
                for(int i=0;i<40 && !shown("remotes/origin/visible-test");i++)await System.Threading.Tasks.Task.Delay(50);
                Assert(shown("remotes/origin/visible-test") && Object.Equals(picker.SelectedItem,was),"远程分支搜索可直接定位列表外的匹配项");
                changeRemote(false);changeRemote(true);changeRemote(false);
                for(int i=0;i<100 && loading.IsVisible;i++)await System.Threading.Tasks.Task.Delay(20);
                Assert(!loading.IsVisible && find.Text=="visible-test" && Object.Equals(picker.SelectedItem,was) && !picker.Items.Contains("remotes/origin/visible-test"),"快速重复切换以最后一次为准，保留搜索词和分支");
                picker.IsDropDownOpen=false;
                for(int i=0;i<60 && !picker.Items.Contains("main");i++)await System.Threading.Tasks.Task.Delay(20);
                Assert(picker.Items.Contains("main") && !picker.Items.Contains("remotes/origin/visible-test"),"取消勾选隐藏远程分支 "+picker.Items.Count+" / "+picker.IsDropDownOpen+" / "+find.Text);
            }
            Click(ui,"ChangeBody");await WaitJob(ui);
            ui.AddDescription();Snapshot(panel.Window,"DescriptionEditor");
            Click(ui,"ReviewEdit");await WaitJob(ui);
            Assert(!InlinePrompt.Active && ui.Root.FindName("StatusStrip")==null,"富文本原位修改保留图片表格，直接提交一次");
            Click(ui,"Comment");
            ui.RemarkSample="模拟备注";
            foreach(string action in new[]{"Dismiss","Confirm","Move","Assign","AssignAuto","AssignNone","Edit"})
            {
                if(action=="Move")
                {
                    var menu=((Button)ui.Root.FindName("Move")).ContextMenu;
                    var quick=((WrapPanel)ui.Root.FindName("ActionRow")).Children.OfType<Button>().Where(x=>x.Tag is Choice).ToList();
                    Assert(menu!=null && menu.Items.Count==3 && quick.Count==2,"两个快捷流转和工作流下拉菜单");
                    if(panel.Window.IsVisible)
                    {
                        panel.Window.UpdateLayout();
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Click(ui,"Move");
                        await System.Threading.Tasks.Task.Delay(150);
                        Assert(menu.IsOpen && menu.ActualHeight>75 && menu.ActualWidth>=160,"工作流下拉在真实窗口完整展开 "+
                            menu.IsOpen+" "+menu.ActualWidth+"×"+menu.ActualHeight+" 按钮可见 "+((Button)ui.Root.FindName("Move")).IsVisible);
                    }
                    var move=menu.Items.OfType<MenuItem>().Single(x=>((Choice)x.Tag).Id=="22");
                    move.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await WaitJob(ui);
                    var fields=(StackPanel)ui.Root.FindName("ExtraFields");
                    fields.Children.OfType<ComboBox>().Single().SelectedIndex=0;
                }
                bool assign=action.StartsWith("Assign");
                if(assign)
                {
                    if(action=="Assign" && panel.Window.IsVisible)
                    {
                        var person=(Button)ui.Root.FindName("CurrentAssignee");
                        var name=(TextBlock)ui.Root.FindName("AssigneeName");
                        var parent=(Grid)person.Parent;
                        panel.Window.UpdateLayout();
                        Assert(person.ActualWidth<=name.ActualWidth+48 && person.ActualWidth>name.ActualWidth,"经办人按钮按姓名宽度排列");
                        double width=person.ActualWidth;
                        string oldName=name.Text;
                        name.Text="肖鑫";panel.Window.UpdateLayout();
                        Assert(person.ActualWidth<width && person.ActualWidth<=80,"短姓名的箭头紧跟姓名");
                        CaptureElement((FrameworkElement)parent.Parent,"AssigneeCompact",1.5);
                        name.Text=new string('测',100);panel.Window.UpdateLayout();
                        Assert(person.ActualWidth<=parent.ActualWidth+1,"长姓名限制在人员栏内");
                        name.Text=oldName;panel.Window.UpdateLayout();
                    }
                    if(panel.Window.IsVisible && !panel.Window.IsActive)panel.Window.Activate();
                    Click(ui,action=="Assign"?"CurrentAssignee":"Assign");
                    var people=(ComboBox)ui.Root.FindName("AssigneePicker");
                    Assert(people.Visibility==Visibility.Visible && people.Text=="示例开发","点击姓名或分配进入行内编辑");
                    if(panel.Window.IsVisible)
                    {
                        await System.Threading.Tasks.Task.Delay(120);
                        var input=(TextBox)people.Template.FindName("PART_EditableTextBox",people);
                        Assert(people.IsDropDownOpen && input.SelectedText=="示例开发","原位展开候选人并选中原姓名");
                    }
                    if(action=="Assign")
                    {
                        var target=people.Template.FindName("PART_EditableTextBox",people) as TextBox;
                        if(target!=null){target.Text="模拟";target.Text="测试";}
                        else {people.Text="模拟";people.Text="测试";}
                        for(int tries=0;tries<80 && !people.Items.OfType<ComboBoxItem>().Any(x=>x.Tag is Choice && ((Choice)x.Tag).Id=="tester");tries++)
                            await System.Threading.Tasks.Task.Delay(50);
                    }
                    var options=people.Items.OfType<ComboBoxItem>().Where(x=>x.Tag is Choice).ToList();
                    string id=action=="Assign"?"tester":action=="AssignAuto"?"-1":null;
                    if(!options.Any(x=>((Choice)x.Tag).Id==id))
                        Console.WriteLine("候选状态 "+people.IsDropDownOpen+" 输入 "+people.Text+" 窗口激活 "+panel.Window.IsActive+" 行数 "+people.Items.Count);
                    Assert(options.Any(x=>((Choice)x.Tag).Id==id),"找到可分配候选 "+action);
                    var opt=options.Single(x=>((Choice)x.Tag).Id==id);
                    if(action=="Assign")Assert(opt.ToolTip==null,"经办人搜索候选项无悬浮框遮挡");
                    if(action=="Assign" && people.IsDropDownOpen)
                    {
                        var surface=(Border)people.Template.FindName("ChoiceSurface",people);
                        surface.UpdateLayout();
                        var pos=((DockPanel)opt.Content).TranslatePoint(new Point(),surface);
                        Assert(surface.ActualWidth<=361 && surface.ActualWidth>0 && pos.X>=0 && pos.X<=18,"经办人下拉宽度受限、结果靠左");
                        Check.CaptureElement(surface,"AssigneeResults",1.5);
                    }
                    if(action=="Assign")Assert(options.Count==1 && ((Choice)opt.Tag).Name.Contains("tester@example.invalid"),"仅保留最新搜索结果和可见邮箱");
                    people.SelectedItem=opt;
                    Assert(people.SelectedItem==opt,"候选保留到关闭列表 "+action);
                }
                if(action=="Edit")
                {
                    Click(ui,"EditIssue");await WaitJob(ui);
                    ((TextBox)ui.Root.FindName("SummaryInput")).Text="模拟修改概要";
                    var priorities=(ComboBox)ui.Root.FindName("PriorityInput");
                    Assert(priorities.Width<=160 && priorities.ItemTemplate!=null && priorities.Items.OfType<Choice>().Select(x=>x.Mark).Distinct().Count()==5,"五档优先级图标与紧凑下拉框");
                    priorities.SelectedIndex=1;
                }
                if(action=="Dismiss")
                {
                    Snapshot(panel.Window,"Comment");Click(ui,"CancelEdit");Click(ui,"Comment");
                    Assert(ui.RemarkSample=="模拟备注","取消后保留备注草稿");continue;
                }
                if(action=="Edit")Snapshot(panel.Window,"Edit");
                if(assign)
                {
                    var people=(ComboBox)ui.Root.FindName("AssigneePicker");
                    if(people.IsDropDownOpen)people.IsDropDownOpen=false;
                    else ui.FinishAssignee();
                    // WPF 的关闭动画结束才会提交选择，不能按固定延时开启下一次指派。
                    for(int tries=0;tries<100 && people.Visibility==Visibility.Visible;tries++)await System.Threading.Tasks.Task.Delay(20);
                    Assert(people.Visibility==Visibility.Collapsed,"关闭候选并应用 "+action);
                    await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                }
                else Click(ui,"ReviewEdit");
                await WaitJob(ui);
                Assert(!InlinePrompt.Active,"无二次提交确认 "+action);
                Assert(ui.Root.FindName("StatusStrip")==null,"提交成功并刷新 "+action);
            }
        }
        static async System.Threading.Tasks.Task AutoWorktree(JiraBoard ui,string repo)
        {
            var active=ui.ActiveChat;
            var workspaceSection=(Expander)ui.Root.FindName("WorkDetails");
            workspaceSection.IsExpanded=false;
            Func<string> sourceState=()=>String.Join("\n",Worktrees.Git(repo,"symbolic-ref","HEAD"),Worktrees.Git(repo,"rev-parse","HEAD"),
                Worktrees.Git(repo,"rev-parse","refs/heads/customer-b"),Worktrees.Git(repo,"ls-files","--stage"),Worktrees.Git(repo,"status","--porcelain"));
            string original=sourceState();
            await active.EnsureWorkspace();
            var w=ui.TestWorkspace;
            Assert(w!=null && w.AutoManaged && w.BaseRef=="refs/heads/customer-b" && w.Folder==active.Folder &&
                Path.GetDirectoryName(w.Folder)==Path.Combine(Directory.GetParent(repo).FullName,"CodexWorktrees") && active.Draft=="账号二未发送",
                "首次发送使用预设分支，在同级统一目录自动创建并保留草稿");
            Assert(workspaceSection.IsExpanded,"首次发送创建工作区后自动展开独立工作区");
            Assert(sourceState()==original,"Jira 自动建立工作树未切换源项目分支或修改原提交、暂存区与文件状态");
            await ChatView.CheckTreeRootChange(repo,w);
            workspaceSection.IsExpanded=false;
            await active.EnsureWorkspace();
            Assert(ui.TestWorkspace==w && !workspaceSection.IsExpanded,"同一会话复用工作区并保留手动折叠");
            var record=new Entry{Id=Guid.NewGuid().ToString(),Turn="a1",DirectoryPath=w.Folder,Status="inProgress"};
            record.Owned=true;record.Title=w.Key;
            // 这里跳过了真实发送，模拟发送成功时编辑器会清空当前草稿。
            active.Draft="";
            active.BindTestThread(record.Id);
            var records=new List<Entry>{record};
            Action sync=()=>ui.Sync(records);
            string scratch=Path.Combine(w.Folder,"draft.tmp");
            Func<System.Threading.Tasks.Task> finish=async()=>{
                sync();
                Assert(!w.Removed && !w.Checking && !w.Accepted && record.PendingVerification,"Jira 待验证时保留原工作区");
                await ui.SimulateDelivery(w,true);
                Assert(!w.Checking && !w.Removed && w.AwaitDeployment && record.PendingDeployment && Directory.Exists(w.Folder),"本地验证通过不清理");
                ui.SimulateBuild("FAILURE");
                Assert(!w.Checking && !w.Removed && w.AwaitDeployment && Directory.Exists(w.Folder),"构建失败保留工作区");
                ui.SimulateBuild("SUCCESS");
                Assert(!w.Checking && !w.Removed && w.AwaitOnline && record.PendingOnline && Directory.Exists(w.Folder),"构建成功保留工作区");
                if(record.Turn=="a1")
                {
                    var actions=(WrapPanel)((Button)ui.Root.FindName("DeployOpen")).Parent;
                    foreach(var id in new[]{"DeployOpen","Send"})
                    {
                        var content=(StackPanel)((Button)ui.Root.FindName(id)).Content;
                        var glyph=content.Children.OfType<System.Windows.Shapes.Path>().Single();
                        Assert(glyph.Data==ActionIcons.External && glyph.StrokeThickness>=1.65 &&
                            glyph.VerticalAlignment==VerticalAlignment.Center,"外链按钮共用图形和描边 "+id);
                    }
                    Assert(actions.Children.OfType<Button>().Where(x=>x.Visibility==Visibility.Visible).Select(x=>x.Name)
                        .SequenceEqual(new[]{"DeployOpen","DeployLog","DeployReport"}) &&
                        Equals(((Button)ui.Root.FindName("VerifyAi")).Content,"线上验证通过"),"部署成功仅保留三个查看入口和正常确认操作");
                    // 部署后远程任务分支被移除，线上确认时仍须重新核对，不能清理本地工作区。
                    Worktrees.Git(w.Folder,"push","origin",":refs/heads/"+w.Branch);
                }
                if(record.Turn=="a2")File.WriteAllText(scratch,"demo");
                Click(ui,"VerifyAi");
                for(int i=0;i<200 && w.Checking;i++)await System.Threading.Tasks.Task.Delay(50);
                Assert(!w.Checking,"工作区检查按时结束");
            };
            sync();
            Assert(!w.Removed && w.ReviewedTurn==null,"执行中不清理");
            Worktrees.Git(w.Folder,"-c","user.name=Demo","-c","user.email=test@example.invalid","commit","--allow-empty","-m","fix(表格): 校验行号`#"+w.Key+"`");
            bool mismatch=false;
            try{Worktrees.ConfirmCreation(w);}catch(IOException){mismatch=true;}
            Assert(mismatch,"创建后独立核对远端与工作区提交号，拒绝不一致的起点");
            record.Status="completed";record.Request="待确认方案";sync();
            Assert(!w.Checking && !w.Removed && w.ReviewedTurn==null,"等待确认不清理");
            record.Request=null;
            await finish();
            Assert(!w.Removed && Directory.Exists(w.Folder) && (w.Retained??"").Contains("推送"),"本地提交未推送时保留并提醒 "+w.Retained+" "+w.State);
            // 测试远端是临时目录中的裸仓库，不连接用户仓库或网络。
            Worktrees.Git(w.Folder,"push","-u","origin",w.Branch);
            Worktrees.Latest(w);
            record.Turn="a2";await finish();
            Assert(!w.Removed && File.Exists(scratch) && (w.Retained??"").Contains("未提交"),"远端有提交但本地有改动仍保留");
            File.AppendAllText(Path.Combine(repo,".git","info","exclude"),"\ndraft.tmp\n");
            record.Turn="a3";await finish();
            Assert(!w.Removed && File.Exists(scratch) && (w.Retained??"").Contains("忽略"),"保留被忽略的文件");
            File.Delete(scratch);
            record.Turn="a4";sync();
            Action<string> launcher=id=>((Button)ui.ActiveChat.Root.FindName(id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            File.WriteAllText(scratch,"工单页签测试");
            try{await active.OpenFile(scratch,"draft.tmp",true);}
            finally{File.Delete(scratch);}
            launcher("AddTab");launcher("NewIssueChat");
            var second=ui.ActiveChat;
            var earlier=(StackPanel)second.Root.FindName("SideTabs");
            var earlierLinks=earlier.Children.OfType<Grid>().Where(g=>g.Name!="IssueHeader").ToList();
            Assert(earlierLinks.Count>=2,"新建对话保留原会话和文件页签");
            ((Button)earlierLinks.Last().Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(ui.ActiveChat==active && ui.TestWorkspace==w,"点击旧文件页签恢复原会话和工作区");
            var later=(StackPanel)active.Root.FindName("SideTabs");
            ((Button)later.Children.OfType<Grid>().Last(g=>g.Name!="IssueHeader").Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(ui.ActiveChat==second,"切回独立的新工单对话");
            second.Draft="第二条工单对话";
            launcher("AddTab");
            var switcher=(StackPanel)second.Root.FindName("OtherIssueChats");
            ((Button)switcher.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(ui.ActiveChat==active && ui.TestWorkspace==w,"新标签页切换回原工单会话及其目录");
            launcher("AddTab");
            switcher=(StackPanel)active.Root.FindName("OtherIssueChats");
            ((Button)switcher.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(ui.ActiveChat==second && ui.TestWorkspace==null && second.Draft=="第二条工单对话","新建工单对话保留独立草稿");
            await ui.CheckQuickRun(second);
            var other=ui.TestWorkspace;
            Assert(other!=null && other.Folder!=w.Folder && other.Branch!=w.Branch && other.Key==w.Key && second!=active,"同一工单新建会话使用不同的目录和任务分支");
            var next=new Entry{Id=Guid.NewGuid().ToString(),Turn="b1",Title=w.Key,DirectoryPath=other.Folder,Status="completed",Owned=true,Start=3};
            second.Draft="";
            second.BindTestThread(next.Id);
            records.Add(next);sync();
            Assert(record.PendingVerification && next.PendingVerification,"同工单两条对话各有待验证状态");
            ui.OpenEntry(record);
            Assert(ui.ActiveChat==active && ui.TestWorkspace==w,"打开指定会话恢复自己的工作区");
            await finish();
            Assert(Directory.Exists(other.Folder) && !other.Accepted && next.PendingVerification && !record.PendingVerification,"验证只影响指定对话，不清理其他会话");
            ui.OpenEntry(next);
            await ui.SimulateDelivery(other);
            await ui.CheckContinuedDeployment(other,next,sync);
            var extras=await ui.CheckExtraRegistration(other,second);
            Assert(!other.Removed && !other.Checking && other.AwaitOnline,"线上确认前不得清理其他工作区");
            Click(ui,"VerifyAi");
            for(int i=0;i<600 && (other.Checking || ui.CleaningIssue(other.Match));i++)await System.Threading.Tasks.Task.Delay(50);
            Assert(extras[0].Removed && !Directory.Exists(extras[0].Folder) && !extras[1].Removed && !extras[2].Removed &&
                File.Exists(Path.Combine(extras[1].Folder,"draft.local")) && Directory.Exists(extras[2].Folder) &&
                (extras[1].Retained??"").Contains("未提交") && (extras[2].Retained??"").Contains("推送"),
                "线上完成后清理对话增建的工作树，保留有改动或未推送的目录 "+String.Join(" ",extras.Select(e=>e.Retained)));
            Assert(other.Removed && other.Accepted && !next.PendingVerification,"第二条对话独立验证并自动清理");
            ui.OpenEntry(record);
            Assert(w.Removed && w.AutoReleased && !Directory.Exists(w.Folder),"核实远端后只自动移除工作区");
            Assert(!active.Archived && ui.ActiveChat==active && !record.PendingOnline,"线上通过后保留已完成的工单会话");
            launcher("AddTab");launcher("NewIssueChat");
            Assert(!ui.ActiveChat.Archived && ui.ActiveChat!=active && ui.TestWorkspace==null,"线上确认不影响新建独立对话");
        }
        static async System.Threading.Tasks.Task CheckProfiles(Panel panel,JiraBoard ui,JiraClient api,string repo,string settings)
        {
            var profile=new LoginProfile{Site=api.Url,User="demo",Alias="产品研发"};
            var legacy=new Preferences();
            var duplicate=new LoginProfile{Site=api.Url+"/",User="demo"};
            duplicate.Remember("secondary");profile.Remember("demo");
            legacy.Choose(profile);legacy.Accounts.Add(duplicate);legacy.Save(settings+".dup");
            var merged=Preferences.Load(settings+".dup",true);
            Assert(merged.Accounts.Count==1 && merged.Accounts[0].Alias=="产品研发" && merged.Accounts[0].Password()=="demo" &&
                Preferences.Load(settings+".dup").Accounts.Count==1,"站点尾斜杠去重保留命名账号及原密文");
            profile.Remember("demo");panel.Options.Choose(profile);
            var second=new LoginProfile{Site=api.Url+"-two",User="demo",Alias="客户交付"};
            second.Remember("demo");panel.Options.SaveProfile(second);
            var deletion=new Preferences();
            deletion.Choose(profile);deletion.SaveProfile(second);
            deletion.PlanSources[profile.Identity]=new PlanSource{Id="11"};
            deletion.PlanSources[second.Identity]=new PlanSource{Id="22"};
            deletion.Presets.Add(new ProjectPreset{Scope=profile.Identity,Code="ABC"});
            deletion.Presets.Add(new ProjectPreset{Scope=second.Identity,Code="ABC"});
            deletion.Plans.Add(new PlannedTask{Title="保留计划"});
            var firstStatuses=new Dictionary<string,string>{{"101","已提测"},{"102","待上线"}};
            deletion.SaveDevelopmentStatuses(profile.Identity,firstStatuses,settings+".delete");
            deletion.SaveDevelopmentStatuses(second.Identity,new Dictionary<string,string>{{"101","已发布"}},settings+".delete");
            var savedStatuses=Preferences.Load(settings+".delete").DevelopmentStatuses;
            Assert(savedStatuses[profile.Identity].Count==2 && savedStatuses[profile.Identity]["101"]=="已提测" &&
                savedStatuses[profile.Identity]["102"]=="待上线" && savedStatuses[second.Identity]["101"]=="已发布",
                "开发完成状态按账号保存编号与名称，跨站点的相同编号相互独立");
            var invalidFile=Path.Combine(settings+".missing","account.json");
            try{deletion.SaveDevelopmentStatuses(profile.Identity,new Dictionary<string,string>(),invalidFile);}
            catch(IOException){}
            Assert(deletion.DevelopmentStatuses[profile.Identity].Count==2,"清空开发完成状态保存失败时恢复原选择");
            deletion.SaveDevelopmentStatuses(profile.Identity,new Dictionary<string,string>(),settings+".delete");
            Assert(Preferences.Load(settings+".delete").DevelopmentStatuses.Single().Key==second.Identity,
                "清空开发完成状态仅移除该账号的自定义规则");
            deletion.SaveDevelopmentStatuses(profile.Identity,firstStatuses,settings+".delete");
            try{deletion.Forget(profile,invalidFile);}catch(IOException){}
            Assert(deletion.Accounts.Count==2 && deletion.DevelopmentStatuses[profile.Identity].Count==2,
                "删除账号失败时回滚账号和开发完成状态");
            deletion.Forget(profile,settings+".delete");
            var remaining=Preferences.Load(settings+".delete");
            Assert(remaining.DevelopmentStatuses.Single().Key==second.Identity && remaining.DevelopmentStatuses[second.Identity]["101"]=="已发布",
                "删除账号仅移除该账号的开发完成状态");
            Assert(remaining.Accounts.Single().Identity==second.Identity && remaining.Accounts.Single().Password()=="demo" &&
                !remaining.AutoLogin && remaining.Secret==null && remaining.Presets.Single().Scope==second.Identity &&
                remaining.PlanSources.Single().Key==second.Identity && remaining.Plans.Single().Title=="保留计划","按账号删除凭据、推荐和预设，保留计划与其他账号");
            var previous=ui.ActiveChat;
            previous.Draft="账号一未发送";
            Click(ui,"Comment");
            ui.RemarkSample="原站点待发备注";
            Click(ui,"CancelEdit");
            var mainBase=(ComboBox)ui.Root.FindName("Base");
            for(int tries=0;tries<100 && !mainBase.Items.Contains("main");tries++)await System.Threading.Tasks.Task.Delay(40);
            mainBase.SelectedItem="main";
            Click(ui,"SetDefault");await WaitJob(ui);
            Assert(mainBase.Text=="main" && Preferences.Load(settings).Presets.Any(p=>p.Code=="APP" && p.BaseRef=="refs/heads/main"),"点击保存项目预设后保留分支和完整引用");
            await ui.Activate(second.Site+"|demo");
            await ui.OpenAccountTicket();
            Assert(ui.Online==2 && ui.ActiveChat!=previous,"两个 Jira 同时在线，同工单编号不串会话");
            ui.ActiveChat.Draft="账号二未发送";
            ui.Settings(true);
            await System.Threading.Tasks.Task.Delay(300);
            Action<string> settingsTab=name=>{
                var tab=(RadioButton)ui.Root.FindName(name);
                tab.IsChecked=true;panel.Window.UpdateLayout();
                var body=(Grid)ui.Root.FindName("SettingsBody");
                Assert(tab.IsEnabled && body.Children.OfType<FrameworkElement>().Single(x=>x.Visibility==Visibility.Visible).Name==(string)tab.Tag,
                    "设置分类仅显示当前内容 "+tab.Content);
            };
            var connect=(Button)ui.Root.FindName("Connect");
            settingsTab("AccountTab");
            var picker=(ComboBox)ui.Root.FindName("SettingsAccount");
            Assert(picker.Items.Count==2 && (string)picker.SelectedValue==second.Identity && ui.Root.FindName("Preferences") is DockPanel,
                "设置进入当前账号，表单和表格独立滚动");
            settingsTab("PresetsTab");
            Assert(!connect.IsEnabled && ((Border)ui.Root.FindName("PresetBox")).Visibility==Visibility.Visible,"登录后置灰，设置页显示项目预设");
            Func<ProjectPreset,ConfigDialog> presetForm=p=>{
                var form=ui.PresetDialog(p);
                form.WindowStartupLocation=WindowStartupLocation.Manual;form.Left=-12000;form.ShowActivated=false;
                form.Show();form.UpdateLayout();return form;
            };
            var preset=presetForm(null);
            var project=Visuals<ComboBox>(preset).Single(x=>x.Name=="JiraCode");
            var roots=Visuals<ComboBox>(preset).Single(x=>x.Name=="PresetRepo");
            var branches=Visuals<ComboBox>(preset).Single(x=>x.Name=="PresetBase");
            project.Text="APP";roots.SelectedIndex=0;
            for(int tries=0;tries<80 && !branches.Items.Contains("customer-b");tries++)await System.Threading.Tasks.Task.Delay(50);
            Assert(branches.Items.Contains("customer-b"),"设置页可选择本地项目分支");
            branches.SelectedItem="customer-b";
            Visuals<TextBox>(preset).Single(x=>x.Name=="PresetRun").Text="pnpm dev";
            Visuals<TextBox>(preset).Single(x=>x.Name=="PresetAddress").Text="https://example.invalid/test";
            preset.UpdateLayout();
            var folderButton=Visuals<Button>(preset).Single(x=>x.Name=="PresetAdd");
            var repoBorder=Visuals<Border>(roots).First(x=>x.Name=="Box");
            CaptureElement((FrameworkElement)preset.Content,"PresetDialog",1.25);
            Assert(Math.Abs(folderButton.TranslatePoint(new Point(),preset).Y-repoBorder.TranslatePoint(new Point(),preset).Y)<1.5 &&
                Math.Abs(folderButton.ActualHeight-repoBorder.ActualHeight)<1.5,"文件夹按钮与项目下拉框对齐");
            Assert(!Preferences.Load(settings).Presets.Any(p=>p.Scope==second.Identity && p.Code=="APP") && preset.Apply(),"填写预设后仅在确认时保存");
            preset.Close();panel.Window.UpdateLayout();
            Assert(Preferences.Load(settings).Presets.Any(p=>p.Scope==second.Identity && p.Code=="APP" && p.BaseRef=="refs/heads/customer-b" &&
                p.RunCommand=="pnpm dev" && p.EnvironmentUrl=="https://example.invalid/test"),"按账号保存项目、分支、开发地址和命令");
            CaptureElement((Border)ui.Root.FindName("PresetBox"),"PresetRows",1.25);
            var mappings=(StackPanel)ui.Root.FindName("Mappings");
            var searchPresets=(TextBox)ui.Root.FindName("PresetSearch");
            var presetRow=mappings.Children.OfType<Border>().Single();
            searchPresets.Text="没有这个项目";
            Assert(presetRow.Visibility==Visibility.Collapsed && ((TextBlock)ui.Root.FindName("PresetEmpty")).Visibility==Visibility.Visible,
                "设置页预设无匹配时提供提示");
            foreach(string match in new[]{"app","CUSTOMER-B"})
            {
                searchPresets.Text=match;
                Assert(presetRow.Visibility==Visibility.Visible && ((TextBlock)ui.Root.FindName("PresetCount")).Text=="1 个项目","设置页按项目或基准分支搜索 "+match);
            }
            searchPresets.Clear();
            Snapshot(panel.Window,"SettingsPresets");
            var overview=ui.PresetOverview();
            overview.WindowStartupLocation=WindowStartupLocation.Manual;overview.Left=-12000;overview.ShowActivated=false;overview.Show();overview.UpdateLayout();
            var filterPresets=Visuals<TextBox>(overview).Single();
            var results=Visuals<Border>(overview).Where(b=>b.Tag is ProjectPreset).ToArray();
            Assert(results.Length==1 && Visuals<TextBlock>(results[0]).Any(t=>t.Text==((ProjectPreset)results[0].Tag).Repository),"查看全部仅列出本账号的项目并显示完整路径");
            filterPresets.Text="nothing-matches-this";
            Assert(!results[0].IsVisible,"预设查看弹窗筛选不匹配的项目");
            filterPresets.Text="EXAMPLE.INVALID";
            Assert(results[0].IsVisible,"预设查看弹窗按开发环境地址筛选");
            filterPresets.Clear();overview.UpdateLayout();
            CaptureElement((DockPanel)overview.Content,"PresetOverview",1);
            overview.Close();
            var rowActions=Visuals<Button>(mappings).Where(b=>b.Content is System.Windows.Shapes.Path).ToArray();
            Assert(rowActions.Length==2 && rowActions.All(b=>b.Opacity==0 && !b.IsHitTestVisible) &&
                ((System.Windows.Shapes.Path)rowActions[0].Content).Data==ActionIcons.Edit &&
                ((System.Windows.Shapes.Path)rowActions[1].Content).Data==ActionIcons.Delete,"预设行使用共享编辑和删除图标，默认隐藏且不能误点");
            foreach(var action in rowActions)ActionIcons.ShowRowAction(action,true);
            CaptureElement(mappings,"PresetActions",1.25);
            foreach(var action in rowActions)ActionIcons.ShowRowAction(action,false);
            var urlLink=Visuals<TextBlock>(mappings).SelectMany(b=>b.Inlines.OfType<System.Windows.Documents.Hyperlink>()).Single();
            Assert(urlLink.Inlines.OfType<System.Windows.Documents.Run>().Single().Text=="https://example.invalid/test" &&
                mappings.ActualWidth>720,"预设表扩宽并显示可点击的开发环境链接");
            var hostWidth=mappings.Width;
            mappings.Width=620;panel.Window.UpdateLayout();
            CaptureElement(mappings,"PresetCompact",1.25);
            Assert(Grid.GetRow((TextBlock)urlLink.Parent)==1,"窄窗口下开发环境链接转到第二行");
            mappings.Width=hostWidth;panel.Window.UpdateLayout();
            settingsTab("AccountTab");
            var pwField=(Grid)ui.Root.FindName("PasswordField");
            var eye=pwField.Children.OfType<Button>().Single();
            eye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var visiblePassword=pwField.Children.OfType<TextBox>().Single();
            var userHeight=((TextBox)ui.Root.FindName("Username")).ActualHeight;
            Assert(visiblePassword.Visibility==Visibility.Visible && Math.Abs(pwField.ActualHeight-userHeight)<1,"密码可显隐，和用户名等高 "+visiblePassword.Visibility+" "+pwField.ActualHeight+"/"+userHeight);
            eye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(visiblePassword.Visibility==Visibility.Collapsed && visiblePassword.Text=="","隐藏密码时清空明文");
            ((TextBox)ui.Root.FindName("Nickname")).Text="客户交付";
            if(((Grid)ui.Root.FindName("ErrorToast")).Visibility==Visibility.Visible)Click(ui,"DismissToast");
            Snapshot(panel.Window,"AccountSettings");
            settingsTab("JenkinsTab");
            var jenkins=(DockPanel)ui.Root.FindName("JenkinsSettings");
            Assert(jenkins.Visibility==Visibility.Visible && ui.Root.FindName("JenkinsJobs") is ScrollViewer,"按 Jira 账号配置 Jenkins，绑定表独立滚动");
            CaptureElement(jenkins,"JenkinsSettings",1);
            settingsTab("DeliveryTab");
            var delivery=(ScrollViewer)ui.Root.FindName("DeliverySection");
            Assert(((TextBox)ui.Root.FindName("DeliveryPrompt")).Text.Contains("{{issueKey}}"),"交付设置直接显示提示词");
            CaptureElement(delivery,"DeliveryOptions",1);
            var deliveryText=(TextBox)ui.Root.FindName("DeliveryPrompt");
            Assert(!ContextMenuService.GetIsEnabled(deliveryText) && deliveryText.ContextMenu==null,"交付提示词禁用原生右键菜单");
            string savedPrompt=deliveryText.Text;
            deliveryText.Text="发送给目标完成";
            deliveryText.Select(3,2);
            Click(ui,"DeliveryInsert");
            var variableMenu=((Button)ui.Root.FindName("DeliveryInsert")).ContextMenu;
            await System.Threading.Tasks.Task.Delay(100);
            if(variableMenu.ActualWidth==0)
            {
                variableMenu.Measure(new Size(380,350));
                variableMenu.Arrange(new Rect(variableMenu.DesiredSize));
            }
            variableMenu.UpdateLayout();
            Assert(variableMenu.ActualWidth>=250 && variableMenu.ActualHeight>270,"双列变量菜单有足够宽度显示中文说明和占位符");
            CaptureElement(variableMenu,"DeliveryVariables",1.5);
            var variables=variableMenu.Items.OfType<MenuItem>().ToArray();
            Assert(variables.Length==9 && variables.All(x=>System.Windows.Automation.AutomationProperties.GetName(x).Contains("{{") &&
                ((DockPanel)x.Header).Children.OfType<TextBlock>().First().Text.Any(c=>c>127)),"交付变量均展示中文含义和原始变量");
            variables.Single(x=>System.Windows.Automation.AutomationProperties.GetName(x).Contains("{{targetBranch}}")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            variableMenu.IsOpen=false;
            Assert(deliveryText.Text=="发送给{{targetBranch}}完成","插入变量只替换所选文字，不带入说明");
            Click(ui,"DeliveryCancel");
            Assert(delivery.Visibility==Visibility.Visible && deliveryText.Text==savedPrompt,"取消交付设置恢复已保存的内容并保留当前分类");
            settingsTab("GeneralTab");
            Assert(((DockPanel)ui.Root.FindName("AccountContext")).Visibility==Visibility.Collapsed &&
                ((FrameworkElement)ui.Root.FindName("WorkspaceDirectory")).Visibility==Visibility.Visible &&
                ((CheckBox)ui.Root.FindName("Notify")).Visibility==Visibility.Visible,
                "通用设置合并窗口提醒和独立工作树目录，隐藏账号选择");
            settingsTab("AccountTab");
            var accountForm=(StackPanel)ui.Root.FindName("AccountForm");
            panel.Window.UpdateLayout();
            CaptureElement((DockPanel)ui.Root.FindName("Preferences"),"JiraSettings",1);
            Assert(picker.Items.Count==2 && mappings.Children.Count==1 && ((ScrollViewer)accountForm.Parent).Visibility==Visibility.Visible &&
                ((TextBox)ui.Root.FindName("Address")).Text==second.Site,"设置列出当前账号的项目与分支");
            eye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            settingsTab("PresetsTab");
            Assert(((ScrollViewer)accountForm.Parent).Visibility==Visibility.Collapsed && visiblePassword.Text=="" && ui.Root.FindName("PresetAccount")==null && ui.Root.FindName("ProfilePick")==null,
                "切换分类隐藏凭据并清空明文，复用同一个账号选择框");
            Snapshot(panel.Window,"SettingsPresetsCurrent");
            Func<ProjectPreset> currentMapping=()=>mappings.Children.OfType<Border>().Select(x=>x.Tag as ProjectPreset).First(x=>x!=null);
            Assert(currentMapping().BaseRef=="refs/heads/customer-b","切换设置分类保留当前预设");
            picker.SelectedValue=profile.Identity;
            Assert(((TextBox)ui.Root.FindName("Address")).Text==profile.Site && ((TextBox)ui.Root.FindName("Nickname")).Text==profile.Alias,"账号下拉切换后同步切换凭据");
            await System.Threading.Tasks.Task.Delay(300);
            Assert(currentMapping().BaseRef=="refs/heads/main" && ui.ActiveChat!=previous,"只切换预设站点，不切换会话");
            var editPreset=presetForm(currentMapping());
            branches=Visuals<ComboBox>(editPreset).Single(x=>x.Name=="PresetBase");
            for(int tries=0;tries<80 && (string)branches.SelectedItem!="main";tries++)await System.Threading.Tasks.Task.Delay(50);
            Assert(Visuals<ComboBox>(editPreset).Single(x=>x.Name=="JiraCode").Text.Contains("APP") && (string)branches.SelectedItem=="main","编辑已有记录回填项目和分支");
            editPreset.Close();
            foreach(bool save in new[]{false,true})
            {
                var add=panel.Window.Dispatcher.InvokeAsync(()=>{
                    var dialog=panel.Window.OwnedWindows.OfType<ConfigDialog>().Single(x=>x.Title=="添加 Jira 账号");
                    try
                    {
                        var pwd=Visuals<PasswordBox>(dialog).Single(x=>x.Name=="NewPassword");
                        Assert(pwd.Password=="" && Visuals<TextBox>(dialog).All(t=>t.Text==""),"添加 Jira 账号弹窗不带入已有凭据");
                        CaptureElement((FrameworkElement)dialog.Content,"AddAccount",1.25);
                        Visuals<TextBox>(dialog).Single(x=>x.Name=="NewAddress").Text=api.Url;
                        Visuals<TextBox>(dialog).Single(x=>x.Name=="NewUsername").Text="test-delete";
                        pwd.Password="demo";
                        if(save)dialog.Submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        else dialog.DialogResult=false;
                    }
                    finally{if(dialog.IsVisible)dialog.Close();}
                },DispatcherPriority.ApplicationIdle);
                Click(ui,save?"AddProfile":"AddSite");
                await add.Task;
                Assert(save?Preferences.Load(settings).Accounts.Count==3:
                    Preferences.Load(settings).Accounts.Count==2 && ((TextBox)ui.Root.FindName("Address")).Text==profile.Site,
                    save?"确认后新增账号":"取消添加保留原账号和预设");
            }
            var removeButton=(Button)ui.Root.FindName("DeleteProfile");
            Assert((string)picker.SelectedValue==api.Url+"|test-delete" && removeButton.Visibility==Visibility.Visible,"新增账号后进入对应的账号信息");
            ui.CheckAccountDeletion(previous);
            foreach(string choice in new[]{"Dismiss","Confirm"})
            {
                var answer=panel.Window.Dispatcher.InvokeAsync(()=>((Button)panel.Window.FindName(choice)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),DispatcherPriority.Loaded);
                removeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!answer.Task.IsCompleted){answer.Abort();throw new Exception("删除账号没有二次确认");}
                Assert(Preferences.Load(settings).Accounts.Count==(choice=="Dismiss"?3:2) && ui.Online==2 && ui.ActiveChat!=previous,"本机账号删除 "+choice+" 保留其他会话");
            }
            ui.Settings(false);
            Click(ui,"TableView");
            await System.Threading.Tasks.Task.Delay(650);
            Snapshot(panel.Window,"Presets");
            Click(ui,"BackToIssue");
            await AutoWorktree(ui,repo);
            await ui.CheckJiraCompletion(repo);
            Click(ui,"Comment");
            Assert(ui.RemarkSample=="","不同域名之间不串备注草稿");
            Click(ui,"CancelEdit");
            await ui.Activate(api.Scope);
            await ui.OpenAccountTicket();
            Click(ui,"Comment");
            Assert(ui.Online==2 && ui.ActiveChat==previous && previous.Draft=="账号一未发送" &&
                ui.RemarkSample=="原站点待发备注","切回原连接保留对话和备注草稿");
            Click(ui,"CancelEdit");
            var restored=Preferences.Load(settings);
            Assert(restored.Presets.Count==2 && restored.Presets.Select(x=>x.Scope).Distinct().Count()==2 &&
                restored.Presets.Select(x=>x.BaseRef).Distinct().Count()==2,"同项目不同域名隔离仓库分支预设");
            Assert(restored.Accounts.Count==2 && restored.AutoLogin && restored.Alias==profile.Alias &&
                restored.Accounts.All(x=>x.Password()=="demo"),"多账号密文、别名与默认登录恢复");
        }
        static void Integration(string endpoint)
        {
            new Application();
            var root=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(!new DirectoryInfo(root).Name.StartsWith("fixture-") || !endpoint.StartsWith("http://127.0.0.1:")) throw new Exception("仅限本地测试数据");
            var jira=new JiraClient(endpoint,"demo","demo");
            jira.Login();
            string query=IssueFilter.Build(new[]{"APP"},new[]{"10"},new[]{"3","10000"},new[]{FilterOption.Me},"APP-101",new[]{FilterOption.Empty});
            Assert(query.Contains("key = APP-101") && query.Contains("currentUser()") && query.Contains("resolution is EMPTY") && query.Contains("status in (3, 10000)"),"项目、状态、经办人、解决结果和编号组合查询");
            var statusList=jira.FilterOptions("Status").GetAwaiter().GetResult();
            var multiQuery=IssueFilter.Build(new[]{"APP","NEW"},new[]{"14","16"},statusList.Select(v=>v.Value),
                new[]{FilterOption.Me,FilterOption.Empty,"test.user"},"",new[]{FilterOption.Empty,"7"});
            Assert(multiQuery.Contains("status in (23, 127, 17)") && multiQuery.Contains("issuetype in (14, 16)") && multiQuery.Contains("project in (\"APP\", \"NEW\")") &&
                multiQuery.Contains("(assignee = currentUser() OR assignee is EMPTY OR assignee in (\"test.user\"))") &&
                multiQuery.Contains("(resolution is EMPTY OR resolution in (7))"),"跨站点编号、我和未分配、解决结果组合查询");
            var parsed=SavedSearch.Read(jira,multiQuery).GetAwaiter().GetResult();
            Assert(parsed.OriginalBasic==multiQuery && parsed.Remaining=="","多选经办人和解决结果保存后能完整回填");
            Assert(jira.FilterOptions("Type").Result.GroupBy(t=>t.Group).Count()==2 && jira.FilterOptions("User","测试").Result.Single().Value=="test.user",
                "问题类型按子任务分组，检索当前页之外的用户");
            Assert(JiraBoard.Sorted("text ~ \"ORDER BY draft\" ORDER BY priority DESC, updated DESC","priority")=="text ~ \"ORDER BY draft\" ORDER BY priority ASC, updated DESC","排序保留查询条件和次序字段");
            var fav=new IssueFilter{Favourite=true,Name="★  测试",Jql="project = APP OR text ~ \"ORDER BY draft\" ORDER BY priority DESC"};
            var firstRefinement=JiraBoard.Refine(fav,"status in (23) ORDER BY updated DESC");
            Assert(firstRefinement.Jql=="(project = APP OR text ~ \"ORDER BY draft\") AND status in (23) ORDER BY priority DESC" &&
                JiraBoard.Refine(firstRefinement.SortBy("priority"),"status in (24) ORDER BY updated DESC").Jql==
                "(project = APP OR text ~ \"ORDER BY draft\") AND status in (24) ORDER BY priority ASC" &&
                JiraBoard.Refine(firstRefinement,"ORDER BY updated DESC")==fav,"在收藏内继续筛选、替换条件和恢复收藏排序");
            var page=jira.Search(query);
            var data=page.Rows.Concat(jira.Search(query,page.Rows.Count).Rows).ToList();
            Assert(jira.Favourites().Single(f=>f.RemoteId=="10001").Jql=="filter = 10001" && page.Total==2,"收藏筛选器与服务端分页");
            var one=jira.Details(data[0].Key);
            var layoutIssue=jira.Details("APP-102");
            Assert(layoutIssue.DetailFields!=null && String.Join(",",layoutIssue.DetailFields.Select(x=>x.Label))=="类型,状态,优先级,解决结果,标签,验收环境" &&
                layoutIssue.DetailFields.Last().Value(layoutIssue)=="开发环境" && layoutIssue.DetailFields[4].Id=="labels" &&
                layoutIssue.DetailFields.Count(x=>x.Right)==2,"详情遵循 Jira 网页字段、顺序和分栏，包括嵌套标签和未知自定义项");
            Assert(one.DetailFields==null && IssueDetailField.Fallback(one).Any(x=>x.Label=="发布内容清单") &&
                !IssueDetailField.Fallback(one).Any(x=>x.Label=="配置更新说明") && JiraRich.DetailFields("<ul id='issuedetails'><li>")==null,
                "网页不可用时保留有值的接口字段并省略空行");
            Assert(data.Count==2 && one.Comments.Contains("示例") && one.Attachments.Contains("demo.png"),"模拟 Jira 登录、分页、详情、评论和附件");
            Assert(one.Notes.Count==4 && one.Product=="否" && one.Release=="前端" && one.Comments.Contains("空数据") && !one.Comments.Contains("<p>"),"自定义字段、跨页评论和活动日志");
            Assert(one.Description.Contains("仍保持勾选") && !one.Description.Contains("<li>") && !one.Description.Contains("hiddenScript"),"富文本转为可读的 AI 上下文");
            Assert(jira.Assignable(one.Key,"测试").Single().Id=="tester" && jira.Transitions(one.Key).Single(x=>x.Id=="22").Fields.Single().Required,"可分配人员和必填工作流字段");
            Assert(JiraRich.Plain("&amp;lt;p&amp;gt;示例&amp;lt;/p&amp;gt;")=="示例" && JiraRich.EditText("<p>分支<br/>主线</p>")=="分支\n主线","多层 HTML、编辑框与分行解析");
            var plugin=jira.ResolveImage(one,"/jira/plugins/servlet/jeditor_file_provider?imgId=42&fileName=comment.png","","comment.png");
            Assert(plugin!=null && jira.Preview(plugin,false).PixelWidth==1 &&
                jira.ResolveImage(one,"https://example.invalid/jira/plugins/servlet/jeditor_file_provider?imgId=42","","")==null,"同站点 JEditor 图片加载成功，拦截外部地址");
            var wide=JiraRich.ImageFile(one,jira,"<img src='/jira/secure/thumbnail/557/wide.bmp'>","");
            Assert(wide!=null && wide.Content.EndsWith("/secure/attachment/557/wide.bmp") && jira.Preview(wide,true).PixelWidth==1,"正文缩略图解析到独立的原图地址");
            var detailed=jira.Preview(wide,true,360,218);
            Assert(detailed.PixelHeight==218 && detailed.PixelWidth>230,"高分屏下过小的 Jira 缩略图由原图重采样");
            wide.Size=54+2560*2304*3;
            var original=jira.Preview(wide,false);
            Assert(original.PixelWidth==2560 && original.PixelHeight==2304,"大于 16 MiB 的预览按原图尺寸解码");
            var transferred=Path.Combine(root,"test-wide.bmp");jira.Download(wide,transferred);
            Assert(new FileInfo(transferred).Length==wide.Size && JiraClient.SamePixels(original,ChatImages.Decode(transferred,int.MaxValue)),
                "Jira 原附件下载与大图预览的像素完全一致");
            var pixels=ChatImages.NaturalSize(original,1.25,1.5);
            Assert(pixels.Width==2048 && pixels.Height==1536,"缩放显示器下原图按物理像素显示");
            var picture=jira.ResolveImage(one,"/jira/secure/thumbnail/555/demo.png","","");
            Assert(picture!=null && jira.Preview(picture,false).PixelWidth==1,"认证下载图片并在 WPF 中解码");
            Assert(jira.ResolveImage(one,"https://example.invalid/secure/attachment/799/test.png","","")==null,"不向外站转发 Jira 凭据");
            string download=Path.Combine(root,"report.txt");
            var report=one.Files.Single(x=>x.Id=="556");
            jira.Download(report,download);
            Assert(File.ReadAllText(download)=="test attachment","附件下载内容完整");
            bool rejected=false;
            report.Size++;
            try{jira.Download(report,download);}catch(IOException){rejected=true;}
            Assert(rejected && File.ReadAllText(download)=="test attachment","下载长度异常时保留原文件");
            var repo=Path.Combine(root,"demo repo");
            Directory.CreateDirectory(repo);
            Worktrees.Git(repo,"init","-b","main");
            Worktrees.Git(repo,"-c","user.name=Demo","-c","user.email=test@example.invalid","commit","--allow-empty","-m","initial");
            Worktrees.Git(repo,"branch","customer-b");
            Worktrees.Git(repo,"-c","user.name=Demo","-c","user.email=test@example.invalid","commit","--allow-empty","-m","next");
            bool noRemote=false;
            try{Worktrees.Plan(repo,"refs/heads/main",jira.Scope,"APP-105");}catch(IOException){noRemote=true;}
            Assert(noRemote,"没有远端时禁止使用本地基准");
            string remote=Path.Combine(root,"mock-origin.git");
            Worktrees.Git(repo,"init","--bare",remote);
            Worktrees.Git(repo,"remote","add","origin",remote);
            Worktrees.Git(repo,"push","origin","main","customer-b");
            var published=Worktrees.Git(repo,"rev-parse","HEAD");
            Worktrees.Git(repo,"-c","user.name=Demo","-c","user.email=test@example.invalid","commit","--allow-empty","-m","local-only");
            var local=Worktrees.Git(repo,"rev-parse","HEAD");
            var other=Path.Combine(root,"other");
            Worktrees.Git(repo,"clone","-b","customer-b",remote,other);
            Worktrees.Git(other,"-c","user.name=Demo","-c","user.email=test@example.invalid","commit","--allow-empty","-m","remote-only");
            Worktrees.Git(other,"push","origin","customer-b");
            var advanced=Worktrees.Git(other,"rev-parse","HEAD");
            Worktrees.Git(repo,"branch","--track","alias","origin/customer-b");
            Assert(Worktrees.ResolveBase(repo,"refs/heads/alias").Reference=="refs/heads/customer-b" &&
                Worktrees.ResolveBase(repo,"refs/remotes/origin/customer-b").ReadHead(repo)==advanced &&
                Worktrees.Git(repo,"rev-parse","origin/customer-b")!=advanced,"使用真实远端，支持不同名上游且不信任过时的跟踪分支");
            var outputRoot=Path.Combine(root,"custom worktrees");
            Directory.CreateDirectory(outputRoot);
            var a=Worktrees.Plan(repo,"refs/heads/main",jira.Scope,"APP-100");
            var b=Worktrees.Plan(repo,"refs/heads/customer-b",jira.Scope,"APP-102",outputRoot);
            Assert(Path.GetDirectoryName(a.Folder)==Path.Combine(root,"CodexWorktrees") && Path.GetDirectoryName(b.Folder)==outputRoot,"默认同级与指定工作区目录");
            bool nested=false;
            try{Worktrees.ValidateRoot(repo,repo);}catch(IOException){nested=true;}
            Assert(nested,"拒绝向基准项目内部创建工作区");
            Worktrees.Git(repo,"branch","not-published");
            var notPublished=Worktrees.Plan(repo,"refs/heads/not-published",jira.Scope,"APP-103");
            var missingRemote=false;
            try{Worktrees.Create(notPublished);}catch(IOException){missingRemote=true;}
            Assert(missingRemote && !Directory.Exists(notPublished.Folder),"仅有本地分支时停止，不在本地退回创建");
            var stopTree=new System.Threading.CancellationTokenSource();
            stopTree.Cancel();
            bool stoppedTree=false;
            try{Worktrees.Create(b,stopTree.Token);}catch(OperationCanceledException){stoppedTree=true;}
            Assert(stoppedTree && !Directory.Exists(b.Folder),"停止创建时不检出独立工作区");
            Worktrees.Create(a);
            Worktrees.Create(b);
            Worktrees.Verify(b);
            Assert(Worktrees.RecoveryCandidate(Worktrees.Plan(repo,b.BaseRef,b.Scope,b.Key),new[]{a.Folder})==null,"不接入不同存放路径的未登记工作区");
            var fromOld=Worktrees.RecoveryCandidate(Worktrees.Plan(repo,b.BaseRef,b.Scope,b.Key,outputRoot),new[]{a.Folder});
            Assert(fromOld!=null && fromOld.Folder==b.Folder && Worktrees.RecoveryCandidate(b,new[]{a.Folder,b.Folder})==null,
                "只提示同一工单未登记且可核实的工作区");
            Worktrees.Recover(fromOld);
            Assert(fromOld.Revision==b.Revision,"桌面 Git 重新核实工作区和最新远端提交");
            Assert(a.Revision==published && b.Revision==advanced && Worktrees.Git(repo,"rev-parse","HEAD")==local,"只使用远端最新提交，忽略本地超前或落后提交");
            Assert(a.Revision!=b.Revision && Worktrees.Git(a.Folder,"rev-parse","HEAD")==a.Revision &&
                Worktrees.Git(b.Folder,"rev-parse","HEAD")==b.Revision && Worktrees.Git(repo,"branch","--show-current")=="main","同仓库两个基准分支独立运行，主仓库保持原分支");
            var running=new Entry{Id=Guid.NewGuid().ToString(),DirectoryPath=a.Folder,Turn="t1",Status="inProgress"};
            Assert(a.Update(new[]{running}) && a.State=="AI 执行中" && !b.Update(new[]{running}),"按工作区关联会话");
            running.Status="completed";
            Assert(a.Update(new[]{running}) && a.State=="待验证" && !a.Accepted,"AI 结束后等待人工验收");
            var file=Path.Combine(root,"workspaces.json");
            var book=new WorkspaceBook(file);
            book.All.Add(a);book.Save();
            book.All.Add(b);book.Save();
            var panel=new Panel(file);
            var previousContext=System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Threading.SynchronizationContext());
            panel.Resize(new Rect(0,0,1280,800));
            var ui=panel.Board;
            var startupFrame=new DispatcherFrame();
            var deadline=DateTime.UtcNow.AddSeconds(6);
            var clock=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
            clock.Tick+=(s,e)=>{if(((ComboBox)ui.Root.FindName("Base")).Items.Count>0 || DateTime.UtcNow>deadline)startupFrame.Continue=false;};
            clock.Start();Dispatcher.PushFrame(startupFrame);clock.Stop();
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext as DispatcherSynchronizationContext ?? new DispatcherSynchronizationContext(panel.Window.Dispatcher));
            Assert(((ComboBox)ui.Root.FindName("Base")).Items.Contains("customer-b"),"恢复大窗口时在非 WPF 同步上下文加载 Git 分支也能安全更新");

            ui.Sync(new List<Entry>{
                new Entry{Id="a",Project="产品开发",Title="优化表格的多选交互",Start=Store.Now-84,Status="inProgress"},
                new Entry{Id="b",Project="门户管理",Title="检查菜单权限切换",Start=Store.Now-310,End=Store.Now-28,Status="completed",Unread=true}
            });
            Environment.SetEnvironmentVariable("CODEX_HOME",Path.Combine(root,"absent"));
            panel.Refresh();
            ui.Bind(jira);ui.Jira();
            var dispatcher=ui.Root.Dispatcher;
            var frame=new DispatcherFrame();
            // 慢速测试机只延长整组集成测试的时限，单项交互仍使用原来的断言和超时。
            var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("TASKCENTER_SLOW_CI")=="1"?480:185)};
            timer.Tick+=(s,e)=>frame.Continue=false;
            timer.Start();
            var op=dispatcher.InvokeAsync(async()=>{
                try
                {
                    foreach(bool cached in new[]{true,false})
                    {
                        var first=new JiraBoard(Path.Combine(root,"direct-"+cached+".json"));
                        try{await first.CheckDirectJiraOpen(jira,cached);}
                        finally{first.Dispose();}
                    }
                    await ui.Reload();await ui.OpenAccountTicket();await System.Threading.Tasks.Task.Delay(500);
                }
                finally{frame.Continue=false;}
            });
            Dispatcher.PushFrame(frame);
            timer.Stop();
            op.Task.Result.GetAwaiter().GetResult();
            Assert(ReadDoc(ui,"Body").Contains("示例"),"工作台选择任务后加载详情");
            Assert(((TextBlock)panel.Window.FindName("Sync")).Text.StartsWith("本地会话库未连接"),"缺少 Codex 数据库时 Jira 工作台仍可正常使用");
            Environment.SetEnvironmentVariable("CODEX_HOME",root);
            var host=(ContentControl)ui.Root.FindName("ChatHost");
            var chat=(UserControl)host.Content;
            var prompt=(RichTextBox)chat.FindName("Prompt");
            ui.ActiveChat.SampleComposer();
            ui.ActiveChat.Add("你","01","先检查一下问题出在哪里。");
            ui.ActiveChat.Add("步骤","02","读取文件 · 表格选择事件 · 完成");
            ui.ActiveChat.Add("步骤","03","执行命令 · 检查筛选后的数据刷新逻辑 · 完成");
            ui.ActiveChat.Add("Codex","04","筛选时表格会替换数据，导致勾选项丢失。我会按行标识恢复勾选，再检查翻页时的行为。");
            FileReferences.Set(prompt,"这项需求涉及哪些改动？请先分析影响范围。");
            string copiedKey=null,copiedTitle=null,copiedBoth=null;
            ui.CopyIssueText("复制工单号",v=>copiedKey=v);ui.CopyIssueText("复制标题",v=>copiedTitle=v);
            ui.CopyIssueText("复制工单号和标题",v=>copiedBoth=v);
            Assert(!String.IsNullOrEmpty(copiedKey) && copiedTitle==((TextBlock)ui.Root.FindName("Title")).Text &&
                copiedBoth==copiedKey+" "+copiedTitle,"工单详情支持单独和合并复制工单号与标题");
            foreach(var id in new[]{"CopyIssueKey","CopyIssueTitle"})
            {
                var control=(Button)ui.Root.FindName(id);
                Assert(control.Opacity==0 && !control.IsHitTestVisible,"工单复制按钮默认隐藏并预留空间 "+id);
                ActionIcons.ShowRowAction(control,true);
            }
            Snapshot(panel.Window,"IssueCopy");
            Assert(Visuals<TextBlock>(chat).Any(t=>t.Text=="点击可编辑"),"文本附件卡片明确显示点击可编辑");
            foreach(var id in new[]{"CopyIssueKey","CopyIssueTitle"})ActionIcons.ShowRowAction((Button)ui.Root.FindName(id),false);
            Snapshot(panel.Window,"Board");
            CheckDrag(panel.Window,ui.Root,"SideDivider");CheckDrag(panel.Window,ui.Root,"Divider");
            var timeline=(StackPanel)chat.FindName("History");
            var originalRows=timeline.Children.Count;
            for(int i=0;i<80;i++)ui.ActiveChat.Add(i%2==0?"你":"Codex","stress-"+i,"第 "+i+" 条消息。核对工单变更、测试环境和对应工作区，将处理结果保存在当前对话。");
            Console.WriteLine("长对话分区测试");
            CheckDrag(panel.Window,ui.Root,"Divider");
            Assert(timeline.Children.OfType<Border>().All(row=>Double.IsNaN(row.Width)),"松开分隔线后恢复历史消息排版");
            timeline.Children.RemoveRange(originalRows,timeline.Children.Count-originalRows);
            ui.CheckScopes(Snapshot,panel.Window);
            PersonCard.CheckCard(panel.Window);
            var anchors=JiraPerson.Positions(new Size(250,90),new Size(50,20),new Point());
            Assert(anchors[0].Point.Y>20 && anchors[1].Point.Y< -90 && anchors[2].Point.X< -250 && anchors[3].Point.X>50,
                "用户资料卡按下、上、左、右候选定位");
            var peopleRows=(StackPanel)ui.Root.FindName("PersonRows");
            var assignedText=(TextBlock)ui.Root.FindName("AssigneeName");
            var reportedText=Visuals<TextBlock>(peopleRows).Single(x=>PersonCard.Get(x)!=null);
            Assert(PersonCard.Get(assignedText)!=null && PersonCard.Get((Button)ui.Root.FindName("CurrentAssignee"))==null &&
                reportedText.Text==PersonCard.Get(reportedText).Name && assignedText.Text==PersonCard.Get(assignedText).Name &&
                data[0].Assigned!=null && data[0].Reported!=null,"人员卡只绑定经办人和报告人的姓名文本");
            Assert(reportedText.ActualWidth>0 && reportedText.ActualWidth+100<peopleRows.ActualWidth &&
                assignedText.ActualWidth+100<peopleRows.ActualWidth,"经办人和报告人均由姓名撑开，右侧留白不触发资料卡");
            CaptureElement((FrameworkElement)peopleRows.Parent,"PeopleNames",1.5);
            Assert(Visuals<System.Windows.Shapes.Path>((StackPanel)ui.Root.FindName("PersonRows")).Any(x=>x.Data==ActionIcons.Person) &&
                Visuals<System.Windows.Shapes.Path>((Button)ui.Root.FindName("CurrentAssignee")).Any(x=>x.Data==ActionIcons.Person),"经办人与报告人使用同一个人员图标");
            foreach(string name in new[]{"Body","ActivityText"})
            {
                var region=(RichTextBox)ui.Root.FindName(name);
                var tile=region.Document.Blocks.OfType<System.Windows.Documents.BlockUIContainer>().Select(x=>x.Child).OfType<Border>().First();
                Assert(tile.Child is Image && tile.MaxWidth<=240 && tile.MaxHeight<=145 && tile.Cursor==System.Windows.Input.Cursors.Hand,name+" 缩略图加载可预览");
                region.UpdateLayout();
                Assert(JiraBoard.PictureAt(region,tile.TranslatePoint(new Point(tile.ActualWidth/2,tile.ActualHeight/2),region))==tile,name+" 图片命中优先预览");
                Check.ClickThumbnail(tile);
                Assert(((Grid)panel.Window.FindName("ImageLayer")).Visibility==Visibility.Visible,name+" 点击缩略图打开预览层");
                ((Button)panel.Window.FindName("ImageClose")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            var image=jira.Preview(picture,false);
            ChatImages.Open(image,null);
            Assert(((Grid)panel.Window.FindName("ImageLayer")).Visibility==Visibility.Visible && ((Image)panel.Window.FindName("ImagePreview")).Source==image,"同窗口图片预览");
            ((Button)panel.Window.FindName("ImageClose")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(((Grid)panel.Window.FindName("ImageLayer")).Visibility==Visibility.Collapsed && ((Grid)panel.Window.FindName("Shell")).IsEnabled,"关闭预览返回原界面");
            Assert(((WrapPanel)ui.Root.FindName("Files")).Children.Count==2 && ((RichTextBox)ui.Root.FindName("Body")).Document.Blocks.OfType<System.Windows.Documents.BlockUIContainer>().Any(),"工单附件和描述内联图片可见");
            Assert(((RichTextBox)ui.Root.FindName("ActivityText")).Document.Blocks.OfType<System.Windows.Documents.BlockUIContainer>().Any(),"注释内联图片可见");
            ui.CheckIssueAlignment(panel);
            ui.ActiveChat.CheckIssueTabs(panel);
            var attachmentFrame=new DispatcherFrame();
            var attachmentCheck=dispatcher.InvokeAsync(async()=>{try{await ui.CheckAttachmentButton();await ui.ActiveChat.CheckAttachments(panel);}finally{attachmentFrame.Continue=false;}});
            Dispatcher.PushFrame(attachmentFrame);
            attachmentCheck.Task.Result.GetAwaiter().GetResult();
            Click(ui,"AllActivity");
            var all=ReadDoc(ui,"ActivityText");
            Assert(all.Contains("1h 20m") && all.Contains("待办") && all.Contains("跨页选择") && !all.Contains("<p>"),"全部活动合并显示");
            Snapshot(panel.Window,"Issue");
            var section=(Expander)ui.Root.FindName("FactsSection");
            var intro=(Expander)ui.Root.FindName("Description");
            section.IsExpanded=false;
            Snapshot(panel.Window,"Collapsed");
            Assert(intro.TranslatePoint(new Point(),section).Y<section.ActualHeight+18,"折叠详情后描述紧跟标题");
            section.IsExpanded=true;
            var detail=(ScrollViewer)ui.Root.FindName("DetailScroll");
            detail.ScrollToBottom();Snapshot(panel.Window,"Activity");CheckLabelStyles(ui);detail.ScrollToTop();
            Click(ui,"Changes");
            Assert(ReadDoc(ui,"ActivityText").Contains("待办") && !ReadDoc(ui,"ActivityText").Contains("1h 20m"),"改动记录页签");
            Click(ui,"WorkLogs");Assert(ReadDoc(ui,"ActivityText").Contains("1h 20m"),"工作日志页签");
            Click(ui,"Notes");Assert(ReadDoc(ui,"ActivityText").Contains("跨页选择"),"注释页签");
            Assert(ui.Root.FindName("FocusIssue")==null,"移除专注工单按钮");
            Click(ui,"ReturnResults");Snapshot(panel.Window,"Results");Click(ui,"BackToIssue");
            Click(ui,"TableView");Snapshot(panel.Window,"Filters");Click(ui,"BackToIssue");
            panel.Resize(new Rect(0,0,899,800));
            var desktop=(ContentControl)panel.Window.FindName("Desktop");
            Assert(desktop.Visibility==Visibility.Collapsed && ((Grid)panel.Window.FindName("Tabs")).Visibility==Visibility.Visible,"低于宽度阈值仅保留卡片");
            Snapshot(panel.Window,"NarrowWindow");
            panel.Resize(new Rect(0,0,1100,510));
            Snapshot(panel.Window,"ShortDesktop");
            Assert(desktop.Visibility==Visibility.Visible && host.Content==chat && FileReferences.Read(prompt).Contains("影响范围"),"宽度恢复时即使高度不足 600 也显示原工单和草稿");
            panel.Resize(new Rect(0,0,900,600));
            Assert(desktop.Visibility==Visibility.Visible && host.Content==chat && FileReferences.Read(prompt).Contains("影响范围"),"放大自动恢复工单和对话草稿");
            Snapshot(panel.Window,"Minimum");
            foreach(var name in new[]{"PermissionText","ModelText","EffortText"})
            {
                var label=(TextBlock)chat.FindName(name);
                var width=label.ActualWidth;
                label.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
                Assert(width>0 && width+label.Margin.Left+label.Margin.Right+1>=label.DesiredSize.Width,"最窄布局完整显示 "+label.Text);
            }
            var button=(Button)chat.FindName("Send");
            Assert(button.TranslatePoint(new Point(button.ActualWidth,0),(FrameworkElement)panel.Window.Content).X<=panel.Window.Width-8,"最小完整界面发送按钮仍在屏幕内");
            Click(ui,"TableView");Click(ui,"FilterTable");
            var surface=(FrameworkElement)panel.Window.Content;
            surface.Measure(new Size(900,600));surface.Arrange(new Rect(0,0,900,600));surface.UpdateLayout();
            Assert(((ListView)ui.Root.FindName("IssueTable")).ActualHeight>=100 && ui.Root.FindName("PresetToggle")==null,"最小窗口展开筛选和另存为仍可查看列表，列表不再显示项目预设");
            Click(ui,"CancelFilter");Click(ui,"BackToIssue");
            panel.Resize(new Rect(0,0,1280,800));
            ui.Settings(true);
            Snapshot(panel.Window,"Settings");
            Assert(((RadioButton)ui.Root.FindName("GeneralTab")).IsChecked==true,"设置默认打开通用设置");
            Snapshot(panel.Window,"SettingsWindow");
            var minimizeMode=(ComboBox)ui.Root.FindName("MinimizeMode");
            Assert(minimizeMode.SelectedIndex==0 && ui.Root.FindName("Pinned")==null,"默认缩为小方块，设置页无置顶开关");
            minimizeMode.SelectedIndex=1;Assert(ui.Root.FindName("Save")==null,"窗口设置自动生效");
            Assert(Preferences.Load(file+".settings").MinimizeToTaskbar && !panel.Options.ExitOnClose,"最小化和关闭设置独立保存");
            ui.Settings(false);
            Assert(host.Content==chat && !String.IsNullOrEmpty(FileReferences.Read(prompt)),"从设置返回保留工作台");
            var pref=new Preferences{Site="https://example.invalid",User="demo",ExitOnClose=true};
            pref.Remember("test-synthetic-password");
            pref.Save(file+".settings");
            var prefs=Preferences.Load(file+".settings");
            Assert(!File.ReadAllText(file+".settings").Contains("test-synthetic-password") && prefs.ExitOnClose && prefs.Password()=="test-synthetic-password","当前用户的设置与加密密码往返");
            frame=new DispatcherFrame();
            timer.Start();
            var test=dispatcher.InvokeAsync(async()=>{
                try
                {
                    var uiTest=Environment.GetEnvironmentVariable("TASKCENTER_UI_TEST");
                    if(uiTest=="1" || uiTest=="offscreen")
                    {
                        panel.Window.Topmost=false;
                        if(uiTest=="offscreen")
                        {
                            panel.Window.WindowStartupLocation=WindowStartupLocation.Manual;
                            panel.Window.ShowActivated=false;panel.Window.ShowInTaskbar=false;
                            panel.Window.Left=-12000;panel.Window.Opacity=0;
                        }
                        panel.Window.Title="任务中心 · 模拟 Jira 界面测试";
                        panel.Window.Show();
                        await System.Threading.Tasks.Task.Delay(200);
                    }
                    await MockEdits(panel,ui);
                    if(panel.Window.IsVisible)panel.Window.Hide();
                    await CheckProfiles(panel,ui,jira,repo,file+".settings");
                    await ui.CheckFolder(root);
                    await ui.CheckBackgroundRemove(panel,repo);
                    await ui.CheckArchiveWorktrees(panel,repo);
                    TestRepairCompletion();
                }
                finally{frame.Continue=false;}
            });
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Assert(test.Task.Result.IsCompleted,"模拟 Jira 编辑流程没有超时");
            test.Task.Result.GetAwaiter().GetResult();
            ui.Dispose();
            var sample=Path.Combine(a.Folder,"new.txt");
            File.WriteAllText(sample,"demo");
            bool blocked=false;
            try { Worktrees.Inspect(a); } catch(IOException){blocked=true;}
            Assert(blocked && File.Exists(sample),"拦截含未跟踪文件的清理");
            Worktrees.Git(a.Folder,"add","new.txt");
            Worktrees.Git(a.Folder,"-c","user.name=Demo","-c","user.email=test@example.invalid","commit","-m","save");
            var preview=Worktrees.Inspect(a);
            Worktrees.Remove(a,preview);
            Assert(!Directory.Exists(a.Folder) && Directory.Exists(b.Folder) && Worktrees.Git(repo,"rev-parse","refs/heads/"+a.Branch)==preview.Split('\n')[0],"只移除所选工作区，保留分支和提交");
            Worktrees.Remove(a,preview);
            Assert(Worktrees.AlreadyReleased(a) && !Worktrees.AlreadyReleased(b),"工作树已注销时重复移除幂等，不影响其他工作树");
            Directory.CreateDirectory(a.Folder);
            var residual=Worktrees.CheckRelease(a);
            File.WriteAllText(sample,"检查后新写入的文件");
            File.SetAttributes(sample,FileAttributes.Hidden);
            blocked=false;
            try{Worktrees.Remove(a,residual.Snapshot);}catch(IOException){blocked=true;}
            Assert(blocked && File.Exists(sample),"清理残留目录前重新核对，发现隐藏文件立即停止");
            File.Delete(sample);
            Worktrees.Remove(a,Worktrees.CheckRelease(a).Snapshot);
            Assert(!Directory.Exists(a.Folder) && Worktrees.Git(repo,"rev-parse","refs/heads/"+a.Branch)==preview.Split('\n')[0],"清理已注销工作树的空目录并保留分支");
            blocked=false;
            try{Worktrees.Remove(b,String.Empty);}catch(IOException){blocked=true;}
            Assert(blocked && Directory.Exists(b.Folder),"仍有 Git 登记时禁止按空目录收尾");
            Worktrees.Remove(b,Worktrees.Inspect(b));
        }

        static void Stub()
        {
            Console.InputEncoding=Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            var json=new System.Web.Script.Serialization.JavaScriptSerializer();
            Action<object> reply=x=>Console.WriteLine(json.Serialize(x));
            string line,thread=Guid.NewGuid().ToString("D");
            bool named=false,resumed=false;
            Action<string> askAccess=id=>reply(new{id,method="mcpServer/elicitation/request",@params=new{threadId=thread,
                turnId="tool-test",environmentId="local",serverName="cua_repl",message="Allow Codex to use codextaskcenter?",
                mode="form",requestedSchema=new{type="object",properties=new{},required=new string[0]}}});
            while((line=Console.ReadLine())!=null)
            {
                var m=json.Deserialize<Dictionary<string,object>>(line);
                string requestId=Conversation.Str(m,"id");
                if(requestId=="simulated-access" || requestId=="simulated-repeat")
                {
                    var response=Conversation.Obj(m,"result");
                    bool ok=Conversation.Str(response,"action")=="accept" && Conversation.Obj(response,"content")!=null && !response.ContainsKey("_meta");
                    if(ok && requestId=="simulated-access"){askAccess("simulated-repeat");continue;}
                    reply(new{method="item/completed",@params=new{threadId=thread,turnId="tool-test",
                        item=new{id="computer",type="mcpToolCall",server="cua_repl",tool="js",status="completed"}}});
                    reply(new{method="item/completed",@params=new{threadId=thread,turnId="tool-test",
                        item=new{id="answer",type="agentMessage",phase="final_answer",text=ok?"查看 http://localhost:8013/":"授权答复错误"}}});
                    reply(new{method="turn/completed",@params=new{threadId=thread,turn=new{id="tool-test",status="completed"}}});
                    continue;
                }
                switch(Conversation.Str(m,"method"))
                {
                    case "initialize":reply(new {id=1,result=new{}});break;
                    case "thread/resume":
                        var resume=Conversation.Obj(m,"params");
                        thread=Conversation.Str(resume,"threadId");
                        if(Environment.GetEnvironmentVariable("TASKCENTER_TEST_REJECT_THREAD")==thread)
                        {reply(new{id=2,error=new{message="模拟账号无权恢复原会话"}});break;}
                        string cwd=Directory.GetCurrentDirectory();
                        if(String.IsNullOrEmpty(thread) || Conversation.Str(resume,"cwd")!=cwd || !File.Exists(Path.Combine(cwd,".git")))
                        {reply(new{id=2,error=new{message="模拟续聊未使用恢复后的独立目录"}});return;}
                        resumed=true;
                        reply(new{id=2,result=new{thread=new{id=thread,cwd=cwd}}});break;
                    case "thread/start":
                        var options=Conversation.Obj(m,"params");
                        if(Conversation.Str(options,"sandbox")!="read-only" || Conversation.Str(options,"approvalPolicy")!="on-request")
                        {reply(new{id=2,error=new{message="模拟连接的权限设置不符"}});return;}
                        reply(new {id=2,result=new {thread=new{id=thread,cwd=Directory.GetCurrentDirectory()}}});break;
                    case "thread/name/set":
                        var title=Conversation.Obj(m,"params");
                        if(named || Conversation.Str(title,"threadId")!=thread || Conversation.Str(title,"name")!="Jira APP-101 工单 标题")return;
                        named=true;
                        reply(new{id=6,error=new{message="模拟标题同步失败"}});break;
                    case "turn/steer":
                        if(!named)return;
                        var steer=Conversation.Obj(m,"params");
                        if(Conversation.Str(steer,"threadId")!=thread || Conversation.Str(steer,"expectedTurnId")!="steer-test")return;
                        reply(new{id=5,result=new{turnId="steer-test"}});
                        reply(new{method="turn/completed",@params=new{threadId=thread,turn=new{id="steer-test",status="completed"}}});break;
                    case "turn/interrupt":
                        reply(new{id=4,result=new{}});
                        reply(new{method="turn/completed",@params=new{threadId=thread,turn=new{id="stop",status="interrupted"}}});break;
                    case "turn/start":
                        if(resumed)
                        {
                            if(Conversation.Str(Conversation.Obj(m,"params"),"threadId")!=thread)
                            {reply(new{id=3,error=new{message="续聊未沿用原会话编号"}});return;}
                            reply(new{id=3,result=new{turn=new{id="resume-ok"}}});
                            reply(new{method="turn/completed",@params=new{threadId=thread,turn=new{id="resume-ok",status="completed"}}});break;
                        }
                        string selected=Conversation.Str(Conversation.Obj(m,"params"),"model");
                        if(selected=="tool-test")
                        {
                            reply(new{id=3,result=new{turn=new{id="tool-test"}}});
                            reply(new{method="item/started",@params=new{threadId=thread,turnId="tool-test",
                                item=new{id="computer",type="mcpToolCall",server="cua_repl",tool="js",status="inProgress"}}});
                            askAccess("simulated-access");
                            break;
                        }
                        if(selected=="repair-test" || selected=="repair-failed")
                        {
                            reply(new{id=3,result=new{turn=new{id=selected}}});
                            reply(new{method="item/completed",@params=new{threadId=thread,turnId=selected,item=new{id="answer",type="agentMessage",phase="final_answer",text="问题已解决，可以继续部署。"}}});
                            reply(new{method="item/completed",@params=new{threadId=thread,turnId="other",item=new{id="other",type="agentMessage",text="其他轮次"}}});
                            string status=selected=="repair-test"?"completed":"failed";
                            for(int i=0;i<2;i++)reply(new{method="turn/completed",@params=new{threadId=thread,turn=new{id=selected,status=status}}});
                            break;
                        }
                        if(selected=="stop-test" || selected=="fail-test")
                        {
                            System.Threading.Thread.Sleep(120);
                            reply(new{id=3,result=new{turn=new{id="stop"}}});
                            reply(new{method="item/started",@params=new{threadId=thread,item=new{id="cmd",type="commandExecution",status="inProgress",command="git status"}}});
                            reply(new{method="item/started",@params=new{threadId=thread,item=new{id="think",type="reasoning"}}});
                            if(selected=="fail-test")reply(new{method="turn/completed",@params=new{threadId=thread,turn=new{id="stop",status="failed",error=new{message="模拟故障"}}}});
                            break;
                        }
                        if(Conversation.Str(Conversation.Obj(m,"params"),"model")=="test")
                        {
                            reply(new{id=3,result=new{turn=new{id="steer-test"}}});
                            reply(new{method="error",@params=new{threadId=thread,willRetry=true,error=new{message="retry"}}});break;
                        }
                        reply(new {id=3,result=new{turn=new{id="turn"}}});
                        reply(new {method="item/started",@params=new {threadId=thread,item=new{id="cmd",type="commandExecution",status="inProgress"}}});
                        reply(new {method="item/completed",@params=new {threadId=thread,item=new{id="cmd",type="commandExecution",status="completed"}}});
                        reply(new {method="item/agentMessage/delta",@params=new {threadId=thread,itemId="output",delta="ok"}});
                        reply(new {method="turn/completed",@params=new {threadId=thread,turn=new{id="turn",status="completed"}}});break;
                }
            }
        }
        static void TestRepairCompletion()
        {
            foreach(string model in new[]{"repair-test","repair-failed"})
            {
                var frame=new DispatcherFrame();
                var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(10)};
                int calls=0;
                string turn=null,answer=null;
                using(var chat=new Conversation(Dispatcher.CurrentDispatcher,Directory.GetCurrentDirectory(),false,null,
                    (kind,id,msg)=>{},(busy,msg)=>{if(!busy)frame.Continue=false;},(method,data)=>null))
                {
                    chat.Simulate=true;
                    timer.Tick+=(s,e)=>frame.Continue=false;
                    timer.Start();
                    chat.Send(new object[]{new{type="text",text="请修复"}},model,onRepaired:(id,text)=>{calls++;turn=id;answer=text;});
                    Dispatcher.PushFrame(frame);timer.Stop();
                    Assert(!chat.Busy && calls==1 && (model=="repair-test"?turn==model && answer=="问题已解决，可以继续部署。":turn==null && answer==null),
                        "跟进只接收对应轮次成功的最终答复且只处理一次 "+model);
                }
            }
        }
        static void TestSteer()
        {
            var frame=new DispatcherFrame();
            var timeout=new DispatcherTimer {Interval=TimeSpan.FromSeconds(5)};
            bool retry=false;
            System.Threading.Tasks.Task sent=null;
            using(var chat=new Conversation(Dispatcher.CurrentDispatcher,Directory.GetCurrentDirectory(),false,null,
                (kind,id,msg)=>{},(busy,msg)=>{if(msg.StartsWith("正在重连"))retry=true;if(!busy)frame.Continue=false;},(method,args)=>null))
            {
                chat.Simulate=true;
                bool titleError=false;
                chat.NewThreadTitle=new Ticket{Key="APP-101",Summary="  工单\n 标题  "}.ChatTitle;
                chat.TitleFailed=ex=>titleError=ex.Message=="模拟标题同步失败";
                var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
                poll.Tick+=(s,e)=>{if(sent==null && chat.CanSteer)sent=chat.Send(new object[]{new{type="text",text="补充"}});};
                timeout.Tick+=(s,e)=>frame.Continue=false;
                timeout.Start();poll.Start();
                chat.Send(new object[]{new{type="text",text="首条"}},"test","high");
                Dispatcher.PushFrame(frame);timeout.Stop();poll.Stop();
                Assert(sent!=null && sent.Status==System.Threading.Tasks.TaskStatus.RanToCompletion && chat.CompletedTurn=="steer-test" && retry,"本轮追加、接收回执和重连事件");
                Assert(titleError && chat.NewThreadTitle==null,"首轮同步 Jira 标题，命名失败不影响发送和后续追加");
            }
            Assert((string)Conversation.Options("test",true,0)["approvalsReviewer"]=="user" &&
              (string)Conversation.Options("test",true,1)["approvalsReviewer"]=="auto_review" &&
              (string)Conversation.Options("test",false,2)["sandbox"]=="danger-full-access","三档权限映射");
        }
        static void TestEventPump()
        {
            var events=new Queue<Dictionary<string,object>>();
            const string text="item/agentMessage/delta",output="item/commandExecution/outputDelta";
            Action<string,string,string,string> emit=(method,turn,id,value)=>events.Enqueue(new Dictionary<string,object>{
                {"method",method},{"params",new Dictionary<string,object>{{"threadId","chat"},{"turnId",turn},{"itemId",id},{"delta",value}}}});
            for(int i=0;i<4096;i++)emit(text,"t","first","甲");
            emit(text,"t","second","乙");
            emit(text,"t2","second","丙");
            emit("item/started","t2","cmd","");
            for(int i=0;i<2048;i++)emit(output,"t2","cmd","-");
            emit("turn/completed","t2","cmd","");
            int calls=0;
            var result=new System.Text.StringBuilder();
            Conversation.Pump(()=>System.Threading.Tasks.Task.FromResult(events.Count==0?null:events.Dequeue()),m=>{
                var p=Conversation.Obj(m,"params");
                string method=Conversation.Str(m,"method");
                string id=Conversation.Str(p,"itemId");
                if(method==text && id=="second")result.Append(Conversation.Str(p,"turnId"));
                if(method!=text && method!=output)result.Append(method);
                result.Append(Conversation.Str(p,"delta"));
                calls++;
                return System.Threading.Tasks.Task.CompletedTask;
            },()=>false).GetAwaiter().GetResult();
            Assert(result.ToString()==new string('甲',4096)+"t乙t2丙item/started"+new string('-',2048)+"turn/completed" &&
                calls<100,"6148 个连续事件合并为 "+calls+" 次分派，跨条目、轮次与完成事件不串序");
        }
        static void TestChat()
        {
            TestToolApproval();
            var events=new List<string>();
            DispatcherFrame frame=null;
            using(var chat=new Conversation(Dispatcher.CurrentDispatcher,Directory.GetCurrentDirectory(),false,null,
                (kind,id,msg)=>events.Add(msg),(busy,msg)=>{events.Add(msg);if(!busy)frame.Continue=false;},(method,data)=>null))
            {
                chat.Simulate=true;
                for(int i=0;i<2;i++)
                {
                    frame=new DispatcherFrame();
                    var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
                    timer.Tick+=(s,e)=>frame.Continue=false;
                    timer.Start();
                    chat.Send(new object[]{new{type="text",text="模拟请求"}});
                    Dispatcher.PushFrame(frame);
                    timer.Stop();
                    Assert(!chat.Busy && events.Count(x=>x=="ok")==i+1 && events.Contains("正在执行命令…") && events.Contains("正在思考…"),"模拟执行步骤和流式回复，第 "+(i+1)+" 轮");
                }
            }
        }
        static void TestToolApproval()
        {
            var json=new System.Web.Script.Serialization.JavaScriptSerializer();
            var settingsPath=Path.GetTempFileName();
            try
            {
                File.WriteAllText(settingsPath,"{}");
                var options=Preferences.Load(settingsPath);
                Assert(options.ComputerUseEnabled && new Preferences().ComputerUseEnabled,"新安装和旧设置默认开启 Computer Use 请求");
                options.ComputerUseEnabled=false;
                options.Save(settingsPath);
                Assert(!Preferences.Load(settingsPath).ComputerUseEnabled,"关闭 Computer Use 后再次载入仍保持关闭");
            }
            finally{File.Delete(settingsPath);File.Delete(settingsPath+".tmp");}
            var fields=new Dictionary<string,object>();
            var request=new Dictionary<string,object>{{"serverName","cua_repl"},{"message","允许 Computer Use 操作 Google Chrome 吗？"},
                {"mode","form"},{"requestedSchema",new Dictionary<string,object>{{"type","object"},{"properties",fields}}}};
            Func<ChatView.AskTool,string> response=prompt=>json.Serialize(ChatView.ConfirmTool(
                json.Deserialize<Dictionary<string,object>>(json.Serialize(request)),"模拟对话",prompt));
            ChatView.AskTool accept=(title,body,editor,yes,no,drop,danger)=>title.Contains("Computer Use") &&
                body.Contains("cua_repl") && body.Contains("Google Chrome") && editor==null && no=="拒绝";
            Assert(response(accept).Contains(@"""action"":""accept""") &&
                response((t,m,c,y,n,d,w)=>false).Contains(@"""action"":""decline"""),"Computer Use 请求显示来源和具体操作，确认与拒绝分别回传");
            foreach(var hint in new object[]{"session",new object[]{"once","session","always"}})
            {
                request["_meta"]=new Dictionary<string,object>{{"persist",hint}};
                var granted=response((t,m,c,y,n,d,w)=>c is CheckBox && ((CheckBox)c).IsChecked==true);
                var once=response((t,m,c,y,n,d,w)=>{((CheckBox)c).IsChecked=false;return true;});
                var denied=response((t,m,c,y,n,d,w)=>false);
                Assert(granted.Contains(@"""_meta"":{""persist"":""session""}") && once.Contains("accept") && !once.Contains("_meta") &&
                    denied.Contains("decline") && !denied.Contains("_meta"),"工具明确支持会话授权时可确认、取消勾选单次允许或拒绝");
            }
            string notice=null;
            var disabled=json.Serialize(ChatView.ConfirmTool(request,"模拟对话",
                (t,m,c,y,n,d,w)=>{throw new Exception("已关闭时不再请求授权");},false,text=>notice=text));
            Assert(disabled.Contains("decline") && !disabled.Contains("_meta") && notice!=null && notice.Contains("已关闭"),
                "关闭 Computer Use 后拒绝新请求并告知原因");
            request["serverName"]="another_mcp";
            var other=json.Serialize(ChatView.ConfirmTool(request,"模拟对话",(t,m,c,y,n,d,w)=>c==null,false));
            Assert(other.Contains("accept") && !other.Contains("_meta"),"Computer Use 开关与会话授权不影响其他工具");
            request["serverName"]="cua_repl";
            request["_meta"]=new Dictionary<string,object>{{"persist","always"}};
            Assert(response(accept).Contains("accept") && !response(accept).Contains("_meta"),"未提供会话授权的工具不得扩大范围");
            request["_meta"]=new Dictionary<string,object>{{"persist","session"}};
            fields["scope"]=new Dictionary<string,object>{{"type","string"},{"enum",new object[]{"once","session"}}};
            Assert(response((t,m,c,y,n,d,w)=>true).Contains(@"""action"":""cancel""") &&
                response((t,m,c,y,n,d,w)=>{((ComboBox)c).SelectedIndex=0;return true;}).Contains(@"""scope"":""once"""),
                "授权范围无默认值，仅回传用户主动选择的范围");
            request["mode"]="url";
            Assert(response((t,m,c,y,n,d,w)=>true).Contains(@"""action"":""cancel"""),"未知链接请求不自动跳转或授予权限");
            var access=new ComputerAccess("thread","turn");
            var empty=new Dictionary<string,object>{{"type","object"},{"properties",new Dictionary<string,object>()}};
            var app=new Dictionary<string,object>{{"serverName","cua_repl"},{"threadId","thread"},{"turnId","turn"},{"mode","form"},
                {"message","Allow Codex to use codextaskcenter?"},{"requestedSchema",empty}};
            Func<bool,bool,string> confirm=(check,acceptOnce)=>json.Serialize(ChatView.ConfirmTool(app,"模拟对话",(t,m,c,y,n,d,w)=>{
                ((CheckBox)c).IsChecked=check;return acceptOnce;
            },true,null,access));
            Assert(confirm(false,true).Contains("accept") && !access.Allows(app) && confirm(true,false).Contains("decline") && !access.Allows(app),
                "单次允许和拒绝都不记住");
            Assert(confirm(true,true).Contains("accept") && access.Allows(app) && !new ComputerAccess("thread","turn").Allows(app),
                "仅主动勾选的本轮同一应用访问可沿用，其他连接独立确认");
            foreach(var test in new Dictionary<string,object>{
                {"threadId","other"},{"turnId","next"},{"serverName","node_repl"},{"mode","url"},{"environmentId","remote"},
                {"_meta",new{persist="once"}},{"requestedSchema",new{type="object",properties=new{password=new{type="string"}}}},{"extra","unknown"}})
            {
                var changed=new Dictionary<string,object>(app);changed[test.Key]=test.Value;
                if(access.Key(changed)!=null && access.Allows(changed))throw new Exception("不应沿用授权 "+test.Key);
            }
            foreach(string challenge in new[]{"Allow Codex to use editor?","Allow Codex to use https://example.org?",
                "Allow Codex to use codextaskcenter?\nDelete file","Allow Codex to use codextaskcenter.example?"})
            {
                var changed=new Dictionary<string,object>(app);changed["message"]=challenge;
                if(access.Allows(changed))throw new Exception("跨应用或额外操作复用了授权");
            }
            access.Clear();
            Assert(!access.Allows(app),"切换轮次、关闭功能或暂停后不应沿用原应用访问授权");
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetDpiForWindow(IntPtr window);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
        static void CheckImageBackdrop(Window w,BitmapSource bitmap)
        {
            var layer=(Grid)w.FindName("ImageLayer");
            var scroll=(ScrollViewer)w.FindName("ImageScroll");
            var picture=(Image)w.FindName("ImagePreview");
            var shell=(Grid)w.FindName("Shell");
            Action open=()=>{
                ChatImages.Open(bitmap,null,save:path=>{throw new Exception("菜单切换不应执行另存为");});
                ((Button)w.FindName("ActualSize")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                w.UpdateLayout();
            };
            open();
            // 从实际命中的子控件发出预览和冒泡事件，覆盖滚动区占据的透明区域。
            Action<Point,bool> click=(point,dismiss)=>{
                var hit=layer.InputHitTest(point);
                if(hit==null)throw new Exception("未命中预览层 "+point);
                var args=new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                    {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseDownEvent};
                hit.RaiseEvent(args);
                if(!args.Handled)
                {
                    args.RoutedEvent=System.Windows.Input.Mouse.MouseDownEvent;
                    hit.RaiseEvent(args);
                }
                if(picture.IsMouseCaptured)picture.ReleaseMouseCapture();
                if(dismiss)
                {
                    if(!args.Handled || !layer.IsVisible || shell.IsEnabled)throw new Exception("遮罩按下时提前关闭");
                    var up=new System.Windows.Input.MouseButtonEventArgs(Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                        {RoutedEvent=Mouse.PreviewMouseUpEvent};
                    (layer.IsMouseCaptured?(IInputElement)layer:hit).RaiseEvent(up);
                    if(!up.Handled || layer.IsMouseCaptured)throw new Exception("关闭遮罩没有消费松开事件");
                }
                if(dismiss!=(layer.Visibility==Visibility.Collapsed) || dismiss!=(picture.Source==null) || dismiss!=shell.IsEnabled)
                    throw new Exception("图片预览遮罩点击结果错误 "+point+"  "+hit.GetType().Name+"  期望退出 "+dismiss+"  已处理 "+args.Handled);
            };
            var center=picture.TranslatePoint(new Point(picture.ActualWidth/2,picture.ActualHeight/2),layer);
            click(center,false);
            foreach(string id in new[]{"ZoomMenu","ImageClose","FitImage"})
            {
                var button=(Button)w.FindName(id);
                var hit=layer.InputHitTest(button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight/2),layer));
                hit.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left)
                    {RoutedEvent=System.Windows.Input.Mouse.PreviewMouseDownEvent});
                if(!layer.IsVisible)throw new Exception("工具按钮误关预览 "+id);
            }
            var openButton=(Button)w.FindName("ImageOpen");
            var part=(Border)openButton.Template.FindName("Part",openButton);
            if(Math.Abs(part.ActualWidth-part.ActualHeight)>.5 || part.CornerRadius.TopLeft!=7)
                throw new Exception("打开菜单悬浮区域变形 "+part.RenderSize);
            var actions=(StackPanel)((Button)w.FindName("ZoomMenu")).Parent;
            if(!openButton.IsEnabled)throw new Exception("图片菜单不可用");
            ((Button)w.FindName("FitImage")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            w.UpdateLayout();
            CaptureElement(actions,"ImageMenuActions",1.5);
            var hover=(Trigger)openButton.Template.Triggers.Cast<Trigger>().Single(t=>t.Property==UIElement.IsMouseOverProperty);
            part.Background=(Brush)((Setter)hover.Setters[0]).Value;
            CaptureElement(actions,"ImageMenuHover",1.5);
            part.ClearValue(Border.BackgroundProperty);
            ((Button)w.FindName("ActualSize")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            w.UpdateLayout();
            foreach(string id in new[]{"ZoomMenu","ImageOpen","PictureInfo"})
            {
                var button=(Button)w.FindName(id);
                if(!Visuals<System.Windows.Shapes.Path>(button).Any(p=>p.Style==layer.Resources["ImageDropArrow"]))
                    throw new Exception("未复用图片下拉箭头 "+id);
                var position=button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight/2),layer);
                var original=picture.Source;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu=button.ContextMenu;
                if(menu==null || !menu.IsOpen || button.IsHitTestVisible)throw new Exception("未展示图片菜单 "+id);
                // 模拟菜单因外部按下自动收起，同一输入仍会分发到预览层。
                menu.IsOpen=false;
                click(position,false);
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                if(!button.IsHitTestVisible || menu.IsOpen || picture.Source!=original)
                    throw new Exception("收起菜单后图片或按钮状态不正确 "+id);
            }
            Console.WriteLine("通过 缩放、打开、图像信息菜单二次按下不退出预览，箭头与悬浮区域一致");
            var corner=scroll.TranslatePoint(new Point(),layer);
            foreach(var p in new[]{new Point(center.X,corner.Y+12),new Point(center.X,corner.Y+scroll.ActualHeight-12),
                new Point(corner.X+12,center.Y),new Point(corner.X+scroll.ActualWidth-12,center.Y),
                new Point(140,24),new Point(18,layer.ActualHeight-22)})
            {
                click(p,true);open();
            }
            Console.WriteLine("通过 100% 预览四周及工具栏旁空白处退出，图片和按钮点击不误关");
        }
        static int TestDisplay(string[] args)
        {
            new Application();
            var panel=new Panel("fixture-dpi.json");
            var w=panel.Window;
            w.ShowActivated=false;w.ShowInTaskbar=false;w.Opacity=0;
            w.Width=760;w.Height=460;w.Show();
            var handle=new System.Windows.Interop.WindowInteropHelper(w).Handle;
            Assert(GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(handle))==2,"进程使用逐显示器缩放");
            var raw=new byte[511*175*4];
            for(int i=0;i<raw.Length;i+=4)
            {
                byte level=(byte)((i/4%2)*255);
                raw[i]=raw[i+1]=raw[i+2]=level;raw[i+3]=255;
            }
            var bmp=BitmapSource.Create(511,175,144,144,PixelFormats.Bgra32,null,raw,511*4);
            var other=new Window{Width=300,Height=210,WindowStyle=WindowStyle.None,ShowInTaskbar=false,Opacity=0};
            try
            {
                other.Show();
                panel.Minify();other.Activate();
                Assert(w.Topmost && other.IsActive,"切换应用时仅小方块保持置顶");
                panel.Unminify();
                Assert(!w.Topmost && w.IsActive,"小方块恢复时工作台回到前台");
                other.Activate();
                Assert(other.IsActive && !w.IsActive,"切换到另一窗口后工作台不抢焦点");
                panel.ToggleMaximize();
                Assert(!w.Topmost && w.IsActive,"最大化后激活工作台并保持普通层级");
                panel.Minify();other.Activate();panel.Unminify();
                Assert(!w.Topmost && w.IsActive,"恢复到最大化状态也激活工作台");
                panel.ToggleMaximize();
            }
            finally{other.Close();}
            CheckImageBackdrop(w,bmp);
            foreach(var screen in System.Windows.Forms.Screen.AllScreens)
            {
                var area=screen.WorkingArea;
                ChatImages.Open(bmp,null);
                panel.MoveToPixels(area.Left+80,area.Top+80);
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                w.UpdateLayout();
                var dpi=VisualTreeHelper.GetDpi(w);
                var native=GetDpiForWindow(handle);
                Assert(Math.Abs(dpi.PixelsPerInchX-native)<.01 && System.Windows.Forms.Screen.FromHandle(handle).DeviceName==screen.DeviceName,
                    "WPF 与当前屏幕 DPI 一致 "+native+" / "+dpi.PixelsPerInchX+" "+screen.DeviceName);
                var picture=(Image)w.FindName("ImagePreview");
                Assert(Math.Abs(picture.ActualWidth*dpi.DpiScaleX-511)<.01 && Math.Abs(picture.ActualHeight*dpi.DpiScaleY-175)<.01 &&
                    RenderOptions.GetBitmapScalingMode(picture)==BitmapScalingMode.NearestNeighbor,"适应窗口不放大原图 "+picture.ActualWidth+" × "+picture.ActualHeight);
                var frame=new RenderTargetBitmap(511,175,native,native,PixelFormats.Pbgra32);
                frame.Render(picture);
                var pixels=new byte[raw.Length];frame.CopyPixels(pixels,511*4,0);
                Assert(pixels.Skip(80*511*4).Take(511*4).SequenceEqual(raw.Skip(80*511*4).Take(511*4)),"实际绘制单像素黑白条纹无插值 "+native);
                var empty=BitmapSource.Create(511,175,96,96,PixelFormats.Bgra32,null,new byte[511*175*4],511*4);
                ChatImages.Open(empty,null);
                w.UpdateLayout();
                var preview=(Grid)w.FindName("ImageLayer");
                var center=picture.TranslatePoint(new Point(picture.ActualWidth/2,picture.ActualHeight/2),preview);
                var layer=new RenderTargetBitmap((int)(preview.ActualWidth*dpi.DpiScaleX),(int)(preview.ActualHeight*dpi.DpiScaleY),native,native,PixelFormats.Pbgra32);
                layer.Render(preview);
                var pixel=new byte[4];
                layer.CopyPixels(new Int32Rect((int)(center.X*dpi.DpiScaleX),(int)(center.Y*dpi.DpiScaleY),1,1),pixel,4,0);
                Assert(pixel[3]==((SolidColorBrush)preview.Background).Color.A,"透明区域没有白底或额外衬板 "+native);
                var shadow=((Grid)picture.Parent).Effect as System.Windows.Media.Effects.DropShadowEffect;
                Assert(shadow!=null && shadow.Opacity>0 && shadow.Opacity<.2,"图片轮廓使用轻微投影 "+native);
                panel.ToggleMaximize();
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                Assert(w.PointToScreen(new Point())==new Point(area.Left,area.Top) && Math.Abs(w.ActualWidth*dpi.DpiScaleX-area.Width)<1,"跨屏最大化使用目标屏的工作区");
                if(args.Length==2)
                {
                    var source=ChatImages.Decode(args[1],int.MaxValue);
                    ChatImages.Open(source,null);
                    w.UpdateLayout();
                    var output=new RenderTargetBitmap(source.PixelWidth,source.PixelHeight,native,native,PixelFormats.Pbgra32);
                    output.Render(picture);
                    int edge=(int)Math.Ceiling(15*dpi.DpiScaleX)+1;
                    var inside=new Int32Rect(edge,edge,source.PixelWidth-2*edge,source.PixelHeight-2*edge);
                    Assert(JiraClient.SamePixels(new CroppedBitmap(source,inside),new CroppedBitmap(output,inside)),
                        "用户原图除圆角外逐像素一致 "+source.PixelWidth+" × "+source.PixelHeight+" @ "+native);
                    var root=(FrameworkElement)w.Content;
                    var pos=picture.TranslatePoint(new Point(),root);
                    var rendered=new RenderTargetBitmap(area.Width,area.Height,native,native,PixelFormats.Pbgra32);
                    rendered.Render(root);
                    var crop=new Int32Rect((int)Math.Round(pos.X*dpi.DpiScaleX)+edge,(int)Math.Round(pos.Y*dpi.DpiScaleY)+edge,inside.Width,inside.Height);
                    Assert(JiraClient.SamePixels(new CroppedBitmap(source,inside),new CroppedBitmap(rendered,crop)),
                        "整窗合成时背景虚化未影响原图 "+native);
                }
                panel.ToggleMaximize();
            }
            w.Close();
            return 0;
        }
        internal static void BindingTest(string root,JenkinsServer server)
        {
            new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var preview=new Panel(Path.Combine(root,"sample.json"));
            preview.Resize(new Rect(-12000,0,1150,760));
            preview.Window.ShowInTaskbar=false;preview.Window.ShowActivated=false;preview.Window.Show();
            var frame=new DispatcherFrame();
            var run=System.Threading.Tasks.TaskExtensions.Unwrap(preview.Window.Dispatcher.InvokeAsync(()=>preview.Board.CheckBinding(server,root)).Task);
            run.ContinueWith(t=>frame.Continue=false);
            if(!run.IsCompleted)Dispatcher.PushFrame(frame);
            run.GetAwaiter().GetResult();preview.Board.Dispose();preview.Window.Close();
        }
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                EmbeddedLibraries.Register();
                if(args.Length==2 && args[0]=="account-route")return AccountRouteProbe(args[1]);
                if(args.Contains("release-check"))
                {
                    var release=SoftwareRelease.LatestVersion();
                    string archive=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".zip");
                    try
                    {
                        release.Download(archive,null);
                        Console.WriteLine("通过 最新发布包 "+release.Name+" 字节数 "+new FileInfo(archive).Length+" SHA-256 "+release.Digest);
                    }
                    finally{File.Delete(archive);}
                    return 0;
                }
                if(args.Contains("browser-check"))return BrowserChecks.Run();
                if(args.Contains("plan-dialog-check") || args.Contains("editor-dialog-check"))
                {
                    new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                    var planHome=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"PlanTest-"+Guid.NewGuid().ToString("N"))).FullName;
                    Environment.SetEnvironmentVariable("CODEX_HOME",planHome);
                    var plans=new Panel(Path.Combine(planHome,"plans.json"));
                    InlinePrompt.Owner=plans;
                    if(args.Contains("editor-dialog-check"))
                    {
                        try{ChatView.CheckEditorChooser(plans,planHome);}finally{if(plans.Board!=null)plans.Board.Dispose();}
                        return 0;
                    }
                    plans.Resize(new Rect(0,0,1250,790));
                    JiraBoard.CheckConversationRecovery(planHome);
                    CheckAccountProtocol();
                    plans.Board.CheckGptPresentation(plans.Window);
                    using(var textView=new ChatView())textView.CheckTextActions();
                    plans.Board.CheckReviewFindings(plans);
                    plans.Board.CheckConversationCount();
                    plans.Board.CheckPlans(plans.Window,Snapshot);
                    TestToolApproval();
                    var example=new ChatView(folder:planHome);
                    try{example.CheckTicketIcon();example.CheckReviewComposer();example.CheckMarkdownRendering();example.CheckReferenceLayout();example.CheckToolRoundTrip(plans);}finally{example.Dispose();plans.Board.Dispose();}
                    return 0;
                }
                if(args.Contains("terminal"))return TerminalChecks.Run();
                if(args.Contains("stub")){Stub();return 0;}
                Console.OutputEncoding=new System.Text.UTF8Encoding(false);
                if(args.Contains("delivery-check")){DeliveryChecks.Run(args[1],args[2]);return 0;}
                if(args.Contains("file-check") || args.Contains("resume-check"))
                {
                    new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                    var demoRoot=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Preview-"+Guid.NewGuid().ToString("N").Substring(0,6));
                    Directory.CreateDirectory(demoRoot);
                    if(args.Contains("resume-check"))Environment.SetEnvironmentVariable("CODEX_HOME",demoRoot);
                    var preview=new Panel(Path.Combine(demoRoot,"sample.json"));
                    preview.Resize(new Rect(-12000,0,1410,800));
                    // 离屏预览只使用程序输入，避免查找框和编辑器抢占桌面键盘焦点。
                    preview.Window.PreviewGotKeyboardFocus+=(s,e)=>e.Handled=true;
                    preview.Window.ShowInTaskbar=false;preview.Window.ShowActivated=false;preview.Window.Show();
                    var frame=new DispatcherFrame();
                    var run=System.Threading.Tasks.TaskExtensions.Unwrap(preview.Window.Dispatcher.InvokeAsync(()=>
                        args.Contains("resume-check")?preview.Board.CheckRemovedChat(demoRoot):preview.Board.CheckSidebarPreview(preview,Path.Combine(demoRoot,"workspace"))).Task);
                    run.ContinueWith(t=>frame.Continue=false);
                    if(!run.IsCompleted)Dispatcher.PushFrame(frame);
                    run.GetAwaiter().GetResult();preview.Board.Dispose();preview.Window.Close();
                    return 0;
                }
                if(args.Contains("stop-check"))
                {
                    new Application();
                    ChatView.CheckNewPermissions();
                    var stopView=new ChatView(folder:Directory.GetCurrentDirectory());
                    var frame=new DispatcherFrame();
                    var run=System.Threading.Tasks.TaskExtensions.Unwrap(stopView.Root.Dispatcher.InvokeAsync(()=>stopView.CheckStopWorkspace()).Task);
                    run.ContinueWith(t=>frame.Continue=false);
                    if(!run.IsCompleted)Dispatcher.PushFrame(frame);
                    run.GetAwaiter().GetResult();stopView.Dispose();
                    return 0;
                }
                if(args.Contains("card-check"))
                {
                    new Application();
                    var owner=new Window{Width=380,Height=250,ShowActivated=false,ShowInTaskbar=false};
                    owner.Show();
                    try{PersonCard.CheckCard(owner);}finally{owner.Close();}
                    return 0;
                }
                if(args.Contains("dpi"))return TestDisplay(args);
                if(args.Contains("pickers"))return TestPickers();
                if(args.Contains("sandbox-check")){SharedServer.ProbeSandbox();return 0;}
                if(args.Contains("catalog-check"))
                {
                    var models=SharedServer.Models();
                    var current=models.First(m=>Conversation.Str(m,"model")==TurnSettings.Read(null,null).Model);
                    foreach(var option in models.Take(4))
                        Console.WriteLine(Conversation.Str(option,"model")+" "+String.Join(",",SharedServer.Rows(option,"supportedReasoningEfforts").Select(m=>Conversation.Str(m,"reasoningEffort"))));
                    Console.WriteLine("可用模型 "+models.Count+" 个，当前模型 "+Conversation.Str(current,"model")+" 推理强度 "+SharedServer.Rows(current,"supportedReasoningEfforts").Count()+" 档，加速档 "+String.Join(",",SharedServer.Rows(current,"serviceTiers").Select(m=>Conversation.Str(m,"id"))));
                    return 0;
                }
                long now=Store.Now;
                if(args.Length==2 && args[0]=="archive-check")
                {
                    new Application();
                    string archiveId=Guid.Parse(args[1]).ToString("D");
                    string file=Path.Combine(Path.GetTempPath(),"archive-"+Guid.NewGuid().ToString("N")+".json");
                    try
                    {
                        var archive=new WorkspaceBook(file);
                        archive.All.Add(new Workspace{Key="APP-101",Scope="sample",ThreadId=archiveId,Removed=true,Folder=file+".removed",Summary="归档测试"});
                        archive.Save();
                        var board=new JiraBoard(file);
                        try{board.CheckMigration("APP-101",archiveId);}finally{board.Dispose();}
                    }
                    finally{File.Delete(file);File.Delete(file+".settings");}
                    return 0;
                }
                if(args.Length==2 && args[0]=="browser-markers")
                {
                    new Application();
                    var all=FlowItem.History(args[1]).Where(x=>x.Kind=="Codex" && x.Text.TrimStart().StartsWith("::browser-complete")).ToList();
                    Console.WriteLine("首次读取 "+all.Count+" / "+FlowItem.History(args[1]).Count+"，含标记 "+FlowItem.History(args[1]).Count(x=>x.Text.Contains("::browser-complete")));
                    new ChatView().VerifyMarkers(all);
                    long? cursor=null;
                    var pages=new List<FlowItem>();int numPages=0,readCount=0;
                    while(true)
                    {
                        var olderRows=FlowItem.History(args[1],cursor,64);
                        if(olderRows.Count==0)break;
                        if(numPages<4)Console.WriteLine("页范围 "+olderRows[0].Ordinal+"-"+olderRows.Last().Ordinal);numPages++;readCount+=olderRows.Count;
                        pages.InsertRange(0,olderRows.Where(x=>x.Kind=="Codex" && x.Text.TrimStart().StartsWith("::browser-complete")));
                        cursor=olderRows[0].Ordinal;
                    }
                    Console.WriteLine("重载读取 "+pages.Count+" / "+readCount+" 页数 "+numPages);
                    new ChatView().VerifyMarkers(pages);
                    Assert(all.Count==pages.Count,"打开、刷新与重载历史均解析浏览器标记，共 "+pages.Count+" 条");
                    return 0;
                }
                if(args.Contains("jira-format"))
                {
                    var saved=Preferences.Load(Path.Combine(Store.SettingsDir,"preferences.json"));
                    if(!saved.AutoLogin || String.IsNullOrEmpty(saved.Secret))return 2;
                    var api=new JiraClient(saved.Site,saved.User,saved.Password());
                    api.Login();
                    if(args.Length==2 && JiraClient.ValidKey(args[1]))api.ProbeMeta(args[1]);
                    var issues=args.Length==2?new[]{new Ticket{Key=args[1]}}.AsEnumerable():api.Search("assignee = currentUser() AND statusCategory != Done ORDER BY updated DESC, key DESC").Rows.Take(8);
                    var count=0;
                    var pattern=new System.Text.RegularExpressions.Regex(@"(?i)(?:<|&(?:amp;)*lt;|&#60;)/?(p|br|font|span|a|strong|div|table|ol|ul|li|img|em|b|u|i|pre|blockquote|code|s|style|tr|td|h[1-6])\b|&(?:amp;)*(nbsp|quot|amp|lt|gt);");
                    foreach(var issue in issues)
                    {
                        var t=api.Details(issue.Key);
                        int i=++count;
                        Action<string,string> inspect=(label,content)=>{
                            var found=pattern.Matches(content??"").Cast<System.Text.RegularExpressions.Match>().Select(m=>m.Value).Distinct().Take(7).ToArray();
                            if(found.Length>0)Console.WriteLine(i+" "+label+" "+String.Join(" ",found));
                        };
                        var richText=t.RichDescription+String.Join("\n",t.Notes.Select(n=>n.Body));
                        var reg=new System.Text.RegularExpressions.Regex(@"(?i)<img\b");
                        var tags=System.Text.RegularExpressions.Regex.Matches(richText,@"(?i)</?([a-z0-9]+)\b").Cast<System.Text.RegularExpressions.Match>().Select(m=>m.Groups[1].Value).Distinct().Take(20);
                        Console.WriteLine(i+" 图片附件 "+t.Files.Count(x=>x.IsImage)+" 图片标签 "+reg.Matches(richText).Count+" 图片标记 "+System.Text.RegularExpressions.Regex.Matches(richText,@"(?i)!([^!|\r\n]+?\.(png|jpe?g|gif|bmp|webp))").Count+" 标签 "+String.Join(",",tags));
                        if(args.Length==2)
                        {
                            Action<string,string> outline=(which,input)=>{
                                var matches=System.Text.RegularExpressions.Regex.Matches(input??"", @"(?i)(?:<|&(?:amp;)*lt;|&#60;)/?[a-z0-9]+|&(?:amp;)*[a-z]+;|/secure/(?:attachment|thumbnail)/|(?i)data:image/|(?i)\.(?:png|jpg|gif|jpeg)|[!{}[\]|]");
                                Console.WriteLine(which+" "+(input??"").Length+" "+String.Join("",matches.Cast<System.Text.RegularExpressions.Match>().Select(x=>x.Value).Take(45)));
                            };
                            var blocks=new RichTextBox();
                            var notesBox=new RichTextBox();
                            JiraRich.Display(blocks,t,api);JiraRich.Activity(notesBox,t,api,"全部");
                            foreach(var box in new[]{blocks,notesBox})
                            {
                                string display=new System.Windows.Documents.TextRange(box.Document.ContentStart,box.Document.ContentEnd).Text;
                                outline("屏幕正文",display);inspect("屏幕标签",display);
                                var images=box.Document.Blocks.OfType<System.Windows.Documents.BlockUIContainer>().Select(x=>x.Child).OfType<Border>().ToArray();
                                Console.WriteLine("图片控件 "+images.Length);
                                if(images.Length>0)
                                {
                                    var wait=new DispatcherFrame();
                                    var clock=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(80)};
                                    var until=DateTime.UtcNow.AddSeconds(9);
                                    clock.Tick+=(a,b)=>{if(images.All(x=>x.Child is Image) || DateTime.UtcNow>=until)wait.Continue=false;};
                                    clock.Start();Dispatcher.PushFrame(wait);clock.Stop();
                                    box.Width=510;box.Measure(new Size(510,Double.PositiveInfinity));box.Arrange(new Rect(0,0,510,box.DesiredSize.Height));box.UpdateLayout();
                                    foreach(var pic in images) Console.WriteLine("命中图片 "+(JiraBoard.PictureAt(box,pic.TranslatePoint(new Point(pic.ActualWidth/2,pic.ActualHeight/2),box))==pic)+" 是否为图片 "+(pic.Child is Image)+" 尺寸 "+pic.ActualWidth+"x"+pic.ActualHeight+" 失败信息 "+(pic.Child is Image?"":pic.ToolTip));
                                }
                            }
                            foreach(System.Text.RegularExpressions.Match tag in System.Text.RegularExpressions.Regex.Matches(richText,@"(?i)<img\b[^>]*>"))
                            {
                                var attrs=System.Text.RegularExpressions.Regex.Matches(tag.Value,@"(?i)\b([\w-]+)\s*=").Cast<System.Text.RegularExpressions.Match>().Select(m=>m.Groups[1].Value);
                                var src=System.Text.RegularExpressions.Regex.Match(tag.Value,@"(?i)\bsrc=""([^""]+)""").Groups[1].Value;
                                Uri address;
                                if(Uri.TryCreate(new Uri(api.Url),System.Net.WebUtility.HtmlDecode(src),out address))
                                {
                                    var route=System.Text.RegularExpressions.Regex.Replace(address.AbsolutePath,@"(?i)[0-9a-f]{7,}|\d+|[^/]{16,}\.(?:png|jpg|gif)", "#");
                                    Console.WriteLine("图片路由 "+route+" 参数 "+String.Join(",",address.Query.TrimStart('?').Split('&').Select(x=>x.Split('=')[0])));
                                    Console.WriteLine("百分号解码匹配文件名 "+t.Files.Any(x=>Uri.UnescapeDataString(src).Contains(x.Name)));
                                }
                                Console.WriteLine("图片属性 "+String.Join(",",attrs.Take(15))+" 匹配附件名 "+t.Files.Any(x=>tag.Value.Contains(x.Name))+" 匹配编号 "+t.Files.Any(x=>tag.Value.Contains(x.Id))+" 同站 "+tag.Value.Contains(api.Url));
                            }
                            outline("描述源码",t.Raw);outline("富文本",t.RichDescription);outline("纯文本",t.Description);
                            foreach(var n in t.Notes.GroupBy(x=>x.Kind))outline(n.Key,String.Join("\n",n.Select(x=>x.Body)));
                        }
                        inspect("原始描述",t.Raw);inspect("显示描述",t.Description);inspect("字段",t.Product+t.Config+t.Release+t.Parent+t.Summary+t.Components+t.Labels);
                        foreach(var notes in t.Notes.GroupBy(x=>x.Kind))inspect(notes.Key,String.Join(" ",notes.Select(x=>JiraRich.Plain(x.Body))));
                    }
                    Console.WriteLine("只读抽查工单数 "+count);
                    return 0;
                }
                if(args.Length==2 && args[0]=="preview-card-check")
                {
                    var records=FlowItem.History(args[1],pageSize:80,summarized:new HashSet<string>());
                    var pages=records.Where(x=>x.Summary!=null).SelectMany(x=>x.Summary.Pages).ToList();
                    Console.WriteLine("有预览的轮次 "+records.Count(x=>x.Summary!=null && x.Summary.Pages.Count!=0)+"，预览卡 "+pages.Count+"，本地端口 "+String.Join("、",pages.Where(x=>x.Address.IsLoopback).Select(x=>x.Address.Port)));
                    return pages.Count>0?0:3;
                }
                if(args.Length==2 && args[0]=="jira-layout-check" && JiraClient.ValidKey(args[1]))
                {
                    var saved=Preferences.Load(Path.Combine(Store.SettingsDir,"preferences.json"));
                    if(!saved.AutoLogin || String.IsNullOrEmpty(saved.Secret))return 2;
                    var api=new JiraClient(saved.Site,saved.User,saved.Password());
                    var issue=api.Details(args[1]);
                    Console.WriteLine((issue.DetailFields==null?"接口回退":"网页")+" "+String.Join("、",
                        (issue.DetailFields??IssueDetailField.Fallback(issue)).Select(x=>x.Label+"("+x.Id+")")));
                    return issue.DetailFields==null?3:0;
                }
                if(args.Length==2 && args[0]=="jira-card-check" && JiraClient.ValidKey(args[1]))
                {
                    var saved=Preferences.Load(Path.Combine(Store.SettingsDir,"preferences.json"));
                    if(!saved.AutoLogin || String.IsNullOrEmpty(saved.Secret))return 2;
                    var api=new JiraClient(saved.Site,saved.User,saved.Password());
                    var issue=api.Details(args[1]);
                    var writer=issue.Notes.Select(x=>x.Person).FirstOrDefault(x=>x!=null);
                    foreach(var seed in new[]{writer,issue.Reported,issue.Assigned}.Where(x=>x!=null))
                    {
                        var profileData=api.UserDetails(seed).Result;
                        Uri avatar;
                        bool same=Uri.TryCreate(profileData.Avatar,UriKind.Absolute,out avatar) && avatar.Authority==new Uri(api.Url).Authority;
                        Console.WriteLine("姓名 "+!String.IsNullOrEmpty(profileData.Name)+" 邮箱 "+!String.IsNullOrEmpty(profileData.Email)+
                            " 时区 "+!String.IsNullOrEmpty(profileData.Zone)+" 同站 "+same+" 解码 "+(profileData.Photo!=null));
                    }
                    return 0;
                }
                if(args.Length==1 && args[0]=="jira-recommendations-check")
                {
                    var saved=Preferences.Load(Path.Combine(Store.SettingsDir,"preferences.json"));
                    if(!saved.AutoLogin || String.IsNullOrEmpty(saved.Secret))return 2;
                    JiraBoard.CheckRecommendationQueries(new JiraClient(saved.Site,saved.User,saved.Password()));
                    return 0;
                }
                if(args.Length>1 && args[0]=="jira-image-check" && args.Skip(1).All(JiraClient.ValidKey))
                {
                    var saved=Preferences.Load(Path.Combine(Store.SettingsDir,"preferences.json"));
                    if(!saved.AutoLogin || String.IsNullOrEmpty(saved.Secret))return 2;
                    var api=new JiraClient(saved.Site,saved.User,saved.Password());
                    foreach(string key in args.Skip(1))
                    {
                        try{Console.WriteLine("逐像素匹配数 "+api.CheckImagePixels(key));}
                        catch(Exception ex){Console.WriteLine("检查失败 "+ex.GetType().Name);return 1;}
                    }
                    return 0;
                }
                if(args.Contains("jira-files"))
                {
                    var saved=Preferences.Load(Path.Combine(Store.SettingsDir,"preferences.json"));
                    if(!saved.AutoLogin || String.IsNullOrEmpty(saved.Secret)){Console.WriteLine("没有启用自动登录的账号");return 0;}
                    var api=new JiraClient(saved.Site,saved.User,saved.Password());
                    api.Login();
                    var recent=api.Search("assignee = currentUser() AND attachments IS NOT EMPTY ORDER BY updated DESC");
                    var sample=recent.Rows.Take(5).Select(x=>api.Details(x.Key)).FirstOrDefault(t=>t.Files.Any(a=>a.IsImage && a.Size>0 && a.Size<8388608));
                    if(sample==null){Console.WriteLine("近期分配给我的附件中没有适合预览的图像");return 0;}
                    var photo=sample.Files.First(a=>a.IsImage && a.Size>0 && a.Size<8388608);
                    Assert(api.Preview(photo,false).PixelWidth>0,"实际 Jira 图片原件下载、长度核对与解码");
                    Assert(api.Preview(photo,true).PixelHeight>0,"实际 Jira 附件缩略图加载");
                    Console.WriteLine("工单描述包含图片 "+sample.RichDescription.Contains("<img"));
                    Console.WriteLine("经办人初始建议是否有结果 "+(api.Assignable(sample.Key,"").Count>0));
                    return 0;
                }
                if(args.Contains("shared"))
                {
                    var active=Store.Load().Current.FirstOrDefault(x=>x.Status=="inProgress");
                    if(active!=null)
                    {
                        Console.WriteLine("活动会话共享状态 "+SharedServer.Inspect(active.Id));
                        var cfg=TurnSettings.Read(active.Id,active.Turn);
                        Console.WriteLine("模型 "+TurnSettings.Label(cfg.Model)+" · "+cfg.Effort+" · "+cfg.Reviewer);
                        var flow=FlowItem.History(active.Id);
                        Console.WriteLine("可查看条目 "+flow.Count+"，含图条目 "+flow.Count(x=>x.Images.Length>0));
                    }
                    var models=SharedServer.Models();
                    Assert(models.Count>0,"通过本机共享服务读取可用模型 "+models.Count+" 个，有强度的模型 "+models.Count(x=>SharedServer.Rows(x,"supportedReasoningEfforts").Any()));
                    return 0;
                }
                if(args.Length==2 && args[0]=="integration") { Integration(args[1]); return 0; }
                if(args.Contains("live") || args.Contains("fixture"))
                {
                    if(args.Contains("live"))
                    {
                        string stamp=Path.Combine(Store.SettingsDir,"since.txt");
                        Store.Since=File.Exists(stamp) ? long.Parse(File.ReadAllText(stamp)) : Store.Now;
                        var saved=Preferences.Load(Path.Combine(Store.SettingsDir,"preferences.json"));
                        if(!String.IsNullOrEmpty(saved.Secret))Assert(saved.Password().Length>0,"本机 Jira 账号可以解密，仅检查不联网");
                        Console.WriteLine("可识别的项目目录数："+Store.Projects().Count);
                        Assert(File.Exists(Conversation.Executable()),"本机 Codex 对话服务可用");
                    }
                    var snapshot=Store.Load();
                    var data=snapshot.Current;
                    foreach(Group group in Enum.GetValues(typeof(Group)))
                        Console.WriteLine(group+"="+data.Count(x=>x.Category(now)==group));
                    Assert(data.Select(e=>e.Id).Distinct().Count()==data.Count,"会话去重");
                    if(args.Contains("live"))Console.WriteLine("历史工单关联 "+data.Count(x=>x.Issue!=null)+"，任务中心运行中 "+data.Count(x=>x.Owned && x.Status=="inProgress"));
                    if(args.Contains("live") && data.Count>0)
                        Console.WriteLine("读取可见流程条目数："+FlowItem.History(data.First().Id).Count);
                    if(args.Contains("fixture"))
                    {
                        string historyId="11111111-1111-1111-1111-111111111111";
                        var collected=new List<long>();long? cursor=null;
                        while(true)
                        {
                            var batch=FlowItem.History(historyId,cursor,64);
                            if(batch.Count==0)break;
                            collected.InsertRange(0,batch.Select(x=>x.Ordinal));cursor=batch[0].Ordinal;
                        }
                        Assert(collected.SequenceEqual(Enumerable.Range(0,357).Select(x=>(long)x)) && FlowItem.History(historyId).Count==357,"全部 357 条执行步骤分页至首条，没有重复或遗漏");
                        string resultId="22222222-2222-2222-2222-222222222222";
                        var result=FlowItem.History(resultId,null,1,null,new HashSet<string>()).Single().Summary;
                        Assert(result!=null && result.Files.Count==1 && result.Files[0].Patches.Count==2 &&
                            result.Added==2 && result.Deleted==1 && result.Pages.Single().Title=="preview",
                            "只读最后一条答复仍按轮次合并前页补丁，排除失败和其他轮次，恢复预览链接");
                        Assert(FlowItem.History(resultId,null,0,null,new HashSet<string>{"turn-a"}).All(x=>x.Summary==null),
                            "已呈现轮次刷新不重复读取摘要，中间消息不显示摘要");
                        Assert(data.Count==6,"归档、子任务、过期轮次过滤");
                        var workspaceEntries=Store.WorkspaceHistory();
                        Assert(workspaceEntries.Count==4 && workspaceEntries.All(e=>e.Ended && !e.Unread) &&
                            workspaceEntries.Any(e=>e.End<now-86400 && data.All(x=>x.Id!=e.Id)),"工作区包含已读旧对话，排除已归档、子任务和旧轮次");
                        Assert(data[0].Project=="示例项目" && data[0].Title=="新标题","项目映射及会话名优先");
                        Assert(data.Count(x=>x.Category(now)==Group.Running)==1,"排除历史执行中");
                        Assert(data.Count(x=>x.Category(now)==Group.Review)==3,"待处理及异常");
                        Assert(data.Any(x=>x.Request=="待批准权限") && data.Any(x=>x.Request=="待补充或选择"),"等待审批和结构化提问");
                        Assert(data[0].Request==null,"已回复的问题不重复提醒");
                        Assert(data.Count(x=>x.Status=="completed" && x.Unread)==1 && data[data.Count-2].Unread && !data.Last().Unread,"未确认保留跨日且排在已读前面");
                        Assert(data.Single(x=>x.Status=="interrupted").NeedsAttention,"已中断且尚未查看的对话也需要查看");
                        Assert(data.Last().Status=="completed","最近完成排序");
                        Assert(snapshot.Ended.Count(x=>x.Status=="completed")==3,"保留被下一轮替代的完成记录并过滤归档、子任务");
                        Store.Since=now-120;
                        Assert(Store.Load().Current.Count(x=>x.Status=="completed")==1,"统计起点之前的未读不再进入计数");
                        Store.Since=now;
                        Assert(Store.Load().Current.All(x=>x.Status=="inProgress"),"仅保留在执行中的旧任务");
                        Store.Since=0;
                        CheckStartup();
                    }
                    return 0;
                }
                new Application();
                var p=new Panel("fixture-sample.json");
                var demo=new List<Entry>();
                string[] titles={"优化 BOM 表格的批量编辑体验","排查移动端课程提醒的重复推送问题和日期边界","检查接口的异常响应","修复权限切换后的菜单状态","更新组件单元测试"};
                string[] projects={"example-frontend","sample-calendar","backend-service","admin-console","web-components"};
                for(int i=0;i<5;i++) demo.Add(new Entry { Id=Guid.NewGuid().ToString(),Title=titles[i],Project=projects[i],Start=now-125-i*56,End=now-i*300,Turn="1",Status=i<2?"inProgress":(i==2?"failed":"completed") });
                Assert(demo[0].Time(now)=="02:05","计时格式");
                demo[3].Unread=true;
                Assert(Store.ReplyHint("请你确认方案。")!=null && Store.ReplyHint("已完成。")==null,"普通文本询问提示");
                Assert(demo[0].Link=="codex://threads/"+demo[0].Id,"会话链接");
                Assert(demo[0].Category(now+3600)==Group.Review,"超时标记");
                Assert(Store.Normalize(@"\\?\D:\code\sample\") == @"D:\code\sample","路径标准化");
                demo[3].Issue=new IssueLink{Key="APP-101",Scope="test",Summary="修复权限切换后的菜单状态"};
                demo[3].Title="Jira   APP-101   修复权限切换后的菜单状态";
                var iconPath=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","obj","TaskCenterBlue.ico");
                ImageSource normalIcon=File.Exists(iconPath)?(ImageSource)new IconBitmapDecoder(new Uri(Path.GetFullPath(iconPath)),
                    BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames.Last():
                    new DrawingImage(new GeometryDrawing(Brushes.SteelBlue,null,new RectangleGeometry(new Rect(0,0,32,32))));
                p.Window.Icon=normalIcon;
                p.Draw(demo,now);
                var iconBar=new StackPanel{Orientation=Orientation.Horizontal,Background=Brushes.White};
                foreach(int amount in new[]{0,1,2,12,100})
                    iconBar.Children.Add(JiraBoard.BadgePreview(normalIcon,amount));
                iconBar.Measure(new Size(320,64));iconBar.Arrange(new Rect(iconBar.DesiredSize));
                CaptureElement(iconBar,"TaskbarCounts",2);
                var workingIcon=p.Window.TaskbarItemInfo.Overlay;
                var countText=(TextBlock)p.Window.FindName("BadgeText");
                var badgeBox=(Border)p.Window.FindName("Badge");
                Assert(workingIcon is DrawingImage && p.Window.Icon==normalIcon && countText.Text=="1","任务栏右上角和小方块只计一条已结束未查看的会话");
                p.Draw(demo.Concat(new[]{new Entry{Id=demo[3].Id,Status="completed",Unread=true,Request="待确认方案"}}).ToList(),now);
                Assert(p.Window.TaskbarItemInfo.Overlay==workingIcon && countText.Text=="1","同一会话有多种提醒也只计一次");
                demo[0].Request="待批准权限";demo[1].Request="待补充或选择";
                p.Draw(demo,now);
                Assert(countText.Text=="3" && p.Window.TaskbarItemInfo.Overlay!=workingIcon,"待批准和待补充信息的对话也计入两处角标");
                p.LocalRequest(demo[0].Id,"待批准权限",demo[0].Title);
                Assert(countText.Text=="3","实时权限请求与数据库记录去重");
                demo[0].Request=null;demo[1].Request=null;p.Draw(demo,now);
                p.LocalRequest(demo[0].Id,null,null);
                Assert(countText.Text=="1","权限处理完毕只保留未读会话");
                Assert(demo[3].Category(now)==Group.Verify && demo[4].Category(now)==Group.Done,"已完成的 Jira 对话与普通会话分组");
                demo[3].Unread=false;p.Draw(demo,now);
                Assert(badgeBox.Visibility==Visibility.Collapsed && p.Window.Icon==normalIcon && p.Window.TaskbarItemInfo.Overlay==null,"已读后隐藏两处角标，单纯执行和待验证不计数");
                var verify=(Button)p.Window.FindName("Verify");
                verify.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(verify.Content.ToString()=="待验证 1" && ((StackPanel)p.Window.FindName("Rows")).Children.OfType<Button>().Count()==1,"已查看仍保留在待验证页签");
                Snapshot(p.Window,"VerifyCards");
                verify.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(p.Window.ResizeMode==ResizeMode.CanMinimize && p.Window.ShowInTaskbar,"无边框窗口保留系统最小化能力");
                Assert(((StackPanel)p.Window.FindName("WindowCommands")).Children.OfType<Button>().Select(x=>x.Name).SequenceEqual(new[]{"Minimize","Maximize","Quit"}),"标题栏仅保留最小化、最大化和关闭按钮");
                var headerMenu=((Border)p.Window.FindName("Header")).ContextMenu;
                Assert(!p.Window.Topmost && p.Window.FindName("Pin")==null && headerMenu.Items.OfType<MenuItem>().All(x=>!Convert.ToString(x.Header).Contains("置顶")),"普通窗口取消手动置顶和对应菜单");
                var sampleLabel=new TextBlock{Text="状态",TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,LineHeight=20,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,MaxHeight=80};
                sampleLabel.Measure(new Size(100,80));sampleLabel.Arrange(new Rect(0,0,100,80));
                Assert(JiraBoard.FitsLabel(sampleLabel),"完整的短文本无需悬浮提示");
                sampleLabel.Text=new string('长',100);sampleLabel.Measure(new Size(100,80));sampleLabel.Arrange(new Rect(0,0,100,80));
                Assert(!JiraBoard.FitsLabel(sampleLabel),"四行显示不全时保留完整内容提示");
                p.Draw(demo,now+3);
                ((TextBlock)p.Window.FindName("Sync")).Text="演示数据  ·  每 3 秒刷新";
                Snapshot(p.Window,"Preview");
                var tab=(Button)p.Window.FindName("Running");
                tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var rows=(StackPanel)p.Window.FindName("Rows");
                Assert(rows.Children.OfType<Button>().Count()==2,"按状态筛选");
                tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(rows.Children.OfType<Button>().Count()==5,"恢复全部");
                p.Resize(new Rect(20,20,380,540));
                p.ToggleMaximize();
                Assert(p.Window.Width>=380 && System.Windows.Automation.AutomationProperties.GetName((Button)p.Window.FindName("Maximize"))=="还原窗口","最大化填满屏幕工作区");
                p.ToggleMaximize();
                Assert(p.Window.Width==380 && p.Window.Height==540,"还原至最大化前的尺寸");
                p.Draw(demo,now);
                var minimize=(Button)p.Window.FindName("Minimize");
                var pointer=System.Windows.Forms.Cursor.Position;
                var monitor=System.Windows.Forms.Screen.FromPoint(pointer).WorkingArea;
                var scale=SystemParameters.PrimaryScreenWidth/System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width;
                var available=new Rect(monitor.X*scale,monitor.Y*scale,monitor.Width*scale,monitor.Height*scale);
                var target=Panel.SquareBounds(available,new Point(pointer.X*scale,pointer.Y*scale));
                minimize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(Math.Abs(p.Window.Left-target.Left)<1 && Math.Abs(p.Window.Top-target.Top)<1,"缩小按钮将方块置于鼠标所在显示器的点击位置");
                Assert(p.Window.Width==76 && p.Window.Height==76,"小方块尺寸");
                Snapshot(p.Window,"Mini");
                var squareHeader=(Border)p.Window.FindName("Header");
                Action<int> squarePress=count=>{
                    var down=new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,System.Windows.Input.MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonDownEvent};
                    down.GetType().GetProperty("ClickCount").SetValue(down,count,null);
                    squareHeader.RaiseEvent(down);
                    squareHeader.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,System.Windows.Input.MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonUpEvent});
                };
                squarePress(1);
                Assert(p.Window.Width==76 && p.Window.Height==76 && Math.Abs(p.Window.Left-target.Left)<1 && Math.Abs(p.Window.Top-target.Top)<1,"单击小方块保持原尺寸和位置");
                squarePress(1);
                Assert(p.Window.Width==76 && p.Window.Topmost && ((Grid)p.Window.FindName("Square")).ToolTip==null && squareHeader.ToolTip==null,"仅小方块自动置顶且方块图标和背景均无悬浮提示");
                var counter=(Border)p.Window.FindName("Badge");
                Assert(counter.Width==counter.Height && counter.CornerRadius.TopLeft>=counter.Width/2 && counter.ToolTip is TextBlock &&
                    ((TextBlock)counter.ToolTip).Text.Length>4,"方块角标为正圆且单独显示计数含义与任务详情");
                p.Configure(p.Notify);
                Assert(p.Window.Topmost,"修改提醒不会取消小方块置顶");
                squarePress(2);
                var desktop=(FrameworkElement)p.Window.FindName("Desktop");
                var cards=(Grid)p.Window.FindName("Tabs");
                Assert(!p.Window.Topmost && desktop.Visibility==Visibility.Visible && cards.Visibility==Visibility.Collapsed,"双击恢复完整工作台并取消置顶");
                var originalBoard=p.Board;
                p.Resize(new Rect(0,0,380,700));Snapshot(p.Window,"CompactStatus");
                Assert(cards.Children.OfType<Button>().Select(b=>Grid.GetRow(b)).Distinct().Count()==2 &&
                    cards.Children.OfType<Button>().All(b=>b.ActualWidth>=90 && b.Content.ToString().IndexOf('\n')<0),"窄卡片状态分成两行，名称和数量完整显示");
                p.Resize(new Rect(0,0,900,510));
                Assert(desktop.Visibility==Visibility.Visible,"单独调低高度保持工作台");
                p.Resize(new Rect(0,0,899,760));
                Assert(desktop.Visibility==Visibility.Collapsed && cards.Visibility==Visibility.Visible && p.Window.Height==760,"只拖窄宽度即切换任务卡片，高度不变");
                originalBoard.ReportResult("已复制标题");
                Snapshot(p.Window,"CompactResult");
                var compactToast=(Grid)originalBoard.Root.FindName("ErrorToast");
                Assert(compactToast.Visibility==Visibility.Visible && ((FrameworkElement)compactToast.Parent).Visibility==Visibility.Visible && compactToast.ActualWidth>=324,"任务卡片也显示操作结果");
                ((Button)originalBoard.Root.FindName("DismissToast")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                p.Resize(new Rect(0,0,900,760));
                Assert(desktop.Visibility==Visibility.Visible && cards.Visibility==Visibility.Collapsed && p.Board==originalBoard,"拉宽时恢复原有工作台实例");
                var primary=System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
                var center=new System.Drawing.Point(primary.Left+primary.Width/2,primary.Top+primary.Height/2);
                var original=Panel.ClampWindow(SystemParameters.WorkArea,32,48,1220,760);
                p.Resize(original);
                p.Minify(center);
                Assert(Math.Abs(p.Window.Left+38-center.X*scale)<1 && Math.Abs(p.Window.Top+38-center.Y*scale)<1,"方块以点击位置为中心");
                squarePress(2);
                Assert(p.Window.Width==76,"缩小按钮和小方块各点一次不恢复工作台");
                squarePress(1);squarePress(2);
                Assert(p.Window.Left==original.Left && p.Window.Top==original.Top && p.Window.Width==original.Width && p.Window.Height==original.Height,"双击方块恢复工作台原位置和尺寸");
                p.ToggleMaximize();p.Minify(center);squarePress(1);squarePress(2);
                Assert(System.Windows.Automation.AutomationProperties.GetName((Button)p.Window.FindName("Maximize"))=="还原窗口","最大化后双击方块直接恢复最大化");
                p.ToggleMaximize();
                Assert(!p.Window.Topmost,"从最大化方块恢复后不再置顶");
                p.Expand();p.Minify();p.Unminify();
                Assert(p.Window.Width==Math.Min(1220,SystemParameters.WorkArea.Width),"从卡片展开保留上次工作台宽度");
                p.Options.MinimizeToTaskbar=true;
                minimize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(p.Window.WindowState==WindowState.Minimized && p.Window.Width>76,"设置为任务栏最小化");
                p.Window.WindowState=WindowState.Normal;
                p.Resize(new Rect(0,0,1220,760));
                var view=p.Board.ActiveChat;
                ((TextBlock)view.Root.FindName("Location")).Text=@"D:\code\CodexWorktrees\APP-101-demo";
                view.SampleComposer();
                var localPhoto=@"C:\demo\shot (1).png";
                Assert(ChatImages.Clean(localPhoto)=="" && ChatImages.Sources(localPhoto).Single()==localPhoto &&
                    ChatImages.Sources("![图]("+localPhoto+")").Single()==localPhoto,"独立图片地址和带括号的图片链接均转为图片");
                view.Add("你","1","请检查筛选切换后勾选状态丢失的问题。");
                view.Add("Codex","2","我会先沿着表格的选中事件检查状态更新，再验证跨页选择。");
                view.Add("步骤","3","执行命令   ·   完成");
                view.Add("步骤","4","修改文件   ·   完成");
                view.Add("增量","browser","::brow");
                view.Add("增量","browser","ser-complete{title=\"测试\"}");
                view.Add("Codex","browser","::browser-complete{title=\"测试\"}");
                var steps=((StackPanel)view.Root.FindName("History")).Children.OfType<Expander>().Last();
                Assert(!steps.Header.ToString().Contains("浏览器操作") &&
                    ((StackPanel)view.Root.FindName("History")).Children.OfType<ContentPresenter>().Count(c=>Equals(c.Content,"测试"))==1,
                    "浏览器完成摘要位于折叠操作之外");
                view.Add("Codex","5","表格会按行标识恢复勾选。切换筛选条件后，之前选中的行仍会保留。");
                Snapshot(p.Window,"Chat");
                System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                var pump=new DispatcherFrame();
                var detailCheck=view.Root.Dispatcher.InvokeAsync(async()=>{try{await view.CheckDetails(p.Window,Snapshot);}finally{pump.Continue=false;}});
                Dispatcher.PushFrame(pump);detailCheck.Task.Result.GetAwaiter().GetResult();
                var plansWindow=new Panel(Path.Combine(Path.GetTempPath(),"plans-"+Guid.NewGuid().ToString("N")+".json"));
                plansWindow.Resize(new Rect(0,0,1250,790));
                plansWindow.Board.CheckPlans(plansWindow.Window,Snapshot);
                plansWindow.Board.CheckPendingLink();
                plansWindow.Board.Dispose();InlinePrompt.Owner=p;
                TestChat();TestSteer();TestEventPump();
                p.Draw(new List<Entry>(),now);
                Assert(p.Window.Icon==normalIcon,"运行结束后恢复原任务栏图标");
                Assert(rows.Children.Count==1,"空列表");
                var area=new Rect(-1920,-100,1920,1040);
                var initial=new Rect(-1520,80,940,700);
                Assert(Panel.ResizeBounds(initial,"LT",-2000,-2000).TopLeft==new Point(-3520,-1920) &&
                    Panel.ResizeBounds(initial,"RB",2000,2000).BottomRight==new Point(1420,2780),"普通窗口四边允许跨屏拉伸");
                Assert(Panel.ResizeBounds(initial,"RT",-1000,2000).Size==new Size(380,290),"反向拖动限制到最小卡片");
                var cross=new Rect(-150,18,420,480);
                Assert(Panel.ResizeBounds(cross,"B",0,10)==new Rect(-150,18,420,490),"跨屏窄卡片拉伸不改变横坐标");
                var rect=Panel.ClampWindow(area,1200,-420,380,540);
                Assert(rect.Top==area.Top && rect.Right==area.Right,"副屏右上边界");
                rect=Panel.ClampWindow(area,-2411,1500,380,76);
                Assert(rect.Left==area.Left && rect.Bottom==area.Bottom,"小方块左下边界");
                Assert(Panel.SquareBounds(area,new Point(-990,220))==new Rect(-1028,182,76,76),"负坐标副屏点击位置");
                Assert(Panel.SquareBounds(area,area.TopRight).TopRight==area.TopRight && Panel.SquareBounds(area,area.BottomLeft).BottomLeft==area.BottomLeft,"靠近屏幕边缘时方块仍完整可见");
                var tracker=new CompletionTracker();
                var old=new Entry{Id="a",Turn="1",End=now-200,Status="completed"};
                Assert(!tracker.Collect(new[]{old}).Any(),"不补发历史消息");
                var completed=new Entry{Id="a",Turn="2",End=Store.Now,Status="completed"};
                var second=new Entry{Id="a",Turn="3",End=Store.Now,Status="completed"};
                Assert(tracker.Collect(new[]{old,completed,second}).Count()==2,"短任务及同会话多轮都通知");
                Assert(!tracker.Collect(new[]{completed,second}).Any(),"相同轮次只通知一次");
                var notice=p.CreateNotice(demo.Last());
                Assert(!notice.ShowActivated && notice.Topmost,"提醒不抢焦点");
                Snapshot(notice,"Notice");
                if(args.Contains("ui")) return 0;
                var id=Guid.NewGuid();
                var signal=new System.Threading.ManualResetEvent(false);
                PermissionBridge.Listen(value=>{if(value==id.ToString()) signal.Set();});
                var start=new System.Diagnostics.ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"CodexTaskCenter.exe"),"--permission"){
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
                };
                using(var child=System.Diagnostics.Process.Start(start))
                {
                    child.StandardInput.WriteLine("{\"hook_event_name\":\"PermissionRequest\",\"session_id\":\""+id+"\"}");
                    child.StandardInput.Close();
                    Assert(child.WaitForExit(4000) && child.ExitCode==0 && child.StandardOutput.ReadToEnd()=="","钩子无审批输出");
                    Assert(signal.WaitOne(2000),"钩子转发会话编号");
                }
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
