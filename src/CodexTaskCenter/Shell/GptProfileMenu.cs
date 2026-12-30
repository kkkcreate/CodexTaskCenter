using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        void SetupGptProfileMenu()
        {
            var profile=Btn("GptProfile");
            var menu=UI<Popup>("GptMenu");
            var card=UI<Border>("GptMenuCard");
            var rail=UI<Border>("MainRail");
            menu.PlacementTarget=profile;
            menu.CustomPopupPlacementCallback=(size,target,offset)=>{
                // 弹层坐标按设备像素计算，扣除阴影后，卡片左边线对齐导航栏右边线。
                var dpi=VisualTreeHelper.GetDpi(profile);
                double left=Math.Round((rail.ActualWidth-profile.TranslatePoint(new Point(),rail).X-12)*dpi.DpiScaleX);
                double top=target.Height-size.Height+Math.Round(9*dpi.DpiScaleY);
                return new[]{new CustomPopupPlacement(new Point(left,top),PopupPrimaryAxis.Vertical)};
            };
            profile.Loaded+=(s,e)=>{if(!closed)gpt.Refresh();};
            profile.IsVisibleChanged+=(s,e)=>{if(!profile.IsVisible)menu.IsOpen=false;};
            profile.IsEnabledChanged+=(s,e)=>{if(!profile.IsEnabled)menu.IsOpen=false;};
            profile.Click+=(s,e)=>{
                if(closed || InlinePrompt.Active)return;
                if(menu.IsOpen){menu.IsOpen=false;return;}
                card.Width=Root.ActualWidth>0?Math.Min(302,Math.Max(180,Root.ActualWidth-65)):302;
                card.MaxHeight=Root.ActualHeight>0?Math.Max(100,Root.ActualHeight-24):Double.PositiveInfinity;
                gpt.Refresh();
                DropMenu.Open(menu);
            };
            menu.Opened+=(s,e)=>{
                profile.Tag="Expanded";
                AutomationProperties.SetItemStatus(profile,"已展开");
                UI<ScrollViewer>("GptMenuScroll").ScrollToTop();
                card.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            };
            menu.Closed+=(s,e)=>{
                profile.Tag=null;
                AutomationProperties.SetItemStatus(profile,"已收起");
            };
            menu.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;menu.IsOpen=false;profile.Focus();return;}
                if(e.Key!=Key.Up && e.Key!=Key.Down)return;
                var focused=Keyboard.FocusedElement as UIElement;
                if(focused!=null)e.Handled=focused.MoveFocus(new TraversalRequest(e.Key==Key.Up?FocusNavigationDirection.Previous:FocusNavigationDirection.Next));
            };
            // 先收起浮层，再交给归档、设置和账号操作原有的焦点及确认逻辑。
            Btn("Archives").Click+=(s,e)=>menu.IsOpen=false;
            Btn("Settings").Click+=(s,e)=>menu.IsOpen=false;
            Btn("GptMenuSwitch").Click+=(s,e)=>{menu.IsOpen=false;OpenGptSettings(showSwitcher:true);};
            Btn("GptMenuQuota").Click+=(s,e)=>{menu.IsOpen=false;OpenGptSettings();};
            Btn("GptMenuResets").Click+=(s,e)=>{menu.IsOpen=false;OpenGptSettings(showResets:true);};
            Btn("GptMenuLogout").Click+=(s,e)=>{menu.IsOpen=false;if(!gpt.Busy && !gpt.LoggingIn && gpt.Current!=null)gpt.Logout();};
            Btn("GptMenuRetry").Click+=(s,e)=>gpt.Refresh(true);
            Btn("GptMenuLogin").Click+=(s,e)=>{
                if(gpt.LoggingIn){menu.IsOpen=false;gpt.CancelLogin();return;}
                if(gpt.Busy || gpt.Current!=null)return;
                menu.IsOpen=false;OpenGptSettings();gptPage.OpenLogin();
            };
            gpt.Changed+=UpdateGptProfileMenu;
            UpdateGptProfileMenu();
        }
        void UpdateGptProfileMenu()
        {
            if(closed)return;
            var user=gpt.Current;
            bool signedIn=user!=null,busy=gpt.Busy || gpt.LoggingIn;
            string name=signedIn?user.Name:null;
            if(String.IsNullOrWhiteSpace(name))name="GPT 账号";
            Brush avatar=null;
            if(signedIn)avatar=user.Photo==null?(Brush)Ink(user.ApiKey?"#8065BB":"#FA9810"):new ImageBrush(user.Photo){Stretch=Stretch.UniformToFill};
            UI<Border>("GptProfileAvatar").Background=UI<Border>("GptMenuAvatar").Background=avatar;
            Label("GptProfileInitials").Text=Label("GptMenuInitials").Text=signedIn && user.Photo==null?user.Initials:"";
            bool fallback=signedIn && user.Photo==null && String.IsNullOrWhiteSpace(user.Initials);
            Show("GptProfileFallback",fallback);Show("GptMenuFallback",fallback);
            Show("GptProfileGuest",!signedIn);Show("GptProfileAvatar",signedIn);
            Btn("GptProfile").ToolTip=signedIn?name+" · 账号菜单":"账号菜单";
            AutomationProperties.SetHelpText(Btn("GptProfile"),signedIn?name:"登录、归档和设置");
            Show("GptMenuSwitch",signedIn);
            Btn("GptMenuSwitch").IsEnabled=!busy;
            Label("GptMenuName").Text=name;
            Label("GptMenuPlan").Text=signedIn?(user.ApiKey?"API Key":user.Plan):"";
            Show("GptMenuPlan",signedIn && (user.ApiKey || !String.IsNullOrWhiteSpace(user.Plan)));
            AutomationProperties.SetName(Btn("GptMenuSwitch"),"切换账号 · "+name);
            var status=gpt.Message;
            if(String.IsNullOrWhiteSpace(status))
                status=gpt.LoggingIn?"等待浏览器登录…":busy?(signedIn?"正在更新账号信息…":"正在读取 GPT 账号…"):
                    !gpt.Loaded?"暂未获取到 GPT 账号信息。":null;
            Label("GptMenuStatus").Text=status;
            Show("GptMenuStatus",!String.IsNullOrWhiteSpace(status));
            Show("GptMenuRetry",!busy && !gpt.Loaded);
            string login=gpt.LoggingIn?"取消登录":"登录 GPT 账号";
            Label("GptMenuLoginText").Text=login;
            AutomationProperties.SetName(Btn("GptMenuLogin"),login);
            Show("GptMenuLogin",gpt.LoggingIn || !signedIn && !gpt.Busy);
            Show("GptMenuUsage",signedIn && !user.ApiKey);
            Show("GptMenuResets",signedIn && user.ChatGpt);
            Show("GptMenuLogoutRule",signedIn);
            Show("GptMenuLogout",signedIn);
            Btn("GptMenuLogout").IsEnabled=!busy;
            var balance=gpt.Available;
            Label("GptMenuBalance").Text=balance.HasValue?"可用 "+balance.Value+" 张":"暂无数据";
            AutomationProperties.SetName(Btn("GptMenuResets"),"重置卡 · "+Label("GptMenuBalance").Text);
            UpdateGptMenuLimits(user);
        }
        void UpdateGptMenuLimits(GptIdentity user)
        {
            var list=UI<StackPanel>("GptMenuLimits");
            list.Children.Clear();
            if(user==null){AutomationProperties.SetHelpText(Btn("GptMenuQuota"),"");return;}
            var summary=new List<string>();
            if(user.ChatGpt)foreach(var limit in gpt.Limits??new GptLimit[0])
            {
                if(limit==null)continue;
                int remaining=Math.Min(100,Math.Max(0,limit.Remaining));
                string text="剩余 "+remaining+"%";
                summary.Add(limit.Label+" "+text+" "+limit.ResetText);
                var row=new StackPanel{Margin=new Thickness(0,list.Children.Count==0?0:11,0,0)};
                var title=new DockPanel{MinHeight=20};
                var arrow=new Path{Style=(Style)Root.FindResource("DropArrow"),RenderTransform=null,Fill=Ink("#64686E"),Margin=new Thickness(6,0,0,0)};
                DockPanel.SetDock(arrow,Dock.Right);title.Children.Add(arrow);
                var value=new TextBlock{Text=text,FontSize=12,VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(value,Dock.Right);title.Children.Add(value);
                title.Children.Add(new TextBlock{Text=limit.Label,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
                row.Children.Add(title);
                var meter=GptAccountPage.Meter(remaining);
                meter.Margin=new Thickness(0,7,0,0);
                row.Children.Add(meter);
                if(!String.IsNullOrWhiteSpace(limit.ResetText))
                    row.Children.Add(new TextBlock{Text=limit.ResetText,FontSize=11.5,Foreground=Ink("#666D75"),MinHeight=18,Margin=new Thickness(0,4,0,0)});
                list.Children.Add(row);
            }
            if(list.Children.Count==0)
            {
                string empty=gpt.Busy?"正在读取套餐限额…":user.ChatGpt?"暂无限额数据":"此账号不提供套餐限额";
                list.Children.Add(new TextBlock{Text=empty,Foreground=Ink("#676D74")});
                summary.Add(empty);
            }
            AutomationProperties.SetHelpText(Btn("GptMenuQuota"),String.Join("，",summary));
        }
    }
}
