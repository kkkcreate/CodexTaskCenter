using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml;

namespace TaskCenter
{
    // 仅将 Jira 内置头像用到的静态图形转为 WPF 绘图，不加载脚本、外部图片或字体。
    static class AvatarVector
    {
        static double Number(XmlElement el,string key)
        {
            return double.Parse(el.GetAttribute(key),CultureInfo.InvariantCulture);
        }
        internal static DrawingImage Read(Stream data)
        {
            var xml=new XmlDocument{XmlResolver=null};
            using(var reader=XmlReader.Create(data,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=131072}))
                xml.Load(reader);
            var svg=xml.DocumentElement;
            if(svg.LocalName!="svg" || svg.ChildNodes.Count>256)return null;
            Rect bounds=Rect.Parse(svg.GetAttribute("viewBox"));
            if(bounds.Width<=0 || bounds.Height<=0 || bounds.Width>4096 || bounds.Height>4096)return null;
            var colors=new Dictionary<string,string>();
            foreach(XmlNode style in svg.GetElementsByTagName("style"))
                foreach(Match match in Regex.Matches(style.InnerText,@"\.([\w-]+)\s*\{\s*fill\s*:\s*(#[0-9a-fA-F]{3,8})"))
                    colors[match.Groups[1].Value]=match.Groups[2].Value;
            var drawing=new DrawingGroup{ClipGeometry=new RectangleGeometry(bounds)};
            using(var dc=drawing.Open())
            {
                dc.DrawRectangle(Brushes.Transparent,null,bounds);
                foreach(XmlNode node in svg.ChildNodes)
                {
                    var el=node as XmlElement;
                    if(el==null || el.LocalName=="style" || el.LocalName=="title")continue;
                    string color=el.GetAttribute("fill");
                    if(color=="" && !colors.TryGetValue(el.GetAttribute("class"),out color))color="#000";
                    if(color=="none")continue;
                    if(!Regex.IsMatch(color,@"^#[0-9a-fA-F]{3}([0-9a-fA-F]{3})?$"))return null;
                    var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
                    switch(el.LocalName)
                    {
                        case "path":
                            var path=PathGeometry.CreateFromGeometry(Geometry.Parse(el.GetAttribute("d")));
                            path.FillRule=FillRule.Nonzero;dc.DrawGeometry(brush,null,path);break;
                        case "circle":
                            double radius=Number(el,"r");
                            dc.DrawEllipse(brush,null,new Point(Number(el,"cx"),Number(el,"cy")),radius,radius);break;
                        case "ellipse":
                            dc.DrawEllipse(brush,null,new Point(Number(el,"cx"),Number(el,"cy")),Number(el,"rx"),Number(el,"ry"));break;
                        default:return null;
                    }
                }
            }
            var image=new DrawingImage(drawing);image.Freeze();return image;
        }
    }
}
