using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskCenter
{
    // 卡片与触发姓名在不同窗口里。允许指针经过两者之间的间隙，卡片内的操作不会穿透到工单。
    sealed partial class PersonCard
    {
        static readonly DependencyProperty PersonProperty=DependencyProperty.RegisterAttached(
            "Person",typeof(JiraPerson),typeof(PersonCard),new PropertyMetadata(null,Changed));
        internal static void Set(DependencyObject target,JiraPerson person){target.SetValue(PersonProperty,person);}
        internal static JiraPerson Get(DependencyObject target){return (JiraPerson)target.GetValue(PersonProperty);}
        static void Changed(DependencyObject target,DependencyPropertyChangedEventArgs args)
        {
            var previous=args.OldValue as JiraPerson;
            var next=args.NewValue as JiraPerson;
            if(previous!=null && next!=null && previous.Api==next.Api && !String.IsNullOrEmpty(next.Account) &&
                previous.Account==next.Account && previous.Name==next.Name && previous.Email==next.Email)return;
            if(current!=null && current.anchor==target)current.Close();
            if(pending!=null && pending.anchor==target)pending.Close();
            var element=(IInputElement)target;
            if(args.OldValue!=null)element.MouseEnter-=Enter;
            if(args.NewValue!=null)element.MouseEnter+=Enter;
        }
        internal static Style LinkStyle()
        {
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(PersonProperty,new System.Windows.Data.Binding("Tag"){RelativeSource=System.Windows.Data.RelativeSource.Self}));
            return style;
        }

        static PersonCard current,pending;
        readonly IInputElement anchor;
        readonly JiraPerson seed;
        readonly Window owner;
        readonly DispatcherTimer timer=new DispatcherTimer();
        readonly Popup popup=new Popup{AllowsTransparency=true,Placement=PlacementMode.Custom,StaysOpen=true,
            CustomPopupPlacementCallback=JiraPerson.Positions};
        Border view;
        DateTime minute;
        string zone;
        static void Enter(object sender,MouseEventArgs e)
        {
            if(e.LeftButton!=MouseButtonState.Released)return;
            if(pending!=null)pending.Close();
            if(current!=null && current.anchor==sender){current.Schedule(1000);return;}
            var target=(DependencyObject)sender;
            Window owner=Window.GetWindow(target);
            if(owner==null || Get(target)==null)return;
            // 移向卡片时可能经过下一行姓名，停留在新姓名上才切换。
            pending=new PersonCard(owner,(IInputElement)target,Get(target));
            pending.Schedule(300);
        }
        PersonCard(Window window,IInputElement target,JiraPerson person)
        {
            anchor=target;seed=person;owner=window;
            anchor.MouseLeave+=Leave;
            owner.PreviewMouseDown+=Outside;
            owner.PreviewMouseWheel+=Outside;
            owner.PreviewKeyDown+=KeyDown;
            owner.Deactivated+=Dismiss;
            owner.LocationChanged+=Dismiss;
            owner.SizeChanged+=Dismiss;
            owner.Closed+=Dismiss;
            timer.Tick+=Tick;
        }
        void Schedule(int delay)
        {
            timer.Stop();timer.Interval=TimeSpan.FromMilliseconds(delay);timer.Start();
        }
        void Leave(object sender,MouseEventArgs e)
        {
            if(!popup.IsOpen){Close();return;}
            Schedule(260);
        }
        // 弹层出现或头像加载时，WPF 可能短暂向姓名和卡片同时发送离开事件。
        // 按两个窗口各自的实际位置复核，并保留从姓名移入卡片的短通道。
        static bool Contains(Point p,Rect name,Rect card,double gap)
        {
            if(card.IsEmpty)return name.Contains(p);
            card.Inflate(1,1);
            if(card.Contains(p))return true;
            if(name.IsEmpty)return false;
            name.Inflate(1,1);
            if(name.Contains(p))return true;
            var near=name;
            near.Inflate(gap,gap);
            if(!near.Contains(p))return false;
            bool across=p.X>=name.Left && p.X<=name.Right && p.X>=card.Left && p.X<=card.Right;
            bool along=p.Y>=name.Top && p.Y<=name.Bottom && p.Y>=card.Top && p.Y<=card.Bottom;
            return (across && ((p.Y>name.Bottom && p.Y<card.Top) || (p.Y<name.Top && p.Y>card.Bottom))) ||
                (along && ((p.X>name.Right && p.X<card.Left) || (p.X<name.Left && p.X>card.Right)));
        }
        bool OverCard()
        {
            if(!popup.IsOpen || view==null || !view.IsVisible || !owner.IsVisible)return false;
            if(PresentationSource.FromVisual(view)==null || PresentationSource.FromVisual(owner)==null)return false;
            if(view.IsMouseOver)return true;
            var card=new Rect(owner.PointFromScreen(view.PointToScreen(new Point())),
                owner.PointFromScreen(view.PointToScreen(new Point(view.ActualWidth,view.ActualHeight))));
            var element=anchor as UIElement;
            var name=element==null?popup.PlacementRectangle:element.IsVisible?
                new Rect(element.TranslatePoint(new Point(),owner),element.RenderSize):Rect.Empty;
            return Contains(Mouse.GetPosition(owner),name,card,7);
        }
        void Outside(object sender,MouseEventArgs e)
        {
            if(view==null || !view.IsMouseOver)Close();
        }
        void KeyDown(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.Escape){e.Handled=true;Close();}
        }
        void Dismiss(object sender,EventArgs e){Close();}
        void Close()
        {
            if(current==this)current=null;
            if(pending==this)pending=null;
            timer.Stop();
            anchor.MouseLeave-=Leave;
            owner.PreviewMouseDown-=Outside;
            owner.PreviewMouseWheel-=Outside;
            owner.PreviewKeyDown-=KeyDown;
            owner.Deactivated-=Dismiss;
            owner.LocationChanged-=Dismiss;
            owner.SizeChanged-=Dismiss;
            owner.Closed-=Dismiss;
            popup.IsOpen=false;
        }
        async void Tick(object sender,EventArgs e)
        {
            timer.Stop();
            if(!anchor.IsMouseOver && !OverCard()){Close();return;}
            if(popup.IsOpen)
            {
                if(DateTime.UtcNow>=minute)ShowTime();
                Schedule(1000);return;
            }
            if(pending!=this || (current!=null && current.OverCard())){Close();return;}
            if(current!=null)current.Close();
            pending=null;current=this;
            var element=anchor as UIElement;
            popup.PlacementTarget=element??owner;
            if(element==null)
            {
                var mouse=Mouse.GetPosition(owner);
                popup.PlacementRectangle=new Rect(mouse.X-5,mouse.Y-9,10,18);
            }
            BuildView(Clipboard.SetText,mail=>PersonContact.ChooseMailApp(owner,mail));
            popup.IsOpen=true;Schedule(1000);
            if(seed.Api==null)return;
            try
            {
                var person=await seed.Api.UserDetails(seed);
                if(current==this && popup.IsOpen)Show(person);
            }
            catch(Exception){/* 网络暂不可用时保留工单已有信息。 */}
        }
        void BuildView(Action<string> copy,Func<string,bool> chooseMail)
        {
            using(var stream=typeof(PersonCard).Assembly.GetManifestResourceStream("PersonCard.xaml"))
                view=(Border)XamlReader.Load(stream);
            popup.Child=view;
            view.MouseEnter+=(a,b)=>Schedule(1000);
            view.MouseLeave+=Leave;
            view.PreviewKeyDown+=KeyDown;
            Control<Button>("CopyName").Click+=(a,b)=>Copy((Button)a,Control<TextBlock>("PersonName").Text,copy);
            Control<Button>("CopyEmail").Click+=(a,b)=>Copy((Button)a,Control<TextBlock>("Address").Text,copy);
            Control<Button>("Email").Click+=(a,b)=>{
                if(!chooseMail(Control<TextBlock>("Address").Text))
                    ReportContactError("无法打开邮件应用选择器",new InvalidOperationException("请复制邮箱地址后在邮件应用中打开。"));
            };
            Show(seed);
        }
        T Control<T>(string name){return (T)view.FindName(name);}
        static void ReportContactError(string title,Exception ex)
        {
            if(InlinePrompt.Owner!=null && InlinePrompt.Owner.Board!=null)InlinePrompt.Owner.Board.ReportError(title,ex);
        }
        static async void Copy(Button button,string value,Action<string> copy)
        {
            if(String.IsNullOrWhiteSpace(value))return;
            try
            {
                copy(value);button.Content="\uE73E";
                if(InlinePrompt.Owner!=null && InlinePrompt.Owner.Board!=null)
                    InlinePrompt.Owner.Board.ReportResult(button.Name=="CopyEmail"?"已复制邮箱":"已复制姓名");
            }
            catch(System.Runtime.InteropServices.ExternalException ex){ReportContactError("复制失败",ex);return;}
            await Task.Delay(1200);
            button.ClearValue(ContentControl.ContentProperty);
        }
        void Show(JiraPerson person)
        {
            string name=String.IsNullOrWhiteSpace(person.Name)?person.Account:person.Name;
            Control<TextBlock>("PersonName").Text=name;
            var avatar=Control<Border>("Avatar");
            var initial=Control<TextBlock>("Initial");
            initial.Text=String.IsNullOrEmpty(name)?"?":StringInfo.GetNextTextElement(name);
            if(person.Photo!=null)
            {
                initial.Visibility=Visibility.Collapsed;
                avatar.Background=new ImageBrush(person.Photo){Stretch=Stretch.UniformToFill};
            }
            Control<TextBlock>("Address").Text=person.Email;
            var mail=Control<Button>("Email");
            mail.Visibility=Control<Button>("CopyEmail").Visibility=String.IsNullOrWhiteSpace(person.Email)?Visibility.Collapsed:Visibility.Visible;
            mail.IsEnabled=PersonContact.MailLink(person.Email)!=null;
            zone=person.Zone;ShowTime();
        }
        void ShowTime()
        {
            bool day;
            var now=DateTime.UtcNow;
            string text=PersonContact.TimeLabel(zone,now,out day);
            minute=now.AddSeconds(60-now.Second);
            Control<StackPanel>("Time").Visibility=text==""?Visibility.Collapsed:Visibility.Visible;
            Control<TextBlock>("LocalTime").Text=text;
            Control<Border>("Sky").Background=day?Brushes.LightSkyBlue:Brushes.MidnightBlue;
            var icon=Control<TextBlock>("Luminary");
            icon.Text=day?"\uE706":"\uE708";icon.Foreground=day?Brushes.Yellow:Brushes.LightYellow;
        }
    }
}
