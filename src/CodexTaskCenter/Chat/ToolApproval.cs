using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    // 只记住用户在本轮明确勾选的应用访问。命令、网页和携带额外权限字段的请求仍逐次处理。
    sealed class ComputerAccess
    {
        readonly HashSet<string> grants=new HashSet<string>(StringComparer.Ordinal);
        readonly string thread;
        internal readonly string Turn;
        internal ComputerAccess(string thread,string turn){this.thread=thread;Turn=turn;}
        internal static bool Known(string server){return server=="cua_repl" || server=="computer-use";}
        internal static string Application(Map args)
        {
            if(!Known(Conversation.Str(args,"serverName")) || Conversation.Str(args,"mode")!="form")return "";
            var match=Regex.Match(Conversation.Str(args,"message"),@"\AAllow Codex to use ([A-Za-z0-9][A-Za-z0-9_-]{0,79})\?\z");
            return match.Groups[1].Value;
        }
        internal string Key(Map args)
        {
            if(String.IsNullOrEmpty(Turn) || String.IsNullOrEmpty(thread) || Conversation.Str(args,"turnId")!=Turn ||
                Conversation.Str(args,"threadId")!=thread)return null;
            string app=Application(args);
            if(app=="" || args.Keys.Except(new[]{"threadId","turnId","serverName","message","mode","environmentId","requestedSchema","_meta"}).Any())return null;
            object value;
            if(args.TryGetValue("_meta",out value) && value!=null && (!(value is Map) || ((Map)value).Count!=0))return null;
            if(args.TryGetValue("environmentId",out value) && value!=null && !(value is string))return null;
            var schema=Conversation.Obj(args,"requestedSchema");
            var fields=Conversation.Obj(schema,"properties");
            if(fields==null || fields.Count!=0 || Conversation.Str(schema,"type")!="object" ||
                schema.Keys.Except(new[]{"type","properties","required","$schema"}).Any())return null;
            if(schema.TryGetValue("$schema",out value) && value!=null && !Equals(value,"https://json-schema.org/draft/2020-12/schema") &&
                !Equals(value,"http://json-schema.org/draft-07/schema#"))return null;
            if(schema.TryGetValue("required",out value) && value!=null && (!(value is IList) || ((IList)value).Count!=0))return null;
            return Conversation.Str(args,"serverName")+"\n"+app+"\n"+Conversation.Str(args,"environmentId");
        }
        internal bool Allows(Map args){return grants.Contains(Key(args));}
        internal void Remember(string key){if(key!=null)grants.Add(key);}
        internal void Clear(){grants.Clear();}
    }

    sealed partial class ChatView
    {
        internal const string ToolPermissionRequest="mcpServer/elicitation/request";
        internal bool ComputerUseEnabled {get{return permissionDefaults==null || permissionDefaults.ComputerUseEnabled;}}

        // 工具的授权独立于文件和命令审批。原样显示请求来源和范围，不沿用其他操作的批准结果。
        object ToolApproval(Map args)
        {
            return ConfirmTool(args,Get<TextBlock>("Heading").Text,AskWithPause,ComputerUseEnabled,
                message=>{if(ResultHandler!=null)ChatResult(message,true);else Say(message);},
                conversation==null?null:conversation.ActiveComputerAccess);
        }

        internal delegate bool AskTool(string title,string message,Control editor,string accept,string decline,Action discard,bool danger);

        internal static void ForgetComputerAccess()
        {
            foreach(var view in views.ToArray())if(view.conversation!=null)view.conversation.ForgetComputerAccess();
        }

        // 只有明确支持会话授权的工具才会收到会话范围回执。
        static bool OffersSessionGrant(Map args)
        {
            var meta=Conversation.Obj(args,"_meta");
            object persist;
            if(meta==null || !meta.TryGetValue("persist",out persist))return false;
            var scopes=persist as IList;
            return Equals(persist,"session") || scopes!=null && scopes.Contains("session");
        }

        internal static object ConfirmTool(Map args,string heading,AskTool ask,bool computerUseEnabled=true,Action<string> notifyDisabled=null,ComputerAccess access=null)
        {
            string source=Conversation.Str(args,"serverName");
            string message=Conversation.Str(args,"message");
            string mode=Conversation.Str(args,"mode");
            var schema=Conversation.Obj(args,"requestedSchema");
            var fields=Conversation.Obj(schema,"properties");
            var cancel=new{action="cancel",content=(Map)null};
            if(String.IsNullOrWhiteSpace(source) || String.IsNullOrWhiteSpace(message))return cancel;
            bool computer=ComputerAccess.Known(source) ||
                source=="node_repl" && message.IndexOf("Computer Use",StringComparison.OrdinalIgnoreCase)>=0;
            string title=computer?"Computer Use 请求授权":"工具请求确认";
            string body=heading+"\n工具来源　"+source+"\n\n"+message;
            if(computer && !computerUseEnabled)
            {
                if(notifyDisabled!=null)notifyDisabled("Computer Use 已关闭，已拒绝本次请求。可在「通用设置」中启用。");
                return new{action="decline",content=(Map)null};
            }
            var result=new Map();
            var choices=new List<KeyValuePair<string,object>>();
            string key=null;

            // 仅处理确认和明确列出的单选项，不能将任意表单、凭据或跳转链接当作授权。
            bool valid=mode=="form" && schema!=null && Conversation.Str(schema,"type")=="object" &&
                fields!=null && fields.Count<=1;
            if(valid && fields.Count==1)
            {
                key=fields.Keys.Single();
                var field=fields[key] as Map;
                var caption=Conversation.Str(field,"title");
                var description=Conversation.Str(field,"description");
                body+="\n\n"+(caption==""?key:caption)+(description==""?"":"\n"+description);
                string type=Conversation.Str(field,"type");
                if(type=="boolean")
                {
                    choices.Add(new KeyValuePair<string,object>("是",true));
                    choices.Add(new KeyValuePair<string,object>("否",false));
                }
                else if(type=="string")
                {
                    object raw;
                    foreach(var entry in SharedServer.Rows(field,"oneOf"))
                    {
                        string value=Conversation.Str(entry,"const"),name=Conversation.Str(entry,"title");
                        if(value!="")choices.Add(new KeyValuePair<string,object>(name==""?value:name,value));
                    }
                    // 实际协议解码会返回 ArrayList，测试构造的数组也按同一接口读取。
                    if(choices.Count==0 && field.TryGetValue("enum",out raw) && raw is IList)
                    {
                        var values=(IList)raw;
                        var names=field.TryGetValue("enumNames",out raw)?raw as IList:null;
                        for(int i=0;i<values.Count;i++)
                        {
                            var value=values[i] as string;
                            if(value==null)continue;
                            string name=names!=null && names.Count>i?names[i] as string:null;
                            choices.Add(new KeyValuePair<string,object>(String.IsNullOrWhiteSpace(name)?value:name,value));
                        }
                    }
                }
                valid=key!="" && choices.Count>0;
            }
            if(!valid)
            {
                ask("未授予工具权限",body+"\n\n此请求需要在原客户端中确认，任务中心不会代填或自动批准。",null,"知道了","关闭",null,false);
                return cancel;
            }
            ComboBox picker=null;
            if(choices.Count>0)
                picker=new ComboBox{ItemsSource=choices,DisplayMemberPath="Key",SelectedIndex=-1,MinHeight=32,MaxDropDownHeight=260};
            CheckBox session=null;
            string keyForTurn=null;
            if(computer && picker==null)
            {
                string app=ComputerAccess.Application(args);
                if(app!="")body=heading+"\n工具来源　"+source+"\n\n请求操作的应用　"+app+"\n"+message;
                if(OffersSessionGrant(args))
                    session=new CheckBox{Content="本次会话内允许相同请求",IsChecked=true};
                else if(access!=null && (keyForTurn=access.Key(args))!=null)
                    session=new CheckBox{Content="本轮内允许再次操作此应用",IsChecked=false};
                else body+="\n\n仅允许本次请求，后续操作可能再次询问。";
                if(session!=null)
                {
                    session.HorizontalAlignment=HorizontalAlignment.Left;
                    session.VerticalContentAlignment=VerticalAlignment.Center;
                }
            }
            if(!ask(title,body,picker??(Control)session,picker==null?"允许":"确认选择","拒绝",null,false))
                return new{action="decline",content=(Map)null};
            if(picker!=null)
            {
                if(picker.SelectedIndex<0)return cancel;
                result[key]=choices[picker.SelectedIndex].Value;
            }
            if(session!=null && session.IsChecked==true)
            {
                if(keyForTurn==null)return new{action="accept",content=result,_meta=new{persist="session"}};
                access.Remember(keyForTurn);
            }
            return new{action="accept",content=result};
        }
    }
}
