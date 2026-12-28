using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        static readonly string[] flowPhases={"进行中","待回复","待验证","待部署","异常","已完成"};
        List<FlowRow> flowSource;
        Grid flowView;
        ListBox flowList;
        ComboBox flowProject,flowWorkspace,flowStatus;
        int[] flowCounts;
        string flowSelection;
        bool changingFlow;

        void SetupWorkflowView(ContentControl host)
        {
            using(var stream=typeof(JiraBoard).Assembly.GetManifestResourceStream("WorkflowView.xaml"))
                flowView=(Grid)XamlReader.Load(stream);
            foreach(var part in (INameScopeDictionary)NameScope.GetNameScope(flowView))Root.RegisterName(part.Key,part.Value);
            host.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            host.VerticalContentAlignment=VerticalAlignment.Stretch;
            host.Content=flowView;
            flowList=UI<ListBox>("FlowList");
            var clock=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
            clock.Tick+=(s,e)=>{
                foreach(var item in flowList.Items.Cast<FlowRow>().Where(r=>r.Since>0))item.Notify("StepInfo");
            };
            flowList.IsVisibleChanged+=(s,e)=>clock.IsEnabled=flowList.IsVisible;
            flowList.ApplyTemplate();
            flowProject=UI<ComboBox>("FlowProject");
            flowWorkspace=UI<ComboBox>("FlowWorkspace");
            flowStatus=UI<ComboBox>("FlowStatus");
            flowView.SizeChanged+=(s,e)=>{if(e.WidthChanged)ArrangeWorkflowView();};
            UI<Grid>("FlowBar").SizeChanged+=(s,e)=>((Grid)s).Clip=new RectangleGeometry(new Rect(e.NewSize),3,3);
            flowList.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((s,e)=>{
                if(e.ViewportWidthChange!=0)AlignFlowColumns();
            }));
            flowList.AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                var button=e.OriginalSource as ButtonBase;
                var row=button==null?null:button.DataContext as FlowRow;
                if(row==null)return;
                if(button.Name=="FlowPick")
                {
                    row.Selected=row.CanArchive && ((CheckBox)button).IsChecked==true;
                    UpdateFlowSelection();
                }
                else if(button.Name=="FlowStage" || button.Name=="CompactStage" || button.Name=="CardStage" || button.Name=="FlowRowAction" && row.Action=="查看进度")
                {
                    row.Expanded=!row.Expanded;
                    if(row.Expanded)flowList.ScrollIntoView(row);
                }
                else if(button.Name=="FlowRowAction" || button.Name=="FlowTitle")InvokeFlow(row,button.Name=="FlowRowAction");
                else return;
                e.Handled=true;
            }));
            Flag("FlowAll").Click+=(s,e)=>SelectFlowErrors(Flag("FlowAll").IsChecked==true);
            Btn("FlowArchive").Click+=async(s,e)=>await ArchiveFlowSelection();
            Root.PreviewKeyDown+=(s,e)=>{
                if(host.Visibility==Visibility.Visible && !InlinePrompt.Active && e.Key==Key.F5){ReloadFlow();e.Handled=true;}
            };
            Btn("FlowRefresh").Content=ActionIcons.Icon(ActionIcons.Refresh,Ink("#607894"));
            Btn("FlowRefresh").Click+=(s,e)=>ReloadFlow();
            foreach(var combo in new[]{flowProject,flowWorkspace,flowStatus})
                combo.SelectionChanged+=(s,e)=>ApplyFlowFilters(true);
            foreach(var check in new[]{Flag("FlowMine"),Flag("FlowCompleted")})
            {
                check.Checked+=FlowOptionsChanged;
                check.Unchecked+=FlowOptionsChanged;
            }
            Box("FlowSearch").TextChanged+=(s,e)=>ApplyFlowFilters(true);
            Btn("FlowClear").Click+=(s,e)=>{Box("FlowSearch").Clear();Box("FlowSearch").Focus();};
            foreach(var reset in new[]{Btn("FlowReset"),Btn("FlowEmptyReset")})
                reset.Click+=(s,e)=>{
                    changingFlow=true;
                    Flag("FlowMine").IsChecked=Flag("FlowCompleted").IsChecked=false;
                    Box("FlowSearch").Clear();
                    flowProject.SelectedIndex=flowWorkspace.SelectedIndex=flowStatus.SelectedIndex=0;
                    changingFlow=false;
                    SetFlowOptions();
                    ApplyFlowFilters(true);
                };
            ArrangeWorkflowView();
            UpdateWorkflowView(new List<FlowRow>());
        }

        static bool SameFlowRow(FlowRow a,FlowRow b)
        {
            return a.Id==b.Id && a.Issue==b.Issue && (a.Step==null?b.Step==null:a.Step.Same(b.Step)) &&
                a.Key==b.Key && a.Title==b.Title && a.Project==b.Project && a.Workspace==b.Workspace &&
                a.Status==b.Status && a.Updated==b.Updated && a.Action==b.Action && a.Enabled==b.Enabled &&
                a.Mine==b.Mine && a.Detail==b.Detail && a.Turn==b.Turn && a.Stage==b.Stage && a.Failed==b.Failed &&
                a.Phase==b.Phase && a.Branch==b.Branch && a.Hint==b.Hint && a.Since==b.Since;
        }
        static bool SameFlowRows(List<FlowRow> a,List<FlowRow> b)
        {
            return a!=null && a.Count==b.Count && a.Zip(b,SameFlowRow).All(v=>v);
        }
        void UpdateWorkflowView(List<FlowRow> rows)
        {
            // 交互始终读取最新记录。显示内容不变时保留虚拟行、滚动位置和筛选。
            var previous=flowSource;
            flowSource=rows;
            if(SameFlowRows(previous,rows))return;
            SetFlowOptions();
            ApplyFlowFilters(false);
        }

        void FlowOptionsChanged(object sender,RoutedEventArgs e)
        {
            if(changingFlow)return;
            changingFlow=true;
            string phase=FlowChoice(flowStatus);
            if((sender==Flag("FlowMine") && Flag("FlowMine").IsChecked==true && (phase=="进行中" || phase=="已完成")) ||
                (Flag("FlowCompleted").IsChecked!=true && phase=="已完成"))flowStatus.SelectedIndex=0;
            changingFlow=false;
            SetFlowOptions();
            ApplyFlowFilters(true);
        }
        static string FlowChoice(ComboBox picker)
        {
            return picker.SelectedIndex<1?null:(string)picker.SelectedItem;
        }
        static void FlowChoices(ComboBox picker,string caption,IEnumerable<string> choices)
        {
            var selected=FlowChoice(picker);
            var options=new[]{caption}.Concat(choices.Where(v=>!String.IsNullOrWhiteSpace(v)).Distinct()).ToList();
            if(selected!=null && !options.Contains(selected))options.Add(selected);
            if(options.SequenceEqual(picker.Items.Cast<string>()))return;
            picker.ItemsSource=options;
            picker.SelectedItem=selected??caption;
        }
        void SetFlowOptions()
        {
            changingFlow=true;
            try
            {
                bool completed=Flag("FlowCompleted").IsChecked==true;
                var available=flowSource.Where(r=>completed || r.Status!="已完成").ToList();
                FlowChoices(flowProject,"全部项目",available.Select(r=>r.Project));
                FlowChoices(flowWorkspace,"全部工作区",available.Select(r=>r.Workspace));
                FlowChoices(flowStatus,"全部状态",flowPhases.Take(completed?6:5));
            }
            finally{changingFlow=false;}
        }
        static bool FlowContains(string text,string term)
        {
            return text!=null && text.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0;
        }
        void ApplyFlowFilters(bool restart)
        {
            if(changingFlow || flowSource==null)return;
            string project=FlowChoice(flowProject),workspaceName=FlowChoice(flowWorkspace),phase=FlowChoice(flowStatus);
            bool mine=Flag("FlowMine").IsChecked==true,completed=Flag("FlowCompleted").IsChecked==true;
            string search=Box("FlowSearch").Text,term=search.Trim();
            Show("FlowReset",project!=null || workspaceName!=null || phase!=null || search.Length>0 || mine || completed);
            Show("FlowClear",search.Length>0);Show("FlowHint",search.Length==0);
            // 图表始终反映其他筛选条件下的分布，再按所选状态缩小下方列表。
            var scope=flowSource.Where(r=>(completed || r.Status!="已完成") && (!mine || r.Mine) &&
                (project==null || r.Project==project) && (workspaceName==null || r.Workspace==workspaceName) &&
                (term.Length==0 || FlowContains(r.Key,term) || FlowContains(r.Title,term) ||
                 FlowContains(r.Project,term) || FlowContains(r.Workspace,term) || FlowContains(r.Stage,term))).ToList();
            var visible=phase==null?scope:scope.Where(r=>r.Status==phase).ToList();
            DrawFlowSummary(scope,phase,completed);
            Label("FlowTotal").Text=visible.Count+" 项任务";
            Label("FlowCount").Text="共 "+visible.Count+" 项任务";
            Label("FlowScope").Text=completed?"包含已完成任务":"已隐藏完成任务";
            Show("FlowEmpty",visible.Count==0);
            SizeFlowPickers();
            var scroll=flowList.Template.FindName("FlowScroller",flowList) as ScrollViewer;
            var old=flowList.ItemsSource as List<FlowRow>;
            if(SameFlowRows(old,visible))
            {
                if(restart && scroll!=null)scroll.ScrollToTop();
                return;
            }
            // 后台更新可能插入新任务，按原首个可见任务和行内偏移恢复位置。
            double offset=restart || scroll==null?0:scroll.VerticalOffset;
            if(old!=null)
            {
                var opened=old.Where(r=>r.Expanded).ToDictionary(r=>r.Id,r=>r.Turn);
                foreach(var row in visible)
                {
                    string turn;
                    row.Expanded=opened.TryGetValue(row.Id,out turn) && turn==row.Turn;
                }
            }
            if(offset>0 && old!=null && old.Count>0)
            {
                var first=old.Select(r=>flowList.ItemContainerGenerator.ContainerFromItem(r) as FrameworkElement)
                    .FirstOrDefault(c=>c!=null && c.IsVisible && c.TranslatePoint(new Point(0,c.ActualHeight),flowList).Y>0);
                if(first!=null)
                {
                    var anchor=(FlowRow)first.DataContext;
                    int next=visible.FindIndex(r=>r.Id==anchor.Id);
                    if(next>=0)offset=Math.Max(0,offset+(next-old.IndexOf(anchor))*(FlowWidth<=950?76:62));
                }
            }
            if(old!=null)
            {
                var picked=old.Where(x=>x.Selected && x.CanArchive).ToDictionary(x=>x.Id,x=>x.Turn);
                foreach(var row in visible)
                {
                    string turn;
                    row.Selected=row.CanArchive && picked.TryGetValue(row.Id,out turn) && row.Turn==turn;
                }
            }
            flowList.ItemsSource=visible;
            UpdateFlowSelection();
            if(scroll!=null)scroll.ScrollToVerticalOffset(offset);
        }

        void DrawFlowSummary(List<FlowRow> scope,string selected,bool completed)
        {
            int[] counts=new int[completed?6:5];
            foreach(var row in scope)
            {
                int index=Array.IndexOf(flowPhases,row.Status);
                if(index>=0 && index<counts.Length)counts[index]++;
            }
            if(flowCounts!=null && flowSelection==selected && counts.SequenceEqual(flowCounts))return;
            flowCounts=counts;flowSelection=selected;
            var bar=UI<Grid>("FlowBar");
            var legend=UI<UniformGrid>("FlowLegend");
            bar.Children.Clear();bar.ColumnDefinitions.Clear();legend.Children.Clear();
            int total=counts.Length;
            legend.Columns=LegendColumns(total);
            for(int i=0;i<total;i++)
            {
                var phase=flowPhases[i];
                int count=counts[i];
                bool active=selected==phase;
                RoutedEventHandler select=(s,e)=>flowStatus.SelectedItem=FlowChoice(flowStatus)==phase?flowStatus.Items[0]:phase;
                string caption=phase+" · "+count+" 项";
                if(count>0)
                {
                    var segment=new Button{Tag=phase,ToolTip=caption,Template=(ControlTemplate)flowView.Resources["FlowBand"],
                        Background=(Brush)flowView.Resources["FlowTone"+i],Opacity=selected==null || active?1:.23,
                        Margin=new Thickness(bar.Children.Count==0?0:3,0,0,0),Padding=new Thickness(0)};
                    AutomationProperties.SetName(segment,caption);
                    Grid.SetColumn(segment,bar.Children.Count);
                    bar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(count,GridUnitType.Star),MinWidth=bar.Children.Count==0?2:5});
                    segment.Click+=select;bar.Children.Add(segment);
                }
                var body=new DockPanel();
                if(i<total-1)
                {
                    var divider=new Border{Width=1,Height=22,Background=Ink("#E1E7EF")};
                    divider.SetResourceReference(UIElement.VisibilityProperty,"FlowDivider");
                    DockPanel.SetDock(divider,Dock.Right);body.Children.Add(divider);
                }
                var label=new ContentControl{Tag="Legend",Content=phase,ContentTemplate=(DataTemplate)flowView.Resources["FlowPhase"],
                    Foreground=Ink(active?"#0967BD":"#445871"),Focusable=false,IsHitTestVisible=false};
                label.SetResourceReference(Control.FontSizeProperty,"FlowLegendSize");
                body.Children.Add(label);
                var value=new TextBlock{Text=count.ToString(),FontFamily=new FontFamily("Segoe UI"),FontWeight=FontWeights.SemiBold,
                    Foreground=Ink("#19334E"),TextWrapping=TextWrapping.NoWrap,VerticalAlignment=VerticalAlignment.Center};
                value.SetResourceReference(TextBlock.FontSizeProperty,"FlowNumberSize");
                value.SetResourceReference(FrameworkElement.MarginProperty,"FlowNumberInset");
                body.Children.Add(value);
                var option=new Button{Content=body,Tag=phase,Margin=new Thickness(0),Height=40,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    Background=active?Ink("#F0F6FC"):Brushes.Transparent};
                option.SetResourceReference(Control.PaddingProperty,i==0?"FlowFirstInset":"FlowLegendInset");
                AutomationProperties.SetName(option,caption);
                option.Click+=select;legend.Children.Add(option);
            }
        }

        void InvokeFlow(FlowRow shown,bool action)
        {
            if(shown==null)return;
            var row=flowSource.FirstOrDefault(r=>r.Id==shown.Id);
            if(row==null || row.Turn!=shown.Turn || (action && (!row.Enabled || row.Action!=shown.Action || row.Status!=shown.Status || String.IsNullOrWhiteSpace(row.Action) ||
                (shown.Step==null?row.Step!=null:!shown.Step.Same(row.Step)))))return;
            if(action)DoFlow(row);else OpenFlow(row);
        }

        double FlowWidth {get{return flowView.ActualWidth>0?flowView.ActualWidth:1200;}}
        int LegendColumns(int count){return FlowWidth>=count*101+20?count:FlowWidth<340?2:3;}
        void ArrangeWorkflowView()
        {
            double width=FlowWidth;
            bool compact=width<=998,narrow=width<=713,small=width<=583;
            var styles=flowView.Resources;
            double edge=narrow?11:compact?19:30;
            styles["FlowCardRow"]=narrow?1:0;
            styles["FlowCardFooter"]=narrow?2:0;
            styles["FlowCardSpan"]=narrow?7:1;
            styles["FlowTitleColumn"]=narrow?0:1;
            styles["FlowUpdatedColumn"]=narrow?6:5;
            styles["FlowUpdatedAlign"]=narrow?HorizontalAlignment.Right:HorizontalAlignment.Left;
            styles["FlowTitleHeight"]=new GridLength(narrow?50:0);
            styles["FlowFootHeight"]=new GridLength(narrow?35:0);
            styles["FlowCardInset"]=narrow?new Thickness(13,8,13,8):new Thickness(0);
            styles["FlowCardMargin"]=narrow?new Thickness(0,0,0,9):new Thickness(0);
            styles["FlowCardFrame"]=narrow?new Thickness(1):new Thickness(0,0,0,1);
            styles["FlowCardRound"]=new CornerRadius(narrow?5:0);
            styles["FlowTableOnly"]=narrow?Visibility.Collapsed:Visibility.Visible;
            styles["FlowCardOnly"]=narrow?Visibility.Visible:Visibility.Collapsed;
            styles["FlowBelowTitle"]=!narrow && width<=950?Visibility.Visible:Visibility.Collapsed;
            var header=UI<Grid>("FlowHeader");
            UI<Grid>("FlowMain").RowDefinitions[4].Height=new GridLength(narrow?0:37);
            header.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
            UI<Grid>("FlowMain").Margin=new Thickness(edge,0,edge,0);
            UpdateFlowSelection();
            UI<DockPanel>("FlowIntro").Margin=narrow?new Thickness(0,11,0,11):new Thickness(0,23,0,18);
            Label("FlowHeading").FontSize=small?20:24;
            Show("FlowCounter",!narrow);
            Flag("FlowMine").FontSize=Flag("FlowCompleted").FontSize=small?12:13;
            Flag("FlowMine").Margin=new Thickness(0,0,small?4:15,0);
            var legend=UI<UniformGrid>("FlowLegend");
            legend.Margin=narrow?new Thickness(0,8,0,8):new Thickness(0,16,0,21);
            legend.Columns=LegendColumns(Flag("FlowCompleted").IsChecked==true?6:5);
            styles["FlowLegendSize"]=compact?12.0:13.0;
            styles["FlowNumberSize"]=narrow?15.0:compact?20.0:23.0;
            styles["FlowNumberInset"]=new Thickness(narrow?5:compact?8:13,0,0,0);
            styles["FlowFirstInset"]=new Thickness(1,0,0,0);
            styles["FlowLegendInset"]=new Thickness(compact?3:14,0,0,0);
            styles["FlowDivider"]=compact?Visibility.Collapsed:Visibility.Visible;
            styles["FlowSymbolGap"]=new Thickness(0,0,small?3:compact?5:8,0);
            styles["FlowPickMark"]=width<=936?Visibility.Collapsed:Visibility.Visible;
            styles["FlowPickerInset"]=new Thickness(compact?8:11,0,compact?6:10,0);
            styles["FlowTitleSize"]=14.0;
            styles["FlowLabelSize"]=small?12.0:13.0;
            styles["FlowActionSize"]=narrow?12.0:13.0;
            styles["FlowActionPadding"]=new Thickness(small?3:narrow?7:11,0,small?3:narrow?7:11,0);
            int pad=narrow?0:compact?8:13;
            styles["FlowCellInset"]=new Thickness(pad,0,pad,0);
            styles["FlowActionInset"]=new Thickness(pad,0,narrow?0:5,0);
            UI<Grid>("FlowFilters").Margin=narrow?new Thickness(0,10,0,10):new Thickness(0,17,0,14);
            var find=UI<Border>("FlowFind");
            Grid.SetRow(find,small?0:1);Grid.SetColumn(find,small?0:1);
            find.Width=small?Double.NaN:narrow?152:compact?174:220;
            find.Margin=small?new Thickness(0,0,0,6):new Thickness(0);
            SizeFlowPickers();
            AlignFlowColumns();
        }
        void SizeFlowPickers()
        {
            double width=FlowWidth;
            bool compact=width<=998,narrow=width<=713,small=width<=583;
            int gap=narrow?5:8;
            double available=width-2*(narrow?11:compact?19:30)-(small?0:UI<Border>("FlowFind").Width)
                -(Btn("FlowReset").Visibility==Visibility.Visible?46:0)-3*gap;
            double normal=width>998?132:width>936?116:narrow?82:88;
            if(small)normal=Math.Max(74,Math.Floor((available-13)/3));
            double extra=Math.Max(0,(available-3*normal-13)/2);
            foreach(var picker in new[]{flowProject,flowWorkspace,flowStatus})
            {
                bool selected=picker.SelectedIndex>0;
                picker.Margin=new Thickness(0,0,gap,0);picker.FontSize=narrow?12:13;
                picker.Background=selected?Ink("#EDF5FE"):Brushes.White;
                picker.Foreground=Ink(selected?"#0967BD":"#354F6A");
                picker.BorderBrush=Ink(selected?"#BDD7F0":"#CFD9E5");
                double span=normal+(picker==flowWorkspace?13:0);
                if(!small && selected && picker!=flowStatus)span+=Math.Min(95,extra);
                picker.Width=span;
                picker.ToolTip=selected?picker.SelectedItem:null;
            }
        }
        void AlignFlowColumns()
        {
            var scroll=flowList.Template.FindName("FlowScroller",flowList) as ScrollViewer;
            double width=FlowWidth;
            bool wide=width>1163,compact=width<=998,narrow=width<=713,small=width<=583;
            double viewport=scroll!=null && scroll.ViewportWidth>0?scroll.ViewportWidth:flowList.ActualWidth;
            UI<Grid>("FlowHeader").Margin=new Thickness(0,0,Math.Max(0,flowList.ActualWidth-viewport),0);
            double phase=narrow?108:compact?108:wide?136:119;
            double action=narrow?116:compact?134:wide?152:136;
            double updated=narrow?0:compact?102:wide?128:105;
            bool stack=width<=950;
            double project=narrow?0:Math.Round(viewport*(stack ? .21 : .14));
            double workspaceWidth=width<=1225?0:Math.Round(viewport*.14);
            var styles=flowView.Resources;
            styles["FlowStageWidth"]=new GridLength(stack?0:Math.Round(viewport*.21));
            styles["FlowCompact"]=stack?Visibility.Visible:Visibility.Collapsed;
            styles["FlowRegular"]=stack?Visibility.Collapsed:Visibility.Visible;
            styles["FlowLines"]=narrow?Visibility.Collapsed:Visibility.Visible;
            styles["FlowColumns"]=narrow?3:6;
            styles["FlowLineHeight"]=new GridLength(narrow?24:stack?75:61);
            styles["FlowPhaseWidth"]=new GridLength(phase);
            styles["FlowProjectWidth"]=new GridLength(project);
            styles["FlowWorkspaceWidth"]=new GridLength(Math.Max(0,workspaceWidth));
            styles["FlowUpdatedWidth"]=new GridLength(updated);
            styles["FlowActionWidth"]=new GridLength(action);
        }
    }
}
