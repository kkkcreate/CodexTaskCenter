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
        internal static void Run(string site,string root)
        {
            if(!new Uri(site).IsLoopback || !File.Exists(Path.Combine(root,".fixture")))throw new Exception("仅允许使用模拟服务和临时仓库");
            var server=new JenkinsServer{Site=site,Alias="测试服务",Id="ci",User="demo-user"};
            server.Remember("sample-pass");
            string job=JenkinsClient.JobPath(server,site+"/view/demo/job/team/job/app/135/changes");
            var api=new JenkinsClient(server,job);
            Expect(job=="team/app" && api.Jobs().Contains(job),"文件夹任务与变更页地址解析");
            Expect(new JenkinsClient(server,"busy").BusyReason().Contains("执行") && new JenkinsClient(server,"queued").BusyReason().Contains("排队"),"构建与排队时阻止重复提交");
            Reject(()=>new JenkinsClient(server,"params").BusyReason(),"拦截带参数任务");
            Expect(api.BusyReason()==null && api.Start()==81,"密码登录会话与防跨站请求凭据");
            Expect(api.QueueNumber(81)==137 && api.Result(137,81)=="SUCCESS","精确跟踪队列和成功构建");
            Expect(api.QueueNumber(83)==139 && api.QueueNumber(84)==-1,"重启后恢复过期队列与取消状态");
            Reject(()=>api.QueueNumber(85),"过期队列不能借用最新构建");
            Reject(()=>api.Result(137,82),"不采信其他队列结果");
            server.Token=true;
            var token=new JenkinsClient(server,job);
            Expect(token.Start()==82 && token.Result(138,82)=="FAILURE" && token.ConsoleTail(138)=="failure\ntoken=***","令牌登录、失败状态和日志脱敏");
            var profile=new LoginProfile{User="private-user",Alias="产品研发",Site="https://jira.example.invalid"};
            profile.Remember("private-pass");
            var cfg=new JenkinsConfig{DefaultId="ci"};
            cfg.Servers.Add(server);
            cfg.Servers.Add(new JenkinsServer{Site="https://ci.example.invalid",Id="second",Alias="第二站点"});
            cfg.Jobs.Add("APP",new JenkinsBinding{Server="ci",Job=job,EnvironmentUrl="https://app.example.invalid/test?key=hidden"});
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
                prefs.Presets.Single().RunCommand=="pnpm dev","默认服务器与项目例外、运行命令回读");
            Expect(ConfigFile.Accepts(Path.Combine(root,"配置.ctconfig")) && !ConfigFile.Accepts("x.txt") && !SharedConfig.ValidCommand("pnpm dev; evil"),"配置文件类型与命令限制");
            var repo=Path.Combine(root,"repo");
            var w=Worktrees.Plan(repo,"refs/heads/main","test","PM2SITPDM-312");
            Worktrees.Create(w);
            var options=new DeliveryOptions{Enabled=true,Target=1};
            File.WriteAllText(Path.Combine(w.Folder,"示例 demo.txt"),"示例\n");
            var git=new DeliveryGit(w,options);
            var reply=new DeliveryReview{approved=true,type="feat",module="工艺管理",summary="工艺表格新增行号",checks="模拟审查通过",files=new string[0]};
            Reject(()=>git.Commit(reply),"拒绝与审查清单不符的改动");
            reply.files=git.Files;
            git.Commit(reply);
            Expect(git.Subject=="feat(工艺管理): 工艺表格新增行号`#PM2SITPDM-312`" && Worktrees.CheckRelease(w).Warning!="","提交保留工单号两侧反引号并识别未推送");
            git.Push();git.Confirm();
            Expect(Worktrees.CheckRelease(w).Warning=="" && Directory.Exists(w.Folder),"推送到临时裸仓库后保留工作区");
            Worktrees.Git(repo,"push","origin",git.Head+":refs/heads/unrelated");
            Worktrees.Git(repo,"push","origin",":refs/heads/"+w.Branch);
            Expect(Worktrees.CheckRelease(w).Warning!="","远端无关分支不作为清理依据");
            var svg=ChatView.DocumentHtml("demo.svg","<svg xmlns='http://www.w3.org/2000/svg' width='12' height='12'><circle r='6'/></svg>");
            Expect(svg.Contains("data:image/svg+xml;base64") && ChatView.DocumentHtml("font.svg","<svg><font><glyph d='M1 1 L2 2' glyph-name='star'/></font></svg>").Contains("<figcaption>star"),"普通 SVG 与字形预览");
            Expect(ChatView.DocumentHtml("test.md","# 测试\n<script>bad()</script>").Contains("<h1>测试</h1>") && !ChatView.DocumentHtml("test.md","<script>bad()</script>").Contains("<script>bad()"),"Markdown 渲染与脚本隔离");
        }
    }
}
