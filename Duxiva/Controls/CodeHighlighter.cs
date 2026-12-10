// 轻量代码高亮（MarkdownView 代码块用）。不引入第三方库：按语言族用一组正则分词，
// 只区分 关键字 / 类型与常量 / 字符串 / 注释 / 数字 五类，配色跟随深浅主题。
// 未知语言（或没写语言）返回 null，调用方按纯文本显示。
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;

namespace Duxiva.Controls;

public static class CodeHighlighter
{
    private enum Tok { Keyword, Type, String, Comment, Number }

    private sealed record Lang(string Display, Regex Pattern);

    // 分组名即 Tok 名；顺序决定优先级（注释、字符串先于关键字）。
    private static Regex Build(string comment, string str, string keywords, string? types = null, bool caseInsensitive = false)
    {
        var parts = new List<string>
        {
            $"(?<Comment>{comment})",
            $"(?<String>{str})",
            $"(?<Keyword>\\b(?:{keywords})\\b)",
        };
        if (types is not null) parts.Add($"(?<Type>\\b(?:{types})\\b)");
        parts.Add(@"(?<Number>\b(?:0[xX][0-9a-fA-F_]+|\d[\d_]*(?:\.\d+)?(?:[eE][+-]?\d+)?)[a-zA-Z]{0,3}\b)");
        // 不用 RegexOptions.Compiled：编译 12 个语言的大交替正则首次要在 UI 线程花几百毫秒到数秒，
        // 真机上直接 ANR 被杀（闪退排查第二嫌疑）；论坛篇幅的代码块用解释型正则足够快，
        // 且启动后会在后台线程预热一次（见 Prewarm）。
        var opts = RegexOptions.Multiline | RegexOptions.CultureInvariant;
        if (caseInsensitive) opts |= RegexOptions.IgnoreCase;
        return new Regex(string.Join("|", parts), opts);
    }

    private const string CComment = @"//[^\n]*|/\*[\s\S]*?\*/";
    private const string CString = @"@""(?:[^""]|"""")*""|\$?""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'";
    private const string JsString = @"`(?:\\.|[^`\\])*`|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'";
    private const string HashComment = @"#[^\n]*";
    private const string PyString = @"(?:[rRbBfFuU]{0,2})(?:""""""[\s\S]*?""""""|'''[\s\S]*?'''|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*')";

    private static readonly Lazy<Dictionary<string, Lang>> Langs = new(() =>
    {
        var cLike = Build(CComment, CString,
            "if|else|for|foreach|while|do|switch|case|default|break|continue|return|goto|try|catch|finally|throw|new|delete|class|struct|enum|interface|record|namespace|using|import|package|public|private|protected|internal|static|readonly|const|virtual|override|abstract|sealed|async|await|var|let|yield|in|is|as|out|ref|this|base|super|typeof|sizeof|template|typename|extends|implements|throws|operator|get|set|init|where|select|from|lock|fixed|unsafe|extern|volatile|inline|auto|register|friend|explicit|mutable|constexpr|noexcept|static_cast|dynamic_cast|reinterpret_cast|final|synchronized|instanceof|assert",
            "void|int|uint|long|ulong|short|ushort|byte|sbyte|char|bool|boolean|float|double|decimal|string|object|dynamic|nint|nuint|size_t|true|false|null|nullptr|NULL|String|Object|Integer|List|Dictionary|Task|IEnumerable");
        var js = Build(CComment, JsString,
            "if|else|for|while|do|switch|case|default|break|continue|return|try|catch|finally|throw|new|delete|class|extends|function|const|let|var|import|export|from|as|async|await|yield|typeof|instanceof|in|of|this|super|static|get|set|interface|type|enum|implements|public|private|protected|readonly|declare|namespace|abstract|keyof|satisfies",
            "true|false|null|undefined|NaN|Infinity|string|number|boolean|any|unknown|never|void|object|Promise|Array|Map|Set");
        var py = Build(HashComment, PyString,
            "def|class|if|elif|else|for|while|try|except|finally|raise|return|yield|import|from|as|with|pass|break|continue|lambda|global|nonlocal|assert|del|in|is|not|and|or|async|await|match|case",
            "True|False|None|self|cls|int|str|float|bool|list|dict|set|tuple|bytes|print|len|range");
        var go = Build(CComment, @"`[^`]*`|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'",
            "break|case|chan|const|continue|default|defer|else|fallthrough|for|func|go|goto|if|import|interface|map|package|range|return|select|struct|switch|type|var",
            "bool|byte|complex64|complex128|error|float32|float64|int|int8|int16|int32|int64|rune|string|uint|uint8|uint16|uint32|uint64|uintptr|any|true|false|nil|iota|make|new|len|cap|append|panic|recover");
        var rust = Build(CComment, @"r#*""[\s\S]*?""#*|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\\n])'",
            "as|async|await|break|const|continue|crate|dyn|else|enum|extern|fn|for|if|impl|in|let|loop|match|mod|move|mut|pub|ref|return|self|Self|static|struct|super|trait|type|unsafe|use|where|while",
            "bool|char|str|String|i8|i16|i32|i64|i128|isize|u8|u16|u32|u64|u128|usize|f32|f64|true|false|Some|None|Ok|Err|Option|Result|Vec|Box");
        var kotlin = Build(CComment, @"""""""[\s\S]*?""""""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'",
            "fun|val|var|class|object|interface|if|else|when|for|while|do|return|break|continue|try|catch|finally|throw|import|package|private|public|protected|internal|override|open|abstract|sealed|data|companion|suspend|in|is|as|by|init|this|super|typealias|enum|inline|lateinit",
            "Int|Long|Short|Byte|Float|Double|Boolean|Char|String|Unit|Any|Nothing|List|Map|Set|true|false|null");
        var shell = Build(HashComment, @"""(?:\\.|[^""\\])*""|'[^']*'",
            "if|then|else|elif|fi|for|while|until|do|done|case|esac|in|function|return|exit|export|local|readonly|source|alias|unset|shift|echo|cd|sudo|set",
            null);
        var sql = Build(@"--[^\n]*|/\*[\s\S]*?\*/", @"'(?:''|[^'])*'",
            "select|from|where|insert|into|values|update|set|delete|create|table|drop|alter|add|index|view|join|inner|left|right|outer|full|on|group|by|order|having|limit|offset|union|all|distinct|as|and|or|not|in|is|null|like|between|exists|case|when|then|else|end|primary|key|foreign|references|default|begin|commit|rollback|with",
            "int|integer|bigint|smallint|varchar|char|text|date|datetime|timestamp|boolean|bool|decimal|numeric|float|real|true|false", caseInsensitive: true);
        var json = Build(@"(?!x)x", @"""(?:\\.|[^""\\\n])*""", "true|false|null");
        var yaml = Build(HashComment, @"""(?:\\.|[^""\\\n])*""|'(?:''|[^'\n])*'", "true|false|null|yes|no|on|off|~");
        var xml = new Regex(@"(?<Comment><!--[\s\S]*?-->)|(?<String>""[^""]*""|'[^']*')|(?<Keyword></?[A-Za-z][\w:.-]*|/?>)|(?<Type>\b[A-Za-z_:][\w:.-]*(?==))",
            RegexOptions.CultureInvariant); // 同上：不用 Compiled，避免首次在 UI 线程编译
        var css = Build(@"/\*[\s\S]*?\*/", @"""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'",
            "important|media|import|keyframes|from|to|and|not|only", "px|em|rem|vh|vw|auto|none|inherit|initial");

        var d = new Dictionary<string, Lang>(StringComparer.OrdinalIgnoreCase);
        void Add(Regex r, string display, params string[] names) { foreach (var n in names) d[n] = new Lang(display, r); }
        Add(cLike, "C#", "cs", "csharp", "c#");
        Add(cLike, "Java", "java");
        Add(cLike, "C", "c", "h");
        Add(cLike, "C++", "cpp", "c++", "cc", "cxx", "hpp");
        Add(cLike, "Swift", "swift");
        Add(cLike, "Dart", "dart");
        Add(cLike, "PHP", "php");
        Add(js, "JavaScript", "js", "javascript", "jsx", "mjs");
        Add(js, "TypeScript", "ts", "typescript", "tsx");
        Add(py, "Python", "py", "python", "python3");
        Add(go, "Go", "go", "golang");
        Add(rust, "Rust", "rs", "rust");
        Add(kotlin, "Kotlin", "kt", "kotlin", "kts");
        Add(shell, "Shell", "sh", "bash", "shell", "zsh", "console", "ps1", "powershell");
        Add(sql, "SQL", "sql", "mysql", "postgresql", "sqlite");
        Add(json, "JSON", "json", "jsonc");
        Add(yaml, "YAML", "yaml", "yml", "toml", "ini");
        Add(xml, "XML", "xml", "html", "htm", "xaml", "axaml", "svg", "vue");
        Add(css, "CSS", "css", "scss", "less");
        return d;
    });

    /// <summary>后台预热：在启动后跑在后台线程上，先建好 12 个语言的正则；避免首次渲染代码块时在 UI 线程全量建正则。建正则不碰 Avalonia 对象，后台线程安全。</summary>
    public static void Prewarm() => _ = Langs.Value;

    /// <summary>围栏信息串（```cs title=x）里的语言名，用于标签显示；认不出时原样返回首个词。</summary>
    public static string DisplayName(string? info)
    {
        var lang = FirstWord(info);
        if (lang.Length == 0) return "";
        return Langs.Value.TryGetValue(lang, out var l) ? l.Display : lang;
    }

    private static string FirstWord(string? info)
    {
        var s = (info ?? "").Trim();
        var sp = s.IndexOfAny([' ', '\t', '{', ',']);
        return sp >= 0 ? s[..sp] : s;
    }

    private static bool IsDark =>
        Application.Current?.ActualThemeVariant != ThemeVariant.Light;

    private static IBrush BrushFor(Tok t)
    {
        var dark = IsDark;
        var hex = t switch
        {
            Tok.Keyword => dark ? "#C792EA" : "#8B3FC9",
            Tok.Type => dark ? "#82AAFF" : "#1F5FBF",
            Tok.String => dark ? "#C3E88D" : "#2E7D32",
            Tok.Comment => dark ? "#6E8590" : "#7A8A93",
            _ => dark ? "#F78C6C" : "#C0461C",
        };
        return new SolidColorBrush(Color.Parse(hex));
    }

    /// <summary>把代码切成着色 Run 填进 inlines；语言不认识返回 false（调用方自己按纯文本填）。</summary>
    public static bool TryHighlight(InlineCollection inlines, string code, string? info, FontFamily font)
    {
        var lang = FirstWord(info);
        if (lang.Length == 0 || !Langs.Value.TryGetValue(lang, out var l)) return false;
        var pos = 0;
        try
        {
            foreach (Match m in l.Pattern.Matches(code))
            {
                if (m.Length == 0) continue;
                if (m.Index > pos) inlines.Add(new Run(code[pos..m.Index]) { FontFamily = font });
                Tok? tok = null;
                foreach (var name in Enum.GetNames<Tok>())
                {
                    if (m.Groups[name].Success) { tok = Enum.Parse<Tok>(name); break; }
                }
                var run = new Run(m.Value) { FontFamily = font };
                if (tok is { } t)
                {
                    run.Foreground = BrushFor(t);
                    if (t == Tok.Comment) run.FontStyle = FontStyle.Italic;
                }
                inlines.Add(run);
                pos = m.Index + m.Length;
            }
        }
        catch (RegexMatchTimeoutException) { /* 极端输入：剩余部分按纯文本 */ }
        if (pos < code.Length) inlines.Add(new Run(code[pos..]) { FontFamily = font });
        return true;
    }
}
