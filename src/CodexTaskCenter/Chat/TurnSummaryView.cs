using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ShapePath=System.Windows.Shapes.Path;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        readonly HashSet<string> summarizedTurns=new HashSet<string>();

        async void FinishSummary(string id,string turn,TurnSummary summary)
        {
            MessageBlock original;
            if(String.IsNullOrEmpty(id) || summary==null || !summary.HasData || !messages.TryGetValue(id,out original))return;
            await Task.Run(()=>summary.Build());
            MessageBlock current;
            if(closed || !messages.TryGetValue(id,out current) || current!=original)return;
            bool follow=AtLatest;
            ShowSummary(id,turn,summary);
            if(follow)scroll.ScrollToEnd();
        }

        void ShowSummary(string id,string turn,TurnSummary summary)
        {
            MessageBlock item;
            if(summary==null || String.IsNullOrEmpty(turn) || !messages.TryGetValue(id,out item) || item.Body==null ||
                !summarizedTurns.Add(turn) || summary.Files.Count==0 && summary.Pages.Count==0)return;
            var cards=new StackPanel{Margin=new Thickness(0,0,0,4)};
            foreach(var page in summary.Pages)cards.Children.Add(PreviewLink(page));
            if(summary.Files.Count!=0)cards.Children.Add(ChangeCard(turn,summary));
            item.Body.Children.Insert(item.Body.Children.Count-1,cards);
        }

        static Border ResultBox(FrameworkElement content)
        {
            return new Border{Child=content,Background=Brushes.White,BorderBrush=Shade(232),
                BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(11),Margin=new Thickness(0,10,0,0)};
        }

        Button SummaryAction(object content,string title,Action click)
        {
            var button=new Button{Content=content,Style=(Style)Root.FindResource("SummaryAction"),FontSize=13};
            AutomationProperties.SetName(button,title);
            button.Click+=(s,e)=>click();
            return button;
        }

        Border PreviewLink(TurnPage page)
        {
            var row=new DockPanel{Margin=new Thickness(12,12,15,12)};
            var actions=new StackPanel{Orientation=Orientation.Horizontal};
            var open=new Button{Content="打开",Style=(Style)Root.FindResource("OpenAction"),Padding=new Thickness(9,0,7,0)};
            open.Click+=(s,e)=>OpenUserWebLink(page.Address);
            var more=new Button{Style=(Style)Root.FindResource("OpenArrow"),ToolTip="更多打开方式"};
            AutomationProperties.SetName(more,"更多打开方式");
            var menu=new ContextMenu{Placement=PlacementMode.Bottom,PlacementTarget=more,FontSize=12};
            var style=Root.TryFindResource("Flyout") as Style;
            if(style!=null)menu.Style=style;
            var external=new MenuItem{Header="在浏览器中打开"};
            external.Click+=(s,e)=>{try{JiraBoard.OpenHttp(page.Address.AbsoluteUri);}catch(Exception ex){ChatError(ex);}};
            var copy=new MenuItem{Header="复制链接"};
            copy.Click+=(s,e)=>{try{Clipboard.SetText(page.Address.AbsoluteUri);}catch(Exception ex){ChatError(ex);}};
            menu.Items.Add(external);menu.Items.Add(copy);
            more.ContextMenu=menu;
            more.Click+=(s,e)=>DropMenu.Toggle(menu);
            actions.Children.Add(open);actions.Children.Add(more);
            var tools=new Border{Style=(Style)Root.FindResource("OpenGroup"),Child=actions,Height=29,VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(tools,Dock.Right);row.Children.Add(tools);
            var name=new DockPanel();
            var globe=Glyph("\uE774",19);globe.Margin=new Thickness(0,0,16,0);
            globe.Foreground=new SolidColorBrush(Color.FromRgb(3,178,230));
            name.Children.Add(globe);
            var title=Caption(page.Title,13);title.Foreground=Shade(35);title.FontWeight=FontWeights.SemiBold;
            name.Children.Add(title);
            var link=SummaryAction(name,"打开 "+page.Title,()=>OpenUserWebLink(page.Address));
            link.Padding=new Thickness(10,4,4,4);link.ToolTip=page.Title+"\n"+page.Address.AbsoluteUri;row.Children.Add(link);
            return ResultBox(row);
        }

        ShapePath ChangeIcon(Thickness margin)
        {
            return new ShapePath{Data=(Geometry)Root.FindResource("ChangeGlyph"),Width=16,Height=16,Margin=margin,
                Stroke=Shade(98),StrokeThickness=1.5,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center};
        }

        static StackPanel LineCounts(int plus,int minus)
        {
            var row=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            var add=Caption("+"+plus,12);add.Foreground=new SolidColorBrush(Color.FromRgb(0,146,77));
            var remove=Caption("-"+minus,12);remove.Foreground=new SolidColorBrush(Color.FromRgb(207,38,52));
            remove.Margin=new Thickness(5,0,0,0);
            row.Children.Add(add);row.Children.Add(remove);
            return row;
        }

        string ChangeName(string file)
        {
            var root=(dir??"").Replace('\\','/').TrimEnd('/')+"/";
            if(root.Length>1 && file.StartsWith(root,StringComparison.OrdinalIgnoreCase))return file.Substring(root.Length);
            // 跨工作区的历史记录保留目录上下文，完整路径放在提示中。
            int src=file.LastIndexOf("/src/",StringComparison.OrdinalIgnoreCase);
            if(src>=0)return file.Substring(src+1);
            return String.Join("/",file.Split('/').Reverse().Take(3).Reverse());
        }

        Border ChangeCard(string turn,TurnSummary summary)
        {
            var content=new StackPanel();
            int total=summary.Files.Count;
            var top=new DockPanel{Margin=new Thickness(11,11,11,11)};
            var view=SummaryAction("查看变更","查看变更",()=>OpenChanges(turn,summary,0));
            view.Padding=new Thickness(9,4,9,4);view.BorderThickness=new Thickness(1);
            view.VerticalAlignment=VerticalAlignment.Center;view.HorizontalContentAlignment=HorizontalAlignment.Center;
            DockPanel.SetDock(view,Dock.Right);top.Children.Add(view);
            var symbol=new Border{Child=ChangeIcon(new Thickness(0)),Background=Shade(246),CornerRadius=new CornerRadius(9),
                Width=40,Height=40,Margin=new Thickness(0,0,11,0),VerticalAlignment=VerticalAlignment.Center};
            top.Children.Add(symbol);
            var label=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var heading=Caption("已编辑 "+total+" 个文件",13);
            heading.FontWeight=FontWeights.SemiBold;heading.Foreground=Shade(34);heading.Margin=new Thickness(0,0,0,3);
            label.Children.Add(heading);label.Children.Add(LineCounts(summary.Added,summary.Deleted));top.Children.Add(label);
            top.SizeChanged+=(s,e)=>symbol.Visibility=e.NewSize.Width<235?Visibility.Collapsed:Visibility.Visible;
            content.Children.Add(new Border{Child=top,BorderThickness=new Thickness(0,0,0,1),BorderBrush=Shade(235)});
            var list=new StackPanel{Margin=new Thickness(3,2,3,3)};
            content.Children.Add(list);
            Func<int,Button> row=index=>{
                var file=summary.Files[index];
                var line=new DockPanel();
                var stats=LineCounts(file.Added,file.Deleted);stats.Margin=new Thickness(8,0,0,0);
                DockPanel.SetDock(stats,Dock.Right);line.Children.Add(stats);
                string name=ChangeName(file.Path);
                var path=Caption(name,13);path.Foreground=Shade(82);line.Children.Add(path);
                var button=SummaryAction(line,"查看 "+name+" 的变更",()=>OpenChanges(turn,summary,index));
                button.ToolTip=file.Path;button.MinHeight=34;
                return button;
            };
            for(int i=0;i<Math.Min(3,total);i++)list.Children.Add(row(i));
            if(total>3)
            {
                var extra=new StackPanel{Visibility=Visibility.Collapsed};
                list.Children.Add(extra);
                var bar=new StackPanel{Orientation=Orientation.Horizontal};
                var count=Caption("再显示 "+(total-3)+" 个文件",13);count.Foreground=Shade(45);
                var arrow=new ShapePath{Style=(Style)Root.FindResource("FoldIcon"),Margin=new Thickness(8,0,0,0)};
                bar.Children.Add(count);bar.Children.Add(arrow);
                var toggle=SummaryAction(bar,count.Text,()=>{
                    bool expand=extra.Visibility!=Visibility.Visible;
                    if(expand && extra.Children.Count==0)
                        for(int i=3;i<total;i++)extra.Children.Add(row(i));
                    extra.Visibility=expand?Visibility.Visible:Visibility.Collapsed;
                    count.Text=expand?"收起":"再显示 "+(total-3)+" 个文件";
                    arrow.RenderTransform=new RotateTransform(expand?-90:0);
                });
                toggle.SetBinding(AutomationProperties.NameProperty,new System.Windows.Data.Binding("Text"){Source=count});
                toggle.HorizontalAlignment=HorizontalAlignment.Left;toggle.MinHeight=32;
                list.Children.Add(toggle);
            }
            return ResultBox(content);
        }

        // 查看保存的补丁，不读取当前分支的工作副本，避免之后提交或切换分支改变旧回复。
        void OpenChanges(string turn,TurnSummary summary,int index)
        {
            var tab=sideTabs.FirstOrDefault(t=>t.Kind==PageType.Changes && t.Path==turn);
            if(tab==null)
            {
                tab=AddSideTab(PageType.Changes,"本轮变更",turn);
                var page=new DockPanel{Margin=new Thickness(12)};
                var files=new ComboBox{ItemsSource=summary.Files.Select(f=>ChangeName(f.Path)).ToArray(),
                    HorizontalContentAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0,0,0,10),MinHeight=32};
                AutomationProperties.SetName(files,"本轮变更文件");
                DockPanel.SetDock(files,Dock.Top);page.Children.Add(files);
                var changes=new StackPanel();
                page.Children.Add(new ScrollViewer{Content=changes,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
                files.SelectionChanged+=(s,e)=>{
                    if(files.SelectedIndex<0)return;
                    var file=summary.Files[files.SelectedIndex];files.ToolTip=file.Path;
                    changes.Children.Clear();
                    changes.Children.Add(LineCounts(file.Added,file.Deleted));
                    int n=0;
                    foreach(var patch in file.Patches)
                    {
                        string label=file.Patches.Count==1?ChangeName(file.Path):"第 "+(++n)+" 次修改";
                        changes.Children.Add(new Border{Margin=new Thickness(0,9,4,5),Child=DiffView(patch,label),
                            BorderBrush=Shade(229),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6)});
                    }
                    changes.BringIntoView(new Rect(0,0,1,1));
                };
                tab.Page=page;
            }
            ((ComboBox)((DockPanel)tab.Page).Children[0]).SelectedIndex=index;
            ShowSideTab(tab);
        }
    }
}
