using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace TaskCenter
{
    sealed class Workspace
    {
        public string Scope,Key,Repository,BaseRef,WorktreeRoot,RemoteName,RemoteRef,Revision,Branch,Folder,Tag,LastState,ThreadId,TurnId;
        public bool Accepted,Removed,AutoManaged,AutoReleased;
        public string ReviewedTurn,Retained,Summary;
        [ScriptIgnore] public bool Checking;
        public string State { get { return Checking?"正在检查推送":!String.IsNullOrEmpty(Retained)?"待清理":Accepted ? "已完成" : LastState=="待验收"?"待验证":LastState ?? "已准备"; } }
        public string Match { get { return Scope+"|"+Key; } }
        public bool Contains(string dir)
        {
            return !String.IsNullOrEmpty(dir) && !String.IsNullOrEmpty(Folder) &&
                (Folder.Equals(dir,StringComparison.OrdinalIgnoreCase) || dir.StartsWith(Folder+"\\",StringComparison.OrdinalIgnoreCase));
        }
        public bool Update(IEnumerable<Entry> entries)
        {
            if(Removed) return false;
            // 工单工作区绑定到会话后，不能被同目录的另一会话或维护任务接管。
            var task=entries.Where(x=>Scope!="local" && !String.IsNullOrEmpty(ThreadId)?x.Id==ThreadId:Contains(x.DirectoryPath)).OrderByDescending(x=>x.Status=="inProgress").ThenByDescending(x=>x.Start).FirstOrDefault();
            if(task==null) return false;
            string status=task.Request!=null ? "待回复" : task.Status=="inProgress" ? "AI 执行中" :
                task.Status=="completed" ? "待验收" : task.Status=="failed" ? "执行失败" : "已中断";
            if(LastState==status && ThreadId==task.Id && TurnId==task.Turn) return false;
            if(task.Status=="inProgress" || ThreadId!=task.Id || TurnId!=task.Turn) Accepted=false;
            if(task.Status=="inProgress" || TurnId!=task.Turn)Retained=null;
            ThreadId=task.Id;
            TurnId=task.Turn;
            LastState=status;
            return true;
        }
    }

    sealed class WorkspaceBook
    {
        readonly string file;
        public List<Workspace> All;
        public WorkspaceBook(string path)
        {
            file=path;
            All=File.Exists(file) ? new JavaScriptSerializer().Deserialize<List<Workspace>>(File.ReadAllText(file)) : new List<Workspace>();
            if(All==null) throw new IOException("工作区登记文件异常，请保留原文件后检查。");
        }
        public void Save()
        {
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(All),Encoding.UTF8);
            if(File.Exists(file)) File.Replace(tmp,file,null);
            else File.Move(tmp,file);
        }
    }

    static partial class Worktrees
    {
        // 通过 Git 进程的参数传值，不把任务内容或分支名拼进 shell 脚本。
        internal static string Git(string repo,params string[] args)
        {
            string exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Git","cmd","git.exe");
            if(!File.Exists(exe)) throw new FileNotFoundException("未找到 Git for Windows，请检查 Program Files 下的 Git 安装。");
            if(args.Any(x=>String.IsNullOrEmpty(x) || x.IndexOfAny(new[]{'"','\r','\n','\0'})>=0 || x.EndsWith("\\")))
                throw new ArgumentException("Git 参数不合法。");
            var start=new ProcessStartInfo(exe,"-c core.quotepath=false -c core.longpaths=true "+String.Join(" ",args.Select(x=>"\""+x+"\""))){
                WorkingDirectory=repo,UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8 };
            foreach(var name in new[]{"GIT_DIR","GIT_WORK_TREE","GIT_INDEX_FILE","GIT_COMMON_DIR"}) start.EnvironmentVariables.Remove(name);
            start.EnvironmentVariables["GIT_TERMINAL_PROMPT"]="0";
            start.EnvironmentVariables["GIT_OPTIONAL_LOCKS"]="0";
            bool remote=args[0]=="ls-remote" || args[0]=="fetch";
            if(remote)
            {
                start.EnvironmentVariables["GCM_INTERACTIVE"]="Never";
                start.EnvironmentVariables["GIT_ALLOW_PROTOCOL"]="http:https:ssh:git:file";
            }
            using(var p=Process.Start(start))
            {
                var stdout=p.StandardOutput.ReadToEndAsync();
                var stderr=p.StandardError.ReadToEndAsync();
                if(remote && !p.WaitForExit(18000))
                {
                    try{p.Kill();}catch(Exception){}
                    throw new IOException("远程仓库查询超时。");
                }
                p.WaitForExit();
                if(p.ExitCode!=0) throw new IOException("Git 操作失败。\n"+stderr.Result.Trim());
                return stdout.Result.TrimEnd('\r','\n');
            }
        }
        static bool Same(string a,string b)
        {
            return Path.GetFullPath(a).TrimEnd('\\').Equals(Path.GetFullPath(b).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);
        }
        public static bool HasRepository(string path)
        {
            if(String.IsNullOrWhiteSpace(path) || !Directory.Exists(path))return false;
            var meta=Path.Combine(path,".git");
            return Directory.Exists(meta) || File.Exists(meta);
        }
        public static string Root(string folder)
        {
            if(!Directory.Exists(folder) || !Path.IsPathRooted(folder)) throw new ArgumentException("请选择本地 Git 仓库。");
            var root=Path.GetFullPath(Git(folder,"rev-parse","--show-toplevel"));
            if(!Same(root,folder)) throw new ArgumentException("请选择仓库的根目录。");
            return root;
        }
        public static string[] Branches(string repo)
        {
            Root(repo);
            return Git(repo,"for-each-ref","--format=%(refname)","refs/heads","refs/remotes").Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries)
                .Where(s=>!s.EndsWith("/HEAD")).ToArray();
        }
        internal static string ValidateRoot(string path,string repo)
        {
            if(!Regex.IsMatch(path??"", @"^[A-Za-z]:[\\/]"))throw new IOException("请选择本地文件夹。");
            var folder=new DirectoryInfo(Path.GetFullPath(path));
            if(!folder.Exists)throw new IOException("工作区存放目录不可用，请重新选择。");
            for(var part=folder;part!=null;part=part.Parent)
            {
                CheckLink(part.FullName);
                if(!String.IsNullOrEmpty(repo) && Same(part.FullName,repo) || part.Name.Equals(".git",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请在基准项目和 Git 元数据目录之外选择存放位置。");
            }
            return folder.FullName;
        }
        static string Parent(Workspace w)
        {
            string repo=w.Repository;
            if(!String.IsNullOrWhiteSpace(w.WorktreeRoot))return ValidateRoot(w.WorktreeRoot,repo);
            var parent=Directory.GetParent(repo);
            if(parent==null) throw new IOException("仓库不能位于盘符根目录。");
            return Path.Combine(parent.FullName,"CodexWorktrees");
        }
        static string Target(Workspace w)
        {
            if(!JiraClient.ValidKey(w.Key) || !Regex.IsMatch(w.Tag??"",@"\A[0-9a-f]{10}\z")) throw new IOException("工作区编号无效。");
            return Path.Combine(Parent(w),w.Key+"-"+w.Tag);
        }
        static void CheckLink(string folder)
        {
            if(Directory.Exists(folder) && (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("工作区路径是链接或目录联接，已停止操作。");
        }
        public static Workspace Plan(string repo,string basis,string scope,string key,string worktreeRoot=null)
        {
            repo=Root(repo);
            if(!Branches(repo).Contains(basis)) throw new IOException("请选择本地分支或已获取的远端跟踪分支。");
            var w=new Workspace {Repository=repo,WorktreeRoot=worktreeRoot,BaseRef=basis,Key=key,Scope=scope,Tag=Guid.NewGuid().ToString("N").Substring(0,10)};
            var target=ResolveBase(repo,basis);
            w.RemoteName=target.Name;w.RemoteRef=target.Reference;
            w.Folder=Target(w);
            w.Branch="codex/"+key+"-"+w.Tag;
            return w;
        }
        #if TEST
        public static void Create(Workspace w)
        {
            CheckLink(Parent(w));
            if(!Same(w.Folder,Target(w)) || Directory.Exists(w.Folder) || File.Exists(w.Folder)) throw new IOException("工作区路径已占用。");
            var remote=RemoteFor(w);
            Git(w.Repository,"fetch","--no-tags","--no-recurse-submodules","--no-write-fetch-head",remote.Name,remote.Reference);
            var latest=remote.ReadHead(w.Repository);
            Directory.CreateDirectory(Parent(w));
            Git(w.Repository,"worktree","add","--no-track","-b",w.Branch,w.Folder,latest);
            ConfirmCreation(w);
        }
        #endif
        public static void Verify(Workspace w)
        {
            if(w.Removed || !Same(w.Folder,Target(w)) || w.Branch!="codex/"+w.Key+"-"+w.Tag)
                throw new IOException("不是本工具登记的独立工作区。");
            CheckLink(Parent(w));
            CheckLink(w.Folder);
            if(!File.Exists(Path.Combine(w.Folder,".git")) || Same(w.Folder,w.Repository)) throw new IOException("工作区已移除或登记不符。");
            Root(w.Folder);
            string[] worktrees=Git(w.Repository,"worktree","list","--porcelain","-z").Split('\0');
            if(!worktrees.Any(x=>x.StartsWith("worktree ") && Same(x.Substring(9),w.Folder)) ||
               Git(w.Folder,"branch","--show-current")!=w.Branch ||
               !Same(Git(w.Folder,"rev-parse","--path-format=absolute","--git-common-dir"),
                     Git(w.Repository,"rev-parse","--path-format=absolute","--git-common-dir")))
                throw new IOException("工作区已切换分支或 Git 登记发生变化，已停止操作。");
        }
        #if TEST
        public static void Restore(Workspace w)
        {
            if(!w.Removed || !w.AutoReleased || !w.AutoManaged || !Same(w.Folder,Target(w)) || w.Branch!="codex/"+w.Key+"-"+w.Tag)
                throw new IOException("无法恢复该工作区。");
            CheckLink(Parent(w));
            CheckLink(w.Folder);
            if(Directory.Exists(w.Folder) || File.Exists(w.Folder))throw new IOException("原工作区目录已被占用。");
            Root(w.Repository);
            Git(w.Repository,"rev-parse","--verify","refs/heads/"+w.Branch+"^{commit}");
            Git(w.Repository,"worktree","add","--",w.Folder,w.Branch);
        }
        #endif
        // 只使用实时查询到的远端分支。远端跟踪引用可能过期，不能单独作为删除依据。
        public static string PushWarning(Workspace w,string preview)
        {
            string head=preview.Split('\n')[0];
            var repo=w.Repository;
            try
            {
                var upstream=Git(repo,"for-each-ref","--format=%(upstream:remotename)%09%(upstream:remoteref)","refs/heads/"+w.Branch).Split('\t');
                var names=Git(repo,"remote").Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                if(names.Length==0)return "没有配置远程仓库，未能确认推送";
                string remote=upstream[0];
                if(remote=="" && w.BaseRef.StartsWith("refs/remotes/"))remote=w.BaseRef.Substring(13).Split('/')[0];
                if(remote=="")remote=names.Contains("origin")?"origin":names.Length==1?names[0]:"";
                if(!names.Contains(remote) || !Regex.IsMatch(remote,@"^[a-zA-Z0-9_][a-zA-Z0-9_.-]*$"))return "找不到对应的远程仓库";
                var branches=Git(repo,"ls-remote","--heads","--refs",remote).Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries)
                    .Select(x=>x.Split('\t')).Where(x=>x.Length==2 && x[1].StartsWith("refs/heads/") && Regex.IsMatch(x[0],@"^[a-f0-9]{40,64}$")).ToArray();
                if(branches.Any(x=>x[0]==head))return "";
                var refs=new HashSet<string>{"refs/heads/"+w.Branch,upstream.Length>1?upstream[1]:""};
                if(w.BaseRef.StartsWith("refs/heads/"))refs.Add(w.BaseRef);
                if(w.BaseRef.StartsWith("refs/remotes/"+remote+"/"))refs.Add("refs/heads/"+w.BaseRef.Substring(14+remote.Length));
                foreach(var pair in branches.Where(x=>refs.Contains(x[1])))
                {
                    try{if(Git(repo,"merge-base",head,pair[0])==head)return "";}catch(IOException){}
                }
                return "未在远端确认本地提交 "+head.Substring(0,10)+"，请先推送";
            }
            catch(Exception ex)
            {
#if TEST
                return "推送检查异常 "+ex.Message;
#else
                return ex is TimeoutException?"远端响应超时":"无法核对远端，请检查网络和仓库权限后重试";
#endif
            }
        }
        public static string ValidateRelease(Workspace w)
        {
            if(w.Removed)throw new IOException("没有自动清理此目录的记录");
            var preview=Inspect(w);
            if(preview.Split('\n').Skip(1).Any(x=>x!=""))throw new IOException("有 Git 忽略的本地文件，请先检查");
            var warning=PushWarning(w,preview);
            if(warning!="")throw new IOException(warning);
            return preview;
        }
        public static string Inspect(Workspace w)
        {
            Verify(w);
            if(ChatView.InUse(w)) throw new IOException("请等待工作区内对话执行完成。");
            if(Store.HistoryAvailable && Store.Load().Current.Any(x=>(x.Status=="inProgress" || x.Request!=null) && (w.Contains(x.DirectoryPath) || x.Id==w.ThreadId))) throw new IOException("工作区内还有运行中的会话，暂不能移除。");
            string changes=Git(w.Folder,"status","--porcelain","--untracked-files=all","--ignore-submodules=none");
            if(changes!="") throw new IOException("有未提交或未跟踪的文件，请先检查、提交并推送。\n"+String.Join("\n",changes.Split('\n').Take(6)));
            string ignored=Git(w.Folder,"ls-files","--others","--ignored","--exclude-standard","--directory");
            return Git(w.Folder,"rev-parse","HEAD")+"\n"+ignored;
        }
        public static void Remove(Workspace w,string preview)
        {
            if(Inspect(w)!=preview) throw new IOException("工作区在确认期间发生变化，已停止移除。");
            // 不强制删除，不清除其他工作区，不删除保留提交的任务分支。
            Git(w.Repository,"worktree","remove","--",w.Folder);
        }
    }
}
