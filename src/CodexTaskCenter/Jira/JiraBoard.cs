using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;


namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        sealed class Project
        {
            public override string ToString(){return Name;}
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
        string module="Chats",chosen="",signature="",jiraKey="";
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
            if(closed)return;
            // 耗时任务由各自的会话或部署记录防重，不能锁住整个面板。
            bool foreground=id!="Create" && id!="PrepareRun" && id!="DeployJob" && id!="DeployLog" && id!="Workflow" && id!="Folder" && id!="Send";
            if(foreground && Busy){ReportResult("上一项操作尚未结束，请稍后重试。",true);return;}
            if(foreground)Busy=true;
            var trigger=id=="Reload" || id=="BasicSearch" || id=="ClearFilter"?Btn(id):null;
            if(trigger!=null)trigger.IsEnabled=false;
            string message=
                id=="Send" || id=="Folder"?"正在检查工作区":id=="SaveChanges"?"正在保存筛选器":
                id=="SetDefault"?"正在保存项目预设":null;
            using(message==null?null:Track(message,selected==null?null:TaskCaption(selected.Key,selected.Summary)))
            try {await job();}
            catch(OperationCanceledException){}
            catch(Exception ex){Fail(ex);}
            finally {if(foreground)Busy=false;if(trigger!=null)trigger.IsEnabled=true;}
        }
        public JiraBoard(string file=null,Panel owner=null)
        {
            shell=owner;
            draftTimer.Tick+=(s,e)=>{draftTimer.Stop();if(!closed && module!="Local")RefreshSessions();};
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("JiraBoard.xaml"))
                Root=(UserControl)XamlReader.Load(stream);
            ScrollThumbSize.UseOn(Root);
            Root.Resources["CheckMark"]=ActionIcons.Check;
            Root.Resources["TicketGlyph"]=ActionIcons.Ticket;
            Root.Resources["PersonShape"]=ActionIcons.Person;
            book=new WorkspaceBook(file??Path.Combine(Store.SettingsDir,"workspaces.json"));
            prefsFile=file==null ? Path.Combine(Store.SettingsDir,"preferences.json") : file+".settings";
            prefs=owner==null ? new Preferences() : owner.Options;
            gpt=new GptController(file!=null,GptInUse,SaveBeforeExit);
            gpt.Watch(owner==null?null:owner.Window,prefs,()=>prefs.Save(prefsFile),message=>ReportResult(message,true,title:"GPT 账号"));
            repo=UI<ComboBox>("Repo");
            basis=UI<ComboBox>("Base");
            SetupProjectStrip();
            Root.ToolTipOpening+=(s,e)=>{
                var label=e.OriginalSource as TextBlock;
                if(label!=null && label.Name=="SummaryText" && FitsLabel(label))e.Handled=true;
            };
            SetupGptProfileMenu();
            SetupErrors();SetupArchives();
            FailureRepliesChanged+=RefreshConversationFailure;
            SetupSessionSearch();
            SetupPlanner();
            Btn("Workflow").Click+=(s,e)=>OpenWorkflow();
            SetupIssueLayout();
            SetupPresets();
            SetupDelivery();
            SetupJira();
            InitSettings();
            new SearchPicker(repo,x=>((Project)x).Name+" "+((Project)x).Path);
            foreach(string id in new[]{"FilterList","PriorityInput","PickFilter"})
                new SearchPicker(UI<ComboBox>(id));
            new SearchPicker(People,null,true);
            Btn("New").Click+=(s,e)=>NewChat();
            Btn("Conversations").Click+=(s,e)=>ReturnToSessions(false);
            Btn("Chats").Click+=(s,e)=>Module("Chats");
            Btn("Local").Click+=(s,e)=>ReturnToSessions(true);
            Btn("Mine").Click+=(s,e)=>Module("Mine");
            Btn("Back").Click+=(s,e)=>Settings(false);
            Btn("Settings").Click+=(s,e)=>Settings(true);
            Job("Connect",Login);
            Btn("Reload").Content=ActionIcons.Icon(ActionIcons.Refresh,Ink("#526782"));
            Job("Reload",Reload);
            Job("Browse",async()=>{
                var root=FolderDialog.Pick(Root,"选择项目根目录",Repo);
                if(root==null)return;
                AddProject(root,null);
                if(!prefs.Projects.Contains(root))prefs.Projects.Add(root);
                prefs.Save(prefsFile);
                SelectProject(root);
                BindFolder(root);await Task.CompletedTask;
            });
            repo.SelectionChanged+=(s,e)=>{if(!changing){LoadBranches();BindFolder(Repo);}};
            SetupBranchSelection();
            Btn("LoadBranches").Click+=(s,e)=>LoadBranches();
            Job("Create",()=>Create());
            SetupWorkspaceMenu();
            Btn("WorkspaceEditor").Click+=(s,e)=>{
                var work=workspace;
                if(Active)ChatView.ShowEditors(Btn("WorkspaceEditor"),work.Folder,()=>!closed && workspace==work && Active,ex=>Fail(ex));
            };
            Job("Folder",async()=>{
                var w=workspace;
                await Task.Run(()=>Worktrees.VerifyForUse(w));
                Process.Start(new ProcessStartInfo(w.Folder){UseShellExecute=true});
            });
            Job("VerifyAi",()=>{VerifyIssue();return Task.CompletedTask;});
            SetupLocalChecks();
            Job("Accept",()=>{
                if(IsRunning(workspace))throw new InvalidOperationException("该工作区仍有会话执行中。");
                var review=ReviewFor(workspace.Match,workspace.ThreadId);
                if(workspace.NeedsLocalCheck && (review==null || !review.Pending || LocalCheckWork(review)!=workspace))
                    throw new InvalidOperationException("请先进入原工单核对本次改动，完成本地验证。");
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
            ActionIcons.ExternalAction(Btn("Send"));
            Job("Send",Send);
            foreach(var path in prefs.Projects) AddProject(path,null);
            foreach(var w in book.All) AddProject(w.Repository,null);

            if(repo.Items.Count>0)SelectProject(prefs.Repository);
            Module("Chats");
            NewChat();
            InitializeRecovery();
            if(file==null){OpenPlans();Root.Dispatcher.BeginInvoke(new Action(LoadProjects));CheckMissingWorkspaces();}
        }
        public void Dispose()
        {
            gpt.Dispose();
            foreach(var operation in activeOperations.ToArray())operation.Dispose();
            draftTimer.Stop();draftViews.Clear();
            toastTimer.Stop();deliveryClock.Stop();failures.Clear();lastFailure=null;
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
            Btn("ScanTrees").Click+=async(s,e)=>await SweepWorkspaces();
            Btn("SweepDetails").Click+=(s,e)=>ShowSweepResult();
            Btn("PickRoot").Click+=(s,e)=>{
                var folder=FolderDialog.Pick(Root,"选择独立工作区存放目录",prefs.WorktreeRoot);
                if(folder!=null)SetTreeRoot(folder);
            };
            UI<ComboBox>("CloseMode").SelectedIndex=prefs.ExitOnClose?1:0;
            Flag("Notify").IsChecked=shell==null || shell.Notify;
            Flag("ComputerUse").IsChecked=prefs.ComputerUseEnabled;
            UI<ComboBox>("MinimizeMode").SelectedIndex=prefs.MinimizeToTaskbar?1:0;
            UI<ComboBox>("MinimizeMode").SelectionChanged+=(s,e)=>ApplySettings();
            UI<ComboBox>("CloseMode").SelectionChanged+=(s,e)=>ApplySettings();
            Flag("Notify").Click+=(s,e)=>ApplySettings();
            Flag("ComputerUse").Click+=(s,e)=>ApplySettings();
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
                Show("SweepResult",false);
                DisplayTreeRoot();
            }
            catch(Exception ex){prefs.WorktreeRoot=previous;Fail(ex);}
        }
        void ApplySettings()
        {
            if(!settings || closed)return;
            bool previousMinimize=prefs.MinimizeToTaskbar,previousExit=prefs.ExitOnClose;
            bool previousComputerUse=prefs.ComputerUseEnabled;
            try
            {
                prefs.MinimizeToTaskbar=UI<ComboBox>("MinimizeMode").SelectedIndex==1;
                prefs.ExitOnClose=UI<ComboBox>("CloseMode").SelectedIndex==1;
                prefs.ComputerUseEnabled=Flag("ComputerUse").IsChecked==true;
                prefs.Save(prefsFile);
                if(shell!=null)shell.Configure(Flag("Notify").IsChecked==true);
                if(!prefs.ComputerUseEnabled)ChatView.ForgetComputerAccess();
            }
            catch(Exception ex)
            {
                prefs.MinimizeToTaskbar=previousMinimize;prefs.ExitOnClose=previousExit;
                prefs.ComputerUseEnabled=previousComputerUse;
                settings=false;
                UI<ComboBox>("MinimizeMode").SelectedIndex=previousMinimize?1:0;
                UI<ComboBox>("CloseMode").SelectedIndex=previousExit?1:0;
                Flag("Notify").IsChecked=shell==null || shell.Notify;
                Flag("ComputerUse").IsChecked=previousComputerUse;
                settings=true;Fail(ex);
            }
        }
        public void Settings(bool visible)
        {
            CloseArchives();
            if(visible && shell!=null && !settings)
            {
                Flag("Notify").IsChecked=shell.Notify;
                Flag("ComputerUse").IsChecked=prefs.ComputerUseEnabled;
                UI<ComboBox>("MinimizeMode").SelectedIndex=prefs.MinimizeToTaskbar?1:0;
                UI<ComboBox>("CloseMode").SelectedIndex=prefs.ExitOnClose?1:0;
            }
            Show("PlanHome",false);
            if(FlowVisible){Show("FlowHome",false);flowTickets.Clear();nextFlowRefresh=DateTime.MinValue;}
            ClosePresets();settings=visible;
            SelectRail(visible?"Settings":module);
            Show("Results",false);
            Show("Preferences",visible);Show("Work",!visible);
            if(!visible && hideAccountPassword!=null)hideAccountPassword();
            if(visible)
            {
                SelectSettingsPage("General");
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
                    var row=((StackPanel)group.Content).Children.OfType<Button>().FirstOrDefault(b=>Equals(b.Tag,"Active"));
                    if(row==null)continue;
                    group.IsExpanded=true;
                    row.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>row.BringIntoView()));
                    break;
                }
                return;
            }
            if(client==null && prefs.AutoLogin && !String.IsNullOrEmpty(prefs.Secret)){ActivateDefault();return;}
            OpenResults();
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
        static SolidColorBrush Ink(string hex){return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));}
        void SelectRail(string active)
        {
            string selectedRail=active=="Chats" || active=="Mine"?"Conversations":active;
            foreach(string id in new[]{"TableView","Planner","Conversations","Local","Workflow","Archives","Settings"})
                Btn(id).Tag=id==selectedRail?"Active":null;
            LayoutSessions(active);
            if(active!=module && !RailOnly)CloseSessionSearch();
        }
        void ReturnToSessions(bool local)
        {
            // 从工单列表或计划返回原视图，保留当前筛选、滚动位置和已打开的对话。
            if(RailOnly && (module=="Local")==local)Settings(false);
            else Module(local?"Local":"Chats");
        }
        int sessionMatchCount;
        void SizeSessionSearch()
        {
            bool compact=UI<Grid>("SessionHeader").ActualWidth<158;
            Label("SearchHint").Text=compact?"搜索会话":"搜索会话或工单号";
            Label("SessionMatches").Text=sessionMatchCount+(compact?" 条":" 条匹配的会话");
        }
        void SetupSessionSearch()
        {
            var search=Box("Search");
            UI<Grid>("SessionHeader").SizeChanged+=(s,e)=>{if(e.WidthChanged)SizeSessionSearch();};
            Btn("FindSession").Click+=(s,e)=>FindSession();
            Btn("ClearSessionSearch").Click+=(s,e)=>CloseSessionSearch();
            search.TextChanged+=(s,e)=>{
                Show("SearchHint",search.Text.Length==0);
                UI<ScrollViewer>("NavScroll").ScrollToTop();
                Rebuild();
            };
            Root.PreviewKeyDown+=(s,e)=>{
                if(e.Key!=Key.Escape || InlinePrompt.Active || (e.OriginalSource!=search && e.OriginalSource!=Btn("ClearSessionSearch")))return;
                e.Handled=true;
                CloseSessionSearch();
            };
            // 冒泡阶段再处理快捷键，让文件预览的 Ctrl+K V 和编辑器、终端输入优先。
            Root.KeyDown+=(s,e)=>{
                if(e.Key!=Key.K || Keyboard.Modifiers!=ModifierKeys.Control || e.IsRepeat || !CanSearchSessions(Keyboard.FocusedElement))return;
                e.Handled=true;
                FindSession();
            };
        }
        bool CanSearchSessions(IInputElement focus)
        {
            if(RailOnly || Picking || editing!=null || namingFilter || InlinePrompt.Active || ChatView.TerminalFocused)return false;
            return focus==Box("Search") || !(focus is System.Windows.Controls.Primitives.TextBoxBase || focus is PasswordBox ||
                focus is ComboBox || focus is ICSharpCode.AvalonEdit.Editing.TextArea);
        }
        void FindSession()
        {
            var row=UI<Grid>("SessionSearch");
            if(row.Visibility!=Visibility.Visible)
            {
                double width=UI<Grid>("SessionHeader").ActualWidth;
                double trigger=Btn("FindSession").Width;
                Show("SessionTitle",false);Show("FindSession",false);
                row.Visibility=Visibility.Visible;
                // 输入框始终按完整宽度排版，只从放大镜位置向左揭开，避免移动加号和列表。
                if(SystemParameters.ClientAreaAnimation && width>trigger)
                {
                    var clip=new RectangleGeometry(new Rect(0,0,width,row.Height));
                    var reveal=new RectAnimation(new Rect(width-trigger,0,trigger,row.Height),clip.Rect,TimeSpan.FromMilliseconds(130))
                        {EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
                    reveal.Completed+=(s,e)=>{if(row.Clip==clip)row.Clip=null;};
                    row.Clip=clip;
                    clip.BeginAnimation(RectangleGeometry.RectProperty,reveal);
                }
            }
            Box("Search").Focus();
            Box("Search").SelectAll();
        }
        void CloseSessionSearch(bool refresh=false)
        {
            var row=UI<Grid>("SessionSearch");
            Show("SessionTitle",true);Show("FindSession",true);
            if(row.IsKeyboardFocusWithin)Btn("FindSession").Focus();
            row.Visibility=Visibility.Collapsed;
            row.Clip=null;
            if(Box("Search").Text.Length>0)Box("Search").Clear();
            else if(refresh)Rebuild();
        }
        void Module(string name)
        {
            bool enterWorkspaces=name=="Local" && module!=name;
            if(module!=name)activeMetric=null;
            module=name;Settings(false);
            Label("SessionTitle").Text=name=="Local"?"工作区":"会话";
            Show("SessionFilters",name!="Local");
            Btn("Chats").Tag=name=="Chats"?"Active":null;
            Btn("Mine").Tag=name=="Mine"?"Active":null;
            Show("Metrics",name!="Chats");
            CloseSessionSearch(true);
            if(enterWorkspaces)LoadWorkspaceHistory();
        }
        void Caption(StackPanel box,string text,string color)
        {
            box.Children.Add(new TextBlock {Text=text,FontSize=12,FontWeight=FontWeights.Bold,Foreground=Ink(color),Margin=new Thickness(5,9,0,5)});
        }
        bool Matches(string text){return text.IndexOf(Box("Search").Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0;}
        TextBlock SessionText(string text,double size,string color,FontWeight weight)
        {
            var label=new TextBlock{FontSize=size,Foreground=Ink(color),FontWeight=weight,VerticalAlignment=VerticalAlignment.Center,
                TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis};
            string query=Box("Search").Text.Trim();
            int at=query.Length==0 || String.IsNullOrEmpty(text)?-1:text.IndexOf(query,StringComparison.OrdinalIgnoreCase);
            if(at<0)label.Text=text;
            else
            {
                label.Inlines.Add(text.Substring(0,at));
                label.Inlines.Add(new System.Windows.Documents.Run(text.Substring(at,query.Length)){Background=Ink("#DCECFF"),Foreground=Ink("#065CB1")});
                label.Inlines.Add(text.Substring(at+query.Length));
            }
            return label;
        }
        void Link(StackPanel target,string key,string title,string line,Action action,bool jira=false,Entry conversation=null,string tooltip=null,ChatView draft=null)
        {
            bool highlighted=draft!=null?current==draft:chosen==key || module=="Local" && workspace!=null && workspace.Tag==key;
            var body=new StackPanel();
            var header=new DockPanel{MinHeight=20};
            if(jira)header.Children.Add(new Border{Background=Ink(highlighted?"#CEE2FF":"#E4EDFC"),CornerRadius=new CornerRadius(4),
                Padding=new Thickness(5,0,5,0),Height=18,Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,
                Child=new TextBlock{Text="Jira",FontSize=11,VerticalAlignment=VerticalAlignment.Center,Foreground=Ink(highlighted?"#104F9F":"#135CBA"),FontWeight=FontWeights.SemiBold}});
            if(conversation!=null && conversation.SourceLabel!=null)
            {
                var origin=new Border{Margin=new Thickness(6,0,0,0),CornerRadius=new CornerRadius(4),Padding=new Thickness(5,0,5,0),Height=18,VerticalAlignment=VerticalAlignment.Center,
                    Background=Ink(conversation.FromChatGPT?"#DDF1EA":"#EBEFF5"),
                    Child=new TextBlock{Text=conversation.SourceLabel,FontSize=11,VerticalAlignment=VerticalAlignment.Center,Foreground=Ink(conversation.FromChatGPT?"#116954":"#4A607A")}};
                DockPanel.SetDock(origin,Dock.Right);
                header.Children.Add(origin);
                header.SizeChanged+=(s,e)=>origin.Visibility=e.NewSize.Width>=164?Visibility.Visible:Visibility.Collapsed;
            }
            header.Children.Add(SessionText(title,13,highlighted?"#103B68":"#192E46",FontWeights.SemiBold));
            body.Children.Add(header);
            if(!String.IsNullOrEmpty(line) || conversation!=null)
            {
                var meta=new DockPanel{MinHeight=18,Margin=new Thickness(0,4,0,0)};
                if(conversation!=null)
                {
                    var badge=SessionBadge(conversation);
                    DockPanel.SetDock(badge,Dock.Right);
                    meta.Children.Add(badge);
                }
                var context=SessionText(line,12,highlighted?"#465F7D":"#586E87",FontWeights.Normal);
                meta.Children.Add(context);
                if(jira && conversation!=null)
                {
                    var badge=meta.Children[0] as StackPanel;
                    var caption=badge==null?null:badge.Children.OfType<TextBlock>().FirstOrDefault();
                    meta.SizeChanged+=(s,e)=>{
                        double size=e.NewSize.Width<150?11:12;
                        context.FontSize=size;
                        if(caption!=null)caption.FontSize=size;
                    };
                }
                body.Children.Add(meta);
            }
            var b=new Button {Content=body,Tag=highlighted?"Active":null,Background=highlighted?Ink("#E2EFFF"):Brushes.Transparent,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(7,8,7,8),ToolTip=tooltip??title+"\n"+line,Margin=new Thickness(0)};
            if(conversation!=null && TreeFor(conversation)==null)ArchiveMenu(b,conversation);
            b.Click+=(s,e)=>{if(!closed)try{action();}catch(Exception ex){Fail(ex);}};
            target.Children.Add(draft==null?(FrameworkElement)b:DraftRow(b,draft));
        }
        // 仅默认收起已读的完成记录。全部和 Jira 分别记住本次打开后的手动展开状态。
        readonly HashSet<string> foldedStates=new HashSet<string>{"Chats|已完成","Mine|已完成"};
        void GroupRows(StackPanel box,IEnumerable<Entry> list,string name)
        {
            bool searching=Box("Search").Text.Trim().Length>0;
            var rows=new StackPanel();
            foreach(var item in list)
            {
                var issue=LinkedIssue(item);
                string title=issue==null?item.Title:IssueSummary(issue);
                string full=issue==null?title:issue.Key+"  "+title;
                string project=Origin(item)+ProjectCaption(item);
                if(searching && !Matches(item.Project+" "+full+" "+item.Title+" "+project+" "+item.SourceLabel))continue;
                string tip=full+"\n"+project+(item.SourceLabel==null?"":" · "+item.SourceLabel);
                Link(rows,item.Id,title,issue==null?project:issue.Key,()=>OpenEntry(item,true),issue!=null,item,tip);
            }
            AddSessionGroup(box,rows,name,searching);
        }
        void AddSessionGroup(StackPanel box,StackPanel rows,string name,bool searching)
        {
            if(rows.Children.Count==0)return;
            string id=module+"|"+name;
            var label=new TextBlock{Text=name,FontSize=12,FontWeight=FontWeights.SemiBold,Foreground=Ink("#435B75"),Margin=new Thickness(0,4,0,4)};
            label.Inlines.Add(new System.Windows.Documents.Run("  "+rows.Children.Count){FontWeight=FontWeights.Normal,Foreground=Ink("#586E87")});
            var section=new Expander{Style=(Style)Root.FindResource("part"),Margin=new Thickness(0,box.Children.Count==0?0:8,0,0),
                Header=label,Content=rows,IsExpanded=!foldedStates.Contains(id) || searching};
            section.Collapsed+=(s,e)=>{if(!searching)foldedStates.Add(id);};
            section.Expanded+=(s,e)=>{if(!searching)foldedStates.Remove(id);};
            box.Children.Add(section);
        }
        // 侧栏按用户下一步操作分组，行内保留实际阶段。全局统计仍使用原会话状态。
        static readonly string[] SessionOrder={"待回复","待验证","待部署","进行中","部署中","新分支","异常","待核实","已完成"};
        static string SessionSection(string state)
        {
            switch(state)
            {
                case "已暂停":return "草稿";
                case "待批准":case "待确认":case "待查看":return "待回复";
                case "待本地验证":case "待线上验证":return "待验证";
                case "执行中":case "交付中":return "进行中";
                case "提交部署中":case "核对队列中":case "排队中":case "构建中":case "同步暂停":return "部署中";
                case "部署失败":case "部署取消":return "待部署";
                case "待发送":return "草稿";
                case "失败":case "已中断":return "异常";
                case "可能需回复":return "待核实";
                default:return state;
            }
        }
        string SessionState(Entry e,long now)
        {
            var pause=SessionPauseFor(e);
            var request=pause==null || SessionPause.NeedsReply(e.Request)?e.Request:pause.Request;
            if(SessionPause.NeedsReply(request))
                return request=="待确认方案" || request=="待确认"?"待确认":request=="待批准权限"?"待批准":"待回复";
            if(pause!=null)return "已暂停";
            if(request=="可能需要回复")return "可能需回复";
            var group=e.Category(now);
            if(group==Group.Draft)return TreeFor(e)==null?"新分支":"待发送";
            if(group==Group.Running)return "执行中";
            IssueReview review;
            if(!String.IsNullOrEmpty(e.Id) && prefs.ThreadReviews.TryGetValue(e.Id,out review) && review!=null &&
                review.Matches(e.Id,e.Turn) && !review.Transferred && !prefs.Transferred(review.Issue))
            {
                var link=LinkedIssue(e);
                if(link!=null && review.Issue==link.Scope+"|"+link.Key)
                {
                    var job=review.Deployment;
                    string phase=BuildPhase(review);
                    if(phase!=null)return phase;
                    if(book.All.Any(w=>w.Checking && w.DeliveryStage!=null && review.Matches(w.ThreadId,w.TurnId)))return "交付中";
                    if(group==Group.Review && !prefs.DevelopmentComplete(review))
                    {
                        if(review.AwaitOnline)return "待线上验证";
                        if(review.AwaitDeployment)return "待部署";
                        if(review.Pending)return "待本地验证";
                    }
                    if(group==Group.Deploy && job!=null && job.Result!=null && job.Result!="SUCCESS")
                        return job.Result=="ABORTED"?"部署取消":"部署失败";
                }
            }
            if(group==Group.Review)return e.Status=="failed"?"失败":e.Status=="interrupted"?"已中断":"待核实";
            if(group==Group.Verify)return e.PendingOnline?"待线上验证":"待本地验证";
            if(group==Group.Deploy)return "待部署";
            return e.Unread?"待查看":"已完成";
        }
        FrameworkElement SessionBadge(Entry entry,bool compact=false)
        {
            string state=SessionState(entry,Store.Now);
            if(state=="已暂停")return PauseBadge(false,compact);
            var pause=SessionPauseFor(entry);
            var request=pause==null || SessionPause.NeedsReply(entry.Request)?entry.Request:pause.Request;
            if(SessionPause.NeedsReply(request))
            {
                bool confirm=state=="待确认";
                var tag=new Border{Background=Ink(confirm?"#F0ECFF":"#FFF4E5"),CornerRadius=new CornerRadius(5),
                    Padding=new Thickness(7,0,7,0),Margin=new Thickness(6,0,0,0),VerticalAlignment=VerticalAlignment.Center,
                    Child=WorkflowBadge(state,request:true),ToolTip=request};
                System.Windows.Automation.AutomationProperties.SetName(tag,state);
                return pause==null?tag:PausedRequestBadge(tag,compact);
            }
            var group=SessionSection(state);
            // 会话与 Jira 保留状态文字。工作区只有提示图标，无需处理时把整行留给标题。
            bool showIcon=entry.NeedsAttention || group=="进行中" || group=="待验证" || group=="待部署" || group=="部署中";
            if(compact && !showIcon)return null;
            var row=WorkflowBadge(state,showIcon,compact);
            row.Margin=new Thickness(6,0,0,0);
            System.Windows.Automation.AutomationProperties.SetName(row,state);
            return row;
        }
        // 会话和工单表共用状态配色与图标。仅运行中的可见行播放动画。
        internal static StackPanel WorkflowBadge(string state,bool showIcon=true,bool compact=false,bool request=false)
        {
            string path=null,ink="#586E87";
            bool running=state=="执行中" || state=="进行中" || state=="AI 执行中" || state=="交付中" || state=="构建中" || state=="提交部署中" || state=="核对队列中";
            switch(state)
            {
                case "执行中":case "进行中":case "AI 执行中":case "交付中":ink="#087966";break;
                case "构建中":case "提交部署中":case "核对队列中":ink="#1467AC";break;
                case "排队中":ink="#1467AC";path="M7 1.5 A5.5 5.5 0 1 1 6.99 1.5 M7 4 V7 L9 8.3";break;
                case "待确认":case "待验证":case "待本地验证":case "待线上验证":ink="#6748B9";path="M4 2 H10 Q12 2 12 4 V10 Q12 12 10 12 H4 Q2 12 2 10 V4 Q2 2 4 2 Z M4.5 7 L6.2 8.7 L9.8 5";break;
                case "待部署":ink="#1467AC";path="M2 9 V12 H12 V9 M7 9 V2 M3.5 5.5 L7 2 L10.5 5.5";break;
                case "待查看":case "未查看":ink="#2567BD";path="M2 3 H12 V11 H2 Z M2 4 L7 8 L12 4";break;
                case "待批准":ink="#9A5B0D";path="M4 6V4.3a3 3 0 0 1 6 0V6M3.8 6h6.4q1.3 0 1.3 1.3v4q0 1.3-1.3 1.3H3.8q-1.3 0-1.3-1.3v-4Q2.5 6 3.8 6ZM7 8.5V10";break;
                case "待回复":ink="#9A5B0D";path="M3.5 2h7q1.6 0 1.6 1.6v4.8q0 1.6-1.6 1.6H7L4 12v-2h-.5q-1.6 0-1.6-1.6V3.6Q1.9 2 3.5 2ZM4.8 5.8h4.4";break;
                case "部署失败":case "部署取消":case "同步暂停":case "执行失败":case "失败":case "已中断":case "待核实":
                    ink=state.EndsWith("失败")?"#BE3733":"#9A5B0D";path="M7 2 A5 5 0 1 1 6.99 2 M7 4.5 V7.5 M7 9.5 V9.6";break;
            }
            showIcon=showIcon && (running || path!=null);
            var brush=Ink(request?(state=="待确认"?"#6142B5":"#91500A"):ink);
            var row=new StackPanel{Orientation=Orientation.Horizontal,Height=18,VerticalAlignment=VerticalAlignment.Center};
            if(request)row.UseLayoutRounding=false;
            if(showIcon)row.Children.Add(running?ChatView.Spinner(brush):new System.Windows.Shapes.Path{Width=14,Height=14,Data=Geometry.Parse(path),
                Stroke=brush,StrokeThickness=1.4,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center});
            if(compact)row.ToolTip=state;
            else row.Children.Add(new TextBlock{Text=state,Foreground=brush,FontWeight=FontWeights.Normal,FontSize=12,TextWrapping=TextWrapping.NoWrap,Margin=new Thickness(showIcon?4:0,0,0,0),VerticalAlignment=VerticalAlignment.Center});
            return row;
        }
        string IssueTitle(Entry item)
        {
            var link=LinkedIssue(item);
            return link==null?item.Title:link.Key+"  "+IssueSummary(link);
        }
        string IssueSummary(IssueLink link)
        {
            var t=client!=null && client.Scope==link.Scope?tickets.FirstOrDefault(x=>x.Key==link.Key):null;
            string name=t!=null?t.Summary:link.Summary;
            return String.IsNullOrWhiteSpace(name)?"工单会话":name;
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
            var entries=shell==null?latest:shell.SessionEntries(latest);
            var visible=WithTreeTasks(entries.Where(e=>e.Status=="inProgress" || e.Request!=null || !prefs.HistoryOnly(e.Id,e.Turn)));
            if(module=="Local")return WorkspaceEntries(visible);
            // 先在每种状态下按项目聚拢，再筛选账号，确保两个页签中相同会话的相对顺序不变。
            long now=Store.Now;
            var ordered=visible.OrderByDescending(LastActivity).GroupBy(e=>{
                return SessionSection(SessionState(e,now))+"|"+ConversationProject(e);
            },StringComparer.OrdinalIgnoreCase).SelectMany(group=>group);
            if(module=="Mine")return ordered.Where(e=>{
                var link=LinkedIssue(e);
                return client!=null && link!=null && link.Scope==client.Scope;
            });
            return ordered;
        }
        void Rebuild()
        {
            RefreshProgress();
            RefreshPlans();
            if(FlowVisible)RefreshFlowRows();
            RefreshSessions();
        }
        internal void RefreshSessions()
        {
            if(closed)return;
            draftTimer.Stop();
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
                var inDrafts=DraftRows(grouped,jira,visible);
                long now=Store.Now;
                var sorted=visible.Where(e=>!inDrafts.Contains(e.Id)).ToLookup(e=>SessionSection(SessionState(e,now)));
                foreach(string section in SessionOrder)GroupRows(grouped,sorted[section],section);
            }
            if(jira)
            {
                if(jiraChats.Children.Count==0)Caption(jiraChats,"暂无匹配的会话","#778293");

            }
            else if(module=="Local")
            {
                WorkspaceGroups(items,visible);
            }
            if(!jira && items.Children.Count==0 && top.Children.Count==0)Caption(items,"暂无匹配的会话","#61768C");
            bool searching=Box("Search").Text.Trim().Length>0;
            Show("SessionMatches",searching);
            if(searching)
            {
                sessionMatchCount=new[]{top,plain,jiraChats}.SelectMany(panel=>panel.Children.OfType<Expander>())
                    .Sum(section=>((StackPanel)section.Content).Children.Count)+plain.Children.OfType<Button>().Count();
                SizeSessionSearch();
            }
            int workspaceCount=visible.Select(ConversationProject).Where(path=>path.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            Label("ListInfo").Text="执行 "+visible.Count(x=>x.Category(Store.Now)==Group.Running)+"    未确认 "+visible.Count(x=>x.Unread && !x.AwaitingVerification)+"    工作区 "+workspaceCount;
            Counts(visible);
        }
        public void Sync(List<Entry> data)
        {
            latest=data.Where(e=>!prefs.Archived(e.Id) || e.Status=="inProgress").ToList();
            foreach(var job in treeTasks.Values.Where(t=>!t.Running && (t.Work.Removed || t.View.ThreadId!=null && latest.Any(e=>e.Id==t.View.ThreadId))).ToList())
            {
                if(chosen==job.Entry.Id)chosen=job.View.ThreadId??"";
                treeTasks.Remove(job.View);signature=null;
            }
            RestoreForks();
            RefreshRemoval();
            ReconcileSavedConversations();
            if(Busy || closed)return;
            RefreshBuildTracking();
            if(Planning && (planTab=="PlanDay" || planTab=="PlanWeek") || prefs.DevelopmentStatuses.Count>0 && book.All.Any(CompletionCandidate))
                SyncPlanAssignees();
            bool dirty=false;
            foreach(var w in book.All)dirty|=w.Update(w.Scope=="local" && !String.IsNullOrEmpty(w.ThreadId) && prefs.Forks.ContainsKey(w.ThreadId)
                ?latest.Where(e=>!ReplacedTurn(w,e.Id,e)):latest);
            if(dirty)try{book.Save();}catch(Exception ex){Fail(ex);}
            string key=String.Join("|",data.Select(x=>x.Id+x.Title+x.Status+x.Unread+x.Request+x.Project+x.ProjectRoot+x.DirectoryPath+x.Turn+SessionState(x,Store.Now)));
            if(key!=signature || dirty){signature=key;Rebuild();UpdateActions();}
            else if(planToday!=DateTime.Today)RefreshPlans();
            if(FlowVisible && DateTime.UtcNow>=nextFlowRefresh)ReloadFlow(false);
        }
        void Reset(bool navigating=false)
        {
            activeMetric=null;
            ShowMetricCards(false);
            if(!navigating)issueBack.Clear();
            Show("PreviousIssue",false);Show("IssueLinks",false);Show("SubtaskSection",false);
            ClosePickers();CloseEditor();Label("Trail").Text="工作区";Label("Trail").ToolTip=null;
            UI<Expander>("Description").Header="目录和分支";
            version++;selected=null;workspace=null;freshIssueChat=false;chosen="";
            Settings(false);Layout(false);
            Show("Metrics",module!="Chats");
            UpdateActions();
        }
        void Mount(ChatView chat)
        {
            if(current!=null && current!=chat)current.ClearIssueTabs();
            current=chat;
            BindPlanReview();
            UI<ContentControl>("ChatHost").Content=chat==null?null:chat.Root;
            RefreshWorkspaceRun();
            if(chat!=null && (CurrentIssue(chat) || chat.ForkGroup!=null))RefreshIssueTabs();
            AttachProjectStrip(chat);
            RefreshConversationFailure();
            if(chat!=null)RestoreChatBranch(chat);
        }
        string Identity(Workspace w){return w.Scope=="local"?"work:"+w.Tag:"jira:"+w.Scope+":"+w.Key+":"+w.Tag;}
        void BindWorkspaceChat(Workspace work,ChatView view)
        {
            string key=Identity(work);
            ChatView prior;
            // 同一工作区切到历史会话时，保留尚未发送的输入框及其独立入口。
            if(chats.TryGetValue(key,out prior) && prior!=view && prior.UnsentContent.Length!=0 &&
                !chats.Any(pair=>pair.Key!=key && pair.Value==prior))
                chats.Add("new:"+Guid.NewGuid().ToString("N"),prior);
            chats[key]=view;
        }
        ChatView FindChat(string key,Entry entry,Workspace w,string folder)
        {
            ChatView view=null;
            if(entry!=null)view=chats.Values.FirstOrDefault(x=>x.ThreadId==entry.Id);
            if(view==null && (!chats.TryGetValue(key,out view) || (entry!=null && view.ThreadId!=entry.Id)))
            {
                view=new ChatView(entry,w,"",folder,prefs,()=>prefs.Save(prefsFile));
                view.ErrorHandler=ReportError;
                view.GptAccount=gpt;
                view.ResultHandler=(message,info)=>ReportResult(message,info);
                view.RunAddressChanged=()=>{if(!closed && view==current)RefreshWorkspaceRun();};
                view.WorkspaceBranchChanged=()=>{if(!closed && view==current && view.IssueWorkspace==workspace)UpdateActions();};
                BindConversationFailure(view);
                view.ForkOpened=OpenFork;
                view.RestartRequested=RestartFromFirst;
                view.RegisterTree=RegisterCreatedTree;
                view.RecoveryChanged=RecordChatState;
                WatchDraft(view);view.ArchiveRequest=ArchiveView;view.RefreshArchiveButton();
                BindIssueLauncher(view);
                view.CollapseIssue=()=>{if(current==view && selected!=null)Layout(true,true);};
                chats[key]=view;
            }
            if(entry!=null && prefs.Archived(entry.Id))ShowArchived(view,prefs.Archives[entry.Id]);
            else if(entry==null || w!=null)
            {
                // 先打开过历史线程，随后才找回对应的工单工作树时，同步原页签的目录和工作区。
                if(entry!=null && w!=null && (!w.Removed || w.AutoReleased) && w.Scope!="local" &&
                    w.ThreadId==entry.Id && view.IssueWorkspace!=w && view.MissingIssueTree!=w)
                {
                    if(view.IssueWorkspace!=null || !view.CanRebindWorkspace)throw new IOException("会话正在运行或已关联其他工作区，请核对工单后重新打开。");
                    view.UseWorkspace(w);
                }
                view.PrepareWorkspace=PrepareForSend;
            }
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
            PrepareForkTabs(view,e,null);
            Mount(view);
            Rebuild();
        }
        bool InWorkbench {get{return UI<DockPanel>("Work").Visibility==Visibility.Visible;}}
        bool ChatVisible
        {
            get
            {
                var host=UI<ContentControl>("ChatHost");
                return activeMetric==null && current!=null && InWorkbench && host.Visibility==Visibility.Visible && host.Content==current.Root;
            }
        }
        public async void OpenEntry(Entry e,bool keepTab=false)
        {
            if(prefs.HistoryOnly(e.Id,e.Turn) && e.Status!="inProgress" && e.Request==null)
                e=LatestFork(e)??e;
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
                await Activate(link.Scope,openList:false);
                if(closed || client==null || client.Scope!=link.Scope)return;
            }
            var activity=TreeFor(e);
            if(activity!=null){try{OpenTree(activity,keepTab);}catch(Exception ex){Fail(ex);}return;}
            if(e.Id!=null && e.Id.StartsWith("preparing:",StringComparison.Ordinal))return;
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
            Reset();Module(keepTab?module:"Chats");
            if(repo.Items.Cast<Project>().Any(x=>x.Path.Equals(e.DirectoryPath,StringComparison.OrdinalIgnoreCase)))SelectProject(e.DirectoryPath);
            ShowThread(e);
        }
        void OpenWorkspace(Workspace w,Entry e,bool keepTab=false,ChatView draft=null)
        {
            if(draft==null && keepTab && ChatVisible && workspace==w && (e==null || current.ThreadId==e.Id))return;
            var t=client!=null && w.Scope==client.Scope ? tickets.FirstOrDefault(x=>x.Key==w.Key)??new Ticket{Key=w.Key,Project=w.Key.Split('-')[0],Summary=w.Summary??w.Key} : null;
            if(t!=null){OpenTicket(t,e,w,keepTab);return;}
            Reset();workspace=w;Module(keepTab?module:"Local");Layout(true);
            chosen=e!=null?e.Id:w.Tag;
            Label("Title").Text=w.Key;
            Label("Meta").Text=w.State+"   ·   "+Path.GetFileName(w.Repository);
            JiraRich.Message(Body,"任务分支\n"+w.Branch+"\n\n基准分支\n"+w.BaseRef+"\n\n起点\n"+w.Revision+"\n\n工作目录\n"+w.Folder);
            SelectProject(w.Repository,Pretty(w.BaseRef));UpdateActions();
            if(draft==null)MountWork(w,null,e);
            else MountDraft(draft);
            Rebuild();
        }
        void MountWork(Workspace w,Ticket ticket,Entry requested)
        {
            string key=w!=null ? Identity(w) : "jira:"+client.Scope+":"+ticket.Key+":question";
            var task=TreeFor(requested);
            if(task!=null)
            {
                workspace=task.Running?null:task.Work;
                chosen=task.Entry.Id;task.View.ReopenIssue();Mount(task.View);
                return;
            }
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
            if(w!=null)BindWorkspaceChat(w,view);
            if(ticket!=null && client!=null && !view.Archived)
            {
                view.PrepareWorkspace=PrepareForSend;
                var link=new IssueLink{Scope=client.Scope,Key=ticket.Key,Summary=ticket.Summary};
                if(w!=null)w.Summary=ticket.Summary;
                view.LinkIssue=id=>{prefs.IssueChats[id]=link;prefs.Save(prefsFile);signature=null;};
                if(w==null && Directory.Exists(Repo))view.UseDirectory(Repo);
            }
            view.SetTicket(ticket,ticket==null?null:client);
            if(candidate!=null)PrepareForkTabs(view,candidate,ticket);
            if(ticket!=null)view.ReopenIssue();
            if(candidate!=null || freshIssueChat)chosen=candidate==null?key:candidate.Id;
            Mount(view);
        }
        async void OpenTicket(Ticket t,Entry entry,Workspace w=null,bool keepTab=false)
        {
            try{await SelectTicket(t,entry,w,false,keepTab);}catch(Exception ex){Fail(ex);}
        }
        int loadingTicketVersion=-1;
        async Task SelectTicket(Ticket t,Entry entry,Workspace specific=null,bool navigating=false,bool keepTab=false,ChatView draft=null)
        {
            if(keepTab && entry!=null && chosen==entry.Id && loadingTicketVersion==version && InWorkbench)return;
            Reset(navigating);Module(keepTab?module:"Mine");selected=t;Layout(true);
            Show("PreviousIssue",issueBack.Count>0);
            if(draft==null && entry==null && specific==null)entry=treeTasks.Values.Where(a=>a.Issue==IssueId(t.Key) && a.Running)
                .OrderByDescending(a=>a.Entry.Start).Select(a=>a.Entry).FirstOrDefault()??IssueHistoryEntries(t.Key).FirstOrDefault();
            Label("Trail").Text=t.Key;jiraKey=t.Key;chosen=entry==null?"jira:"+t.Key:entry.Id;
            workspace=draft!=null?specific:specific??For(t,entry);
            if(draft==null || workspace!=null)ApplyPreset(t);
            else SelectDraftProject(draft);
            Label("Title").Text=t.Key+"   "+t.Summary;
            Label("Meta").Text=t.Status;
            JiraRich.Message(Body,"");
            if(draft==null)Mount(null);
            else
            {
                freshIssueChat=!draft.HasSession && workspace==null;
                MountDraft(draft);
            }
            UpdateActions();Rebuild();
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
                if(draft==null)MountWork(workspace,full,entry);
                else {draft.SetTicket(full,client);RefreshIssueTabs();}
                UpdateActions();Rebuild();
                await transitions;
            }
            catch(Exception ex)
            {
                if(closed || seq!=version)return;
                RecordFailure(reading,ErrorReason(ex));
                JiraRich.Message(Body,"未能加载工单详情。");
                if(draft!=null)return;
                var archived=entry!=null && prefs.Archived(entry.Id)?prefs.Archives[entry.Id]:ArchivedFor(activeClient.Scope,t.Key).FirstOrDefault();
                if(archived!=null && (entry==null || entry.Id==archived.Thread))MountWork(null,t,archived.History());
            }
            finally{if(loadingTicketVersion==seq)loadingTicketVersion=-1;}
        }
        void SetupWorkspaceMenu()
        {
            var menu=UI<System.Windows.Controls.Primitives.Popup>("WorkspacePopup");
            var more=Btn("WorkspaceMore");
            menu.PlacementTarget=more;
            more.Click+=(s,e)=>{if(Active && !menu.IsOpen)DropMenu.Open(menu);};
            more.IsVisibleChanged+=(s,e)=>{if(!more.IsVisible)menu.IsOpen=false;};
            menu.PreviewKeyDown+=(s,e)=>{
                if(e.Key==System.Windows.Input.Key.Escape){menu.IsOpen=false;more.Focus();e.Handled=true;}
            };
            menu.Opened+=(s,e)=>Btn("MenuCopyFolder").Focus();
            var copy=Btn("CopyFolder");
            copy.Content=ActionIcons.Copy(copy.Foreground);
            Btn("CopyEnvironment").Content=ActionIcons.Copy(Btn("CopyEnvironment").Foreground);
            Btn("CopyRun").Content=ActionIcons.Copy(Btn("CopyRun").Foreground);
            var command=new StackPanel{Orientation=Orientation.Horizontal};
            command.Children.Add(ActionIcons.Copy(Btn("MenuCopyFolder").Foreground));
            command.Children.Add(new TextBlock{Text="复制工作目录",Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center});
            Btn("MenuCopyFolder").Content=command;
            Action copyPath=()=>{
                menu.IsOpen=false;
                string path=Label("PathInfo").Text;
                if(String.IsNullOrWhiteSpace(path))return;
                try{Clipboard.SetText(path);ActionIcons.Copied(copy);}
                catch(Exception ex){Fail(ex);}
            };
            copy.Click+=(s,e)=>copyPath();
            Btn("MenuCopyFolder").Click+=(s,e)=>copyPath();
            Btn("Delete").Click+=async(s,e)=>{menu.IsOpen=false;await RemoveLocal(workspace);};
        }
        void UpdateWorkspaceInfo(bool ready,bool frozen,string command,string directory)
        {
            bool configured=!String.IsNullOrWhiteSpace(command);
            bool visible=Active || ready;
            Show("WorkspaceArea",visible);
            Show("WorkDetails",visible);
            var expander=UI<Expander>("WorkDetails");
            expander.Header=Active?"独立工作区":"工作区与开发操作";
            var more=Btn("WorkspaceMore");
            bool created=Active && ready && selected!=null && client!=null &&
                workspace.Match==IssueId(selected.Key) && pendingWorkspaceExpansion.Remove(workspace);
            if(!visible || !ReferenceEquals(more.Tag,workspace))
            {
                // 避免把上一个工单的展开状态带到这里。普通刷新不改变用户的选择。
                expander.IsExpanded=created || Active && selected==null;
                UI<System.Windows.Controls.Primitives.Popup>("WorkspacePopup").IsOpen=false;
                more.Tag=workspace;
            }
            else if(created)expander.IsExpanded=true;
            Show("WorkspaceMore",Active);
            string note=Active?workspace.Retained:selected!=null && basis.IsEnabled?
                "首次发送消息时会自动创建独立工作区。":"可按需创建独立工作区。";
            if(Active && current!=null && current.IssueWorkspace==workspace && !String.IsNullOrEmpty(current.CheckedOutBranch) && current.CheckedOutBranch!=workspace.Branch)
                note="当前检出 "+current.CheckedOutBranch+"，与登记的任务分支不同。交付或清理前请核对分支。"+(String.IsNullOrEmpty(note)?"":"\n"+note);
            Show("WorkspaceLabel",!String.IsNullOrWhiteSpace(note));
            Label("WorkspaceLabel").Text=note;
            Show("BaseLine",Active);
            Show("TaskLine",Active);
            Show("FolderLine",Active || configured && !String.IsNullOrWhiteSpace(directory));
            Label("WorkspaceBase").Text=Active?Pretty(workspace.BaseRef):"";
            Label("WorkspaceBranch").Text=Active?workspace.Branch:"";
            Label("PathInfo").Text=Active?workspace.Folder:directory??"";
            Show("CommandLine",configured);
            Label("RunValue").Text=command??"";
            string address=selected!=null && !String.IsNullOrEmpty(selected.Project) && client!=null ? ProjectAddress(client.Scope,selected.Project) : "";
            var delivery=Btn("DeployJob").Tag as IssueReview;
            if(ready && String.IsNullOrWhiteSpace(address) && delivery!=null && delivery.Deployment!=null && BindingFor(delivery)==null)
                address=delivery.Deployment.EnvironmentUrl;
            Show("EnvironmentRow",!String.IsNullOrWhiteSpace(address));
            Label("EnvironmentAddress").Text=address??"";
            Btn("OpenEnvironment").ToolTip=address;
            Btn("PrepareRun").ToolTip=!configured?"配置运行命令":(Active?"在独立工作区运行 ":"创建独立工作区后运行 ")+command;
            Show("WorkspaceActions",Active || Btn("PrepareRun").Visibility==Visibility.Visible || Btn("Create").Visibility==Visibility.Visible);
            RefreshWorkspaceRun();
            string tip=Active && workspace.AwaitDeployment && !workspace.AwaitOnline && ready && !Deploying(delivery) && !DevelopmentComplete(workspace.Match)?"本地验证已通过，确认目标分支后可在工单中手动部署。":null;
            Show("WorkspaceHelp",tip!=null);
            Label("WorkspaceStep").Text=tip;
        }
        void UpdateActions()
        {
            RefreshConversationFailure();
            bool ready=selected!=null && details.ContainsKey(selected.Key);
            Show("CopyIssueKey",selected!=null);
            Show("CopyIssueTitle",ready);
            ShowReview(ready);RefreshRowPlans();RefreshRowSteps();
            bool frozen=current!=null && current.Archived;
            Show("ReturnResults",selected!=null && client!=null);Show("SetDefault",selected!=null);
            Show("IssueActions",ready);Show("IssueInfo",ready || Active);Show("FactsSection",ready);Show("Aside",ready);Show("ChangeBody",ready && editMode!="Description");Show("ActivityPanel",ready);
            Show("Create",!frozen && selected!=null && !Active && Worktrees.HasRepository(Repo));
            Show("Folder",Active);Show("WorkspaceEditor",Active);Show("Delete",Active);Show("Accept",Active && !ready && workspace.LastState=="待验收");
            var run=ready && client!=null?Rule(selected.Project):null;
            bool configured=run!=null && !String.IsNullOrWhiteSpace(run.RunCommand);
            Show("CopyRun",configured);Show("PrepareRun",ready);
            Show("Send",!frozen && Active && ready && Conversation.Desktop);
            UpdateWorkspaceInfo(ready,frozen,configured?run.RunCommand:null,run==null?null:run.Repository);
            Btn("Create").IsEnabled=ready && current!=null && !current.PreparingTree && !current.IsBusy;
            bool busy=Active && (workspace.Checking || IsRunning(workspace));
            RefreshRemoval();Btn("Accept").IsEnabled=!busy;
            Btn("Accept").Content=Active && workspace.NeedsLocalCheck?"本地验证通过":Active && workspace.AwaitOnline?"线上验证通过":Active && workspace.Accepted?"撤销验证":"验证完成";
            Btn("Send").IsEnabled=!busy;
            Btn("PrepareRun").IsEnabled=current!=null && !current.PreparingTree && !launching.Contains(current) && (!Active || !workspace.Checking);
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
                if(repo.SelectedIndex<0 && repo.Items.Count>0 && !withoutProject)
                {
                    SelectProject(prefs.Repository);
                    BindFolder(Repo);
                }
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
            changing=true;ResetBranches(basis);basis.Text="";basis.IsEnabled=false;
            basis.ToolTip=null;changing=false;
            UpdateProjectStrip();
        }
        void LoadBranches(string preferred=null)
        {
            if(changing || closed)return;
            int seq=++branchVersion;
            string root=Repo;
            repo.ToolTip=root;
            if(root!="")withoutProject=false;
            emptyRepository=false;
            UpdateProjectStrip();
            changing=true;
            ResetBranches(basis);basis.Text="";
            changing=false;
            if(selected!=null)Show("Create",!Active && Worktrees.HasRepository(root));
            if(!Worktrees.HasRepository(root)){FolderMode();return;}
            basis.IsEnabled=true;
            ReadBackground(()=>new {Refs=Worktrees.Branches(root),Head=Worktrees.Git(root,"branch","--show-current")},result=>{
                if(seq!=branchVersion)return;
                var refs=result.Refs;
                string head=result.Head;
                changing=true;

                string previous;
                bool explicitRef=preferred!=null;
                if(current!=null && !Active && String.Equals(current.Folder,root,StringComparison.OrdinalIgnoreCase) &&
                    !String.IsNullOrEmpty(current.ConversationBranch) && refs.Select(Pretty).Contains(current.ConversationBranch))
                    preferred=current.ConversationBranch;
                if(preferred==null && current!=null && current.HasSession && !Active &&
                    String.Equals(current.Folder,root,StringComparison.OrdinalIgnoreCase))preferred=head;
                if(preferred==null && branches.TryGetValue(root,out previous))preferred=previous;
                RevealPreset(basis,preferred);BranchList(basis,refs.Select(Pretty).ToArray());
                basis.SelectedItem=preferred!=null && basis.Items.Contains(preferred) ? preferred : explicitRef?null:head;
                if(explicitRef && basis.SelectedItem==null){basis.Text="";ReportResult("预设基准分支不存在，请选择新的分支。",true);}
                changing=false;
                if(refs.Length==0)
                {
                    emptyRepository=true;
                    if(!String.IsNullOrWhiteSpace(head)){BranchList(basis,new[]{head});basis.SelectedIndex=0;}
                    basis.ToolTip="仓库尚无提交。创建首个提交后即可使用独立工作区。";
                    UpdateProjectStrip();return;
                }
                basis.ToolTip=null;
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
        async Task<bool> Create(bool launch=false)
        {
            var notice=CreationNotice(current,null);
            try
            {
                bool created=await CreateCore(launch);
                if(created && notice!=null)ResolveNotice(notice);
                return created;
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex)
            {
                if(notice==null || closed)throw;
                RecordFailure(notice,ErrorReason(ex));
                return false;
            }
        }
        async Task<bool> CreateCore(bool launch)
        {
            string root=Repo,reference=Basis();
            if(reference=="")throw new IOException("创建独立分支需要一个已有提交的 Git 仓库。");
            var scope=selected==null?"local":client.Scope;
            var key=selected==null?"LOCAL-"+DateTime.Now.ToString("yyyyMMddHHmmss"):selected.Key;
            int seq=version;
            var view=current;
            var issue=selected;
            Func<bool> unchanged=()=>!closed && seq==version && view==current && root==Repo && reference==Basis();
            var treeRoot=prefs.WorktreeRoot;
            var registered=book.All.Select(x=>x.Folder).ToArray();
            var w=await Task.Run(()=>Worktrees.Plan(root,reference,scope,key,treeRoot));
            var existing=await Task.Run(()=>Worktrees.RecoveryCandidate(w,registered));
            if(!unchanged())return false;
            bool recover=existing!=null && InlinePrompt.Ask("发现未登记的工作区",TaskCaption(key,issue==null?null:issue.Summary)+"\n"+existing.Folder+"\n分支："+existing.Branch+
                "\n请确认这是上次创建的目录。接入前会核对仓库、远端最新提交及本地文件。接入后将按此工单的清理设置管理。",null,"核对并接入","另建工作区");
            if(recover)w=existing;
            else if((!launch || existing!=null) && !Ask("任务："+key+"\n仓库："+root+"\n远端最新基准："+w.RemoteName+"/"+w.RemoteRef.Substring(11)+"\n新分支："+w.Branch+"\n目录："+w.Folder+"\n\n在独立目录中工作，保留原工程当前分支。","创建 worktree"))return false;
            if(!unchanged())return false;
            if(view==null || view.IsBusy || view.PreparingTree)throw new IOException("请先打开空闲的对话。");
            var title=issue==null?Path.GetFileName(root):TaskCaption(key,issue.Summary);
            var task=BeginTree(view,issue,scope,root,reference,title,recover?"正在核对已有工作区":"正在创建独立工作区");
            task.Work=w;
            view.ReportPreparation();
            Workspace completed=null;
            using(Track(task.Stage,title,()=>OpenEntry(task.Entry)))
            try
            {
                await view.GitTask(w,recover?"recover":"create");
                if(book.All.Any(a=>!a.Removed && a.Contains(w.Folder)))throw new IOException("工作区已经登记，请重新打开工单。");
                w.Summary=issue==null?null:issue.Summary;w.AutoManaged=true;
                if(issue!=null)w.ThreadId=view.ThreadId;
                book.All.Add(w);book.Save();
                completed=w;view.UseWorkspace(w);
                if(!closed && (current!=view || !ChatVisible))ReportResult(title+" · 已创建工作区");
                return true;
            }
            finally{FinishTree(task,completed);}
        }
        async Task Send()
        {
            var w=workspace;
            var full=details[selected.Key];
            var actual=await Task.Run(()=>Worktrees.VerifyForUse(w));
            if(closed || workspace!=w)return;
            var editor=new TextBox{Text=full.Prompt(w.Folder,actual),TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,Height=180,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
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
