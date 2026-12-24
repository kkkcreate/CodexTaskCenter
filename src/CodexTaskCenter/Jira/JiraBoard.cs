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
        void Say(string message){Label("Message").Text=message;Label("Message").ToolTip=message;Show("StatusStrip",!String.IsNullOrWhiteSpace(message));}
        static string Pretty(string reference){return String.IsNullOrEmpty(reference)?"本地文件夹":reference.StartsWith("refs/heads/")?reference.Substring(11):reference.Substring(5);}
        bool Ask(string message,string title){return InlinePrompt.Ask(title,message);}
        void Fail(Exception ex)
        {
            Say(ex.Message);
            if(!ex.Data.Contains("Notified"))
                RecordFailure(new TaskNotice{Kind="other",Title="操作失败",Scope=client==null?null:client.Scope,Target=TaskNotice.Clean(ex.Message)},ex.Message);
            if(editMode!="")Label("EditHint").Text=ex.Message;
        }
        void Job(string id,Func<Task> job)
        {
            Btn(id).Click+=async(s,e)=>await RunAction(job);
        }
        async Task RunAction(Func<Task> job)
        {
            if(Busy || closed)return;
            Busy=true;
            Root.IsEnabled=false;
            try {await job();}
            catch(Exception ex){Fail(ex);}
            finally {Busy=false;Root.IsEnabled=true;}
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
            SetupNotices(file);
            SetupPlanner();
            SetupIssueLayout();
            SetupPresets();
            SetupJira();
            InitSettings();
            foreach(var projectBox in new[]{repo,Repositories})
                new SearchPicker(projectBox,x=>((Project)x).Name+" "+((Project)x).Path);
            foreach(string id in new[]{"Base","PresetBase","JiraCode","FilterProject","FilterType","FilterStatus","FilterUser","FilterList","ProfilePick","PriorityInput"})
                new SearchPicker(UI<ComboBox>(id));
            new SearchPicker(UI<ComboBox>("PresetAccount"),x=>((KeyValuePair<string,string>)x).Value);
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
            Btn("NewIssueChat").Click+=(s,e)=>{
                if(Busy || selected==null || !details.ContainsKey(selected.Key))return;
                version++;workspace=null;freshIssueChat=true;
                Layout(true);
                MountWork(null,details[selected.Key],null);
                UpdateActions();Rebuild();
            };
            Job("VerifyAi",()=>{VerifyIssue();return Task.CompletedTask;});
            Job("Accept",()=>{
                if(IsRunning(workspace))throw new InvalidOperationException("该工作区仍有会话执行中。");
                var review=ReviewFor(workspace.Match,workspace.ThreadId);
                if(review!=null && review.Matches(workspace.ThreadId,workspace.TurnId))
                    SetVerified(workspace.Match,review,!review.Verified);
                else
                {
                    workspace.Accepted=!workspace.Accepted;book.Save();
                    if(workspace.Accepted && workspace.Scope!="local")StartRelease(workspace);
                }
                Rebuild();UpdateActions();
                Say("验收记录已保存到本机，Jira 状态未变。");
                return Task.CompletedTask;
            });
            Job("Send",Send);
            Btn("Draft").Click+=(s,e)=>{
                if(selected==null || current==null)return;
                current.HideSide();
                current.Draft="请先分析 "+selected.Key+" 的需求、影响范围和验收标准。信息不足请先向我确认。"+
                   (Active?"确认后在当前任务分支实现并测试，不要自行提交、推送或修改 Jira。":"目前先讨论方案，不要修改代码。")+"\n"+current.Draft;
            };
            foreach(var path in prefs.Projects) AddProject(path,null);
            foreach(var w in book.All) AddProject(w.Repository,null);

            if(repo.Items.Count>0)SelectProject(prefs.Repository);
            Module("Chats");
            NewChat();
            if(file==null){OpenPlans();Root.Dispatcher.BeginInvoke(new Action(LoadProjects));}
        }
        public void Dispose()
        {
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
                if(shell!=null)shell.Configure(Flag("Notify").IsChecked==true,shell.Window.Topmost);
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
            CloseNotices();
            if(visible && shell!=null && !settings)
            {
                Flag("Notify").IsChecked=shell.Notify;
                UI<ComboBox>("MinimizeMode").SelectedIndex=prefs.MinimizeToTaskbar?1:0;
                UI<ComboBox>("CloseMode").SelectedIndex=prefs.ExitOnClose?1:0;
            }
            Show("PlanHome",false);Btn("Planner").Background=Brushes.Transparent;
            ClosePresets();settings=visible;
            Show("PresetSettingsCard",visible);
            Show("General",true);Label("PageHeading").Text="设置";
            Show("Results",false);Show("PresetBox",false);
            Show("Preferences",visible);Show("Work",!visible);
            Say("");
            if(visible)
            {
                UI<ScrollViewer>("Preferences").ScrollToTop();
                FillAccounts(client==null?prefs:prefs.Accounts.FirstOrDefault(p=>p.Identity==client.Scope)??new LoginProfile{Site=client.Url,User=client.User});
            }
        }
        public void Jira()
        {
            Module("Mine");
            if(client==null && prefs.AutoLogin && !String.IsNullOrEmpty(prefs.Secret)){ActivateDefault();return;}
            TableView();
        }
        bool freshIssueChat;
        Workspace For(Ticket t,Entry requested)
        {
            var works=book.All.Where(w=>w.Scope==client.Scope && w.Key==t.Key && (!w.Removed || w.AutoReleased));
            if(requested!=null)return works.LastOrDefault(w=>w.ThreadId==requested.Id ||
                String.IsNullOrEmpty(w.ThreadId) && !w.Removed && w.Contains(requested.DirectoryPath));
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
                Label("Counts3").Text="已完成  "+phases.Count(x=>x=="已完成")+"   /   工作区  "+scope.Count(w=>!w.Removed);
                return;
            }
            Label("Counts1").Text="AI 执行中  "+(module=="Mine"?visible.Count(e=>e.Status=="inProgress"):scope.Count(w=>!w.Removed && IsRunning(w)));
            Label("Counts2").Text="待验证  "+scope.Count(w=>w.LastState=="待验收" && !w.Accepted)+"   /   待回复  "+(module=="Mine"?visible.Count(e=>e.Request!=null):scope.Count(w=>w.State=="待回复"));
            Label("Counts3").Text="已完成  "+scope.Count(w=>w.Accepted)+"   /   工作区  "+scope.Count(w=>!w.Removed);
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
        void Link(StackPanel target,string key,string title,string line,Action action,bool jira=false,Ticket issue=null,int at=-1)
        {
            var body=new StackPanel();
            var header=new DockPanel();
            if(issue!=null)header.Children.Add(new ContentControl{Content=new Choice{Name=issue.Priority},
                ContentTemplate=(DataTemplate)Root.FindResource("PriorityIcon"),Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center});
            if(jira)header.Children.Add(new Border{Background=Ink("#E3EEFF"),CornerRadius=new CornerRadius(4),
                Padding=new Thickness(5,1,5,2),Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,
                Child=new TextBlock{Text="Jira",FontSize=11,Foreground=Ink("#0956C3"),FontWeight=FontWeights.SemiBold}});
            header.Children.Add(new TextBlock{Text=title,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold,Foreground=Ink("#152C43")});
            body.Children.Add(header);
            if(!String.IsNullOrEmpty(line))
            {
                var meta=new DockPanel{Margin=new Thickness(0,3,0,0)};
                if(issue!=null)meta.Children.Add(new ContentControl{Content=issue.Status,ContentTemplate=(DataTemplate)Root.FindResource("StatusTemplate"),Margin=new Thickness(0,0,6,0)});
                meta.Children.Add(new TextBlock{Text=line,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=11,FontWeight=FontWeights.Normal,Foreground=Ink("#546C82")});
                body.Children.Add(meta);
            }
            var b=new Button {Content=body,BorderBrush=Ink("#0067C0"),BorderThickness=new Thickness(chosen==key?3:0,0,0,0),Background=chosen==key?Ink("#DCEBFA"):Brushes.Transparent,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(7,6,7,6),ToolTip=title+"\n"+(issue==null?"":issue.Priority+"  ·  "+issue.Status+"  ·  ")+line,Margin=new Thickness(0,1,2,1)};
            if(issue!=null)b.Tag=issue.Key;
            b.Click+=(s,e)=>{if(!Busy)try{action();}catch(Exception ex){Fail(ex);}};
            if(at<0)target.Children.Add(b);else target.Children.Insert(at,b);
        }
        void AddIssueLink(StackPanel items,Ticket t,int at=-1)
        {
            var progress=ProgressLabel(IssueId(t.Key));
            Link(items,"jira:"+t.Key,t.Key+"  "+t.Summary,(t.Assignee==""?"未分配":t.Assignee)+(progress=="—"?"":"  ·  AI "+progress),()=>OpenTicket(t,null),issue:t,at:at);
        }
        void UpdateIssueLink(Ticket t)
        {
            var rows=UI<StackPanel>("TicketRows");
            var old=rows.Children.OfType<Button>().FirstOrDefault(b=>b.Tag as string==t.Key);
            if(old==null)return;
            int index=rows.Children.IndexOf(old);
            rows.Children.RemoveAt(index);
            AddIssueLink(rows,t,index);
        }
        void GroupRows(StackPanel box,IEnumerable<Entry> list,string name,string ink)
        {
            var entries=list.Where(e=>Matches(e.Project+" "+IssueTitle(e))).ToList();
            if(entries.Count==0)return;
            Caption(box,name+"   "+entries.Count,ink);
            foreach(var item in entries)
                Link(box,item.Id,IssueTitle(item),Origin(item)+item.Project+"   ·   "+item.Label(Store.Now),()=>OpenEntry(item),LinkedIssue(item)!=null);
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
            var jiraTasks=UI<StackPanel>("TicketRows");
            bool jira=module=="Mine";
            top.Children.Clear();plain.Children.Clear();jiraChats.Children.Clear();jiraTasks.Children.Clear();
            Show("JiraConversations",jira);Show("JiraTasks",jira);
            var items=jira?jiraTasks:plain;
            var visible=ScopedEntries().ToList();
            if(!jira)
            {
                GroupRows(top,visible.Where(e=>e.Category(Store.Now)==Group.Running),"正在处理","#007763");
                GroupRows(top,visible.Where(e=>e.PendingVerification),"待验证","#6350AC");
                GroupRows(top,visible.Where(e=>e.Unread && e.Category(Store.Now)==Group.Done),"已完成 · 未确认","#205AAB");
                GroupRows(top,visible.Where(e=>e.Category(Store.Now)==Group.Review),"需要你处理","#995617");
            }
            if(jira)
            {
                foreach(var entry in visible.Where(e=>Matches(e.Project+" "+IssueTitle(e)+" "+e.Title))
                    .OrderBy(e=>e.Status=="inProgress"?0:e.Unread?1:2).ThenByDescending(e=>e.Updated))
                {
                    Link(jiraChats,entry.Id,IssueTitle(entry),entry.Project+"   ·   "+JiraConversationLabel(entry),()=>OpenEntry(entry),true);
                }
                Label("ChatCount").Text="Jira 会话    "+jiraChats.Children.Count;
                if(jiraChats.Children.Count==0)Caption(jiraChats,"暂无匹配的会话","#778293");
                foreach(var t in tickets.Where(t=>Matches(t.Key+" "+t.Summary+" "+t.Status+" "+t.Project+" "+t.Assignee)))
                {
                    AddIssueLink(items,t);
                }
                Label("TaskCount").Text="Jira 任务    "+items.Children.Count;
                if(client==null)Link(items,"account","登录 Jira","连接后显示工单",OpenLogin);
            }
            else if(module=="Local")
            {
                foreach(var w in book.All.AsEnumerable().Reverse().Where(w=>!w.Removed && Matches(w.Key+" "+w.Branch+" "+w.Repository+" "+w.BaseRef)))
                    Link(items,w.Tag,w.Key+"  "+Pretty(w.BaseRef),ProfileName(w.Scope)+" · "+Path.GetFileName(w.Repository)+" · "+w.State+(String.IsNullOrEmpty(w.Retained)?"":" · "+w.Retained),()=>OpenWorkspace(w,null));
            }
            else
            {
                foreach(var pair in chats.Where(x=>x.Key.StartsWith("new:") && !x.Value.HasSession && x.Value.Draft.Length>0).ToList())
                {
                    var v=pair.Value;
                    if(Matches(v.Draft))Link(items,pair.Key,v.Draft.Split('\n')[0],"本机草稿",()=>{Reset();chosen=pair.Key;Mount(v);Rebuild();});
                }
                foreach(var group in latest.Where(x=>x.Category(Store.Now)==Group.Done && !x.Unread).GroupBy(e=>e.Project))
                    GroupRows(items,group,group.Key,"#50677C");
            }
            if(items.Children.Count==0)Caption(items,module=="Mine"?"没有匹配的 Jira 任务":module=="Local"?"尚无独立工作区":"暂无其他对话","#61768C");
            Label("ListInfo").Text="执行 "+visible.Count(x=>x.Category(Store.Now)==Group.Running)+"    未确认 "+visible.Count(x=>x.Unread && !x.PendingVerification)+"    工作区 "+book.All.Count(w=>!w.Removed && (module!="Mine" || (client!=null && w.Scope==client.Scope)));
            Counts();
        }
        public void Sync(List<Entry> data)
        {
            latest=data;
            RefreshRemoval();
            if(Busy || closed)return;
            bool dirty=false;
            foreach(var w in book.All)dirty|=w.Update(data);
            if(dirty)try{book.Save();}catch(Exception ex){Fail(ex);}
            foreach(var w in book.All.Where(x=>x.Scope=="local" && x.AutoManaged && !x.Removed && x.LastState=="待验收" && x.ReviewedTurn!=x.TurnId).ToList())
            {
                var check=ReviewCompleted(w);
                if(!check.IsCompleted)dirty=true;
            }
            string key=String.Join("|",data.Select(x=>x.Id+x.Title+x.Status+x.Unread+x.Request+x.Project+x.Turn+x.Category(Store.Now)));
            if(key!=signature || dirty){signature=key;Rebuild();UpdateActions();}
            else if(planToday!=DateTime.Today)RefreshPlans();
        }
        void Reset()
        {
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
                view=new ChatView(entry,w,"",folder);
                view.UsageChanged=RefreshRemoval;
                chats[key]=view;
            }
            if(entry==null || w!=null)view.PrepareWorkspace=PrepareForSend;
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
            Say("");
        }
        void ShowThread(Entry e)
        {
            chosen=e.Id;
            var existing=chats.Values.FirstOrDefault(v=>v.ThreadId==e.Id);
            Mount(existing??FindChat("thread:"+e.Id,e,null,null));
            Rebuild();
        }
        public async void OpenEntry(Entry e)
        {
            var link=LinkedIssue(e);
            if(link!=null && (String.IsNullOrWhiteSpace(link.Scope) || !JiraClient.ValidKey(link.Key)))
            {
                Say("Jira 会话关联不完整，缺少有效的账号标识或工单编号。");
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
            if(w!=null){OpenWorkspace(w,e);return;}
            if(client!=null)
            {
                var linked=link;
                if(linked!=null && linked.Scope==client.Scope)
                {
                    OpenTicket(tickets.FirstOrDefault(t=>t.Key==linked.Key)??new Ticket{Key=linked.Key,Project=linked.Key.Split('-')[0],Summary=e.Title},e);
                    return;
                }
                var ticket=tickets.FirstOrDefault(t=>chats.Any(c=>c.Value.ThreadId==e.Id && c.Key.StartsWith("jira:"+client.Scope+":"+t.Key+":")));
                if(ticket!=null){OpenTicket(ticket,e);return;}
            }
            Reset();Module("Chats");
            if(repo.Items.Cast<Project>().Any(x=>x.Path.Equals(e.DirectoryPath,StringComparison.OrdinalIgnoreCase)))SelectProject(e.DirectoryPath);
            ShowThread(e);
            Say("");
        }
        void OpenWorkspace(Workspace w,Entry e)
        {
            var t=client!=null && w.Scope==client.Scope ? tickets.FirstOrDefault(x=>x.Key==w.Key)??new Ticket{Key=w.Key,Project=w.Key.Split('-')[0],Summary=w.Summary??w.Key} : null;
            if(t!=null){OpenTicket(t,e,w);return;}
            Reset();workspace=w;Module("Local");Layout(true);
            chosen=w.Tag;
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
                candidate=latest.FirstOrDefault(x=>x.Id==w.ThreadId) ??
                    new Entry{Id=w.ThreadId,Turn=w.TurnId,DirectoryPath=w.Folder,Title=w.Summary??w.Key,Status="completed",Owned=true};
            if(w==null && ticket!=null && candidate==null && !freshIssueChat)
            {
                var review=ReviewFor(IssueId(ticket.Key),null);
                candidate=latest.Where(e=>{
                    var match=LinkedIssue(e);
                    return match!=null && match.Scope==client.Scope && match.Key==ticket.Key &&
                        !book.All.Any(x=>x.ThreadId==e.Id || x.Contains(e.DirectoryPath));
                }).OrderByDescending(e=>review!=null && review.Pending && e.Id==review.Thread).ThenByDescending(e=>e.Start).FirstOrDefault();
            }
            if(freshIssueChat && w==null && candidate==null)key+=":"+Guid.NewGuid().ToString("N");
            var view=FindChat(candidate==null?key:"thread:"+candidate.Id,candidate,w,null);
            if(w!=null)chats[Identity(w)]=view;
            if(ticket!=null && client!=null)
            {
                view.PrepareWorkspace=PrepareForSend;
                var link=new IssueLink{Scope=client.Scope,Key=ticket.Key,Summary=ticket.Summary};
                if(w!=null)w.Summary=ticket.Summary;
                view.LinkIssue=id=>{prefs.IssueChats[id]=link;prefs.Save(prefsFile);signature=null;};
                if(w==null && Directory.Exists(Repo))view.UseDirectory(Repo);
            }
            view.SetTicket(ticket,ticket==null?null:client);
            if(requested!=null || freshIssueChat)chosen=requested==null?key:requested.Id;
            Mount(view);
        }
        async void OpenTicket(Ticket t,Entry entry,Workspace w=null)
        {
            try{await SelectTicket(t,entry,w);}catch(Exception ex){Fail(ex);}
        }
        async Task SelectTicket(Ticket t,Entry entry,Workspace specific=null)
        {
            Reset();Module("Mine");selected=t;Layout(true);
            Label("Trail").Text=t.Key;jiraKey=t.Key;chosen="jira:"+t.Key;workspace=specific??For(t,entry);
            ApplyPreset(t);
            Label("Title").Text=t.Key+"   "+t.Summary;
            Label("Meta").Text=t.Status;
            JiraRich.Message(Body,"正在读取详情…");Mount(null);UpdateActions();Rebuild();
            int seq=version;
            var activeClient=client;
            var reading=new TaskNotice{Kind="detail",Scope=activeClient.Scope,Title=t.Key+" · 工单详情加载失败",Target=t.Key,Thread=entry==null?null:entry.Id};
            Ticket full;
            try
            {
                if(!details.TryGetValue(t.Key,out full))
                {
                    full=await Task.Run(()=>activeClient.Details(t.Key));
                    if(seq!=version || closed || client!=activeClient)return;
                    details[t.Key]=full;
                }
                ResolveNotice(reading);
                ShowFacts(full);
                var transitions=QuickMoves(full);
                UI<ScrollViewer>("DetailScroll").ScrollToTop();
                MountWork(workspace,full,entry);
                UpdateActions();Rebuild();
                Say("");
                await transitions;
            }
            catch(Exception ex)
            {
                if(closed || seq!=version)return;
                RecordFailure(reading,ex.Message);
                JiraRich.Message(Body,ex.Message+" 可在通知中心重试。");Say(ex.Message);
            }
        }
        void UpdateActions()
        {
            bool ready=selected!=null && details.ContainsKey(selected.Key);
            ShowReview(ready);RefreshPlanSelection();
            Show("ReturnResults",selected!=null && client!=null);Show("SetDefault",selected!=null);
            Show("IssueActions",ready);Show("IssueInfo",ready || Active);Show("FactsSection",ready);Show("Aside",ready);Show("ChangeBody",ready && editMode!="Description");Show("ActivityPanel",ready);
            Show("WorkDetails",ready || Active);
            Show("Create",selected!=null && !Active && Worktrees.HasRepository(Repo));
            Show("Folder",Active);Show("Delete",Active);Show("Accept",Active && !ready && workspace.LastState=="待验收");
            Show("Send",Active && ready && Conversation.Desktop);Show("Draft",ready);
            Btn("Create").IsEnabled=ready;
            bool busy=Active && (workspace.Checking || IsRunning(workspace));
            RefreshRemoval();Btn("Accept").IsEnabled=!busy;
            Btn("Accept").Content=Active && workspace.Accepted?"撤销验证":"验证完成";
            Btn("Send").IsEnabled=!busy;
            var expander=UI<Expander>("WorkDetails");
            expander.Header=Active?"工作区 · "+workspace.State+"  /  操作":"创建工作区与开发操作";
            if(selected==null)expander.IsExpanded=true;
            else if(!ready)expander.IsExpanded=false;
            Label("WorkspaceLabel").Text=Active ? (workspace.Retained??"独立工作区 · "+workspace.State) : selected!=null && basis.IsEnabled?"首次发送时创建独立工作区":"按任务需要使用独立工作区";
            Box("PathInfo").Text=Active ? Pretty(workspace.BaseRef)+" → "+workspace.Branch+"\n"+workspace.Folder : "将使用上方选择的项目。";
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
            },ex=>Say("未能读取客户端项目，可点击 ＋ 添加本地仓库。"));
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
            basis.ToolTip="本地文件夹";changing=false;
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
                if(explicitRef && basis.SelectedItem==null){basis.Text="";Say("预设基准分支不存在，请选择新的分支。");}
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
            if(!basis.IsEnabled && Directory.Exists(Repo))return "";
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
            bool jira=selected!=null;
            string scope=jira ? client.Scope : "local";
            var w=book.All.LastOrDefault(x=>x.Scope==scope && (!jira || x==workspace && x.Key==selected.Key) && !x.Removed && x.Repository.Equals(root,StringComparison.OrdinalIgnoreCase) && x.BaseRef==reference);
            prefs.Repository=root;
            prefs.Save(prefsFile);
            if(w!=null)
            {
                await Task.Run(()=>Worktrees.Verify(w));
                if(jira)await SelectTicket(selected,null,w);else OpenWorkspace(w,null);
                return;
            }
            if(!jira && reference=="refs/heads/"+actualBranch && await Task.Run(()=>Worktrees.Git(root,"branch","--show-current"))==actualBranch)
            {
                string key="new:"+root+"|"+reference;
                Reset();Module("Chats");chosen=key;
                Mount(FindChat(key,null,null,root));Rebuild();
                Say("当前项目："+root+"  ·  "+actualBranch+"。其他分支会使用独立工作区。");return;
            }
            await Create();
        }
        async Task Create()
        {
            string root=Repo,reference=Basis();
            if(reference=="")throw new IOException("创建独立分支需要一个已有提交的 Git 仓库。");
            var scope=selected==null?"local":client.Scope;
            var key=selected==null?"LOCAL-"+DateTime.Now.ToString("yyyyMMddHHmmss"):selected.Key;
            var w=await Task.Run(()=>Worktrees.Plan(root,reference,scope,key,prefs.WorktreeRoot));
            if(!Ask("任务："+key+"\n仓库："+root+"\n远端最新基准："+w.RemoteName+"/"+w.RemoteRef.Substring(11)+"\n新分支："+w.Branch+"\n目录："+w.Folder+"\n\n在独立目录中工作，保留原工程当前分支。","创建 worktree"))return;
            Say("正在创建 "+key+" 的工作区…");
            var view=current;
            if(view==null || view.IsBusy)throw new IOException("请先打开空闲的对话。");
            await Task.Run(()=>Worktrees.PlanSafety(w,false));
            await view.GitTask(w,"create");
            w.Summary=selected==null?null:selected.Summary;w.AutoManaged=true;
            book.All.Add(w);book.Save();
            if(selected!=null)await SelectTicket(selected,null,w);else OpenWorkspace(w,null);
            Say("已切换到独立分支 "+w.Branch+"。在右侧发送消息即可。");
        }
        async Task Send()
        {
            var w=workspace;
            var full=details[selected.Key];
            await Task.Run(()=>Worktrees.Verify(w));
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
            if(shell!=null)shell.AfterHandoff();
            Say(copy?"新会话中按 Ctrl+V 检查后发送。":"已请求打开工作区草稿。");
        }
    }
}
