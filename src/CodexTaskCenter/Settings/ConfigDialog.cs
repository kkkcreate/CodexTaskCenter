using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    // 设置弹窗复用工作台控件样式，错误就地显示，取消不写回。
    sealed class ConfigDialog : Window
    {
        public readonly StackPanel Fields=new StackPanel();
        public readonly Button Submit=new Button();
        public readonly StackPanel Extras=new StackPanel{Orientation=Orientation.Horizontal};
        readonly TextBlock status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0),Visibility=Visibility.Collapsed};
        public Func<bool> Apply;
        internal ConfigDialog(UserControl root,string title,string action,double width=504)
        {
            Owner=Window.GetWindow(root);Title=title;Width=width;SizeToContent=SizeToContent.Height;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
            FontFamily=root.FontFamily;FontSize=root.FontSize;Foreground=root.Foreground;
            Background=Brushes.White;UseLayoutRounding=true;
            Resources.MergedDictionaries.Add(root.Resources);
            var content=new DockPanel{Margin=new Thickness(20,16,20,16)};
            var footer=new DockPanel{Margin=new Thickness(0,15,0,0)};
            DockPanel.SetDock(footer,Dock.Bottom);content.Children.Add(footer);
            Submit.Content=action;Submit.Style=(Style)root.FindResource("primary");Submit.Margin=new Thickness(8,0,0,0);
            Submit.Click+=(s,e)=>{try{if(Apply!=null && Apply())DialogResult=true;}catch(Exception ex){Status(ex.Message);}};
            var cancel=new Button{Content="取消",IsCancel=true,Margin=new Thickness(0)};
            DockPanel.SetDock(Submit,Dock.Right);DockPanel.SetDock(cancel,Dock.Right);
            footer.Children.Add(Submit);footer.Children.Add(cancel);footer.Children.Add(Extras);
            DockPanel.SetDock(status,Dock.Bottom);content.Children.Add(status);
            content.Children.Add(new ScrollViewer{Content=Fields,MaxHeight=Math.Max(180,SystemParameters.WorkArea.Height-172),VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            Content=content;
        }
        internal void Status(string message,bool error=true)
        {
            status.Foreground=error?Brushes.Firebrick:Brushes.Teal;
            status.Text=message;status.Visibility=Visibility.Visible;
        }
        internal static TextBlock Caption(string message)
        {
            return new TextBlock{Text=message,Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,5),FontSize=12.5};
        }
        internal static DockPanel Row(UIElement left,FrameworkElement right)
        {
            var row=new DockPanel();
            DockPanel.SetDock(right,Dock.Right);right.Margin=new Thickness(8,0,0,0);
            row.Children.Add(right);row.Children.Add(left);return row;
        }
        internal T Field<T>(string label,T field) where T:FrameworkElement
        {
            Fields.Children.Add(Caption(label));
            field.MinHeight=34;
            System.Windows.Automation.AutomationProperties.SetName(field,label);
            Fields.Children.Add(field);return field;
        }
    }
}
