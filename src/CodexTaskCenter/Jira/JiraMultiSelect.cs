using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace TaskCenter
{
    // 搜索词、已选值和显示名称分开保存。关闭菜单或翻页时只丢弃搜索词。
    sealed class JiraMultiSelect
    {
        readonly ComboBox box;
        readonly string field,title;
        readonly Func<JiraClient> source;
        readonly bool rule;
        readonly List<FilterOption> selected=new List<FilterOption>();
        readonly List<CheckBox> rows=new List<CheckBox>();
        FilterOption[] local=new FilterOption[0],remote=new FilterOption[0];
        TextBox editor;
        int revision,active=-1;
        string info;
        public event Action Changed;
        public string[] Values {get{return selected.Select(v=>v.Value).ToArray();}}
        public FilterOption[] Snapshot {get{return selected.ToArray();}}
        public JiraMultiSelect(ComboBox combo,string key,string caption,Func<JiraClient> getApi,bool rule=false)
        {
            box=combo;field=key;title=caption;source=getApi;this.rule=rule;
            box.DropDownOpened+=(s,e)=>Open();
            box.DropDownClosed+=(s,e)=>{revision++;rows.Clear();var panel=Part<StackPanel>("Choices");if(panel!=null)panel.Children.Clear();Caption();};
            box.Loaded+=(s,e)=>Caption();
            box.ToolTipOpening+=(s,e)=>{if(!box.IsDropDownOpen && JiraBoard.FitsLabel(Part<TextBlock>("Value")))e.Handled=true;};
            box.PreviewKeyDown+=Keys;
            SearchPicker.ToggleOnClick(box);
        }
        T Part<T>(string name) where T:FrameworkElement{return (T)box.Template.FindName(name,box);}
        public void Page(IEnumerable<FilterOption> options)
        {
            local=options.Where(o=>!String.IsNullOrEmpty(o.Value) && !String.IsNullOrEmpty(o.Name))
                .GroupBy(o=>o.Value).Select(g=>g.First()).ToArray();
            if(box.IsDropDownOpen)Draw();
        }
        public void Restore(params FilterOption[] data)
        {
            box.IsDropDownOpen=false;
            selected.Clear();selected.AddRange(data);remote=new FilterOption[0];
            Caption();
        }
        void Caption()
        {
            box.ApplyTemplate();
            var label=Part<TextBlock>("Value");
            if(label==null)return;
            string all=String.Join(", ",selected.Select(v=>v.Name));
            var caption=field=="Type"?"类型":title;
            string empty=rule?"使用默认规则":"全部";
            label.Text=selected.Count==0?(rule?"":caption+" · ")+empty:field=="Resolution"?caption+" · "+all:all;
            box.ToolTip=box.IsDropDownOpen || selected.Count==0?null:all;
            System.Windows.Automation.AutomationProperties.SetName(box,title+" "+(selected.Count==0?empty:all));
            if(rule)Part<Button>("Reset").Content="恢复默认规则";
            Part<Button>("Reset").IsEnabled=selected.Count>0;
            Part<Button>("Reset").Visibility=selected.Count==0?Visibility.Collapsed:Visibility.Visible;
        }
        void Open()
        {
            var input=Part<TextBox>("SearchTerm");
            if(editor!=input)
            {
                editor=input;
                editor.TextChanged+=(s,e)=>{
                    if(!box.IsDropDownOpen)return;
                    if(field=="User")Load();else Draw();
                };
                Part<Button>("Reset").Click+=(s,e)=>{
                    selected.Clear();editor.Clear();Caption();Draw();editor.Focus();if(Changed!=null)Changed();
                };
            }
            editor.Clear();
            Caption();Load();
            box.Dispatcher.BeginInvoke(new Action(()=>{if(box.IsDropDownOpen)editor.Focus();}),DispatcherPriority.Input);
        }
        async void Load()
        {
            int current=++revision;
            var api=source();
            string term=editor.Text.Trim();
            remote=new FilterOption[0];info=null;
            if(rule && api==null)info="登录此账号后可加载 Jira 状态";
            if(api==null || (field=="User" && term.Length==0)){Draw();return;}
            info="正在获取"+title+"…";
            Draw();
            try
            {
                if(field=="User")await Task.Delay(250);
                if(current!=revision || api!=source())return;
                var result=await api.FilterOptions(field,term);
                if(current!=revision || !box.IsDropDownOpen || api!=source())return;
                // 规则只保存真实的状态编号，排除仅供 JQL 查询使用的补全项。
                remote=rule?result.Where(o=>!o.Value.StartsWith(FilterOption.Canonical,StringComparison.Ordinal)).ToArray():result;
                info=null;
            }
            catch(Exception ex)
            {
                if(current!=revision || api!=source())return;
                info=ex.Message;
            }
            Draw();
        }
        void Toggle(FilterOption[] group,bool enable)
        {
            if(field=="Resolution" && enable)
            {
                if(group[0].Value==FilterOption.Resolved)selected.RemoveAll(o=>o.Value!=FilterOption.Empty);
                else if(group[0].Value!=FilterOption.Empty)selected.RemoveAll(o=>o.Value==FilterOption.Resolved);
            }
            foreach(var item in group)
            {
                selected.RemoveAll(o=>o.Value==item.Value);
                if(enable)selected.Add(item);
            }
            Caption();if(Changed!=null)Changed();
            foreach(var row in rows)UpdateRow(row);
            editor.Focus();
        }
        void UpdateRow(CheckBox row)
        {
            var group=(FilterOption[])row.DataContext;
            int count=group.Count(o=>selected.Any(s=>s.Value==o.Value));
            row.IsChecked=count==0?false:count==group.Length?true:(bool?)null;
        }
        void AddRow(string name,FilterOption[] items,bool header=false)
        {
            var row=new CheckBox{Style=(Style)box.FindResource("FilterChoice"),DataContext=items};
            var entry=items[0];
            var line=new DockPanel{LastChildFill=true};
            if(!header && (field=="Project" || field=="User") && entry.Value[0]!='\0' && name!=entry.Value)
            {
                var code=new TextBlock{Text=entry.Value,FontSize=11,Foreground=System.Windows.Media.Brushes.SlateGray,
                    VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,2,0),MaxWidth=110,TextTrimming=TextTrimming.CharacterEllipsis};
                DockPanel.SetDock(code,Dock.Right);line.Children.Add(code);
            }
            if(field=="Status")
                line.Children.Add(new ContentPresenter{Content=name,ContentTemplate=(DataTemplate)box.FindResource("LinkStatus")});
            else line.Children.Add(new TextBlock{Text=name,TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,
                VerticalAlignment=VerticalAlignment.Center,FontWeight=header?FontWeights.SemiBold:FontWeights.Normal});
            row.Content=line;
            System.Windows.Automation.AutomationProperties.SetName(row,name);
            UpdateRow(row);
            row.Click+=(s,e)=>Toggle(items,row.IsChecked==true);
            rows.Add(row);Part<StackPanel>("Choices").Children.Add(row);
        }
        void Draw()
        {
            var list=Part<StackPanel>("Choices");
            list.Children.Clear();rows.Clear();active=-1;
            string term=editor.Text.Trim();
            var hint=Part<TextBlock>("Hint");
            hint.Text=(field=="User"?"查找姓名或账号":"查找"+title)+"…";
            hint.Visibility=editor.Text==""?Visibility.Visible:Visibility.Collapsed;
            var data=remote.Concat(local).Concat(selected).GroupBy(o=>o.Value).Select(g=>g.First()).ToList();
            var matches=data.Where(o=>SearchPicker.Match(o.Name+" "+o.Value,term))
                .OrderByDescending(o=>selected.Any(v=>v.Value==o.Value)).ToList();
            if(field=="Type" && term=="")
            {
                foreach(var group in data.Where(o=>o.Group!="").GroupBy(o=>o.Group))
                    AddRow("所有"+group.Key,group.ToArray(),true);
            }
            if(field=="Type")matches=matches.OrderBy(o=>o.Group=="子任务问题类型").ToList();
            foreach(var item in matches)AddRow(item.Name,new[]{item});
            Part<ScrollViewer>("ListScroll").ScrollToTop();
            var message=Part<TextBlock>("Info");
            message.Text=info??(rows.Count==0?"没有匹配的"+title:"");
            message.Visibility=message.Text==""?Visibility.Collapsed:Visibility.Visible;
        }
        void Keys(object sender,KeyEventArgs e)
        {
            if(!box.IsDropDownOpen)return;
            if(e.Key==Key.Escape || e.Key==Key.Tab)
            {
                box.IsDropDownOpen=false;box.Focus();e.Handled=e.Key==Key.Escape;return;
            }
            if(e.Key!=Key.Up && e.Key!=Key.Down && e.Key!=Key.Enter)return;
            e.Handled=true;
            if(rows.Count==0)return;
            if(e.Key==Key.Enter)
            {
                var row=rows[Math.Max(active,0)];
                Toggle((FilterOption[])row.DataContext,row.IsChecked!=true);
                return;
            }
            if(active>=0)rows[active].Tag=null;
            active=e.Key==Key.Down?(active+1)%rows.Count:(active<=0?rows.Count:active)-1;
            rows[active].Tag="Active";rows[active].BringIntoView();
        }
    }
}
