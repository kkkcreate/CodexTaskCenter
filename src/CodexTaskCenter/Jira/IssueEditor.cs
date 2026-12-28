using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed partial class JiraClient
    {
        static IEnumerable<ExtraField> EditOptions(Map fields)
        {
            if(fields==null)yield break;
            foreach(var key in fields.Keys)
            {
                var data=M(fields,key);var schema=M(data,"schema");
                string label=Regex.Replace(S(data,"name"),@"[\s：:]","");
                if(key=="components")label="模块";
                else if(key=="issuetype")label="问题类型";
                else if(!Regex.IsMatch(key,@"^customfield_\d+$") || !new[]{"是否为产品功能","发布内容清单","系统环境"}.Contains(label))continue;
                if(!(Get(data,"operations") as object[]??new object[0]).Contains("set"))continue;
                var options=Items(data,"allowedValues").Where(x=>S(x,"id")!="").Select(x=>new Choice{Id=S(x,"id"),Name=NameOf(x)}).ToList();
                if(options.Count>0)yield return new ExtraField{Label=label,Key=key,Multiple=S(schema,"type")=="array",Required=S(data,"required")=="True",Options=options};
            }
        }
    }
    sealed partial class JiraBoard
    {
        RichEditor rich;
        readonly Dictionary<ExtraField,Func<List<Choice>>> optionInputs=new Dictionary<ExtraField,Func<List<Choice>>>();
        // 富文本框在选区操作时会捕获鼠标，抬起时的事件源可能已经变成文本视图。
        internal static Border PictureAt(RichTextBox box,Point point)
        {
            foreach(var block in box.Document.Blocks.OfType<System.Windows.Documents.BlockUIContainer>())
            {
                var tile=block.Child as Border;
                if(tile==null || !tile.IsArrangeValid || tile.ActualWidth<=0 || !box.IsAncestorOf(tile))continue;
                var local=box.TranslatePoint(point,tile);
                if(new Rect(tile.RenderSize).Contains(local))return tile;
            }
            return null;
        }
        void WirePictureClicks(RichTextBox box)
        {
            Border pressed=null;
            box.AddHandler(Mouse.PreviewMouseDownEvent,new MouseButtonEventHandler((s,e)=>{
                if(e.ChangedButton!=MouseButton.Left)return;
                pressed=PictureAt(box,e.GetPosition(box));
                if(pressed!=null)e.Handled=true;
            }),true);
            box.AddHandler(Mouse.PreviewMouseUpEvent,new MouseButtonEventHandler((s,e)=>{
                if(e.ChangedButton!=MouseButton.Left)return;
                var tile=PictureAt(box,e.GetPosition(box));
                var down=pressed;pressed=null;
                if(tile==null && down==null)return;
                e.Handled=true;
                if(tile!=null && (down==null || down==tile) && tile.Tag is Action)((Action)tile.Tag)();
            }),true);
        }
        void SetupEditors()
        {
            var editBody=Btn("ChangeBody");
            editBody.Content=ActionIcons.Icon(ActionIcons.Edit,Ink("#506986"));
            var bodyRow=(Grid)editBody.Parent;
            bodyRow.Background=System.Windows.Media.Brushes.Transparent;
            ActionIcons.OnHover(editBody,bodyRow);
            IssueJob("ChangeBody",()=>Edit("Description"));
            WirePictureClicks(Body);WirePictureClicks(UI<RichTextBox>("ActivityText"));
            Body.PreviewMouseLeftButtonUp+=async(s,e)=>{
                var at=e.GetPosition(Body);
                if(e.Handled || PictureAt(Body,at)!=null || Body.GetPositionFromPoint(at,false)==null)return;
                if(Busy || selected==null || !Body.Selection.IsEmpty || e.Handled || e.OriginalSource is Image || e.OriginalSource is Border)return;
                var run=e.OriginalSource as System.Windows.Documents.Run;
                if(e.OriginalSource is System.Windows.Documents.Hyperlink || (run!=null && run.Parent is System.Windows.Documents.Hyperlink))return;
                if(e.OriginalSource is FrameworkElement && ((FrameworkElement)e.OriginalSource).Cursor==Cursors.Hand)return;
                await IssueAction(()=>Edit("Description"));
            };
            Root.PreviewKeyDown+=(s,e)=>{
                if(!Busy && e.Key==Key.Escape && editMode!="" && !InlinePrompt.Active){CloseEditor();e.Handled=true;}
            };
        }
        void InlineRich(Ticket t,bool comment)
        {
            var slot=UI<ContentControl>(comment?"InlineComment":"InlineDescription");
            string text=comment?(remarks.ContainsKey(DraftId)?remarks[DraftId]:""):t.Raw;
            rich=new RichEditor(text,t,client);
            slot.Content=rich.View;slot.Visibility=Visibility.Visible;
            var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,7,0,5)};
            var save=new Button{Content=comment?"添加":"更新",Style=(Style)Root.FindResource("primary"),Padding=new Thickness(14,6,14,6)};
            var cancel=new Button{Content="取消",Background=Brushes.Transparent,Foreground=Ink("#075FA6")};
            actions.Children.Add(save);actions.Children.Add(cancel);rich.View.Children.Add(actions);
            var editor=rich;
            save.Click+=async(s,e)=>{if(rich==editor)await IssueAction(SubmitEdit);};
            cancel.Click+=(s,e)=>CloseEditor();
            if(comment)
            {
                Show("BottomComment",false);UI<Expander>("ActivitySection").IsExpanded=true;
                save.IsEnabled=editor.Text!="";
                editor.Input.TextChanged+=(s,e)=>save.IsEnabled=editor.Text!="";
            }
            else{Show("Body",false);Show("ChangeBody",false);UI<Expander>("Description").IsExpanded=true;}
            Root.Dispatcher.BeginInvoke(new Action(()=>{if(rich==editor){slot.BringIntoView();editor.Input.Focus();}}));
        }
        void FinishRich()
        {
            if(editMode=="Comment" && rich!=null && editKey!="")
            {
                if(rich.Text=="")remarks.Remove(DraftId);else remarks[DraftId]=rich.Value;
            }
            foreach(var name in new[]{"InlineComment","InlineDescription","DescriptionInput"})
                UI<ContentControl>(name).Content=null;
            Show("InlineComment",false);Show("InlineDescription",false);Show("Body",true);
            Show("BottomComment",true);Show("ChangeBody",selected!=null);
            rich=null;optionInputs.Clear();UI<StackPanel>("EditableOptions").Children.Clear();
        }
        static string[] CurrentValues(Ticket t,ExtraField field)
        {
            string[] values;
            if(t.OptionNames.TryGetValue(field.Key,out values))return values;
            return new string[0];
        }
        FrameworkElement OptionControl(Ticket t,ExtraField field,out Func<List<Choice>> values)
        {
            var current=CurrentValues(t,field);
            if(!field.Multiple)
            {
                var combo=new ComboBox();new SearchPicker(combo);
                if(field.Label=="是否为产品功能"){combo.Width=154;combo.HorizontalAlignment=HorizontalAlignment.Left;}
                if(!field.Required)combo.Items.Add("无");
                foreach(var x in field.Options){combo.Items.Add(x);if(current.Contains(x.Name))combo.SelectedItem=x;}
                values=()=>combo.SelectedItem is Choice?new List<Choice>{(Choice)combo.SelectedItem}:new List<Choice>();
                return combo;
            }
            var list=new WrapPanel();
            foreach(var x in field.Options)
            {
                var box=new CheckBox{Tag=x,IsChecked=current.Contains(x.Name),VerticalContentAlignment=VerticalAlignment.Center,
                    Content=new TextBlock{Text=x.Name,TextWrapping=TextWrapping.Wrap,MaxWidth=200},Margin=new Thickness(4,5,12,5)};
                list.Children.Add(box);
            }
            values=()=>list.Children.OfType<CheckBox>().Where(x=>x.IsChecked==true).Select(x=>(Choice)x.Tag).ToList();
            return new ScrollViewer{Content=list,MaxHeight=160,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        }
        void LoadOptions(Ticket t)
        {
            var host=UI<StackPanel>("EditableOptions");
            host.Children.Clear();optionInputs.Clear();
            foreach(var field in editable.Values.OfType<ExtraField>())
            {
                if(CurrentValues(t,field).Except(field.Options.Select(x=>x.Name)).Any())continue;
                host.Children.Add(new TextBlock{Text=field.Label+(field.Required?" *":""),Margin=new Thickness(0,10,0,3)});
                Func<List<Choice>> read;
                host.Children.Add(OptionControl(t,field,out read));
                optionInputs[field]=read;
            }
        }
        static object Payload(ExtraField field,List<Choice> picked)
        {
            if(field.Required && picked.Count==0)throw new ArgumentException("请选择"+field.Label);
            if(field.Multiple)return picked.Select(x=>new{id=x.Id}).ToArray();
            return picked.Count==0?null:new{id=picked.First().Id};
        }
        int pickerVersion;
        ContextMenu fieldPicker;
        ContextMenu FieldChoices(JiraClient api,Ticket issue,ExtraField field,Button anchor,int seq)
        {
            var original=CurrentValues(issue,field);
            if(original.Except(field.Options.Select(x=>x.Name)).Any())
                throw new InvalidOperationException("已有选项不可用，已保留原值。");
            bool multiple=field.Multiple,cancelled=false;
            var menu=new ContextMenu{Style=(Style)Root.FindResource("workflowMenu"),PlacementTarget=anchor,
                Placement=PlacementMode.Bottom,MinWidth=multiple?218:142,MaxHeight=322};
            var options=field.Options.ToList();
            if(!multiple && !field.Required)options.Insert(0,new Choice{Name="无"});
            foreach(var choice in options)
            {
                bool empty=String.IsNullOrEmpty(choice.Id);
                bool chosen=empty?original.Length==0:original.Contains(choice.Name);
                var row=new MenuItem{Tag=choice,IsCheckable=multiple,StaysOpenOnClick=multiple,IsChecked=chosen,
                    Header=new TextBlock{Text=choice.Name,TextWrapping=TextWrapping.Wrap,MaxWidth=288},
                    Style=(Style)Root.FindResource("fieldChoice")};
                System.Windows.Automation.AutomationProperties.SetName(row,choice.Name);
                if(!multiple)row.Click+=async(s,e)=>{
                    if(chosen || seq!=version || client!=api)return;
                    var picked=empty?new List<Choice>():new List<Choice>{choice};
                    await IssueAction(()=>UpdateOne(api,issue,field.Key,Payload(field,picked)));
                };
                menu.Items.Add(row);
            }
            if(multiple)
            {
                menu.PreviewKeyDown+=(s,e)=>{
                    if(e.Key==Key.Escape){cancelled=true;e.Handled=true;menu.IsOpen=false;}
                    else if(e.Key==Key.Enter){e.Handled=true;menu.IsOpen=false;}
                };
                // 合并多次勾选，关闭菜单时仅提交一次最终结果。
                menu.Closed+=async(s,e)=>{
                    if(cancelled || closed || seq!=version || client!=api)return;
                    var picked=menu.Items.Cast<MenuItem>().Where(x=>x.IsChecked).Select(x=>(Choice)x.Tag).ToList();
                    if(new HashSet<string>(original).SetEquals(picked.Select(x=>x.Name)))return;
                    await IssueAction(()=>UpdateOne(api,issue,field.Key,Payload(field,picked)));
                };
            }
            return menu;
        }
        async Task PickField(string name,Button anchor)
        {
            if(Busy || selected==null || client==null || !details.ContainsKey(selected.Key))return;
            int seq=version,revision=++pickerVersion;
            var api=client;var issue=details[selected.Key];
            var menu=new ContextMenu{Style=(Style)Root.FindResource("workflowMenu"),PlacementTarget=anchor,Placement=PlacementMode.Bottom};
            using(Track("正在读取"+name+"选项"))
            try
            {
                List<Choice> choices=null;ExtraField field=null;
                if(name=="状态")choices=await Task.Run(()=>api.Transitions(issue.Key));
                else
                {
                    var meta=await Task.Run(()=>api.Editable(issue.Key));
                    if(name=="优先级" && meta.ContainsKey("priority"))choices=(List<Choice>)meta["priority"];
                    else field=meta.Values.OfType<ExtraField>().SingleOrDefault(x=>x.Label==name);
                }
                if(seq!=version || closed || api!=client || !anchor.IsVisible || revision!=pickerVersion || Busy)return;
                if(field!=null)menu=FieldChoices(api,issue,field,anchor,seq);
                else if(choices!=null)foreach(var choice in choices)
                {
                    if(name=="状态" && String.IsNullOrWhiteSpace(choice.TargetStatus))continue;
                    var row=new MenuItem{Header=choice.TargetStatus,Style=(Style)Root.FindResource("workflowItems")};
                    if(name=="优先级")
                    {
                        row.Header=choice;row.HeaderTemplate=(DataTemplate)Root.FindResource("PriorityTemplate");
                        row.Style=(Style)Root.FindResource("fieldChoice");row.IsChecked=choice.Name==issue.Priority;
                    }
                    row.Click+=async(s,e)=>{
                        if(seq!=version || client!=api)return;
                        if(name=="状态")await PickTransition(choice,seq);
                        else if(choice.Name!=issue.Priority)await IssueAction(()=>UpdateOne(api,issue,"priority",new{id=choice.Id}));
                    };
                    menu.Items.Add(row);
                }
                if(menu.Items.Count==0){ReportResult("此工单暂不可修改"+name+"。",true);return;}
                fieldPicker=menu;
                menu.Closed+=(s,e)=>{if(fieldPicker==menu)fieldPicker=null;};
                DropMenu.Toggle(menu);
            }
            catch(Exception ex){if(seq==version && api==client && !closed)Fail(ex);}
        }
        async Task UpdateOne(JiraClient api,Ticket issue,string key,object value)
        {
            if(api!=client || selected==null || selected.Key!=issue.Key)return;
            await Task.Run(()=>api.Update(issue.Key,new Map{{key,value}}));
            await AfterSubmit(api,issue,key);
        }
    }
}
