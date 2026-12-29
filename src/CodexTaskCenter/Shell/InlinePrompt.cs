using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Input;

namespace TaskCenter
{
    static class InlinePrompt
    {
        public static Panel Owner;
        public static bool Active {get;private set;}
        public static string EditAttachment(string name,string value)
        {
            if(Owner==null || Active)return null;
            var win=Owner.Window;
            var box=new TextBox{Style=(Style)win.FindResource("AttachmentText"),Text=value,MinHeight=120,MaxHeight=460};
            System.Windows.Automation.AutomationProperties.SetName(box,"编辑附件 "+name);
            var count=(TextBlock)win.FindName("TextCount");
            var note=(TextBlock)win.FindName("TextNote");
            var card=(Border)win.FindName("QuestionCard");
            var title=(TextBlock)win.FindName("QuestionTitle");
            var scroll=(ScrollViewer)win.FindName("QuestionScroll");
            var yes=(Button)win.FindName("Confirm");
            // 长文本仅累计本次增删量，避免每次键入都重新读取全文。
            int length=box.Text.Length;
            Action update=()=>count.Text=length.ToString("N0")+" 字符";
            box.TextChanged+=(s,e)=>{
                foreach(var change in e.Changes)length+=change.AddedLength-change.RemovedLength;
                update();
            };
            box.PreviewKeyDown+=(s,e)=>{
                if((e.Key==Key.Enter || e.Key==Key.S) && Keyboard.Modifiers==ModifierKeys.Control)
                {
                    e.Handled=true;
                    if(!e.IsRepeat)yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            };
            box.Loaded+=(s,e)=>{box.Focus();box.CaretIndex=0;box.ScrollToHome();};
            try
            {
                card.MaxWidth=800;
                title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;
                scroll.Visibility=Visibility.Collapsed;
                count.Visibility=note.Visibility=Visibility.Visible;
                yes.ToolTip="Ctrl+Enter 或 Ctrl+S";
                update();
                return Ask(name,"",box,"应用","取消")?box.Text:null;
            }
            finally
            {
                count.Visibility=note.Visibility=Visibility.Collapsed;
                scroll.Visibility=Visibility.Visible;
                title.TextWrapping=TextWrapping.Wrap;title.TextTrimming=TextTrimming.None;
                card.MaxWidth=540;yes.ToolTip=null;
            }
        }
        internal static bool ConfirmRemoval(string title,string message,string action="确认删除")
        {
            return Ask(title,message,null,action,"取消",danger:true);
        }
        internal static void Inform(string title,string message)
        {
            Show(title,message,true,accept:"知道了");
        }
        public static bool Ask(string title,string message,Control editor=null,string accept=null,string decline=null,Action discard=null,bool danger=false)
        {
            return Show(title,message,false,editor,accept,decline,discard,danger);
        }
        internal static bool AskOrPause(string title,string message,Control editor,string accept,string decline,Action pause)
        {
            return Show(title,message,false,editor,accept,decline,pause,alternate:"暂停会话");
        }
        static bool Show(string title,string message,bool notice,Control editor=null,string accept=null,string decline=null,Action discard=null,bool danger=false,string alternate=null)
        {
            if(Owner==null || Active) return false;
            Owner.Expand();
            var win=Owner.Window;
            if(((Grid)win.FindName("ImageLayer")).Visibility==Visibility.Visible)
                ((Button)win.FindName("ImageClose")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var layer=(Border)win.FindName("Overlay");
            var panel=(Grid)win.FindName("Shell");
            var slot=(ContentControl)win.FindName("Editor");
            var yes=(Button)win.FindName("Confirm");
            var no=(Button)win.FindName("Dismiss");
            var drop=(Button)win.FindName("DiscardFiles");
            var previousChoice=drop.Content;
            var previousVisibility=no.Visibility;
            var frame=new DispatcherFrame();
            bool accepted=false;
            RoutedEventHandler confirm=(s,e)=>{
                if(editor is ComboBox && String.IsNullOrWhiteSpace(((ComboBox)editor).Text)) return;
                accepted=!notice;frame.Continue=false;
            };
            RoutedEventHandler cancel=(s,e)=>frame.Continue=false;
            RoutedEventHandler skip=(s,e)=>{if(discard!=null){discard();frame.Continue=false;}};
            try
            {
                Active=true;
                panel.IsEnabled=false;
                ((TextBlock)win.FindName("QuestionTitle")).Text=title;
                ((TextBlock)win.FindName("Question")).Text=message;
                slot.Content=editor;
                yes.Style=(Style)win.FindResource(danger?"DialogDanger":"DialogPrimary");
                yes.Content=accept??(editor is ComboBox ? "回复" : "确认");
                no.Content=decline??"取消";
                // 提示只有一个关闭按钮，仍保留取消事件以支持 Esc。
                if(notice)no.Visibility=Visibility.Collapsed;
                yes.Click+=confirm;
                no.Click+=cancel;
                if(alternate!=null)drop.Content=alternate;
                drop.Visibility=discard==null?Visibility.Collapsed:Visibility.Visible;
                drop.Click+=skip;
                layer.Visibility=Visibility.Visible;
                ((ScrollViewer)win.FindName("QuestionScroll")).ScrollToTop();
                (notice?yes:no).Focus();
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                yes.Click-=confirm;no.Click-=cancel;
                drop.Click-=skip;drop.Visibility=Visibility.Collapsed;
                drop.Content=previousChoice;
                layer.Visibility=Visibility.Collapsed;
                slot.Content=null;
                no.Visibility=previousVisibility;
                no.Content="取消";yes.Content="确认";
                panel.IsEnabled=true;
                Active=false;
            }
            return accepted;
        }
    }
}
