using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace TaskCenter
{
    static class InlinePrompt
    {
        public static Panel Owner;
        public static bool Active {get;private set;}
        public static bool Ask(string title,string message,Control editor=null,string accept=null,string decline=null)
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
            var frame=new DispatcherFrame();
            bool accepted=false;
            RoutedEventHandler confirm=(s,e)=>{
                if(editor is ComboBox && String.IsNullOrWhiteSpace(((ComboBox)editor).Text)) return;
                accepted=true;frame.Continue=false;
            };
            RoutedEventHandler cancel=(s,e)=>frame.Continue=false;
            try
            {
                Active=true;
                panel.IsEnabled=false;
                ((TextBlock)win.FindName("QuestionTitle")).Text=title;
                ((TextBlock)win.FindName("Question")).Text=message;
                slot.Content=editor;
                yes.Content=accept??(editor is ComboBox ? "回复" : "确认");
                no.Content=decline??"取消";
                yes.Click+=confirm;
                no.Click+=cancel;
                layer.Visibility=Visibility.Visible;
                ((ScrollViewer)win.FindName("QuestionScroll")).ScrollToTop();
                no.Focus();
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                yes.Click-=confirm;no.Click-=cancel;
                layer.Visibility=Visibility.Collapsed;
                slot.Content=null;
                no.Content="取消";yes.Content="确认";
                panel.IsEnabled=true;
                Active=false;
            }
            return accepted;
        }
    }
}
