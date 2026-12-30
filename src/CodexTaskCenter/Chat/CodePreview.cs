using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;

namespace TaskCenter
{
    // 同一对话复用编辑器，配色和缩进参考线都不改动文档内容。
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
            if(key.Contains("comment") || key=="blockquote")color=Color.FromRgb(106,120,106);
            else if(key=="attributename")color=Color.FromRgb(189,151,106);
            else if(key=="attributevalue")color=Color.FromRgb(201,138,125);
            else if(key=="bracket0")color=Color.FromRgb(181,161,101);
            else if(key=="bracket1")color=Color.FromRgb(94,156,132);
            else if(key=="bracket2")color=Color.FromRgb(142,115,149);
            else if(key=="bracket3")color=Color.FromRgb(90,122,170);
            else if(key=="quote")color=Color.FromRgb(133,96,89);
            else if(key=="componenttype" || key=="javascriptintrinsics")color=Color.FromRgb(111,151,194);
            else if(key=="javascriptliterals")color=Color.FromRgb(77,147,117);
            else if(key.StartsWith("heading") || key=="strongemphasis")color=Color.FromRgb(105,169,145);
            else if(key=="link" || key=="emphasis")color=Color.FromRgb(125,163,191);
            else if(key=="code")color=Color.FromRgb(201,144,118);
            else if(key.Contains("string") || key.Contains("char") || key.Contains("regex"))color=Color.FromRgb(201,138,125);
            else if(key.Contains("digit") || key.Contains("number"))color=Color.FromRgb(76,154,145);
            else if(key.Contains("function") || key.Contains("method") || key.Contains("attribute") || key=="selector")color=Color.FromRgb(128,166,101);
            else if(key.Contains("property") || key=="fieldname" || key.Contains("intrinsic"))color=Color.FromRgb(184,169,101);
            else if(key.Contains("variable") || key=="identifier" || key=="parameters")color=Color.FromRgb(189,151,106);
            else if(key.Contains("punctuation") || key=="assignment" || key=="slash" || key=="colon" || key=="curlybraces")color=Color.FromRgb(112,112,112);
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
        static HighlightingRule Rule(string expression,string name)
        {
            return new HighlightingRule{Regex=new Regex(expression),Color=Token(name)};
        }
        // 让着色引擎维护跨行括号层级，字符串、注释和正则表达式仍由各自的语法处理。
        static void Brackets(HighlightingRuleSet root)
        {
            var levels=new[]{root,new HighlightingRuleSet(),new HighlightingRuleSet(),new HighlightingRuleSet()};
            for(int i=1;i<levels.Length;i++)
            {
                foreach(var rule in root.Rules)levels[i].Rules.Add(rule);
                foreach(var span in root.Spans)levels[i].Spans.Add(span);
            }
            for(int i=0;i<levels.Length;i++)
            {
                var shade=Token("Bracket"+i);
                levels[i].Spans.Add(new HighlightingSpan{
                    StartExpression=new Regex(@"[\[({]"),EndExpression=new Regex(@"[\])}]"),
                    StartColor=shade,EndColor=shade,RuleSet=levels[(i+1)%levels.Length]});
            }
        }
        static CodePreview()
        {
            foreach(var tag in languages.GetDefinitionByExtension(".xml").MainRuleSet.Spans)
                if(tag.SpanColor!=null && tag.SpanColor.Name=="XmlTag")
                {
                    tag.StartColor=tag.EndColor=Token("Punctuation");
                    foreach(var quoted in tag.RuleSet.Spans)quoted.StartColor=quoted.EndColor=Token("Quote");
                }
            var script=languages.GetDefinitionByExtension(".js");
            script.MainRuleSet.Rules.Insert(0,new HighlightingRule{
                Regex=new Regex(@"\b(?:import|from|export|as|default|const|let|async|await|class|extends|interface|type|enum|implements|readonly|declare|keyof|of|satisfies|public|private|protected|static|abstract|namespace|yield|any|unknown|never|number|boolean|string)\b"),
                Color=Token("Keywords")});
            script.MainRuleSet.Rules.Insert(0,new HighlightingRule{Regex=new Regex(@"\b(?:const|let|var|function|class|interface|enum|type|async)\b"),Color=Token("Storage")});
            script.MainRuleSet.Rules.Add(new HighlightingRule{Regex=new Regex(@"\b[A-Za-z_$][\w$]*(?=\s*(?:\(|<))"),Color=Token("Function")});
            script.MainRuleSet.Rules.Add(new HighlightingRule{Regex=new Regex(@"\b[A-Z][\w$]*\b"),Color=Token("Type")});
            script.MainRuleSet.Rules.Add(new HighlightingRule{Regex=new Regex(@"\b[A-Za-z_$][\w$]*"),Color=Token("Variable")});
            script.MainRuleSet.Rules.Insert(0,Rule(@"\b(?:number|boolean|string|unknown|never|void|any)\b","Type"));
            script.MainRuleSet.Rules.Insert(0,Rule(@"\b[\w$]+(?=\??\s*:)","Property"));
            script.MainRuleSet.Rules.Insert(0,Rule(@"\btype(?=\s*:)","ComponentType"));
            script.MainRuleSet.Rules.Insert(0,Rule(@"\b[A-Za-z_$][\w$]*(?=\s*:\s*(?:Array|Object|String|Number|Boolean|Function)\b)","ComponentType"));
            script.MainRuleSet.Rules.Insert(0,Rule(@"\bdefault(?=\s*:\s*\()","Function"));
            script.MainRuleSet.Rules.Add(Rule(@"=>|[.,;:?=]","Punctuation"));
            script.MainRuleSet.Rules.Add(Rule(@"[!&|+*-]","Operator"));
            foreach(var span in script.MainRuleSet.Spans)
                if(span.SpanColor!=null && (span.SpanColor.Name=="String" || span.SpanColor.Name=="Character"))
                    span.StartColor=span.EndColor=Token("Quote");
            script.MainRuleSet.Spans.Insert(0,new HighlightingSpan{
                StartExpression=new Regex("`"),EndExpression=new Regex(@"(?<!\\)`"),SpanColor=script.GetNamedColor("String")});
            Brackets(script.MainRuleSet);
            var json=languages.GetDefinitionByExtension(".json").MainRuleSet;
            // 保留内置转义字符规则，将对象键与普通字符串区分开。
            for(int i=json.Spans.Count-1;i>=0;i--)
            {
                var span=json.Spans[i];
                if(span.RuleSet!=null && (span.RuleSet.Name=="Object" || span.RuleSet.Name=="Array"))json.Spans.RemoveAt(i);
                else span.StartColor=span.EndColor=Token("Quote");
            }
            json.Spans.Insert(0,new HighlightingSpan{
                StartExpression=new Regex(@"""(?=(?:[^""\\]|\\.)*""\s*:)"),EndExpression=new Regex("\""),
                StartColor=Token("Quote"),EndColor=Token("Quote"),SpanColor=Token("FieldName"),RuleSet=json.Spans[0].RuleSet});
            json.Rules.Add(Rule(@"[:,]","Punctuation"));
            Brackets(json);
            // Vue 单文件组件中的脚本和样式可以带 setup、lang、scoped 等属性。
            var html=languages.GetDefinitionByExtension(".html");
            var attrs=html.GetNamedRuleSet("HtmlTagSet");
            attrs.Rules.Insert(0,Rule(@"(?<![\w-])[\w-]+(?=\s*=)","Variable"));
            attrs.Rules.Insert(0,Rule(@"(?<=[@:#])[\w-]+|\bv-[\w-]+","Attribute"));
            attrs.Rules.Insert(0,Rule(@"[:@#/]","Punctuation"));
            foreach(var span in attrs.Spans)span.StartColor=span.EndColor=Token("Quote");
            foreach(var span in html.MainRuleSet.Spans)
                if(span.RuleSet==attrs)span.StartColor=span.EndColor=Token("Punctuation");
            foreach(string tag in new[]{"script","style"})
            {
                // 起始标签按 HTML 分段着色，越过右尖括号后才使用脚本或样式规则。结束标签交回 HTML。
                var language=tag=="script"?script.MainRuleSet:languages.GetDefinitionByExtension(".css").MainRuleSet;
                var embedded=new HighlightingRuleSet();
                embedded.Spans.Add(new HighlightingSpan{
                    StartExpression=new Regex(@"(?<=<)"+tag+@"(?=[\s/>]|$)",RegexOptions.IgnoreCase),
                    StartColor=Token("HtmlTag"),SpanColor=Token("HtmlTag"),
                    EndExpression=new Regex(@"/?>"),EndColor=Token("Punctuation"),RuleSet=attrs});
                foreach(var span in language.Spans)embedded.Spans.Add(span);
                foreach(var rule in language.Rules)embedded.Rules.Add(rule);
                html.MainRuleSet.Spans.Insert(0,new HighlightingSpan{
                    StartExpression=new Regex(@"<(?="+tag+@"(?:[\s/>]|$))",RegexOptions.IgnoreCase),
                    EndExpression=new Regex(@"(?=</"+tag+@"\s*>)|(?<=/>)",RegexOptions.IgnoreCase),
                    StartColor=Token("Punctuation"),RuleSet=embedded});
            }
        }

        sealed class IndentGuides : IBackgroundRenderer
        {
            static readonly Pen guide=new Pen(new SolidColorBrush(Color.FromRgb(49,49,49)),1);
            public KnownLayer Layer{get{return KnownLayer.Background;}}
            public void Draw(TextView view,DrawingContext drawing)
            {
                if(!view.VisualLinesValid || view.Document==null)return;
                int step=view.Options.IndentationSize;
                foreach(var line in view.VisualLines)
                {
                    var row=line.FirstDocumentLine;
                    int count=0;
                    // 仅绘制可见行内真正的前导缩进，不扫描整份文件。
                    for(int i=0;i<row.Length && count<256;i++)
                    {
                        char c=view.Document.GetCharAt(row.Offset+i);
                        if(c==' ')count++;
                        else if(c=='\t')count+=step-count%step;
                        else break;
                    }
                    double top=line.VisualTop-view.VerticalOffset;
                    for(int indent=0;indent+step<=count;indent+=step)
                    {
                        double x=Math.Floor(indent*view.WideSpaceWidth-view.HorizontalOffset)+.5;
                        if(x>=0 && x<view.ActualWidth)drawing.DrawLine(guide,new Point(x,top),new Point(x,top+line.Height));
                    }
                }
            }
        }
        internal static int TabWidth(string path,string text)
        {
            // 从文件开头推断常见缩进宽度，保留既有制表符和空格。
            int n=0;
            for(int i=0;i<Math.Min(text.Length,8192);i++)
            {
                if(text[i]==' ')n++;
                else if(text[i]=='\n')n=0;
                else if(text[i]!='\r')
                {
                    if(n==2 || n==4)return n;
                    while(i<Math.Min(text.Length,8192) && text[i]!='\n')i++;
                    n=0;
                }
            }
            return Regex.IsMatch(path,@"(?i)\.(vue|svelte|[jt]sx?|jsonc?|html?|css|scss|ya?ml)$")?2:4;
        }
        internal static TextEditor Create()
        {
            // 只调字体行框，不拉伸字形。换行、光标、行号和选区共用相同的测量结果。
            var family=new FontFamily{LineSpacing=19.0/14,Baseline=1.0};
            family.FamilyMaps.Add(new FontFamilyMap{Target="Consolas, Microsoft YaHei UI"});
            var editor=new TextEditor{
                ShowLineNumbers=true,LineNumbersForeground=new SolidColorBrush(Color.FromRgb(102,102,102)),
                FontFamily=family,FontSize=14,IsReadOnly=true,
                Background=new SolidColorBrush(paper),Foreground=new SolidColorBrush(textInk),
                WordWrap=false,Padding=new Thickness(18,5,10,12),BorderThickness=new Thickness(0),
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            TextOptions.SetTextFormattingMode(editor,TextFormattingMode.Ideal);
            editor.Options.EnableEmailHyperlinks=editor.Options.EnableHyperlinks=editor.Options.EnableTextDragDrop=false;
            editor.Options.IndentationSize=4;
            editor.Options.HighlightCurrentLine=true;
            var view=editor.TextArea.TextView;
            view.CurrentLineBackground=new SolidColorBrush(Color.FromRgb(51,51,51));
            view.CurrentLineBorder=new Pen(Brushes.Transparent,0);
            view.BackgroundRenderers.Add(new IndentGuides());
            editor.TextArea.SelectionBrush=new SolidColorBrush(Color.FromArgb(31,255,255,255));
            editor.TextArea.SelectionCornerRadius=2;
            // 选区和当前行背景互斥，避免两层灰色叠加变亮。
            editor.TextArea.SelectionChanged+=(s,e)=>editor.Options.HighlightCurrentLine=editor.SelectionLength==0;
            editor.TextArea.SelectionForeground=null;
            editor.TextArea.SelectionBorder=null;
            var cursor=Color.FromRgb(255,135,135);
            editor.TextArea.Caret.CaretBrush=new SolidColorBrush(cursor);
            // 加宽系统默认的单像素插入光标，保留原生闪烁、输入法定位和高对比度设置。
            if(SystemParameters.CaretWidth<2 && !SystemParameters.HighContrast)
                foreach(UIElement layer in view.Layers)
                    if(layer.GetType().Name=="CaretLayer")
                        layer.Effect=new System.Windows.Media.Effects.DropShadowEffect{Color=cursor,Opacity=1,ShadowDepth=1,BlurRadius=0,Direction=0};
            // 只更新行号区域的画刷，保留原有的行号点击与拖选行为。
            var dim=Color.FromRgb(102,102,102);
            var bright=Color.FromRgb(204,204,204);
            var numbers=new LinearGradientBrush{MappingMode=BrushMappingMode.Absolute};
            numbers.GradientStops.Add(new GradientStop(dim,0));
            numbers.GradientStops.Add(new GradientStop(bright,0));
            numbers.GradientStops.Add(new GradientStop(bright,1));
            numbers.GradientStops.Add(new GradientStop(dim,1));
            editor.LineNumbersForeground=numbers;
            Action activeNumber=()=>{
                if(!view.VisualLinesValid)return;
                var currentLine=view.GetVisualLine(editor.TextArea.Caret.Line);
                double y=currentLine==null?-25:currentLine.VisualTop-view.VerticalOffset;
                numbers.StartPoint=new Point(0,y);numbers.EndPoint=new Point(0,y+view.DefaultLineHeight);
            };
            view.VisualLinesChanged+=(s,e)=>activeNumber();
            view.ScrollOffsetChanged+=(s,e)=>activeNumber();
            editor.TextArea.Caret.PositionChanged+=(s,e)=>activeNumber();
            var margins=editor.TextArea.LeftMargins;
            var divider=margins.Count==0?null:margins[margins.Count-1] as FrameworkElement;
            if(divider!=null)divider.Margin=new Thickness(12,0,14,0);
            var line=divider as System.Windows.Shapes.Shape;
            if(line!=null)line.Stroke=Brushes.Transparent;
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
            // 文件预览也会在后台读取规则，同一套规则只允许一个线程初始化配色。
            if(definition!=null)lock(themed)Theme(definition.MainRuleSet);
            return definition;
        }
    }
}
