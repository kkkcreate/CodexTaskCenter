using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace TaskCenter
{
    // 附加工作树不是独立的工单会话。只记录成功的创建事件与 Git 实际登记的交集。
    sealed class ExtraTree
    {
        public string Folder,Branch,Admin,Thread,Issue,Retained;
        public long Created,AdminCreated;
        public bool Removed;
    }

    static partial class Worktrees
    {
        internal static HashSet<string> TreePaths(string repo)
        {
            return new HashSet<string>(Git(repo,"worktree","list","--porcelain","-z").Split('\0')
                .Where(item=>item.StartsWith("worktree ",StringComparison.Ordinal))
                .Select(item=>Path.GetFullPath(item.Substring(9))),StringComparer.OrdinalIgnoreCase);
        }
        // 只接受可确定路径的单条命令，不运行命令文本或展开变量，不能从目录名猜测归属。
        internal static string AddedPath(string command,string cwd)
        {
            if(String.IsNullOrEmpty(command) || command.Length>8192 || command.IndexOf("worktree",StringComparison.Ordinal)<0)return null;
            string text=command.Trim();
            var shell=Regex.Match(text,@"^(?:'[^']*\\(?:pwsh|powershell)\.exe'|""[^""]*\\(?:pwsh|powershell)\.exe""|(?:[a-z]:\\[^\r\n]*?\\)?(?:pwsh|powershell)(?:\.exe)?)\s+(?:-NoProfile\s+)?-Command\s+(.+)$",RegexOptions.IgnoreCase);
            if(shell.Success)
            {
                text=shell.Groups[1].Value.Trim();
                if(text.Length>=2 && (text[0]=='"' || text[0]=='\'') && text[0]==text[text.Length-1])text=text.Substring(1,text.Length-2);
            }
            if(text.IndexOfAny(new[]{'\r','\n',';','|','&','$','%','`','<','>','*','?','~','\0'})>=0)return null;
            var words=Regex.Matches(text,@"'[^']*'|""[^""]*""|[^\s'""]+").Cast<Match>().ToArray();
            if(words.Length<4 || Regex.Replace(text,@"'[^']*'|""[^""]*""|[^\s'""]+","").Trim()!="")return null;
            for(int n=1;n<words.Length;n++)if(words[n].Index==words[n-1].Index+words[n-1].Length)return null;
            var args=words.Select(x=>x.Value.Trim('"','\'')).ToArray();
            if(!Regex.IsMatch(args[0],@"^(?:[a-z]:[\\/].*[\\/])?git(?:\.exe)?$",RegexOptions.IgnoreCase))return null;
            try
            {
                int i=1;
                if(args[i]=="-C"){cwd=ResolveLiteral(cwd,args[i+1]);i+=2;}
                if(i+2>=args.Length || args[i++]!="worktree" || args[i++]!="add")return null;
                while(i<args.Length && args[i].StartsWith("-"))
                {
                    string flag=args[i++];
                    if(flag=="--")break;
                    if(flag=="-b" || flag=="-B"){i++;continue;}
                    if(!new[]{"--no-track","--track","--detach","-d","--quiet","-q","--checkout"}.Contains(flag))return null;
                }
                return i>=args.Length || args.Length>i+2?null:ResolveLiteral(cwd,args[i]);
            }
            catch(ArgumentException){return null;}
            catch(NotSupportedException){return null;}
            catch(IOException){return null;}
        }
        static string ResolveLiteral(string cwd,string path)
        {
            if(String.IsNullOrWhiteSpace(path) || path.StartsWith("-"))return null;
            if(Regex.IsMatch(path,@"^[a-zA-Z]:[\\/]"))return Path.GetFullPath(path);
            if(Path.IsPathRooted(path) || !Regex.IsMatch(cwd??"",@"^[a-zA-Z]:[\\/]"))return null;
            return Path.GetFullPath(Path.Combine(cwd,path));
        }
        internal static ExtraTree CaptureTree(Workspace owner,string thread,string path,HashSet<string> before)
        {
            if(owner.Scope=="local" || !owner.AutoManaged || String.IsNullOrEmpty(thread) || path==null || before==null ||
                before.Contains(path) || owner.Contains(path) || !TreePaths(owner.Repository).Contains(path))return null;
            ValidateRoot(path,owner.Repository);
            var file=Path.Combine(path,".git");
            if(!File.Exists(file) || (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)return null;
            var admin=Git(path,"rev-parse","--absolute-git-dir");
            var common=Git(owner.Repository,"rev-parse","--path-format=absolute","--git-common-dir");
            if(!Same(Path.GetDirectoryName(admin),Path.Combine(common,"worktrees")))return null;
            var extra=new ExtraTree{Folder=path,Thread=thread,Issue=owner.Match,Admin=admin,Branch=Git(path,"branch","--show-current"),
                Created=Directory.GetCreationTimeUtc(path).Ticks,AdminCreated=Directory.GetCreationTimeUtc(admin).Ticks};
            Verify(ExtraWorkspace(owner,extra));
            return extra;
        }
        internal static Workspace ExtraWorkspace(Workspace parent,ExtraTree extra)
        {
            return new Workspace{Scope=parent.Scope,Key=parent.Key,Repository=parent.Repository,BaseRef=parent.BaseRef,
                RemoteName=parent.RemoteName,RemoteRef=parent.RemoteRef,Folder=extra.Folder,Branch=extra.Branch,
                ThreadId=extra.Thread,Extra=extra,AutoManaged=true,Summary=parent.Summary};
        }
        static void VerifyExtra(Workspace w)
        {
            var x=w.Extra;
            if(x.Removed || x.Issue!=w.Match || x.Thread!=w.ThreadId || String.IsNullOrEmpty(x.Thread) || w.Scope=="local")
                throw new IOException("附加工作区归属不符。");
            ValidateRoot(w.Folder,w.Repository);
            var file=Path.Combine(w.Folder,".git");
            if(!File.Exists(file) || (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0 ||
                Directory.GetCreationTimeUtc(w.Folder).Ticks!=x.Created || Directory.GetCreationTimeUtc(x.Admin).Ticks!=x.AdminCreated ||
                !Same(Git(w.Folder,"rev-parse","--absolute-git-dir"),x.Admin) ||
                !Same(Path.GetDirectoryName(x.Admin),Path.Combine(Git(w.Repository,"rev-parse","--path-format=absolute","--git-common-dir"),"worktrees")))
                throw new IOException("附加工作区目录或 Git 登记已变化。");
            VerifyRegistration(w);
        }
    }

    sealed partial class ChatView
    {
        HashSet<string> priorTrees;
        internal Action<Workspace,ExtraTree> RegisterTree;
        async Task ObserveTrees()
        {
            priorTrees=null;
            var work=workspace;
            if(RegisterTree==null || work==null || work.Scope=="local" || work.Removed || !work.AutoManaged)return;
            try{priorTrees=await Task.Run(()=>Worktrees.TreePaths(work.Repository));}
            catch(IOException){/* 无法确认创建前状态时，保留额外目录。 */}
        }
        async void RecordTree(StepData data)
        {
            var w=workspace;
            var snapshot=priorTrees;
            if(w==null || snapshot==null || data.Exit!="0" || data.Status!="completed" || RegisterTree==null)return;
            var threadId=thread??(conversation==null?null:conversation.ThreadId);
            try
            {
                var path=Worktrees.AddedPath(data.Command,String.IsNullOrEmpty(data.Directory)?w.Folder:data.Directory);
                if(path==null || snapshot.Contains(path))return;
                var extra=await Task.Run(()=>Worktrees.CaptureTree(w,threadId,path,snapshot));
                if(!closed && extra!=null)RegisterTree(w,extra);
            }
            catch(Exception ex){if(!closed)ChatError(ex,"附加工作区未登记，将保留目录");}
        }
    }
}
