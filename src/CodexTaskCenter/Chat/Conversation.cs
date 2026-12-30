using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed class FlowItem
    {
        public string Kind,Text,Id,Turn;
        public bool Final,FirstUser;
        public TurnSummary Summary;
        public StepData Details;
        public string[] Images=new string[0];
        public long Ordinal;
        public DateTime? Time;
        public static string Describe(string type,string status,string tool)
        {
            string label;
            switch(type)
            {
                case "commandExecution":label="执行命令";break;
                case "fileChange":label="修改文件";break;
                case "mcpToolCall":case "dynamicToolCall":label="调用工具 "+tool;break;
                case "webSearch":label="搜索资料";break;
                case "plan":label="更新计划";break;
                case "imageView":label="查看图片";break;
                case "imageGeneration":label="生成图片";break;
                case "enteredReviewMode":label="开始审查";break;
                case "exitedReviewMode":label="结束审查";break;
                case "sleep":label="等待";break;
                case "subAgentActivity":label="协作进度";break;
                case "collabAgentToolCall":label="协作任务";break;
                case "contextCompaction":label="整理上下文";break;
                default:return "";
            }
            return label+"   ·   "+(status=="completed"?"完成":status=="failed"?"失败":status=="declined"?"已拒绝":status=="inProgress"?"执行中":status=="waitingOnApproval"?"等待批准":status=="pendingApproval"?"审查中":status=="waitingOnUserInput"?"等待回复":"已记录");
        }
        public static List<FlowItem> History(string id,long? before=null,int pageSize=0,long? from=null,ISet<string> summarized=null)
        {
            var rows=new List<FlowItem>();
            string home=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(String.IsNullOrWhiteSpace(home)) home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
            using(var db=new Reader(Path.Combine(home,"thread_history_1.sqlite")))
            {
                // 只读取对话和可见操作，命令输出在用户展开时按条读取。
                var columns=new HashSet<string>();
                db.Query("PRAGMA table_info(thread_items)",r=>columns.Add(r(1)));
                bool finalId=false;
                if(summarized!=null)db.Query("PRAGMA table_info(thread_turns)",r=>{if(r(1)=="final_agent_item_id")finalId=true;});
                string finalPhase=finalId?@"CASE WHEN EXISTS (SELECT 1 FROM thread_turns t
                    WHERE t.thread_id=thread_items.thread_id AND t.turn_id=thread_items.turn_id
                    AND t.final_agent_item_id=thread_items.item_id AND t.status='completed') THEN 'final_answer' END":"NULL";
                string clock=columns.Contains("created_at_ms")?"created_at_ms":"NULL";
                if(columns.Contains("started_at_ms") && columns.Contains("completed_at_ms"))
                    clock="coalesce(case when item_type='userMessage' then started_at_ms else completed_at_ms end,"+clock+")";
                // 按整个线程判断首条输入，向上翻页时不能把每一页的第一条都当作开场消息。
                string threadKey=Guid.Parse(id).ToString("D");
                db.Query(@"SELECT item_type,item_id,
                    CASE item_type WHEN 'userMessage' THEN (SELECT group_concat(json_extract(value,'$.text'),char(10))
                       FROM json_each(item_json,'$.content') WHERE json_extract(value,'$.type')='text')
                       WHEN 'agentMessage' THEN json_extract(item_json,'$.text')
                       WHEN 'mcpToolCall' THEN json_extract(item_json,'$.tool')
                       WHEN 'dynamicToolCall' THEN json_extract(item_json,'$.tool') END,
                    json_extract(item_json,'$.status'),turn_id,rollout_ordinal,
                    CASE item_type WHEN 'imageView' THEN json_extract(item_json,'$.path')
                    WHEN 'imageGeneration' THEN json_extract(item_json,'$.savedPath')
                    WHEN 'agentMessage' THEN coalesce(json_extract(item_json,'$.phase'),"+finalPhase+@")
                    WHEN 'userMessage' THEN (SELECT group_concat(coalesce(json_extract(value,'$.path'),json_extract(value,'$.url')),char(10))
                       FROM json_each(item_json,'$.content') WHERE json_extract(value,'$.type') IN ('localImage','image'))
                    WHEN 'commandExecution' THEN json_extract(item_json,'$.commandActions[0].type')
                    WHEN 'fileChange' THEN json_array_length(item_json,'$.changes') END,
                    CASE item_type WHEN 'commandExecution' THEN json_remove(item_json,'$.aggregatedOutput')
                    WHEN 'fileChange' THEN item_json END,"+clock+@",rollout_ordinal=(SELECT min(rollout_ordinal) FROM thread_items
                    WHERE thread_id='"+threadKey+@"' AND item_type='userMessage') FROM thread_items
                    WHERE thread_id='"+threadKey+@"' AND item_type IN
                    ('userMessage','agentMessage','commandExecution','fileChange','mcpToolCall','dynamicToolCall','webSearch','plan',
                     'imageView','imageGeneration','collabAgentToolCall','subAgentActivity','contextCompaction','enteredReviewMode','exitedReviewMode','sleep')
                    AND (item_type NOT IN ('userMessage','agentMessage') OR
                        coalesce(json_extract(item_json,'$.text'),json_extract(item_json,'$.content[0].text'),'')!='' OR item_type='userMessage')"+
                    (before.HasValue?" AND rollout_ordinal<"+before.Value:"")+(from.HasValue?" AND rollout_ordinal>="+from.Value:"")+
                    " ORDER BY rollout_ordinal DESC"+(pageSize>0?" LIMIT "+pageSize:""),r=>{
                    string kind=r(0),text=r(2);
                    var item=new FlowItem {Id=r(1)==""?r(5):r(1),Turn=r(4),Ordinal=long.Parse(r(5))};
                    long stamp;
                    if(long.TryParse(r(8),out stamp) && stamp>0 && stamp<253402300800000L)item.Time=DateTimeOffset.FromUnixTimeMilliseconds(stamp).LocalDateTime;
                    if(kind=="imageView" || kind=="imageGeneration" || kind=="userMessage")item.Images=r(6).Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries);
                    if(kind=="agentMessage" || kind=="userMessage")
                    {
                        item.Kind=kind=="userMessage" ? "你" : "Codex";
                        item.FirstUser=kind=="userMessage" && r(9)=="1";
                        item.Final=kind=="agentMessage" && r(6)=="final_answer";
                        item.Text=kind=="userMessage" && String.IsNullOrWhiteSpace(text)?"〔附件〕":text;
                    }
                    else
                    {
                        item.Kind="步骤";item.Text=Describe(kind,r(3),text);
                        if(kind=="commandExecution" || kind=="fileChange")item.Details=StepData.FromHistory(r(7),id,item.Ordinal,home);
                        if(kind=="commandExecution" && r(6)=="read")item.Text=item.Text.Replace("执行命令","读取文件");
                        if(kind=="fileChange" && r(6)!="" && r(6)!="0")item.Text=item.Text.Replace("修改文件","修改文件 × "+r(6));
                    }
                    if(!String.IsNullOrWhiteSpace(item.Text)) rows.Add(item);
                });
                if(summarized!=null)TurnSummary.Load(db,id,rows,summarized,home);
            }
            rows.Reverse();
            return rows;
        }
    }

    // 每个会话独立连接本机服务，避免混用不同任务的输入和权限。
    sealed class Conversation : IDisposable
    {
        readonly Dispatcher ui;
        readonly string folder;
        readonly bool writable;
        readonly Action<string,string,string> display;
        readonly Action<bool,string> changed;
        readonly Func<string,Map,object> approve;
        readonly JavaScriptSerializer serializer=new JavaScriptSerializer { MaxJsonLength=16777216 };
        Process process;
        StreamWriter writer;
        SharedServer shared;
        string turn,model,effort,steerTurn,serviceTier;
        public string Model {get;private set;}
        public string Effort {get;private set;}
        internal bool Ephemeral=false;
        internal string NewThreadTitle;
        internal Action<Exception> TitleFailed;
        internal Action AccountUpdated;
        readonly ApiProfile accountRoute=ApiProfile.Selected;
        internal Action<string> AccountFailure;
        internal Action<Map,Action<object>> InputRequested;
        bool retrying,stopRequested,stopSent;
        bool manualStop;
        internal bool PausedByUser {get{return manualStop && stopSent && stopRequested && Interrupted && !String.IsNullOrEmpty(CompletedTurn);}}
        internal bool Stopping {get{return Busy && stopRequested;}}
        internal bool Interrupted {get;private set;}
        int attempts;
        internal Action<string,string,StepData> StepReceived;
        internal Action<Uri> PreviewReady;
        internal Action<string,string> OutputReceived;
        readonly Dictionary<string,string> operations=new Dictionary<string,string>();
        const string ComputerPhase="正在操作电脑…";
        ComputerAccess computerAccess;
        internal Func<bool> ComputerEnabled;
        internal Action<bool> ComputerActivity;
        bool reportedComputer,waitingForComputer;
        // 按本机发送回执绑定轮次，不以会话标题、历史来源或提示文案判定操作来源。
        bool UsingComputer
        {
            get{return !closed && Busy && !stopRequested && !retrying && computerAccess!=null &&
                computerAccess.Turn==turn && operations.ContainsValue(ComputerPhase);}
        }
        internal ComputerAccess ActiveComputerAccess
        {
            get{return UsingComputer && ComputerEnabled!=null && ComputerEnabled()?computerAccess:null;}
        }
        void UpdateComputerActivity()
        {
            bool active=UsingComputer && !waitingForComputer;
            if(active==reportedComputer)return;
            reportedComputer=active;
            if(ComputerActivity!=null)ComputerActivity(active);
        }
        internal void ForgetComputerAccess(){if(computerAccess!=null)computerAccess.Clear();}
        void Activity(string id,string phase,bool started)
        {
            if(started)operations[id]=phase;else operations.Remove(id);
            if(Busy && !retrying && !stopRequested)changed(true,operations.Values.LastOrDefault()??"正在思考…");
        }
        readonly Dictionary<string,object> edits=new Dictionary<string,object>();
        object[] prompt;
        TaskCompletionSource<bool> starting,steering;
        Action<string,string> afterRepair;
        string repairTurn,repairAnswer;
        public int PermissionMode;
        public bool CanSteer {get{return Busy && !Stopping && !String.IsNullOrEmpty(turn) && steering==null;}}
        bool ready,disconnected;
        volatile bool closed;
        public bool Busy {get;private set;}
        public string ThreadId {get;private set;}
        public string CompletedTurn {get;private set;}
        internal string CurrentTurn {get{return turn;}}
        public string FinalMessageId {get;private set;}
        public TurnSummary Summary {get;private set;}
        public Conversation(Dispatcher dispatcher,string cwd,bool edit,string thread,Action<string,string,string> show,Action<bool,string> update,Func<string,Map,object> request)
        {
            ui=dispatcher;folder=cwd;writable=edit;ThreadId=thread;display=show;approve=request;
            changed=(running,status)=>{UpdateComputerActivity();update(running,status);};
        }

        internal static bool Desktop
        {
            get
            {
#if TEST
                if(WithoutClient)return false;
#endif
                try
                {
                    using(var protocol=Microsoft.Win32.Registry.ClassesRoot.OpenSubKey("codex"))
                    using(var choice=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\codex\UserChoice"))
                        return (protocol!=null && protocol.GetValue("URL Protocol")!=null) || (choice!=null && choice.GetValue("ProgId")!=null);
                }
                catch(Exception){return false;}
            }
        }
#if TEST
        internal static bool WithoutClient;
#endif
        internal static string Executable()
        {
#if TEST
            if(WithoutClient)throw new FileNotFoundException("未安装 Codex");
#endif
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps","OpenAI.Codex_");
            foreach(var p in Process.GetProcessesByName("codex").Concat(Process.GetProcessesByName("ChatGPT")))
            using(p)
            {
                try
                {
                    string exe=p.MainModule.FileName;
                    if(!exe.StartsWith(root,StringComparison.OrdinalIgnoreCase)) continue;
                    var binary=Path.Combine(Path.GetDirectoryName(exe),Path.GetFileName(exe).Equals("ChatGPT.exe",StringComparison.OrdinalIgnoreCase) ? @"resources\codex.exe" : "codex.exe");
                    if(File.Exists(binary)) return binary;
                }
                catch(Exception) { }
            }
            string bundled=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),@".codex\packages\app-server-daemon\releases");
            if(Directory.Exists(bundled))
            {
                string exe=Directory.EnumerateDirectories(bundled,"*-windows-msvc").OrderByDescending(Directory.GetLastWriteTimeUtc)
                    .Select(d=>Path.Combine(d,"bin","codex.exe")).FirstOrDefault(File.Exists);
                if(exe!=null) return exe;
            }
            // 独立 CLI 可以单独安装。只查找明确的本地程序，不在当前项目中解析脚本。
            foreach(string path in (Environment.GetEnvironmentVariable("PATH")??"").Split(';'))
            {
                string dir=path.Trim().Trim('"');
                if(dir.Length<3 || dir[1]!=':' || dir[2]!='\\')continue;
                var vendor=Environment.Is64BitOperatingSystem && Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE")=="ARM64"?"aarch64":"x86_64";
                foreach(var suffix in new[]{"codex.exe",@"node_modules\@openai\codex\node_modules\@openai\codex-win32-"+(vendor=="aarch64"?"arm64":"x64")+@"\vendor\"+vendor+@"-pc-windows-msvc\codex\codex.exe"})
                {
                    try{var pathToExe=Path.Combine(dir,suffix);if(File.Exists(pathToExe))return pathToExe;}catch(ArgumentException){}
                }
            }
            throw new FileNotFoundException("未找到 Codex。可安装并登录 Codex CLI 或 ChatGPT 桌面端，草稿已保留。");
        }

        void Write(object value) { if(shared!=null)shared.Send(value);else writer.WriteLine(serializer.Serialize(value)); }
        void Call(int id,string method,object args) { Write(new {id=id,method=method,@params=args}); }
        public static Map Obj(Map m,string k) { object x;return m!=null && m.TryGetValue(k,out x) ? x as Map : null; }
        public static string Str(Map m,string k) { object x;return m!=null && m.TryGetValue(k,out x) ? Convert.ToString(x) : ""; }
        #if TEST
        internal bool Simulate;
        #endif
        async void Start()
        {
            try
            {
#if TEST
                if(Simulate){StartStandalone();return;}
#endif
                // 桌面端的 Windows 沙箱由本机共享服务提供。只在握手失败、尚未提交请求时尝试独立 CLI。
                if(accountRoute!=null)
                {
                    if(accountRoute.Relay)
                    {
                        await Task.Run(()=>accountRoute.ReadModels());
                        if(closed)return;
                    }
                    StartStandalone();return;
                }
                SharedServer link;
                try{link=await Task.Run(()=>new SharedServer(true));}
                catch(Exception){if(!closed)StartStandalone();return;}
                if(closed){link.Dispose();return;}
                shared=link;
                OpenThread();
                Read(null);
            }
            catch(InvalidLoginException ex)
            {
                if(!closed && AccountFailure!=null)AccountFailure("invalid_api_key");
                if(!closed)Finish(ex.Message);
            }
            catch(Exception ex){if(!closed)Finish(ex.Message);}
        }
        void StartStandalone()
        {
            string binary=null,arguments="app-server --listen stdio://";
            #if TEST
            if(Simulate){binary=System.Reflection.Assembly.GetExecutingAssembly().Location;arguments="stub";}
            #endif
            var info=new ProcessStartInfo(binary??Executable(),arguments) {
                WorkingDirectory=folder, UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true,
                RedirectStandardOutput=true, RedirectStandardError=true, StandardOutputEncoding=Encoding.UTF8 };
            if(accountRoute!=null)accountRoute.Configure(info);
            process=Process.Start(info);
            writer=new StreamWriter(process.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true};
            process.ErrorDataReceived+=(s,e)=>{};
            process.BeginErrorReadLine();
            Read(process);
            Call(1,"initialize",new { clientInfo=new { name="codex_task_center",title="Codex Task Center",version="3.26.0" } });
        }
        // 单路顺序读取，只合并同一会话、轮次和条目的相邻文本。审批、结束等事件保持原有顺序。
        internal static async Task Pump(Func<Task<Map>> receive,Func<Map,Task> dispatch,Func<bool> stopped)
        {
            Task<Map> pending=null;
            while(!stopped())
            {
                var message=await (pending??receive()).ConfigureAwait(false);
                pending=null;
                if(message==null)return;
                string method=Str(message,"method");
                var args=Obj(message,"params");
                if(!message.ContainsKey("id") && args!=null && Str(args,"itemId")!="" &&
                    (method=="item/agentMessage/delta" || method=="item/commandExecution/outputDelta"))
                {
                    var text=new StringBuilder(Str(args,"delta"));
                    var deadline=Task.Delay(28);
                    for(int n=1;n<256 && text.Length<65536 && !deadline.IsCompleted && !stopped();n++)
                    {
                        pending=receive();
                        if(!pending.IsCompleted)await Task.WhenAny(pending,deadline).ConfigureAwait(false);
                        if(pending.Status!=TaskStatus.RanToCompletion)break;
                        var next=pending.Result;
                        if(next==null || next.ContainsKey("id") || Str(next,"method")!=method)break;
                        var other=Obj(next,"params");
                        if(Str(args,"threadId")!=Str(other,"threadId") || Str(args,"turnId")!=Str(other,"turnId") ||
                            Str(args,"itemId")!=Str(other,"itemId"))break;
                        text.Append(Str(other,"delta"));
                        pending=null;
                    }
                    args["delta"]=text.ToString();
                }
                if(!stopped())await dispatch(message).ConfigureAwait(false);
            }
        }
        async Task Dispatch(Map message)
        {
            // 等待上一项审批结束，避免同时运行的会话抢占确认框。
            bool request=message.ContainsKey("method") && message.ContainsKey("id");
            if(request)
                while(!closed && await ui.InvokeAsync(()=>InlinePrompt.Active).Task.ConfigureAwait(false))
                    await Task.Delay(120).ConfigureAwait(false);
            if(!closed)await ui.InvokeAsync(()=>Handle(message),request?DispatcherPriority.Normal:DispatcherPriority.Background).Task.ConfigureAwait(false);
        }
        async void Read(Process source)
        {
            string error="本机会话服务已断开。请重新打开对话。";
            var decoder=new JavaScriptSerializer{MaxJsonLength=16777216};
            try
            {
                Func<Task<Map>> receive=async()=>{
                    if(source==null)return await shared.ReceiveAsync().ConfigureAwait(false);
                    string line=await source.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                    return line==null?null:decoder.Deserialize<Map>(line);
                };
                await Task.Run(()=>Pump(receive,Dispatch,()=>closed)).ConfigureAwait(false);
            }
            catch(Exception) { error="接收 Codex 事件失败，请关闭本窗口后重试。"; }
            if(!closed && !ui.HasShutdownStarted)
                await ui.InvokeAsync(()=>{if(!closed){disconnected=true;Finish(error);}}).Task.ConfigureAwait(false);
        }
        public Task Send(object[] input,string selectedModel=null,string selectedEffort=null,string selectedTier=null,Action<string,string> onRepaired=null)
        {
            if(closed || disconnected)throw new InvalidOperationException("连接已断开，请重新打开对话。");
            var receipt=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if(Busy)
            {
                if(onRepaired!=null)throw new InvalidOperationException("请等待原会话结束后再处理错误。");
                if(!CanSteer)throw new InvalidOperationException("尚未获取当前轮次，请稍后再发送。");
                steerTurn=turn;steering=receipt;
                try{Call(5,"turn/steer",new{threadId=ThreadId,expectedTurnId=turn,input=input,clientUserMessageId=Guid.NewGuid().ToString("D")});}
                catch{steering=null;throw;}
                return receipt.Task;
            }
            manualStop=stopRequested=stopSent=Interrupted=false;
            afterRepair=onRepaired;
            repairTurn=repairAnswer=null;
            starting=receipt;model=selectedModel;effort=selectedEffort;serviceTier=selectedTier;
            prompt=input;Busy=true;retrying=false;attempts=0;operations.Clear();computerAccess=null;waitingForComputer=false;CompletedTurn=null;
            Summary=new TurnSummary();FinalMessageId=null;
            changed(true,"正在连接本机 Codex…");
            try
            {
                if(process==null && shared==null) Start();
                else if(ready) SendTurn();
                else OpenThread();
            }
            catch(Exception ex){Finish(ex.Message);}
            return receipt.Task;
        }
        internal static Map Options(string folder,bool writable,int level)
        {
            return new Map{
                {"cwd",folder},{"sandbox",level==2?"danger-full-access":writable?"workspace-write":"read-only"},
                {"approvalPolicy",level==2?"never":"on-request"},{"approvalsReviewer",level==1?"auto_review":"user"}
            };
        }
        void OpenThread()
        {
            var options=Options(folder,writable,PermissionMode);
            if(accountRoute!=null)
            {
                options["modelProvider"]=accountRoute.ModelProvider;
                if(accountRoute.Relay)options["model"]=accountRoute.PickModel(model);
            }
            if(Ephemeral)options["ephemeral"]=true;
            else if(PreviewReady!=null)
                options["developerInstructions"]="任务中心会用内置浏览器展示本轮生成的网页预览。使用 Artideck 生成预览时请运行 adeck start --background --no-open，保留标准输出中的 Artifact 和本机 Open 或 Local 地址。除非用户明确要求用外部浏览器，否则不要使用 --open 或其他方式启动系统浏览器。";
            if(String.IsNullOrEmpty(ThreadId))Call(2,"thread/start",options);
            else
            {
                options["threadId"]=ThreadId;
                options["excludeTurns"]=true;
                Call(2,"thread/resume",options);
            }
        }
        internal static Map TurnRequest(string thread,object[] input,string model,string effort,string tier)
        {
            var data=new Map{{"threadId",thread},{"input",input}};
            if(!String.IsNullOrEmpty(model))data["model"]=model;
            if(!String.IsNullOrEmpty(effort))data["effort"]=effort;
            if(!String.IsNullOrEmpty(tier))data["serviceTier"]=tier;
            return data;
        }
        void SendTurn()
        {
            if(accountRoute!=null && accountRoute.Relay)
            {
                string selected=accountRoute.PickModel(model);
                if(selected!=model)effort=null;
                model=Model=selected;serviceTier=null;
            }
            Call(3,"turn/start",TurnRequest(ThreadId,prompt,model,effort,serviceTier));
            prompt=null;
            changed(true,"等待接收…");
        }
        void Finish(string status)
        {
            // 发送回执只代表已接收。仅在本次补充对应的轮次正常结束后回调一次。
            var resume=afterRepair;
            var answer=repairAnswer;
            bool completed=status=="本轮已完成" && !stopRequested && repairTurn!=null && repairTurn==CompletedTurn;
            afterRepair=null;
            repairTurn=repairAnswer=null;
            if(starting!=null)
            {
                if(Interrupted)starting.TrySetCanceled();else starting.TrySetException(new IOException(status));
                starting=null;
            }
            if(steering!=null){steering.TrySetException(new IOException("补充消息未获回执，请核实后再发送。"));steering=null;}
            Busy=false;
            turn=null;computerAccess=null;
            changed(false,status);
            if(resume!=null && !closed)resume(completed?CompletedTurn:null,completed?answer:null);
        }
        public void Interrupt(bool manual=false)
        {
            if(!Busy || stopSent)return;
            if(manual)manualStop=true;
            stopRequested=true;ForgetComputerAccess();
            changed(true,"正在停止…");
            // 用户可能在启动回执之前点击停止。取得本轮编号后只发送一次。
            if(String.IsNullOrEmpty(turn))return;
            try{Call(4,"turn/interrupt",new {threadId=ThreadId,turnId=turn});stopSent=true;}
            catch{manualStop=stopRequested=false;changed(true,"停止请求失败，请重试。");throw;}
        }
        internal void Handle(Map message)
        {
            if(closed) return;
            string method=Str(message,"method");
            Map args=Obj(message,"params");
            if(method=="account/updated" && !message.ContainsKey("id"))
            {
                if(accountRoute==null && AccountUpdated!=null)AccountUpdated();
                return;
            }
            if(method=="" && message.ContainsKey("id"))
            {
                var result=Obj(message,"result");
                var error=Obj(message,"error");
                if(error!=null)
                {
                    if(Str(message,"id")=="8")
                    {
                        Finish("无法确认 API 登录，未发送。");return;
                    }
                    if(Str(message,"id")=="6")
                    {
                        if(TitleFailed!=null)TitleFailed(new IOException(Str(error,"message")));
                    }
                    else if(Str(message,"id")=="4")
                    {
                        manualStop=stopRequested=stopSent=false;
                        if(Busy)changed(true,"停止请求失败，任务可能仍在执行。");
                    }
                    else if(Str(message,"id")=="5")
                    {
                        if(steering!=null)steering.TrySetException(new IOException("未追加："+Str(error,"message")));
                        steering=null;
                    }
                    else
                    {
                        if(AccountFailure!=null)AccountFailure(Str(error,"message"));
                        Finish("Codex 请求失败："+Str(error,"message"));
                    }
                    return;
                }
                switch(Str(message,"id"))
                {
                    case "1":
                        Write(new {method="initialized",@params=new{}});
                        if(accountRoute==null)OpenThread();
                        else if(accountRoute.Chat)Call(9,"account/read",new{refreshToken=false});
                        else Call(7,"config/read",new{});
                        break;
                    case "7":
                        if(accountRoute==null || !accountRoute.Matches(Obj(result,"config")))
                        {Finish("API 地址或临时凭据配置不匹配，未发送。");return;}
                        Call(8,"account/login/start",new{type="apiKey",apiKey=accountRoute.Key});
                        break;
                    case "8":
                        if(!GptIdentity.KeyType(Str(result,"type"))){Finish("未确认 API 登录，未发送。");return;}
                        OpenThread();break;
                    case "9":
                        if(Str(Obj(result,"account"),"type")!="chatgpt" ||
                            !String.IsNullOrEmpty(accountRoute.User) && Str(result,"userId")!=accountRoute.User)
                        {
                            if(AccountFailure!=null)AccountFailure("not_authenticated");
                            Finish("ChatGPT 登录已失效或身份变化，未发送。");return;
                        }
                        OpenThread();break;
                    case "2":
                        var thread=Obj(result,"thread");
                        if(!String.Equals(Store.Normalize(Str(thread,"cwd")),Store.Normalize(folder),StringComparison.OrdinalIgnoreCase))
                        { Finish("返回的工作目录与选择不符，未发送。");return; }
                        string received=Guid.Parse(Str(thread,"id")).ToString("D");
                        if(ThreadId!=null && (received!=ThreadId || Str(Obj(thread,"status"),"type")=="active"))
                        {Finish("原会话已发生变化，未发送。");return;}
                        if(ThreadId!=null && Store.Running(ThreadId)){Finish("原会话仍在执行，请刷新。");return;}
                        Model=model??Str(result,"model");Effort=effort??Str(result,"reasoningEffort");
                        ThreadId=received;
                        ready=true;SendTurn();break;
                    case "3":
                        if(!Busy || starting==null)break;
                        turn=Str(Obj(result,"turn"),"id");
                        if(String.IsNullOrEmpty(turn)){Finish("未收到轮次编号，请核实会话。");return;}
                        computerAccess=new ComputerAccess(ThreadId,turn);
                        if(afterRepair!=null)repairTurn=turn;
                        if(starting!=null)starting.TrySetResult(true);
                        starting=null;
                        // 首轮已接收后再命名，避免空会话尚未落盘。命名失败不能让用户重复发送。
                        if(!String.IsNullOrEmpty(NewThreadTitle) && !Ephemeral)
                        {
                            var name=NewThreadTitle;
                            NewThreadTitle=null;
                            try{Call(6,"thread/name/set",new{threadId=ThreadId,name=name});}
                            catch(Exception ex){if(TitleFailed!=null)TitleFailed(ex);}
                        }
                        if(stopRequested)Interrupt();else changed(true,"正在思考…");
                        break;
                    case "5":
                        if(steering==null)break;
                        if(Str(result,"turnId")==steerTurn)steering.TrySetResult(true);
                        else steering.TrySetException(new IOException("未收到本轮的发送回执，请核实会话。"));
                        steering=null;break;
                }
                return;
            }
            if(message.ContainsKey("id"))
            {
                if(!Busy || ThreadId==null || Str(args,"threadId")!=ThreadId || (turn!=null && Str(args,"turnId")!="" && Str(args,"turnId")!=turn))
                {
                    Write(new {id=message["id"],error=new {code=-32602,message="Thread mismatch"}});return;
                }
                if(method==ChatView.ToolPermissionRequest)
                {
                    var access=ActiveComputerAccess;
                    if(access!=null && access.Allows(args))
                    {
                        Write(new{id=message["id"],result=new{action="accept",content=new Map()}});
                        return;
                    }
                }
                object patch;
                if(method=="item/fileChange/requestApproval" && edits.TryGetValue(Str(args,"itemId"),out patch))
                    args["changes"]=patch;
                waitingForComputer=method==ChatView.ToolPermissionRequest && ComputerAccess.Known(Str(args,"serverName"));
                changed(true,method=="item/tool/requestUserInput"?"等待你的回复…":"等待批准…");
                if(method=="item/tool/requestUserInput" && InputRequested!=null)
                {
                    // 等待用户时继续接收停止、完成和其他工具事件，避免旧回复发往下一轮。
                    string expectedTurn=turn;
                    InputRequested(args,reply=>{
                        if(closed || !Busy || stopRequested || turn!=expectedTurn)return;
                        try{Write(new {id=message["id"],result=reply});}
                        catch(Exception ex){Finish("发送回复失败，"+ex.GetBaseException().Message);return;}
                        changed(true,operations.Values.LastOrDefault()??"正在思考…");
                    });
                    return;
                }
                string approvalTurn=turn;
                object decision=approve(method,args);
                waitingForComputer=false;
                if(closed || !Busy || turn!=approvalTurn)return;
                if(Busy && !stopRequested)changed(true,operations.Values.LastOrDefault()??"正在思考…");
                if(decision==null) Write(new {id=message["id"],error=new {code=-32601,message="Unsupported request"}});
                else Write(new {id=message["id"],result=decision});
                return;
            }
            if(String.IsNullOrEmpty(ThreadId) || Str(args,"threadId")!=ThreadId || !Busy) return;
            string incoming=Str(args,"turnId");
            if(turn!=null && incoming!="" && turn!=incoming)return;
            if(method=="error")
            {
                retrying=Str(args,"willRetry")=="True";
                ForgetComputerAccess();
                string why=Str(Obj(args,"error"),"message");
                if(retrying)
                {
                    attempts++;
                    var n=System.Text.RegularExpressions.Regex.Match(why,@"\b\d+\s*/\s*\d+\b");
                    changed(Busy,"正在重连… "+(n.Success?n.Value:"第 "+attempts+" 次"));
                }
                else
                {
                    if(AccountFailure!=null)AccountFailure(Str(Obj(args,"error"),"codexErrorInfo")+" "+why);
                    changed(Busy,why);
                }
                return;
            }
            if(retrying && method.StartsWith("item/")){retrying=false;changed(Busy,operations.Values.LastOrDefault()??"正在思考…");}
            var item=Obj(args,"item");
            var current=Obj(args,"turn");
            switch(method)
            {
                case "turn/started":
                    turn=Str(current,"id");
                    if(computerAccess!=null && computerAccess.Turn!=turn)computerAccess=null;
                    if(stopRequested)Interrupt();else changed(true,"正在思考…");
                    break;
                case "item/commandExecution/outputDelta":
                    if(OutputReceived!=null)OutputReceived(Str(args,"itemId"),Str(args,"delta"));
                    break;
                case "item/agentMessage/delta":display("增量",Str(args,"itemId"),Str(args,"delta"));break;
                case "item/started":
                case "item/completed":
                    string type=Str(item,"type"),id=Str(item,"id");
                    string phase=type=="commandExecution"?"正在执行命令…":type=="fileChange"?"正在编辑文件…":type=="reasoning"?"正在思考…":type=="agentMessage"?"正在回复…":type=="webSearch"?"正在搜索…":"正在执行…";
                    if(type=="mcpToolCall" && ComputerAccess.Known(Str(item,"server")) && incoming!="" && incoming==turn && id!="")
                        phase=ComputerPhase;
                    if(type!="userMessage")Activity(id,phase,method=="item/started");
                    if(type=="fileChange")
                    {
                        if(method=="item/completed")edits.Remove(id);
                        else if(item.ContainsKey("changes"))edits[id]=item["changes"];
                    }
                    if(type=="agentMessage" && method=="item/completed")
                    {
                        if(Str(item,"phase")!="commentary")
                        {
                            FinalMessageId=id;
                            if(Summary!=null)Summary.RecordAnswer(Str(item,"text"));
                        }
                        if(afterRepair!=null && Str(item,"phase")!="commentary")repairAnswer=Str(item,"text");
                        display("Codex",id,Str(item,"text"));
                    }
                    else
                    {
                        var status=Str(item,"status");
                        if(status=="") status=method=="item/started"?"inProgress":"completed";
                        string label=FlowItem.Describe(type,status,Str(item,"tool"));
                        if(type=="mcpToolCall" && status=="failed" && Str(item,"server")=="cua_repl" &&
                            Str(Obj(item,"error"),"message").IndexOf("unknown or expired node_repl continuation",StringComparison.OrdinalIgnoreCase)>=0)
                            label="Computer Use 操作已过期，请重新发起 · 失败";
                        if(type=="commandExecution" && SharedServer.Rows(item,"commandActions").Any(x=>Str(x,"type")=="read"))label=label.Replace("执行命令","读取文件");
                        if(type=="imageView" && Str(item,"path")!="")display("图片",id,Str(item,"path"));
                        else if(type=="imageGeneration" && Str(item,"savedPath")!="")display("图片",id,Str(item,"savedPath"));
                        else if(StepReceived!=null && (type=="fileChange" || type=="commandExecution"))
                        {
                            var data=new StepData(item);
                            if(data.Status=="")data.Status=status;
                            if(method=="item/completed" && Summary!=null)
                            {
                                var page=Summary.Record(id,data);
                                if(page!=null && PreviewReady!=null && !stopRequested)PreviewReady(page);
                            }
                            StepReceived(id,label,data);
                        }
                        else if(label!="")display("步骤",id,label);
                    }
                    break;
                case "turn/completed":
                    if(turn!=null && !String.IsNullOrEmpty(Str(current,"id")) && Str(current,"id")!=turn)return;
                    var state=Str(current,"status");
                    Interrupted=state=="interrupted";
                    CompletedTurn=Str(current,"id");
                    var failure=Obj(current,"error");
                    if(state=="failed" && AccountFailure!=null)
                        AccountFailure(Str(failure,"codexErrorInfo")+" "+Str(failure,"message"));
                    var reason=Str(failure,"message").Trim();
                    if(accountRoute!=null && accountRoute.Relay && reason.IndexOf("Bad Request",StringComparison.OrdinalIgnoreCase)>=0)
                        reason="中转站拒绝了请求（400）。请检查 "+Model+" 是否支持 Responses 接口及当前输入。";
                    Finish(state=="completed"?"本轮已完成":state=="interrupted"?"已停止":"本轮失败 "+reason);
                    break;
            }
        }

        public void Dispose()
        {
            closed=true;computerAccess=null;
            UpdateComputerActivity();
            afterRepair=null;
            if(starting!=null)starting.TrySetCanceled();
            if(steering!=null)steering.TrySetCanceled();
            if(shared!=null)shared.Dispose();
            if(writer!=null) { try { writer.Close(); } catch(IOException) {} }
            if(process!=null) process.Dispose();
        }
    }
}
