using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TaskCenter
{
    // 从本机 CC Switch 只读提取 Codex 的地址、模型、协议和已选密钥，不执行外部配置。
    sealed class CcSwitchSource
    {
        internal string Id,Name,Address,Model,WireApi;
        internal static string Database {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".cc-switch","cc-switch.db");}}
        internal static CcSwitchSource Parse(string id,string name,string config)
        {
            if(String.IsNullOrWhiteSpace(id) || id.Any(Char.IsControl) || String.IsNullOrWhiteSpace(config) || config.Length>65536)return null;
            var values=new Dictionary<string,string>();
            var section="";
            foreach(var raw in config.Split('\n'))
            {
                var line=raw.Trim();
                if(line.StartsWith("["))
                {
                    var part=Regex.Match(line,@"^\[\s*model_providers\s*\.\s*[""']?([a-zA-Z0-9_-]+)[""']?\s*\]\s*(?:#.*)?$");
                    section=part.Success?part.Groups[1].Value+".":"-";
                    continue;
                }
                if(section=="-")continue;
                var match=Regex.Match(line,@"^(model_provider|model|openai_base_url|base_url|wire_api)\s*=\s*([""'])([^""']+)\2\s*(?:#.*)?$");
                if(!match.Success)continue;
                string key=section+match.Groups[1].Value;
                if(values.ContainsKey(key))return null;
                values[key]=match.Groups[3].Value;
            }
            string provider,model,address,wire;
            values.TryGetValue("model",out model);
            values.TryGetValue("model_provider",out provider);
            string prefix=String.IsNullOrEmpty(provider)?"":provider+".";
            if(!values.TryGetValue(prefix+"wire_api",out wire))wire="responses";
            wire=wire.Trim().ToLowerInvariant();
            if(wire!="responses" && wire!="chat")return null;
            if(!values.TryGetValue(prefix+"base_url",out address) &&
                (!String.IsNullOrEmpty(provider) && provider!="openai" || !values.TryGetValue("openai_base_url",out address)))return null;
            if(String.IsNullOrWhiteSpace(address))return null;
            try{address=ApiProfile.Endpoint(address);}catch(IOException){return null;}
            if(String.IsNullOrWhiteSpace(name) || name.Length>80 || name.Any(Char.IsControl) || name.StartsWith("sk-"))name=new Uri(address).Host;
            return new CcSwitchSource{Id=id,Name=name,Address=address,Model=ApiProfile.SafeModel(model)?model:null,WireApi=wire};
        }
        internal static List<CcSwitchSource> List(string file)
        {
            var items=new List<CcSwitchSource>();
            if(!File.Exists(file))return items;
            using(var db=new Reader(file))
            {
                db.Query(@"SELECT id,name,json_extract(settings_config,'$.config') FROM providers
                    WHERE app_type='codex' AND json_valid(settings_config)
                    AND json_type(settings_config,'$.auth.OPENAI_API_KEY')='text'
                    AND length(trim(json_extract(settings_config,'$.auth.OPENAI_API_KEY'))) BETWEEN 1 AND 2048
                    ORDER BY is_current DESC,sort_index,name",row=>{
                        var item=Parse(row(0),row(1),row(2));
                        if(item!=null)items.Add(item);
                    });
            }
            return items;
        }
        internal ApiProfile ReadSelected(string file)
        {
            ApiProfile result=null;
            using(var db=new Reader(file))
            {
                db.Query(@"SELECT id,name,json_extract(settings_config,'$.config'),json_extract(settings_config,'$.auth.OPENAI_API_KEY')
                    FROM providers WHERE app_type='codex' AND id='"+Id.Replace("'","''")+"'",row=>{
                    var current=Parse(row(0),row(1),row(2));
                    if(current==null || current.Address!=Address || current.Name!=Name || current.Model!=Model || current.WireApi!=WireApi)return;
                    result=ApiProfile.Create(Name,Address,row(3).Trim());
                    result.WireApi=current.WireApi;
                    result.PreferredModel=Model;
                });
            }
            if(result==null)throw new IOException("配置已变化，请刷新后重新选择。");
            return result;
        }
    }
}
