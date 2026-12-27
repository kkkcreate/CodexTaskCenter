using System;
using System.IO;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        const string SettingsFilter="任务中心配置 (*.ctconfig)|*.ctconfig";
        void SetupTransfer()
        {
            Btn("ImportSettings").Click+=(s,e)=>{
                var picker=new OpenFileDialog{Filter=SettingsFilter};
                if(picker.ShowDialog()==true)ImportSettings(picker.FileName);
            };
            Btn("ExportSettings").Click+=(s,e)=>ExportSettings(false);
            Btn("ShareSettings").Click+=(s,e)=>ExportSettings(true);
        }
        readonly WindowsShare sharing=new WindowsShare();
        async void ExportSettings(bool share)
        {
            var profile=editingAccount;
            if(profile==null)return;
            try
            {
                var cfg=JenkinsFor(profile.Identity);
                string shareFile=null;
                var dlg=new ConfigDialog(Root,share?"微信分享配置":"导出配置",share?"分享":"导出");
                if(share)dlg.Fields.Children.Add(ConfigDialog.Caption("在系统分享面板中选择微信，再选择联系人。"));
                var jira=new CheckBox{Content="Jira 项目编号、基准分支与开发环境地址",IsChecked=true,Margin=new Thickness(0,10,0,0)};
                var jenkins=new CheckBox{Content="Jenkins 服务器与构建任务",IsChecked=cfg.Servers.Count>0,IsEnabled=cfg.Servers.Count>0,Margin=new Thickness(0,10,0,0)};
                var cmds=new CheckBox{Content="附带常用开发脚本命令（仅限下方预览中的命令）",Margin=new Thickness(0,10,0,0)};
                var preview=new TextBox{IsReadOnly=true,MaxHeight=232,MinHeight=80,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
                var note=ConfigDialog.Caption("不包含登录账号、密码、令牌、个人筛选器、提示词和本地路径。环境地址省略查询参数与片段。请核对以下内容，仅发给可信同事。");
                dlg.Fields.Children.Add(jira);dlg.Fields.Children.Add(jenkins);dlg.Fields.Children.Add(cmds);dlg.Fields.Children.Add(note);dlg.Fields.Children.Add(preview);
                SharedConfig data=null;
                Action update=()=>{
                    cmds.IsEnabled=jira.IsChecked==true;
                    dlg.Submit.IsEnabled=cmds.IsEnabled || jenkins.IsChecked==true;
                    try{
                        data=SharedConfig.Create(profile,prefs.Presets,cfg,jira.IsChecked==true,jenkins.IsChecked==true,cmds.IsChecked==true);
                        preview.Text=Describe(data);
                    }catch(Exception ex){dlg.Submit.IsEnabled=false;preview.Text=ex.Message;}
                };
                foreach(var item in new[]{jira,jenkins,cmds})item.Click+=(s,e)=>update();
                update();
                dlg.Apply=()=>{
                    string path;
                    if(share)
                    {
                        var folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"TaskCenterShare",Guid.NewGuid().ToString("N")));
                        path=Path.Combine(folder.FullName,"任务中心配置.ctconfig");
                    }
                    else
                    {
                        var save=new SaveFileDialog{Filter=SettingsFilter,DefaultExt=".ctconfig",FileName="任务中心配置.ctconfig"};
                        if(save.ShowDialog(dlg)!=true)return false;
                        path=save.FileName;
                    }
                    File.WriteAllText(path,data.Encode(),new UTF8Encoding(false));
                    if(share)shareFile=path;
                    return true;
                };
                if(dlg.ShowDialog()!=true)return;
                if(!share){ReportResult("已导出配置文件");return;}
                try{await sharing.Show(Window.GetWindow(Root),shareFile);}
                catch(Exception ex)
                {
                    Clipboard.SetFileDropList(new StringCollection{shareFile});
                    ReportError("分享面板打开失败，已复制配置文件，可在微信中粘贴",ex);
                }
            }catch(Exception ex){Fail(ex);}
        }
        static string Describe(SharedConfig data)
        {
            var text=new StringBuilder(data.Name+"  ·  "+data.JiraSite+"\n");
            foreach(var p in data.Projects)text.AppendLine(p.Key+"   "+p.Branch+"   "+p.Command+"   "+p.EnvironmentUrl);
            foreach(var s in data.Servers)text.AppendLine(s.Name+(s.Preferred?"（默认）":"")+"   "+s.Address);
            foreach(var b in data.Bindings)text.AppendLine(b.Key+" → "+data.Servers[b.Index].Name+" / "+b.Job+"   "+b.EnvironmentUrl);
            return text.ToString().Trim();
        }
        internal void ImportSettings(string path)
        {
            if(closed)return;
            try
            {
                if(!ConfigFile.Accepts(path))throw new IOException("请打开本地 .ctconfig 配置文件。");
                string content;
                using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(f.Length>SharedConfig.Limit)throw new IOException("配置文件过大。");
                    using(var reader=new StreamReader(f,new UTF8Encoding(false,true)))content=reader.ReadToEnd();
                }
                var data=SharedConfig.Decode(content);
                var dlg=new ConfigDialog(Root,"导入任务中心配置","确认导入",555);
                dlg.Fields.Children.Add(ConfigDialog.Caption("请核对服务器地址和任务。相同站点沿用本机凭据，重复项目保留本机设置。导入不会登录、执行命令或触发构建。"));
                dlg.Fields.Children.Add(new TextBox{IsReadOnly=true,Text=Describe(data),MaxHeight=185,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
                var users=prefs.Accounts.Where(p=>p.Site.TrimEnd('/')==data.JiraSite).Select(p=>p.User).ToList();
                var login=dlg.Field("我的 Jira 用户名",new ComboBox{IsEditable=true,ItemsSource=users,Text=users.Count==1?users[0]:""});
                var paths=new Dictionary<string,ComboBox>();
                if(data.Projects.Count>0)dlg.Fields.Children.Add(ConfigDialog.Caption("选择本机项目目录，留空跳过对应的项目预设。构建绑定仍会导入。"));
                var choices=repo.Items.Cast<Project>().Select(p=>p.Path).Distinct().ToList();
                foreach(var p in data.Projects)
                {
                    var box=new ComboBox{IsEditable=false,MinHeight=32,ItemsSource=choices.ToList()};
                    var pick=new Button{Content="选择目录…"};
                    pick.Click+=(s,e)=>{
                        using(var folder=new System.Windows.Forms.FolderBrowserDialog())
                        {
                            if(folder.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
                            if(!choices.Contains(folder.SelectedPath))choices.Add(folder.SelectedPath);
                            foreach(var item in paths.Values){var kept=item.SelectedItem;item.ItemsSource=choices.ToList();item.SelectedItem=kept;}
                            box.SelectedItem=folder.SelectedPath;
                        }
                    };
                    paths.Add(p.Key,box);
                    dlg.Field(p.Key,ConfigDialog.Row(box,pick));
                }
                int skipped=0;
                LoginProfile target=null;
                dlg.Apply=()=>{
                    string name=login.Text.Trim();
                    if(name.Length==0 || name.Contains("|") || name.Any(Char.IsControl))throw new IOException("请填写自己的 Jira 用户名。");
                    target=ProfileFor(LoginProfile.Key(data.JiraSite,name))??new LoginProfile{Site=data.JiraSite,User=name,Alias=data.Name};
                    skipped=data.Merge(prefs,target,paths.ToDictionary(p=>p.Key,p=>p.Value.SelectedItem as string),prefsFile);
                    return true;
                };
                if(dlg.ShowDialog()!=true)return;
                Settings(true);FillAccounts(target);
                if(data.Servers.Count>0)SelectSettingsPage("JenkinsSettings");
                else if(data.Projects.Count>0)SelectSettingsPage("PresetBox");
                ReportResult("导入完成"+(skipped==0?"":"，跳过 "+skipped+" 项重复或未选择目录的配置")+"。请为新站点填写自己的登录信息。");
            }catch(Exception ex){ReportError("导入配置失败",ex);}
        }
    }
}
