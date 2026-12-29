using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        WorkflowCheckpoint[] restoredFlowItems=new WorkflowCheckpoint[0];
        readonly HashSet<string> runningFlowActions=new HashSet<string>();
        bool refreshingRecoveryView;

        static string RecoveryRowId(WorkflowCheckpoint item)
        {
            return String.IsNullOrEmpty(item.Thread)?"recovery:"+item.Id:item.Thread;
        }
        static string RecoveryTicket(WorkflowCheckpoint item)
        {
            string issue=item.Issue??"";
            return issue.Substring(issue.LastIndexOf('|')+1);
        }
        static string RecoveryStatus(WorkflowCheckpoint item)
        {
            return item.Kind=="local"?"待验证":item.Kind=="jenkins"?"进行中":"待继续";
        }
        static string RecoveryReceipt(WorkflowCheckpoint item)
        {
            // 只记下本次进度的指纹。恢复条目减少不会再次显示摘要，新一轮任务仍会提示。
            return new TaskNotice{Kind="workflow-recovery",Target=item.Id,Thread=item.Thread,Turn=item.Turn,
                Title=item.Kind,Reason=item.Saved.ToString(System.Globalization.CultureInfo.InvariantCulture)}.ReceiptKey();
        }
        void DismissRecoverySummary()
        {
            var previous=prefs.SeenTaskNotices;
            var next=previous.Concat(restoredFlowItems.Select(RecoveryReceipt)).Distinct().ToList();
            if(next.Count>512)next.RemoveRange(0,next.Count-512);
            prefs.SeenTaskNotices=next;
            try{prefs.Save(prefsFile);}
            catch(Exception ex){prefs.SeenTaskNotices=previous;Fail(ex);return;}
            Show("FlowRecovery",false);
        }
        internal void RefreshRecoveryView()
        {
            if(closed || refreshingRecoveryView)return;
            refreshingRecoveryView=true;
            try{PresentRecoveredItems(RecoveryItems());}
            finally{refreshingRecoveryView=false;}
        }
        void PresentRecoveredItems(IEnumerable<WorkflowCheckpoint> items)
        {
            restoredFlowItems=items.Where(x=>x.Restored).GroupBy(RecoveryRowId)
                .Select(group=>group.OrderByDescending(x=>x.Saved).First()).ToArray();
            int waiting=restoredFlowItems.Count(x=>RecoveryStatus(x)=="待继续");
            string label=waiting>0?"工作流 · "+waiting+" 项待继续":"工作流";
            Btn("Workflow").ToolTip=label;
            AutomationProperties.SetName(Btn("Workflow"),label);
            Label("WorkflowCount").Text=waiting>99?"99+":waiting.ToString();
            Show("WorkflowBadge",waiting>0);
            if(flowView==null)return;
            var summary=new List<string>();
            int local=restoredFlowItems.Count(x=>x.Kind=="local"),builds=restoredFlowItems.Count(x=>x.Kind=="jenkins");
            if(waiting>0)summary.Add(waiting+" 项待继续");
            if(local>0)summary.Add(local+" 项待验证");
            if(builds>0)summary.Add(builds+" 项构建同步中");
            Label("FlowRecoverySummary").Text=String.Join("，",summary)+"。";
            Show("FlowRecoveryFilter",waiting>0);
            Show("FlowRecovery",restoredFlowItems.Any(item=>!prefs.SeenTaskNotices.Contains(RecoveryReceipt(item))));
            if(FlowVisible)RefreshFlowRows();
        }
        FlowRow RecoveredFlowTask(WorkflowCheckpoint item,FlowRow original,long now)
        {
            string key=RecoveryTicket(item);
            string path=String.IsNullOrWhiteSpace(item.Repository)?item.Folder:item.Repository;
            string name=String.IsNullOrWhiteSpace(path)?null:path.TrimEnd('/','\\').Split('/','\\').LastOrDefault();
            var row=original??new FlowRow();
            row.Checkpoint=item;row.RecoveryKey=RecoveryReceipt(item);
            row.Id=RecoveryRowId(item);row.Turn=item.Turn;row.Issue=item.Issue;row.Key=key;
            row.External=false;row.HistoricalInterruption=false;row.Failed=false;row.Step=null;
            if(!String.IsNullOrWhiteSpace(item.Title) && (item.Title!=key || String.IsNullOrWhiteSpace(row.Title)))row.Title=item.Title;
            if(String.IsNullOrWhiteSpace(row.Title))row.Title=key.Length>0?key:"未命名会话";
            if(String.IsNullOrWhiteSpace(row.Project))row.Project=key.Length>0?key.Split('-')[0]:"本地会话";
            if(String.IsNullOrWhiteSpace(row.Workspace) || row.Workspace==NoWorkspace)
                row.Workspace=String.IsNullOrWhiteSpace(name)?NoWorkspace:name;
            row.Status=RecoveryStatus(item);row.Mine=item.Kind!="jenkins";
            row.Stage=String.IsNullOrWhiteSpace(item.Stage)?row.Status:item.Stage;
            row.Hint=item.Hint;row.Branch=item.Branch??row.Branch;
            row.Detail=String.IsNullOrWhiteSpace(item.Hint)?row.Stage:item.Hint;
            row.Phase=item.Kind=="create"?0:item.Kind=="chat"?1:item.Kind=="local"?2:item.Kind=="deploy" || item.Kind=="jenkins"?4:3;
            row.Action=item.Action;row.Enabled=!runningFlowActions.Contains(item.Id);
            row.Since=0;row.Time=Math.Max(row.Time,item.Saved);row.Updated=FlowTime(row.Time,now);
            return row;
        }
    }
}
