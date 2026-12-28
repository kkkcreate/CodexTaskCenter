using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        readonly ContextMenu workflow=new ContextMenu();
        ComboBox People {get{return UI<ComboBox>("AssigneePicker");}}
        int searchRevision;
        bool choosingPerson;
        void SetupPickers()
        {
            var move=Btn("Move");
            workflow.PlacementTarget=move;
            workflow.Placement=PlacementMode.Bottom;
            workflow.Style=(Style)Root.FindResource("workflowMenu");
            workflow.Opened+=(s,e)=>{move.Background=Ink("#36496A");move.Foreground=Brushes.White;};
            workflow.Closed+=(s,e)=>{move.ClearValue(Control.BackgroundProperty);move.ClearValue(Control.ForegroundProperty);};
            move.Click+=async(s,e)=>{
                if(Busy || selected==null || !details.ContainsKey(selected.Key))return;
                if(workflow.Items.Count==0)await QuickMoves(details[selected.Key],true);
                if(!Busy && move.IsVisible && workflow.Items.Count>0)DropMenu.Toggle(workflow);
            };
            Btn("Assign").Click+=(s,e)=>StartAssignee();
            Btn("CurrentAssignee").Click+=(s,e)=>StartAssignee();
            People.AddHandler(TextBoxBase.TextChangedEvent,new TextChangedEventHandler((s,e)=>{
                var input=e.OriginalSource as TextBox;
                if(choosingPerson && input!=null && People.SelectedIndex<0)SearchPeople(input.Text.Trim(),true);
            }));
            People.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;CancelAssignee();Btn("CurrentAssignee").Focus();}
            };
            People.DropDownClosed+=(s,e)=>FinishAssignee();
            UI<StackPanel>("IssueActions").IsVisibleChanged+=(s,e)=>{if(!(bool)e.NewValue)ClosePickers();};
            if(shell!=null)
            {
                shell.Window.LocationChanged+=(s,e)=>ClosePickers();
                shell.Window.StateChanged+=(s,e)=>ClosePickers();
                shell.Window.SizeChanged+=(s,e)=>ClosePickers();
            }
        }
        void ClosePickers()
        {
            pickerVersion++;
            if(fieldPicker!=null)fieldPicker.IsOpen=false;
            if(workflow.IsOpen)workflow.IsOpen=false;
            if(choosingPerson)CancelAssignee();
        }
        async Task QuickMoves(Ticket ticket,bool requested=false)
        {
            var api=client;
            int seq=version;
            var bar=UI<WrapPanel>("ActionRow");
            var move=Btn("Move");
            workflow.Items.Clear();
            foreach(var old in bar.Children.OfType<Button>().Where(x=>x.Tag is Choice).ToList())bar.Children.Remove(old);
            move.ContextMenu=null;
            move.IsEnabled=false;
            move.ToolTip="正在读取可用流转";
            var request=new TaskNotice{Kind="workflow",Target=ticket.Key,Scope=api.Scope,Title=ticket.Key+" · 加载工单流转选项失败"};
            foreach(var stale in failures.Where(n=>n.Kind=="workflow" && !n.Same(request)).ToList())ResolveNotice(stale);
            using(Track("正在读取 "+ticket.Key+" 的工作流"))
            try
            {
                var choices=await Task.Run(()=>api.Transitions(ticket.Key));
                if(seq!=version || closed || api!=client)return;
                ResolveNotice(request);
                // 非开发阶段只在工作流菜单中保留服务器允许的流转，避免把“待办”误认成当前状态。
                int quick=PlannedTask.Stage(ticket.Status,ticket.Done)==JiraStage.Open?2:0;
                foreach(var step in choices.Take(quick))
                {
                    var button=new Button{Tag=step,Content=new TextBlock{Text=step.Name.Split('→')[0].Trim(),TextWrapping=TextWrapping.Wrap},
                        ToolTip=step.Name.Contains("→")?step.Name:null,MaxWidth=150,Padding=new Thickness(10,6,10,6)};
                    button.Click+=async(s,e)=>await PickTransition(step,seq);
                    bar.Children.Insert(bar.Children.IndexOf(move),button);
                }
                foreach(var step in choices.Skip(choices.Count>quick?quick:0))
                {
                    var row=new MenuItem{Tag=step,Header=new TextBlock{Text=step.Name.Split('→')[0].Trim(),TextWrapping=TextWrapping.Wrap},
                        ToolTip=step.Name.Contains("→")?step.Name:null,Style=(Style)Root.FindResource("workflowItems")};
                    row.Click+=async(s,e)=>await PickTransition(step,seq);
                    workflow.Items.Add(row);
                }
                move.ContextMenu=workflow.Items.Count>0?workflow:null;
                move.ToolTip=choices.Count>0?null:"当前账号没有可用的流转";
                if(requested && choices.Count==0)ReportResult((string)move.ToolTip,true);
            }
            catch(Exception ex)
            {
                if(seq==version && !closed){move.ToolTip="点击重新读取可用流转";RecordFailure(request,ErrorReason(ex));}
            }
            finally{if(seq==version && !closed)move.IsEnabled=true;}
        }
        async Task PickTransition(Choice step,int seq)
        {
            if(version!=seq || client==null || selected==null)return;
            await IssueAction(async()=>{
                workflow.IsOpen=false;
                var api=client;
                var t=details[selected.Key];
                var options=await Task.Run(()=>api.Transitions(t.Key));
                if(closed || version!=seq || client!=api)return;
                var next=options.FirstOrDefault(x=>x.Id==step.Id && x.Name==step.Name);
                if(next==null){await QuickMoves(t);ReportResult("工作流已变化，请重新选择。",true);return;}
                if(next.Fields.Count==0 && next.Unsupported.Count==0)
                {
                    await Task.Run(()=>api.Move(t.Key,next.Id,new Dictionary<string,object>()));
                    await AfterSubmit(api,t,"Move");
                    return;
                }
                CloseEditor();
                editMode="Move";editKey=t.Key;editChoice=next;
                Label("EditTitle").Text=next.Name;
                Show("IssueEdit",true);
                RenderFields(next);
                Label("EditTitle").BringIntoView();
            });
        }

        void StartAssignee()
        {
            if(Busy || client==null || selected==null || !details.ContainsKey(selected.Key))return;
            CancelAssignee();
            UI<Expander>("PersonDetail").IsExpanded=true;
            Show("CurrentAssignee",false);Show("AssigneePicker",true);
            var t=details[selected.Key];
            People.Text=t.Assignee??"";
            People.ApplyTemplate();
            People.BringIntoView();
            Root.UpdateLayout();
            choosingPerson=true;
            SearchPeople("",false);
            if(!People.IsVisible)return;
            People.Focus();
            People.IsDropDownOpen=true;
            var input=People.Template.FindName("PART_EditableTextBox",People) as TextBox;
            if(input!=null){input.Focus();input.SelectAll();}
        }
        void CancelAssignee()
        {
            choosingPerson=false;
            searchRevision++;
            People.IsDropDownOpen=false;
            People.Items.Clear();
            People.Text="";
            Show("AssigneePicker",false);Show("CurrentAssignee",true);
        }
        internal async void FinishAssignee()
        {
            if(!choosingPerson)return;
            var row=People.SelectedItem as ComboBoxItem;
            var choice=row==null?null:row.Tag as Choice;
            CancelAssignee();
            if(choice==null || selected==null || client==null || Busy)return;
            int seq=version;
            string key=selected.Key;
            // 等待候选列表关闭后提交本次明确选择。
            await Task.Yield();
            if(seq!=version || closed || selected==null || selected.Key!=key || choosingPerson)return;
            await IssueAction(async()=>{
                var api=client;var t=details[key];
                if(t.AssigneeId==(choice.Unassign?"":choice.Id))return;
                await Task.Run(()=>api.Assign(key,choice));
                await AfterSubmit(api,t,"Assign");
            });
        }
        void PersonRow(string text,Choice choice=null,bool title=false)
        {
            var row=new DockPanel{HorizontalAlignment=HorizontalAlignment.Stretch};
            if(choice!=null)
            {
                var icon=new Border{Background=Ink("#E4EEF9"),Width=18,Height=18,CornerRadius=new CornerRadius(9),Margin=new Thickness(0,0,7,0),
                    Child=new TextBlock{Text=choice.Unassign || choice.Id=="-1"?"?":System.Globalization.StringInfo.GetNextTextElement(text),FontSize=11,
                        HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=Ink("#1E5A96")}};
                DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);
            }
            var label=new TextBlock{FontWeight=title?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Left,
                TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,Foreground=Ink(choice==null?"#566B84":"#18365F")};
            var name=choice==null || choice.Person==null?null:choice.Person.Name;
            if(!String.IsNullOrEmpty(name) && text.StartsWith(name,StringComparison.Ordinal))
            {
                label.Text=name;
                label.Inlines.Add(new System.Windows.Documents.Run(text.Substring(name.Length)){Foreground=Ink("#566B84"),FontSize=12});
            }
            else label.Text=text;
            row.Children.Add(label);
            var item=new ComboBoxItem{Content=row,Tag=choice,HorizontalContentAlignment=HorizontalAlignment.Left,
                IsEnabled=choice!=null,Padding=new Thickness(8,5,8,5)};
            TextSearch.SetText(item,text);
            People.Items.Add(item);
        }
        void ShowPeople(string term,List<Choice> list,string hint)
        {
            People.Items.Clear();
            if(term=="")
            {
                PersonRow("建议",null,true);
                PersonRow("未分配",new Choice{Name="未分配",Unassign=true});
                PersonRow("自动",new Choice{Name="自动",Id="-1"});
                var me=list.FirstOrDefault(x=>String.Equals(x.Id,client.User,StringComparison.OrdinalIgnoreCase));
                if(me!=null)PersonRow(me.Name,me);
                PersonRow("输入姓名或账号");
            }
            PersonRow(term==""?"所有用户":"搜索结果",null,true);
            foreach(var user in list)PersonRow(user.Name,user);
            if(hint!="")PersonRow(hint);
        }
        async void SearchPeople(string term,bool typing)
        {
            int revision=++searchRevision,seq=version;
            var api=client;
            string key=selected.Key;
            var users=new List<Choice>();
            ShowPeople(term,users,"搜索中…");
            string hint="";
            try
            {
                if(typing)await Task.Delay(250);
                if(revision!=searchRevision || closed || version!=seq)return;
                users=await Task.Run(()=>api.Assignable(key,term));
                if(users.Count==0)hint=term==""?"输入姓名或账号查找可分配人员":"没有匹配的可分配人员";
                else if(users.Count>=50)hint="仅显示前 50 位，请输入更多文字筛选";
            }
            catch(Exception ex){hint=term==""?"请输入姓名或账号查找人员":ex.Message;}
            if(revision!=searchRevision || closed || version!=seq || api!=client || !choosingPerson)return;
            ShowPeople(term,users,hint);
        }
    }
}
