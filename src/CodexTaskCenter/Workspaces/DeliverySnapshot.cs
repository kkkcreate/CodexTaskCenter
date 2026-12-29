using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace TaskCenter
{
    // 只保存提交、暂存对象、相对路径和文件摘要，不把代码内容写进工作区登记文件。
    sealed class DeliverySnapshot
    {
        public sealed class Change
        {
            public string Name,State,Index,Hash;
            internal bool Same(Change other)
            {
                return other!=null && Name==other.Name && State==other.State && Index==other.Index && Hash==other.Hash;
            }
        }
        public string Head;
        public Change[] Changes;

        internal static DeliverySnapshot Clean(string head)
        {
            return new DeliverySnapshot{Head=head,Changes=new Change[0]};
        }
        static string[] Paths(string output)
        {
            return output.Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
        }
        internal static DeliverySnapshot Capture(Workspace work)
        {
            Worktrees.Verify(work);
            string folder=work.Folder,meta=Worktrees.Git(folder,"rev-parse","--absolute-git-dir");
            foreach(string marker in new[]{"MERGE_HEAD","CHERRY_PICK_HEAD","REVERT_HEAD","rebase-merge","rebase-apply","sequencer","index.lock"})
                if(File.Exists(Path.Combine(meta,marker)) || Directory.Exists(Path.Combine(meta,marker)))throw new IOException("Git 仍有未完成的操作，请先处理。");

            string head=Worktrees.Git(folder,"rev-parse","HEAD");
            var status=Paths(Worktrees.Git(folder,"status","--porcelain=v1","-z","--no-renames","--untracked-files=all","--ignore-submodules=none"));
            // 未暂存和已暂存内容必须分别比较。同一文件的工作区内容未动时，暂存对象仍可能被替换。
            var raw=Paths(Worktrees.Git(folder,"diff","--cached","--raw","--no-abbrev","--no-renames","-z"));
            if(raw.Length%2!=0)throw new IOException("无法确认 Git 暂存区，请核对工作区。");
            var index=new Dictionary<string,string>(StringComparer.Ordinal);
            for(int i=0;i<raw.Length;i+=2)index.Add(raw[i+1],raw[i]);
            var changes=new List<Change>();
            foreach(string item in status)
            {
                if(item.Length<4 || item[2]!=' ')throw new IOException("无法确认工作区文件状态。");
                var entry=new Change{Name=item.Substring(3),State=item.Substring(0,2)};
                if(index.TryGetValue(entry.Name,out entry.Index))index.Remove(entry.Name);
                if((entry.State[0]!=' ' && entry.State!="??")!=(entry.Index!=null))
                    throw new IOException("暂存区在检查时发生变化，请核对工作区。");
                string path=Path.GetFullPath(Path.Combine(folder,entry.Name));
                if(!work.Contains(path) || Directory.Exists(path))throw new IOException("存在子模块或目录变更，无法自动提交。");
                for(string part=path;work.Contains(part);part=Path.GetDirectoryName(part))
                    if((File.Exists(part)||Directory.Exists(part)) && (File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)
                        throw new IOException("文件路径中含有链接，请手动核对。");
                if(File.Exists(path))
                {
                    using(var sha=SHA256.Create())using(var input=File.OpenRead(path))entry.Hash=Convert.ToBase64String(sha.ComputeHash(input));
                }
                else if(!entry.State.Contains("D"))throw new IOException("检查时文件已不可用，请核对工作区。");
                changes.Add(entry);
            }
            if(index.Count!=0 || head!=Worktrees.Git(folder,"rev-parse","HEAD"))
                throw new IOException("检查时工作区版本发生变化，请重新核对。");
            return new DeliverySnapshot{Head=head,Changes=changes.OrderBy(c=>c.Name,StringComparer.Ordinal).ToArray()};
        }
        internal void EnsureDeliverable()
        {
            if(Changes.Any(c=>!Regex.IsMatch(c.State,@"^( [MD]|[AMD] |\?\?)$")))
                throw new IOException("检测到冲突、部分暂存或特殊文件变更，请先检查工作区。");
        }
        internal bool Same(DeliverySnapshot other)
        {
            return other!=null && Head==other.Head && Changes!=null && other.Changes!=null &&
                Changes.Length==other.Changes.Length && Changes.Zip(other.Changes,(a,b)=>a!=null && a.Same(b)).All(same=>same);
        }
        internal bool MatchesStaged(DeliverySnapshot staged)
        {
            // 客户端执行 git add 后只允许暂存标记变化，已有的暂存对象、文件内容和原提交必须保持一致。
            return Head==staged.Head && Changes.Length==staged.Changes.Length && Changes.Zip(staged.Changes,(a,b)=>
                a.Name==b.Name && a.Hash==b.Hash && b.State[1]==' ' && b.Index!=null &&
                (a.Index==null || a.Index==b.Index)).All(same=>same);
        }
        internal string[] ChangedFiles(Workspace work,DeliverySnapshot previous)
        {
            var changed=new HashSet<string>(StringComparer.Ordinal);
            if(previous==null || previous.Changes==null)return Changes.Select(c=>c.Name).ToArray();
            var before=previous.Changes.ToDictionary(c=>c.Name,StringComparer.Ordinal);
            foreach(var file in Changes)
            {
                Change old;
                if(!before.TryGetValue(file.Name,out old) || !file.Same(old))changed.Add(file.Name);
                before.Remove(file.Name);
            }
            changed.UnionWith(before.Keys);
            if(Head!=previous.Head && Regex.IsMatch(previous.Head??"",@"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z"))
            {
                // 历史提交可能已被清理。缺少明细时仍按版本变动拦截，绝不把空清单当成验证通过。
                try{changed.UnionWith(Paths(Worktrees.Git(work.Folder,"diff","--no-ext-diff","--no-textconv","--name-only","--no-renames","-z",previous.Head,Head,"--")));}
                catch(IOException){}
            }
            return changed.OrderBy(path=>path,StringComparer.Ordinal).ToArray();
        }
    }

    sealed class DeliveryChangedException : IOException
    {
        internal DeliveryChangedException():base("工作区内容已变化，请先在本地验证最新代码。"){}
    }
}
