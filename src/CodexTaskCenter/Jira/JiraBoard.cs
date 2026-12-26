using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        sealed class Project
        {
            public string Path {get;set;}
            public string Name {get;set;}
        }
        public readonly UserControl Root;
        public bool Busy { get; private set; }
        bool Listing {get{return UI<Border>("PageLoading").Visibility==Visibility.Visible;}}
        readonly WorkspaceBook book;
        readonly ComboBox repo,basis;
        readonly Preferences prefs;
        readonly string prefsFile;
        readonly Panel shell;
        readonly List<Ticket> tickets=new List<Ticket>();
        readonly Dictionary<string,Ticket> details=new Dictionary<string,Ticket>();
        readonly Dictionary<string,ChatView> chats=new Dictionary<string,ChatView>();
        readonly Dictionary<string,string> branches=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        JiraClient client;
        Ticket selected;
        Workspace workspace;
        ChatView current;
        internal int Online {get{return sessions.Count;}}
        internal ChatView ActiveChat {get{return current;}}
        List<Entry> latest=new List<Entry>();
        string module="Chats",chosen="",signature="",actualBranch="",jiraKey="";
        bool changing,closed,settings;
        int version,branchVersion;
        GridLength savedSplit=new GridLength(55,GridUnitType.Star);
        string Repo {get{return repo.SelectedItem==null ? "" : ((Project)repo.SelectedItem).Path;}}
        T UI<T>(string name) where T:class {return (T)Root.FindName(name);}
        Button Btn(string name){return UI<Button>(name);}
        TextBlock Label(string name){return UI<TextBlock>(name);}
        RichTextBox Body {get{return UI<RichTextBox>("Body");}}
        TextBox Box(string name){return UI<TextBox>(name);}
        CheckBox Flag(string name){return UI<CheckBox>(name);}
        void Show(string id,bool show){UI<FrameworkElement>(id).Visibility=show?Visibility.Visible:Visibility.Collapsed;}
        static string Pretty(string reference){return String.IsNullOrEmpty(reference)?"本地文件夹":reference.StartsWith("refs/heads/")?reference.Substring(11):reference.Substring(5);}
        bool Ask(string message,string title){return InlinePrompt.Ask(title,message);}
        void Fail(Exception ex)
        {
            if(!ex.Data.Contains("Notified"))ReportError("操作失败",ex);
        }
        void Job(string id,Func<Task> job)
        {
            Btn(id).Click+=async(s,e)=>await RunAction(job,id);
        }
        async Task RunAction(Func<Task> job,string id=null)
        {
            if(Busy || closed)return;
            Busy=true;
            var trigger=id=="Reload" || id=="BasicSearch" || id=="ClearFilter"?Btn(id):null;
            if(trigger!=null)trigger.IsEnabled=false;
            string message=id=="Create"?"正在创建独立工作区":id=="Switch"?"正在切换工作区":
                id=="Send" || id=="Folder"?"正在检查工作区":id=="SaveChanges"?"正在保存筛选器":
                id=="SetDefault"?"正在保存项目预设":null;
            using(message==null?null:Track(message))
            try {await job();}
            catch(OperationCanceledException){}
            catch(Exception ex){Fail(ex);}
            finally {Busy=false;if(trigger!=null)trigger.IsEnabled=true;}
        }
        public JiraBoard(string file=null,Panel owner=null)
        {
            shell=owner;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("JiraBoard.xaml"))
                Root=(UserControl)XamlReader.Load(stream);
            book=new WorkspaceBook(file??Path.Combine(Store.SettingsDir,"workspaces.json"));
            prefsFile=file==null ? Path.Combine(Store.SettingsDir,"preferences.json") : file+".settings";
            prefs=owner==null ? new Preferences() : owner.Options;
            repo=UI<ComboBox>("Repo");
            basis=UI<ComboBox>("Base");
            Root.ToolTipOpening+=(s,e)=>{
                var label=e.OriginalSource as TextBlock;
                if(label!=null && label.Name=="SummaryText" && FitsLabel(label))e.Handled=true;
            };
            SetupErrors();SetupArchives();
            SetupPlanner();
            SetupIssueLayout();
            SetupPresets();
            SetupDelivery();
            SetupJira();
            InitSettings();
            foreach(var projectBox in new[]{repo,Repositories})
                new SearchPicker(projectBox,x=>((Project)x).Name+" "+((Project)x).Path);
            foreach(string id in new[]{"Base","PresetBase","JiraCode","FilterList","PriorityInput","PickFilter"})
                new SearchPicker(UI<ComboBox>(id));
            new SearchPicker(People,null,true);
            Btn("New").Click+=(s,e)=>NewChat();
            Btn("Chats").Click+=(s,e)=>Module("Chats");
            Btn("Local").Click+=(s,e)=>Module("Local");
            Btn("Mine").Click+=(s,e)=>Jira();
            Btn("Back").Click+=(s,e)=>Settings(false);
            Btn("Settings").Click+=(s,e)=>Settings(true);
            Job("Connect",Login);
            Job("Reload",Reload);
            Box("Search").TextChanged+=(s,e)=>{Show("SearchHint",Box("Search").Text.Length==0);Rebuild();};
            Job("Browse",async()=>{
                using(var picker=new Forms.FolderBrowserDialog{Description="选择项目文件夹",SelectedPath=Repo})
                {
                    if(picker.ShowDialog()!=Forms.DialogResult.OK)return;
                    var root=Path.GetFullPath(picker.SelectedPath);
                    AddProject(root,null);
                    if(!prefs.Projects.Contains(root))prefs.Projects.Add(root);
                    prefs.Save(prefsFile);
                    SelectProject(root);
                    BindFolder(root);await Task.CompletedTask;
                }
            });
            repo.SelectionChanged+=(s,e)=>{if(!changing){LoadBranches();BindFolder(Repo);}};
            basis.SelectionChanged+=(s,e)=>{if(!changing && basis.SelectedItem!=null)branches[Repo]=(string)basis.SelectedItem;};
            Btn("LoadBranches").Click+=(s,e)=>LoadBranches();
            Job("Switch",Switch);
            Job("Create",Create);
            Btn("Delete").Click+=async(s,e)=>await RemoveLocal(workspace);
            Job("Folder",async()=>{
                var w=workspace;
                await Task.Run(()=>Worktrees.Verify(w));
                Process.Start(new ProcessStartInfo(w.Folder){UseShellExecute=true});
            });
            Job("VerifyAi",()=>{VerifyIssue();return Task.CompletedTask;});
            Job("Accept",()=>{
                if(IsRunning(workspace))throw new InvalidOperationException("该工作区仍有会话执行中。");
                var review=ReviewFor(workspace.Match,workspace.ThreadId);
                if(review!=null && review.Matches(workspace.ThreadId,workspace.TurnId))
                    CompleteReview(workspace.Match,review);
                else
                {
                    workspace.Accepted=!workspace.Accepted;book.Save();
                    if(workspace.Scope!="local"){workspace.AwaitDeployment=workspace.Accepted;book.Save();}
                }
                Rebuild();UpdateActions();
                return Task.CompletedTask;
            });
            Job("Send",Send);
            foreach(var path in prefs.Projects) AddProject(path,null);
            foreach(var w in book.All) AddProject(w.Repository,null);

            if(repo.Items.Count>0)SelectProject(prefs.Repository);
            Module("Chats");
            NewChat();
            if(file==null){OpenPlans();Root.Dispatcher.BeginInvoke(new Action(LoadProjects));}
        }
        public void Dispose()
        {
            foreach(var operation in activeOperations.ToArray())operation.Dispose();
            toastTimer.Stop();failures.Clear();lastFailure=null;
            ClosePickers();
            sessions.Clear();closed=true;version++;branchVersion++;client=null;tickets.Clear();details.Clear();
            UI<PasswordBox>("Password").Clear();
            foreach(var c in chats.Values.Distinct())c.Dispose();
            chats.Clear();
        }
        void InitSettings()
        {
            SetupAccounts();
            DisplayTreeRoot();
            Btn("DefaultRoot").Click+=(s,e)=>SetTreeRoot(null);
            Btn("PickRoot").Click+=(s,e)=>{
                using(var picker=new Forms.FolderBrowserDialog{Description="选择新建 worktree 的存放目录",SelectedPath=prefs.WorktreeRoot??""})
                    if(picker.ShowDialog()==Forms.DialogResult.OK)SetTreeRoot(picker.SelectedPath);
            };
            UI<ComboBox>("CloseMode").SelectedIndex=prefs.ExitOnClose?1:0;
            Flag("Notify").IsChecked=shell==null || shell.Notify;
            UI<ComboBox>("MinimizeMode").SelectedIndex=prefs.MinimizeToTaskbar?1:0;
            UI<ComboBox>("MinimizeMode").SelectionChanged+=(s,e)=>ApplySettings();
            UI<ComboBox>("CloseMode").SelectionChanged+=(s,e)=>ApplySettings();
            Flag("Notify").Click+=(s,e)=>ApplySettings();
            Account();
        }
        void DisplayTreeRoot()
        {
            var label=Label("TreePath");
            label.Text=String.IsNullOrWhiteSpace(prefs.WorktreeRoot)?"默认 · 基准项目同级的 CodexWorktrees":prefs.WorktreeRoot;
            label.ToolTip=label.Text;Btn("DefaultRoot").IsEnabled=!String.IsNullOrWhiteSpace(prefs.WorktreeRoot);
        }
        void SetTreeRoot(string path)
        {
            string previous=prefs.WorktreeRoot;
            try
            {
                if(path!=null)path=Worktrees.ValidateRoot(path,Repo);
                prefs.WorktreeRoot=path;prefs.Save(prefsFile);
                DisplayTreeRoot();
            }
            catch(Exception ex){prefs.WorktreeRoot=previous;Fail(ex);}
        }
        void ApplySettings()
        {
            if(!settings || closed)return;
            bool previousMinimize=prefs.MinimizeToTaskbar,previousExit=prefs.ExitOnClose;
            try
            {
                prefs.MinimizeToTaskbar=UI<ComboBox>("MinimizeMode").SelectedIndex==1;
                prefs.ExitOnClose=UI<ComboBox>("CloseMode").SelectedIndex==1;
                prefs.Save(prefsFile);
                if(shell!=null)shell.Configure(Flag("Notify").IsChecked==true);
            }
            catch(Exception ex)
            {
                prefs.MinimizeToTaskbar=previousMinimize;prefs.ExitOnClose=previousExit;
                settings=false;
                UI<ComboBox>("MinimizeMode").SelectedIndex=previousMinimize?1:0;
                UI<ComboBox>("CloseMode").SelectedIndex=previousExit?1:0;
                Flag("Notify").IsChecked=shell==null || shell.Notify;
                settings=true;Fail(ex);
            }
        }
        public void Settings(bool visible)
        {
            CloseArchives();
            if(visible && shell!=null && !settings)
            {
                Flag("Notify").IsChecked=shell.Notify;
                UI<ComboBox>("MinimizeMode").SelectedIndex=prefs.MinimizeToTaskbar?1:0;
                UI<ComboBox>("CloseMode").SelectedIndex=prefs.ExitOnClose?1:0;
            }
            Show("PlanHome",false);Btn("Planner").Background=Brushes.Transparent;
            ClosePresets();settings=visible;
            Show("General",true);Label("PageHeading").Text="设置";
            Show("Results",false);Show("PresetBox",false);
            Show("Preferences",visible);Show("Work",!visible);
            if(visible)
            {
                UI<ScrollViewer>("Preferences").ScrollToTop();
                FillAccounts(DefaultProfile());
            }
        }
        public void Jira()
        {
            bool keepIssue=selected!=null && client!=null && UI<DockPanel>("Results").Visibility!=Visibility.Visible && current!=null && current.ThreadId!=null;
            if(keepIssue)chosen=current.ThreadId;
            Module("Mine");
            if(keepIssue)
            {
                foreach(var group in UI<StackPanel>("JiraThreads").Children.OfType<Expander>())
                {
                    var row=((StackPanel)group.Content).Children.OfType<Button>().FirstOrDefault(b=>b.BorderThickness.Left>0);
                    if(row==null)continue;
                    group.IsExpanded=true;
                    row.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>row.BringIntoView()));
                    break;
                }
                return;
            }
            if(client==null && prefs.AutoLogin && !String.IsNullOrEmpty(prefs.Secret)){ActivateDefault();return;}
            TableView();
        }
        bool freshIssueChat;
        Workspace For(Ticket t,Entry requested)
        {
            var works=book.All.Where(w=>w.Scope==client.Scope && w.Key==t.Key && (!w.Removed || w.AutoReleased));
            if(requested!=null && prefs.Archived(requested.Id))return null;
            if(requested!=null)return works.LastOrDefault(w=>w.ThreadId==requested.Id ||
                String.IsNullOrEmpty(w.ThreadId) && !w.Removed && w.Contains(requested.DirectoryPath));
            works=works.Where(w=>!prefs.Archived(w.ThreadId));
            var review=ReviewFor(IssueId(t.Key),null);
            if(review!=null && review.Pending)
                return works.LastOrDefault(w=>w.ThreadId==review.Thread);
            return works.LastOrDefault(w=>!w.Removed);
        }
        bool Active {get{return workspace!=null && !workspace.Removed;}}
        bool IsRunning(Workspace w)
        {
            return w!=null && (ChatView.InUse(w) || latest.Any(x=>(x.Status=="inProgress" || x.Request!=null) &&
                (w.Contains(x.DirectoryPath) || !String.IsNullOrEmpty(w.ThreadId) && x.Id==w.ThreadId)));
        }
        void Counts()
        {
            var scope=book.All.Where(w=>module!="Mine" || (client!=null && w.Scope==client.Scope)).ToList();
            var visible=ScopedEntries().ToList();
            Label("Counts0").Text="筛选结果  "+(client==null?"—":total.ToString());
            if(module=="Mine" && client!=null)
            {
                var phases=prefs.IssueReviews.Keys.Concat(liveIssues.Keys).Where(k=>k.StartsWith(client.Scope+"|",StringComparison.Ordinal)).Distinct().Select(ProgressLabel).ToList();
                Label("Counts1").Text="AI 处理中  "+phases.Count(x=>x=="处理中");
                Label("Counts2").Text="待验证  "+phases.Count(x=>x=="待验证")+"   /   待回复  "+phases.Count(x=>x=="待回复");
                Label("Counts3").Text="待部署  "+phases.Count(x=>x=="待部署")+"   /   待线上验证  "+phases.Count(x=>x=="待线上验证")+"   /   已完成  "+phases.Count(x=>x=="已完成")+"   /   工作区  "+scope.Count(w=>!w.Removed);
                return;
            }
            Label("Counts1").Text="AI 执行中  "+(module=="Mine"?visible.Count(e=>e.Status=="inProgress"):scope.Count(w=>!w.Removed && IsRunning(w)));
            Label("Counts2").Text="待验证  "+scope.Count(w=>w.LastState=="待验收" && !w.Accepted)+"   /   待回复  "+(module=="Mine"?visible.Count(e=>e.Request!=null):scope.Count(w=>w.State=="待回复"));
            Label("Counts3").Text="待部署  "+scope.Count(w=>w.AwaitDeployment)+"   /   待线上验证  "+scope.Count(w=>w.AwaitOnline)+"   /   已完成  "+scope.Count(w=>w.Accepted && !w.AwaitDeployment && !w.AwaitOnline)+"   /   工作区  "+scope.Count(w=>!w.Removed);
        }

        static SolidColorBrush Ink(string hex){return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));}
        void Module(string name)
        {
            module=name;Settings(false);
            foreach(string id in new[]{"Chats","Mine","Local"})
                Btn(id).Tag=id==name?"Active":null;
            Show("JiraTools",name=="Mine");Show("Metrics",name!="Chats");
            Box("Search").Clear();Rebuild();
        }
        void Caption(StackPanel box,string text,string color)
        {
            box.Children.Add(new TextBlock {Text=text,FontSize=12,FontWeight=FontWeights.Bold,Foreground=Ink(color),Margin=new Thickness(5,9,0,5)});
        }
        bool Matches(string text){return text.IndexOf(Box("Search").Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0;}
        void Link(StackPanel target,string key,string title,string line,Action action,bool jira=false,Entry conversation=null)
        {
            var body=new StackPanel();
            var header=new DockPanel();
            if(jira)header.Children.Add(new Border{Background=Ink("#E3EEFF"),CornerRadius=new CornerRadius(4),
                Padding=new Thickness(5,1,5,2),Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,
                Child=new TextBlock{Text="Jira",FontSize=11,Foreground=Ink("#0956C3"),FontWeight=FontWeights.SemiBold}});
            header.Children.Add(new TextBlock{Text=title,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold,Foreground=Ink("#152C43")});
            body.Children.Add(header);
            if(!String.IsNullOrEmpty(line))
            {
                var meta=new DockPanel{Margin=new Thickness(0,3,0,0)};
                meta.Children.Add(new TextBlock{Text=line,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=11,FontWeight=FontWeights.Normal,Foreground=Ink("#546C82")});
                body.Children.Add(meta);
            }
            if(conversation!=null && conversation.SourceLabel!=null)
            {
                var origin=new Border{Margin=new Thickness(5,0,0,0),CornerRadius=new CornerRadius(4),Padding=new Thickness(4,1,4,1),VerticalAlignment=VerticalAlignment.Center,
                    Background=Ink(conversation.FromChatGPT?"#DEF3ED":"#EBEFF5"),
                    Child=new TextBlock{Text=conversation.SourceLabel,FontSize=10.5,Foreground=Ink(conversation.FromChatGPT?"#136B56":"#4A607A")}};
                DockPanel.SetDock(origin,Dock.Right);
                header.Children.Insert(header.Children.Count-1,origin);
            }
            bool highlighted=chosen==key || module=="Local" && workspace!=null && workspace.Tag==key;
            var b=new Button {Content=body,BorderBrush=Ink("#0067C0"),BorderThickness=new Thickness(highlighted?3:0,0,0,0),Background=highlighted?Ink("#DCEBFA"):Brushes.Transparent,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(7,6,7,6),ToolTip=title+"\n"+line,Margin=new Thickness(0,1,2,1)};
            if(conversation!=null)ArchiveMenu(b,conversation);
            b.Click+=(s,e)=>{if(!Busy || Listing)try{action();}catch(Exception ex){Fail(ex);}};
            target.Children.Add(b);
        }
        readonly HashSet<string> foldedStates=new HashSet<string>();
        void GroupRows(StackPanel box,IEnumerable<Entry> list,string name,string ink)
        {
            var entries=list.Where(e=>Matches(e.Project+" "+IssueTitle(e)+" "+e.Title)).ToList();
            if(entries.Count==0)return;
            string id=module+"|"+name;
            var rows=new StackPanel();
            var section=new Expander{Style=(Style)Root.FindResource("part"),Margin=new Thickness(2,5,0,0),
                Header=new TextBlock{Text=name+"   "+entries.Count,FontSize=12,FontWeight=FontWeights.SemiBold,Foreground=Ink(ink)},
                Content=rows,IsExpanded=!foldedStates.Contains(id) || Box("Search").Text.Trim().Length>0};
            section.Collapsed+=(s,e)=>foldedStates.Add(id);
            section.Expanded+=(s,e)=>foldedStates.Remove(id);
            box.Children.Add(section);
            foreach(var item in entries)
                Link(rows,item.Id,IssueTitle(item),Origin(item)+item.Project+"   ·   "+(module=="Mine"?JiraConversationLabel(item):item.Label(Store.Now)),()=>OpenEntry(item,true),LinkedIssue(item)!=null,item);
        }
        string IssueTitle(Entry item)
        {
            var link=LinkedIssue(item);
            if(link==null)return item.Title;
            var t=client!=null && client.Scope==link.Scope?tickets.FirstOrDefault(x=>x.Key==link.Key):null;
            string name=t!=null?t.Summary:link.Summary;
            return link.Key+"  "+(String.IsNullOrWhiteSpace(name)?"工单会话":name);
        }
        IssueLink LinkedIssue(Entry entry)
        {
            IssueLink link;
            if(entry.Id!=null && prefs.IssueChats.TryGetValue(entry.Id,out link) && link!=null && JiraClient.ValidKey(link.Key))return link;
            var owner=book.All.LastOrDefault(w=>w.Scope!="local" && (w.ThreadId==entry.Id || String.IsNullOrEmpty(w.ThreadId) && w.Contains(entry.DirectoryPath)));
            if(owner!=null)return new IssueLink{Scope=owner.Scope,Key=owner.Key,Summary=owner.Summary};
            if(entry.Issue!=null && entry.Issue.Scope==null && client!=null &&
                tickets.Concat(details.Values).Any(t=>t.Key==entry.Issue.Key && t.Summary==entry.Issue.Summary))
                return new IssueLink{Scope=client.Scope,Key=entry.Issue.Key,Summary=entry.Issue.Summary};
            return entry.Issue;
        }
        IEnumerable<Entry> ScopedEntries()
        {
            if(module=="Mine")return latest.Where(e=>{
                var link=LinkedIssue(e);
                return client!=null && link!=null && link.Scope==client.Scope;
            });
            if(module=="Local")return latest.Where(e=>book.All.Any(w=>!w.Removed && w.Contains(e.DirectoryPath)));
            return latest;
        }
        void Rebuild()
        {
            RefreshProgress();
            RefreshPlans();
            var top=UI<StackPanel>("Priority");
            var plain=UI<StackPanel>("Issues");
            var jiraChats=UI<StackPanel>("JiraThreads");

            bool jira=module=="Mine";
            top.Children.Clear();plain.Children.Clear();jiraChats.Children.Clear();
            Show("JiraThreads",jira);
            var items=plain;
            var visible=ScopedEntries().ToList();
            if(module!="Local")
            {
                var grouped=jira?jiraChats:top;
                var sorted=visible.OrderByDescending(e=>e.Updated).ToList();
                long now=Store.Now;
                GroupRows(grouped,sorted.Where(e=>e.Category(now)==Group.Running),"正在处理","#007763");
                GroupRows(grouped,sorted.Where(e=>e.Category(now)==Group.Verify),jira?"待本地验证":"待验证","#6350AC");
                GroupRows(grouped,sorted.Where(e=>e.Category(now)==Group.Deploy),"待部署","#11699D");
                GroupRows(grouped,sorted.Where(e=>e.Category(now)==Group.Online),"待线上验证","#0D7586");
                GroupRows(grouped,sorted.Where(e=>e.Unread && e.Category(now)==Group.Done),"已完成 · 未确认","#205AAB");
                GroupRows(grouped,sorted.Where(e=>e.Category(now)==Group.Review),"需要你处理","#995617");
                GroupRows(grouped,sorted.Where(e=>!e.Unread && e.Category(now)==Group.Done),"已完成","#50677C");
            }
            if(jira)
            {
                if(jiraChats.Children.Count==0)Caption(jiraChats,"暂无匹配的会话","#778293");

            }
            else if(module=="Local")
            {
                foreach(var w in book.All.AsEnumerable().Reverse().Where(w=>!w.Removed && Matches(w.Key+" "+w.Branch+" "+w.Repository+" "+w.BaseRef)))
                    Link(items,w.Tag,w.Key+"  "+Pretty(w.BaseRef),ProfileName(w.Scope)+" · "+Path.GetFileName(w.Repository)+" · "+w.State+(String.IsNullOrEmpty(w.Retained)?"":" · "+w.Retained),()=>OpenWorkspace(w,null,true));
            }
            else
            {
                foreach(var pair in chats.Where(x=>x.Key.StartsWith("new:") && !x.Value.HasSession && x.Value.Draft.Length>0).ToList())
                {
                    var v=pair.Value;
                    if(Matches(v.Draft))Link(items,pair.Key,v.Draft.Split('\n')[0],"本机草稿",()=>{if(current==v && ChatVisible)return;Reset();chosen=pair.Key;Mount(v);Rebuild();});
                }
            }
            if(!jira && items.Children.Count==0 && top.Children.Count==0)Caption(items,module=="Local"?"尚无独立工作区":"暂无匹配的会话","#61768C");
            Label("ListInfo").Text="执行 "+visible.Count(x=>x.Category(Store.Now)==Group.Running)+"    未确认 "+visible.Count(x=>x.Unread && !x.PendingVerification)+"    工作区 "+book.All.Count(w=>!w.Removed && (module!="Mine" || (client!=null && w.Scope==client.Scope)));
            Counts();
        }
        public void Sync(List<Entry> data)
        {
            latest=data.Where(e=>!prefs.Archived(e.Id) || e.Status=="inProgress").ToList();
            RefreshRemoval();
            if(Busy || closed)return;
            if(Planning && (planTab=="PlanDay" || planTab=="PlanWeek"))SyncPlanAssignees();
            bool dirty=false;
            foreach(var w in book.All)dirty|=w.Update(latest);
            if(dirty)try{book.Save();}catch(Exception ex){Fail(ex);}
            string key=String.Join("|",data.Select(x=>x.Id+x.Title+x.Status+x.Unread+x.Request+x.Project+x.Turn+x.Category(Store.Now)));
            if(key!=signature || dirty){signature=key;Rebuild();UpdateActions();}
            else if(planToday!=DateTime.Today)RefreshPlans();
        }
        void Reset(bool navigating=false)
        {
            if(!navigating)issueBack.Clear();
            Show("PreviousIssue",false);Show("IssueLinks",false);
            ClosePickers();CloseEditor();Label("Trail").Text="工作区";Label("Trail").ToolTip=null;
            UI<Expander>("Description").Header="目录和分支";
            version++;selected=null;workspace=null;freshIssueChat=false;chosen="";
            Settings(false);Layout(false);
            Show("Metrics",module!="Chats");
            UpdateActions();
        }
        void Mount(ChatView chat)
        {
            current=chat;
            BindPlanReview();
            UI<ContentControl>("ChatHost").Content=chat==null?null:chat.Root;
        }
        string Identity(Workspace w){return w.Scope=="local"?"work:"+w.Tag:"jira:"+w.Scope+":"+w.Key+":"+w.Tag;}
        ChatView FindChat(string key,Entry entry,Workspace w,string folder)
        {
            ChatView view=null;
            if(entry!=null)view=chats.Values.FirstOrDefault(x=>x.ThreadId==entry.Id);
            if(view==null && (!chats.TryGetValue(key,out view) || (entry!=null && view.ThreadId!=entry.Id)))
            {
                view=new ChatView(entry,w,"",folder,prefs,()=>prefs.Save(prefsFile));
                view.ErrorHandler=ReportError;
                view.ResultHandler=(message,info)=>ReportResult(message,info);
                view.ForkOpened=OpenFork;
                view.UsageChanged=RefreshRemoval;view.ArchiveRequest=ArchiveView;view.RefreshArchiveButton();
                BindIssueLauncher(view);
                view.CollapseIssue=()=>{if(current==view && selected!=null)Layout(true,true);};
                chats[key]=view;
            }
            if(entry!=null && prefs.Archived(entry.Id))ShowArchived(view,prefs.Archives[entry.Id]);
            else if(entry==null || w!=null)view.PrepareWorkspace=PrepareForSend;
            return view;
        }
        public void NewChat()
        {
            Reset();Module("Chats");
            chosen="new:"+Guid.NewGuid().ToString("N");
            string root=Repo;
            if(String.IsNullOrEmpty(root) || !Directory.Exists(root))root=null;
            Mount(FindChat(chosen,null,null,root));
            Rebuild();
        }
        void ShowThread(Entry e)
        {
            chosen=e.Id;
            var existing=chats.Values.FirstOrDefault(v=>v.ThreadId==e.Id);
            var view=existing??FindChat("thread:"+e.Id,e,null,null);
            if(prefs.Archived(e.Id))ShowArchived(view,prefs.Archives[e.Id]);
            Mount(view);
            Rebuild();
        }
        bool InWorkbench {get{return UI<DockPanel>("Work").Visibility==Visibility.Visible;}}
        bool ChatVisible
        {
            get
            {
                var host=UI<ContentControl>("ChatHost");
                return current!=null && InWorkbench && host.Visibility==Visibility.Visible && host.Content==current.Root;
            }
        }
        public async void OpenEntry(Entry e,bool keepTab=false)
        {
            if(keepTab && ChatVisible && current.ThreadId==e.Id)return;
            if(prefs.Archived(e.Id) && e.Status!="inProgress"){OpenArchived(prefs.Archives[e.Id]);return;}
            var link=LinkedIssue(e);
            if(link!=null && (String.IsNullOrWhiteSpace(link.Scope) || !JiraClient.ValidKey(link.Key)))
            {
                ReportError("无法打开 Jira 会话",new InvalidOperationException("Jira 会话关联不完整，缺少有效的账号标识或工单编号。"));
                return;
            }
            if(link!=null && (client==null || client.Scope!=link.Scope) &&
                (sessions.ContainsKey(link.Scope) || prefs.Accounts.Any(p=>Scope(p)==link.Scope && !String.IsNullOrEmpty(p.Secret))))
            {
                if(Busy)return;
                await Activate(link.Scope);
                if(closed)return;
            }
            var w=book.All.LastOrDefault(x=>(!x.Removed || x.AutoReleased) &&
                (link==null?x.Scope=="local":x.Scope==link.Scope && x.Key==link.Key) &&
                (x.Scope=="local" || String.IsNullOrEmpty(x.ThreadId)?x.Contains(e.DirectoryPath):x.ThreadId==e.Id));
            if(w!=null){OpenWorkspace(w,e,keepTab);return;}
            if(client!=null)
            {
                var linked=link;
                if(linked!=null && linked.Scope==client.Scope)
                {
                    OpenTicket(tickets.FirstOrDefault(t=>t.Key==linked.Key)??new Ticket{Key=linked.Key,Project=linked.Key.Split('-')[0],Summary=e.Title},e,null,keepTab);
                    return;
                }
                var ticket=tickets.FirstOrDefault(t=>chats.Any(c=>c.Value.ThreadId==e.Id && c.Key.StartsWith("jira:"+client.Scope+":"+t.Key+":")));
                if(ticket!=null){OpenTicket(ticket,e,null,keepTab);return;}
            }
            Reset();Module("Chats");
            if(repo.Items.Cast<Project>().Any(x=>x.Path.Equals(e.DirectoryPath,StringComparison.OrdinalIgnoreCase)))SelectProject(e.DirectoryPath);
            ShowThread(e);
        }
        void OpenWorkspace(Workspace w,Entry e,bool keepTab=false)
        {
            if(keepTab && ChatVisible && workspace==w && (e==null || current.ThreadId==e.Id))return;
            var t=client!=null && w.Scope==client.Scope ? tickets.FirstOrDefault(x=>x.Key==w.Key)??new Ticket{Key=w.Key,Project=w.Key.Split('-')[0],Summary=w.Summary??w.Key} : null;
            if(t!=null){OpenTicket(t,e,w,keepTab);return;}
            Reset();workspace=w;Module(keepTab?module:"Local");Layout(true);
            chosen=module=="Chats" && e!=null?e.Id:w.Tag;
            Label("Title").Text=w.Key;
            Label("Meta").Text=w.State+"   ·   "+Path.GetFileName(w.Repository);
            JiraRich.Message(Body,"任务分支\n"+w.Branch+"\n\n基准分支\n"+w.BaseRef+"\n\n起点\n"+w.Revision+"\n\n工作目录\n"+w.Folder);
            SelectProject(w.Repository,Pretty(w.BaseRef));UpdateActions();
            MountWork(w,null,e);
            Rebuild();
        }
        void MountWork(Workspace w,Ticket ticket,Entry requested)
        {
            string key=w!=null ? Identity(w) : "jira:"+client.Scope+":"+ticket.Key+":question";
            var candidate=requested;
            if(w!=null && candidate==null && !String.IsNullOrEmpty(w.ThreadId) && (w.Scope!="local" || latest.Any(e=>e.Id==w.ThreadId && e.Owned)))
                candidate=WorkspaceEntry(w);
            if(w==null && ticket!=null && candidate==null && !freshIssueChat)
            {
                var review=ReviewFor(IssueId(ticket.Key),null);
                candidate=latest.Where(e=>{
                    var match=LinkedIssue(e);
                    return match!=null && match.Scope==client.Scope && match.Key==ticket.Key &&
                        !book.All.Any(x=>x.ThreadId==e.Id || x.Contains(e.DirectoryPath));
                }).OrderByDescending(e=>review!=null && review.Pending && e.Id==review.Thread).ThenByDescending(e=>e.Start).FirstOrDefault();
            }
            if(w==null && ticket!=null && candidate==null && !freshIssueChat)
            {
                var archived=ArchivedFor(client.Scope,ticket.Key).FirstOrDefault();
                ChatView draft;
                if(archived!=null && !(chats.TryGetValue(key,out draft) && !draft.HasSession && (draft.Draft.Length>0 || draft.HasManualFiles)))candidate=archived.History();
            }
            if(freshIssueChat && w==null && candidate==null)key+=":"+Guid.NewGuid().ToString("N");
            var view=FindChat(candidate==null?key:"thread:"+candidate.Id,candidate,w,null);
            if(w!=null)chats[Identity(w)]=view;
            if(ticket!=null && client!=null && !view.Archived)
            {
                view.PrepareWorkspace=PrepareForSend;
                var link=new IssueLink{Scope=client.Scope,Key=ticket.Key,Summary=ticket.Summary};
                if(w!=null)w.Summary=ticket.Summary;
                view.LinkIssue=id=>{prefs.IssueChats[id]=link;prefs.Save(prefsFile);signature=null;};
                if(w==null && Directory.Exists(Repo))view.UseDirectory(Repo);
            }
            view.SetTicket(ticket,ticket==null?null:client);
            if(candidate!=null || freshIssueChat)chosen=candidate==null?key:candidate.Id;
            Mount(view);
        }
        async void OpenTicket(Ticket t,Entry entry,Workspace w=null,bool keepTab=false)
        {
            try{await SelectTicket(t,entry,w,false,keepTab);}catch(Exception ex){Fail(ex);}
        }
        int loadingTicketVersion=-1;
        async Task SelectTicket(Ticket t,Entry entry,Workspace specific=null,bool navigating=false,bool keepTab=false)
        {
            if(keepTab && entry!=null && chosen==entry.Id && loadingTicketVersion==version && InWorkbench)return;
            Reset(navigating);Module(keepTab?module:"Mine");selected=t;Layout(true);
            Show("PreviousIssue",issueBack.Count>0);
            Label("Trail").Text=t.Key;jiraKey=t.Key;chosen=entry==null?"jira:"+t.Key:entry.Id;workspace=specific??For(t,entry);
            ApplyPreset(t);
            Label("Title").Text=t.Key+"   "+t.Summary;
            Label("Meta").Text=t.Status;
            JiraRich.Message(Body,"");Mount(null);UpdateActions();Rebuild();
            int seq=version;
            var activeClient=client;
            var reading=new TaskNotice{Kind="detail",Scope=activeClient.Scope,Title=t.Key+" · 工单详情加载失败",Target=t.Key,Thread=entry==null?null:entry.Id};
            loadingTicketVersion=seq;
            Ticket full;
            try
            {
                if(!details.TryGetValue(t.Key,out full))
                {
                    using(Track("正在读取 "+t.Key+" 的详情"))
                        full=await Task.Run(()=>activeClient.Details(t.Key));
                    if(seq!=version || closed || client!=activeClient)return;
                    details[t.Key]=full;
                    UpdatePlanAssignees(activeClient,new[]{full});
                }
                ResolveNotice(reading);
                ShowFacts(full);
                var transitions=QuickMoves(full);
                UI<ScrollViewer>("DetailScroll").ScrollToTop();
                MountWork(workspace,full,entry);
                UpdateActions();Rebuild();
                await transitions;
            }
            catch(Exception ex)
            {
                if(closed || seq!=version)return;
                RecordFailure(reading,ErrorReason(ex));
                JiraRich.Message(Body,"未能加载工单详情。");
                var archived=entry!=null && prefs.Archived(entry.Id)?prefs.Archives[entry.Id]:ArchivedFor(activeClient.Scope,t.Key).FirstOrDefault();
                if(archived!=null && (entry==null || entry.Id==archived.Thread))MountWork(null,t,archived.History());
            }
            finally{if(loadingTicketVersion==seq)loadingTicketVersion=-1;}
        }
        void UpdateActions()
        {
            bool ready=selected!=null && details.ContainsKey(selected.Key);
            ShowReview(ready);RefreshRowPlans();
            bool frozen=current!=null && current.Archived;
            Show("ReturnResults",selected!=null && client!=null);Show("SetDefault",selected!=null);
            Show("IssueActions",ready);Show("IssueInfo",ready || Active);Show("FactsSection",ready);Show("Aside",ready);Show("ChangeBody",ready && editMode!="Description");Show("ActivityPanel",ready);
            Show("Create",!frozen && selected!=null && !Active && Worktrees.HasRepository(Repo));
            Show("Folder",Active);Show("Delete",Active);Show("Accept",Active && !ready && workspace.LastState=="待验收");
            var run=ready && client!=null?Rule(selected.Project):null;
            bool configured=run!=null && !String.IsNullOrWhiteSpace(run.RunCommand);
            Show("CopyRun",configured);Show("PrepareRun",configured && !frozen && current!=null);
            Show("Send",!frozen && Active && ready && Conversation.Desktop);
            Show("WorkDetails",Active || ready && !frozen);
            Btn("Create").IsEnabled=ready;
            bool busy=Active && (workspace.Checking || IsRunning(workspace));
            RefreshRemoval();Btn("Accept").IsEnabled=!busy;
            Btn("Accept").Content=Active && workspace.AwaitOnline?"线上验证通过":Active && workspace.Accepted?"撤销验证":"验证完成";
            Btn("Send").IsEnabled=!busy;
            var expander=UI<Expander>("WorkDetails");
            expander.Header=Active?"工作区 · "+workspace.State+"  /  操作":"创建工作区与开发操作";
            if(selected==null)expander.IsExpanded=true;
            else if(!ready)expander.IsExpanded=false;
            Label("WorkspaceLabel").Text=Active ? (workspace.Retained??"独立工作区 · "+workspace.State) : selected!=null && basis.IsEnabled?"首次发送对话时会自动创建独立工作区":"按任务需要使用独立工作区";
            Box("PathInfo").Text=Active ? Pretty(workspace.BaseRef)+" → "+workspace.Branch+"\n"+workspace.Folder : "将使用上方选择的项目。";
            if(configured)Box("PathInfo").Text+="\n运行命令   "+run.RunCommand;
        }

        void AddProject(string path,string name)
        {
            if(String.IsNullOrEmpty(path)||repo.Items.Cast<Project>().Any(p=>String.Equals(p.Path,path,StringComparison.OrdinalIgnoreCase)))return;
            repo.Items.Add(new Project{Path=path,Name=String.IsNullOrWhiteSpace(name)?Path.GetFileName(path):name});
        }
        // 恢复大窗口时界面可能早于消息循环创建，数据读取完成后总是通过所属调度器更新控件。
        void ReadBackground<T>(Func<T> read,Action<T> apply,Action<Exception> fail)
        {
            var dispatcher=Root.Dispatcher;
            Task.Run(read).ContinueWith(result=>{
                if(dispatcher.HasShutdownStarted)return;
                dispatcher.BeginInvoke(new Action(()=>{
                    if(closed)return;
                    try{apply(result.GetAwaiter().GetResult());}
                    catch(Exception ex){fail(ex);}
                }));
            },TaskScheduler.Default);
        }
        void LoadProjects()
        {
            ReadBackground(Store.Projects,roots=>{
                foreach(var pair in roots)AddProject(pair.Key,pair.Value);
                if(repo.SelectedIndex<0 && repo.Items.Count>0)SelectProject(prefs.Repository);
            },ex=>ReportError("未能读取客户端项目，可手动添加本地仓库",ex));
        }
        void SelectProject(string path,string branch=null)
        {
            if(repo.Items.Count==0)return;
            changing=true;
            repo.SelectedItem=repo.Items.Cast<Project>().FirstOrDefault(p=>String.Equals(path,p.Path,StringComparison.OrdinalIgnoreCase))??repo.Items[0];
            changing=false;
            LoadBranches(branch);
        }
        void BindFolder(string path)
        {
            if(current!=null && !current.HasSession && !Active && Directory.Exists(path))
                current.UseDirectory(path);
        }
        void FolderMode()
        {
            changing=true;basis.Items.Clear();basis.Text="";basis.IsEnabled=false;
            basis.ToolTip=null;changing=false;
            Btn("Switch").IsEnabled=Directory.Exists(Repo);
        }
        void LoadBranches(string preferred=null)
        {
            if(changing || closed)return;
            int seq=++branchVersion;
            string root=Repo;
            repo.ToolTip=root;
            actualBranch="";
            changing=true;
            allRefs.Remove(basis);basis.Items.Clear();basis.Text="";
            changing=false;
            if(selected!=null)Show("Create",!Active && Worktrees.HasRepository(root));
            if(!Worktrees.HasRepository(root)){FolderMode();return;}
            basis.IsEnabled=true;Btn("Switch").IsEnabled=false;
            ReadBackground(()=>new {Refs=Worktrees.Branches(root),Head=Worktrees.Git(root,"branch","--show-current")},result=>{
                if(seq!=branchVersion)return;
                var refs=result.Refs;
                string head=result.Head;
                actualBranch=head;
                changing=true;

                string previous;
                bool explicitRef=preferred!=null;
                if(preferred==null && branches.TryGetValue(root,out previous))preferred=previous;
                RevealPreset(basis,preferred);BranchList(basis,refs.Select(Pretty).ToArray());
                basis.SelectedItem=preferred!=null && basis.Items.Contains(preferred) ? preferred : explicitRef?null:head;
                if(explicitRef && basis.SelectedItem==null){basis.Text="";ReportResult("预设基准分支不存在，请选择新的分支。",true);}
                changing=false;
                if(refs.Length==0){FolderMode();return;}
                Btn("Switch").IsEnabled=true;
                basis.ToolTip="当前仓库分支："+head+"。选择分支后点击切换。";
            },ex=>{
                if(seq!=branchVersion)return;
                FolderMode();
            });
        }
        string Basis()
        {
            // 操作期间父控件会被禁用，不能据此把 Git 仓库误判为普通目录。
            if(Directory.Exists(Repo) && !Worktrees.HasRepository(Repo))return "";
            string name=basis.Text.Trim();
            if(String.IsNullOrEmpty(Repo) || name=="" || !basis.Items.Contains(name))throw new InvalidOperationException("请从项目和分支下拉列表中选择有效目标。");
            return name.StartsWith("remotes/",StringComparison.Ordinal)?"refs/"+name:"refs/heads/"+name;
        }
        async Task Switch()
        {
            string root=Repo,reference=Basis();
            if(reference=="")
            {
                prefs.Repository=root;prefs.Save(prefsFile);
                if(selected==null)NewChat();else BindFolder(root);
                return;
            }
            int seq=version;
            bool jira=selected!=null;
            string scope=jira ? client.Scope : "local";
            var w=book.All.LastOrDefault(x=>x.Scope==scope && (!jira || x==workspace && x.Key==selected.Key) && !x.Removed && x.Repository.Equals(root,StringComparison.OrdinalIgnoreCase) && x.BaseRef==reference);
            prefs.Repository=root;
            prefs.Save(prefsFile);
            if(w!=null)
            {
                await Task.Run(()=>Worktrees.Verify(w));
                if(closed || seq!=version || root!=Repo || reference!=Basis())return;
                if(jira)await SelectTicket(selected,null,w);else OpenWorkspace(w,null);
                return;
            }
            if(!jira && reference=="refs/heads/"+actualBranch && await Task.Run(()=>Worktrees.Git(root,"branch","--show-current"))==actualBranch)
            {
                if(closed || seq!=version || root!=Repo || reference!=Basis())return;
                string key="new:"+root+"|"+reference;
                Reset();Module("Chats");chosen=key;
                Mount(FindChat(key,null,null,root));Rebuild();
                return;
            }
            if(!closed && seq==version && root==Repo && reference==Basis())await Create();
        }
        async Task Create()
        {
            string root=Repo,reference=Basis();
            if(reference=="")throw new IOException("创建独立分支需要一个已有提交的 Git 仓库。");
            var scope=selected==null?"local":client.Scope;
            var key=selected==null?"LOCAL-"+DateTime.Now.ToString("yyyyMMddHHmmss"):selected.Key;
            int seq=version;
            var view=current;
            var issue=selected;
            Func<bool> unchanged=()=>!closed && seq==version && view==current && root==Repo && reference==Basis();
            var w=await Task.Run(()=>Worktrees.Plan(root,reference,scope,key,prefs.WorktreeRoot));
            if(!unchanged())return;
            if(!Ask("任务："+key+"\n仓库："+root+"\n远端最新基准："+w.RemoteName+"/"+w.RemoteRef.Substring(11)+"\n新分支："+w.Branch+"\n目录："+w.Folder+"\n\n在独立目录中工作，保留原工程当前分支。","创建 worktree"))return;
            if(view==null || view.IsBusy)throw new IOException("请先打开空闲的对话。");
            await Task.Run(()=>Worktrees.PlanSafety(w,false));
            if(!unchanged())return;
            await view.GitTask(w,"create");
            w.Summary=issue==null?null:issue.Summary;w.AutoManaged=true;
            book.All.Add(w);book.Save();
            bool onScreen=unchanged() && UI<FrameworkElement>("Work").IsVisible;
            if(onScreen)
            {
                if(issue==null)OpenWorkspace(w,null);
                else
                {
                    workspace=w;
                    MountWork(w,details[issue.Key],null);
                    UpdateActions();Rebuild();
                }
            }
            else ReportResult("已创建工作区 "+key);
        }
        async Task Send()
        {
            var w=workspace;
            var full=details[selected.Key];
            await Task.Run(()=>Worktrees.Verify(w));
            if(closed || workspace!=w)return;
            var editor=new TextBox{Text=full.Prompt(w.Folder,w.Branch),TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,Height=180,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            if(!InlinePrompt.Ask("交给 ChatGPT","检查敏感内容后，确认通过本机链接打开草稿。不会自动发送。",editor))return;
            string link="codex://new?path="+Uri.EscapeDataString(w.Folder);
            string prompt=editor.Text.Length>1650?null:Uri.EscapeDataString(editor.Text);
            bool copy=prompt==null || link.Length+prompt.Length>1750;
            if(copy)
            {
                if(!Ask("草稿较长，是否复制到剪贴板并打开工作区？请在新聊天中按 Ctrl+V，确认后发送。","复制长草稿"))return;
                Clipboard.SetText(editor.Text);
            }
            else link+="&prompt="+prompt;
            Process.Start(new ProcessStartInfo(link){UseShellExecute=true});
            if(copy)ReportResult("新会话中按 Ctrl+V 检查后发送。");
        }
    }
}
