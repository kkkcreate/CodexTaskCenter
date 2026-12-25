using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TaskCenter
{
    sealed class JiraPerson
    {
        public JiraClient Api;
        public string Account,Name,Email,Zone,Avatar;
        public ImageSource Photo;
        // WPF 按候选顺序选择首个能完整显示的位置，全部不够时采用可见区域最大的候选。
        internal static CustomPopupPlacement[] Positions(Size card,Size target,Point offset)
        {
            double left=(target.Width-card.Width)/2,top=(target.Height-card.Height)/2;
            return new[]{
                new CustomPopupPlacement(new Point(left,target.Height+5),PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(left,-card.Height-5),PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(-card.Width-5,top),PopupPrimaryAxis.Vertical),
                new CustomPopupPlacement(new Point(target.Width+5,top),PopupPrimaryAxis.Vertical)
            };
        }
        public void Attach(Inline text){PersonCard.Set(text,this);}
    }

    sealed partial class JiraClient
    {
        public JiraPerson Self;
        // 缓存属于当前登录连接，不在不同站点或账号之间共享。
        readonly ConcurrentDictionary<string,Lazy<Task<JiraPerson>>> people=new ConcurrentDictionary<string,Lazy<Task<JiraPerson>>>();
        internal JiraPerson FindPerson(string account,string name)
        {
            if(String.IsNullOrWhiteSpace(account) && String.IsNullOrWhiteSpace(name))return null;
            return new JiraPerson{Api=this,Account=account,Name=name};
        }
        JiraPerson Person(Map data)
        {
            if(data==null)return null;
            var p=FindPerson(S(data,"name"),S(data,"displayName"));
            if(p==null)return null;
            p.Email=S(data,"emailAddress");p.Zone=S(data,"timeZone");p.Avatar=S(M(data,"avatarUrls"),"48x48");
            return p;
        }
        internal Task<JiraPerson> UserDetails(JiraPerson seed)
        {
            if(String.IsNullOrWhiteSpace(seed.Account))return Task.FromResult(seed);
            return people.GetOrAdd(seed.Account,k=>new Lazy<Task<JiraPerson>>(()=>Task.Run(()=>LoadPerson(seed)))).Value;
        }
        JiraPerson LoadPerson(JiraPerson seed)
        {
            var p=seed;
            if(String.IsNullOrEmpty(seed.Email) || String.IsNullOrEmpty(seed.Avatar) || String.IsNullOrEmpty(seed.Zone))
            {
                try
                {
                    var full=Person(Fetch("user?username="+Uri.EscapeDataString(seed.Account)));
                    if(full!=null && String.Equals(full.Account,seed.Account,StringComparison.OrdinalIgnoreCase))
                    {
                        if(String.IsNullOrEmpty(full.Email))full.Email=seed.Email;
                        if(String.IsNullOrEmpty(full.Name))full.Name=seed.Name;
                        if(String.IsNullOrEmpty(full.Zone))full.Zone=seed.Zone;
                        if(String.IsNullOrEmpty(full.Avatar))full.Avatar=seed.Avatar;
                        p=full;
                    }
                }
                catch(Exception){return seed;}
            }
            // 头像只使用同一 Jira 站点的头像接口，不向外部图片地址发送登录信息。
            var site=new Uri(Url+"/");Uri url;
            if(String.IsNullOrEmpty(p.Avatar) || !Uri.TryCreate(site,p.Avatar,out url) || url.Scheme!=site.Scheme ||
                url.Host!=site.Host || url.Port!=site.Port || url.UserInfo!="" || url.Fragment!="" ||
                (url.AbsolutePath!=site.AbsolutePath+"secure/useravatar" && url.AbsolutePath!=site.AbsolutePath+"secure/viewavatar"))return p;
            try
            {
                using(var data=new MemoryStream())
                {
                    TransferSameSite(url,data,1048576,-1);
                    data.Position=0;
                    // Jira 内置头像通常是 SVG，上传的头像则是普通图片。
                    if(data.Length==0)return p;
                    int first=data.GetBuffer()[0];
                    if(first=='<' || first==0xef || Char.IsWhiteSpace((char)first))
                    {
                        p.Photo=AvatarVector.Read(data);
                        return p;
                    }
                    var pic=new BitmapImage();pic.BeginInit();pic.CacheOption=BitmapCacheOption.OnLoad;
                    pic.StreamSource=data;pic.DecodePixelWidth=64;pic.EndInit();pic.Freeze();p.Photo=pic;
                }
            }
            catch(Exception){/* 无法解码头像时仍可查看其他人员信息。 */}
            return p;
        }
    }

}
