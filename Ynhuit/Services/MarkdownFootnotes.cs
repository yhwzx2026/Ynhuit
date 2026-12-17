using System;
using System.Collections.Generic;
using System.Text;

namespace Ynhuit.Services;

/// <summary>一条已编号的脚注：Number 按引用首次出现顺序，Content 是定义原文（Markdown，可多段落/列表/链接）。</summary>
public sealed record FootnoteItem(int Number, string Label, string Content);

/// <summary>
/// 脚注预处理结果：Body 里定义已抽走、已定义引用与行内脚注已换成上标标记
/// （<see cref="MarkdownFootnotes.Marker"/> 私用区字符包编号，MarkdownView 行内解析时渲染成可点上标）；
/// Footnotes 是按编号排好的脚注区数据。复制正文走 RawBody，不受影响。
/// </summary>
public sealed record FootnoteDocument(string Body, IReadOnlyList<FootnoteItem> Footnotes)
{
    public bool HasFootnotes => Footnotes.Count > 0;
}

/// <summary>
/// Markdown 脚注兼容（2026-12-14 用户要求，发帖 Markdown 兼容模式 contentType=2）：
/// 基础 [^标签] 引用 + [^标签]: 定义、语义化标签按首次出现顺序自动编号、同一标签多次引用同号、
/// 多行/多段落定义（续行缩进 4 空格，兼容 2 空格）、行内式 ^[内容]、定义内嵌套富文本（原样保留给渲染器）。
///
/// 为什么是预处理而不是换 Markdig：现有渲染是自研 MarkdownView（注释里已定不引 Markdig，
/// 包体积与离线还原风险），Markdig 的脚注扩展输出 HTML/AST，套进来等于整站换渲染器；
/// 预处理只动文本，块/行内渲染、链接点按、仓库小卡切段全走现有链路。
///
/// 边界：未定义引用原样保留（预览模式例外，见 numberUndefined）；未被引用的定义抽走不渲染
/// （GitHub 同款）；代码块（``` / ~~~）与行内代码里的 [^1] 不当脚注；转义 \[^1] 不当脚注；
/// [^1](url) 是链接文本不当引用；定义只认行首（≤3 空格缩进），引用块/列表里的定义不收集；
/// 重复定义同标签取第一条，后面的抽走丢弃。
/// </summary>
public static class MarkdownFootnotes
{
    /// <summary>上标标记：私用区字符 + 编号 + 私用区字符。正常正文不会出现，仓库切段/链接扫描也不会误伤。</summary>
    public static string Marker(int number) => $"\uE000{number}\uE001";

    public const char MarkerStart = '\uE000';
    public const char MarkerEnd = '\uE001';

    /// <param name="numberUndefined">信息流预览用：定义可能被列表预览截断，未定义引用也编号成上标，
    /// 避免 [^1] 原文漏进卡片；详情/评论/发帖预览为 false，未定义引用原样保留。</param>
    public static FootnoteDocument Process(string? text, bool numberUndefined = false)
    {
        if (string.IsNullOrEmpty(text)) return new FootnoteDocument(text ?? "", Array.Empty<FootnoteItem>());
        // 快速通道：没有脚注迹象直接原样返回（绝大多数帖子走这里，零改动）
        if (!text.Contains("[^", StringComparison.Ordinal) && !text.Contains("^[", StringComparison.Ordinal))
            return new FootnoteDocument(text, Array.Empty<FootnoteItem>());

        var lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        var definitions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bodyLines = ExtractDefinitions(lines, definitions);

        var footnotes = new List<FootnoteItem>();
        var numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int NumberFor(string label, string content)
        {
            if (numbers.TryGetValue(label, out var n)) return n;
            n = footnotes.Count + 1;
            numbers[label] = n;
            footnotes.Add(new FootnoteItem(n, label, content));
            return n;
        }

        var body = ReplaceReferences(string.Join("\n", bodyLines), definitions, NumberFor, numberUndefined);
        return new FootnoteDocument(body, footnotes);
    }

    /// <summary>抽走脚注定义行（含缩进续行），返回剩下的正文行。代码块内不抽。</summary>
    private static List<string> ExtractDefinitions(string[] lines, Dictionary<string, string> definitions)
    {
        var kept = new List<string>(lines.Length);
        var inFence = false; var fch = '\0'; var flen = 0;
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (inFence)
            {
                kept.Add(line);
                if (IsFenceClose(line, fch, flen)) inFence = false;
                i++;
                continue;
            }
            if (TryFenceOpen(line, out fch, out flen)) { inFence = true; kept.Add(line); i++; continue; }
            if (!TryDefinitionStart(line, out var label, out var first))
            {
                // 云湖写法兜底：定义与引用同行（正文[^a] [^a]: 定义）——引用在前才抽，避免误吞普通文本行
                if (TrySameLineDefinition(line, out var keptLine, out label, out first))
                {
                    if (keptLine.Trim().Length > 0) kept.Add(keptLine);
                }
                else
                {
                    kept.Add(line);
                    i++;
                    continue;
                }
            }
            // 定义内容：首行余文 + 后续缩进 ≥2 空格的行（剥掉最多 4 空格，列表/段落结构保留）；
            // 中间空行只有后面还有缩进续行时才算（多段落脚注），否则定义到此结束。
            var content = new List<string>();
            if (first.Trim().Length > 0) content.Add(first.Trim());
            i++;
            while (i < lines.Length)
            {
                var l = lines[i];
                if (string.IsNullOrWhiteSpace(l))
                {
                    // 向后看：空行后第一个非空行缩进 ≥2 才把空行算进定义
                    var j = i;
                    while (j < lines.Length && string.IsNullOrWhiteSpace(lines[j])) j++;
                    if (j < lines.Length && LeadingSpaces(lines[j]) >= 2 && !TryDefinitionStart(lines[j], out _, out _))
                    {
                        content.Add("");
                        i++;
                        continue;
                    }
                    break;
                }
                if (LeadingSpaces(l) < 2) break;
                content.Add(StripIndent(l, 4));
                i++;
            }
            while (content.Count > 0 && content[^1].Length == 0) content.RemoveAt(content.Count - 1);
            // 重复定义取第一条
            if (!definitions.ContainsKey(label))
                definitions[label] = string.Join("\n", content);
        }
        return kept;
    }

    /// <summary>扫描正文，把已定义引用 [^标签] 与行内脚注 ^[内容] 换成上标标记并编号。
    /// 跳过代码块、行内代码、转义、链接形态 [^1](url)。</summary>
    private static string ReplaceReferences(
        string body,
        Dictionary<string, string> definitions,
        Func<string, string, int> numberFor,
        bool numberUndefined)
    {
        var sb = new StringBuilder(body.Length);
        var inlineSeq = 0;
        var i = 0;
        var inFence = false; var fch = '\0'; var flen = 0;
        var atLineStart = true;
        while (i < body.Length)
        {
            if (atLineStart)
            {
                var lineEnd = body.IndexOf('\n', i);
                var line = lineEnd < 0 ? body[i..] : body[i..lineEnd];
                if (inFence)
                {
                    if (IsFenceClose(line, fch, flen)) inFence = false;
                    sb.Append(line);
                    i += line.Length;
                    atLineStart = false;
                    continue;
                }
                if (TryFenceOpen(line, out fch, out flen))
                {
                    inFence = true;
                    sb.Append(line);
                    i += line.Length;
                    atLineStart = false;
                    continue;
                }
            }
            var c = body[i];
            if (c == '\n') { sb.Append(c); i++; atLineStart = true; continue; }
            atLineStart = false;
            // 转义：\[ \^ 原样保留（行内解析会把反斜杠吃掉显示字面量）
            if (c == '\\' && i + 1 < body.Length && body[i + 1] is '[' or '^')
            {
                sb.Append(body, i, 2);
                i += 2;
                continue;
            }
            // 行内代码：`...` 内不当脚注
            if (c == '`')
            {
                var end = body.IndexOf('`', i + 1);
                if (end > i)
                {
                    sb.Append(body, i, end - i + 1);
                    i = end + 1;
                    continue;
                }
            }
            // 引用 [^标签]（后面紧跟 ( 的是链接文本，不当引用；后面紧跟 : 的是没被抽走的定义形态，原样保留）
            if (c == '[' && i + 2 < body.Length && body[i + 1] == '^' &&
                TryLabel(body, i + 2, out var label, out var labelEnd) &&
                (labelEnd >= body.Length || body[labelEnd] is not ('(' or ':')))
            {
                if (definitions.TryGetValue(label, out var content))
                {
                    sb.Append(Marker(numberFor(label, content)));
                    i = labelEnd;
                    continue;
                }
                if (numberUndefined)
                {
                    sb.Append(Marker(numberFor(label, "")));
                    i = labelEnd;
                    continue;
                }
                // 未定义：原样保留
                sb.Append(body, i, labelEnd - i);
                i = labelEnd;
                continue;
            }
            // 行内脚注 ^[内容]（内容可含嵌套方括号/链接；前面是 [ 的是引用形态已在上面处理）
            if (c == '^' && i + 1 < body.Length && body[i + 1] == '[' &&
                (i == 0 || body[i - 1] != '[') &&
                TryBalancedBracket(body, i + 1, out var inner, out var bracketEnd) &&
                inner.Trim().Length > 0)
            {
                inlineSeq++;
                sb.Append(Marker(numberFor($"\u0001inline{inlineSeq}", inner.Trim())));
                i = bracketEnd;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>定义行：≤3 空格缩进 + [^标签]: + 可选空格 + 首行内容。
    /// 云湖写法兜底（不改我们脚注语义，只放宽识别）：中文标签、全角冒号 ：、冒号后无空格、
    /// 定义紧贴上一行无空行（抽取本就不要求空行）、定义写在引用块/列表项里（剥掉 &gt; / 列表标记前缀）。
    /// 普通 [^x]: 文本行若从未被引用，抽走不渲染与 GitHub 同款，不算误吞正文。</summary>
    private static bool TryDefinitionStart(string line, out string label, out string first)
    {
        label = ""; first = "";
        var indent = LeadingSpaces(line);
        if (indent > 3) return false;
        var t = line[indent..];
        // 剥引用块前缀（> > ）与列表标记前缀（- / * / + / 1. ），云湖教程脚注示例就写在引用块里
        while (true)
        {
            if (t.StartsWith('>'))
            {
                t = t[1..];
                if (t.StartsWith(' ')) t = t[1..];
                continue;
            }
            if (t.Length >= 2 && t[0] is '-' or '*' or '+' && t[1] == ' ') { t = t[2..].TrimStart(); continue; }
            var d = 0;
            while (d < t.Length && char.IsDigit(t[d])) d++;
            if (d > 0 && d + 1 < t.Length && t[d] is '.' or ')' && t[d + 1] == ' ') { t = t[(d + 2)..].TrimStart(); continue; }
            break;
        }
        if (!t.StartsWith("[^", StringComparison.Ordinal)) return false;
        if (!TryLabel(t, 2, out label, out var end)) return false;
        if (end >= t.Length || t[end] is not (':' or '：')) return false;
        first = t[(end + 1)..];
        if (first.StartsWith(' ')) first = first[1..];
        return true;
    }

    /// <summary>同行定义：正文[^a] [^a]: 定义。要求同行前面已有同标签引用，才把后半抽成定义。</summary>
    private static bool TrySameLineDefinition(string line, out string keptLine, out string label, out string first)
    {
        keptLine = line; label = ""; first = "";
        var idx = line.IndexOf(" [^", StringComparison.Ordinal);
        while (idx >= 0)
        {
            var rest = line[(idx + 1)..];
            if (TryLabel(rest, 2, out var lab, out var end) &&
                end < rest.Length && rest[end] is ':' or '：' &&
                line[..idx].Contains("[^" + lab + "]", StringComparison.OrdinalIgnoreCase))
            {
                keptLine = line[..idx];
                label = lab;
                first = rest[(end + 1)..].TrimStart();
                return true;
            }
            idx = line.IndexOf(" [^", idx + 1, StringComparison.Ordinal);
        }
        return false;
    }

    /// <summary>从 start 处读标签到 ]：标签不含空白/方括号，1–64 字符。labelEnd 是 ] 后一位。</summary>
    private static bool TryLabel(string text, int start, out string label, out int labelEnd)
    {
        label = ""; labelEnd = start;
        var i = start;
        while (i < text.Length && text[i] != ']')
        {
            var c = text[i];
            if (char.IsWhiteSpace(c) || c == '[' || c == '\n') return false;
            i++;
        }
        if (i >= text.Length || i == start || i - start > 64) return false;
        label = text[start..i];
        labelEnd = i + 1;
        return true;
    }

    /// <summary>从 [ 处按方括号深度平衡扫描（支持嵌套与转义），返回内层文本与 ] 后一位。</summary>
    private static bool TryBalancedBracket(string text, int open, out string inner, out int end)
    {
        inner = ""; end = open;
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length) { i++; continue; }
            if (c == '[') depth++;
            else if (c == ']')
            {
                depth--;
                if (depth == 0)
                {
                    inner = text[(open + 1)..i];
                    end = i + 1;
                    return true;
                }
            }
        }
        return false;
    }

    private static int LeadingSpaces(string line)
    {
        var n = 0;
        foreach (var c in line)
        {
            if (c == ' ') n++;
            else if (c == '\t') n += 4;
            else break;
        }
        return n;
    }

    /// <summary>剥掉最多 max 个空格的缩进（tab 按 4 算，一次剥完）。</summary>
    private static string StripIndent(string line, int max)
    {
        var i = 0; var stripped = 0;
        while (i < line.Length && stripped < max)
        {
            if (line[i] == ' ') { i++; stripped++; }
            else if (line[i] == '\t') { i++; stripped += 4; }
            else break;
        }
        return line[i..];
    }

    // 与 MarkdownView 同规则的围栏判断（代码块内不当脚注）
    private static bool TryFenceOpen(string line, out char ch, out int len)
    {
        ch = '\0'; len = 0;
        if (LeadingSpaces(line) >= 4) return false;
        var t = line.TrimStart();
        if (t.Length < 3 || (t[0] != '`' && t[0] != '~')) return false;
        var c = t[0];
        var n = 0;
        while (n < t.Length && t[n] == c) n++;
        if (n < 3) return false;
        if (c == '`' && t[n..].Contains('`')) return false;
        ch = c; len = n;
        return true;
    }

    private static bool IsFenceClose(string line, char ch, int len)
    {
        var t = line.Trim();
        if (t.Length < len) return false;
        var n = 0;
        while (n < t.Length && t[n] == ch) n++;
        return n >= len && n == t.Length;
    }
}
