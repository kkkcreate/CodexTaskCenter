using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        const int RecentWorkspaceThreads=5;
        const string NoWorkspace="未设置工作区";
        readonly HashSet<string> expandedProjects=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<Entry> workspaceHistory=new List<Entry>();
        int workspaceRequest;

        void LoadWorkspaceHistory()
        {
            int request=++workspaceRequest;
            ReadBackground(Store.WorkspaceHistory,rows=>{
                if(request!=workspaceRequest)return;
                workspaceHistory=rows;
                if(module=="Local" || FlowVisible)Rebuild();
            },ex=>{if(module=="Local" && request==workspaceRequest)ReportError("未能读取工作区历史会话",ex);});
        }

        IEnumerable<Entry> WorkspaceEntries(IEnumerable<Entry> visible)
        {
            var ids=new HashSet<string>();
            foreach(var item in visible)if(ids.Add(item.Id))yield return item;
            // 当前列表保留运行状态、未读标记和分支，旧记录只补缺，不能使已折入历史的父会话重新出现。
            ids.UnionWith(latest.Select(e=>e.Id));
            foreach(var item in workspaceHistory)
            {
                if(!ids.Add(item.Id) || prefs.Archived(item.Id) || prefs.HistoryOnly(item.Id,item.Turn))continue;
                prefs.ApplyReview(item);
                yield return item;
            }
        }

        string ConversationProject(Entry item)
        {
            // 自动工作树是执行目录，项目归属沿用创建会话时的仓库。移除工作树不改变归属。
            var work=book.All.LastOrDefault(w=>!String.IsNullOrEmpty(w.ThreadId) && w.ThreadId==item.Id)
                ??book.All.LastOrDefault(w=>w.Contains(item.DirectoryPath));
            string root=item.ProjectRoot;
            ChatFork fork;
            if(String.IsNullOrEmpty(root) && item.Id!=null && prefs.Forks.TryGetValue(item.Id,out fork))root=fork.ProjectRoot;
            if(work!=null && (String.IsNullOrEmpty(root) || work.Contains(root)))root=work.Repository;
            if(String.IsNullOrWhiteSpace(root) && item.Owned)root=item.DirectoryPath;
            if(String.IsNullOrWhiteSpace(root) || String.Equals(root,Path.Combine(Store.SettingsDir,"Chats"),StringComparison.OrdinalIgnoreCase))return "";
            return Store.Normalize(root.Replace('/','\\'));
        }

        string ProjectCaption(Entry entry)
        {
            var path=ConversationProject(entry);
            if(path.Length==0)return NoWorkspace;
            if(!String.IsNullOrWhiteSpace(entry.Project) && (String.Equals(path,entry.ProjectRoot,StringComparison.OrdinalIgnoreCase) ||
                String.Equals(path,entry.DirectoryPath,StringComparison.OrdinalIgnoreCase)))return entry.Project;
            var known=repo.Items.Cast<Project>().FirstOrDefault(p=>String.Equals(p.Path,path,StringComparison.OrdinalIgnoreCase));
            return known==null?Path.GetFileName(path):known.Name;
        }

        void WorkspaceGroups(StackPanel target,List<Entry> entries)
        {
            bool searching=Box("Search").Text.Trim().Length>0;
            var projects=entries.OrderByDescending(LastActivity).GroupBy(ConversationProject,StringComparer.OrdinalIgnoreCase)
                .OrderBy(group=>group.Key.Length==0);
            foreach(var group in projects)
            {
                var path=group.Key;
                var project=group.FirstOrDefault(e=>!String.IsNullOrWhiteSpace(e.ProjectRoot) &&
                    String.Equals(e.ProjectRoot,path,StringComparison.OrdinalIgnoreCase) && !String.IsNullOrWhiteSpace(e.Project));
                string title=ProjectCaption(project??group.First());
                var matches=(!searching || Matches(title+" "+path)?group.AsEnumerable():
                    group.Where(e=>Matches(IssueTitle(e)+" "+e.Title+" "+e.DirectoryPath))).ToList();
                if(matches.Count==0)continue;
                string key="Local|"+path.ToUpperInvariant();
                var header=new DockPanel{ToolTip=path.Length==0?title:path};
                header.Children.Add(FileGlyph.Folder(16,"#405669",8));
                header.Children.Add(new TextBlock{Text=title,FontSize=13,FontWeight=FontWeights.SemiBold,
                    Foreground=Ink("#273D51"),TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap});
                var rows=new StackPanel{Margin=new Thickness(18,1,0,0)};
                var section=new Expander{Style=(Style)Root.FindResource("part"),Header=header,Content=rows,
                    Margin=new Thickness(1,5,0,5),IsExpanded=searching || !foldedStates.Contains(key)};
                section.Collapsed+=(s,e)=>{if(!searching)foldedStates.Add(key);};
                section.Expanded+=(s,e)=>{if(!searching)foldedStates.Remove(key);};
                target.Children.Add(section);
                bool expanded=searching || expandedProjects.Contains(path);
                foreach(var item in matches.Take(expanded?matches.Count:RecentWorkspaceThreads))
                    WorkspaceThread(rows,item);
                if(searching || matches.Count<=RecentWorkspaceThreads)continue;
                var more=new Button{Content=expanded?"收起":"展开显示",HorizontalContentAlignment=HorizontalAlignment.Left,
                    Foreground=Ink("#697D90"),Background=Brushes.Transparent,FontSize=12,Padding=new Thickness(9,5,5,5)};
                more.Click+=(s,e)=>{if(expanded)expandedProjects.Remove(path);else expandedProjects.Add(path);Rebuild();};
                rows.Children.Add(more);
            }
        }

        void WorkspaceThread(StackPanel rows,Entry entry)
        {
            var title=IssueTitle(entry);
            var line=new DockPanel();
            var status=SessionBadge(entry,true);
            if(status!=null)
            {
                DockPanel.SetDock(status,Dock.Right);
                line.Children.Add(status);
            }
            line.Children.Add(SessionText(title,13,"#21384D",FontWeights.Normal));
            var button=new Button{Content=line,Tag=entry,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Background=chosen==entry.Id?Ink("#DCEBFA"):Brushes.Transparent,Padding=new Thickness(9,6,7,6),
                Margin=new Thickness(0,1,2,1),ToolTip=title+"\n"+(entry.SourceLabel==null?"":entry.SourceLabel+" · ")+entry.Label(Store.Now)};
            ArchiveMenu(button,entry);
            button.Click+=(s,e)=>{if(!Busy || Listing)OpenEntry(entry,true);};
            rows.Children.Add(button);
        }
    }
}
