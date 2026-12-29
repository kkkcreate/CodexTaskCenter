using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace TaskCenter
{
    // 检查点只记录恢复所需的身份、版本和执行阶段。未发送的草稿由会话层加密后写入。
    sealed class WorkflowCheckpoint
    {
        public string Id,Kind,Issue,Thread,Turn,Title,Stage,Hint,Action,Folder;
        public string ProtectedInput,Reference;
        public string WorkspaceTag,Repository,Branch,Target,Head,DeliveryHead,Tree,Subject,RemoteKey;
        public long Saved;
        [ScriptIgnore] public bool Restored;
    }

    sealed partial class JiraBoard
    {
        readonly Dictionary<string,WorkflowCheckpoint> recovery=new Dictionary<string,WorkflowCheckpoint>(StringComparer.Ordinal);
        readonly HashSet<string> resuming=new HashSet<string>(StringComparer.Ordinal);
        bool recoveryReadFailed,recoveryInitialized;
        string RecoveryPath {get{return prefsFile+".recovery";}}
        static string RecoveryId(IssueReview r)
        {
            return "delivery:"+r.Issue.Length+":"+r.Issue+":"+r.Thread;
        }
        WorkflowCheckpoint FindRecovery(string id)
        {
            WorkflowCheckpoint item;
            return !String.IsNullOrEmpty(id) && recovery.TryGetValue(id,out item)?item:null;
        }
        static bool ConversationRecovery(WorkflowCheckpoint item)
        {
            return item.Kind=="chat" || item.Kind=="create";
        }
        Workspace RecoveryWorkspace(IssueReview r)
        {
            return book.All.LastOrDefault(w=>!w.Removed && w.Match==r.Issue && r.Matches(w.ThreadId,w.TurnId));
        }
        bool RecoveryCurrent(WorkflowCheckpoint item)
        {
            if(ConversationRecovery(item))return !item.Restored || ConversationCurrent(item,RecoveryEntry(item));
            if(String.IsNullOrWhiteSpace(item.Issue) || String.IsNullOrWhiteSpace(item.Thread) || String.IsNullOrWhiteSpace(item.Turn))return false;
            var r=ReviewFor(item.Issue,item.Thread);
            if(r==null || r.Turn!=item.Turn || r.Status!="completed" || r.Transferred ||
                prefs.Transferred(r.Issue) || prefs.HistoryOnly(r.Thread,r.Turn))return false;
            if(item.Kind=="jenkins")return DeployingRecord(r) && r.AwaitDeployment;
            if(DevelopmentComplete(r.Issue))return false;
            if(item.Kind=="deploy")return r.AwaitDeployment && !DeployingRecord(r);
            var w=RecoveryWorkspace(r);
            if(w==null || !r.Pending || item.WorkspaceTag!=w.Tag || prefs.Archived(r.Thread))return false;
            if(item.Kind=="local")return w.NeedsLocalCheck;
            return !w.NeedsLocalCheck && (item.Kind=="review" || item.Kind=="commit" || item.Kind=="push");
        }
        static void DescribeRecovery(WorkflowCheckpoint item)
        {
            switch(item.Kind)
            {
                case "review":
                    item.Stage=item.Restored?"审查暂停在第 2 步":"AI 审查中";
                    item.Hint=item.Restored?"将先核对工作区和上次验证的版本。":"已保留工作区，重新打开后可继续审查。";
                    item.Action="继续审查";break;
                case "commit":
                    item.Stage=item.Restored?"提交结果待核对":"正在提交";
                    item.Hint="先核对本地提交和改动，不会重复提交。";item.Action="核对提交";break;
                case "push":
                    item.Stage=item.Restored?"推送结果待核对":"正在推送";
                    item.Hint="先核对目标分支是否已包含本次提交，不会重复推送。";item.Action="核对远程";break;
                case "deploy":
                    item.Stage=item.Restored?"部署准备已暂停":"正在检查部署条件";
                    item.Hint="请回到工单核对部署情况，不会自动发起构建。";item.Action="打开工单";break;
            }
        }
        WorkflowCheckpoint DeliveryCheckpoint(IssueReview r,Workspace w,string kind,string title,string target)
        {
            return new WorkflowCheckpoint{
                Id=RecoveryId(r),Kind=kind,Issue=r.Issue,Thread=r.Thread,Turn=r.Turn,Target=target,
                Title=String.IsNullOrWhiteSpace(title)?TicketOf(r):title,
                Folder=w==null?null:w.Folder,Repository=w==null?null:w.Repository,Branch=w==null?null:w.Branch,
                WorkspaceTag=w==null?null:w.Tag,Head=w==null || w.LocalSnapshot==null?null:w.LocalSnapshot.Head
            };
        }

        // 本地验证以工作区登记为准，构建以已持久化的队列记录为准。即使上次在两次保存之间中断也能恢复。
        void SyncRecordedSteps(bool startup)
        {
            foreach(var r in prefs.ThreadReviews.Values)
            {
                if(r==null || String.IsNullOrEmpty(r.Issue) || String.IsNullOrEmpty(r.Thread) || r.Status!="completed")continue;
                bool build=DeployingRecord(r) && r.AwaitDeployment;
                if(!build && !r.Pending)continue;
                var w=RecoveryWorkspace(r);
                if(!build && (w==null || !w.NeedsLocalCheck))continue;
                string kind=build?"jenkins":"local";
                var item=FindRecovery(RecoveryId(r));
                if(item==null || item.Kind!=kind || item.Turn!=r.Turn)
                {
                    item=DeliveryCheckpoint(r,w,kind,w==null?null:w.Summary,build?r.DeliveryTarget:w.LocalCheckTarget);
                    item.Restored=startup;
                    item.Saved=r.ProgressAt>0?r.ProgressAt:Store.Now;
                    recovery[item.Id]=item;
                }
                if(build)
                {
                    var d=r.Deployment;
                    item.Stage=d.Locating?"Jenkins 队列待核对":d.Number>0?"Jenkins 构建中":"Jenkins 排队中";
                    item.Hint=d.Number>0?"构建 #"+d.Number+" · "+BuildDetail(d):BuildDetail(d);
                    item.Action=d.Number>0?"查看日志":"继续同步";
                }
                else
                {
                    item.Stage="待本地验证";item.Action="去验证";
                    item.Hint=w.LocalCheckFiles!=null && w.LocalCheckFiles.Length>0?"审查后修改了 "+w.LocalCheckFiles.Length+" 个文件。":"验证要求已保留，确认通过前不会推送。";
                }
            }
        }
        IEnumerable<WorkflowCheckpoint> RecoveryItems()
        {
            SyncRecordedSteps(false);
            var items=recovery.Values.Where(RecoveryCurrent).OrderByDescending(item=>item.Saved).ToArray();
            var deliveries=new HashSet<string>(items.Where(item=>!ConversationRecovery(item)).Select(item=>item.Thread),StringComparer.Ordinal);
            // 会话和工作区创建的原记录继续保留，同一线程已有更具体的交付进度时只展示一次。
            return items.Where(item=>!ConversationRecovery(item) || !deliveries.Contains(item.Thread)).ToArray();
        }
        void ReadRecovery()
        {
            if(!File.Exists(RecoveryPath))return;
            var items=new JavaScriptSerializer().Deserialize<WorkflowCheckpoint[]>(File.ReadAllText(RecoveryPath,Encoding.UTF8));
            if(items==null || items.Any(item=>item==null || String.IsNullOrWhiteSpace(item.Id) || String.IsNullOrWhiteSpace(item.Kind)))
                throw new IOException("工作流记录格式无效。");
            foreach(var item in items.OrderByDescending(record=>record.Saved))
            {
                if(recovery.ContainsKey(item.Id))continue;
                item.Restored=true;
                DescribeRecovery(item);
                recovery[item.Id]=item;
            }
        }
        void InitializeRecovery()
        {
            if(recoveryInitialized)return;
            recoveryInitialized=true;
            try{ReadRecovery();}
            catch(Exception ex)
            {
                recoveryReadFailed=true;
                Fail(new IOException("无法读取上次保存的工作流进度，已保留原文件。"+ErrorReason(ex),ex));
            }
            SyncRecordedSteps(true);
            if(recovery.Values.Any(item=>item.Restored))RefreshRecoveryView();
        }
        void PersistRecovery()
        {
            try
            {
                if(recoveryReadFailed){ReadRecovery();recoveryReadFailed=false;}
                // 首次同步可能只拿到上一轮记录。暂时隐藏的草稿仍需保留，等确认会话状态后再消费。
                var records=recovery.Values.Where(item=>ConversationRecovery(item) || RecoveryCurrent(item)).ToArray();
                if(records.Length==0 && !File.Exists(RecoveryPath))return;
                byte[] bytes=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(records));
                // 临时文件保存在同一目录，避免给较长的配置文件名再追加随机后缀而超出系统路径限制。
                string path=Path.GetFullPath(RecoveryPath),folder=Path.GetDirectoryName(path);
                Directory.CreateDirectory(folder);
                string tmp=Path.Combine(folder,Path.GetRandomFileName());
                var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough);
                try
                {
                    using(var file=stream)
                    {
                        file.Write(bytes,0,bytes.Length);
                        file.Flush(true);
                    }
                    if(File.Exists(path))File.Replace(tmp,path,null);
                    else File.Move(tmp,path);
                }
                finally{if(File.Exists(tmp))File.Delete(tmp);}
            }
            catch(Exception ex){throw new IOException("工作流进度保存失败，请检查本地文件或可用空间。"+ErrorReason(ex),ex);}
        }
        void SaveRecovery(WorkflowCheckpoint item)
        {
            if(item==null || String.IsNullOrWhiteSpace(item.Id) || String.IsNullOrWhiteSpace(item.Kind))
                throw new IOException("缺少工作流记录标识。");
            var previous=FindRecovery(item.Id);
            if(item.Saved<=0)item.Saved=Store.Now;
            DescribeRecovery(item);
            recovery[item.Id]=item;
            PersistRecovery();
            if(!closed && !ExitingForRecovery && (item.Restored || previous!=null && previous.Restored))RefreshRecoveryView();
        }
        void ForgetRecovery(string id)
        {
            if(closed || ExitingForRecovery)return;
            var item=FindRecovery(id);
            if(item==null)return;
            recovery.Remove(id);
            PersistRecovery();
            if(item.Restored)RefreshRecoveryView();
        }
        bool FlushRecovery()
        {
            try{SyncRecordedSteps(false);PersistRecovery();return true;}
            catch(Exception ex){System.Diagnostics.Trace.TraceWarning("工作流进度保存失败："+ex.Message);return false;}
        }
    }
}
