using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        internal const string ToolPermissionRequest="mcpServer/elicitation/request";

        // 工具的授权独立于文件和命令审批。原样显示请求来源和范围，不沿用其他操作的批准结果。
        object ToolApproval(Map args)
        {
            return ConfirmTool(args,Get<TextBlock>("Heading").Text,InlinePrompt.Ask);
        }

        internal delegate bool AskTool(string title,string message,Control editor,string accept,string decline,Action discard,bool danger);

        internal static object ConfirmTool(Map args,string heading,AskTool ask)
        {
            string source=Conversation.Str(args,"serverName");
            string message=Conversation.Str(args,"message");
            string mode=Conversation.Str(args,"mode");
            var schema=Conversation.Obj(args,"requestedSchema");
            var fields=Conversation.Obj(schema,"properties");
            var cancel=new{action="cancel",content=(Map)null};
            if(String.IsNullOrWhiteSpace(source) || String.IsNullOrWhiteSpace(message))return cancel;
            bool computer=source=="cua_repl" || source=="computer-use" ||
                source=="node_repl" && message.IndexOf("Computer Use",StringComparison.OrdinalIgnoreCase)>=0;
            string title=computer?"Computer Use 请求授权":"工具请求确认";
            string body=heading+"\n工具来源　"+source+"\n\n"+message;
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
                    if(choices.Count==0 && field.TryGetValue("enum",out raw) && raw is object[])
                    {
                        var names=field.TryGetValue("enumNames",out raw)?raw as object[]:null;
                        foreach(var value in ((object[])field["enum"]).OfType<string>())
                        {
                            string name=names!=null && names.Length>choices.Count?names[choices.Count] as string:null;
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
            if(!ask(title,body,picker,picker==null?"允许":"确认选择","拒绝",null,false))
                return new{action="decline",content=(Map)null};
            if(picker!=null)
            {
                if(picker.SelectedIndex<0)return cancel;
                result[key]=choices[picker.SelectedIndex].Value;
            }
            return new{action="accept",content=result};
        }
    }
}
