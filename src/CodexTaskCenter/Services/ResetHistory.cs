using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TaskCenter
{
    // 服务可能仅提供剩余张数。只为已经得到成功回执的本机操作补充历史，不根据余额变化猜测消费。
    static class ResetHistory
    {
        static string Digest(string value)
        {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
        }
        static string PathFor(GptIdentity user)
        {
            if(user==null || !user.ChatGpt || String.IsNullOrEmpty(user.WorkspaceId))return null;
            string owner=String.IsNullOrEmpty(user.UserId)?user.SessionId:user.UserId;
            return String.IsNullOrEmpty(owner)?null:Path.Combine(Store.SettingsDir,"gpt-reset-"+Digest(owner+"|"+user.WorkspaceId)+".log");
        }
        static string[] Read(string file)
        {
            if(!File.Exists(file))return new string[0];
            return File.ReadLines(file).Where(x=>{
                long ticks;
                return x.Length<200 && Int64.TryParse(x.Split(' ')[0],out ticks) && ticks>=DateTime.UtcNow.AddDays(-30).Ticks && ticks<=DateTime.UtcNow.Ticks;
            }).Take(200).ToArray();
        }
        internal static bool Append(GptIdentity user,GptCredit card,string request)
        {
            try
            {
                var path=PathFor(user);
                if(path==null)return false;
                Directory.CreateDirectory(Store.SettingsDir);
                string key=Digest(card==null?request:card.Id);
                string line=DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture)+" "+key;
                var previous=Read(path);
                File.WriteAllLines(path,new[]{line}.Concat(previous.Where(x=>!x.EndsWith(" "+key,StringComparison.Ordinal))).Take(200));
                return true;
            }
            catch(IOException){return false;}
            catch(UnauthorizedAccessException){return false;}
        }
        internal static void Include(GptSnapshot state)
        {
            try
            {
                var path=PathFor(state.Current);
                if(path==null)return;
                var known=new HashSet<string>(state.Credits.Where(x=>!String.IsNullOrEmpty(x.Id)).Select(x=>Digest(x.Id)));
                var rows=new List<GptCredit>(state.Credits);
                foreach(var line in Read(path))
                {
                    string[] parts=line.Split(' ');
                    if(parts.Length!=2 || !known.Add(parts[1]))continue;
                    var at=new DateTime(Int64.Parse(parts[0],CultureInfo.InvariantCulture),DateTimeKind.Utc).ToLocalTime();
                    rows.Add(new GptCredit{Title="使用重置卡",Status="已使用 · 本机",DateText=at.ToString("yyyy-MM-dd HH:mm")});
                }
                state.Credits=rows.ToArray();
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
    }
}
