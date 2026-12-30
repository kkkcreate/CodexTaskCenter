using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace TaskCenter
{
    sealed class DeliveryOptions
    {
        public bool Commit=true,Clean=true;
        // 兼容原配置：1 为显式选择任务分支，0 为原来的未设置，使用工作区的远程基准。
        public int Target=2;
        public string Prompt;
        const string CommitPrompt=@"仅为本次待创建的新提交提供模块、类型和中文摘要。新提交遵循 Conventional Commits，例如
feat(工艺管理): 工艺表格新增行号`#{{issueKey}}`

根据修改性质选择 feat、fix、refactor、perf、style 等。工单编号前保留 #，两侧必须使用英文反引号，前面不加空格。不要添加 AI 署名。

";
        internal const string IgnoredFilesRule="验收时跳过 Git 已忽略且未跟踪的本地文件。不要读取、列出、暂存、提交、修改或删除这些文件，不因它们的存在提示用户、要求清理或阻断交付。已跟踪文件的变更及未被忽略的新增文件仍需正常审查。";
        internal const string DefaultPrompt=@"用户已验证当前 Jira 任务，请在独立工作区检查本次交付。

工单  {{issueKey}}  {{issueSummary}}
项目  {{projectName}}  {{projectPath}}
工作区  {{worktreePath}}
任务分支  {{worktreeBranch}}
基准分支  {{baseBranch}}
交付目标  {{remote}} / {{targetBranch}}

结合本次会话、任务要求、仓库规范和实际改动进行审查。逐个检查本次推送新增的代码差异、暂存、未暂存与新增文件。已有提交保留原样，不审查任何已有提交信息的格式。确认功能完整，没有无关变更、调试代码、遗留问题或敏感信息。按需运行必要的只读检查，说明检查结果和未覆盖项，不重复要求用户验收。

"+IgnoredFilesRule+@"

审查所有相关变更，发现问题后继续检查其余文件，合并同一根因，一次列全所有阻断项、影响和修复建议。发现问题、歧义、混入其他任务或需要改变行为时暂停交付。检查通过时给出完整的本次未提交文件清单。

"+CommitPrompt+@"任务中心按设置负责提交、推送、核对远程和清理。禁止自行修改文件、提交、推送、删除工作区、修改 Jira 或触发 Jenkins。";
        internal static readonly KeyValuePair<string,string>[] Variables={
            new KeyValuePair<string,string>("issueKey","Jira 工单编号"),
            new KeyValuePair<string,string>("issueSummary","工单标题"),
            new KeyValuePair<string,string>("projectName","本地项目名称"),
            new KeyValuePair<string,string>("projectPath","本地项目路径"),
            new KeyValuePair<string,string>("worktreePath","独立工作区路径"),
            new KeyValuePair<string,string>("worktreeBranch","工作区任务分支"),
            new KeyValuePair<string,string>("baseBranch","工作区基准分支"),
            new KeyValuePair<string,string>("targetBranch","推送目标分支"),
            new KeyValuePair<string,string>("remote","远程仓库名称")
        };
        internal string Expand(string[] values,bool createCommit=true)
        {
            string template=Prompt??DefaultPrompt;
            if(!createCommit)template=template.Replace(CommitPrompt,"");
            return Regex.Replace(template,@"\{\{(\w+)\}\}",match=>{
                int i=Array.FindIndex(Variables,v=>v.Key==match.Groups[1].Value);
                if(i<0)throw new IOException("未识别的交付变量 "+match.Value);
                return values[i]??"";
            });
        }
    }

    sealed partial class JiraBoard
    {
        sealed class RuleScope
        {
            public string Scope,Label;
            public ProjectPreset Project;
            public override string ToString(){return Label;}
        }
        IEnumerable<RuleScope> RuleScopes()
        {
            foreach(string id in prefs.Accounts.Select(a=>a.Identity).Concat(sessions.Keys).Distinct())
            {
                var account=ProfileFor(id);
                if(account==null || editingAccount==null || editingAccount.Identity!=id)continue;
                var name=String.IsNullOrWhiteSpace(account.Alias)?account.User+" · "+account.Site:account.Alias;
                yield return new RuleScope{Scope=id,Label="账号  /  "+name};
                foreach(var p in prefs.Presets.Where(p=>p.Scope==id).OrderBy(p=>p.Code))
                    yield return new RuleScope{Scope=id,Project=p,Label=name+"  /  "+p.Code};
            }
        }
        DeliveryOptions DeliveryRule(string scope,ProjectPreset preset=null)
        {
            if(preset!=null && preset.Delivery!=null)return preset.Delivery;
            DeliveryOptions rule;
            return scope!=null && prefs.AccountDelivery.TryGetValue(scope,out rule)?rule:prefs.Delivery;
        }
        ProjectPreset DeliveryProject(string scope,string key)
        {
            return prefs.Presets.FirstOrDefault(p=>p.Scope==scope && p.Code==key.Split('-')[0]);
        }
        void RefreshDeliveryScopes()
        {
            var list=UI<ComboBox>("DeliveryScope");
            var choices=new[]{new RuleScope{Label="全局默认"}}.Concat(RuleScopes()).ToList();
            var current=list.Items.OfType<RuleScope>().ToList();
            // 在同一账号的分类间切换时保留尚未保存的提示词。
            if(current.Count==choices.Count && current.Zip(choices,(a,b)=>a.Scope==b.Scope && a.Project==b.Project && a.Label==b.Label).All(same=>same))return;
            list.ItemsSource=choices;
            list.SelectedIndex=0;
        }
        void SetupDelivery()
        {
            var list=UI<ComboBox>("DeliveryScope");
            var inherit=Flag("DeliveryInherit");
            var target=UI<ComboBox>("DeliveryTarget");
            var prompt=Box("DeliveryPrompt");
            Action refresh=()=>{
                bool own=inherit.IsChecked!=true;
                UI<StackPanel>("DeliveryFields").IsEnabled=own;
            };
            Action read=()=>{
                var item=list.SelectedItem as RuleScope;
                if(item==null)return;
                bool global=item.Scope==null;
                Show("DeliveryInherit",!global);
                inherit.IsChecked=!global && (item.Project==null?!prefs.AccountDelivery.ContainsKey(item.Scope):item.Project.Delivery==null);
                var value=DeliveryRule(item.Scope,item.Project);
                Flag("DeliveryCommit").IsChecked=value.Commit;
                Flag("DeliveryClean").IsChecked=value.Clean;
                target.SelectedIndex=value.Target==1?1:0;prompt.Text=value.Prompt??DeliveryOptions.DefaultPrompt;
                Label("DeliveryState").Text=global?"项目设置优先，其次为账号和全局默认。":"只对所选范围生效。";
                refresh();
            };
            list.SelectionChanged+=(s,e)=>read();
            inherit.Click+=(s,e)=>refresh();
            Btn("DeliveryReset").Click+=(s,e)=>prompt.Text=DeliveryOptions.DefaultPrompt;
            Btn("DeliveryCancel").Click+=(s,e)=>{
                read();
                list.Focus();
                UI<ScrollViewer>("DeliverySection").ScrollToTop();
            };
            Btn("DeliveryInsert").Click+=(s,e)=>{
                var menu=new ContextMenu{Placement=PlacementMode.Bottom,PlacementTarget=Btn("DeliveryInsert"),VerticalOffset=4,
                    Style=(Style)Root.FindResource("workflowMenu")};
                foreach(var variable in DeliveryOptions.Variables)
                {
                    string token="{{"+variable.Key+"}}";
                    var row=new DockPanel();
                    row.Children.Add(new TextBlock{Text=variable.Value,Width=118,VerticalAlignment=VerticalAlignment.Center});
                    row.Children.Add(new TextBlock{Text=token,Foreground=Ink("#586C84"),FontSize=12,
                        FontFamily=new System.Windows.Media.FontFamily("Consolas"),VerticalAlignment=VerticalAlignment.Center});
                    var line=new MenuItem{Header=row,Style=(Style)Root.FindResource("workflowItems")};
                    System.Windows.Automation.AutomationProperties.SetName(line,variable.Value+" "+token);
                    line.Click+=(o,a)=>{int pos=prompt.SelectionStart;prompt.SelectedText=token;prompt.Select(pos+token.Length,0);prompt.Focus();};
                    menu.Items.Add(line);
                }
                DropMenu.Toggle(menu);
            };
            Job("DeliverySave",()=>{
                var item=(RuleScope)list.SelectedItem;
                if(item==null || item.Scope!=null && (editingAccount==null || item.Scope!=editingAccount.Identity) ||
                   item.Project!=null && !prefs.Presets.Contains(item.Project))throw new IOException("设置范围有变化，请重新选择交付设置。");
                var value=new DeliveryOptions{Target=target.SelectedIndex==1?1:2,Commit=Flag("DeliveryCommit").IsChecked==true,
                    Clean=Flag("DeliveryClean").IsChecked==true,Prompt=prompt.Text.Trim()};
                if(inherit.IsChecked==true)value=null;
                else
                {
                    if(value.Prompt=="")throw new IOException("请填写交付提示词。");
                    value.Expand(new string[DeliveryOptions.Variables.Length]);
                    if(value.Prompt==DeliveryOptions.DefaultPrompt)value.Prompt=null;
                }
                DeliveryOptions before=null;
                if(item.Project!=null)before=item.Project.Delivery;
                else if(item.Scope==null)before=prefs.Delivery;
                else prefs.AccountDelivery.TryGetValue(item.Scope,out before);
                Action<DeliveryOptions> set=v=>{
                    if(item.Project!=null)item.Project.Delivery=v;
                    else if(item.Scope==null)prefs.Delivery=v;
                    else if(v==null)prefs.AccountDelivery.Remove(item.Scope);
                    else prefs.AccountDelivery[item.Scope]=v;
                };
                set(value);
                try{prefs.Save(prefsFile);}catch{set(before);throw;}
                read();ReportResult("已保存交付设置 · "+item.Label);
                return System.Threading.Tasks.Task.CompletedTask;
            });
            SetupJenkins();
        }
    }
}
