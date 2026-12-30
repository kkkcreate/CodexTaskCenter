using System;
using System.Text.RegularExpressions;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;

namespace TaskCenter
{
    // 对话与 Markdown 文件共用编辑器的词法规则。仅映射标记名称，不改变编辑器的深色主题。
    sealed class MarkdownCode
    {
        internal sealed class Ink
        {
            public readonly string Css;
            public readonly SolidColorBrush Brush;
            public Ink(string css)
            {
                Css=css;
                Brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(css));
                Brush.Freeze();
            }
        }
        static readonly Ink Keyword=new Ink("#8539A5"),TypeName=new Ink("#086A78"),Call=new Ink("#1B56B0"),
            Comment=new Ink("#586A7E"),Text=new Ink("#087048"),Number=new Ink("#AC4814"),
            Property=new Ink("#924219"),Removal=new Ink("#B52E3B");
        static Ink Paint(string name)
        {
            var key=(name??"").ToLowerInvariant();
            if(key.Contains("comment") || key=="header")return Comment;
            if(key.Contains("string") || key.Contains("char") || key.Contains("regex") || key=="quote" ||
                key=="attributevalue" || key=="addedtext")return Text;
            if(key.Contains("number") || key.Contains("digit") || key.Contains("literal") ||
                key.Contains("constant") || key=="bool" || key=="truefalse" || key=="null")return Number;
            if(key.Contains("function") || key.Contains("method") || key=="command" || key=="selector")return Call;
            if(key.Contains("type") || key.Contains("intrinsic") || key=="class" || key=="namespace")return TypeName;
            if(key.Contains("keyword") || key.Contains("modifier") || key.Contains("statement") ||
                key.Contains("tag") || key=="storage" || key=="visibility" || key=="preprocessor" || key=="position")return Keyword;
            if(key=="property" || key=="fieldname" || key.Contains("attribute") || key=="value")return Property;
            if(key=="removedtext")return Removal;
            return null;
        }
        static HighlightingRuleSet Rules(string language,string source)
        {
            if(String.IsNullOrWhiteSpace(language) || language.Length>40)return null;
            string ext=language.Trim().TrimStart('.').ToLowerInvariant();
            switch(ext)
            {
                case "javascript":case "node":case "nodejs":ext="js";break;
                case "typescript":ext="ts";break;
                case "python":case "python3":ext="py";break;
                case "c#":case "csharp":case "dotnet":ext="cs";break;
                case "c++":case "cplusplus":ext="cpp";break;
                case "tsql":case "mysql":case "postgresql":case "sqlite":ext="sql";break;
                case "powershell":case "pwsh":ext="ps1";break;
                case "shell":case "bash":case "sh":case "zsh":return Shell;
                case "yaml":case "yml":return Yaml;
            }
            if(!Regex.IsMatch(ext,@"\A[a-z0-9]+\z"))return null;
            var definition=CodePreview.Language("sample."+ext,source);
            return definition==null?null:definition.MainRuleSet;
        }
        // 编辑器没有内置 Shell 和 YAML 规则，用相同的解析器区分引号内的内容和行尾注释。
        static readonly HighlightingRuleSet Shell=Script(false),Yaml=Script(true);
        static HighlightingRuleSet Script(bool yaml)
        {
            var rules=new HighlightingRuleSet();
            foreach(string quote in new[]{"\"","'"})
                rules.Spans.Add(new HighlightingSpan{StartExpression=new Regex(quote),EndExpression=new Regex(@"(?<!\\)"+quote),
                    SpanColor=new HighlightingColor{Name="String"}});
            rules.Spans.Add(new HighlightingSpan{StartExpression=new Regex(@"(?<!\S)#"),EndExpression=new Regex("$"),
                SpanColor=new HighlightingColor{Name="Comment"}});
            Action<string,string> add=(pattern,name)=>rules.Rules.Add(new HighlightingRule{
                Regex=new Regex(pattern),Color=new HighlightingColor{Name=name}});
            if(yaml)
            {
                add(@"[a-zA-Z_][\w.-]*(?=:\s|:$)","Property");
                add(@"\b(?:true|false|null|\d+(?:\.\d+)?)\b","Literal");
            }
            else
            {
                add(@"\b(?:if|then|else|elif|fi|for|in|do|done|while|export|local|function|case|esac)\b","Keyword");
                add(@"(?:^\s*|[|;&]\s*)[\w./-]+","Command");
                add(@"(?<!\S)--?[\w-]+","Property");
                add(@"\$(?:\{\w+\}|\w+)","Type");
            }
            return rules;
        }

        // 流式回复可能反复排版。限制单轮高亮工作量，超长片段和未知语言仍完整显示。
        int remaining=32000;
        int spans=3000;
        public void Write(string language,string source,Action<string,Ink> append)
        {
            if(String.IsNullOrEmpty(source))return;
            Ink[] colors=null;
            if(source.Length<=remaining && spans>0 && !String.IsNullOrWhiteSpace(language))
            {
                remaining-=source.Length;
                try{colors=Scan(language,source);}
                catch(ArgumentException){}
                catch(InvalidOperationException){}
                catch(RegexMatchTimeoutException){}
            }
            if(colors==null){append(source,null);return;}
            int start=0;
            for(int i=1;i<=source.Length;i++)
            {
                if(i<source.Length && colors[i]==colors[start])continue;
                append(source.Substring(start,i-start),colors[start]);
                start=i;
            }
        }
        Ink[] Scan(string language,string source)
        {
            var rules=Rules(language,source);
            if(rules==null)return null;
            var document=new TextDocument(source);
            var engine=new HighlightingEngine(rules);
            var colors=new Ink[source.Length];
            foreach(var line in document.Lines)
            {
                if(line.Length>2048)return null;
                foreach(var section in engine.HighlightLine(document,line).Sections)
                {
                    // 内层规则覆盖外层颜色，按原文偏移合并连续片段，保留缩进和换行。
                    if(--spans<0)return null;
                    var ink=Paint(section.Color.Name);
                    if(section.Color.Name=="Variable")
                    {
                        int next=section.Offset+section.Length;
                        while(next<line.EndOffset && Char.IsWhiteSpace(source[next]))next++;
                        if(next<line.EndOffset && source[next]=='(')ink=Call;
                    }
                    if(ink==null)continue;
                    for(int i=section.Offset;i<section.Offset+section.Length;i++)colors[i]=ink;
                }
            }
            return colors;
        }
    }
}
