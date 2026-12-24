using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace TaskCenter
{
    // 仅保存可再次定位的目标。重试时使用当前登录会话，不保留凭据、命令或委托。
    sealed class TaskNotice
    {
        public string Kind,Scope,Target,Title,Reason,Thread,Turn,Query,Filter;
        public int Start,Size,Attempts;
        public long Time;
        public bool Done;
        public bool Same(TaskNotice other)
        {
            return Kind==other.Kind && Scope==other.Scope && Target==other.Target &&
                Query==other.Query && Start==other.Start && Size==other.Size && Thread==other.Thread && Turn==other.Turn;
        }
        internal static TaskNotice Page(JiraClient api,IssueFilter filter,int start,int size)
        {
            return new TaskNotice{Kind="query",Scope=api.Scope,Query=filter.Jql,Filter=filter.Name,
                Title="Jira 查询失败 · "+filter.Name+" · 第 "+(start/Math.Max(1,size)+1)+" 页",Start=start,Size=size};
        }
        internal static TaskNotice Removal(Workspace w)
        {
            return new TaskNotice{Kind="remove",Scope=w.Scope,Target=w.Tag,Title=w.Key+" · 移除工作区失败",Thread=w.ThreadId,Turn=w.TurnId};
        }
        internal static string Clean(string value)
        {
            string message=Regex.Replace(value??"", @"(?i)(https?://)[^/\s@]+@", "$1");
            message=Regex.Replace(message,@"(?im)(authorization\s*[:=]|(?:password|token|secret|api_key)\s*=)[^\r\n]*","$1 ***");
            return message.Length>4000?message.Substring(0,4000)+"…":message;
        }
    }

    sealed class NoticeLog
    {
        readonly string file;
        readonly JavaScriptSerializer json=new JavaScriptSerializer();
        public List<TaskNotice> Items=new List<TaskNotice>();
        public string Error;
        public NoticeLog(string path)
        {
            file=path;
            if(!File.Exists(path))return;
            try
            {
                var bytes=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
                var rows=json.Deserialize<List<TaskNotice>>(Encoding.UTF8.GetString(bytes));
                Items=rows.Where(n=>n!=null && n.Title!=null).ToList();
            }
            catch(Exception){Error="通知记录读取失败，已保留原文件。本次通知仅在当前窗口保存。";file=null;}
        }
        public void Save()
        {
            if(file==null)return;
            try
            {
                // 未处理的错误始终保留，已处理记录仅保留最近五十条。
                Items=Items.Where(n=>!n.Done).Concat(Items.Where(n=>n.Done).OrderByDescending(n=>n.Time).Take(50)).ToList();
                var bytes=ProtectedData.Protect(Encoding.UTF8.GetBytes(json.Serialize(Items)),null,DataProtectionScope.CurrentUser);
                var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.WriteAllBytes(tmp,bytes);
                if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
                Error=null;
            }
            catch(Exception){Error="通知未能保存到本机，退出后可能丢失。";}
        }
    }
}
