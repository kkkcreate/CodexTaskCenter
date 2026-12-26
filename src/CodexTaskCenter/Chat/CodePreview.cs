using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;

namespace TaskCenter
{
    // 一个对话复用一个只读视图。语法着色只参与可见行的排版，复制始终取原文。
    static class CodePreview
    {
        static readonly HighlightingManager languages=HighlightingManager.Instance;
        static readonly HashSet<HighlightingRuleSet> themed=new HashSet<HighlightingRuleSet>();
        static readonly Color paper=Color.FromRgb(32,32,32);
        static readonly Color textInk=Color.FromRgb(221,221,221);
        static HighlightingColor Token(string name)
        {
            string key=(name??"").ToLowerInvariant();
            Color color;
            if(key.Contains("comment"))color=Color.FromRgb(125,144,126);
            else if(key.Contains("string") || key.Contains("char") || key.Contains("regex"))color=Color.FromRgb(201,138,125);
            else if(key.Contains("digit") || key.Contains("number"))color=Color.FromRgb(76,154,145);
            else if(key.Contains("function") || key.Contains("method") || key.Contains("attribute") || key=="selector")color=Color.FromRgb(128,166,101);
            else if(key.Contains("property") || key=="fieldname" || key.Contains("intrinsic"))color=Color.FromRgb(184,169,101);
            else if(key.Contains("variable") || key=="identifier" || key=="parameters")color=Color.FromRgb(189,151,106);
            else if(key.Contains("punctuation") || key=="assignment" || key=="slash" || key=="curlybraces")color=Color.FromRgb(161,163,160);
            else if(key.Contains("storage") || key.Contains("modifier") || key.Contains("operator") || key=="visibility")color=Color.FromRgb(203,118,118);
            else if(key.Contains("type") || key=="class" || key=="namespace")color=Color.FromRgb(93,169,148);
            else if(key.Contains("keyword") || key.Contains("tag") || key.Contains("statement") || key=="bool" || key=="null" || key=="truefalse")color=Color.FromRgb(77,147,117);
            else if(key.Contains("literal") || key.Contains("constant") || key=="value")color=Color.FromRgb(201,144,118);
            else color=textInk;
            return new HighlightingColor{Name=name,Foreground=new SimpleHighlightingBrush(color)};
        }
        static HighlightingColor Recolor(HighlightingColor original)
        {
            return original==null?null:Token(original.Name);
        }
        // 不同语法会共享子规则，按实例只处理一次。行内匿名颜色也需要去掉浅色主题的深蓝色。
        static void Theme(HighlightingRuleSet rules)
        {
            if(rules==null || !themed.Add(rules))return;
            foreach(var rule in rules.Rules)rule.Color=Recolor(rule.Color);
            foreach(var span in rules.Spans)
            {
                span.StartColor=Recolor(span.StartColor);
                span.EndColor=Recolor(span.EndColor);
                span.SpanColor=Recolor(span.SpanColor);
                Theme(span.RuleSet);
            }
        }
        static CodePreview()
        {
            var script=languages.GetDefinitionByExtension(".js");
            script.MainRuleSet.Rules.Insert(0,new HighlightingRule{
                Regex=new Regex(@"\b(?:import|from|export|as|default|const|let|async|await|class|extends|interface|type|enum|implements|readonly|declare|keyof|of|satisfies|public|private|protected|static|abstract|namespace|yield|any|unknown|never|number|boolean|string)\b"),
                Color=Token("Keywords")});
            script.MainRuleSet.Rules.Insert(0,new HighlightingRule{Regex=new Regex(@"\b(?:const|let|var|function|class|interface|enum|type|async)\b"),Color=Token("Storage")});
            script.MainRuleSet.Rules.Add(new HighlightingRule{Regex=new Regex(@"\b[A-Za-z_$][\w$]*(?=\s*(?:\(|<))"),Color=Token("Function")});
            script.MainRuleSet.Rules.Add(new HighlightingRule{Regex=new Regex(@"\b[A-Z][\w$]*\b"),Color=Token("Type")});
            script.MainRuleSet.Rules.Add(new HighlightingRule{Regex=new Regex(@"\b[A-Za-z_$][\w$]*"),Color=Token("Variable")});
            script.MainRuleSet.Rules.Add(new HighlightingRule{Regex=new Regex(@"=>|===?|!==?|[!&|=+*-]"),Color=Token("Operator")});
            script.MainRuleSet.Spans.Insert(0,new HighlightingSpan{
                StartExpression=new Regex("`"),EndExpression=new Regex(@"(?<!\\)`"),SpanColor=script.GetNamedColor("String")});
            // Vue 单文件组件中的脚本和样式可以带 setup、lang、scoped 等属性。
            var html=languages.GetDefinitionByExtension(".html");
            html.GetNamedRuleSet("HtmlTagSet").Rules.Insert(0,new HighlightingRule{
                Regex=new Regex(@"(?<![@:#\w-])[@:#\w-]+(?=\s*=)"),Color=Token("Attribute")});
            foreach(string tag in new[]{"script","style"})
            {
                html.MainRuleSet.Spans.Insert(0,new HighlightingSpan{
                    StartExpression=new Regex(@"<"+tag+@"\b[^>]*>",RegexOptions.IgnoreCase),
                    EndExpression=new Regex(@"</"+tag+@"\s*>",RegexOptions.IgnoreCase),
                    StartColor=html.GetNamedColor("HtmlTag"),EndColor=html.GetNamedColor("HtmlTag"),
                    RuleSet=tag=="script"?script.MainRuleSet:languages.GetDefinitionByExtension(".css").MainRuleSet});
            }
        }

        internal static TextEditor Create()
        {
            var editor=new TextEditor{
                ShowLineNumbers=true,LineNumbersForeground=new SolidColorBrush(Color.FromRgb(128,128,128)),
                FontFamily=new FontFamily("Consolas, Microsoft YaHei UI"),FontSize=14,IsReadOnly=true,
                Background=new SolidColorBrush(paper),Foreground=new SolidColorBrush(textInk),
                WordWrap=false,Padding=new Thickness(15,12,10,14),BorderThickness=new Thickness(0),
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            editor.Options.EnableEmailHyperlinks=editor.Options.EnableHyperlinks=editor.Options.EnableTextDragDrop=false;
            editor.Options.IndentationSize=4;
            editor.TextArea.SelectionBrush=new SolidColorBrush(Color.FromArgb(44,255,255,255));
            editor.TextArea.SelectionForeground=null;
            editor.TextArea.SelectionBorder=null;
            editor.TextArea.Caret.CaretBrush=new SolidColorBrush(Color.FromRgb(255,135,135));
            var margins=editor.TextArea.LeftMargins;
            var divider=margins.Count==0?null:margins[margins.Count-1] as FrameworkElement;
            if(divider!=null)divider.Margin=new Thickness(8,0,12,0);
            var line=divider as System.Windows.Shapes.Shape;
            if(line!=null)line.Stroke=new SolidColorBrush(Color.FromRgb(54,54,54));
            System.Windows.Automation.AutomationProperties.SetName(editor,"源文件预览");
            return editor;
        }
        internal static IHighlightingDefinition Diff()
        {
            var name="TaskCenterDiff";
            if(languages.GetDefinition(name)==null)
            {
                const string rules=@"<SyntaxDefinition name='TaskCenterDiff' xmlns='http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008'>
<RuleSet>
 <Rule foreground='#A8DAB4' background='#2D3C36'>^\+.*$</Rule>
 <Rule foreground='#E3ABAD' background='#462F30'>^-.*$</Rule>
 <Rule foreground='#B5A3D9' background='#32303B'>^@@.*$</Rule>
 <Rule foreground='#929FA9'>^(diff|index).*$</Rule>
</RuleSet></SyntaxDefinition>";
                using(var reader=System.Xml.XmlReader.Create(new StringReader(rules)))
                    languages.RegisterHighlighting(name,new string[0],ICSharpCode.AvalonEdit.Highlighting.Xshd.HighlightingLoader.Load(reader,languages));
            }
            return languages.GetDefinition(name);
        }
        internal static IHighlightingDefinition Language(string path,string text)
        {
            // 压缩产物的超长单行会让正则扫描拖慢界面，仍允许按原文查看。
            int start=0;
            for(int i=0;i<text.Length;i++)
            {
                if(text[i]=='\n' || text[i]=='\r')start=i+1;
                if(i-start>=16384)return null;
            }
            string ext=Path.GetExtension(path).ToLowerInvariant();
            switch(ext)
            {
                case ".vue":case ".svelte":ext=".html";break;
                case ".ts":case ".tsx":case ".jsx":case ".mjs":case ".cjs":case ".mts":case ".cts":ext=".js";break;
                case ".less":case ".scss":ext=".css";break;
                case ".jsonc":case ".json5":ext=".json";break;
                case ".xaml":case ".svg":case ".csproj":case ".config":ext=".xml";break;
            }
            var definition=languages.GetDefinitionByExtension(ext);
            if(definition!=null)Theme(definition.MainRuleSet);
            return definition;
        }
    }
}
