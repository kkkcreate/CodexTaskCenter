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
        public bool Enabled=false,Commit=true,Push=true,Clean=true;
        public int Target=0;
        public string Prompt;
        internal const string DefaultPrompt=@"用户已验证当前 Jira 任务，请在独立工作区检查本次交付。

工单  {{issueKey}}  {{issueSummary}}
项目  {{projectName}}  {{projectPath}}
工作区  {{worktreePath}}
任务分支  {{worktreeBranch}}
基准分支  {{baseBranch}}
交付目标  {{remote}} / {{targetBranch}}

结合本次会话、任务要求、仓库规范和实际改动进行审查。逐个检查已有提交、暂存、未暂存与新增文件。确认功能完整，没有无关变更、调试代码、遗留问题或敏感信息。按需运行必要的只读检查，说明检查结果和未覆盖项，不重复要求用户验收。

发现问题、歧义、混入其他任务或需要改变行为时暂停交付，明确说明原因。仅在检查通过时给出准确的业务模块、简洁的中文摘要和完整的本次文件清单。提交遵循 Conventional Commits，例如
feat(工艺管理): 工艺表格新增行号`#{{issueKey}}`

根据修改性质选择 feat、fix、refactor、perf、style 等。工单编号前保留 #，两侧必须使用英文反引号，前面不加空格。不要添加 AI 署名。

任务中心按设置负责提交、推送、核对远程和清理。禁止自行修改文件、提交、推送、删除工作区、修改 Jira 或触发 Jenkins。";
        internal static readonly string[] Variables={"issueKey","issueSummary","projectName","projectPath","worktreePath","worktreeBranch","baseBranch","targetBranch","remote"};
        internal string Expand(string[] values)
        {
            return Regex.Replace(Prompt??DefaultPrompt,@"\{\{(\w+)\}\}",match=>{
                int i=Array.IndexOf(Variables,match.Groups[1].Value);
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
                if(account==null)continue;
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
        void SetupDelivery()
        {
            var list=UI<ComboBox>("DeliveryScope");
            var inherit=Flag("DeliveryInherit");
            var target=UI<ComboBox>("DeliveryTarget");
            var enabled=Flag("DeliveryEnabled");
            var push=Flag("DeliveryPush");
            var prompt=Box("DeliveryPrompt");
            Action refresh=()=>{
                bool own=inherit.IsChecked!=true;
                UI<StackPanel>("DeliveryFields").IsEnabled=own;
                target.IsEnabled=enabled.IsChecked==true && push.IsChecked==true;
                Flag("DeliveryClean").IsEnabled=enabled.IsChecked!=true || push.IsChecked==true;
                Flag("DeliveryCommit").IsEnabled=push.IsEnabled=enabled.IsChecked==true;
                Label("DeliveryHelp").Text=enabled.IsChecked==true?"AI 审查通过后，按以下规则交付。Jenkins 需在工单中手动部署。":"关闭后沿用手动提交和推送，验证时仍会核对工作区。";
            };
            Action read=()=>{
                var item=list.SelectedItem as RuleScope;
                if(item==null)return;
                bool global=item.Scope==null;
                Show("DeliveryInherit",!global);
                inherit.IsChecked=!global && (item.Project==null?!prefs.AccountDelivery.ContainsKey(item.Scope):item.Project.Delivery==null);
                var value=DeliveryRule(item.Scope,item.Project);
                enabled.IsChecked=value.Enabled;push.IsChecked=value.Push;
                Flag("DeliveryCommit").IsChecked=value.Commit;
                Flag("DeliveryClean").IsChecked=value.Clean;
                target.SelectedIndex=value.Target;prompt.Text=value.Prompt??DeliveryOptions.DefaultPrompt;
                Label("DeliveryState").Text=global?"项目设置优先，其次为账号和全局默认。":"只对所选范围生效。";
                refresh();
            };
            var section=UI<Expander>("DeliverySection");
            section.Expanded+=(s,e)=>{
                list.ItemsSource=new[]{new RuleScope{Label="全局默认"}}.Concat(RuleScopes()).ToList();
                list.SelectedIndex=0;
            };
            list.SelectionChanged+=(s,e)=>read();
            inherit.Click+=(s,e)=>refresh();enabled.Click+=(s,e)=>refresh();push.Click+=(s,e)=>refresh();
            Btn("DeliveryReset").Click+=(s,e)=>prompt.Text=DeliveryOptions.DefaultPrompt;
            Btn("DeliveryCancel").Click+=(s,e)=>read();
            Btn("DeliveryInsert").Click+=(s,e)=>{
                var menu=new ContextMenu{Placement=PlacementMode.Bottom,PlacementTarget=Btn("DeliveryInsert")};
                foreach(var key in DeliveryOptions.Variables)
                {
                    string token="{{"+key+"}}";
                    var line=new MenuItem{Header=token};
                    line.Click+=(o,a)=>{int pos=prompt.SelectionStart;prompt.SelectedText=token;prompt.Select(pos+token.Length,0);prompt.Focus();};
                    menu.Items.Add(line);
                }
                menu.IsOpen=true;
            };
            Job("DeliverySave",()=>{
                var item=(RuleScope)list.SelectedItem;
                if(item==null || item.Project!=null && !prefs.Presets.Contains(item.Project))throw new IOException("项目预设有变化，请重新展开交付设置。");
                var value=new DeliveryOptions{Enabled=enabled.IsChecked==true,Target=target.SelectedIndex,Commit=Flag("DeliveryCommit").IsChecked==true,
                    Push=push.IsChecked==true,Clean=Flag("DeliveryClean").IsChecked==true,Prompt=prompt.Text.Trim()};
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
