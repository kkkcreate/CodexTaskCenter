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
        int presetVersion;
        bool selectingPreset;
        ComboBox Codes {get{return UI<ComboBox>("JiraCode");}}
        ComboBox Repositories {get{return UI<ComboBox>("PresetRepo");}}
        ComboBox References {get{return UI<ComboBox>("PresetBase");}}
        string Code {get{return Codes.Text.Trim().Split(' ')[0].ToUpperInvariant();}}
        string ProjectLabel(string code)
        {
            string name;
            return projectNames.TryGetValue(code,out name) && !String.IsNullOrWhiteSpace(name) && name!=code?code+"   "+name:code;
        }
        void ShowProjectCode(string code)
        {
            string label=ProjectLabel(code);
            Codes.SelectedItem=label;Codes.Text=label;Codes.ToolTip=label;
        }
        void CompleteProjectLabel()
        {
            if(selectingPreset || presetScope==null || Codes.IsDropDownOpen || !projectNames.ContainsKey(Code))return;
            if(Codes.Text!=ProjectLabel(Code))
            {
                selectingPreset=true;
                try{ShowProjectCode(Code);}finally{selectingPreset=false;}
            }
            if(Code!=(string)Label("PresetState").Tag)ReadPreset();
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
        string presetScope;
        int formVersion;
        bool presetReady;
        ProjectPreset CurrentPreset {get{return prefs.Presets.FirstOrDefault(p=>p.Scope==presetScope && p.Code==Code);}}
        void SetupPresets()
        {
            Job("SaveRun",()=>{
                var p=CurrentPreset;
                if(p==null)throw new IOException("请先保存此 Jira 项目的本地项目和基准分支。");
                string value=Box("PresetRun").Text.Trim(),old=p.RunCommand;
                if(value.Any(Char.IsControl))throw new IOException("请使用单行启动命令。");
                p.RunCommand=value;
                try{prefs.Save(prefsFile);}catch{p.RunCommand=old;throw;}
                UpdateActions();ReportResult("已保存 "+p.Code+" 的运行命令");
                return Task.CompletedTask;
            });
            Job("CopyRun",()=>{Clipboard.SetText(Rule(selected.Project).RunCommand);ReportResult("已复制运行命令");return Task.CompletedTask;});
            Job("PrepareRun",()=>{
                var p=Rule(selected.Project);
                string path=Active?workspace.Folder:p.Repository;
                if(current==null || !String.Equals(path,current.Folder,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("当前会话目录与项目不一致，请进入原工作区。");
                current.PrepareCommand(p.RunCommand);
                return Task.CompletedTask;
            });
            BranchPicker(basis);BranchPicker(References);
            UI<Grid>("PresetFields").SizeChanged+=(s,e)=>AlignMappings();
            Btn("NewPreset").Click+=(s,e)=>{
                selectingPreset=true;
                Codes.SelectedIndex=-1;Codes.Text="";
                selectingPreset=false;
                ReadPreset();Codes.Focus();Codes.IsDropDownOpen=true;
            };
            Job("SetDefault",async()=>{
                if(selected!=null && client!=null)await StorePreset(selected.Project,Repo,Basis());
            });
            Job("PresetAdd",()=>{
                using(var picker=new Forms.FolderBrowserDialog{Description="选择项目文件夹"})
                {
                    if(picker.ShowDialog()==Forms.DialogResult.OK)
                    {
                        string path=Path.GetFullPath(picker.SelectedPath);
                        AddProject(path,null);
                        if(!prefs.Projects.Contains(path))prefs.Projects.Add(path);
                        prefs.Save(prefsFile);
                        selectingPreset=true;
                        Repositories.ItemsSource=repo.Items.Cast<Project>().ToList();
                        Repositories.SelectedItem=Repositories.Items.Cast<Project>().First(x=>x.Path.Equals(path,StringComparison.OrdinalIgnoreCase));
                        selectingPreset=false;
                        PresetBranches(null,true);
                    }
                }
                return Task.CompletedTask;
            });
            RoutedEventHandler remove=(s,e)=>{
                var rule=CurrentPreset;
                if(rule==null)return;
                try
                {
                    if(!Ask(rule.Code+"   ·   "+rule.Repository+"   ·   "+Pretty(rule.BaseRef)+"\n现有工作区和分支将保留。","移除项目预设"))return;
                    prefs.Presets.Remove(rule);
                    try{prefs.Save(prefsFile);}catch{prefs.Presets.Add(rule);throw;}
                    ReadPreset();MappingRows();
                }
                catch(Exception ex){Fail(ex);}
            };
            Btn("SettingsRemovePreset").Click+=remove;
            Codes.SelectionChanged+=(s,e)=>{
                if(selectingPreset || Codes.SelectedItem==null)return;
                Root.Dispatcher.BeginInvoke(new Action(()=>{if(Code!=(string)Label("PresetState").Tag)ReadPreset();}));
            };
            Codes.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((s,e)=>{
                if(!selectingPreset && presetScope!=null && Code!=(string)Label("PresetState").Tag)ReadPreset();
            }));
            Codes.LostKeyboardFocus+=(s,e)=>CompleteProjectLabel();
            Codes.DropDownClosed+=(s,e)=>CompleteProjectLabel();
            Codes.KeyUp+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Enter && Code!=(string)Label("PresetState").Tag)ReadPreset();};
            Repositories.SelectionChanged+=(s,e)=>{if(!selectingPreset){CompleteProjectLabel();PresetBranches(null,true);}};
            References.SelectionChanged+=(s,e)=>{if(!selectingPreset && References.SelectedItem!=null)ApplyMapping();};
            References.LostKeyboardFocus+=(s,e)=>{if(!selectingPreset && References.SelectedItem==null && References.Items.Contains(References.Text))ApplyMapping();};
        }
        void ClosePresets()
        {
            presetScope=null;presetReady=false;formVersion++;presetVersion++;
            Show("PresetBox",false);
        }
        void AlignMappings()
        {
            var fields=UI<Grid>("PresetFields").ColumnDefinitions;
            if(fields[0].ActualWidth<=0)return;
            foreach(Button row in UI<StackPanel>("Mappings").Children)
            {
                var columns=((Grid)row.Content).ColumnDefinitions;
                columns[0].Width=new GridLength(fields[0].ActualWidth);
                columns[1].Width=new GridLength(fields[1].ActualWidth+fields[2].ActualWidth);
            }
        }
        void MappingRows()
        {
            var rows=UI<StackPanel>("Mappings");rows.Children.Clear();
            Show("SettingsRemovePreset",settings && CurrentPreset!=null);
            if(!settings)return;
            foreach(var p in prefs.Presets.Where(x=>x.Scope==presetScope).OrderBy(x=>x.Code))
            {
                bool active=Code==p.Code;
                var line=new Grid();
                for(int column=0;column<3;column++)line.ColumnDefinitions.Add(new ColumnDefinition());
                string name;
                bool named=projectNames.TryGetValue(p.Code,out name) && !String.IsNullOrEmpty(name) && name!=p.Code;
                string[] columns={named?p.Code+" · "+name:p.Code,Path.GetFileName(p.Repository),Pretty(p.BaseRef)};
                for(int i=0;i<columns.Length;i++)
                {
                    var value=new TextBlock{Text=columns[i],TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(4,0,8,0),
                        Foreground=Ink(i==0 && active?"#095FAF":"#394657"),FontWeight=i==0?FontWeights.SemiBold:FontWeights.Normal};
                    Grid.SetColumn(value,i);line.Children.Add(value);
                }
                var row=new Button{HorizontalContentAlignment=HorizontalAlignment.Stretch,Background=Ink(active?"#EAF3FE":"#F6F7F9"),
                    Margin=new Thickness(0,3,0,0),Padding=new Thickness(6,8,6,8),Content=line,ToolTip=columns[0]+"\n"+p.Repository+"\n"+columns[2]};
                row.Click+=(s,e)=>{selectingPreset=true;ShowProjectCode(p.Code);selectingPreset=false;ReadPreset();};
                rows.Children.Add(row);
            }
            AlignMappings();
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
            bool same=api!=null && client==api;
            string code=!same || selected==null?"":selected.Project;
            if(!prefs.Presets.Any(x=>x.Scope==scope && x.Code==code) && prefs.Presets.Any(x=>x.Scope==scope))code="";
            projectNames.Clear();
            if(same)foreach(var t in tickets)projectNames[t.Project]=t.Project;
            foreach(var p in prefs.Presets.Where(x=>x.Scope==scope))
            {
                AddProject(p.Repository,null);
                projectNames[p.Code]=p.Code;
                if(code=="")code=p.Code;
            }
            selectingPreset=true;
            Repositories.ItemsSource=repo.Items.Cast<Project>().ToList();
            Codes.ItemsSource=projectNames.Keys.OrderBy(x=>x).ToList();
            ShowProjectCode(code);
            selectingPreset=false;
            ReadPreset();
            if(api==null)return;
            try
            {
                var names=await Task.Run(()=>api.ProjectNames());
                if(seq!=formVersion || closed)return;
                foreach(var pair in names)projectNames[pair.Key]=pair.Value;
                string keep=Code,typed=Codes.Text;
                selectingPreset=true;
                Codes.ItemsSource=projectNames.Keys.OrderBy(k=>k).Select(ProjectLabel).ToList();
                if(Codes.IsKeyboardFocusWithin && Codes.IsDropDownOpen)Codes.Text=typed;
                else ShowProjectCode(keep);
                selectingPreset=false;
                MappingRows();
            }
            catch(Exception){if(seq==formVersion)selectingPreset=false;}
        }
        void ReadPreset()
        {
            if(closed || presetScope==null || selectingPreset)return;
            var rule=CurrentPreset;
            Box("PresetRun").Text=rule==null?"":rule.RunCommand??"";
            Codes.ToolTip=ProjectLabel(Code);
            bool valid=Regex.IsMatch(Code,@"^[A-Z][A-Z0-9_]*$");
            selectingPreset=true;
            Repositories.IsEnabled=Btn("PresetAdd").IsEnabled=valid;
            Label("PresetState").Tag=Code;
            Label("PresetState").Text=rule!=null?"":valid?"选择本地项目后自动应用":"选择 Jira 项目或输入项目编号";
            MappingRows();
            Repositories.SelectedItem=rule==null?null:Repositories.Items.Cast<Project>().FirstOrDefault(x=>x.Path.Equals(rule.Repository,StringComparison.OrdinalIgnoreCase));
            selectingPreset=false;
            PresetBranches(rule==null || String.IsNullOrEmpty(rule.BaseRef)?null:Pretty(rule.BaseRef),false);
        }
        async void PresetBranches(string preferred,bool changed)
        {
            int seq=++presetVersion;
            var project=Repositories.SelectedItem as Project;
            presetReady=false;
            allRefs.Remove(References);References.Items.Clear();References.Text="";References.IsEnabled=false;
            if(project==null)return;
            Repositories.ToolTip=project.Path;
            if(!Directory.Exists(project.Path)){Label("PresetState").Text="本地项目不可用，请重新选择。";return;}
            if(!Worktrees.HasRepository(project.Path)){presetReady=true;if(changed)ApplyMapping();return;}
            try
            {
                string[] all=await Task.Run(()=>Worktrees.Branches(project.Path));
                string head=preferred??await Task.Run(()=>Worktrees.Git(project.Path,"branch","--show-current"));
                if(closed || seq!=presetVersion)return;
                selectingPreset=true;
                RevealPreset(References,preferred);
                BranchList(References,all.Select(Pretty).ToArray());
                References.IsEnabled=all.Length>0;
                if(References.Items.Contains(head))References.SelectedItem=head;
                selectingPreset=false;presetReady=true;
                if(changed)ApplyMapping();
                else if(References.IsEnabled && References.SelectedItem==null)Label("PresetState").Text="请选择可用的基准分支。";
            }
            catch(Exception ex)
            {
                if(seq!=presetVersion)return;
                selectingPreset=false;
                ReportError("暂时无法读取分支，已保留原预设",ex);
            }
        }
        void ApplyMapping()
        {
            if(!presetReady || selectingPreset || closed || presetScope==null || Code!=(string)Label("PresetState").Tag)return;
            var project=Repositories.SelectedItem as Project;
            if(project==null || !Directory.Exists(project.Path))return;
            CompleteProjectLabel();
            var branch=References.SelectedItem as string??References.Text.Trim();
            if(References.IsEnabled && !References.Items.Contains(branch)){Label("PresetState").Text="请选择可用的基准分支。";return;}
            var reference=!References.IsEnabled?"":branch.StartsWith("remotes/")?"refs/"+branch:"refs/heads/"+branch;
            try
            {
                SaveMapping(presetScope,Code,project.Path,reference);
                if(!projectNames.ContainsKey(Code))projectNames[Code]=Code;
                Label("PresetState").Text="";
                MappingRows();
            }
            catch(Exception ex){Fail(ex);}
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
        void SaveMapping(string scope,string code,string root,string reference)
        {
            var old=prefs.Presets.FirstOrDefault(p=>p.Code==code && p.Scope==scope);
            var rule=new ProjectPreset{Code=code,Scope=scope,Repository=root,BaseRef=reference,RunCommand=old==null?null:old.RunCommand,Delivery=old==null?null:old.Delivery};
            if(old!=null && old.Repository==root && old.BaseRef==reference)return;
            var previousList=prefs.Presets;
            prefs.Presets=previousList.Where(p=>p!=old).Concat(new[]{rule}).ToList();
            try{prefs.Save(prefsFile);}catch{prefs.Presets=previousList;throw;}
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
