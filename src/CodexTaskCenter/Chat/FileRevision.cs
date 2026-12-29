using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace TaskCenter
{
    // 查看、保存和回退使用同一份文件快照。外部变更需要重新查看，不能用旧预览覆盖。
    sealed class FileRevision
    {
        public string Text,Diff,Hint;
        public string ReadOnlyReason;
        internal const int EditLimit=2*1024*1024;
        const int PreviewLimit=8*1024*1024;
        const int LineLimit=65536;
        public byte[] Bytes;
        public bool InWorkspace,CanRevert;
        string root,path,relative,stage;
        bool added,stagedOnly;
        public static FileRevision Read(string root,string path,bool changes)
        {
            var item=new FileRevision{root=Path.GetFullPath(root).TrimEnd('\\')+"\\",path=Path.GetFullPath(path)};
            item.Load(changes);
            return item;
        }
        string Git(params string[] args){return Worktrees.Git(root,new[]{"--literal-pathspecs"}.Concat(args).ToArray());}
        void Load(bool changes)
        {
            InWorkspace=path.StartsWith(root,StringComparison.OrdinalIgnoreCase);
            if(InWorkspace)
            {
                relative=path.Substring(root.Length).Replace('\\','/');
                if(relative.Split('/').Contains(".git",StringComparer.OrdinalIgnoreCase))InWorkspace=false;
                for(string p=path;InWorkspace && p.Length>=root.Length;p=Path.GetDirectoryName(p))
                    if((Directory.Exists(p) || File.Exists(p)) && (File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)InWorkspace=false;
            }
            if(File.Exists(path))
            {
                // 超大文件只解码开头，不将全部内容读入内存或送入差异计算。
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                {
                    if(stream.Length>PreviewLimit)
                    {
                        var head=new char[256*1024];
                        using(var reader=new StreamReader(stream,new UTF8Encoding(false,true),true))
                            Text=new string(head,0,reader.ReadBlock(head,0,head.Length));
                        ReadOnlyReason="大文件只读，仅展示开头。请使用外部编辑器编辑。";
                    }
                    else
                    {
                        if(stream.Length>EditLimit)ReadOnlyReason="大文件只读，请使用外部编辑器编辑。";
                        using(var reader=new BinaryReader(stream))Bytes=reader.ReadBytes((int)stream.Length);
                        using(var reader=new StreamReader(new MemoryStream(Bytes),new UTF8Encoding(false,true),true))
                            Text=reader.ReadToEnd();
                    }
                }
                if(Text.Contains('\0'))throw new IOException("无法预览二进制文件。");
                for(int i=0,start=0;i<Text.Length;i++)
                {
                    if(Text[i]=='\n' || Text[i]=='\r')start=i+1;
                    if(i-start<LineLimit)continue;
                    Text=Text.Substring(0,i);
                    ReadOnlyReason="单行过长，只读预览已截断。请使用外部编辑器编辑。";
                    break;
                }
                if(ReadOnlyReason!=null){Diff=Text;Hint=ReadOnlyReason;Bytes=null;return;}
            }
            else if(!changes)throw new IOException("文件已移动或删除。");
            if(!changes)return;
            if(!InWorkspace){Diff=Hint="此文件不在当前工作区内";return;}
            try{Git("rev-parse","--show-toplevel");}
            catch(IOException){Diff=Hint="当前目录没有 Git 仓库";return;}
            stage=Git("ls-files","--stage","-z","--",relative);
            if(stage.Count(c=>c=='\0')>1 || stage.StartsWith("160000") || stage.StartsWith("120000"))
                throw new IOException("冲突文件、子模块或链接请使用外部 Git 工具处理。");
            var status=Git("status","--porcelain=v1","--no-renames","-z","--untracked-files=all","--",relative);
            if(status.Length<2){Diff=Hint="此文件暂无更改";return;}
            if(status.Count(c=>c=='\0')!=1)throw new IOException("文件包含多种暂存状态，请使用外部 Git 工具处理。");
            added=status.StartsWith("??") || status[0]=='A';
            stagedOnly=status[1]==' ' && status[0]!=' ';
            Hint=added?"新增文件":status[1]=='D' || status[0]=='D'?"已删除":stagedOnly?"已暂存":"未暂存";
            if(added)
            {
                if(Text==null || status.StartsWith("AD") || status.StartsWith("AM"))throw new IOException("新增文件的暂存内容与磁盘不同，请先核对暂存区。");
                var lines=Text.Replace("\r\n","\n");
                if(lines.EndsWith("\n"))lines=lines.Substring(0,lines.Length-1);
                Diff="+++ "+relative+"\n+"+lines.Replace("\n","\n+");
            }
            else
            {
                var opts=new[]{"diff","--no-ext-diff","--no-textconv","--no-color","--no-renames"};
                if(stagedOnly)opts=opts.Concat(new[]{"--cached"}).ToArray();
                Diff=Git(opts.Concat(new[]{"--",relative}).ToArray());
            }
            CanRevert=!String.IsNullOrEmpty(Diff);
        }
        void Verify()
        {
            var latest=Read(root,path,Diff!=null);
            if(!InWorkspace || !latest.InWorkspace || latest.stage!=stage || latest.Diff!=Diff ||
                latest.added!=added || latest.stagedOnly!=stagedOnly || latest.CanRevert!=CanRevert ||
                (latest.Bytes==null)!=(Bytes==null) || Bytes!=null && !Bytes.SequenceEqual(latest.Bytes))
                throw new IOException("文件或暂存内容已变化。请刷新后重新查看。");
        }
        public FileRevision Save(string text)
        {
            if(!InWorkspace || Bytes==null || ReadOnlyReason!=null)throw new IOException(ReadOnlyReason??"仅允许编辑工作区内的文本文件。");
            if(text==Text)return this;
            Encoding encoding=new UTF8Encoding(false,true);
            foreach(var candidate in new[]{Encoding.UTF32,new UTF32Encoding(true,true),Encoding.Unicode,Encoding.BigEndianUnicode,Encoding.UTF8})
            {
                var signature=candidate.GetPreamble();
                if(Bytes.Take(signature.Length).SequenceEqual(signature)){encoding=candidate;break;}
            }
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(temp,text,encoding);
                var saved=(FileRevision)MemberwiseClone();
                saved.Bytes=File.ReadAllBytes(temp);saved.Text=text;
                Verify();File.Replace(temp,path,null);
                return saved;
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
        internal bool Matches(string folder,string file)
        {
            return CanRevert && !String.IsNullOrEmpty(folder) && !String.IsNullOrEmpty(file) &&
                String.Equals(root,Path.GetFullPath(folder).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase) &&
                String.Equals(path,Path.GetFullPath(file),StringComparison.OrdinalIgnoreCase);
        }
        internal string Warning
        {
            get
            {
                string impact;
                if(added)impact="将先在本机备份这个新增文件，再从工作区移除它"+(stage.Length!=0?"，并取消暂存。":"。");
                else if(stagedOnly)impact=Bytes==null?"将从上次提交恢复已删除的文件，同时还原工作区和暂存区。":
                    "工作区和暂存区将恢复到上次提交的版本。已暂存的修改会丢失。";
                else impact=Bytes==null?"将从暂存区恢复已删除的文件，暂存区内容不变。":
                    "将用暂存区的版本覆盖工作区文件。未暂存的修改会丢失，已暂存的内容会保留。";
                return relative+"\n\n"+impact+"\n仅影响这个文件，其他文件和提交记录不变。";
            }
        }
        public string Revert(string backupRoot)
        {
            if(!CanRevert)throw new IOException("此文件不能直接回退。");
            Verify();
            if(!added)
            {
                if(stagedOnly)Git("restore","--source=HEAD","--staged","--worktree","--",relative);
                else Git("restore","--worktree","--",relative);
                return null;
            }
            string backup=Path.Combine(backupRoot,Guid.NewGuid().ToString("N"),Path.GetFileName(path));
            Directory.CreateDirectory(Path.GetDirectoryName(backup));
            File.Copy(path,backup);
            Verify();
            if(stage.Length!=0)Git("rm","--cached","--",relative);
            File.Delete(path);
            return backup;
        }
    }
    sealed partial class ChatView
    {
        FileRevision currentRevision;

        async void ToggleChanges()
        {
            var tab=selectedTab;
            if(tab==null || tab.Path==null)return;
            tab.Changes=!tab.Changes;
            tab.Offset=tab.Horizontal=0;
            await LoadFile(tab,false);
        }

        bool revertingFile;
        bool CanRevertFile(SideTab tab,FileRevision revision)
        {
            return !closed && (workspace==null || !workspace.Removed) && fileOpen && tab!=null && tab==selectedTab && tab==editedTab &&
                tab.Kind==PageType.File && tab.Changes && revision!=null && currentRevision==revision &&
                revision.Matches(tab.TreeRoot,tab.Path) && !Removing(tab.Path) && !unsaved.ContainsKey(tab.Path);
        }
        async void RevertFile(SideTab tab)
        {
            if(revertingFile || InlinePrompt.Active)return;
            try
            {
                var revision=currentRevision;
                if(!CanRevertFile(tab,revision))return;
                string path=tab.Path,folder=dir;
                var work=workspace;
                if(!InlinePrompt.Ask("回退「"+Path.GetFileName(path)+"」的更改？",revision.Warning,null,"确认回退","取消",danger:true))return;
                // 确认框会继续处理界面消息。写入前重新核对原页签和工作区，磁盘与暂存区由 Revert 再次校验。
                if(!CanRevertFile(tab,revision) || workspace!=work || dir!=folder || tab.Path!=path)return;
                revertingFile=true;
                Btn("RevertSource").IsEnabled=false;
                string backup=await Task.Run(()=>revision.Revert(Path.Combine(Store.SettingsDir,"FileBackups")));
                if(closed || selectedTab!=tab || tab.Path!=path || currentRevision!=revision)return;
                if(!File.Exists(path)){tab.Path=null;tab.Rename("打开文件");tab.Tree=true;}
                tab.Changes=false;
                await LoadFile(tab);
                if(backup!=null)ChatResult("已备份到 "+backup);
            }
            catch(Exception ex){ChatError(ex,"文件回退失败");}
            finally
            {
                if(revertingFile && !closed)Btn("RevertSource").IsEnabled=true;
                revertingFile=false;
            }
        }
    }
}
