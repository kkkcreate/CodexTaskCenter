using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed class TurnSettings
    {
        public string Model,Effort,Reviewer,Sandbox,ServiceTier;
        public static string Label(string model)
        {
            if(String.IsNullOrEmpty(model))return "默认模型";
            var m=Regex.Match(model,@"(?i)^gpt-(\d+(?:\.\d+)?)(?:-([a-z0-9-]+))?$");
            if(!m.Success)return model;
            string suffix=m.Groups[2].Value.Replace('-',' ');
            return "GPT-"+m.Groups[1].Value+(suffix==""?"":" "+Char.ToUpperInvariant(suffix[0])+suffix.Substring(1));
        }
        public static string Home
        {
            get
            {
                string h=Environment.GetEnvironmentVariable("CODEX_HOME");
                return String.IsNullOrWhiteSpace(h)?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"):h;
            }
        }
        public static TurnSettings Read(string thread,string turn)
        {
            var value=new TurnSettings();
            if(thread==null)
            {
                string config=Path.Combine(Home,"config.toml");
                if(!File.Exists(config))return value;
                foreach(string line in File.ReadLines(config))
                {
                    if(line.TrimStart().StartsWith("["))break;
                    var match=Regex.Match(line,@"^\s*(model|model_reasoning_effort|approvals_reviewer|service_tier)\s*=\s*[""']([\w.-]+)[""']");
                    if(!match.Success)continue;
                    switch(match.Groups[1].Value)
                    {
                        case "model":value.Model=match.Groups[2].Value;break;
                        case "model_reasoning_effort":value.Effort=match.Groups[2].Value;break;
                        case "service_tier":value.ServiceTier=match.Groups[2].Value;break;
                        case "approvals_reviewer":value.Reviewer=match.Groups[2].Value;break;
                    }
                }
                return value;
            }
            string path="";
            using(var db=new Reader(Path.Combine(Home,"state_5.sqlite")))
                db.Query("SELECT model,reasoning_effort,rollout_path FROM threads WHERE id='"+Guid.Parse(thread).ToString("D")+"' AND archived=0",r=>{
                    value.Model=r(0);value.Effort=r(1);path=Store.Normalize(r(2));
                });
            if(path=="" || !path.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase) ||
               !Path.GetFullPath(path).StartsWith(Path.GetFullPath(Path.Combine(Home,"sessions"))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) || !File.Exists(path))return value;
            // 只取本轮上下文的显示配置，忽略消息、工具输出及其他记录。
            var parser=new JavaScriptSerializer{MaxJsonLength=4194304};
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(stream,Encoding.UTF8))
            {
                string line;
                while((line=reader.ReadLine())!=null)
                {
                    if(line.IndexOf("\"turn_context\"",0,Math.Min(line.Length,160),StringComparison.Ordinal)<0)continue;
                    try
                    {
                        var record=parser.Deserialize<Map>(line);
                        if(Conversation.Str(record,"type")!="turn_context")continue;
                        var data=Conversation.Obj(record,"payload");
                        if(Conversation.Str(data,"turn_id")!="" && Conversation.Str(data,"turn_id")!=turn)continue;
                        value.Reviewer=Conversation.Str(data,"approvals_reviewer");
                        value.Sandbox=Conversation.Str(Conversation.Obj(data,"sandbox_policy"),"type");
                        string model=Conversation.Str(data,"model"),effort=Conversation.Str(data,"effort");
                        if(model!="")value.Model=model;
                        if(effort!="")value.Effort=effort;
                        value.ServiceTier=Conversation.Str(data,"service_tier");
                    }
                    catch(ArgumentException){}
                }
            }
            return value;
        }
    }
}
