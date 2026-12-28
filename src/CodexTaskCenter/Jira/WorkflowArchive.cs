using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        bool archivingFlow;

        IEnumerable<FlowRow> FlowErrors()
        {
            return flowList.Items.Cast<FlowRow>().Where(x=>x.CanArchive);
        }
        void SelectFlowErrors(bool selected)
        {
            foreach(var row in FlowErrors())row.Selected=selected;
            UpdateFlowSelection();
        }
        void UpdateFlowSelection()
        {
            int total=0,count=0;
            foreach(var row in FlowErrors()){total++;if(row.Selected)count++;}
            Show("FlowBatch",total>0);
            Show("FlowScope",total==0 || FlowWidth>=535);
            Flag("FlowAll").IsChecked=count==0?false:count==total?(bool?)true:null;
            var button=Btn("FlowArchive");
            button.IsEnabled=count>0 && !archivingFlow;
            button.Content=archivingFlow?"正在归档…":"归档所选"+(count>0?" ("+count+")":"");
        }

        // 一次读取所有选中会话的最新轮次，避免逐行打开数据库或在轮次变化后误归档。
        static Dictionary<string,string> LatestFlowErrors(FlowRow[] rows)
        {
            var turns=new Dictionary<string,string>();
            if(!Store.HistoryAvailable)throw new IOException("暂时无法核对会话状态，未归档。");
            string ids=String.Join(",",rows.Select(r=>"'"+Guid.Parse(r.Id).ToString("D")+"'"));
            using(var db=new Reader(Path.Combine(TurnSettings.Home,"thread_history_1.sqlite")))
                db.Query(@"SELECT thread_id,turn_id FROM thread_turns t WHERE t.thread_id IN ("+ids+@")
                    AND t.status IN ('failed','interrupted') AND NOT EXISTS
                    (SELECT 1 FROM thread_turns n WHERE n.thread_id=t.thread_id AND n.rollout_ordinal>t.rollout_ordinal)",
                    r=>turns[r(0)]=r(1));
            return turns;
        }

        async Task ArchiveFlowSelection()
        {
            if(Busy || closed || archivingFlow)return;
            var chosenRows=FlowErrors().Where(r=>r.Selected).ToArray();
            if(chosenRows.Length==0 || !Ask("归档选中的 "+chosenRows.Length+" 个异常会话？可在“已归档”中查看，工作区和文件将保留。","批量归档"))return;
            archivingFlow=true;UpdateFlowSelection();
            try
            {
                var turns=await Task.Run(()=>LatestFlowErrors(chosenRows));
                if(closed || !FlowVisible || Busy)return;
                int archived=ArchiveFlowRows(chosenRows,turns);
                ReportResult("已归档 "+archived+" 个会话"+(archived==chosenRows.Length?"":"，跳过 "+(chosenRows.Length-archived)+" 个已变化或占用的会话。"),true);
            }
            catch(Exception ex){if(!closed)ReportError("归档异常会话失败",ex);}
            finally{archivingFlow=false;if(!closed)UpdateFlowSelection();}
        }
        int ArchiveFlowRows(FlowRow[] requested,Dictionary<string,string> turns)
        {
            var rows=FlowErrors().Where(x=>x.Selected).ToDictionary(x=>x.Id);
            var items=new Dictionary<string,ArchivedChat>();
            foreach(var previous in requested)
            {
                FlowRow row;string turn;
                if(!rows.TryGetValue(previous.Id,out row) || previous.Turn!=row.Turn ||
                    !turns.TryGetValue(row.Id,out turn) || row.Turn!=turn || prefs.Archived(row.Id))continue;
                var entry=latest.FirstOrDefault(e=>e.Id==row.Id)??row.Entry;
                var review=row.Issue==null?null:ReviewFor(row.Issue,row.Id);
                if(entry.Turn!=turn || entry.Request!=null || entry.Status!="failed" && entry.Status!="interrupted" ||
                    review!=null && (review.Turn!=turn || Deploying(review)) || prefs.Transferred(row.Issue) ||
                    chats.Values.Any(v=>v.ThreadId==row.Id && v.ArchiveBlocked) ||
                    book.All.Any(w=>w.ThreadId==row.Id && w.Checking))continue;
                var item=ArchiveIndex(entry);
                item.Time=Store.Now;
                items.Add(item.Thread,item);
            }
            if(items.Count==0)return 0;
            foreach(var item in items.Values)prefs.Archives.Add(item.Thread,item);
            try{prefs.Save(prefsFile);}
            catch{foreach(string id in items.Keys)prefs.Archives.Remove(id);throw;}
            foreach(var view in chats.Values.Distinct().ToList())
                if(view.ThreadId!=null && items.ContainsKey(view.ThreadId))ShowArchived(view,items[view.ThreadId]);
            latest=latest.Where(e=>!items.ContainsKey(e.Id)).ToList();
            signature=null;AggregateReviews();Rebuild();UpdateActions();
            if(shell!=null)shell.RefreshCards();
            return items.Count;
        }
    }
}
