using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal void ShowBuildText(string key,string title,string text,string link)
        {
            var tab=sideTabs.FirstOrDefault(t=>t.Kind==PageType.Log && t.Path==key)??AddSideTab(PageType.Log,title,key);
            var page=new DockPanel{Margin=new Thickness(10)};
            var top=new DockPanel{Margin=new Thickness(0,0,0,7)};
            if(link!=null)
            {
                var open=new Button{Content="打开 Jenkins",Foreground=Brushes.SteelBlue};
                ActionIcons.ExternalAction(open);
                open.Click+=(s,e)=>{try{JiraBoard.OpenHttp(link);}catch(Exception ex){Say(ex.Message);}};
                DockPanel.SetDock(open,Dock.Right);top.Children.Add(open);
            }
            top.Children.Add(new TextBlock{Text=title,FontSize=15,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
            DockPanel.SetDock(top,Dock.Top);page.Children.Add(top);
            var box=new RichTextBox{IsDocumentEnabled=false};
            StyleBuildOutput(box);
            box.Document.Blocks.Clear();box.Document.PagePadding=new Thickness(2);
            var p=new System.Windows.Documents.Paragraph{LineHeight=19,Margin=new Thickness(0)};
            foreach(string line in text.Split('\n'))
            {
                var run=new System.Windows.Documents.Run(line.TrimEnd('\r')+"\n");
                p.Inlines.Add(run);
            }
            box.Document.Blocks.Add(p);page.Children.Add(box);tab.Page=page;ShowSideTab(tab);
            if(link!=null)box.Dispatcher.BeginInvoke(new Action(box.ScrollToEnd));
        }
    }

    sealed partial class JiraBoard
    {
        readonly HashSet<IssueReview> starting=new HashSet<IssueReview>();
        readonly HashSet<DeploymentRecord> watching=new HashSet<DeploymentRecord>();
        readonly HashSet<string> posting=new HashSet<string>();
        static string ScopeOf(IssueReview review){return review.Issue.Substring(0,review.Issue.LastIndexOf('|'));}
        static string TicketOf(IssueReview review){return review.Issue.Substring(review.Issue.LastIndexOf('|')+1);}
        static bool DeployingRecord(IssueReview r){return r!=null && r.Deployment!=null && r.Deployment.Pending;}
        bool Deploying(IssueReview r){return starting.Contains(r) || DeployingRecord(r);}
        JenkinsBinding BindingFor(IssueReview review)
        {
            JenkinsBinding binding;
            JenkinsFor(ScopeOf(review)).Jobs.TryGetValue(TicketOf(review).Split('-')[0],out binding);
            return binding;
        }
        JenkinsServer ServerFor(IssueReview review,string id,string site=null)
        {
            return JenkinsFor(ScopeOf(review)).Servers.FirstOrDefault(x=>x.Id==id && (site==null || site==x.Site));
        }
        static string BuildLink(DeploymentRecord d)
        {
            var url=new JenkinsClient(new JenkinsServer{Site=d.Site},d.Job).JobUrl;
            return d.Number>0?url+d.Number+"/":url;
        }
        internal static void OpenHttp(string url)
        {
            string target=JenkinsBinding.Address(url);
            if(target=="")throw new IOException("请填写地址。");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target){UseShellExecute=true});
        }
        void SetupDeployment()
        {
            ActionIcons.ExternalAction(Btn("DeployOpen"));
            Job("DeployJob",()=>StartDeployment((IssueReview)Btn("DeployJob").Tag));
            Btn("SyncBuild").Click+=(s,e)=>RestoreBuild(Btn("DeployJob").Tag as IssueReview,true);
            Job("DeployOpen",()=>{OpenHttp(BuildLink(((IssueReview)Btn("DeployJob").Tag).Deployment));return Task.CompletedTask;});
            Job("DeployLog",()=>ShowBuildLog((IssueReview)Btn("DeployJob").Tag));
            Job("DeployReport",()=>{
                var r=(IssueReview)Btn("DeployJob").Tag;
                if(current!=null)current.ShowBuildText(r.Thread+"/"+r.Turn,"交付记录",r.DeliveryReport,null);
                return Task.CompletedTask;
            });
            Job("OpenEnvironment",()=>{OpenHttp(Label("EnvironmentAddress").Text);return Task.CompletedTask;});
            Job("CopyEnvironment",()=>{Clipboard.SetText(Label("EnvironmentAddress").Text);ActionIcons.Copied(Btn("CopyEnvironment"));return Task.CompletedTask;});
            Root.Dispatcher.BeginInvoke(new Action(()=>{
                if(!closed)foreach(var r in prefs.ThreadReviews.Values.Where(DeployingRecord).ToArray())WatchBuild(r,true);
            }));
        }
        async Task ShowBuildLog(IssueReview r)
        {
            if(r==null || r.Deployment==null)return;
            var d=r.Deployment;
            var server=ServerFor(r,d.Server,d.Site);
            if(server==null || String.IsNullOrEmpty(server.Secret))throw new IOException("请在原 Jenkins 服务器补充登录信息。");
            if(!ChatVisible || current==null || current.ThreadId!=r.Thread)await OpenReviewConversation(r);
            var view=current;
            if(view==null || view.ThreadId!=r.Thread)throw new IOException("请先打开原工单会话。");
            if(d!=r.Deployment || d.Number<=0)throw new IOException("构建记录已变化，请重新打开日志。");
            view.OpenConsole(d,BuildLink(d),new JenkinsClient(server,d.Job),()=>!closed && server==ServerFor(r,d.Server,d.Site));
        }
        void ShowDeployment(IssueReview r)
        {
            var action=Btn("DeployJob");
            action.Tag=r;
            bool active=r!=null && r.Verified;
            Show("DeployInfo",active);
            if(!active)return;
            var d=r.Deployment;
            var b=BindingFor(r);
            var server=b==null?null:ServerFor(r,b.Server);
            bool pending=DeployingRecord(r);
            if(d==null && r.RemoteConfirmed)RestoreBuild(r);
            bool polling=pending && watching.Contains(d);
            bool ready=server!=null && !String.IsNullOrEmpty(server.Secret);
            bool submitting=starting.Contains(r);
            Show("DeployJob",!r.Deployed);
            action.IsEnabled=!submitting && !polling;
            action.Content=submitting?"提交中…":pending?(polling?(d.Locating?"核对中…":d.Number==0?"排队中…":"构建中…"):"继续同步"):!ready?"配置 Jenkins":d==null?"立即部署":"重新部署";
            string message=d==null?(ready?server.Alias:"待配置 Jenkins"):pending?(!polling?"同步已暂停":d.Locating?"正在核对队列":d.Number==0?"正在排队":"正在构建"):r.Deployed?"部署成功":d.Result=="ABORTED"?"构建已取消":"构建失败 · "+d.Result;
            Label("DeployTitle").Text=message+(d!=null && d.Number>0?"   #"+d.Number:"")+(d!=null && d.Finished!=default(DateTime)?"     "+d.Finished.ToString("MM-dd HH:mm"):"");
            Label("DeployTitle").Foreground=Ink(r.Deployed?"#08775C":d!=null && !pending?"#B73629":"#213F60");
            string target=ready?server.Alias+"   /   "+b.Job:b==null?"请先绑定 "+TicketOf(r).Split('-')[0]+" 的构建任务。":"请先填写服务器登录信息。";
            Label("DeployTarget").Text=(d==null?(ready?b.Job:target):d.Job+(!pending && !r.Deployed && (b==null || b.Server!=d.Server || b.Job!=d.Job)?"\n下次部署   "+target:""))+
                (r.RemoteConfirmed?"\n已推送   "+r.DeliveryTarget+"  ·  "+r.DeliveryHead.Substring(0,Math.Min(9,r.DeliveryHead.Length)):"");
            if(!r.RemoteConfirmed && !pending && !r.Deployed)
            {
                action.IsEnabled=false;
                Label("DeployTitle").Text="旧版记录未核对远程，请撤销本地验证后重新验证并推送。";
            }
            Show("DeployOpen",d!=null);
            Show("SyncBuild",ready && d==null && r.RemoteConfirmed && !submitting);
            Label("BuildDetail").Text=BuildDetail(d);
            Show("BuildDetail",Label("BuildDetail").Text.Length>0);
            Show("DeployLog",d!=null && d.Number>0 && current!=null);
            Show("DeployReport",current!=null && !String.IsNullOrWhiteSpace(r.DeliveryReport));
        }
        bool CanFollowReview(IssueReview r)
        {
            // 会话归档不撤销已核对的交付记录。只有工单当前轮次可以继续部署和线上验证。
            return !prefs.Archived(r.Thread) || r.RemoteConfirmed && r.Verified && r==ReviewFor(r.Issue,null) && !liveIssues.ContainsKey(r.Issue);
        }
        bool CurrentReview(IssueReview r,bool tracking=false)
        {
            // 完成规则只拦截新操作，已提交的队列必须保留编号和最终结果，避免重复打包。
            return !DeliveryStopping() && r==ReviewFor(r.Issue,r.Thread) && r.AwaitDeployment && CanFollowReview(r) &&
                (tracking || !prefs.Transferred(r.Issue) && !DevelopmentComplete(r.Issue)) &&
                !latest.Any(e=>e.Id==r.Thread && (e.Turn!=r.Turn || e.Request!=null || e.Status!="completed"));
        }
        string sidebarBuildState;
        string BuildPhase(IssueReview review)
        {
            if(starting.Contains(review))return "提交部署中";
            if(!DeployingRecord(review))return null;
            var job=review.Deployment;
            if(!watching.Contains(job))return "同步暂停";
            if(job.Number>0)return "构建中";
            return job.Locating?"核对队列中":"排队中";
        }
        void RefreshDeployment()
        {
            UpdateActions();
            string state=String.Join("|",prefs.ThreadReviews.Values.Where(r=>r!=null && Deploying(r)).Select(r=>
                r.Thread+"-"+r.Turn+"-"+BuildPhase(r)));
            if(state!=sidebarBuildState){sidebarBuildState=state;RefreshSessions();}
            if(FlowVisible)RefreshFlowRows();
            if(activeMetric!=null)Counts();
        }
        async Task StartDeployment(IssueReview r)
        {
            if(r==null || starting.Contains(r) || !CurrentReview(r))return;
            if(DeployingRecord(r)){WatchBuild(r);return;}
            if(!r.RemoteConfirmed)throw new IOException("请重新进行本地验证并推送，核对远程后再部署。");
            var b=BindingFor(r);
            var server=b==null?null:ServerFor(r,b.Server);
            if(server==null || String.IsNullOrEmpty(server.Secret))
            {
                Settings(true);FillAccounts(ProfileFor(ScopeOf(r)));
                SelectSettingsPage("JenkinsSettings");return;
            }
            var api=new JenkinsClient(server,b.Job);
            if(prefs.ThreadReviews.Values.Any(other=>DeployingRecord(other) && other.Deployment.Site==server.Site && other.Deployment.Job==b.Job) || !posting.Add(api.JobUrl))
            {ReportResult("相同任务已在队列中或正在构建。",true,title:TicketOf(r)+" · Jenkins 部署",review:r);return;}
            starting.Add(r);r.ProgressAt=Store.Now;
            try
            {
                var work=RecoveryWorkspace(r);
                SaveRecovery(DeliveryCheckpoint(r,work,"deploy",work==null?null:work.Summary,r.DeliveryTarget));
                RefreshDeployment();
                if(!await DeploymentVersionCurrent(r) || !CurrentReview(r))return;
                if(r.Deployment==null && r.Started>0)
                {
                    int previous=r.PreviousFailure(server,b.Job);
                    var found=await Task.Run(()=>api.Locate(r.DeliveryHead,r.Started,previous,false));
                    if(!CurrentReview(r) || BindingFor(r)!=b || ServerFor(r,b.Server)!=server)return;
                    if(AttachBuild(r,NewBuild(r,server,b),found)){WatchBuild(r);return;}
                }
                var busy=await Task.Run(()=>api.BusyReason());
                if(busy!=null){ReportResult(busy,true,title:TicketOf(r)+" · Jenkins 部署",review:r);return;}
                if(!CurrentReview(r))return;
                var submit=await Task.Run(()=>api.PrepareStart());
                if(!await DeploymentVersionCurrent(r))return;
                if(!CurrentReview(r) || BindingFor(r)!=b || ServerFor(r,b.Server)!=server)throw new IOException("工单或部署配置已变化，未触发构建。");
                var record=NewBuild(r,server,b);
                record.SubmittedAt=Store.Now;record.PreviousNumber=api.PreviousNumber;
                var prior=r.Deployment;
                r.Deployment=record;r.DeploymentError=null;r.ProgressAt=Store.Now;
                // 发请求前落盘至原始构建记录。即使回执丢失，重启后也只能定位原队列，不能重新发起部署。
                try{prefs.Save(prefsFile);}
                catch{r.Deployment=prior;throw;}
                try
                {
                    record.Queue=await Task.Run(()=>{
                        if(DeliveryStopping())throw new OperationCanceledException("正在退出，已停止发起部署。");
                        return submit();
                    });
                }
                catch(JenkinsAccessException){r.Deployment=prior;prefs.Save(prefsFile);throw;}
                catch(OperationCanceledException){r.Deployment=prior;prefs.Save(prefsFile);throw;}
                prefs.Save(prefsFile);
                if(DeliveryStopping())return;
                if(!CurrentReview(r,true))throw new IOException("构建请求已发出，但会话已变化，请在 Jenkins 查看结果。");
                WatchBuild(r);
            }
            catch(Exception ex)
            {
                if(!DeliveryStopping())BuildProblem(r,DeployingRecord(r)?"同步构建暂停":"提交部署失败",ex);
            }
            finally
            {
                posting.Remove(api.JobUrl);starting.Remove(r);
                if(!DeliveryStopping())
                {
                    var saved=FindRecovery(RecoveryId(r));
                    if(saved!=null && saved.Kind=="deploy" && saved.Turn==r.Turn && !DeployingRecord(r))
                        try{ForgetRecovery(saved.Id);}catch(IOException ex){Fail(ex);}
                    RefreshDeployment();
                }
            }
        }
        void BuildProblem(IssueReview r,string stage,Exception error,bool automatic=false)
        {
            var text=TaskNotice.Clean(stage+" · "+ErrorReason(error));
            var note=new TaskNotice{Kind="jenkins",Title=TicketOf(r)+" · "+stage}.ForReview(r);
            var binding=BindingFor(r);
            var server=binding==null?null:ServerFor(r,binding.Server);
            if(server!=null)note.ResumeJob=NewBuild(r,server,binding);
            if(DeployingRecord(r))
            {
                var record=r.Deployment;
                note.RetryLabel="继续同步";
                note.Retry=()=>{if(r.Deployment==record && record.Pending && CurrentReview(r,true))WatchBuild(r);};
            }
            r.DeploymentError=text;r.ProgressAt=Store.Now;
            try{prefs.Save(prefsFile);}catch(Exception save){text+="\n保存部署状态失败，"+ErrorReason(save);}
            RecordFailure(note,text,automatic);
        }
        internal void FinishDeployment(IssueReview r,DeploymentRecord d,string result)
        {
            if(!CurrentReview(r,true) || d!=r.Deployment || !d.Pending)return;
            d.Result=result;d.Finished=DateTime.Now;r.Deployed=result=="SUCCESS" && d.Number>0;
            r.DeploymentError=null;r.ProgressAt=Store.Now;
            AggregateReviews();
            try{prefs.Save(prefsFile);}catch{r.Deployed=false;d.Result=null;d.Finished=default(DateTime);throw;}
            var saved=FindRecovery(RecoveryId(r));
            if(saved!=null && saved.Turn==r.Turn && (saved.Kind=="jenkins" || saved.Kind=="deploy"))
                try{ForgetRecovery(saved.Id);}catch(IOException ex){Fail(ex);}
            foreach(var w in book.All.Where(w=>w.Match==r.Issue && r.Matches(w.ThreadId,w.TurnId))){w.AwaitDeployment=!r.Deployed;w.AwaitOnline=r.Deployed;}
            try{book.Save();}catch(Exception ex){Fail(ex);}
            RefreshProgress();Rebuild();UpdateActions();
            if(shell!=null)shell.RefreshCards();
            string key=TicketOf(r);
            if(prefs.Transferred(r.Issue) || r.Deployed && DevelopmentComplete(r.Issue))return;
            if(r.Deployed)
            {
                if(Btn("DeployJob").Tag!=r || !UI<DockPanel>("EnvironmentRow").IsVisible)
                    RecordFailure(new TaskNotice{Kind="success",Title=key+" 部署成功 · 待验证",
                        RetryLabel="打开开发环境",Retry=String.IsNullOrEmpty(d.EnvironmentUrl)?null:(Action)(()=>{try{OpenHttp(d.EnvironmentUrl);}catch(Exception ex){Fail(ex);}})}.ForReview(r),
                        key+" · 构建 #"+d.Number+" 成功\n"+d.Job);
            }
            else RecordFailure(new TaskNotice{Kind="build",Title=key+" · "+(result=="ABORTED"?"构建取消":"构建失败"),
                ContinueAfterFix=result!="ABORTED",
                RetryLabel=d.Number>0?"查看日志":"打开 Jenkins",Retry=async()=>{try{if(d.Number>0 && d==r.Deployment)await ShowBuildLog(r);else OpenHttp(BuildLink(d));}catch(Exception ex){Fail(ex);}}}.ForReview(r),
                d.Job+"  #"+d.Number+" · "+result+"，任务保留在待部署。");
        }
        async void WatchBuild(IssueReview r,bool automatic=false)
        {
            var d=r.Deployment;
            if(DeliveryStopping() || d==null || !d.Pending || !watching.Add(d))return;
            r.ProgressAt=Store.Now;
            RefreshDeployment();
            var server=ServerFor(r,d.Server,d.Site);
            try
            {
                if(server==null || String.IsNullOrEmpty(server.Secret))throw new JenkinsAccessException("请先在 Jira 设置中补充 Jenkins 凭据。");
                var api=new JenkinsClient(server,d.Job);
                int misses=0,lookups=0;
                while(CurrentReview(r,true) && d==r.Deployment && server==ServerFor(r,d.Server,d.Site))
                {
                    string result=null;
                    try
                    {
                        if(d.Locating)
                        {
                            var found=await Task.Run(()=>api.Locate(r.DeliveryHead,d.SubmittedAt,d.PreviousNumber,true));
                            if(d!=r.Deployment || !CurrentReview(r,true) || server!=ServerFor(r,d.Server,d.Site))return;
                            if(!AttachBuild(r,d,found))
                            {
                                if(++lookups>=36)throw new IOException("请求已发出，尚未找到唯一匹配的队列或提交。请核对 Jenkins 后继续同步，不会重复发起部署。");
                                await Task.Delay(5000);continue;
                            }
                            RefreshDeployment();
                        }
                        if(d.Number<=0)
                        {
                            string why=null;
                            int n=await Task.Run(()=>api.QueueNumber(d.Queue,value=>why=value));
                            if(!CurrentReview(r,true) || d!=r.Deployment)return;
                            if(d.QueueReason!=why){d.QueueReason=why;RefreshDeployment();}
                            if(n<0)result="ABORTED";
                            if(n>0){d.Number=n;r.ProgressAt=Store.Now;prefs.Save(prefsFile);RefreshDeployment();}
                        }
                        if(d.Number>0)
                        {
                            long start=0,estimate=0,duration=0;
                            result=await Task.Run(()=>api.Result(d.Number,d.Queue,(at,ms,took)=>{start=at;estimate=ms;duration=took;}));
                            if(d!=r.Deployment || !CurrentReview(r,true))return;
                            d.StartedAt=start;d.EstimatedMs=estimate;d.DurationMs=duration;
                            if(result==null)RefreshDeployment();
                        }
                        r.DeploymentError=null;
                        misses=0;
                    }
                    catch(JenkinsAccessException){throw;}
                    catch(IOException){if(++misses>=3)throw;}
                    if(result!=null){FinishDeployment(r,d,result);return;}
                    await Task.Delay(d.Number==0?2700:5000);
                }
            }
            catch(Exception ex)
            {
                if(!closed && d==r.Deployment && server==ServerFor(r,d.Server,d.Site))BuildProblem(r,"同步构建暂停",ex,automatic);
            }
            finally
            {
                watching.Remove(d);
                if(!closed)
                {
                    RefreshDeployment();
                    if(d==r.Deployment && d.Pending && server!=ServerFor(r,d.Server,d.Site) && CurrentReview(r,true))WatchBuild(r);
                }
            }
        }
    }
}
