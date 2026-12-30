using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace TaskCenter
{
    sealed class Workspace
    {
        public string Scope,Key,Repository,BaseRef,WorktreeRoot,RemoteName,RemoteRef,Revision,Branch,Folder,Tag,LastState,ThreadId,TurnId;
        public bool Accepted,Removed,AutoManaged,AutoReleased;
        public string ReviewedTurn,Retained,Summary;
        public bool AwaitDeployment,AwaitOnline;
        // 验证绑定到工作区的具体版本。修复产生新会话轮次时仍需沿用上次核对的版本。
        public DeliverySnapshot LocalSnapshot;
        public bool NeedsLocalCheck;
        public string[] LocalCheckFiles;
        public string LocalCheckTarget,LocalCheckReport,LocalCheckTurn;
        public ReviewRecord LastReview;
        public DeploymentRecord LocalCheckJob;
        public List<ExtraTree> AddedTrees=new List<ExtraTree>();
        [ScriptIgnore] internal ExtraTree Extra;
        [ScriptIgnore] public string DeliveryStage;
        [ScriptIgnore] public bool Checking;
        public string State { get { return DeliveryStage??(Checking?"正在检查推送":NeedsLocalCheck && LastState=="待验收"?"待本地验证":AwaitOnline?"待验证":AwaitDeployment?"待部署":!String.IsNullOrEmpty(Retained)?"待清理":Accepted ? "已完成" : LastState=="待验收"?"待验证":LastState ?? "已准备"); } }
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
            if(task.Status=="inProgress" || TurnId!=task.Turn){Retained=null;AwaitOnline=AwaitDeployment=false;}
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
            bool remote=args[0]=="ls-remote" || args[0]=="fetch" || args[0]=="push";
            if(remote)
            {
                start.EnvironmentVariables["GCM_INTERACTIVE"]="Never";
                start.EnvironmentVariables["GIT_ALLOW_PROTOCOL"]="http:https:ssh:git:file";
            }
            using(var p=Process.Start(start))
            {
                var stdout=p.StandardOutput.ReadToEndAsync();
                var stderr=p.StandardError.ReadToEndAsync();
                if(remote && !p.WaitForExit(args[0]=="push"?120000:18000))
                {
                    try{p.Kill();}catch(Exception){}
                    throw new IOException("远程仓库查询超时。");
                }
                p.WaitForExit();
                if(p.ExitCode==1 && args[0]=="merge-tree")
                {
                    // 合并预检只写入 Git 对象，冲突时不修改工作目录，也不把冲突标记写进用户文件。
                    var paths=stdout.Result.Split(new[]{"\0\0"},StringSplitOptions.None)[0].Split('\0').Skip(1).Where(x=>x.Length!=0).Distinct();
                    throw new IOException("自动合并遇到冲突，请确认双方改动应如何保留。工作区和本地提交已保留。\n"+String.Join("\n",paths));
                }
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
        static string FetchLatest(Workspace w,CancellationToken stop)
        {
            var remote=RemoteFor(w);
            for(int attempt=0;attempt<2;attempt++)
            {
                stop.ThrowIfCancellationRequested();
                // 只补齐提交对象，忽略远端自定义的抓取映射，避免改写源仓库已有的分支引用。
                Git(w.Repository,"fetch","--no-tags","--no-recurse-submodules","--no-write-fetch-head","--refmap=",remote.Name,remote.Reference);
                stop.ThrowIfCancellationRequested();
                var latest=remote.ReadHead(w.Repository);
                try{Git(w.Repository,"cat-file","-e",latest+"^{commit}");return latest;}
                catch(IOException){if(attempt>0)throw;}
            }
            throw new IOException("未能取得远端最新提交，请重试。");
        }
        public static void Create(Workspace w,CancellationToken stop=default(CancellationToken))
        {
            PlanSafety(w,false);
            var latest=FetchLatest(w,stop);
            stop.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Parent(w));
            PlanSafety(w,false);
            stop.ThrowIfCancellationRequested();
            Git(w.Repository,"worktree","add","--no-track","-b",w.Branch,w.Folder,latest);
            try{ConfirmCreation(w);}
            catch(IOException ex){throw new IOException("已检出工作区，但未通过校验，目录已保留。\n"+w.Folder+"\n"+ex.Message,ex);}
        }
        // 旧版可能已检出文件但未完成校验。只提示同仓库、同工单、同存放位置的未登记目录。
        internal static Workspace RecoveryCandidate(Workspace plan,string[] registered)
        {
            if(plan.Scope=="local")return null;
            var matches=new List<Workspace>();
            foreach(var line in Git(plan.Repository,"worktree","list","--porcelain","-z").Split('\0'))
            {
                if(!line.StartsWith("worktree "))continue;
                var folder=Path.GetFullPath(line.Substring(9));
                string name=Path.GetFileName(folder);
                if(!Regex.IsMatch(name,"^"+Regex.Escape(plan.Key)+"-[0-9a-f]{10}$") ||
                    registered.Any(p=>!String.IsNullOrEmpty(p) && Same(folder,p)) || !Same(folder,Path.Combine(Parent(plan),name)))continue;
                var found=new Workspace{Repository=plan.Repository,Key=plan.Key,Tag=name.Substring(name.Length-10),Scope=plan.Scope,
                    Folder=folder,Branch="codex/"+name,BaseRef=plan.BaseRef,WorktreeRoot=plan.WorktreeRoot,RemoteName=plan.RemoteName,RemoteRef=plan.RemoteRef};
                try
                {
                    Verify(found);
                    if(Git(folder,"status","--porcelain")=="" && !ChatView.InUse(found))matches.Add(found);
                }
                catch(IOException){}
            }
            return matches.Count==1?matches[0]:null;
        }
        internal static void Recover(Workspace w)
        {
            ConfirmCreation(w);
            if(Inspect(w)!=w.Revision+"\n")throw new IOException("目录包含本地文件，未接入已有工作区。");
        }
        public static void Verify(Workspace w)
        {
            VerifyWorkspace(w,false);
        }
        // 本地运行和会话允许在已包含任务提交的基准分支上继续。交付、恢复和清理始终校验登记分支。
        internal static string VerifyForUse(Workspace w)
        {
            return VerifyWorkspace(w,true);
        }
        static string VerifyWorkspace(Workspace w,bool localUse)
        {
            if(w.Extra!=null){VerifyExtra(w);return w.Branch;}
            if(w.Removed || !Same(w.Folder,Target(w)) || w.Branch!="codex/"+w.Key+"-"+w.Tag)
                throw new IOException("不是本工具登记的独立工作区。");
            return VerifyRegistration(w,localUse);
        }
        static string VerifyRegistration(Workspace w,bool localUse=false)
        {
            CheckLink(Parent(w));
            CheckLink(w.Folder);
            if(!File.Exists(Path.Combine(w.Folder,".git")) || Same(w.Folder,w.Repository)) throw new IOException("工作区已移除或登记不符。");
            if((File.GetAttributes(Path.Combine(w.Folder,".git"))&FileAttributes.ReparsePoint)!=0)throw new IOException("工作区的 Git 登记文件是链接，已停止操作。");
            Root(w.Folder);
            string[] worktrees=Git(w.Repository,"worktree","list","--porcelain","-z").Split('\0');
            if(!worktrees.Any(x=>x.StartsWith("worktree ") && Same(x.Substring(9),w.Folder)) ||
               !Same(Git(w.Folder,"rev-parse","--path-format=absolute","--git-common-dir"),
                     Git(w.Repository,"rev-parse","--path-format=absolute","--git-common-dir")))
                throw new IOException("工作区的 Git 登记与源项目不符，已停止操作。");
            var branch=Git(w.Folder,"branch","--show-current");
            if(branch==w.Branch)return branch;
            if(branch.Length==0)throw new IOException("工作区处于分离 HEAD 状态，请先确认并切回任务分支 "+w.Branch+"。");
            string reference="refs/heads/"+branch;
            if(localUse && w.Scope!="local" && !String.IsNullOrEmpty(w.Scope) && reference==(String.IsNullOrEmpty(w.RemoteRef)?w.BaseRef:w.RemoteRef))
            {
                string tip=Git(w.Folder,"rev-parse","--verify","refs/heads/"+w.Branch+"^{commit}");
                if(Git(w.Folder,"merge-base",tip,"HEAD")==tip && Git(w.Folder,"branch","--show-current")==branch)
                    return branch;
                throw new IOException("当前基准分支 "+branch+" 未完整包含任务分支 "+w.Branch+" 的提交，请先核对工作区。");
            }
            throw new IOException("工作区当前分支为 "+branch+"，此操作要求任务分支 "+w.Branch+"。请核对并手动切换，现有文件和提交均已保留。");
        }
        // 只认原会话的目录和任务分支。磁盘目录丢失而 Git 仍有登记时，保留原登记和分支，另开独立目录。
        static bool StaleTree(Workspace w)
        {
            string branch="branch refs/heads/"+w.Branch;
            var records=Git(w.Repository,"worktree","list","--porcelain","-z").Split(new[]{"\0\0"},StringSplitOptions.RemoveEmptyEntries);
            foreach(string record in records)
            {
                var fields=record.Split('\0');
                if(!fields[0].StartsWith("worktree ",StringComparison.Ordinal))throw new IOException("无法识别工作树登记。");
                if(!Same(fields[0].Substring(9),w.Folder))
                {
                    if(fields.Contains(branch))throw new IOException("任务分支正在其他工作区使用，请先核对目录。");
                    continue;
                }
                if(!fields.Contains(branch) || !fields.Any(x=>x.StartsWith("prunable ",StringComparison.Ordinal)) ||
                    fields.Any(x=>x=="locked" || x.StartsWith("locked ",StringComparison.Ordinal)))
                    throw new IOException("原工作树仍被占用、锁定或分支不符，未改动 Git 登记。");
                return true;
            }
            return false;
        }
        public static Workspace Restore(Workspace w,CancellationToken stop=default(CancellationToken))
        {
            if(!w.AutoManaged || w.Removed && !w.AutoReleased)throw new IOException("无法恢复该工作区。");
            CheckTreeTarget(w);
            // 上一次可能已完成检出，却在写回登记前退出。只接回能验证归属、分支和远端版本的原工作树。
            if(!MissingDirectory(w.Folder) && File.Exists(Path.Combine(w.Folder,".git")))
            {
                VerifyRegistration(w);
                Latest(w);
                return w;
            }
            PlanSafety(w,true);
            bool stale=StaleTree(w);
            string branch="refs/heads/"+w.Branch;
            bool exists=Git(w.Repository,"for-each-ref","--format=%(refname)",branch).Split('\n').Contains(branch);
            if(!exists && (!w.Removed || !w.AutoReleased || stale || w.Scope=="local"))
                throw new IOException("原任务分支已不存在，无法核实提交，请检查原仓库。");
            string head=exists?Git(w.Repository,"rev-parse","--verify",branch+"^{commit}"):null;
            string latest=FetchLatest(w,stop);
            string common=exists?Git(w.Repository,"merge-base",head,latest):null;
            if(common!=head && common!=latest)throw new IOException("任务分支与远端已分叉，请先处理。");
            PlanSafety(w,true);
            stop.ThrowIfCancellationRequested();
            if(stale || !exists)
            {
                // 只在新路径上创建新分支，任务分支领先时沿用其提交。不强制注销或覆盖旧目录。
                var next=new Workspace{Repository=w.Repository,WorktreeRoot=w.WorktreeRoot,Scope=w.Scope,Key=w.Key,
                    Summary=w.Summary,BaseRef=w.BaseRef,RemoteName=w.RemoteName,RemoteRef=w.RemoteRef,ThreadId=w.ThreadId,
                    TurnId=w.TurnId,AutoManaged=true,Tag=Guid.NewGuid().ToString("N").Substring(0,10),Revision=latest};
                next.Branch="codex/"+next.Key+"-"+next.Tag;
                next.Folder=Target(next);
                PlanSafety(next,false);
                stop.ThrowIfCancellationRequested();
                Git(w.Repository,"worktree","add","--no-track","-b",next.Branch,next.Folder,common==latest?head:latest);
                w=next;
            }
            else
            {
                Git(w.Repository,"worktree","add","--",w.Folder,w.Branch);
                if(common!=latest)
                {
                    VerifyRegistration(w);
                    if(Git(w.Folder,"status","--porcelain")!="" || Git(w.Folder,"rev-parse","HEAD")!=head)
                        throw new IOException("恢复的工作区已变化，未执行快进。");
                    Git(w.Folder,"merge","--ff-only",latest);
                }
            }
            VerifyRegistration(w);
            Latest(w);
            return w;
        }
        // 只使用实时查询到的远端分支。远端跟踪引用可能过期，不能单独作为删除依据。
        static string PushWarning(Workspace w,string head)
        {
            var repo=w.Repository;
            try
            {
                var target=RemoteFor(w);
                var refs=new HashSet<string>{target.Reference};
                if(!String.IsNullOrEmpty(w.Branch))refs.Add("refs/heads/"+w.Branch);
                var upstream=Git(repo,"for-each-ref","--format=%(upstream:remotename)%09%(upstream:remoteref)","refs/heads/"+w.Branch).Split('\t');
                if(upstream.Length==2 && upstream[0]==target.Name && upstream[1].StartsWith("refs/heads/"))refs.Add(upstream[1]);
                var branches=Git(repo,new[]{"ls-remote","--heads","--refs",target.Name}.Concat(refs).ToArray())
                    .Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Split('\t'))
                    .Where(x=>x.Length==2 && refs.Contains(x[1]) && Regex.IsMatch(x[0],@"\A(?:[a-f0-9]{40}|[a-f0-9]{64})\z")).ToList();
                if(branches.Any(x=>x[0]==head))return "";
                bool uncertain=branches.Count==0;
                foreach(var pair in branches)
                {
                    try
                    {
                        // 远端可能已经快进。仅补取缺失的提交对象，不切换分支或改动工作目录。
                        try{Git(repo,"cat-file","-e",pair[0]+"^{commit}");}
                        catch(IOException){Git(repo,"fetch","--no-tags","--no-recurse-submodules","--no-write-fetch-head",target.Name,pair[1]);}
                        if(Git(repo,"merge-base",head,pair[0])==head)return "";
                    }
                    catch(IOException){uncertain=true;}
                }
                return uncertain?"无法确认远端 "+target.Name+" 是否包含此提交。":"在 "+target.Name+" 的任务分支、上游和基准分支中未找到此提交，可能尚未推送。";
            }
            catch(IOException ex){return "推送状态无法确认。"+ex.Message.Split('\n')[0];}
        }
        internal sealed class ReleaseCheck
        {
            internal string Snapshot,Warning;
            internal bool HasIgnoredFiles;
            internal const string IgnoredReason="已保留含 Git 忽略文件的本地工作区。";
        }
        internal static ReleaseCheck CheckRelease(Workspace w)
        {
            if(!File.Exists(Path.Combine(w.Folder,".git")))
            {
                Detached(w,false);
                return new ReleaseCheck{Snapshot=String.Empty};
            }
            var preview=Inspect(w);
            int split=preview.IndexOf('\n');
            return new ReleaseCheck{Snapshot=preview,HasIgnoredFiles=split+1<preview.Length,
                Warning=PushWarning(w,preview.Substring(0,split))};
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
            if(preview==String.Empty || !File.Exists(Path.Combine(w.Folder,".git")))
            {
                Detached(w,true);
                return;
            }
            if(!preview.EndsWith("\n",StringComparison.Ordinal) || preview.IndexOf('\n')!=preview.Length-1)
                throw new IOException(ReleaseCheck.IgnoredReason);
            if(Inspect(w)!=preview) throw new IOException("工作区在确认期间发生变化，已停止移除。");
            // 不强制删除，不清除其他工作区，不删除保留提交的任务分支。
            try{Git(w.Repository,"worktree","remove","--",w.Folder);}
            catch(IOException)
            {
                // Git 报错时若登记与文件仍在，保留原始错误。否则核验是否已完成移除。
                if(File.Exists(Path.Combine(w.Folder,".git")) || TreePaths(w.Repository).Contains(w.Folder))throw;
            }
            Detached(w,true);
        }
    }
}
