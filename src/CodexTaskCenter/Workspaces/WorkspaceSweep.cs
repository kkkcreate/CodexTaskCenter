using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TaskCenter
{
    // 确认框只展示扫描快照。清理时按同一条登记重新验证，绝不靠目录名遍历删除。
    internal sealed class WorkspaceSweep
    {
        internal readonly Workspace Work;
        internal readonly bool Orphan;
        internal string Kind {get;private set;}
        internal string Blocked {get;private set;}
        readonly string root,identity;
        readonly Workspace target;
        readonly Entry[] history;
        string snapshot;
        static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
        const string MissingTree="Git 登记残留";

        WorkspaceSweep(Workspace work,string folder,bool orphan,Entry[] history=null)
        {
            Work=work;root=folder;Orphan=orphan;
            this.history=history;
            Kind=orphan?"孤立工作树":"工作树";
            identity=Identity();
            // 不改写业务对象的移除标记。后续 Git 命令始终使用最初确认的路径和分支。
            target=new Workspace{Repository=work.Repository,WorktreeRoot=work.WorktreeRoot,Folder=work.Folder,Key=work.Key,Tag=work.Tag,
                Branch=work.Branch,BaseRef=work.BaseRef,RemoteName=work.RemoteName,RemoteRef=work.RemoteRef,Revision=work.Revision,
                Scope=work.Scope,ThreadId=work.ThreadId,TurnId=work.TurnId};
        }
        string Identity()
        {
            var w=Work;
            return String.Join("\0",w.Repository,w.WorktreeRoot,w.Folder,w.Key,w.Tag,w.Branch,w.BaseRef,w.RemoteName,
                w.RemoteRef,w.Scope,w.ThreadId,w.TurnId,w.Removed.ToString(),w.Revision);
        }
        static string LocalPath(string value)
        {
            if(!Regex.IsMatch(value??"",@"^[a-zA-Z]:[\\/]"))return null;
            try{return Path.GetFullPath(value).TrimEnd('\\');}
            catch(ArgumentException){return null;}
            catch(NotSupportedException){return null;}
            catch(IOException){return null;}
        }
        static void ValidateSource(string repo,string root)
        {
            if(String.IsNullOrEmpty(root) || Directory.GetParent(root)==null || Directory.GetParent(repo)==null)
                throw new IOException("请选择专用的工作区目录。");
            Worktrees.ValidateRoot(repo,null);
            Worktrees.ValidateRoot(root,repo);
            var meta=Path.Combine(repo,".git");
            if(!Directory.Exists(meta) || (File.GetAttributes(meta)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("无法核实源仓库的 Git 目录。");
            for(var dir=new DirectoryInfo(root);dir!=null;dir=dir.Parent)
                if(Worktrees.HasRepository(dir.FullName))throw new IOException("工作区存放目录位于其他仓库内。");
            Worktrees.Root(repo);
        }
        // 除了 Git 创建证据，必须有唯一的本工具会话明确使用过同一目录和任务分支。
        static Entry Owner(Workspace w,Entry[] entries)
        {
            var matches=entries.Where(entry=>entry!=null && Paths.Equals(LocalPath(entry.DirectoryPath),w.Folder)).Take(2).ToArray();
            if(matches.Length!=1)return null;
            var e=matches[0];
            if(e.Originator!="codex_task_center" && !(e.Owned && String.IsNullOrWhiteSpace(e.Originator)) ||
                !e.Ended || e.Request!=null || String.IsNullOrEmpty(e.Id) || String.IsNullOrEmpty(e.Turn) ||
                e.GitBranch!=w.Branch && e.GitBranch!="refs/heads/"+w.Branch || e.Issue!=null && e.Issue.Key!=w.Key)return null;
            return e;
        }
        static Workspace OrphanTree(string repo,string root,string path,Lazy<Entry[]> entries)
        {
            string name=Path.GetFileName(path);
            var match=Regex.Match(name,@"\A([A-Z][A-Z0-9_]*-[0-9]+)-([a-f0-9]{10})\z");
            if(!match.Success || !Paths.Equals(Path.GetDirectoryName(path),root) || !Directory.Exists(path))return null;
            var w=new Workspace{Repository=repo,WorktreeRoot=root,Folder=path,Key=match.Groups[1].Value,Tag=match.Groups[2].Value,
                Scope="local",Branch="codex/"+name,BaseRef=Worktrees.Git(repo,"symbolic-ref","HEAD")};
            var owner=Owner(w,entries.Value);
            if(owner==null)return null;
            w.ThreadId=owner.Id;w.TurnId=owner.Turn;w.Summary=owner.Title;
            if(owner.Issue!=null && !String.IsNullOrEmpty(owner.Issue.Scope))w.Scope=owner.Issue.Scope;
            var remote=Worktrees.RemoteFor(w);
            w.RemoteName=remote.Name;w.RemoteRef=remote.Reference;
            w.Revision=Worktrees.Git(repo,"rev-parse","--verify","refs/heads/"+w.Branch+"^{commit}");
            return CreatedHere(w)?w:null;
        }
        static bool CreatedHere(Workspace w)
        {
            // 本工具以远端原始提交号新建无上游分支。无创建记录、分支移动过或设置了上游均不能推断为孤树。
            string branch="refs/heads/"+w.Branch;
            return Worktrees.Git(w.Repository,"reflog","show","--format=%H%x09%gs",branch)==w.Revision+"\tbranch: Created from "+w.Revision &&
                Worktrees.Git(w.Repository,"for-each-ref","--format=%(upstream)",branch)=="";
        }
        internal static WorkspaceSweep[] Scan(string root,Workspace[] registered,string[] repositories,Func<Workspace,string> block,Entry[] history=null)
        {
            if(block==null)throw new ArgumentNullException("block");
            var output=new List<WorkspaceSweep>();
            var entries=new Lazy<Entry[]>(()=>history??Store.WorkspaceHistory().ToArray());
            var records=registered.Where(w=>w!=null).ToArray();
            var known=records.Select(w=>w.Folder).Concat(records.SelectMany(w=>w.AddedTrees??new List<ExtraTree>())
                .Where(x=>x!=null).Select(x=>x.Folder)).ToLookup(LocalPath,Paths);
            foreach(string repo in repositories.Concat(records.Select(w=>w.Repository)).Select(LocalPath).Where(p=>p!=null).Distinct(Paths))
            {
                string folder=String.IsNullOrWhiteSpace(root)?Path.Combine(Path.GetDirectoryName(repo)??"","CodexWorktrees"):LocalPath(root);
                if(String.IsNullOrEmpty(folder))continue;
                var items=records.Where(w=>Paths.Equals(LocalPath(w.Repository),repo) &&
                    Paths.Equals(Path.GetDirectoryName(LocalPath(w.Folder)),folder)).Select(w=>new WorkspaceSweep(w,folder,false)).ToList();
                HashSet<string> listed;
                try
                {
                    ValidateSource(repo,folder);
                    listed=Worktrees.TreePaths(repo);
                }
                catch(Exception ex)
                {
                    foreach(var item in items.Where(x=>!x.Work.Removed)){item.Blocked=Reason(ex);output.Add(item);}
                    continue;
                }
                foreach(string path in listed.Where(p=>!Paths.Equals(p,repo) && !known.Contains(p)))
                {
                    try
                    {
                        var orphan=OrphanTree(repo,folder,path,entries);
                        if(orphan!=null)items.Add(new WorkspaceSweep(orphan,folder,true,history));
                    }
                    catch(IOException){/* 无法核对程序创建记录，不接管该工作树。 */}
                }
                foreach(var item in items)
                {
                    var w=item.Work;
                    try
                    {
                        if(w.Removed && !listed.Contains(w.Folder) && !Exists(w.Folder))continue;
                        if(known[LocalPath(w.Folder)].Count()>1)throw new IOException("此目录有多条登记，无法确定归属。");
                        item.Inspect(block,false);
                    }
                    catch(Exception ex){item.Blocked=Reason(ex);}
                    output.Add(item);
                }
            }
            return output.ToArray();
        }
        static string Reason(Exception ex)
        {
            string text=TaskNotice.Clean(ex.Message).Split('\r','\n')[0];
            return String.IsNullOrEmpty(text)?"无法核对工作区，已保留。":text;
        }
        static bool Exists(string path)
        {
            FileAttributes attr;
            try{attr=File.GetAttributes(path);}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
            if((attr&FileAttributes.ReparsePoint)!=0)throw new IOException("路径包含链接或目录联接。");
            return true;
        }
        static void VerifyContents(string path,bool admin)
        {
            var pending=new Stack<string>();
            pending.Push(path);
            while(pending.Count!=0)
            {
                foreach(var file in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    var attr=File.GetAttributes(file);
                    if((attr&FileAttributes.ReparsePoint)!=0)throw new IOException("含链接或目录联接，已保留。");
                    string name=file.Substring(path.Length+1);
                    if(admin && !Regex.IsMatch(name,@"\A(?:HEAD|ORIG_HEAD|FETCH_HEAD|COMMIT_EDITMSG|commondir|gitdir|index|logs|logs\\HEAD|refs)\z"))
                        throw new IOException("Git 登记含锁、未结束的操作或其他本地数据。");
                    if(!admin && Paths.Equals(Path.GetFileName(file),".git") && (name!=".git" || (attr&FileAttributes.Directory)!=0))
                        throw new IOException("工作区内存在其他仓库。");
                    if((attr&FileAttributes.Directory)!=0)pending.Push(file);
                }
            }
        }
        void Guard(Func<Workspace,string> block)
        {
            if(block==null || identity!=Identity())throw new IOException("工作区登记已变化，请重新扫描。");
            string reason=block(Work);
            if(!String.IsNullOrEmpty(reason))throw new IOException(reason);
            if(identity!=Identity() || ChatView.InUse(Work))throw new IOException("工作区已变化或正在使用。");
        }
        string ReadState(out string head,out bool exists,out bool listed)
        {
            var w=target;
            string repo=w.Repository,path=w.Folder,name=w.Key+"-"+w.Tag;
            if(!JiraClient.ValidKey(w.Key) || !Regex.IsMatch(w.Tag??"",@"\A[a-f0-9]{10}\z") || w.Branch!="codex/"+name ||
                !Paths.Equals(repo,LocalPath(repo)) || !Paths.Equals(path,Path.Combine(root,name)) ||
                String.IsNullOrEmpty(w.BaseRef) || Work.Extra!=null || Paths.Equals(repo,path) || w.Contains(repo))
                throw new IOException("工作区路径或任务分支与登记不符。");
            ValidateSource(repo,root);
            string expected=String.IsNullOrWhiteSpace(w.WorktreeRoot)?Path.Combine(Path.GetDirectoryName(repo),"CodexWorktrees"):LocalPath(w.WorktreeRoot);
            if(!Paths.Equals(root,expected) || Orphan && !CreatedHere(w))throw new IOException("无法确认工作区的创建来源。");
            exists=Exists(path);
            if(exists && !Directory.Exists(path))throw new IOException("工作区路径已被文件占用。");
            listed=Worktrees.TreePaths(repo).Contains(path);
            string admin=Path.Combine(repo,".git","worktrees",name);
            if(Orphan && (!listed || !exists))throw new IOException("未登记工作树已变化。");
            bool hasAdmin=Exists(Path.GetDirectoryName(admin)) && Exists(admin);
            if(hasAdmin!=listed || listed && !Directory.Exists(admin))
                throw new IOException("工作区的 Git 登记不一致。");
            if(listed)
            {
                VerifyContents(admin,true);
                if(File.ReadAllText(Path.Combine(admin,"HEAD")).Trim()!="ref: refs/heads/"+w.Branch ||
                    !Paths.Equals(LocalPath(File.ReadAllText(Path.Combine(admin,"gitdir")).Trim()),Path.Combine(path,".git")) ||
                    File.ReadAllText(Path.Combine(admin,"commondir")).Trim().Replace('\\','/')!="../.." ||
                    !File.Exists(Path.Combine(admin,"index")))throw new IOException("任务分支、索引或 Git 登记已变化。");
                if(exists)
                {
                    string link=Path.Combine(path,".git");
                    if(!Exists(link) || !File.Exists(link) || !Paths.Equals(LocalPath(Worktrees.Git(path,"rev-parse","--absolute-git-dir")),admin))
                        throw new IOException("工作树不再指向本次登记。");
                }
                if(Worktrees.Git(repo,"--git-dir="+admin,"ls-files","-v","-z").Split('\0').Any(x=>x.Length!=0 && !x.StartsWith("H ")))
                    throw new IOException("工作树有隐藏修改或特殊索引标记。");
            }
            head=Worktrees.Git(repo,"rev-parse","--verify","refs/heads/"+w.Branch+"^{commit}");
            string message=Path.Combine(admin,"COMMIT_EDITMSG");
            if(listed && File.Exists(message) && File.ReadAllText(message).TrimEnd('\r','\n')!=Worktrees.Git(repo,"log","-1","--format=%B",head))
                throw new IOException("Git 登记含未完成的提交说明。");
            Kind=listed?(exists?(Orphan?"孤立工作树":"工作树"):MissingTree):(exists?"空目录":"登记残留");
            if(!exists && listed && Worktrees.Git(repo,"--git-dir="+admin,"diff-index","--cached","--ignore-submodules=none","--name-only",head,"--")!="")
                throw new IOException("目录已不存在，但 Git 登记仍有暂存改动。");
            return String.Join("\0",Kind,head,exists?Directory.GetCreationTimeUtc(path).Ticks.ToString():"",
                listed?Directory.GetCreationTimeUtc(admin).Ticks.ToString():"");
        }
        void Inspect(Func<Workspace,string> block,bool clean)
        {
            Guard(block);
            string head,preview=null;
            bool exists,listed;
            string state=ReadState(out head,out exists,out listed);
            if(clean && state!=snapshot)throw new IOException("确认期间工作区发生变化，请重新扫描。");
            var w=target;
            if(exists || !listed)
            {
                var check=Worktrees.CheckRelease(w);
                if(check.HasIgnoredFiles)throw new IOException(Worktrees.ReleaseCheck.IgnoredReason);
                if(!String.IsNullOrEmpty(check.Warning))throw new IOException(check.Warning);
                preview=check.Snapshot;
                if(preview!=(listed?head+"\n":""))throw new IOException("检查期间工作区已变化。");
            }
            if(!listed || !exists)Worktrees.RequirePublished(w,head);
            if(clean)
            {
                // 远程核对可能耗时，清理前复核活动、链接、分支、目录身份和暂存索引。
                if(Orphan)
                {
                    var owner=Owner(w,history??Store.WorkspaceHistory().ToArray());
                    if(owner==null || w.ThreadId!=owner.Id || w.TurnId!=owner.Turn)throw new IOException("未登记工作树的会话来源已变化。");
                }
                Guard(block);
                if(ReadState(out head,out exists,out listed)!=snapshot)throw new IOException("检查期间工作区发生变化，已停止清理。");
            }
            if(exists)VerifyContents(w.Folder,false);
            if(!clean){snapshot=state;return;}
            if(preview!=null)Worktrees.Remove(w,preview);
            else
            {
                // 目录已丢失时，只注销刚才核对过的这一条 Git 登记，保留所有分支和其他工作树。
                if(Exists(w.Folder))throw new IOException("目录已重新出现，已停止清理。");
                Worktrees.Git(w.Repository,"worktree","remove","--",w.Folder);
                if(!Worktrees.AlreadyReleased(w))throw new IOException("无法确认 Git 是否已注销此登记。");
            }
        }
        internal void Clean(Func<Workspace,string> block)
        {
            if(snapshot==null || Blocked!=null)throw new IOException(Blocked??"未通过工作区检查。");
            Inspect(block,true);
        }
    }

    static partial class Worktrees
    {
        internal static void RequirePublished(Workspace w,string head)
        {
            string warning=PushWarning(w,head);
            if(!String.IsNullOrEmpty(warning))throw new IOException(warning);
        }
    }
}
