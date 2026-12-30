using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;


namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        readonly Dictionary<string,string> projectNames=new Dictionary<string,string>();
        int formVersion;
        string presetScope;
        JiraMultiSelect developmentStatusPicker;
        string ProjectLabel(string code)
        {
            string name;
            return projectNames.TryGetValue(code,out name) && !String.IsNullOrWhiteSpace(name) && name!=code?code+"   "+name:code;
        }
        ProjectPreset Rule(string code)
        {
            return client==null?null:prefs.Presets.FirstOrDefault(p=>p.Scope==client.Scope && p.Code==code);
        }
        sealed class BranchMenu
        {
            internal SearchPicker Search;
            internal string[] Refs=new string[0];
            internal bool Remote;
            internal int Revision;
        }
        readonly Dictionary<ComboBox,BranchMenu> branchMenus=new Dictionary<ComboBox,BranchMenu>();
        static string[] VisibleBranches(string[] refs,bool remote)
        {
            return remote?refs:refs.Where(item=>!item.StartsWith("remotes/",StringComparison.Ordinal)).ToArray();
        }
        void ResetBranches(ComboBox picker)
        {
            picker.SelectedIndex=-1;
            BranchList(picker,new string[0]);
        }
        void BranchList(ComboBox picker,string[] source=null)
        {
            var menu=branchMenus[picker];
            menu.Revision++;
            if(source!=null)menu.Refs=source;
            if(picker.Template!=null)
            {
                var mask=picker.Template.FindName("BranchLoading",picker) as Control;
                if(mask!=null)mask.Visibility=Visibility.Collapsed;
            }
            menu.Search.SetChoices(VisibleBranches(menu.Refs,menu.Remote));
        }
        void BranchPicker(ComboBox picker)
        {
            picker.ItemsPanel=(ItemsPanelTemplate)Root.FindResource("BranchItems");
            var menu=branchMenus[picker]=new BranchMenu{Search=new SearchPicker(picker)};
            picker.DropDownOpened+=(s,e)=>{
                var options=picker.Template.FindName("BranchOptions",picker) as Border;
                if(options!=null)options.Visibility=Visibility.Visible;
                var check=picker.Template.FindName("RemoteChoice",picker) as CheckBox;
                if(check==null)return;
                check.IsChecked=menu.Remote;
                if(check.Tag==picker)return;
                check.Tag=picker;
                var mask=(Control)picker.Template.FindName("BranchLoading",picker);
                check.Click+=async(a,b)=>{
                    bool remote=menu.Remote=check.IsChecked==true;
                    int revision=++menu.Revision;
                    var refs=menu.Refs;
                    mask.Visibility=Visibility.Visible;
                    try
                    {
                        // 先绘制勾选状态。只更新结果区，连续点击或切换项目后丢弃过期结果。
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                        if(closed || revision!=menu.Revision)return;
                        var items=await Task.Run(()=>VisibleBranches(refs,remote));
                        if(closed || revision!=menu.Revision)return;
                        menu.Search.SetChoices(items);
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    }
                    catch(Exception ex){if(!closed && revision==menu.Revision)Fail(ex);}
                    finally{if(revision==menu.Revision)mask.Visibility=Visibility.Collapsed;}
                };
            };
        }
        void RevealPreset(ComboBox picker,string name)
        {
            if(name!=null && name.StartsWith("remotes/",StringComparison.Ordinal))branchMenus[picker].Remote=true;
        }
        readonly HashSet<ChatView> launching=new HashSet<ChatView>();
        ConfigDialog RunDialog(Ticket issue,ProjectPreset preset,string root,string reference)
        {
            string scope=client.Scope;
            var dialog=new ConfigDialog(Root,"配置运行命令","保存并运行",460);
            var input=dialog.Field(issue.Project+" · 开发环境运行命令",new TextBox{Name="RunCommand",MaxLength=1024,Height=36,
                Padding=new Thickness(9,0,9,0),VerticalContentAlignment=VerticalAlignment.Center});
            dialog.Fields.Children.Add(ConfigDialog.Caption("例如 pnpm dev。命令保存在当前 Jira 项目预设中，仅在独立工作区运行。"));
            dialog.Loaded+=(s,e)=>input.Focus();
            dialog.Apply=()=>{
                var value=input.Text.Trim();
                if(value.Length==0 || value.Any(Char.IsControl))throw new IOException("请输入单行运行命令。");
                if(closed || selected!=issue || client==null || client.Scope!=scope || Rule(issue.Project)!=preset)
                    throw new IOException("工单或项目预设已变化，请重新打开。");
                SaveMapping(scope,issue.Project,preset==null?root:preset.Repository,preset==null?reference:preset.BaseRef,preset,value);
                UpdateActions();return true;
            };
            return dialog;
        }
        async Task LaunchIssue(Action<ChatView,string> openTerminal)
        {
            var issue=selected;var view=current;var api=client;
            if(issue==null || view==null || api==null || !launching.Add(view))return;
            try
            {
                UpdateActions();
                var preset=Rule(issue.Project);
                var bound=Active?workspace:view.MissingIssueTree;
                string root=bound!=null?bound.Repository:Repo;
                string reference=bound!=null?bound.BaseRef:basis.SelectedItem==null?"":Basis();
                if(!Active && (!Worktrees.HasRepository(root) || String.IsNullOrEmpty(reference)))
                {
                    if(PresetDialog(preset,issue).ShowDialog()!=true || client!=api || selected!=issue)return;
                    preset=Rule(issue.Project);
                    if(preset==null)return;
                    ApplyPreset(issue);
                    for(int i=0;i<100 && (!basis.IsEnabled || basis.SelectedItem==null) && current==view;i++)await Task.Delay(50);
                    if(current!=view || selected!=issue || client!=api)return;
                    if(!String.Equals(Repo,preset.Repository,StringComparison.OrdinalIgnoreCase) || Basis()!=preset.BaseRef)
                        throw new IOException("预设分支尚未就绪，请刷新分支后再试。");
                }
                if(preset==null || String.IsNullOrWhiteSpace(preset.RunCommand))
                {
                    if(RunDialog(issue,preset,root,reference).ShowDialog()!=true)return;
                    preset=Rule(issue.Project);
                }
                if(current!=view || selected!=issue || client!=api || preset==null)return;
                string command=preset.RunCommand.Trim();
                if(command.Any(Char.IsControl))throw new IOException("请配置单行启动命令。");
                if(view.Archived && !Active)
                {
                    StartIssueDraft();
                    if(current==null || current.Archived || !launching.Add(current))throw new IOException("无法为已归档工单打开新工作区。");
                    launching.Remove(view);view=current;
                    UpdateActions();
                }
                if(view.MissingIssueTree!=null)
                {
                    if(!view.CanRebindWorkspace)throw new IOException("正在处理此对话，请稍后运行。");
                    await view.EnsureWorkspace();
                }
                else if(!Active && !await Create(true))return;
                var work=view.IssueWorkspace;
                if(work==null || work.Match!=api.Scope+"|"+issue.Key || work.Removed || work.Checking ||
                    !String.Equals(work.Folder,view.Folder,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("当前会话与工单工作区不一致，未运行命令。");
                await view.VerifyWorkspaceForUse(work);
                if(closed || work!=view.IssueWorkspace || work.Removed || work.Checking || !prefs.Presets.Contains(preset) || (preset.RunCommand??"").Trim()!=command)
                    throw new IOException("工作区或运行配置已变化，未运行命令。");
                if(current==view && InWorkbench)Layout(true);
                openTerminal(view,command);
            }
            finally{launching.Remove(view);if(!closed)UpdateActions();}
        }
        void SetupPresets()
        {
            Job("CopyRun",()=>{Clipboard.SetText(Rule(selected.Project).RunCommand);ActionIcons.Copied(Btn("CopyRun"));return Task.CompletedTask;});
            Job("PrepareRun",()=>LaunchIssue((view,command)=>view.RunDevelopmentCommand(command)));
            BranchPicker(basis);
            developmentStatusPicker=new JiraMultiSelect(UI<ComboBox>("DevelopmentStatuses"),"Status","开发完成状态",PresetClient,rule:true);
            developmentStatusPicker.Changed+=SaveDevelopmentStatuses;
            Box("PresetSearch").TextChanged+=(s,e)=>FilterMappings();
            Btn("NewPreset").Click+=(s,e)=>EditPreset(null);
            Btn("ViewPresets").Click+=(s,e)=>{
                if(presetScope==null)return;
                try{PresetOverview().ShowDialog();}
                catch(Exception ex){Fail(ex);}
            };
            Job("SetDefault",async()=>{
                if(selected!=null && client!=null)await StorePreset(selected.Project,Repo,Basis());
            });
        }
        void ClosePresets()
        {
            presetScope=null;formVersion++;
            UI<ComboBox>("DevelopmentStatuses").IsDropDownOpen=false;
        }
        JiraClient PresetClient()
        {
            // 设置页选中的账号可能与当前工单所属账号不同。
            Session session;
            return presetScope!=null && sessions.TryGetValue(presetScope,out session)?session.Client:null;
        }
        void RestoreDevelopmentStatuses()
        {
            Dictionary<string,string> saved;
            if(presetScope!=null && prefs.DevelopmentStatuses.TryGetValue(presetScope,out saved))
                developmentStatusPicker.Restore(saved.Select(pair=>new FilterOption(pair.Key,pair.Value)).ToArray());
            else developmentStatusPicker.Restore();
        }
        void SaveDevelopmentStatuses()
        {
            if(closed || !settings || presetScope==null || editingAccount==null || editingAccount.Identity!=presetScope ||
                LoginProfile.Key(Box("Address").Text,Box("Username").Text)!=presetScope)return;
            var values=developmentStatusPicker.Snapshot.ToDictionary(item=>item.Value,item=>item.Name);
            try{prefs.SaveDevelopmentStatuses(presetScope,values,prefsFile);}
            catch(Exception ex){RestoreDevelopmentStatuses();Fail(ex);return;}
            DevelopmentRulesChanged();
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
        internal ConfigDialog PresetDialog(ProjectPreset existing,Ticket launch=null)
        {
            string scope=launch==null?presetScope:client.Scope;
            var dialog=new ConfigDialog(Root,launch!=null?"配置项目和运行命令":existing==null?"新增项目预设":"编辑项目预设",launch==null?"保存":"保存并运行",540);
            var code=dialog.Field("Jira 项目",PresetChoice("JiraCode"));
            code.ItemsSource=projectNames.Keys.OrderBy(k=>k).Select(ProjectLabel).ToList();
            code.Text=launch!=null?launch.Project:existing==null?"":ProjectLabel(existing.Code);
            code.IsEnabled=launch==null;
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
            BranchPicker(branches);
            var run=dialog.Field(launch==null?"开发环境运行命令（选填）":"开发环境运行命令",new TextBox{Name="PresetRun",Text=existing==null?"":existing.RunCommand??"",
                FontFamily=new System.Windows.Media.FontFamily("Consolas, Microsoft YaHei UI"),MaxLength=1024});
            var address=new TextBox{Name="PresetAddress",Text=existing==null?"":ProjectAddress(scope,existing.Code),Height=36,Padding=new Thickness(9,0,9,0)};
            dialog.Fields.Children.Add(ConfigDialog.Caption("开发环境地址（选填）"));
            var open=new Button{Content="打开",Height=36};
            ActionIcons.ExternalAction(open);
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
            dialog.Closed+=(s,e)=>{serial++;branchMenus[branches].Revision++;branchMenus.Remove(branches);};
            projects.SelectionChanged+=async(s,e)=>{
                var project=projects.SelectedItem as Project;
                int version=++serial;
                ready=false;branches.IsEnabled=false;branchMenus[branches].Remote=false;ResetBranches(branches);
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
                var selected=projects.SelectedItem as Project;
                var path=FolderDialog.Pick(browse,"选择项目根目录",selected==null?Repo:selected.Path);
                if(path==null)return;
                var project=choices.FirstOrDefault(x=>x.Path.Equals(path,StringComparison.OrdinalIgnoreCase));
                if(project==null)
                {
                    project=new Project{Path=path,Name=Path.GetFileName(path)};
                    choices.Add(project);projects.Items.Refresh();
                }
                projects.SelectedItem=project;
            };
            if(existing!=null)projects.SelectedItem=choices.FirstOrDefault(x=>x.Path.Equals(existing.Repository,StringComparison.OrdinalIgnoreCase));
            dialog.Apply=()=>{
                if(closed || (launch==null?scope!=presetScope:client==null || client.Scope!=scope || selected!=launch) || existing!=null && !prefs.Presets.Contains(existing))throw new IOException("预设已变化，请重新打开。");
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
                if(launch!=null && (command=="" || reference==""))throw new IOException("请选择 Git 项目、基准分支并填写运行命令。");
                if(command.Any(Char.IsControl))throw new IOException("请使用单行启动命令。");
                SaveMapping(scope,key,project.Path,reference,existing,command,JenkinsBinding.Address(address.Text));
                if(!projectNames.ContainsKey(key))projectNames[key]=key;
                if(launch==null)MappingRows();
                UpdateActions();return true;
            };
            return dialog;
        }
        void DeletePreset(ProjectPreset preset)
        {
            if(!prefs.Presets.Contains(preset) || !InlinePrompt.ConfirmRemoval("确认删除项目预设？","将删除「"+ProjectLabel(preset.Code)+"」的项目预设和运行命令。\n本地项目、工作区和分支都会保留。"))return;
            int index=prefs.Presets.IndexOf(preset);
            if(index<0)return;
            prefs.Presets.RemoveAt(index);
            try{prefs.Save(prefsFile);}catch{prefs.Presets.Insert(index,preset);throw;}
            MappingRows();UpdateActions();
            if(client!=null && client.Scope==preset.Scope && selected!=null && selected.Project==preset.Code)PresetHint(preset.Code);
        }
        internal Window PresetOverview()
        {
            var area=SystemParameters.WorkArea;
            var window=new Window{Owner=Window.GetWindow(Root),Title="查看全部项目预设",ShowInTaskbar=false,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=Math.Min(1320,area.Width*.9),
                Height=Math.Min(800,area.Height*.85),MinWidth=Math.Min(640,area.Width*.9),MinHeight=Math.Min(300,area.Height*.85),
                FontFamily=Root.FontFamily,FontSize=Root.FontSize,Foreground=Root.Foreground,
                Background=System.Windows.Media.Brushes.White,UseLayoutRounding=true};
            window.Resources.MergedDictionaries.Add(Root.Resources);
            var panel=new DockPanel{Margin=new Thickness(20,16,20,16)};
            window.Content=panel;
            var tools=new DockPanel{Margin=new Thickness(0,0,0,12)};
            DockPanel.SetDock(tools,Dock.Top);panel.Children.Add(tools);
            var count=new TextBlock{VerticalAlignment=VerticalAlignment.Center,Foreground=Ink("#536A84"),Margin=new Thickness(16,0,0,0)};
            DockPanel.SetDock(count,Dock.Right);tools.Children.Add(count);
            var search=new TextBox{MinHeight=34};
            System.Windows.Automation.AutomationProperties.SetName(search,"筛选项目、路径、分支、命令或开发环境地址");
            tools.Children.Add(new TextBlock{Text="筛选项目",Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center});
            tools.Children.Add(search);
            var header=new StackPanel();
            DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
            var empty=ConfigDialog.Caption("暂无项目预设");
            DockPanel.SetDock(empty,Dock.Top);panel.Children.Add(empty);
            var rows=new StackPanel();
            var scroll=new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            rows.SizeChanged+=(s,e)=>header.Margin=new Thickness(0,0,Math.Max(0,scroll.ActualWidth-rows.ActualWidth),0);
            panel.Children.Add(scroll);
            var presets=prefs.Presets.Where(p=>p.Scope==presetScope).OrderBy(p=>p.Code).ToList();
            AddPresetRows(rows,presets,header,true);
            var index=rows.Children.OfType<Border>().Select(row=>{
                var p=(ProjectPreset)row.Tag;
                return new{Row=row,Text=String.Join(" ",ProjectLabel(p.Code),p.Repository,Pretty(p.BaseRef),p.RunCommand,ProjectAddress(p.Scope,p.Code))};
            }).ToArray();
            Action filter=()=>{
                string key=search.Text.Trim();
                int matches=0;
                foreach(var item in index)
                {
                    bool visible=item.Text.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0;
                    item.Row.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
                    if(visible)matches++;
                }
                count.Text=matches+" / "+index.Length+" 个项目";
                empty.Text=index.Length==0?"暂无项目预设":"找不到匹配的项目";
                empty.Visibility=matches==0?Visibility.Visible:Visibility.Collapsed;
                scroll.ScrollToTop();
            };
            search.TextChanged+=(s,e)=>filter();filter();
            window.Loaded+=(s,e)=>search.Focus();
            window.PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape){e.Handled=true;window.Close();}};
            return window;
        }
        void MappingRows()
        {
            var rows=UI<StackPanel>("Mappings");rows.Children.Clear();
            var header=UI<StackPanel>("PresetHeader");header.Children.Clear();
            if(!settings || presetScope==null)return;
            var presets=prefs.Presets.Where(x=>x.Scope==presetScope).OrderBy(x=>x.Code).ToList();
            AddPresetRows(rows,presets,header);
            FilterMappings();
        }
        void FilterMappings()
        {
            var rows=UI<StackPanel>("Mappings");
            string key=Box("PresetSearch").Text.Trim();
            int matches=0;
            foreach(var row in rows.Children.OfType<Border>())
            {
                var preset=(ProjectPreset)row.Tag;
                string text=String.Join(" ",ProjectLabel(preset.Code),preset.Repository,Pretty(preset.BaseRef));
                bool match=text.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0;
                row.Visibility=match?Visibility.Visible:Visibility.Collapsed;
                if(match)matches++;
            }
            Label("PresetCount").Text=matches+" 个项目";
            Label("PresetEmpty").Text=rows.Children.Count==0?"暂无项目预设":"未找到匹配的项目";
            Show("PresetEmpty",matches==0);
            UI<ScrollViewer>("PresetScroll").ScrollToTop();
        }
        void AddPresetRows(StackPanel rows,List<ProjectPreset> presets,StackPanel header,bool overview=false)
        {
            foreach(var p in new ProjectPreset[]{null}.Concat(presets))
            {
                var line=new Grid{MinHeight=p==null?36:52,Background=System.Windows.Media.Brushes.Transparent};
                foreach(double width in new[]{1.35,1.55,1.45,1.0})line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width,GridUnitType.Star)});
                var addressColumn=new ColumnDefinition{Width=new GridLength(0)};
                line.ColumnDefinitions.Add(addressColumn);
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(overview?0:62)});
                line.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto,MinHeight=line.MinHeight});
                line.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                var values=p==null?new[]{"Jira 项目","本地项目","基准分支","运行命令"}:
                    new[]{p.Code,overview?p.Repository:Path.GetFileName(p.Repository),Pretty(p.BaseRef),String.IsNullOrWhiteSpace(p.RunCommand)?"—":p.RunCommand};
                for(int i=0;i<values.Length;i++)
                {
                    var label=new TextBlock{Text=values[i],FontSize=p==null?12:13,TextWrapping=overview?TextWrapping.Wrap:TextWrapping.NoWrap,
                        TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,
                        Foreground=Ink(p==null?"#536984":"#233C5C"),FontWeight=p!=null && i==0?FontWeights.SemiBold:FontWeights.Normal};
                    FrameworkElement cell=label;
                    if(p!=null)
                    {
                        label.ToolTip=i==1?p.Repository:values[i];
                        string name;
                        if(i==0 && projectNames.TryGetValue(p.Code,out name) && !String.IsNullOrWhiteSpace(name) && name!=p.Code)
                        {
                            var project=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                            project.Children.Add(label);
                            project.Children.Add(new TextBlock{Text=name,ToolTip=name,FontSize=12,Margin=new Thickness(0,2,0,0),Foreground=Ink("#60738A"),
                                TextWrapping=overview?TextWrapping.Wrap:TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis});
                            cell=project;
                        }
                        if(i==3 && !String.IsNullOrWhiteSpace(p.RunCommand))
                        {
                            label.FontFamily=new System.Windows.Media.FontFamily("Consolas, Microsoft YaHei UI");
                            cell=new Border{Background=Ink("#F2F6FB"),CornerRadius=new CornerRadius(4),Padding=new Thickness(6,2,6,2),
                                HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Child=label};
                        }
                    }
                    cell.Margin=new Thickness(10,5,4,5);
                    Grid.SetColumn(cell,i);line.Children.Add(cell);
                }
                string url=p==null?"":ProjectAddress(p.Scope,p.Code);
                var address=new TextBlock{FontSize=p==null?12:13,Foreground=Ink("#62748A"),VerticalAlignment=VerticalAlignment.Center,
                    TextWrapping=TextWrapping.Wrap,Margin=new Thickness(9,5,4,5)};
                var prefix=new Run();
                address.Inlines.Add(prefix);
                if(p==null)address.Inlines.Add(new Run("开发环境地址"));
                else if(String.IsNullOrWhiteSpace(url))address.Inlines.Add(new Run("—"));
                else
                {
                    var link=new Hyperlink(new Run(url)){Foreground=Ink("#0969BD"),ToolTip=url,TextDecorations=null};
                    link.Click+=(s,e)=>{
                        e.Handled=true;
                        try{OpenHttp(url);}catch(Exception ex){ReportError("无法打开开发环境",ex);}
                    };
                    address.Inlines.Add(link);
                }
                line.Children.Add(address);
                // 窄窗口中把地址换到同一项目的第二行，给命令和分支留出足够的宽度。
                Action<bool> layout=compact=>{
                    addressColumn.Width=compact?new GridLength(0):new GridLength(1.65,GridUnitType.Star);
                    Grid.SetColumn(address,compact?0:4);Grid.SetColumnSpan(address,compact?6:1);
                    Grid.SetRow(address,compact?1:0);
                    prefix.Text=compact?"开发环境地址  ":"";
                    address.Visibility=compact && p==null?Visibility.Collapsed:Visibility.Visible;
                    address.TextWrapping=overview || compact?TextWrapping.Wrap:TextWrapping.NoWrap;
                    address.TextTrimming=TextTrimming.CharacterEllipsis;
                    address.Margin=new Thickness(9,compact?0:5,9,compact?9:5);
                };
                layout(rows.ActualWidth<730);
                line.SizeChanged+=(s,e)=>{if(e.WidthChanged && (e.NewSize.Width<730)!=(addressColumn.Width.Value==0))layout(e.NewSize.Width<730);};
                if(p!=null && !overview)
                {
                    var actions=new StackPanel{Orientation=Orientation.Horizontal};
                    actions.Children.Add(RowAction("编辑预设",()=>EditPreset(p),hover:line));
                    actions.Children.Add(RowAction("删除预设",()=>DeletePreset(p),hover:line));
                    Grid.SetColumn(actions,5);line.Children.Add(actions);
                }
                if(p!=null)
                {
                    line.MouseEnter+=(s,e)=>line.Background=Ink("#F6FAFF");
                    line.MouseLeave+=(s,e)=>line.Background=System.Windows.Media.Brushes.Transparent;
                }
                var container=p==null?header:rows;
                container.Children.Add(new Border{Tag=p,Background=Ink(p==null?"#F2F6FB":"#FFFFFF"),CornerRadius=new CornerRadius(p==null?6:0),
                    BorderBrush=Ink("#E3E8EF"),BorderThickness=new Thickness(0,0,0,p==null?0:1),Child=line});
            }
        }
        async void OpenPresets(string scope)
        {
            ClosePresets();
            if(!String.IsNullOrEmpty(scope) && scope!="|")presetScope=scope;
            RestoreDevelopmentStatuses();
            if(presetScope==null)return;
            int seq=formVersion;
            var api=PresetClient();
            developmentStatusPicker.Page(api!=null && api==client? tickets.Select(t=>new FilterOption(t.StatusId,t.Status)):Enumerable.Empty<FilterOption>());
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
