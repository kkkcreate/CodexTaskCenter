using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace TaskCenter
{
    static class PersonContact
    {
        internal static string MailLink(string address)
        {
            if(String.IsNullOrEmpty(address) || address.Length>254 ||
                !Regex.IsMatch(address,@"\A[\w.+-]+@[\w.-]+\z"))return null;
            return "mailto:"+address;
        }
        internal static bool ChooseMailApp(Window owner,string address)
        {
            var uri=MailLink(address);
            if(uri==null)return false;
            // 仅传递收件地址，允许用户选择「仅一次」或设置默认应用。
            const uint allowRegistration=1,execute=4,urlProtocol=0x40,fileIsUri=0x80;
            return WindowsOpenWith.Show(owner,uri,"mailto",allowRegistration|execute|urlProtocol|fileIsUri);
        }

        [DllImport("icu.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int ucal_getWindowsTimeZoneID(string id,int length,StringBuilder target,int capacity,ref int error);
        static TimeZoneInfo FindZone(string zone)
        {
            if(zone=="Asia/Shanghai" || zone=="Asia/Chongqing")zone="China Standard Time";
            if(zone.Contains("/"))
            {
                var result=new StringBuilder(128);
                int error=0;
                if(ucal_getWindowsTimeZoneID(zone,zone.Length,result,result.Capacity,ref error)<=0 || error>0)return null;
                zone=result.ToString();
            }
            return TimeZoneInfo.FindSystemTimeZoneById(zone);
        }
        internal static string TimeLabel(string zone,DateTime utc,out bool daytime)
        {
            daytime=false;
            if(String.IsNullOrWhiteSpace(zone))return "";
            TimeZoneInfo info;
            try{info=FindZone(zone);}
            catch(TimeZoneNotFoundException){return "";}
            catch(InvalidTimeZoneException){return "";}
            catch(DllNotFoundException){return "";}
            catch(EntryPointNotFoundException){return "";}
            if(info==null)return "";
            var time=TimeZoneInfo.ConvertTimeFromUtc(utc,info);
            daytime=time.Hour>=6 && time.Hour<18;
            string city=zone.Substring(zone.LastIndexOf('/')+1).Replace('_',' ');
            switch(city)
            {
                case "Shanghai":case "China Standard Time":city="上海";break;
                case "Hong Kong":city="香港";break;
                case "Tokyo":city="东京";break;
                case "Taipei":city="台北";break;
                case "Singapore":city="新加坡";break;
                case "London":city="伦敦";break;
                case "New York":city="纽约";break;
                case "Los Angeles":city="洛杉矶";break;
            }
            return time.ToString("h:mm tt-dddd",CultureInfo.GetCultureInfo("zh-CN"))+"-"+city;
        }
    }
}
