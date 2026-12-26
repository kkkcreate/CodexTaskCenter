using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        string jenkinsScope;
        JenkinsConfig JenkinsFor(string scope)
        {
            JenkinsConfig config;
            return scope!=null && prefs.Jenkins.TryGetValue(scope,out config)?config:new JenkinsConfig();
        }
        void SaveJenkins(string scope,JenkinsConfig next)
        {
            JenkinsConfig old;
            prefs.Jenkins.TryGetValue(scope,out old);
            prefs.Jenkins[scope]=next;
            try{prefs.Save(prefsFile);}
            catch{if(old==null)prefs.Jenkins.Remove(scope);else prefs.Jenkins[scope]=old;throw;}
            if(jenkinsScope==scope)LoadJenkins(scope);
            UpdateActions();
        }
        void SetupJenkins()
        {
            SetupTransfer();
            Btn("JenkinsNew").Click+=(s,e)=>EditServer(null);
            Btn("JenkinsBind").Click+=(s,e)=>EditBinding(null);
            SetupDeployment();
        }
        Button JenkinsAction(string name,Action run)
        {
            var button=new Button{Content=name,Padding=new Thickness(8,6,8,6),Foreground=Ink("#095FAF"),Background=Brushes.Transparent,VerticalAlignment=VerticalAlignment.Center};
            button.Click+=(s,e)=>{try{run();}catch(Exception ex){Fail(ex);}};
            return button;
        }
        static Button Options(params Tuple<string,Action>[] entries)
        {
            var button=new Button{Content="···",FontWeight=FontWeights.Bold,Background=Brushes.Transparent,Padding=new Thickness(8,5,8,5),VerticalAlignment=VerticalAlignment.Center};
            var menu=new ContextMenu{PlacementTarget=button,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            foreach(var item in entries)
            {
                var command=new MenuItem{Header=item.Item1};
                command.Click+=(s,e)=>item.Item2();
                menu.Items.Add(command);
            }
            button.Click+=(s,e)=>menu.IsOpen=true;
            return button;
        }
        void LoadJenkins(string scope)
        {
            jenkinsScope=scope;
            Show("JenkinsSettings",scope!=null);
            Btn("ExportSettings").IsEnabled=Btn("ShareSettings").IsEnabled=scope!=null;
            var list=UI<StackPanel>("JenkinsList");var rows=UI<StackPanel>("JenkinsMappings");
            list.Children.Clear();rows.Children.Clear();
            if(scope==null)return;
            var cfg=JenkinsFor(scope);
            Btn("JenkinsBind").IsEnabled=cfg.Servers.Count>0;
            Label("JenkinsMapTitle").Text="项目绑定   "+cfg.Jobs.Count;
            if(cfg.Servers.Count==0)list.Children.Add(ConfigDialog.Caption("添加一次服务器，即可为多个项目选择不同的构建任务。"));
            foreach(var server in cfg.Servers)
            {
                var title=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                var line=new WrapPanel();
                line.Children.Add(new TextBlock{Text=server.Alias,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
                if(cfg.DefaultId==server.Id)line.Children.Add(new Border{Background=Ink("#E7F1FF"),CornerRadius=new CornerRadius(4),Margin=new Thickness(9,0,0,0),Padding=new Thickness(6,2,6,2),Child=new TextBlock{Text="默认",FontSize=11,Foreground=Ink("#095BAB")}});
                if(String.IsNullOrEmpty(server.Secret))line.Children.Add(new TextBlock{Text="   待填写凭据",FontSize=12,Foreground=Ink("#A25715")});
                title.Children.Add(line);
                title.Children.Add(new TextBlock{Text=server.Site,Foreground=Ink("#546B87"),FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis});
                var right=new StackPanel{Orientation=Orientation.Horizontal};
                int count=cfg.Jobs.Values.Count(v=>v.Server==server.Id);
                right.Children.Add(new TextBlock{Text=count+" 个项目",VerticalAlignment=VerticalAlignment.Center,Foreground=Ink("#546B87"),FontSize=12});
                right.Children.Add(JenkinsAction("编辑",()=>EditServer(server)));
                right.Children.Add(Options(
                    Tuple.Create("设为默认",(Action)(()=>ChangeServer(scope,server,false))),
                    Tuple.Create("删除服务器",(Action)(()=>ChangeServer(scope,server,true)))));
                list.Children.Add(new Border{BorderBrush=Ink("#DFE8F2"),BorderThickness=new Thickness(1),Padding=new Thickness(11,8,5,8),CornerRadius=new CornerRadius(7),Margin=new Thickness(0,0,0,4),Child=ConfigDialog.Row(title,right)});
            }
            if(cfg.Jobs.Count>0)rows.Children.Add(JobRow("Jira 项目","构建服务器","Jenkins 任务",null));
            foreach(var pair in cfg.Jobs.OrderBy(p=>p.Key))
            {
                string code=pair.Key;
                var server=cfg.Servers.First(x=>x.Id==pair.Value.Server);
                var actions=Options(Tuple.Create("编辑绑定",(Action)(()=>EditBinding(code))),
                    Tuple.Create("解除绑定",(Action)(()=>{
                        try{
                            if(!Ask("解除 "+code+" 的构建任务绑定？Jenkins 上的任务将保留。","解除绑定"))return;
                            var next=JenkinsFor(scope).Copy();next.Jobs.Remove(code);SaveJenkins(scope,next);
                        }catch(Exception ex){Fail(ex);}
                    })));
                rows.Children.Add(JobRow(code,server.Alias,pair.Value.Job,actions));
            }
        }
        Grid JobRow(string code,string server,string job,Button button)
        {
            var row=new Grid{Background=button==null?Ink("#F3F6FA"):Brushes.White,MinHeight=button==null?33:40};
            foreach(double ratio in new[]{1.15,1.3,2.45})row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(ratio,GridUnitType.Star)});
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(41)});
            int i=0;
            foreach(string value in new[]{code,server,job})
            {
                var text=new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(7,5,4,5),VerticalAlignment=VerticalAlignment.Center,
                    Foreground=Ink(button==null?"#536984":"#243D57"),FontSize=button==null?12:13,FontWeight=button!=null && i==0?FontWeights.SemiBold:FontWeights.Normal};
                Grid.SetColumn(text,i++);row.Children.Add(text);
            }
            if(button!=null){Grid.SetColumn(button,3);row.Children.Add(button);}
            return row;
        }
        bool MonitoringServer(string scope,string id)
        {
            return prefs.ThreadReviews.Values.Any(r=>r!=null && r.Issue!=null && r.Issue.StartsWith(scope+"|",StringComparison.Ordinal) &&
                (starting.Contains(r) || r.Deployment!=null && r.Deployment.Server==id && r.Deployment.Pending));
        }
        void ChangeServer(string scope,JenkinsServer server,bool delete)
        {
            try{
                var next=JenkinsFor(scope).Copy();
                if(delete)
                {
                    if(next.Jobs.Values.Any(v=>v.Server==server.Id))throw new IOException("请先修改或解除关联的项目绑定。");
                    if(MonitoringServer(scope,server.Id))throw new IOException("还有构建未结束，请稍后操作。");
                    if(!Ask("删除 "+server.Alias+" 和本机保存的凭据？","删除服务器"))return;
                    next.Servers.Remove(server);
                    if(next.DefaultId==server.Id)next.DefaultId=next.Servers.Select(x=>x.Id).FirstOrDefault();
                }
                else next.DefaultId=server.Id;
                SaveJenkins(scope,next);
            }catch(Exception ex){Fail(ex);}
        }
        void EditServer(JenkinsServer old)
        {
            string scope=jenkinsScope;
            if(scope==null)return;
            var cfg=JenkinsFor(scope);
            var dlg=new ConfigDialog(Root,old==null?"新增构建服务器":"编辑构建服务器","保存");
            var name=dlg.Field("服务器名称",new TextBox{Text=old==null?"":old.Alias,MaxLength=60});
            var site=dlg.Field("Jenkins 地址",new TextBox{Text=old==null?"":old.Site,MaxLength=600});
            var warning=ConfigDialog.Caption("HTTP 会明文传输登录信息，建议使用 HTTPS。");
            warning.Foreground=Ink("#9D5C12");dlg.Fields.Children.Add(warning);
            Action warn=()=>warning.Visibility=site.Text.Trim().StartsWith("http://",StringComparison.OrdinalIgnoreCase)?Visibility.Visible:Visibility.Collapsed;
            site.TextChanged+=(s,e)=>warn();warn();
            var method=dlg.Field("登录方式",new ComboBox{ItemsSource=new[]{"账号密码","API 令牌"},SelectedIndex=old!=null && old.Token?1:0});
            var user=dlg.Field("用户名",new TextBox{Text=old==null?"":old.User,MaxLength=128});
            var caption=ConfigDialog.Caption("");
            dlg.Fields.Children.Add(caption);
            var password=new PasswordBox{MaxLength=512,MinHeight=33,Padding=new Thickness(8,6,8,6)};
            dlg.Fields.Children.Add(password);
            Func<bool> reusable=()=>old!=null && user.Text.Trim()==old.User && site.Text.Trim()==old.Site && (method.SelectedIndex==1)==old.Token && !String.IsNullOrEmpty(old.Secret);
            Action hint=()=>caption.Text=(method.SelectedIndex==1?"API 令牌":"密码")+(reusable()?"（留空保留现有凭据）":"");
            hint();site.TextChanged+=(s,e)=>{password.Clear();hint();};method.SelectionChanged+=(s,e)=>{password.Clear();hint();};user.TextChanged+=(s,e)=>hint();
            var primary=new CheckBox{Content="设为此 Jira 账号的默认服务器",Margin=new Thickness(0,14,0,0),IsChecked=cfg.Servers.Count==0 || old!=null && old.Id==cfg.DefaultId};
            primary.IsEnabled=primary.IsChecked!=true;
            dlg.Fields.Children.Add(primary);
            Func<JenkinsServer> read=()=>{
                var value=new JenkinsServer{Alias=name.Text.Trim(),Site=JenkinsClient.Normalize(site.Text),User=user.Text.Trim(),Token=method.SelectedIndex==1,Id=old==null?Guid.NewGuid().ToString("N"):old.Id};
                if(value.Alias=="" || value.User=="" || value.User.Contains(":"))throw new IOException("请填写名称和有效的用户名。");
                if(reusable() && password.Password=="")value.Secret=old.Secret;
                else value.Remember(password.Password);
                if(String.IsNullOrEmpty(value.Secret))throw new IOException("请填写密码或 API 令牌。");
                return value;
            };
            var test=new Button{Content="测试连接"};
            dlg.Extras.Children.Add(test);
            test.Click+=async(s,e)=>{
                try{
                    var api=new JenkinsClient(read());
                    dlg.Fields.IsEnabled=test.IsEnabled=dlg.Submit.IsEnabled=false;
                    dlg.Status("正在读取构建任务…",false);
                    var jobs=await Task.Run(()=>api.Jobs());
                    dlg.Status("连接成功，可读取 "+jobs.Count+" 个构建任务。",false);
                }catch(Exception ex){dlg.Status(ex.Message);}
                finally{dlg.Fields.IsEnabled=test.IsEnabled=dlg.Submit.IsEnabled=true;}
            };
            dlg.Apply=()=>{
                var value=read();var next=cfg.Copy();
                if(next.Servers.Any(x=>x!=old && (x.Site==value.Site || x.Alias==value.Alias)))throw new IOException("名称或地址已存在，请编辑已有服务器。");
                if(old!=null && old.Site!=value.Site && (MonitoringServer(scope,old.Id) || cfg.Jobs.Values.Any(j=>j.Server==old.Id)))
                    throw new IOException("此服务器已有项目绑定或构建。请新增服务器并调整绑定。");
                if(old==null)next.Servers.Add(value);else next.Servers[next.Servers.IndexOf(old)]=value;
                if(primary.IsChecked==true)next.DefaultId=value.Id;
                SaveJenkins(scope,next);return true;
            };
            dlg.ShowDialog();password.Clear();
        }
        void EditBinding(string existing)
        {
            string scope=jenkinsScope;
            var cfg=JenkinsFor(scope);
            if(cfg.Servers.Count==0)return;
            JenkinsBinding before=existing==null?null:cfg.Jobs[existing];
            var dlg=new ConfigDialog(Root,existing==null?"绑定 Jira 项目":"编辑项目绑定","保存绑定");
            var project=dlg.Field("Jira 项目",new ComboBox{IsEditable=true,ItemsSource=projectNames.Keys.OrderBy(k=>k).Select(ProjectLabel).ToList(),IsEnabled=before==null});
            new SearchPicker(project);
            project.Text=existing!=null?ProjectLabel(existing):selected!=null && client!=null && client.Scope==scope && !cfg.Jobs.ContainsKey(selected.Project)?ProjectLabel(selected.Project):"";
            var server=dlg.Field("构建服务器",new ComboBox{ItemsSource=cfg.Servers,SelectedItem=cfg.Servers.FirstOrDefault(x=>x.Id==(before==null?cfg.DefaultId:before.Server))??cfg.Servers.First()});
            var reload=new Button{Content="刷新任务",Foreground=Ink("#0967B9"),Background=Brushes.Transparent,Padding=new Thickness(4)};
            dlg.Fields.Children.Add(ConfigDialog.Row(ConfigDialog.Caption("Jenkins 任务，可搜索或粘贴任务地址"),reload));
            var job=new ComboBox{IsEditable=true,MinHeight=34,Text=before==null?"":before.Job};
            new SearchPicker(job);dlg.Fields.Children.Add(job);
            dlg.Fields.Children.Add(ConfigDialog.Caption("开发环境地址（选填）"));
            var address=new TextBox{Text=before==null?"":before.EnvironmentUrl,MinHeight=34};
            var open=new Button{Content="打开 ↗"};dlg.Fields.Children.Add(ConfigDialog.Row(address,open));
            open.Click+=(s,e)=>{try{OpenHttp(address.Text);}catch(Exception ex){dlg.Status(ex.Message);}};
            int generation=0;
            Action refresh=async()=>{
                var pick=(JenkinsServer)server.SelectedItem;
                int serial=++generation;
                try{
                    if(pick==null || String.IsNullOrEmpty(pick.Secret))throw new IOException("请在服务器设置填写自己的登录信息。");
                    reload.IsEnabled=false;dlg.Status("正在获取任务…",false);
                    var jobs=await Task.Run(()=>new JenkinsClient(pick).Jobs());
                    if(serial!=generation || !dlg.IsVisible)return;
                    string keep=job.Text;job.ItemsSource=jobs;job.Text=keep;
                    dlg.Status("可选择 "+jobs.Count+" 个任务。",false);
                }catch(Exception ex){if(serial==generation)dlg.Status(ex.Message);}
                finally{if(serial==generation)reload.IsEnabled=true;}
            };
            reload.Click+=(s,e)=>refresh();
            server.SelectionChanged+=(s,e)=>{job.ItemsSource=null;job.Text="";refresh();};
            dlg.Loaded+=(s,e)=>refresh();
            dlg.Apply=()=>{
                string code=project.Text.Trim().Split(' ')[0].ToUpperInvariant();
                if(!JiraClient.ValidKey(code+"-1"))throw new IOException("请选择 Jira 项目或填写项目编号。");
                if(existing==null && cfg.Jobs.ContainsKey(code))throw new IOException("此项目已绑定，请编辑原有绑定。");
                var chosen=(JenkinsServer)server.SelectedItem;
                var next=cfg.Copy();
                next.Jobs[code]=new JenkinsBinding{Server=chosen.Id,Job=JenkinsClient.JobPath(chosen,job.Text),EnvironmentUrl=JenkinsBinding.Address(address.Text)};
                SaveJenkins(scope,next);return true;
            };
            dlg.ShowDialog();
        }
    }
}
