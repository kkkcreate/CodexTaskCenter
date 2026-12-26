using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Forms=System.Windows.Forms;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        readonly Dictionary<string,string> projectNames=new Dictionary<string,string>();
        int formVersion;
        string presetScope;
        string ProjectLabel(string code)
        {
            string name;
            return projectNames.TryGetValue(code,out name) && !String.IsNullOrWhiteSpace(name) && name!=code?code+"   "+name:code;
        }
        ProjectPreset Rule(string code)
        {
            return client==null?null:prefs.Presets.FirstOrDefault(p=>p.Scope==client.Scope && p.Code==code);
        }
        readonly HashSet<ComboBox> remoteChoices=new HashSet<ComboBox>();
        readonly Dictionary<ComboBox,string[]> allRefs=new Dictionary<ComboBox,string[]>();
        void BranchList(ComboBox picker,string[] source=null)
        {
            if(source!=null)allRefs[picker]=source;
            if(!allRefs.TryGetValue(picker,out source))return;
            var prior=picker.Text;
            picker.Items.Clear();
            foreach(var item in source)
                if(remoteChoices.Contains(picker) || !item.StartsWith("remotes/",StringComparison.Ordinal))picker.Items.Add(item);
            if(picker.Items.Contains(prior))picker.SelectedItem=prior;else picker.Text="";
        }
        void BranchPicker(ComboBox picker)
        {
            picker.DropDownOpened+=(s,e)=>{
                var options=picker.Template.FindName("BranchOptions",picker) as Border;
                if(options!=null)options.Visibility=Visibility.Visible;
                var check=picker.Template.FindName("RemoteChoice",picker) as CheckBox;
                if(check==null)return;
                check.IsChecked=remoteChoices.Contains(picker);
                if(check.Tag==picker)return;
                check.Tag=picker;
                check.Click+=(a,b)=>{
                    if(check.IsChecked==true)remoteChoices.Add(picker);else remoteChoices.Remove(picker);
                    BranchList(picker);
                    picker.IsDropDownOpen=true;
                };
            };
        }
        void RevealPreset(ComboBox picker,string name)
        {
            if(name!=null && name.StartsWith("remotes/",StringComparison.Ordinal) )remoteChoices.Add(picker);
        }
        void SetupPresets()
        {
            Job("CopyRun",()=>{Clipboard.SetText(Rule(selected.Project).RunCommand);ReportResult("已复制运行命令");return Task.CompletedTask;});
            Job("PrepareRun",()=>{
                var p=Rule(selected.Project);
                string path=Active?workspace.Folder:p.Repository;
                if(current==null || !String.Equals(path,current.Folder,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("当前会话目录与项目不一致，请进入原工作区。");
                current.PrepareCommand(p.RunCommand);
                return Task.CompletedTask;
            });
            BranchPicker(basis);
            Btn("NewPreset").Click+=(s,e)=>EditPreset(null);
            Job("SetDefault",async()=>{
                if(selected!=null && client!=null)await StorePreset(selected.Project,Repo,Basis());
            });
        }
        void ClosePresets()
        {
            presetScope=null;formVersion++;
            Show("PresetBox",false);
        }
        void EditPreset(ProjectPreset existing)
        {
            if(presetScope==null)return;
            try{PresetDialog(existing).ShowDialog();}
            catch(Exception ex){Fail(ex);}
        }
        internal static ComboBox PresetChoice(string name)
        {
            return new ComboBox{Name=name,IsEditable=name=="JiraCode",DisplayMemberPath=name=="PresetRepo"?"Name":"",
                Tag=name=="PresetBase"?"Branch":null,MinHeight=36};
        }
        internal ConfigDialog PresetDialog(ProjectPreset existing)
        {
            string scope=presetScope;
            var dialog=new ConfigDialog(Root,existing==null?"新增项目预设":"编辑项目预设","保存",540);
            var code=dialog.Field("Jira 项目",PresetChoice("JiraCode"));
            code.ItemsSource=projectNames.Keys.OrderBy(k=>k).Select(ProjectLabel).ToList();
            code.Text=existing==null?"":ProjectLabel(existing.Code);
            new SearchPicker(code);
            var choices=repo.Items.Cast<Project>().ToList();
            var projects=PresetChoice("PresetRepo");
            projects.ItemsSource=choices;
            new SearchPicker(projects,x=>((Project)x).Name+" "+((Project)x).Path);
            var browse=new Button{Content=FileGlyph.Folder(16,"#47617E"),
                FontSize=16,Name="PresetAdd",Width=33,Padding=new Thickness(0)};
            System.Windows.Automation.AutomationProperties.SetName(browse,"选择项目文件夹");
            dialog.Fields.Children.Add(ConfigDialog.Caption("本地项目"));
            dialog.Fields.Children.Add(ConfigDialog.Row(projects,browse));
            browse.Margin=new Thickness(6,1,0,2);
            System.Windows.Automation.AutomationProperties.SetName(projects,"本地项目");
            var branches=dialog.Field("基准分支",PresetChoice("PresetBase"));
            new SearchPicker(branches);BranchPicker(branches);
            var run=dialog.Field("开发环境运行命令（选填）",new TextBox{Name="PresetRun",Text=existing==null?"":existing.RunCommand??"",
                FontFamily=new System.Windows.Media.FontFamily("Consolas, Microsoft YaHei UI"),MaxLength=1024});
            var address=new TextBox{Name="PresetAddress",Text=existing==null?"":ProjectAddress(scope,existing.Code),Height=36,Padding=new Thickness(9,0,9,0)};
            dialog.Fields.Children.Add(ConfigDialog.Caption("开发环境地址（选填）"));
            var open=new Button{Content="打开 ↗",Height=36};
            dialog.Fields.Children.Add(ConfigDialog.Row(address,open));
            open.Click+=(s,e)=>{try{OpenHttp(address.Text);}catch(Exception ex){dialog.Status(ex.Message);}};
            string suggested=address.Text;
            code.SelectionChanged+=(s,e)=>{
                if(code.SelectedItem==null || address.Text!=suggested)return;
                suggested=ProjectAddress(scope,code.SelectedItem.ToString().Split(' ')[0]);
                address.Text=suggested;
            };
            bool ready=false;
            int serial=0;
            dialog.Closed+=(s,e)=>{serial++;allRefs.Remove(branches);remoteChoices.Remove(branches);};
            projects.SelectionChanged+=async(s,e)=>{
                var project=projects.SelectedItem as Project;
                int version=++serial;
                ready=false;branches.IsEnabled=false;branches.Items.Clear();branches.SelectedIndex=-1;
                remoteChoices.Remove(branches);allRefs.Remove(branches);
                if(project==null)return;
                try
                {
                    if(!Directory.Exists(project.Path))throw new IOException("本地项目目录不可用，请重新选择。");
                    if(!Worktrees.HasRepository(project.Path)){ready=true;dialog.Status("本地文件夹，无需选择基准分支。",false);return;}
                    dialog.Status("正在读取基准分支…",false);
                    string preferred=existing!=null && project.Path.Equals(existing.Repository,StringComparison.OrdinalIgnoreCase) && !String.IsNullOrEmpty(existing.BaseRef)?Pretty(existing.BaseRef):null;
                    var refs=await Task.Run(()=>Worktrees.Branches(project.Path));
                    var head=preferred??await Task.Run(()=>Worktrees.Git(project.Path,"branch","--show-current"));
                    if(version!=serial || closed)return;
                    RevealPreset(branches,preferred);
                    BranchList(branches,refs.Select(Pretty).ToArray());
                    branches.IsEnabled=refs.Length>0;
                    if(branches.Items.Contains(head))branches.SelectedItem=head;
                    ready=true;dialog.Status(branches.SelectedItem==null?"请选择可用的基准分支。":"",false);
                }
                catch(Exception ex){if(version==serial)dialog.Status(ex.Message);}
            };
            browse.Click+=(s,e)=>{
                using(var picker=new Forms.FolderBrowserDialog{Description="选择项目文件夹"})
                {
                    if(picker.ShowDialog()!=Forms.DialogResult.OK)return;
                    var path=Path.GetFullPath(picker.SelectedPath);
                    var project=choices.FirstOrDefault(x=>x.Path.Equals(path,StringComparison.OrdinalIgnoreCase));
                    if(project==null)
                    {
                        project=new Project{Path=path,Name=Path.GetFileName(path)};
                        choices.Add(project);projects.Items.Refresh();
                    }
                    projects.SelectedItem=project;
                }
            };
            if(existing!=null)projects.SelectedItem=choices.FirstOrDefault(x=>x.Path.Equals(existing.Repository,StringComparison.OrdinalIgnoreCase));
            dialog.Apply=()=>{
                if(closed || scope!=presetScope || existing!=null && !prefs.Presets.Contains(existing))throw new IOException("预设已变化，请重新打开。");
                string key=code.Text.Trim().Split(' ')[0].ToUpperInvariant();
                if(!Regex.IsMatch(key,@"^[A-Z][A-Z0-9_]*$"))throw new IOException("请选择 Jira 项目或输入有效的项目编号。");
                if(prefs.Presets.Any(x=>x!=existing && x.Scope==scope && x.Code==key))throw new IOException("该项目已有预设，请直接编辑。");
                var project=projects.SelectedItem as Project;
                if(project==null || !Directory.Exists(project.Path))throw new IOException("请选择可用的本地项目。");
                if(!ready)throw new IOException("请等待基准分支加载完成。");
                string branch=branches.SelectedItem as string;
                if(String.IsNullOrWhiteSpace(branch) && Worktrees.HasRepository(project.Path))throw new IOException("请选择基准分支。");
                string reference=String.IsNullOrEmpty(branch)?"":branch.StartsWith("remotes/")?"refs/"+branch:"refs/heads/"+branch;
                string command=run.Text.Trim();
                if(command.Any(Char.IsControl))throw new IOException("请使用单行启动命令。");
                SaveMapping(scope,key,project.Path,reference,existing,command,JenkinsBinding.Address(address.Text));
                if(!projectNames.ContainsKey(key))projectNames[key]=key;
                MappingRows();UpdateActions();return true;
            };
            return dialog;
        }
        void DeletePreset(ProjectPreset preset)
        {
            if(!prefs.Presets.Contains(preset) || !Ask("确定删除 "+ProjectLabel(preset.Code)+" 的项目预设和运行命令？\n本地项目、工作区和分支都会保留。","删除项目预设"))return;
            int index=prefs.Presets.IndexOf(preset);
            if(index<0)return;
            prefs.Presets.RemoveAt(index);
            try{prefs.Save(prefsFile);}catch{prefs.Presets.Insert(index,preset);throw;}
            MappingRows();UpdateActions();
            if(client!=null && client.Scope==preset.Scope && selected!=null && selected.Project==preset.Code)PresetHint(preset.Code);
        }
        void MappingRows()
        {
            var rows=UI<StackPanel>("Mappings");rows.Children.Clear();
            if(!settings || presetScope==null)return;
            var presets=prefs.Presets.Where(x=>x.Scope==presetScope).OrderBy(x=>x.Code).ToList();
            if(presets.Count==0){rows.Children.Add(ConfigDialog.Caption("暂无项目预设"));return;}
            foreach(var p in new ProjectPreset[]{null}.Concat(presets))
            {
                var line=new Grid{MinHeight=p==null?26:39,Background=System.Windows.Media.Brushes.Transparent};
                foreach(double width in new[]{1.4,1.25,1.15,1.1})line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width,GridUnitType.Star)});
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(68)});
                var values=p==null?new[]{"Jira 项目","本地项目","基准分支","运行命令"}:
                    new[]{ProjectLabel(p.Code),Path.GetFileName(p.Repository),Pretty(p.BaseRef),String.IsNullOrWhiteSpace(p.RunCommand)?"—":p.RunCommand};
                for(int i=0;i<values.Length;i++)
                {
                    var label=new TextBlock{Text=values[i],FontSize=p==null?12:13,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,
                        Margin=new Thickness(9,5,4,5),Foreground=Ink(p==null?"#62748A":"#30445B"),FontWeight=p!=null && i==0?FontWeights.SemiBold:FontWeights.Normal};
                    if(i==1 && p!=null)label.ToolTip=p.Repository;
                    Grid.SetColumn(label,i);line.Children.Add(label);
                }
                if(p!=null)
                {
                    var actions=new StackPanel{Orientation=Orientation.Horizontal};
                    actions.Children.Add(RowAction("编辑预设",()=>EditPreset(p)));
                    actions.Children.Add(RowAction("删除预设",()=>DeletePreset(p),hover:line));
                    Grid.SetColumn(actions,4);line.Children.Add(actions);
                }
                rows.Children.Add(new Border{Tag=p,Background=Ink(p==null?"#FFFFFF":"#F5F7FA"),CornerRadius=new CornerRadius(6),Margin=new Thickness(0,2,0,0),Child=line});
            }
        }
        async void OpenPresets(string scope)
        {
            ClosePresets();
            if(String.IsNullOrEmpty(scope) || scope=="|")return;
            presetScope=scope;
            int seq=formVersion;
            Show("PresetBox",true);
            Session session;
            var api=sessions.TryGetValue(scope,out session)?session.Client:null;
            UpdateSuggestionButton(Btn("RecommendationFilter"),scope);
            projectNames.Clear();
            if(api!=null && client==api)foreach(var t in tickets)projectNames[t.Project]=t.Project;
            foreach(var p in prefs.Presets.Where(x=>x.Scope==scope))
            {
                AddProject(p.Repository,null);projectNames[p.Code]=p.Code;
            }
            MappingRows();
            if(api==null)return;
            try
            {
                var names=await Task.Run(()=>api.ProjectNames());
                if(seq!=formVersion || closed)return;
                foreach(var pair in names)projectNames[pair.Key]=pair.Value;
                MappingRows();
            }
            catch(Exception){/* 离线时仍可按编号维护本地预设。 */}
        }
        internal async Task StorePreset(string code,string root,string reference)
        {
            if(client==null || String.IsNullOrEmpty(code) || !Regex.IsMatch(code,@"^[A-Z][A-Z0-9_]*$"))
                throw new ArgumentException("请填写 Jira 项目编号，例如 APP。");
            var api=client;
            if(!Directory.Exists(root))throw new IOException("项目文件夹不可用。");
            if(String.IsNullOrEmpty(reference) && Worktrees.HasRepository(root))throw new ArgumentException("请选择有效的基准分支。");
            if(reference!="" && !await Task.Run(()=>Worktrees.Branches(root).Contains(reference)))throw new ArgumentException("所选基准分支已不存在，请重新选择。");
            if(api!=client)return;
            SaveMapping(api.Scope,code,root,reference);
            if(selected!=null && selected.Project==code)PresetHint(code);
            ReportResult("已保存 "+code+" 的项目预设");
        }
        string ProjectAddress(string scope,string code)
        {
            var preset=prefs.Presets.FirstOrDefault(x=>x.Scope==scope && x.Code==code);
            if(preset!=null && preset.EnvironmentUrl!=null)return preset.EnvironmentUrl;
            JenkinsBinding legacy;
            return JenkinsFor(scope).Jobs.TryGetValue(code,out legacy)?legacy.EnvironmentUrl??"":"";
        }
        void SaveMapping(string scope,string code,string root,string reference,ProjectPreset existing=null,string command=null,string address=null)
        {
            var old=existing??prefs.Presets.FirstOrDefault(p=>p.Code==code && p.Scope==scope);
            var rule=new ProjectPreset{Code=code,Scope=scope,Repository=root,BaseRef=reference,
                RunCommand=command??(old==null?null:old.RunCommand),Delivery=old==null?null:old.Delivery,EnvironmentUrl=address??ProjectAddress(scope,code)};
            if(old!=null && old.Code==code && old.Repository==root && old.BaseRef==reference && old.RunCommand==rule.RunCommand && old.EnvironmentUrl==rule.EnvironmentUrl)return;
            var previousList=prefs.Presets;
            prefs.Presets=previousList.Where(p=>p!=old).Concat(new[]{rule}).ToList();
            bool added=!prefs.Projects.Contains(root,StringComparer.OrdinalIgnoreCase);
            if(added)prefs.Projects.Add(root);
            try{prefs.Save(prefsFile);}catch{prefs.Presets=previousList;if(added)prefs.Projects.Remove(root);throw;}
            AddProject(root,null);
            if(client!=null && client.Scope==scope && selected!=null && selected.Project==code && !Active)
            {
                if(!String.Equals(Repo,root,StringComparison.OrdinalIgnoreCase) || (reference!="" && basis.Text!=Pretty(reference)))
                    SelectProject(root,String.IsNullOrEmpty(reference)?null:Pretty(reference));
                PresetHint(code);
            }
        }
        void ApplyPreset(Ticket ticket)
        {
            var pre=Rule(ticket.Project);
            var last=book.All.LastOrDefault(x=>x.Scope==client.Scope && x.Key.Split('-')[0]==ticket.Project);
            if(Active)SelectProject(workspace.Repository,Pretty(workspace.BaseRef));
            else if(pre!=null)
            {
                AddProject(pre.Repository,null);
                SelectProject(pre.Repository,String.IsNullOrEmpty(pre.BaseRef)?null:Pretty(pre.BaseRef));
            }
            else if(last!=null)SelectProject(last.Repository,Pretty(last.BaseRef));
            PresetHint(ticket.Project);
        }
        void PresetHint(string code)
        {
            var pre=Rule(code);
            Btn("SetDefault").ToolTip="将所选本地项目和基准分支用于当前账号的 "+code+" 工单，不切换分支。"+
                (pre==null?"":"\n当前预设  "+pre.Repository+"   ·   "+Pretty(pre.BaseRef));
        }
    }
}
