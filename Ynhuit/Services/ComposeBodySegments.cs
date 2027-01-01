using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Ynhuit.Services;

/// <summary>发帖编辑器正文段：普通模式按段渲染（文本可编辑、图片成附件块、复杂结构收高级排版块），
/// MD 模式看整段源码。段拼回正文必须无损（Source 原样保留）。</summary>
public abstract record ComposeSegment(string Source);
public sealed record ComposeTextSegment(string Source) : ComposeSegment(Source);
public sealed record ComposeImageSegment(string Source, string Alt, string Url) : ComposeSegment(Source);
/// <summary>文档嵌入 %[平台](链接)：普通模式卡片块（同图片附件块），MD 模式显源码，切换不丢。</summary>
public sealed record ComposeDocSegment(string Source, DocEmbed Embed) : ComposeSegment(Source);
/// <summary>表格 / 代码块 / 脚注定义等复杂结构：普通模式不硬转不删，收成卡片，点开去 MD 模式改。</summary>
public sealed record ComposeAdvancedSegment(string Source, string Kind) : ComposeSegment(Source);

public static partial class ComposeBodySegments
{
    [GeneratedRegex(@"!\[([^\]]*)\]\((https?://[^)\s]+)\)")]
    private static partial Regex ImageRegex();

    public static bool HasImage(string? body) => body is not null && ImageRegex().IsMatch(body);

    /// <summary>正文是否含需要 Markdown 发布的结构（普通模式带图/表格/代码/脚注/格式时底层仍 Markdown；
    /// 纯文字才走云湖普通发帖 contentType=1）。</summary>
    public static bool NeedsMarkdown(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return false;
        if (HasImage(body)) return true;
        if (DocEmbedParser.HasEmbed(body)) return true;
        foreach (var line in body.Split('\n'))
        {
            var t = line.TrimStart();
            if (t.StartsWith("```") || t.StartsWith("~~~")) return true;
            if (t.StartsWith("# ") || t.StartsWith("## ")) return true;
            if (t.StartsWith("|") && t.Contains('|')) return true;
            if (Regex.IsMatch(t, @"^\[\^[^\]]+\]:")) return true;
        }
        return body.Contains("**") || body.Contains("~~") || body.Contains(">!")
            || Regex.IsMatch(body, @"\[[^\]]+\]\(https?://")
            || Regex.IsMatch(body, @"\[\^[^\]]+\]") || body.Contains("^[");
    }

    public static List<ComposeSegment> Parse(string? body)
    {
        var result = new List<ComposeSegment>();
        if (string.IsNullOrEmpty(body)) { result.Add(new ComposeTextSegment("")); return result; }

        // 先按行切出代码围栏 / 表格 / 脚注定义块，其余文本再切图片
        var lines = body.Split('\n');
        var text = new List<string>();
        void FlushText()
        {
            if (text.Count == 0) return;
            SplitImages(string.Join("\n", text), result);
            text.Clear();
        }

        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            var t = line.TrimStart();
            if (t.StartsWith("```") || t.StartsWith("~~~"))
            {
                FlushText();
                var fence = t[..3];
                var block = new List<string> { line };
                i++;
                while (i < lines.Length) { block.Add(lines[i]); if (lines[i].TrimStart().StartsWith(fence)) { i++; break; } i++; }
                result.Add(new ComposeAdvancedSegment(string.Join("\n", block), "code"));
                continue;
            }
            if (IsTableStart(lines, i))
            {
                FlushText();
                var block = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith("|")) block.Add(lines[i++]);
                result.Add(new ComposeAdvancedSegment(string.Join("\n", block), "table"));
                continue;
            }
            if (Regex.IsMatch(t, @"^\[\^[^\]]+\]:"))
            {
                FlushText();
                var block = new List<string> { line };
                i++;
                while (i < lines.Length && (lines[i].StartsWith("    ") || lines[i].StartsWith("  ") && lines[i].Trim().Length > 0
                       || lines[i].Trim().Length == 0 && i + 1 < lines.Length && lines[i + 1].StartsWith("  ")))
                    block.Add(lines[i++]);
                result.Add(new ComposeAdvancedSegment(string.Join("\n", block), "footnote"));
                continue;
            }
            text.Add(line);
            i++;
        }
        FlushText();
        if (result.Count == 0) result.Add(new ComposeTextSegment(""));
        // 首尾保证有文本段可点着写（图片/高级块在头尾时补空文本段，拼回时空段不加字符）
        if (result[0] is not ComposeTextSegment) result.Insert(0, new ComposeTextSegment(""));
        if (result[^1] is not ComposeTextSegment) result.Add(new ComposeTextSegment(""));
        return result;
    }

    private static bool IsTableStart(string[] lines, int i)
        => lines[i].TrimStart().StartsWith("|") && i + 1 < lines.Length
           && Regex.IsMatch(lines[i + 1].Trim(), @"^\|?[\s:|-]+\|?$") && lines[i + 1].Contains('-');

    private static void SplitImages(string text, List<ComposeSegment> result)
    {
        // 图片附件块与文档嵌入块同一趟切：先收集两类跨度按位置排序，文本段夹在中间
        var spans = new List<(int Start, int Length, ComposeSegment Segment)>();
        foreach (Match m in ImageRegex().Matches(text))
            spans.Add((m.Index, m.Length, new ComposeImageSegment(m.Value, m.Groups[1].Value, m.Groups[2].Value)));
        var searchFrom = 0;
        foreach (var seg in DocEmbedParser.SplitSegments(text))
            if (seg is DocCardSegment dc)
            {
                var source = $"%[{dc.Embed.Label}]({dc.Embed.Url})";
                var at = text.IndexOf(source, searchFrom, StringComparison.Ordinal);
                if (at >= 0)
                {
                    spans.Add((at, source.Length, new ComposeDocSegment(source, dc.Embed)));
                    searchFrom = at + source.Length;
                }
            }
        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        var pos = 0;
        foreach (var (start, length, segment) in spans)
        {
            if (start < pos) continue;
            if (start > pos) result.Add(new ComposeTextSegment(text[pos..start]));
            result.Add(segment);
            pos = start + length;
        }
        if (pos < text.Length) result.Add(new ComposeTextSegment(text[pos..]));
        else if (pos == 0) result.Add(new ComposeTextSegment(text));
    }

    /// <summary>段拼回正文。段间补换行只发生在段源码本身不带换行边界时（图片块独占行）。</summary>
    public static string Join(IEnumerable<ComposeSegment> segments)
    {
        var parts = new List<string>();
        foreach (var s in segments)
        {
            if (s.Source.Length == 0) continue;
            if (parts.Count > 0 && !parts[^1].EndsWith('\n') && !s.Source.StartsWith('\n')
                && s is not ComposeTextSegment)
                parts.Add("\n");
            parts.Add(s.Source);
            if (s is not ComposeTextSegment && !s.Source.EndsWith('\n')) parts.Add("\n");
        }
        return string.Concat(parts).Trim('\n');
    }
}
