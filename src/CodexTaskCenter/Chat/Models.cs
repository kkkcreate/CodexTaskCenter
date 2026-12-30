using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    // 对话共享一份只读模型目录。刷新期间沿用上次结果，多个窗口同时打开也只读取一次。
    sealed class ModelCatalog
    {
        readonly Func<List<Map>> query;
        readonly object gate=new object();
        Task<List<Map>> loading;
        List<Map> cached;
        DateTime next;
        internal ModelCatalog(Func<List<Map>> query){this.query=query;}
        internal string Error {get;private set;}
        internal Task<List<Map>> Read(bool retry=false)
        {
            lock(gate)
            {
                if((retry || DateTime.UtcNow>=next) && (loading==null || loading.IsCompleted))
                    loading=Task.Run(()=>Refresh());
                return cached==null?loading:Task.FromResult(cached);
            }
        }
        List<Map> Refresh()
        {
            List<Map> rows=null;
            string reason=null;
            try{rows=query();}catch(Exception ex){reason=ex.GetBaseException().Message;}
            lock(gate)
            {
                Error=reason;
                if(rows!=null && rows.Count>0){cached=rows;next=DateTime.UtcNow.AddMinutes(15);}
                else next=DateTime.UtcNow.AddSeconds(10);
                return cached;
            }
        }
    }

    sealed partial class ChatView
    {
        Popup modelPanel;
        TextBlock modelNotice;
        string serviceTier;
        // 保留整组选择，才能区分“恢复默认”的三个空值和未调整的当前配置。
        TurnSettings nextModel;
        string ChosenModel {get{return nextModel==null?model:nextModel.Model;}}
        string ChosenEffort {get{return nextModel==null?effort:nextModel.Effort;}}
        string ChosenTier {get{return nextModel==null?serviceTier:nextModel.ServiceTier;}}
        static readonly ModelCatalog sharedCatalog=new ModelCatalog(SharedServer.Models);
        ModelCatalog catalog=sharedCatalog;
        static async void WarmModels(){await sharedCatalog.Read();}
        internal static List<Map> RelayModels(ApiProfile account)
        {
            return account.ReadModels().Select(id=>new Map{{"id",id},{"model",id}}).ToList();
        }
        string DisplayModel
        {
            get
            {
                var api=ApiProfile.Selected;
                return api!=null && api.Relay?api.PickModel(ChosenModel):ChosenModel??settings.Model;
            }
        }
        static string SpeedName(string tier)
        {
            switch(tier)
            {
                case "priority":case "fast":return "极速";
                case "ultrafast":case "ultra":return "超极速";
                case "default":case "":case null:return "标准";
                default:return tier;
            }
        }
        static string[] Speeds(Map row)
        {
            var tiers=SharedServer.Rows(row,"serviceTiers").Select(t=>Conversation.Str(t,"id"))
                .Where(t=>t!="" && t!="default").Distinct().ToList();
            object legacy;
            if(tiers.Count==0 && row.TryGetValue("additionalSpeedTiers",out legacy) &&
                (legacy as System.Collections.IEnumerable??new object[0]).OfType<string>().Contains("fast"))tiers.Add("priority");
            return tiers.ToArray();
        }
        string CurrentSpeed(string[] tiers)
        {
            string tier=ChosenTier??settings.ServiceTier;
            if(tier=="fast" && tiers.Contains("priority"))tier="priority";
            return tiers.Contains(tier)?tier:"default";
        }
        static string ModelKey(Map row)
        {
            string name=Conversation.Str(row,"model");
            return name==""?Conversation.Str(row,"id"):name;
        }
        static string[] Levels(Map row)
        {
            // 服务可能额外返回 persistent，普通对话滑杆只展示可选的推理强度。
            return SharedServer.Rows(row,"supportedReasoningEfforts").Select(x=>Conversation.Str(x,"reasoningEffort"))
                .Where(x=>x!="" && x!="persistent").Distinct().ToArray();
        }
        static string DefaultLevel(Map row)
        {
            var choices=Levels(row);
            string value=Conversation.Str(row,"defaultReasoningEffort");
            return choices.Contains(value)?value:choices.FirstOrDefault();
        }
        void ChooseModel(string name,string level,string tier)
        {
            if(!CanChooseSettings)return;
            nextModel=new TurnSettings{Model=name,Effort=level,ServiceTier=tier};
            ApplyTurnSettings();UpdateComposer();
        }
        void SelectLevel(Map row,string value)
        {
            string next=ModelKey(row);
            ChooseModel(next,value,next!=(ChosenModel??settings.Model)?CurrentSpeed(Speeds(row)):ChosenTier);
        }
        async void Models(bool force=false)
        {
            var b=Btn("Model");
            if(!CanChooseSettings || !b.IsEnabled)return;
            if(modelPanel!=null && modelPanel.IsOpen){modelPanel.IsOpen=false;return;}
            var surface=new Grid{Width=256,Margin=new Thickness(12,10,12,12)};
            surface.Children.Add(new Border{CornerRadius=new CornerRadius(17),Background=Brushes.White,BorderBrush=Shade(230),BorderThickness=new Thickness(1),
                Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=14,Opacity=.11,ShadowDepth=3}});
            var outer=new Border{Padding=new Thickness(10,7,10,9),Background=Brushes.Transparent,Child=Caption("正在读取可用模型…")};
            var content=new DockPanel();
            modelNotice=Caption("更改将在下一轮生效");
            modelNotice.Foreground=Shade(82);modelNotice.Margin=new Thickness(14,10,14,0);
            modelNotice.Visibility=ForNextTurn?Visibility.Visible:Visibility.Collapsed;
            DockPanel.SetDock(modelNotice,Dock.Top);
            content.Children.Add(modelNotice);content.Children.Add(outer);surface.Children.Add(content);
            outer.Resources.MergedDictionaries.Add(Root.Resources);
            var popup=modelPanel=new Popup{Child=surface,AllowsTransparency=true,StaysOpen=false,PlacementTarget=b,Placement=PlacementMode.Top,VerticalOffset=6,HorizontalOffset=-150};
            var route=ApiProfile.Selected;
            if(route!=null && route.Relay)
            {
                surface.Loaded+=(s,e)=>Reveal(surface);
                DropMenu.Open(popup);
                try
                {
                    var items=await Task.Run(()=>RelayModels(route));
                    if(popup.IsOpen && ApiProfile.Selected==route && CanChooseSettings)
                        outer.Child=ModelList(items,items.FirstOrDefault(x=>ModelKey(x)==DisplayModel),outer,popup);
                }
                catch(Exception){outer.Child=Caption("无法读取模型，请检查服务地址和密钥。");}
                return;
            }
            var request=catalog.Read(force);
            bool ready=request.IsCompleted && request.Result!=null;
            if(ready)outer.Child=Strength(request.Result,outer,popup);
            surface.Loaded+=(s,e)=>Reveal(surface);
            DropMenu.Open(popup);
            outer.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){popup.IsOpen=false;e.Handled=true;input.Focus();}};
            if(ready)return;
            var rows=await request;
            if(!popup.IsOpen || !CanChooseSettings)return;
            if(rows!=null){outer.Child=Strength(rows,outer,popup);return;}
            var failure=new StackPanel();
            failure.Children.Add(new TextBlock{Text=catalog.Error??"暂时无法读取模型，沿用当前设置",TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=Shade(96)});
            var retry=new Button{Content="重新读取",HorizontalAlignment=HorizontalAlignment.Right};
            retry.Click+=(s,e)=>{popup.IsOpen=false;Models(true);};
            failure.Children.Add(retry);
            outer.Child=failure;
        }
        void PickSpeed(List<Map> rows,Border outer,Popup popup,string tier)
        {
            if(!CanChooseSettings)return;
            ChooseModel(ChosenModel,ChosenEffort,tier);
            outer.Child=Strength(rows,outer,popup);
        }
        FrameworkElement SpeedMenu(List<Map> rows,Map current,Border outer,Popup popup,string[] tiers)
        {
            var list=new StackPanel();
            var back=new Button{Content="‹   速度",HorizontalAlignment=HorizontalAlignment.Left};
            back.Click+=(s,e)=>outer.Child=Strength(rows,outer,popup);
            list.Children.Add(back);
            foreach(string tier in new[]{"default"}.Concat(tiers))
            {
                var label=new DockPanel{Width=202};
                if(tier==CurrentSpeed(tiers))
                {
                    var mark=ActionIcons.Icon(ActionIcons.Check,Shade(52));DockPanel.SetDock(mark,Dock.Right);label.Children.Add(mark);
                }
                var text=Caption(SpeedName(tier),13);text.Foreground=Shade(35);label.Children.Add(text);
                var button=new Button{Content=label,ToolTip=tier=="default"?"标准速度":"速度更快，会消耗更多用量"};
                button.Click+=(s,e)=>PickSpeed(rows,outer,popup,tier);
                list.Children.Add(button);
            }
            return list;
        }
        FrameworkElement Strength(List<Map> rows,Border outer,Popup popup)
        {
            var current=rows.FirstOrDefault(x=>ModelKey(x)==(ChosenModel??settings.Model))??
                rows.FirstOrDefault(x=>Conversation.Str(x,"isDefault")=="True")??rows.First();
            var choices=Levels(current);
            var selected=ChosenEffort??settings.Effort;
            if(!choices.Contains(selected))selected=DefaultLevel(current);
            var panel=new StackPanel();
            var top=new DockPanel();
            var tiers=Speeds(current);
            bool fast=CurrentSpeed(tiers)!="default";
            var bolt=new System.Windows.Shapes.Path{Data=(Geometry)Root.FindResource("SpeedIcon"),Width=16,Height=16,
                Stroke=fast?SpeedBlue:Shade(138),Fill=fast?SpeedBlue:Brushes.Transparent,StrokeThickness=fast?1.65:1.25,StrokeLineJoin=PenLineJoin.Round};
            var action=(Style)Root.FindResource("modelAction");
            var lightning=new Button{Name="Speed",Content=bolt,Style=action,Width=26,Height=26,
                Visibility=tiers.Length==0?Visibility.Hidden:Visibility.Visible,
                ToolTip=SpeedHint(current,tiers,fast),Background=fast?Shade(243):Brushes.Transparent};
            ToolTipService.SetInitialShowDelay(lightning,300);
            System.Windows.Automation.AutomationProperties.SetName(lightning,"速度 · "+SpeedName(CurrentSpeed(tiers)));
            var reset=new Button{Content="\uE72C",FontFamily=new FontFamily("Segoe MDL2 Assets"),Style=action,Width=26,Height=26,Foreground=Shade(138)};
            System.Windows.Automation.AutomationProperties.SetName(reset,"恢复模型默认强度");
            reset.Click+=(s,e)=>{SelectLevel(current,DefaultLevel(current));outer.Child=Strength(rows,outer,popup);};
            lightning.Click+=(s,e)=>{
                if(tiers.Length==1)PickSpeed(rows,outer,popup,fast?"default":tiers[0]);
                else if(tiers.Length>1)outer.Child=SpeedMenu(rows,current,outer,popup,tiers);
            };
            DockPanel.SetDock(reset,Dock.Right);top.Children.Add(reset);top.Children.Add(lightning);
            var title=new StackPanel();
            var strength=Caption(EffortName(selected)??"默认",13);strength.Foreground=SpeedBlue;strength.FontWeight=FontWeights.SemiBold;strength.TextAlignment=TextAlignment.Center;
            var name=Caption(TurnSettings.Label(ModelKey(current))+"  ›",11.5);name.Foreground=Shade(108);name.TextAlignment=TextAlignment.Center;
            title.Children.Add(strength);title.Children.Add(name);
            var models=new Button{Content=title,Style=action,HorizontalAlignment=HorizontalAlignment.Center,Padding=new Thickness(6,2,6,3)};
            System.Windows.Automation.AutomationProperties.SetName(models,"选择模型");
            models.Click+=(s,e)=>{outer.Child=ModelList(rows,current,outer,popup);Reveal(outer.Parent as FrameworkElement);};
            top.Children.Add(models);panel.Children.Add(top);
            int index=Array.IndexOf(choices,selected);
            if(choices.Length<2)return panel;
            var hint=Caption("使用额度消耗更快",11.5);
            hint.Foreground=Shade(145);hint.TextAlignment=TextAlignment.Center;hint.Margin=new Thickness(0,2,0,1);
            title.Children.Add(hint);
            var track=new Grid{Height=30,Background=Brushes.Transparent,Margin=new Thickness(3,6,3,0),Cursor=Cursors.Hand,Focusable=true};
            var background=new Border{Background=Shade(232),Height=24,CornerRadius=new CornerRadius(12)};
            var fill=new Border{Background=new SolidColorBrush(Color.FromRgb(0,130,250)),Height=24,HorizontalAlignment=HorizontalAlignment.Left,CornerRadius=new CornerRadius(12)};
            var handle=new Border{CornerRadius=new CornerRadius(14),Width=28,Height=28,Background=Brushes.White,BorderThickness=new Thickness(1),BorderBrush=Shade(221),
                HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false};
            track.Children.Add(background);track.Children.Add(fill);
            var blue=fill.Background;
            var violet=new LinearGradientBrush{StartPoint=new Point(0,.5),EndPoint=new Point(1,.5)};
            violet.GradientStops.Add(new GradientStop(Color.FromRgb(43,68,220),0));
            violet.GradientStops.Add(new GradientStop(Color.FromRgb(120,113,255),.28));
            violet.GradientStops.Add(new GradientStop(Color.FromRgb(184,131,255),.54));
            violet.GradientStops.Add(new GradientStop(Color.FromRgb(102,70,255),1));
            Grid trail=null,ultraTrail=null;
            var dots=new List<Border>();
            foreach(var choice in choices)
            {
                var dot=new Border{Width=4,Height=4,CornerRadius=new CornerRadius(2),HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false};
                dots.Add(dot);track.Children.Add(dot);
            }
            track.Children.Add(handle);
            Action redraw=()=>{
                bool ultra=choices[index]=="ultra";
                hint.Visibility=ultra?Visibility.Visible:Visibility.Collapsed;
                strength.Foreground=ultra?UltraInk:SpeedBlue;
                fill.Background=ultra?violet:blue;
                fill.Child=ultra?(ultraTrail??(ultraTrail=SpeedTrail(true))):fast?(trail??(trail=SpeedTrail())):null;
                double spacing=Math.Max(1,track.ActualWidth-28)/(choices.Length-1);
                for(int i=0;i<dots.Count;i++)
                {
                    dots[i].Margin=new Thickness(12+i*spacing,0,0,0);
                    dots[i].Background=i<=index?(fast || ultra)?Brushes.Transparent:new SolidColorBrush(Color.FromRgb(97,179,255)):Shade(180);
                }
                handle.Margin=new Thickness(index*spacing,0,0,0);
                fill.Width=index*spacing+20;
                strength.Text=EffortName(choices[index]);
                System.Windows.Automation.AutomationProperties.SetName(track,"推理强度 "+strength.Text);
            };
            Action<double> choose=x=>{
                index=Math.Min(choices.Length-1,Math.Max(0,(int)Math.Round((x-14)*(choices.Length-1)/Math.Max(1,track.ActualWidth-28))));
                SelectLevel(current,choices[index]);redraw();
            };
            track.SizeChanged+=(s,e)=>redraw();
            track.MouseLeftButtonDown+=(s,e)=>{track.Focus();track.CaptureMouse();choose(e.GetPosition(track).X);e.Handled=true;};
            track.MouseMove+=(s,e)=>{if(track.IsMouseCaptured)choose(e.GetPosition(track).X);};
            track.MouseLeftButtonUp+=(s,e)=>{if(track.IsMouseCaptured){track.ReleaseMouseCapture();e.Handled=true;}};
            track.KeyDown+=(s,e)=>{
                if(e.Key!=Key.Right && e.Key!=Key.Left)return;
                index=Math.Max(0,Math.Min(index+(e.Key==Key.Left?-1:1),choices.Length-1));
                SelectLevel(current,choices[index]);redraw();e.Handled=true;
            };
            panel.Children.Add(track);return panel;
        }
        FrameworkElement ModelList(List<Map> rows,Map current,Border outer,Popup popup)
        {
            var list=new StackPanel{Margin=new Thickness(0,0,2,0)};
            var heading=Caption("选择模型");heading.Margin=new Thickness(9,3,0,6);list.Children.Add(heading);
            var main=Caption("默认",12.5);main.Foreground=Shade(40);
            var defaults=new StackPanel();defaults.Children.Add(main);defaults.Children.Add(Caption("推荐模型集",11.5));
            bool relay=ApiProfile.Selected!=null && ApiProfile.Selected.Relay;
            if(relay)defaults.Children[1].SetValue(TextBlock.TextProperty,"当前接口的默认模型");
            var rowStyle=(Style)Root.FindResource("modelRow");
            var reset=new Button{Content=defaults,Style=rowStyle,Padding=new Thickness(8,4,8,5)};
            reset.Click+=(s,e)=>{ChooseModel(null,null,null);popup.IsOpen=false;};list.Children.Add(reset);
            foreach(var row in rows)
            {
                var cell=new DockPanel();
                if(row==current){var tick=ActionIcons.Icon(ActionIcons.Check,Shade(52));DockPanel.SetDock(tick,Dock.Right);cell.Children.Add(tick);}
                var name=Caption(TurnSettings.Label(ModelKey(row)),12.5);name.Foreground=Shade(40);cell.Children.Add(name);
                var entry=new Button{Style=rowStyle,Padding=new Thickness(8,5,6,5),Height=29,Content=cell};
                entry.Click+=(s,e)=>{
                    if(relay){ChooseModel(ModelKey(row),null,null);popup.IsOpen=false;return;}
                    SelectLevel(row,Levels(row).Contains(ChosenEffort??settings.Effort)?ChosenEffort??settings.Effort:DefaultLevel(row));
                    outer.Child=Strength(rows,outer,popup);
                };
                list.Children.Add(entry);
            }
            var view=new ScrollViewer{MaxHeight=Math.Max(150,Math.Min(Root.ActualHeight-130,306)),Margin=new Thickness(-6,0,-9,0),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=list};
            return view;
        }
    }
}
