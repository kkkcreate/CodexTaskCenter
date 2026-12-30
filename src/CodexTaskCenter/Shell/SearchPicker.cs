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
        readonly bool online,allowFuzzy;
        readonly List<int> matches=new List<int>();
        string[] choices;
        bool hiddenSelection;
        TextBox editor;
        string query="",prefix="";
        int active=-1;
        bool setting,scheduled,insidePopup;
        static SearchPicker()
        {
            // 下拉展开后 WPF 把框外的首次按下交给旧框。按实际落点交接焦点，避免第二次点击。
            EventManager.RegisterClassHandler(typeof(ComboBox),Mouse.PreviewMouseDownEvent,
                new MouseButtonEventHandler(OutsideClick),true);
        }
        static void OutsideClick(object sender,MouseButtonEventArgs e)
        {
            var current=(ComboBox)sender;
            if(e.ChangedButton!=MouseButton.Left || e.OriginalSource!=current ||
                Mouse.Captured!=current || !current.IsDropDownOpen)return;
            var window=Window.GetWindow(current);
            if(window!=null && Transfer(current,window,e.GetPosition(window)))e.Handled=true;
        }
        internal static bool Transfer(ComboBox current,Window window,Point point)
        {
            // 仅接管本窗口中的下拉框和输入框。菜单项、滚动条以及弹出层保留各自的鼠标行为。
            var hit=window.InputHitTest(point) as DependencyObject;
            TextBoxBase input=null;
            while(hit is Visual)
            {
                var next=hit as ComboBox;
                if(next!=null)
                {
                    if(next==current){current.IsDropDownOpen=false;return true;}
                    if(!next.IsEnabled || !next.IsVisible)return false;
                    current.IsDropDownOpen=false;
                    Expand(next);
                    return true;
                }
                if(hit is TextBoxBase)input=(TextBoxBase)hit;
                hit=VisualTreeHelper.GetParent(hit);
            }
            // 点击窗口空白处也收起菜单，避免鼠标捕获结束后下拉层继续遮挡列表。
            current.IsDropDownOpen=false;
            if(input==null || !input.IsEnabled || !input.IsVisible)return true;
            input.Focus();
            var text=input as TextBox;
            if(text!=null)
            {
                int index=text.GetCharacterIndexFromPoint(window.TranslatePoint(point,text),true);
                text.Select(index<0?text.Text.Length:index,0);
            }
            return true;
        }
        internal static void ToggleOnClick(ComboBox target)
        {
            target.PreviewMouseDown+=(s,e)=>{
                if(e.Handled || e.ChangedButton!=MouseButton.Left || !target.IsEnabled)return;
                // 弹层内部的选项、复选框和滚动条独立处理点击，不参与入口切换。
                var source=e.OriginalSource as Visual;
                if(source==null || (source!=target && !target.IsAncestorOf(source)))return;
                e.Handled=true;
                if(target.IsDropDownOpen)target.IsDropDownOpen=false;
                else Expand(target);
            };
        }
        static void Expand(ComboBox target)
        {
            target.Focus();
            target.IsDropDownOpen=true;
        }
        public SearchPicker(ComboBox picker,Func<object,string> display=null,bool remote=false,bool fuzzy=true)
        {
            box=picker;online=remote;label=display??Label;allowFuzzy=fuzzy;
            box.IsTextSearchEnabled=false;
            box.StaysOpenOnEdit=true;
            box.DropDownOpened+=(s,e)=>Open();
            box.DropDownClosed+=(s,e)=>Close();
            box.PreviewKeyDown+=Keys;
            // WPF 悬停时先高亮再聚焦，半露的分支行拿到焦点会把列表往下推一行。
            if(box.Tag as string=="Branch")box.PreviewGotKeyboardFocus+=(s,e)=>{
                var row=e.NewFocus as ComboBoxItem;
                if(row!=null && row.IsHighlighted && box.IsDropDownOpen && !Keyboard.IsKeyDown(Key.Tab) &&
                    (editor!=null && editor.IsKeyboardFocusWithin || row.IsMouseOver || Mouse.Captured==box))e.Handled=true;
            };
            ToggleOnClick(box);
            box.AddHandler(TextBoxBase.TextChangedEvent,new TextChangedEventHandler(Changed));
            if(!online)
            {
                box.ItemContainerGenerator.StatusChanged+=(s,e)=>{
                    if(!box.IsDropDownOpen || box.ItemContainerGenerator.Status!=GeneratorStatus.ContainersGenerated)return;
                    if(choices==null)Schedule();else PaintChoices();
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
        internal static bool Match(string value,string term,bool fuzzy=true)
        {
            if(String.IsNullOrWhiteSpace(term))return true;
            if(String.IsNullOrEmpty(value))return false;
            var compare=CultureInfo.CurrentCulture.CompareInfo;
            foreach(var token in term.Split(new[]{' ','\t','　'},StringSplitOptions.RemoveEmptyEntries))
            {
                if(compare.IndexOf(value,token,CompareOptions.IgnoreCase|CompareOptions.IgnoreWidth)>=0)continue;
                if(!fuzzy)return false;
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
                // 上浮菜单里的搜索框属于独立弹窗，不能依赖主窗口的事件路由。
                insidePopup=Part<ContentControl>("MenuFooter")!=null;
                if(insidePopup)
                {
                    editor.TextChanged+=Changed;
                    editor.PreviewKeyDown+=Keys;
                }
                else Part<ContentPresenter>("Display").Opacity=box.SelectedIndex<0?0:.48;
                setting=false;
            }
            if(!online)Schedule();
            editor.Focus();
            if(query=="")editor.SelectAll();
            box.Dispatcher.BeginInvoke(new Action(()=>{
                if(!box.IsDropDownOpen || editor==null || editor.IsKeyboardFocused || !box.IsKeyboardFocusWithin)return;
                editor.Focus();
                if(query=="")editor.SelectAll();
            }),DispatcherPriority.Input);
        }
        void Close()
        {
            if(editor!=null && !box.IsEditable)
            {
                if(insidePopup)
                {
                    editor.TextChanged-=Changed;
                    editor.PreviewKeyDown-=Keys;
                    insidePopup=false;
                }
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
            if(setting || field==null || (insidePopup?sender!=editor:box.IsEditable?!field.IsKeyboardFocusWithin:field!=editor) || !box.IsEnabled ||
                (field.Name!="PART_EditableTextBox" && field.Name!="SearchTerm"))return;
            if(box.SelectedItem!=null && box.IsEditable && label(box.SelectedItem)==field.Text)return;
            if(!online)
            {
                string value=field.Text;
                if(!box.IsEditable && !insidePopup)Part<ContentPresenter>("Display").Opacity=value.Length==0 && box.SelectedIndex>=0 ? .48 : 0;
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
        // 长列表先筛选数据，再交给虚拟化面板。搜索不应清除或切换当前分支。
        internal void SetChoices(string[] values)
        {
            choices=values;
            Filter();
        }
        void FilterChoices()
        {
            var prior=box.SelectedItem as string;
            var visible=query==""?choices:choices.Where(item=>Match(item,query,allowFuzzy)).ToArray();
            matches.AddRange(Enumerable.Range(0,visible.Length));
            hiddenSelection=prior!=null && !visible.Contains(prior);
            if(hiddenSelection)visible=visible.Concat(new[]{prior}).ToArray();
            if(box.ItemsSource!=visible)
            {
                box.ItemsSource=visible;
                if(prior!=null)box.SelectedItem=prior;
            }
            if(query!="" && matches.Count>0)active=0;
            PaintChoices();
            var scroll=Part<ScrollViewer>("ResultScroll");
            if(scroll!=null && box.IsDropDownOpen && query!="")scroll.ScrollToTop();
        }
        void PaintChoices()
        {
            if(hiddenSelection && box.Items.Count!=0)
            {
                var kept=Row(box.Items.Count-1);
                if(kept!=null)kept.Visibility=Visibility.Collapsed;
            }
            if(active<0 || active>=matches.Count || matches[active]>=box.Items.Count)return;
            var row=Row(matches[active]);
            if(row!=null)row.Background=HighlightBrush();
        }
        void Filter()
        {
            matches.Clear();active=-1;
            if(choices!=null)FilterChoices();
            else for(int i=0;i<box.Items.Count;i++)
            {
                var row=Row(i);
                bool visible=Match(label(box.Items[i]),query,allowFuzzy);
                if(row!=null)
                {
                    row.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
                    row.ClearValue(Control.BackgroundProperty);
                }
                if(visible && (row==null || row.IsEnabled))matches.Add(i);
            }
            var empty=Part<TextBlock>("NoMatches");
            if(empty!=null)empty.Visibility=matches.Count==0 && query!=""?Visibility.Visible:Visibility.Collapsed;
            if(choices==null && query!="" && matches.Count>0)Highlight(0);
        }
        Brush HighlightBrush(){return new SolidColorBrush(insidePopup?Color.FromRgb(240,241,242):Color.FromRgb(231,241,253));}
        void Highlight(int next)
        {
            if(active>=0 && active<matches.Count && Row(matches[active])!=null)Row(matches[active]).ClearValue(Control.BackgroundProperty);
            active=next;
            var row=Row(matches[next]);
            if(row==null && choices!=null)
            {
                var scroll=Part<ScrollViewer>("ResultScroll");
                if(scroll==null)return;
                scroll.ScrollToVerticalOffset(matches[next]);scroll.UpdateLayout();
                row=Row(matches[next]);
            }
            if(row==null)return;
            row.Background=HighlightBrush();
            row.BringIntoView();
        }
        void Keys(object sender,KeyEventArgs e)
        {
            if(!box.IsDropDownOpen || online)return;
            if(e.Key==Key.Escape){box.IsDropDownOpen=false;e.Handled=true;return;}
            if(e.Key!=Key.Down && e.Key!=Key.Up && e.Key!=Key.Enter)return;
            if(Keyboard.Modifiers!=ModifierKeys.None)return;
            if(scheduled)Filter();
            if(query=="" && active<0 && box.IsEditable && e.Key==Key.Enter){box.IsDropDownOpen=false;e.Handled=true;return;}
            e.Handled=true;
            if(matches.Count==0)return;
            if(e.Key==Key.Enter)
            {
                if(active>=0)box.SelectedIndex=matches[active];
                box.IsDropDownOpen=false;
                return;
            }
            int start=active<0?matches.IndexOf(box.SelectedIndex):active;
            Highlight(start<0?(e.Key==Key.Down?0:matches.Count-1):(start+matches.Count+(e.Key==Key.Down?1:-1))%matches.Count);
        }
    }
}
