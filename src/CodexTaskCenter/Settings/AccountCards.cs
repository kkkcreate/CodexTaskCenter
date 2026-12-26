using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        LoginProfile editingAccount;
        readonly Dictionary<string,TextBlock> accountTitles=new Dictionary<string,TextBlock>();
        LoginProfile ProfileFor(string scope)
        {
            var saved=prefs.Accounts.FirstOrDefault(x=>x.Identity==scope);
            if(saved!=null)return saved;
            Session session;
            if(scope==null || !sessions.TryGetValue(scope,out session))return null;
            return new LoginProfile{Site=session.Client.Url,User=session.Client.User};
        }
        LoginProfile DefaultProfile()
        {
            return ProfileFor(client==null?prefs.Identity:client.Scope)??prefs.Accounts.FirstOrDefault()??ProfileFor(sessions.Keys.FirstOrDefault());
        }
        void FillAccounts(LoginProfile target)
        {
            var profile=target==null?null:ProfileFor(target.Identity);
            if(profile==null && target==prefs)profile=DefaultProfile();
            editingAccount=profile;
            FillForm(profile);
            if(!settings)return;
            // 每次只挂载一份编辑器，避免折叠的账号加载密码或请求项目列表。
            var form=UI<StackPanel>("AccountForm");
            var rows=UI<StackPanel>("AccountRows");
            ((StackPanel)form.Parent).Children.Remove(form);
            rows.Children.Clear();accountTitles.Clear();
            form.Visibility=Visibility.Visible;
            if(profile==null)AddAccountRow(rows,null,form);
            foreach(var scope in prefs.Accounts.Select(p=>p.Identity).Concat(sessions.Keys).Distinct())
                AddAccountRow(rows,ProfileFor(scope),form);
            Show("AddProfile",profile!=null);
            OpenPresets(profile==null?null:profile.Identity);
            LoadJenkins(profile==null?null:profile.Identity);
        }
        void AddAccountRow(StackPanel rows,LoginProfile profile,StackPanel form)
        {
            string key=profile==null?null:profile.Identity;
            bool expanded=editingAccount==null?profile==null:editingAccount.Identity==key;
            bool online=key!=null && sessions.ContainsKey(key);
            string title=profile==null?"新账号":String.IsNullOrWhiteSpace(profile.Alias)?profile.User:profile.Alias;
            var line=new DockPanel{Margin=new Thickness(0,3,0,3),Background=Brushes.Transparent};
            var header=new DockPanel();
            var arrow=new System.Windows.Shapes.Path{Style=(Style)Root.FindResource("DropArrow"),Margin=new Thickness(0,0,8,0),
                RenderTransform=new RotateTransform(expanded?90:0)};
            header.Children.Add(arrow);
            if(profile!=null)
            {
                var status=new TextBlock{Text=client!=null && client.Scope==key?"当前账号":online?"已连接":"未连接",
                    FontSize=12,VerticalAlignment=VerticalAlignment.Center,Foreground=Ink(online?"#087863":"#60748B"),Margin=new Thickness(8,0,0,0)};
                DockPanel.SetDock(status,Dock.Right);header.Children.Add(status);
            }
            var captions=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var caption=new TextBlock{Text=title,FontWeight=FontWeights.SemiBold,Foreground=Ink("#18344F"),TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap};
            captions.Children.Add(caption);
            if(profile!=null)
            {
                accountTitles[key]=caption;
                captions.Children.Add(new TextBlock{Text=profile.User+"  ·  "+profile.Site,FontSize=12,Foreground=Ink("#566D85"),
                    Margin=new Thickness(0,2,0,0),TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap});
            }
            header.Children.Add(captions);
            var toggle=new Button{Tag=key,Content=header,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Background=Ink(expanded?"#ECF4FE":"#F5F7FA"),Padding=new Thickness(10,8,12,8),Margin=new Thickness(0),MinHeight=40};
            AutomationProperties.SetName(toggle,title+" 的 Jira 设置");
            toggle.Click+=(s,e)=>{
                if(!expanded){FillAccounts(profile);return;}
                bool open=form.Visibility!=Visibility.Visible;
                form.Visibility=open?Visibility.Visible:Visibility.Collapsed;
                arrow.RenderTransform=new RotateTransform(open?90:0);
                toggle.Background=Ink(open?"#ECF4FE":"#F5F7FA");
                AutomationProperties.SetItemStatus(toggle,open?"已展开":"已折叠");
            };
            AutomationProperties.SetItemStatus(toggle,expanded?"已展开":"已折叠");
            if(profile!=null || DefaultProfile()!=null)
            {
                var remove=profile==null?new Button{Content="取消",Foreground=Ink("#52647A"),Background=Brushes.Transparent,
                    Padding=new Thickness(9,6,9,6),Margin=new Thickness(5,0,0,0),VerticalAlignment=VerticalAlignment.Center}:
                    RowAction("删除账号",()=>DeleteAccount(profile),hover:line);
                AutomationProperties.SetName(remove,profile==null?"取消添加账号":"删除账号 "+title);
                if(profile==null)remove.Click+=(s,e)=>FillAccounts(DefaultProfile());
                DockPanel.SetDock(remove,Dock.Right);line.Children.Add(remove);
            }
            line.Children.Add(toggle);
            rows.Children.Add(line);
            if(expanded)rows.Children.Add(form);
        }
        void DeleteAccount(LoginProfile profile)
        {
            if(Busy || closed)return;
            if(!InlinePrompt.Ask("删除此 Jira 账号？",profile+"\n\n将断开此账号，删除本机保存的登录信息、今日推荐来源和项目预设。保留 Jira 服务器数据、计划、对话和工作区。",null,"删除","取消",danger:true))return;
            try
            {
                string scope=profile.Identity;
                prefs.Forget(profile,prefsFile);
                DisconnectAccount(scope);
                if(editingAccount!=null && editingAccount.Identity!=scope)FillAccounts(editingAccount);
                else FillAccounts(DefaultProfile());
                Account();Rebuild();
            }
            catch(Exception ex){Fail(ex);}
        }
        void DisconnectAccount(string scope)
        {
            sessions.Remove(scope);
            if(suggestionSource!=null && suggestionSource.Scope==scope)
            {
                suggestionGeneration++;suggestionSource=null;suggestions=null;suggestionLoading=false;
            }
            if(client==null || client.Scope!=scope)return;
            client=null;Reset();Mount(null);tickets.Clear();details.Clear();favourites.Clear();
            total=offset=0;filter=IssueFilter.Defaults().First();ResetFilters();
            // 清理当前连接后仍留在设置页，不触发其他账号登录。
            Settings(true);
        }
    }
}
