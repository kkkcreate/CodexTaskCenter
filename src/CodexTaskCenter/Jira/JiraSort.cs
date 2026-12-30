using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;

namespace TaskCenter
{
    sealed partial class JiraBoard
    {
        static readonly Dictionary<string,string> sortKeys=new Dictionary<string,string>{
            {"关键字","key"},{"优先级","priority"},{"概要","summary"},{"模块","component"},{"标签","labels"},
            {"状态","status"},{"经办人","assignee"},{"创建日期","created"},{"到期日","duedate"},{"报告人","reporter"}
        };
        internal static int OrderIndex(string query)
        {
            // 避免把带引号的搜索文本当作排序子句。
            char quote='\0';int depth=0;
            for(int i=0;i<query.Length;i++)
            {
                var c=query[i];
                if(c=='\\'){i++;continue;}
                if(quote!='\0'){if(c==quote)quote='\0';continue;}
                if(c=='"' || c=='\''){quote=c;continue;}
                if(c=='(')depth++;else if(c==')')depth--;
                if(depth==0 && (i==0 || Char.IsWhiteSpace(query[i-1])) && (c=='o'||c=='O') &&
                    Regex.IsMatch(query.Substring(i),@"(?i)^order\s+by\s+"))return i;
            }
            return query.Length;
        }
        static string OrderClause(string query){return Regex.Replace(query.Substring(OrderIndex(query)),@"(?i)^order\s+by\s+","");}
        internal static string Sorted(string query,string field)
        {
            if(!sortKeys.Values.Contains(field))throw new ArgumentException("无效的排序列。");
            var keys=OrderClause(query).Split(',').Select(x=>x.Trim()).Where(x=>x!="").ToList();
            bool first=keys.Count>0 && Regex.IsMatch(keys[0],"(?i)^"+field+@"(\s|$)");
            bool desc=first?!keys[0].EndsWith(" DESC",StringComparison.OrdinalIgnoreCase):field=="priority" || field=="created";
            keys.RemoveAll(x=>Regex.IsMatch(x,"(?i)^"+field+@"(\s|$)"));
            keys.Insert(0,field+(desc?" DESC":" ASC"));
            return (query.Substring(0,OrderIndex(query)).Trim()+" ORDER BY "+String.Join(", ",keys)).Trim();
        }
        void SetupSorting(ListView table)
        {
            SetSortHeaders(table,async field=>{
                if(filter==null || client==null)return;
                await RunAction(()=>LoadPage(filter.SortBy(field),0,0));
            });
            Btn("ReturnResults").Click+=async(s,e)=>{
                await ShowResults();
                if(selected==null)return;
                int index=tickets.FindIndex(x=>x.Key==selected.Key);
                if(index>=0 && index<table.Items.Count)
                {
                    table.SelectedIndex=index;
                    table.ScrollIntoView(table.SelectedItem);
                }
            };
        }
        static void SetSortHeaders(ListView table,Action<string> sort)
        {
            table.Resources["PersonLink"]=PersonCard.LinkStyle();
            // 表头会自行改写分隔线光标。只在命中分隔线或它捕获鼠标时统一为水平调整。
            table.AddHandler(Mouse.QueryCursorEvent,new QueryCursorEventHandler(ColumnCursor),true);
            var grid=(GridView)table.View;
            foreach(var column in grid.Columns)
            {
                string title=column.Header.ToString(),field;
                if(!sortKeys.TryGetValue(title,out field))continue;
                var head=new GridViewColumnHeader{Tag=title,Content=title,Cursor=Cursors.Hand};
                column.Header=head;
                head.Click+=(s,e)=>sort(field);
            }
        }
        static void ColumnCursor(object sender,QueryCursorEventArgs e)
        {
            var table=(ListView)sender;
            var target=(Mouse.Captured??e.OriginalSource) as DependencyObject;
            while(target is Visual && target!=table)
            {
                var grip=target as System.Windows.Controls.Primitives.Thumb;
                if(grip!=null && grip.Name=="PART_HeaderGripper" && table.IsAncestorOf(grip))
                {
                    e.Cursor=Cursors.SizeWE;
                    e.Handled=true;
                    return;
                }
                target=VisualTreeHelper.GetParent(target);
            }
        }
        void MarkOrder(ListView table,IssueFilter query=null)
        {
            var order=OrderClause((query??filter).Jql).Split(',')[0].Trim();
            foreach(var c in ((GridView)table.View).Columns)
            {
                var header=c.Header as GridViewColumnHeader;
                if(header==null)continue;
                string label=(string)header.Tag;
                bool active=Regex.IsMatch(order,"(?i)^"+sortKeys[label]+@"(\s|$)");
                header.Foreground=Ink(active?"#075FAB":"#4A6380");
                if(!active)
                {
                    header.Content=label;
                    System.Windows.Automation.AutomationProperties.SetName(header,label);
                    continue;
                }
                bool descending=order.EndsWith(" DESC",StringComparison.OrdinalIgnoreCase);
                var title=new DockPanel();
                var rank=ActionIcons.Icon(descending?ActionIcons.RankDown:ActionIcons.RankUp,header.Foreground);
                rank.Margin=new Thickness(4,0,0,0);
                DockPanel.SetDock(rank,Dock.Right);title.Children.Add(rank);
                title.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis});
                header.Content=title;
                System.Windows.Automation.AutomationProperties.SetName(header,label+(descending?"，降序":"，升序"));
            }
        }
        // 独立绘制图形，避免箭头字符在不同字体和缩放比例下错位。
        internal static int PriorityLevel(string name)
        {
            var p=(name??"").Trim().ToLowerInvariant();
            if(p.Contains("highest") || p.Contains("最高") || p.Contains("严重") || p.Contains("blocker"))return 0;
            if(p.Contains("high") || p.Contains("高") || p.Contains("critical"))return 1;
            if(p.Contains("lowest") || p.Contains("最低") || p.Contains("trivial"))return 4;
            if(p.Contains("low") || p.Contains("低") || p.Contains("minor"))return 3;
            if(p.Contains("medium") || p.Contains("中") || p.Contains("normal") || p.Contains("major") || p=="普通")return 2;
            return 5;
        }
        static readonly Geometry[] icons=new[]{
            "M1,6 L7,3 L13,6 M1,11 L7,8 L13,11",
            "M1,9 L7,5 L13,9",
            "M1,4 L13,4 M1,10 L13,10",
            "M1,5 L7,9 L13,5",
            "M1,3 L7,6 L13,3 M1,8 L7,11 L13,8",
            "M1,7 L13,7"
        }.Select(x=>{var g=Geometry.Parse(x);g.Freeze();return g;}).ToArray();
        static readonly string[] inks={"#FF5630","#FF5630","#FFAB00","#0065FF","#0065FF","#8190A5"};
        internal static Geometry PriorityMark(string name){return icons[PriorityLevel(name)];}
        internal static string PriorityInk(string name){return inks[PriorityLevel(name)];}
    }
}
