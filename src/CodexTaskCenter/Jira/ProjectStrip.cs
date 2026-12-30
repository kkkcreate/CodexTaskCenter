using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        bool withoutProject,emptyRepository;
        void SetupBranchSelection()
        {
            string previous=null;
            int generation=-1;
            basis.DropDownOpened+=(s,e)=>{
                previous=basis.SelectedItem as string;
                generation=branchVersion;
            };
            // 选择仅更新会话基准，实际检出的分支由源项目或已创建的工作区决定。
            basis.DropDownClosed+=(s,e)=>{
                string next=basis.SelectedItem as string,root=Repo;
                int revision=generation;
                generation=-1;
                if(!projectStrip.IsEnabled || revision!=branchVersion || changing || closed || emptyRepository || next==null || next==previous || String.IsNullOrEmpty(root))return;
                branches[root]=next;
                prefs.Repository=root;
                if(current!=null && !Active && !current.Archived && current.IssueWorkspace==null &&
                    String.Equals(current.Folder,root,StringComparison.OrdinalIgnoreCase))
                    current.RememberBranch(next,false);
                try{prefs.Save(prefsFile);}catch(Exception ex){ReportError("未能保存项目和分支",ex);}
            };
        }
        Border projectStrip;
        void SetupProjectStrip()
        {
            Root.Resources["FolderShape"]=Geometry.Parse(FileGlyph.FolderShape);
            projectStrip=UI<Border>("ProjectStrip");
            UI<DockPanel>("Work").Children.Remove(projectStrip);
            projectStrip.Resources.MergedDictionaries.Add(Root.Resources);
            projectStrip.SizeChanged+=(s,e)=>FitProjectStrip();
            projectStrip.IsEnabledChanged+=(s,e)=>{
                if(projectStrip.IsEnabled)return;
                repo.IsDropDownOpen=false;basis.IsDropDownOpen=false;
            };
            MenuTools(repo,UI<StackPanel>("ProjectTools"));
            MenuTools(basis,UI<StackPanel>("BranchTools"));
            Btn("NoProject").Click+=(s,e)=>{
                withoutProject=true;
                if(repo.SelectedIndex<0)return;
                repo.SelectedIndex=-1;
                if(current!=null && !current.HasSession && !Active)current.UseDirectory(Path.Combine(Store.SettingsDir,"Chats"));
            };
            Job("InitializeGit",InitializeGit);
            UpdateProjectStrip();
        }
        void MenuTools(ComboBox box,StackPanel tools)
        {
            ((StackPanel)tools.Parent).Children.Remove(tools);
            tools.Visibility=Visibility.Visible;
            foreach(Button b in tools.Children)b.Click+=(s,e)=>box.IsDropDownOpen=false;
            box.DropDownOpened+=(s,e)=>{
                var host=(ContentControl)box.Template.FindName("MenuFooter",box);
                if(host.Content!=tools)
                {
                    var previous=tools.Parent as ContentControl;
                    if(previous!=null)previous.Content=null;
                    host.Content=tools;
                }
            };
        }
        void AttachProjectStrip(ChatView chat)
        {
            var parent=projectStrip.Parent as StackPanel;
            if(parent!=null)parent.Children.Remove(projectStrip);
            if(chat==null)return;
            // 选择器为各会话共用，挂到当前会话的容器以继承它自己的审查锁。
            ((StackPanel)chat.Root.FindName("ProjectSelectors")).Children.Add(projectStrip);
            UpdateProjectStrip();
        }
        void UpdateProjectStrip()
        {
            bool folder=Directory.Exists(Repo);
            bool git=folder && Worktrees.HasRepository(Repo);
            Show("InitializeGit",folder && !git);
            Show("Base",git);
            FitProjectStrip();
        }
        void FitProjectStrip()
        {
            double room=Math.Max(160,projectStrip.ActualWidth-20);
            repo.MaxWidth=basis.Visibility==Visibility.Visible || Btn("InitializeGit").Visibility==Visibility.Visible?room*.55:room;
            basis.MaxWidth=room*.45;
        }
        async Task InitializeGit()
        {
            string path=Repo;
            if(!Directory.Exists(path))throw new IOException("所选项目目录不存在。");
            if(!Worktrees.HasRepository(path))
            {
                using(Track("正在初始化 Git 仓库"))
                    await Task.Run(()=>Worktrees.Git(path,"init"));
            }
            if(closed || Repo!=path)return;
            LoadBranches();
            ReportResult("已初始化 Git 仓库。创建首个提交后即可使用独立工作区。",true);
        }
    }
}
