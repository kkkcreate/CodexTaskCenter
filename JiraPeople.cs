using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
        public BitmapSource Photo;
        public ToolTip Card {get{return CreateCard();}}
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
        public void Attach(Inline text)
        {
            text.ToolTip=Card;
            text.ToolTipOpening+=(s,e)=>{
                if(!text.ContentStart.HasValidLayout)return;
                var area=text.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                var end=text.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
                if(!area.IsEmpty && !end.IsEmpty){area.Union(end);ToolTipService.SetPlacementRectangle(text,area);}
            };
        }
        ToolTip CreateCard()
        {
            var line=new SolidColorBrush(Color.FromRgb(213,221,232));
            var blue=new SolidColorBrush(Color.FromRgb(0,82,204));
            var muted=new SolidColorBrush(Color.FromRgb(76,93,122));
            var card=new StackPanel{Width=206,Margin=new Thickness(10,0,0,0)};
            var avatar=new Border{Width=44,Height=44,CornerRadius=new CornerRadius(22),Background=new SolidColorBrush(Color.FromRgb(229,240,252)),
                VerticalAlignment=VerticalAlignment.Top};
            var body=new DockPanel();
            body.Children.Add(avatar);body.Children.Add(card);
            var tip=new ToolTip{Content=body,Padding=new Thickness(12,10,12,10),FontFamily=new FontFamily("Microsoft YaHei UI"),
                BorderBrush=line,Background=Brushes.White,Placement=PlacementMode.Custom,CustomPopupPlacementCallback=Positions};
            Action<JiraPerson> show=p=>{
                card.Children.Clear();
                string title=String.IsNullOrWhiteSpace(p.Name)?p.Account:p.Name;
                card.Children.Add(new TextBlock{Text=title,Foreground=blue,FontWeight=FontWeights.SemiBold,FontSize=15,TextWrapping=TextWrapping.Wrap});
                foreach(string value in new[]{p.Email,p.Account,p.Zone}.Where(x=>!String.IsNullOrWhiteSpace(x) && x!=title).Distinct())
                    card.Children.Add(new TextBlock{Text=value,FontSize=12,Foreground=muted,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)});
                if(p.Photo!=null)
                {
                    avatar.Child=null;avatar.Background=new ImageBrush(p.Photo){Stretch=Stretch.UniformToFill};
                }
                else avatar.Child=new TextBlock{Text=String.IsNullOrEmpty(title)?"?":System.Globalization.StringInfo.GetNextTextElement(title),
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,FontSize=17,Foreground=blue};
            };
            show(this);
            tip.Opened+=async(s,e)=>{
                if(Api==null)return;
                try{var details=await Api.UserDetails(this);if(tip.IsOpen)show(details);}
                catch(Exception){/* 无法读取资料时保留工单返回的可见信息。 */}
            };
            return tip;
        }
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
                    var pic=new BitmapImage();pic.BeginInit();pic.CacheOption=BitmapCacheOption.OnLoad;
                    pic.StreamSource=data;pic.DecodePixelWidth=64;pic.EndInit();pic.Freeze();p.Photo=pic;
                }
            }
            catch(Exception){/* 自定义头像不可用时显示姓名首字。 */}
            return p;
        }
    }

    sealed partial class JiraBoard
    {
        void UserItems(ComboBox box,Func<object,JiraPerson> resolve)
        {
            box.Dispatcher.BeginInvoke(new Action(()=>{
                if(!box.IsDropDownOpen || closed)return;
                foreach(var item in box.Items)
                {
                    var row=box.ItemContainerGenerator.ContainerFromItem(item) as ComboBoxItem;
                    if(row==null)continue;
                    var user=resolve(item);
                    row.ToolTip=user==null?null:user.Card;
                }
            }),System.Windows.Threading.DispatcherPriority.Loaded);
        }
        JiraPerson FilterAccount(string id)
        {
            if(client==null || id=="" || id=="未分配" || id.Contains(","))return null;
            return id=="我"?client.Self:tickets.Where(x=>x.AssigneeId==id).Select(x=>x.Assigned).FirstOrDefault();
        }
        object FilterPerson()
        {
            string id=UI<ComboBox>("FilterUser").Text.Trim();
            var p=FilterAccount(id);
            return p==null?null:p.Card;
        }
    }
}
