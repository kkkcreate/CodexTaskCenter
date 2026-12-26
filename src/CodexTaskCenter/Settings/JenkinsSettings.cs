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
        Button RowAction(string name,Action run,bool active=false,FrameworkElement hover=null)
        {
            bool remove=name.StartsWith("删除") || name.StartsWith("解除");
            string path=remove?"M2 4 H14 M6 4 V2 H10 V4 M4 4 L5 14 H11 L12 4 M7 7 V11 M9 7 V11":
                name.StartsWith("编辑")?"M2 14 L3 10.5 11.5 2 Q12.2 1.3 13 2 L14 3 Q14.7 3.8 14 4.5 L5.5 13 Z M10 3.5 L12.5 6":
                "M8 1.3 L10 5.5 14.6 6.1 11.3 9.3 12.1 14 8 11.8 3.9 14 4.7 9.3 1.4 6.1 6 5.5 Z";
            var color=Ink(active?"#CF8B13":remove?"#BA4B4B":"#506986");
            var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse(path),Stroke=color,StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Width=16,Height=16,Fill=active?color:null};
            var button=new Button{Content=icon,ToolTip=name,Width=28,Height=28,Padding=new Thickness(0),Margin=new Thickness(1,0,1,0),
                Background=Brushes.Transparent,VerticalAlignment=VerticalAlignment.Center};
            System.Windows.Automation.AutomationProperties.SetName(button,name);
            if(remove && hover!=null)
            {
                Action paint=()=>{
                    bool show=hover.IsMouseOver || hover.IsKeyboardFocusWithin;
                    button.Opacity=show?1:0;button.IsHitTestVisible=show;
                };
                hover.MouseEnter+=(s,e)=>paint();hover.MouseLeave+=(s,e)=>paint();
                hover.IsKeyboardFocusWithinChanged+=(s,e)=>paint();paint();
            }
            button.Click+=(s,e)=>{try{run();}catch(Exception ex){Fail(ex);}};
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
                bool primary=cfg.DefaultId==server.Id;
                var serverRow=ConfigDialog.Row(title,right);
                serverRow.Background=Brushes.Transparent;
                right.Children.Add(RowAction("编辑服务器",()=>EditServer(server)));
                right.Children.Add(RowAction("删除服务器",()=>ChangeServer(scope,server,true),hover:serverRow));
                right.Children.Add(RowAction(primary?"默认服务器":"设为默认",()=>{if(!primary)ChangeServer(scope,server,false);},primary));
                list.Children.Add(new Border{BorderBrush=Ink("#DFE8F2"),BorderThickness=new Thickness(1),Padding=new Thickness(11,8,5,8),CornerRadius=new CornerRadius(7),Margin=new Thickness(0,0,0,4),Child=serverRow});
            }
            if(cfg.Jobs.Count>0)rows.Children.Add(JobRow("Jira 项目","构建服务器","Jenkins 任务",null));
            foreach(var pair in cfg.Jobs.OrderBy(p=>p.Key))
            {
                string code=pair.Key;
                var server=cfg.Servers.First(x=>x.Id==pair.Value.Server);
                var actions=new StackPanel{Orientation=Orientation.Horizontal};
                var row=JobRow(code,server.Alias,(String.IsNullOrEmpty(pair.Value.View)?"":pair.Value.View+"  /  ")+pair.Value.Job,actions);
                actions.Children.Add(RowAction("编辑绑定",()=>EditBinding(code)));
                actions.Children.Add(RowAction("解除绑定",()=>{
                    if(!Ask("解除 "+code+" 的构建任务绑定？Jenkins 上的任务将保留。","解除绑定"))return;
                    var next=JenkinsFor(scope).Copy();next.Jobs.Remove(code);SaveJenkins(scope,next);
                },hover:row));
                rows.Children.Add(row);
            }
        }
        Grid JobRow(string code,string server,string job,FrameworkElement button)
        {
            var row=new Grid{Background=button==null?Ink("#F3F6FA"):Brushes.White,MinHeight=button==null?33:40};
            foreach(double ratio in new[]{1.15,1.3,2.45})row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(ratio,GridUnitType.Star)});
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(68)});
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
            var password=new PasswordBox{MaxLength=512};
            var field=new Grid();
            field.Children.Add(password);
            dlg.Fields.Children.Add(field);
            dlg.Fields.Children.Add(ConfigDialog.Caption("凭据加密保存在本机。会话过期时自动重新连接，无需重复登录。"));
            JenkinsServer tested=null;
            Func<bool> reusable=()=>old!=null && user.Text.Trim()==old.User && site.Text.Trim().TrimEnd('/')==old.Site && (method.SelectedIndex==1)==old.Token && !String.IsNullOrEmpty(old.Secret);
            PasswordEye(field,password,()=>reusable()?old.Password():"",null);
            Action hint=()=>caption.Text=(method.SelectedIndex==1?"API 令牌":"密码")+(reusable()?"（留空保留现有凭据）":"");
            hint();site.TextChanged+=(s,e)=>{tested=null;password.Clear();hint();};method.SelectionChanged+=(s,e)=>{tested=null;password.Clear();hint();};
            user.TextChanged+=(s,e)=>{tested=null;hint();};password.PasswordChanged+=(s,e)=>tested=null;
            var primary=new CheckBox{Content="设为此 Jira 账号的默认服务器",Margin=new Thickness(0,14,0,0),IsChecked=cfg.Servers.Count==0 || old!=null && old.Id==cfg.DefaultId};
            primary.IsEnabled=primary.IsChecked!=true;
            dlg.Fields.Children.Add(primary);
            Func<JenkinsServer> read=()=>{
                var value=new JenkinsServer{Alias=name.Text.Trim(),Site=JenkinsClient.Normalize(site.Text),User=user.Text.Trim(),Token=method.SelectedIndex==1,Id=old==null?Guid.NewGuid().ToString("N"):old.Id};
                if(value.Alias=="" || value.User=="" || value.User.Contains(":"))throw new IOException("请填写名称和有效的用户名。");
                if(tested!=null){tested.Alias=value.Alias;return tested;}
                if(reusable() && password.Password=="")value.Secret=old.Secret;
                else value.Remember(password.Password);
                if(String.IsNullOrEmpty(value.Secret))throw new IOException("请填写密码或 API 令牌。");
                return value;
            };
            var test=new Button{Content="测试连接"};
            dlg.Extras.Children.Add(test);
            test.Click+=async(s,e)=>{
                try{
                    var candidate=read();
                    var api=new JenkinsClient(candidate);
                    dlg.Fields.IsEnabled=test.IsEnabled=dlg.Submit.IsEnabled=false;
                    dlg.Status("正在读取首页视图…",false);
                    var views=await Task.Run(()=>api.Views());
                    tested=candidate;
                    dlg.Status("连接成功，可读取 "+views.Count+" 个首页视图。",false);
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
                SaveJenkins(scope,next);
                if(old!=null)
                {
                    // 保存新凭据后只恢复原队列的查询，不重新发起构建。
                    foreach(var review in prefs.ThreadReviews.Values.Where(DeployingRecord).ToArray())
                        if(ServerFor(review,review.Deployment.Server,review.Deployment.Site)==value && CurrentReview(review))WatchBuild(review);
                }
                return true;
            };
            dlg.ShowDialog();password.Clear();
        }
        void EditBinding(string existing)
        {
            if(JenkinsFor(jenkinsScope).Servers.Count>0)BindingDialog(existing).ShowDialog();
        }
        ConfigDialog BindingDialog(string existing)
        {
            string scope=jenkinsScope;
            var cfg=JenkinsFor(scope);
            JenkinsBinding before=existing==null?null:cfg.Jobs[existing];
            var dlg=new ConfigDialog(Root,existing==null?"绑定 Jira 项目":"编辑项目绑定","保存绑定");
            var project=dlg.Field("Jira 项目",new ComboBox{IsEditable=true,ItemsSource=projectNames.Keys.OrderBy(k=>k).Select(ProjectLabel).ToList(),IsEnabled=before==null});
            new SearchPicker(project);
            project.Text=existing!=null?ProjectLabel(existing):selected!=null && client!=null && client.Scope==scope && !cfg.Jobs.ContainsKey(selected.Project)?ProjectLabel(selected.Project):"";
            var server=dlg.Field("构建服务器",new ComboBox{ItemsSource=cfg.Servers,SelectedItem=cfg.Servers.FirstOrDefault(x=>x.Id==(before==null?cfg.DefaultId:before.Server))??cfg.Servers.First()});
            var reload=new Button{Content="刷新视图",Foreground=Ink("#0967B9"),Background=Brushes.Transparent,Padding=new Thickness(4)};
            var mode=new Button{Foreground=Ink("#0967B9"),Background=Brushes.Transparent,Padding=new Thickness(4)};
            var caption=ConfigDialog.Caption("Jenkins 首页视图");
            var head=ConfigDialog.Row(caption,reload);
            dlg.Fields.Children.Add(ConfigDialog.Row(head,mode));
            var view=new ComboBox{MinHeight=34,Name="JenkinsView"};
            System.Windows.Automation.AutomationProperties.SetName(view,"Jenkins 首页视图");
            new SearchPicker(view);dlg.Fields.Children.Add(view);
            var jobLabel=ConfigDialog.Caption("构建任务");
            var job=new ComboBox{MinHeight=34,Name="JenkinsJob"};
            System.Windows.Automation.AutomationProperties.SetName(job,"构建任务");
            new SearchPicker(job);dlg.Fields.Children.Add(jobLabel);dlg.Fields.Children.Add(job);
            var manual=new TextBox{MinHeight=34,Text=before==null?"":before.Job};
            System.Windows.Automation.AutomationProperties.SetName(manual,"任务地址或任务路径");
            dlg.Fields.Children.Add(manual);
            int generation=0;
            bool paste=before!=null && String.IsNullOrEmpty(before.View);
            bool restoring=false;
            Action update=()=>{
                mode.Content=paste?"按视图选择":"粘贴任务地址";
                caption.Text=paste?"任务地址或任务路径":"Jenkins 首页视图";
                reload.Visibility=view.Visibility=paste?Visibility.Collapsed:Visibility.Visible;
                manual.Visibility=paste?Visibility.Visible:Visibility.Collapsed;
                job.Visibility=jobLabel.Visibility=!paste && view.SelectedItem!=null?Visibility.Visible:Visibility.Collapsed;
                dlg.Submit.IsEnabled=paste?!String.IsNullOrWhiteSpace(manual.Text):job.SelectedItem!=null;
            };
            Action<string> loadJobs=async keep=>{
                int serial=++generation;
                var pick=(JenkinsServer)server.SelectedItem;
                var selectedView=view.SelectedItem as JenkinsView;
                job.ItemsSource=null;update();
                if(paste || selectedView==null)return;
                try{
                    job.IsEnabled=false;dlg.Status("正在读取视图中的任务…",false);
                    var jobs=await Task.Run(()=>new JenkinsClient(pick).Jobs(selectedView.Name));
                    if(serial!=generation || !dlg.IsVisible)return;
                    job.ItemsSource=jobs;job.IsEnabled=jobs.Count>0;
                    job.SelectedItem=keep??(jobs.Count==1?jobs[0]:null);
                    if(keep!=null && job.SelectedItem==null)dlg.Status("原任务不在此视图中，请重新选择或粘贴任务地址。");
                    else if(jobs.Count==0)dlg.Status("此视图中没有可构建的任务。");
                    else dlg.Status(jobs.Count==1?"已选中此视图中唯一的构建任务。":"当前视图有 "+jobs.Count+" 个可选任务。",false);
                }catch(Exception ex){if(serial==generation)dlg.Status(ex.Message);}
            };
            Action<string,string> refresh=async (name,keep)=>{
                int serial=++generation;
                var pick=(JenkinsServer)server.SelectedItem;
                restoring=true;view.ItemsSource=null;job.ItemsSource=null;restoring=false;update();
                reload.IsEnabled=true;
                if(paste){dlg.Status("",false);return;}
                try{
                    if(pick==null || String.IsNullOrEmpty(pick.Secret))throw new IOException("请在服务器设置填写自己的登录信息。");
                    reload.IsEnabled=false;dlg.Status("正在读取首页视图…",false);
                    var views=await Task.Run(()=>new JenkinsClient(pick).Views());
                    if(serial!=generation || !dlg.IsVisible)return;
                    restoring=true;view.ItemsSource=views;
                    view.SelectedItem=views.FirstOrDefault(x=>x.Name==name);restoring=false;
                    reload.IsEnabled=true;
                    if(view.SelectedItem!=null)loadJobs(keep);
                    else if(name!=null)dlg.Status("未找到原视图，请重新选择或粘贴任务地址。");
                    else if(views.Count==0)dlg.Status("未找到首页视图，可直接粘贴任务地址。");
                    else dlg.Status("请选择 Jenkins 首页上的项目或环境。",false);
                }catch(Exception ex){if(serial==generation)dlg.Status(ex.Message);}
                finally{if(serial==generation)reload.IsEnabled=true;}
            };
            job.SelectionChanged+=(s,e)=>update();manual.TextChanged+=(s,e)=>update();
            view.SelectionChanged+=(s,e)=>{if(!restoring)loadJobs(null);};
            mode.Click+=(s,e)=>{paste=!paste;refresh(null,null);};
            reload.Click+=(s,e)=>refresh(view.SelectedItem==null?null:((JenkinsView)view.SelectedItem).Name,job.SelectedItem as string);
            server.SelectionChanged+=(s,e)=>{manual.Clear();refresh(null,null);};
            update();
            dlg.Loaded+=(s,e)=>refresh(before==null?null:before.View,before==null?null:before.Job);
            dlg.Closed+=(s,e)=>generation++;
            dlg.Apply=()=>{
                string code=project.Text.Trim().Split(' ')[0].ToUpperInvariant();
                if(!JiraClient.ValidKey(code+"-1"))throw new IOException("请选择 Jira 项目或填写项目编号。");
                if(existing==null && cfg.Jobs.ContainsKey(code))throw new IOException("此项目已绑定，请编辑原有绑定。");
                var chosen=(JenkinsServer)server.SelectedItem;
                var next=cfg.Copy();
                next.Jobs[code]=new JenkinsBinding{Server=chosen.Id,View=paste?null:((JenkinsView)view.SelectedItem).Name,
                    Job=JenkinsClient.JobPath(chosen,paste?manual.Text:job.SelectedItem as string),EnvironmentUrl=before==null?null:before.EnvironmentUrl};
                SaveJenkins(scope,next);return true;
            };
            return dlg;
        }
    }
}
