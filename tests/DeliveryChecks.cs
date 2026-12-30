using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;

namespace TaskCenter
{
    static class DeliveryChecks
    {
        static void Expect(bool ok,string name)
        {
            if(!ok)throw new Exception(name);
            Console.WriteLine("通过 "+name);
        }
        static void Reject(Action action,string name)
        {
            try{action();}catch(IOException){Expect(true,name);return;}
            throw new Exception(name);
        }
        static void CheckSweep(string root,string repo)
        {
            if(!File.Exists(Path.Combine(root,".fixture")) || Path.GetFullPath(repo)!=Path.Combine(root,"repo") ||
                Worktrees.Git(repo,"remote","get-url","origin").Replace('/','\\')!=Path.Combine(root,"remote.git"))
                throw new IOException("工作区清理测试只能使用本地模拟仓库。");
            string head=Worktrees.Git(repo,"rev-parse","HEAD");
            string folder=Directory.CreateDirectory(Path.Combine(root,"清理测试")).FullName;
            var records=new List<Workspace>();
            int number=100;
            Func<Workspace> create=()=>{
                var w=Worktrees.Plan(repo,"refs/heads/main","test","SWEEP-"+(++number),folder);
                Worktrees.Git(repo,"worktree","add","--no-track","-b",w.Branch,w.Folder,head);
                w.Revision=head;w.Accepted=true;
                records.Add(w);
                return w;
            };
            var released=create();released.Removed=true;
            var orphan=create();records.Remove(orphan);
            var unowned=create();records.Remove(unowned);
            var external=create();records.Remove(external);
            var mismatch=create();records.Remove(mismatch);
            var empty=create();empty.Removed=true;
            var gone=create();
            foreach(var w in new[]{empty,gone})Worktrees.Git(repo,"worktree","remove","--",w.Folder);
            Directory.CreateDirectory(empty.Folder);
            var stale=create();
            Directory.Move(stale.Folder,Path.Combine(root,"暂存原目录"));
            var staged=create();
            File.WriteAllText(Path.Combine(staged.Folder,"local.txt"),"暂存资料");
            Worktrees.Git(staged.Folder,"add","local.txt");
            Directory.Move(staged.Folder,Path.Combine(root,"暂存资料原目录"));
            var modified=create();
            File.WriteAllText(Path.Combine(modified.Folder,"new.txt"),"未提交");
            var ignored=create();
            Directory.CreateDirectory(Path.Combine(repo,".git","info"));
            File.AppendAllText(Path.Combine(repo,".git","info","exclude"),"\n*.private\n");
            File.WriteAllText(Path.Combine(ignored.Folder,"local.private"),"保留本地资料");
            var unpushed=create();
            Worktrees.Git(unpushed.Folder,"commit","--allow-empty","-m","未推送");
            string tip=Worktrees.Git(unpushed.Folder,"rev-parse","HEAD");
            var busy=create();
            var race=create();
            var locked=create();
            Worktrees.Git(repo,"worktree","lock",locked.Folder);
            var fake=Worktrees.Plan(repo,"refs/heads/main","test","SWEEP-800",folder);
            Worktrees.Git(repo,"worktree","add","--no-track","-b",fake.Branch,fake.Folder,"main");
            string unknown=Directory.CreateDirectory(Path.Combine(folder,"SWEEP-801-abbccddeff")).FullName;
            var outside=Worktrees.Plan(repo,"refs/heads/main","test","SWEEP-802");
            records.Add(outside);
            string outsideRoot=Directory.CreateDirectory(Path.GetDirectoryName(outside.Folder)).FullName;
            Worktrees.Git(repo,"worktree","add","--no-track","-b",outside.Branch,outside.Folder,head);
            Func<Workspace,string> block=w=>w==busy?"仍有会话使用":null;
            Func<Workspace,Entry> owner=w=>new Entry{Id=Guid.NewGuid().ToString(),Turn="one",Status="completed",
                DirectoryPath=w.Folder,GitBranch=w.Branch,Originator="codex_task_center"};
            var history=new[]{owner(orphan),owner(fake),owner(external),owner(mismatch)};
            history[2].Originator="Codex Desktop";
            history[3].GitBranch="main";
            var scan=WorkspaceSweep.Scan(folder,records.ToArray(),new[]{repo},block,history);
            Func<Workspace,WorkspaceSweep> find=w=>scan.Single(s=>s.Work.Folder==w.Folder);
            foreach(var w in new[]{released,orphan,empty,gone,stale,race})
                Expect(find(w).Blocked==null,"残留工作区可预检 "+w.Key+" "+find(w).Kind+" "+find(w).Blocked);
            Expect(find(orphan).Orphan && !find(released).Orphan && find(busy).Blocked=="仍有会话使用" &&
                scan.All(x=>x.Work.Folder!=fake.Folder && x.Work.Folder!=outside.Folder && x.Work.Folder!=unknown && x.Work.Folder!=repo),
                "只接管有明确创建证据的工作树，排除相似分支、同名目录、源项目及根外登记");
            Expect(scan.All(x=>x.Work.Folder!=unowned.Folder && x.Work.Folder!=external.Folder && x.Work.Folder!=mismatch.Folder),
                "即使完全符合 Git 创建方式，也保留缺少程序归属、其他客户端或分支不匹配的工作树");
            foreach(var w in new[]{ignored,unpushed,staged,modified,locked})
                Console.WriteLine("清理保护 "+w.Key+" "+find(w).Blocked);
            Expect((find(ignored).Blocked??"").Contains("忽略") && (find(unpushed).Blocked??"").Contains("推送") &&
                (find(staged).Blocked??"").Contains("暂存") && find(modified).Blocked!=null && find(locked).Blocked!=null,
                "保留忽略文件、未推送提交、暂存索引、未提交文件及锁定工作区");
            Expect(Directory.Exists(released.Folder) && Directory.Exists(empty.Folder) && Worktrees.TreePaths(repo).Contains(stale.Folder),
                "扫描和取消确认不改变目录或 Git 登记");
            Reject(()=>find(busy).Clean(w=>null),"业务占用的扫描项不可直接执行");
            history[0].Turn="two";
            Reject(()=>find(orphan).Clean(block),"清理前必须再次确认孤立工作树的会话和轮次");
            history[0].Turn="one";
            Reject(()=>find(race).Clean(w=>"验证期间已占用"),"清理前再次核实业务占用");
            race.TurnId="new-turn";
            Reject(()=>find(race).Clean(block),"清理前拒绝更换轮次的登记");
            race.TurnId=null;
            File.WriteAllText(Path.Combine(race.Folder,"new.private"),"确认期间新增");
            Reject(()=>find(race).Clean(block),"确认期间出现忽略文件时停止清理");
            foreach(var w in new[]{released,orphan,empty,gone,stale})find(w).Clean(block);
            var trees=Worktrees.TreePaths(repo);
            Expect(new[]{released,orphan,empty,gone,stale}.All(w=>!Directory.Exists(w.Folder) && !trees.Contains(w.Folder) &&
                Worktrees.Git(repo,"rev-parse","refs/heads/"+w.Branch)==head) && !gone.Removed && released.Removed,
                "逐一移除已确认的工作树、空目录及失效登记，保留分支并由界面更新业务记录");
            Expect(new[]{modified,ignored,unpushed,busy,race,locked,fake,outside,staged,unowned,external,mismatch}.All(w=>trees.Contains(w.Folder)) &&
                Directory.Exists(unknown) && Directory.Exists(outsideRoot) && File.ReadAllText(Path.Combine(race.Folder,"new.private"))=="确认期间新增" &&
                Worktrees.Git(unpushed.Folder,"rev-parse","HEAD")==tip && Worktrees.Git(repo,"rev-parse","HEAD")==head &&
                Worktrees.Git(repo,"status","--porcelain")=="" && Worktrees.Git(repo,"branch","--show-current")=="main",
                "清理不触碰源项目、其他 Git 登记、本地数据和未推送提交");
        }
        internal static void Run(string site,string root)
        {
            if(!new Uri(site).IsLoopback || !File.Exists(Path.Combine(root,".fixture")))throw new Exception("仅允许使用模拟服务和临时仓库");
            var server=new JenkinsServer{Site=site,Alias="测试服务",Id="ci",User="demo-user"};
            server.Remember("sample-pass");
            string job=JenkinsClient.JobPath(server,site+"/view/demo/job/team/job/app/135/changes");
            var api=new JenkinsClient(server,job);
            var views=api.Views();
            Expect(views.Count==4 && views.Last().ToString()=="所有","只加载首页视图并保持顺序");
            Expect(job=="team/app" && new JenkinsClient(server).Jobs("金轮 机电").Single()==job,"跨客户端复用会话、文件夹任务与变更页地址解析");
            Expect(api.Jobs(views[0].Name).SequenceEqual(new[]{"backend/api","frontend/app"}) && !api.Jobs("空视图").Any(),"选定视图下的完整任务路径与空视图");
            Reject(()=>api.Jobs("../job/test"),"拒绝非法视图路径");
            Reject(()=>new JenkinsClient(new JenkinsServer{Site=site}).Views(),"缺少凭据时不会复用同站其他账号的会话");
            var bad=new JenkinsServer{Site=site,User="invalid"};
            bad.Remember("invalid");
            Reject(()=>new JenkinsClient(bad).Views(),"凭据失效时停止重复认证");
            Expect(new JenkinsClient(server,"busy").BusyReason().Contains("执行") && new JenkinsClient(server,"queued").BusyReason().Contains("排队"),"构建与排队时阻止重复提交");
            Reject(()=>new JenkinsClient(server,"params").BusyReason(),"拦截带参数任务");
            Expect(api.BusyReason()==null && api.Start()==81,"密码登录会话与防跨站请求凭据");
            Expect(new JenkinsClient(server,job).QueueNumber(81)==137 && api.Result(137,81)=="SUCCESS","会话失效后自动恢复，跟踪原队列和成功构建");
            Expect(api.QueueNumber(83)==139 && api.QueueNumber(84)==-1,"重启后恢复过期队列与取消状态");
            Reject(()=>api.QueueNumber(85),"过期队列不能借用最新构建");
            Reject(()=>api.Result(137,82),"不采信其他队列结果");
            server.Token=true;
            var token=new JenkinsClient(server,job);
            Expect(server.Session().Cookies.Count==0,"更改认证方式后不沿用旧会话");
            Reject(()=>new JenkinsClient(server,"denied").Start(),"构建被拒绝后不自动重发");
            Expect(token.Start()==82 && token.Result(138,82)=="FAILURE" && token.ConsoleTail(138)=="failure\ntoken=***","令牌登录、失败状态和日志脱敏");
            var lost=new JenkinsClient(server,"lost");
            Expect(new JenkinsClient(server,"proxied").Start()==34244 && lost.Start()==0,"代理前缀、非标准回执与缺失队列号均不重复提交");
            var queued=lost.Locate("match",10000,55,true);
            var resumed=lost.Locate("match",10000,0,false);
            Expect(queued.Queue==88 && queued.Number==0 && queued.Reason=="等待可用节点" && resumed.Number==56 &&
                lost.Locate("different",10000,0,false)==null && lost.Locate("match",12000,0,false)==null,"按当前队列及本次交付提交恢复，不借用其他构建");
            long estimated=0;
            Expect(lost.Result(56,88,(startedAt,ms,duration)=>estimated=ms)==null && estimated==80000,"仍在构建时不提前认定成功");
            var console=new JenkinsClient.LogBuffer();
            Expect(lost.ReadConsole(56,console)=="中文\n" && console.Position==7 && lost.ReadConsole(56,console)=="中文\ntoken=***\n","控制台按字节增量刷新，保留中文并脱敏");

            var profile=new LoginProfile{User="private-user",Alias="产品研发",Site="https://jira.example.invalid"};
            profile.Remember("private-pass");
            var cfg=new JenkinsConfig{DefaultId="ci"};
            cfg.Servers.Add(server);
            cfg.Servers.Add(new JenkinsServer{Site="https://ci.example.invalid",Id="second",Alias="第二站点"});
            cfg.Jobs.Add("APP",new JenkinsBinding{Server="ci",View="金轮 机电",Job=job,EnvironmentUrl="https://app.example.invalid/test?key=hidden"});
            cfg.Jobs.Add("SPECIAL",new JenkinsBinding{Server="second",Job="special"});
            var list=new[]{new ProjectPreset{Scope=profile.Identity,Code="APP",BaseRef="refs/heads/main",Repository="private-folder",RunCommand="pnpm dev"}};
            string data=SharedConfig.Create(profile,list,cfg,true,true,false).Encode();
            Expect(!new[]{"private-user","private-pass","private-folder","demo-user","sample-pass","hidden","pnpm dev",server.Secret,profile.Secret}.Any(data.Contains),"导出不含登录信息、密码、令牌、私有路径、链接参数和默认运行命令");
            var shared=SharedConfig.Decode(SharedConfig.Create(profile,list,cfg,true,true,true).Encode());
            var local=new LoginProfile{Site=profile.Site,User="reader"};
            var prefs=new Preferences();
            var paths=new Dictionary<string,string>{{"APP",root}};
            var file=Path.Combine(root,"sample.settings");
            Expect(shared.Merge(prefs,local,paths,file)==0 && shared.Merge(prefs,local,paths,file)==3,"导入绑定与重复导入不覆盖");
            prefs=Preferences.Load(file);
            var loaded=prefs.Jenkins[local.Identity];
            Expect(loaded.Servers.Count==2 && loaded.Jobs["SPECIAL"].Server!=loaded.DefaultId && loaded.Servers.All(s=>s.Secret==null) &&
                loaded.Jobs["APP"].View=="金轮 机电" && prefs.Presets.Single().RunCommand=="pnpm dev","默认服务器与项目例外、视图与运行命令回读");
            Expect(ConfigFile.Accepts(Path.Combine(root,"配置.ctconfig")) && !ConfigFile.Accepts("x.txt") && !SharedConfig.ValidCommand("pnpm dev; evil"),"配置文件类型与命令限制");
            var repo=Path.Combine(root,"repo");
            CheckSweep(root,repo);
            var w=Worktrees.Plan(repo,"refs/heads/main","test","PM2SITPDM-312");
            Worktrees.Create(w);
            var options=new DeliveryOptions{Target=1};
            var clean=new DeliveryGit(w,new DeliveryOptions());
            Expect(clean.AlreadyPublished && clean.DeliveryHead==w.Revision && !clean.Push(),"基准与实际目标完全一致时可复用版本，不生成空提交");
            Reject(()=>new DeliveryGit(w,options),"本地无改动但指定的远程任务分支不存在时不能误报已推送");
            File.WriteAllText(Path.Combine(w.Folder,"示例 demo.txt"),"示例\n");
            var git=new DeliveryGit(w,options);
            var draft=git.Prompt("工艺表格新增行号","");
            Expect(draft.Contains(DeliveryOptions.IgnoredFilesRule),"验收提示明确跳过被忽略的未跟踪文件");
            var custom=new DeliveryGit(w,new DeliveryOptions{Target=options.Target,Prompt="请核对本轮交付范围。"});
            Expect(custom.Prompt("工艺表格新增行号","").Contains(DeliveryOptions.IgnoredFilesRule),"自定义提示也包含 Git 忽略文件规则");
            Expect(draft.Contains("Conventional Commits") && draft.Contains("仅用于本次未提交文件"),"提交格式只用于 AI 即将新建的提交");
            var reply=new DeliveryReview{approved=true,type="feat",module="工艺管理",summary="工艺表格新增行号",checks="模拟审查通过",files=new string[0]};
            Reject(()=>git.Commit(reply),"拒绝与审查清单不符的改动");
            reply.files=git.Files;
            reply.type="bad";
            Reject(()=>git.Commit(reply),"新建提交继续严格检查 AI 提交类型");
            reply.type="feat";
            git.Commit(reply);
            Expect(git.Subject=="feat(工艺管理): 工艺表格新增行号`#PM2SITPDM-312`" && Worktrees.CheckRelease(w).Warning!="","提交保留工单号两侧反引号并识别未推送");
            git.Push();git.Confirm();
            Expect(Worktrees.CheckRelease(w).Warning=="" && Directory.Exists(w.Folder),"推送到临时裸仓库后保留工作区");
            Worktrees.Git(repo,"push","origin",git.Head+":refs/heads/unrelated");
            Worktrees.Git(repo,"push","origin",":refs/heads/"+w.Branch);
            Expect(Worktrees.CheckRelease(w).Warning!="","远端无关分支不作为清理依据");
            var delivery=new DeliveryGit(w,new DeliveryOptions());
            Reject(()=>delivery.Confirm(),"无关远程分支上的提交不通过部署核对");
            delivery.Push();delivery.Confirm();delivery.Push();
            Expect(delivery.Branch=="main" && Worktrees.RemoteFor(w).ReadHead(repo)==git.Head,"默认推送远程基准分支，重复交付不产生额外提交");
            var unchanged=new DeliveryGit(w,new DeliveryOptions());
            Expect(unchanged.AlreadyPublished && !unchanged.Push(),"远程已包含交付内容时无需再次生成标题或推送");
            const string manualTitle="feat:工艺管理:工艺表格增加行号`#PM2SITPDM-312`";
            string manualFile=Path.Combine(w.Folder,"manual.txt");
            File.WriteAllText(manualFile,"已在远程的代码");
            Worktrees.Git(w.Folder,"add","manual.txt");
            Worktrees.Git(w.Folder,"commit","-m","已同步的其他任务 #APP-204");
            Worktrees.Git(w.Folder,"push","origin","HEAD:refs/heads/main");
            string synced=Worktrees.Git(w.Folder,"rev-parse","HEAD");
            var direct=new DeliveryGit(w,new DeliveryOptions{Commit=false});
            Expect(direct.AlreadyPublished && direct.DeliveryHead==synced && !direct.Push(),"用户自行推送后复用同一远程提交");
            string squashed=Worktrees.Git(w.Folder,"commit-tree","HEAD^{tree}","-p","HEAD^","-m","压缩合并");
            Worktrees.Git(w.Folder,"push","origin",squashed+":refs/heads/"+w.Branch);
            var merged=new DeliveryGit(w,options);
            Expect(merged.AlreadyPublished && merged.DeliveryHead==squashed && !merged.Push(),"同一代码树压缩合并后使用实际目标提交");
            File.WriteAllText(manualFile,"新的行号");
            Expect(!new DeliveryGit(w,new DeliveryOptions()).AlreadyPublished,"手动推送之后的未提交改动仍需交付");
            Worktrees.Git(w.Folder,"commit","-am",manualTitle);
            File.WriteAllText(manualFile,"行号更新");
            Worktrees.Git(w.Folder,"commit","-am","手动调整");
            string manualHead=Worktrees.Git(w.Folder,"rev-parse","HEAD");
            var manual=new DeliveryGit(w,new DeliveryOptions{Commit=false});
            string prompt=manual.Prompt("行号","");
            Expect(prompt.Contains("只审查本次修改直接影响的功能") && prompt.Contains("不跑全量回归") &&
                !prompt.Contains("全量审查"),"只关注本次改动直接影响的功能，不扩展到无关测试");
            Expect(manual.ReviewBase==synced && prompt.Contains(synced+" "+manualHead) && !prompt.Contains("Conventional Commits") &&
                !prompt.Contains("\"type\"") && !prompt.Contains(manualTitle) && prompt.Contains("不读取、评判或改写已有提交信息"),
                "手动提交只审查远程缺少的代码，排除已同步工单，不要求标题或工单后缀");
            manual.Commit(DeliveryReview.Parse("{\"approved\":true,\"checks\":\"代码通过\",\"files\":[]}"));
            Expect(manual.Head==manualHead && manual.Push() && Worktrees.Git(w.Folder,"log","-1","--format=%s","HEAD^")==manualTitle,
                "用户已有提交保留原哈希及原文并正常推送");
            manual.Confirm();
            File.WriteAllText(manualFile,"完成本轮修改");
            Worktrees.Git(w.Folder,"commit","-am","手动调整第二版");
            string parent=Worktrees.Git(w.Folder,"rev-parse","HEAD");
            File.WriteAllText(manualFile,"补充未提交修改");
            delivery=new DeliveryGit(w,new DeliveryOptions());
            reply.files=delivery.Files;
            delivery.Commit(reply);
            Expect(delivery.ReviewBase==manualHead && Worktrees.Git(w.Folder,"rev-parse","HEAD^")==parent && delivery.Subject==git.Subject,
                "已有手动提交与新增改动并存时仅规范新提交，旧提交保持不变");
            File.WriteAllText(Path.Combine(repo,"other.txt"),"其他任务");
            Worktrees.Git(repo,"add","other.txt");Worktrees.Git(repo,"commit","-m","other");
            Worktrees.Git(repo,"push","origin","HEAD:refs/heads/other");
            Worktrees.Git(repo,"fetch","origin","main");
            Worktrees.Git(repo,"rebase","origin/main");
            Worktrees.Git(repo,"push","origin","main");
            bool refresh=false;
            try{delivery.Push();}catch(DeliveryGit.RemoteAdvanced){refresh=true;}
            Expect(refresh,"审查后远程更新，转入自动同步而非强推");
            var pending=new DeliveryGit(w,new DeliveryOptions());
            var sourceHead=Worktrees.Git(repo,"rev-parse","HEAD");
            var combined=pending.Synchronize();
            Expect(combined!=null && Worktrees.Git(w.Folder,"log","-1","--format=%P")==delivery.Head+" "+sourceHead &&
                Worktrees.Git(repo,"rev-parse","HEAD")==sourceHead && Worktrees.Git(repo,"branch","--show-current")=="main" &&
                File.ReadAllText(manualFile)=="补充未提交修改" && File.Exists(Path.Combine(w.Folder,"other.txt")),
                "已有提交与远端分叉时自动合并，保留两边的提交和内容，不切换源项目");
            var integrated=new DeliveryGit(w,new DeliveryOptions(),combined,pending.RemoteKey,pending.TargetHead);
            Expect(integrated.ReviewBase==sourceHead && !integrated.Prompt("验证","").Contains("other.txt") && integrated.Push(),
                "自动合并后只复核本任务差异并正常推送");
            integrated.Confirm();
            Action<string,string> advance=(path,value)=>{
                Worktrees.Git(repo,"fetch","origin","main");
                Worktrees.Git(repo,"merge","--ff-only","origin/main");
                File.WriteAllText(Path.Combine(repo,path),value);
                Worktrees.Git(repo,"add","--",path);
                Worktrees.Git(repo,"commit","-m","其他开发者提交");
                Worktrees.Git(repo,"push","origin","main");
            };
            File.WriteAllText(manualFile,"本地未提交内容");
            File.WriteAllText(Path.Combine(w.Folder,"新增.txt"),"本地新增");
            advance("other.txt","其他任务更新");
            var dirty=new DeliveryGit(w,new DeliveryOptions());
            var moved=dirty.Synchronize();
            Expect(moved!=null && moved.Changes.Length==2 && File.ReadAllText(manualFile)=="本地未提交内容" &&
                File.ReadAllText(Path.Combine(w.Folder,"other.txt"))=="其他任务更新","自动快进时保留未提交和未跟踪内容");
            var checkedGit=new DeliveryGit(w,new DeliveryOptions(),moved);
            reply.files=checkedGit.Files;
            checkedGit.Commit(reply);
            advance("other.txt","再次更新");
            refresh=false;
            try{checkedGit.Push();}catch(DeliveryGit.RemoteAdvanced){refresh=true;}
            var retry=new DeliveryGit(w,new DeliveryOptions());
            moved=retry.Synchronize();
            var verified=new DeliveryGit(w,new DeliveryOptions(),moved);
            Expect(refresh && moved!=null && verified.Push() && !verified.Push(),"推送前远端再次前进可合并再推送，重复交付幂等");
            verified.Confirm();
            File.WriteAllText(manualFile,"本地改动");
            advance("manual.txt","远程改动");
            var overlapping=new DeliveryGit(w,new DeliveryOptions());
            Expect(overlapping.Synchronize()==null && File.ReadAllText(manualFile)=="本地改动","同一文件未提交时保留本地内容先走审查");
            reply.files=overlapping.Files;
            overlapping.Commit(reply);
            var conflict=new DeliveryGit(w,new DeliveryOptions());
            bool stopped=false;
            try{conflict.Synchronize();}catch(IOException ex){stopped=ex.Message.Contains("冲突") && ex.Message.Contains("manual.txt");}
            Expect(stopped && Worktrees.Git(w.Folder,"status","--porcelain")=="" && Worktrees.Git(w.Folder,"rev-parse","HEAD")==overlapping.Head &&
                File.ReadAllText(manualFile)=="本地改动" && Worktrees.RemoteFor(w).ReadHead(repo)==conflict.TargetHead,
                "同一行冲突提示具体文件，保留本地版本，远程未变且无合并残留");
            Check.BindingTest(root,server);
            var svg=ChatView.DocumentHtml("demo.svg","<svg xmlns='http://www.w3.org/2000/svg' width='12' height='12'><circle r='6'/></svg>");
            Expect(svg.Contains("data:image/svg+xml;base64") && ChatView.DocumentHtml("font.svg","<svg><font><glyph d='M1 1 L2 2' glyph-name='star'/></font></svg>").Contains("<figcaption>star"),"普通 SVG 与字形预览");
            Expect(ChatView.DocumentHtml("test.md","# 测试\n<script>bad()</script>").Contains("<h1>测试</h1>") && !ChatView.DocumentHtml("test.md","<script>bad()</script>").Contains("<script>bad()"),"Markdown 渲染与脚本隔离");
        }
    }
}
