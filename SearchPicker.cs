using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskCenter
{
    // 固定选项单独保存搜索词，筛选时不改动已选择的项目、基准分支或登录账号。
    sealed class SearchPicker
    {
        readonly ComboBox box;
        readonly Func<object,string> label;
        readonly bool online;
        readonly List<int> matches=new List<int>();
        TextBox editor;
        string query="",prefix="";
        int active=-1;
        bool setting,scheduled;
        public SearchPicker(ComboBox picker,Func<object,string> display=null,bool remote=false)
        {
            box=picker;online=remote;label=display??Label;
            box.IsTextSearchEnabled=false;
            box.StaysOpenOnEdit=true;
            box.DropDownOpened+=(s,e)=>Open();
            box.DropDownClosed+=(s,e)=>Close();
            box.PreviewKeyDown+=Keys;
            box.AddHandler(Mouse.PreviewMouseDownEvent,new MouseButtonEventHandler((s,e)=>{
                if(e.ChangedButton!=MouseButton.Left || box.IsDropDownOpen || !box.IsEditable || !box.IsEnabled)return;
                var field=Part<TextBox>("PART_EditableTextBox");
                if(field==null || !new Rect(field.RenderSize).Contains(e.GetPosition(field)))return;
                e.Handled=true;
                field.Focus();field.SelectAll();box.IsDropDownOpen=true;
            }),true);
            box.AddHandler(TextBoxBase.TextChangedEvent,new TextChangedEventHandler(Changed));
            if(!online)
            {
                box.ItemContainerGenerator.StatusChanged+=(s,e)=>{
                    if(box.IsDropDownOpen && box.ItemContainerGenerator.Status==GeneratorStatus.ContainersGenerated)Schedule();
                };
                box.SelectionChanged+=(s,e)=>{
                    if(prefix=="" || !box.IsDropDownOpen || box.SelectedItem==null || setting)return;
                    var combined=prefix+label(box.SelectedItem);
                    prefix="";
                    box.Dispatcher.BeginInvoke(new Action(()=>{
                        setting=true;box.Text=combined;setting=false;
                    }),DispatcherPriority.Input);
                };
            }
        }
        static string Label(object value)
        {
            var item=value as ComboBoxItem;
            return Convert.ToString(item==null?value:item.Content);
        }
        T Part<T>(string name) where T:class
        {
            return box.Template==null?null:box.Template.FindName(name,box) as T;
        }
        internal static bool Match(string value,string term)
        {
            if(String.IsNullOrWhiteSpace(term))return true;
            if(String.IsNullOrEmpty(value))return false;
            var compare=CultureInfo.CurrentCulture.CompareInfo;
            foreach(var token in term.Split(new[]{' ','\t','　'},StringSplitOptions.RemoveEmptyEntries))
            {
                if(compare.IndexOf(value,token,CompareOptions.IgnoreCase|CompareOptions.IgnoreWidth)>=0)continue;
                int pos=0;
                foreach(char c in token)
                {
                    int index=value.IndexOf(c.ToString(),pos,StringComparison.OrdinalIgnoreCase);
                    if(index<0)return false;
                    pos=index+1;
                }
            }
            return true;
        }
        void Open()
        {
            editor=Part<TextBox>(box.IsEditable?"PART_EditableTextBox":"SearchTerm");
            if(editor==null)return;
            if(!box.IsEditable)
            {
                setting=true;
                editor.Text="";editor.Visibility=Visibility.Visible;
                Part<ContentPresenter>("Display").Opacity=0;
                setting=false;
            }
            if(!online)Schedule();
            box.Dispatcher.BeginInvoke(new Action(()=>{
                if(!box.IsDropDownOpen || editor==null)return;
                editor.Focus();
                if(query=="")editor.SelectAll();
            }),DispatcherPriority.Input);
        }
        void Close()
        {
            if(editor!=null && !box.IsEditable)
            {
                setting=true;editor.Visibility=Visibility.Collapsed;editor.Clear();
                Part<ContentPresenter>("Display").Opacity=1;
                setting=false;
            }
            editor=null;query=prefix="";
            if(!online)Filter();
        }
        void Changed(object sender,TextChangedEventArgs e)
        {
            var field=e.OriginalSource as TextBox;
            if(setting || field==null || !field.IsKeyboardFocusWithin || !box.IsEnabled ||
                (field.Name!="PART_EditableTextBox" && field.Name!="SearchTerm"))return;
            if(box.SelectedItem!=null && box.IsEditable && label(box.SelectedItem)==field.Text)return;
            if(!online)
            {
                string value=field.Text;
                int comma=box.Name.StartsWith("Filter") && box.IsEditable?value.LastIndexOfAny(new[]{',','，'}):-1;
                prefix=value.Substring(0,comma+1);
                query=value.Substring(comma+1).Trim();
            }
            if(!box.IsDropDownOpen && box.IsEditable && !online)box.IsDropDownOpen=true;
            if(!online)Schedule();
        }
        void Schedule()
        {
            if(scheduled)return;
            scheduled=true;
            box.Dispatcher.BeginInvoke(new Action(()=>{scheduled=false;if(box.IsDropDownOpen)Filter();}),DispatcherPriority.Loaded);
        }
        ComboBoxItem Row(int i){return box.ItemContainerGenerator.ContainerFromIndex(i) as ComboBoxItem;}
        void Filter()
        {
            matches.Clear();active=-1;
            for(int i=0;i<box.Items.Count;i++)
            {
                var row=Row(i);
                bool visible=Match(label(box.Items[i]),query);
                if(row!=null)
                {
                    row.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
                    row.ClearValue(Control.BackgroundProperty);
                }
                if(visible && (row==null || row.IsEnabled))matches.Add(i);
            }
            var empty=Part<TextBlock>("NoMatches");
            if(empty!=null)empty.Visibility=matches.Count==0 && query!=""?Visibility.Visible:Visibility.Collapsed;
            if(query!="" && matches.Count>0)Highlight(0);
        }
        void Highlight(int next)
        {
            if(active>=0 && active<matches.Count && Row(matches[active])!=null)Row(matches[active]).ClearValue(Control.BackgroundProperty);
            active=next;
            var row=Row(matches[next]);
            if(row==null)return;
            row.Background=new SolidColorBrush(Color.FromRgb(231,241,253));
            row.BringIntoView();
        }
        void Keys(object sender,KeyEventArgs e)
        {
            if(!box.IsDropDownOpen || online)return;
            if(e.Key==Key.Escape){box.IsDropDownOpen=false;e.Handled=true;return;}
            if(e.Key!=Key.Down && e.Key!=Key.Up && e.Key!=Key.Enter)return;
            if(Keyboard.Modifiers!=ModifierKeys.None)return;
            if(scheduled)Filter();
            if(query=="" && box.IsEditable && e.Key==Key.Enter){box.IsDropDownOpen=false;e.Handled=true;return;}
            e.Handled=true;
            if(matches.Count==0)return;
            if(e.Key==Key.Enter)
            {
                if(active>=0)box.SelectedIndex=matches[active];
                box.IsDropDownOpen=false;
                return;
            }
            int start=active<0?matches.IndexOf(box.SelectedIndex):active;
            Highlight(start<0?0:(start+matches.Count+(e.Key==Key.Down?1:-1))%matches.Count);
        }
    }
}
