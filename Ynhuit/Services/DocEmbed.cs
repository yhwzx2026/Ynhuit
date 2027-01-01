using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Ynhuit.Services;

/// <summary>
/// 文档嵌入卡语法 %[平台](链接)（2026-12-16 用户决定，规格 SPEC-embed-card.md）：
/// 仿 Markdown 图床 ![说明](图片链接)，只把 ! 换成 %，作者显式声明，不自动识别裸链接。
/// 平台名大小写不敏感；Notion / FlowUs 双通道（海外 Notion、大陆 FlowUs，Notion 大陆打不开），
/// 未知平台降级普通链接卡不报错。代码块/行内代码内不解析（同脚注豁免）；
/// 其他云湖客户端看到一行 %[Notion](链接) 纯文本，降级体面。
/// 渲染原地（同仓库卡规则）：详情正文按语法位置切段，卡出现在作者写它的位置。
/// </summary>
public enum DocPlatform { Notion, FlowUs, Yuque, Feishu, TencentDocs, KingsoftDocs, Blog, Unknown }

/// <summary>正文里一处 %[平台](链接)。Label 是作者写的平台名原文（未知平台卡上照显）。</summary>
public sealed record DocEmbed(DocPlatform Platform, string Label, string Url)
{
    public string Key => Platform + "|" + Url;
    public string PlatformName => Platform switch
    {
        DocPlatform.Notion => "Notion",
        DocPlatform.FlowUs => "FlowUs",
        DocPlatform.Yuque => "语雀",
        DocPlatform.Feishu => "飞书",
        DocPlatform.TencentDocs => "腾讯文档",
        DocPlatform.KingsoftDocs => "金山文档",
        DocPlatform.Blog => "博客",
        _ => Label,
    };
    /// <summary>平台小标识字（自绘色块，同仓库卡 BadgeText 思路）。</summary>
    public string BadgeText => Platform switch
    {
        DocPlatform.Notion => "N",
        DocPlatform.FlowUs => "F",
        DocPlatform.Yuque => "语",
        DocPlatform.Feishu => "飞",
        DocPlatform.TencentDocs => "腾",
        DocPlatform.KingsoftDocs => "金",
        DocPlatform.Blog => "博",
        _ => Label.Length > 0 ? Label[..1].ToUpperInvariant() : "?",
    };
    public string BadgeColor => Platform switch
    {
        DocPlatform.Notion => "#111111",
        DocPlatform.FlowUs => "#5B5BD6",
        DocPlatform.Yuque => "#00B96B",
        DocPlatform.Feishu => "#3370FF",
        DocPlatform.TencentDocs => "#1E6FFF",
        DocPlatform.KingsoftDocs => "#E60012",
        DocPlatform.Blog => "#333333",
        _ => "#5A6B62",
    };
}

public abstract record DocBodySegment;
public sealed record DocTextSegment(string Text) : DocBodySegment;
public sealed record DocCardSegment(DocEmbed Embed) : DocBodySegment;

public static class DocEmbedParser
{
    private static readonly Regex EmbedRegex = new(
        @"%\[([^\]\n]{1,40})\]\((https?://[^)\s]+)\)",
        RegexOptions.Compiled);

    /// <summary>正文里全部嵌入声明（按出现顺序，代码区豁免）。</summary>
    public static IReadOnlyList<DocEmbed> Extract(string? body)
        => SplitSegments(body).OfType<DocCardSegment>().Select(s => s.Embed).ToList();

    public static bool HasEmbed(string? body) => body is not null && body.Contains("%[") && Extract(body).Count > 0;

    /// <summary>展示用正文：嵌入语法去掉（信息流预览/搜索摘要用，卡另行渲染），多余空行压掉。</summary>
    public static string? StripEmbeds(string? body)
    {
        if (string.IsNullOrEmpty(body) || !body.Contains("%[")) return body;
        var spans = CollectSpans(body);
        if (spans.Count == 0) return body;
        var sb = new StringBuilder(body);
        for (var i = spans.Count - 1; i >= 0; i--) sb.Remove(spans[i].Start, spans[i].Length);
        return Regex.Replace(sb.ToString(), @"(\r?\n){3,}", "\n\n").Trim();
    }

    /// <summary>正文按嵌入语法位置切段（原地渲染）：文本段与文档卡段交替、顺序与正文一致。
    /// 文本段压多余空行去首尾空白，纯空白段不生成。无嵌入时单个文本段。</summary>
    public static IReadOnlyList<DocBodySegment> SplitSegments(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return Array.Empty<DocBodySegment>();
        var spans = body.Contains("%[") ? CollectSpans(body) : new List<(int, int, DocEmbed)>();
        if (spans.Count == 0) return new DocBodySegment[] { new DocTextSegment(Normalize(body)) };
        var segments = new List<DocBodySegment>();
        var pos = 0;
        foreach (var (start, length, embed) in spans)
        {
            if (start < pos) continue;
            AddText(segments, body[pos..start]);
            segments.Add(new DocCardSegment(embed));
            pos = start + length;
        }
        AddText(segments, body[pos..]);
        return segments;

        static void AddText(List<DocBodySegment> list, string raw)
        {
            var text = Normalize(raw);
            if (text.Length > 0) list.Add(new DocTextSegment(text));
        }
    }

    private static string Normalize(string raw) => Regex.Replace(raw, @"(\r?\n){3,}", "\n\n").Trim();

    private static List<(int Start, int Length, DocEmbed Embed)> CollectSpans(string body)
    {
        var code = CodeRanges(body);
        var spans = new List<(int, int, DocEmbed)>();
        foreach (Match m in EmbedRegex.Matches(body))
        {
            if (code.Exists(r => m.Index >= r.Start && m.Index < r.End)) continue;
            var label = m.Groups[1].Value.Trim();
            var url = m.Groups[2].Value.Trim();
            if (label.Length == 0 || url.Length == 0) continue;
            spans.Add((m.Index, m.Length, new DocEmbed(ParsePlatform(label), label, url)));
        }
        return spans;
    }

    public static DocPlatform ParsePlatform(string label) => label.Trim().ToLowerInvariant() switch
    {
        "notion" => DocPlatform.Notion,
        "flowus" or "息流" => DocPlatform.FlowUs,
        "yuque" or "语雀" => DocPlatform.Yuque,
        "feishu" or "lark" or "飞书" or "飞书文档" => DocPlatform.Feishu,
        "腾讯文档" or "tencentdocs" or "tencent docs" => DocPlatform.TencentDocs,
        "金山文档" or "wps" or "kdocs" or "kingsoftdocs" => DocPlatform.KingsoftDocs,
        "博客" or "blog" or "githubpages" or "github pages" => DocPlatform.Blog,
        _ => DocPlatform.Unknown,
    };

    /// <summary>代码区跨度：围栏块（``` / ~~~ 行）+ 行内代码（`…` / ``…``）。豁免同脚注规矩。</summary>
    private static List<(int Start, int End)> CodeRanges(string body)
    {
        var ranges = new List<(int Start, int End)>();
        var pos = 0;
        string? fence = null;
        var fenceStart = 0;
        foreach (var line in body.Split('\n'))
        {
            var t = line.TrimStart();
            if (fence is null && (t.StartsWith("```") || t.StartsWith("~~~")))
            { fence = t[..3]; fenceStart = pos; }
            else if (fence is not null && t.StartsWith(fence))
            { ranges.Add((fenceStart, pos + line.Length)); fence = null; }
            pos += line.Length + 1;
        }
        if (fence is not null) ranges.Add((fenceStart, body.Length));
        // 行内代码：围栏外找反引号串配对（同长度串闭合）
        foreach (Match m in Regex.Matches(body, @"(`+)(.+?)\1", RegexOptions.Singleline))
        {
            if (ranges.Exists(r => m.Index >= r.Start && m.Index < r.End)) continue;
            ranges.Add((m.Index, m.Index + m.Length));
        }
        return ranges;
    }

    /// <summary>Notion pageId：链接尾部 32 位 hex（可带连字符）格式化为 UUID；取不到返回 null。</summary>
    public static string? NotionPageId(string url)
    {
        var path = UrlPath(url);
        var m = Regex.Match(path, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[0-9a-fA-F]{32})(?![0-9a-fA-F])");
        if (!m.Success) return null;
        var hex = m.Groups[1].Value.Replace("-", "").ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    /// <summary>FlowUs 文档 uuid：分享链接末段 uuid（工作区段忽略，?code= 原样保留给抓取）。</summary>
    public static string? FlowUsDocId(string url)
    {
        var path = UrlPath(url);
        var matches = Regex.Matches(path,
            @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return matches.Count > 0 ? matches[^1].Value.ToLowerInvariant() : null;
    }

    /// <summary>金山文档分享 sid：kdocs.cn/l/{sid} 路径段（查询串忽略）；取不到返回 null。</summary>
    public static string? KingsoftShareId(string url)
    {
        var path = UrlPath(url).TrimEnd('/');
        var m = Regex.Match(path, @"/l/([A-Za-z0-9_-]{6,})$");
        if (m.Success) return m.Groups[1].Value;
        var last = path[(path.LastIndexOf('/') + 1)..];
        return last.Length >= 6 && last.All(c => char.IsLetterOrDigit(c) || c is '_' or '-') ? last : null;
    }

    private static string UrlPath(string url)
    {
        var cut = url.IndexOfAny(new[] { '?', '#' });
        return cut >= 0 ? url[..cut] : url;
    }
}

/// <summary>文档块的一段行内文本（装饰已归一：粗/斜/删除线/行内代码/链接）。</summary>
public sealed record DocSegment(string Text, bool Bold = false, bool Italic = false,
    bool Strike = false, bool Code = false, string? Link = null);

public enum DocBlockKind
{
    Text, Heading, Bulleted, Numbered, Todo, Toggle, Quote, Callout,
    Code, Divider, Image, FileLink, ChildPage, Table, TableRow, Unsupported,
}

/// <summary>归一后的文档块树（Notion/FlowUs 两通道共用）。展开全文时转 Markdown 走原生 MarkdownView 渲染。</summary>
public sealed class DocBlock
{
    public DocBlockKind Kind { get; init; }
    public int Level { get; init; } = 1;
    public List<DocSegment> Segments { get; init; } = new();
    public List<DocBlock> Children { get; init; } = new();
    public string? ImageUrl { get; init; }
    public string? LinkUrl { get; init; }
    public bool Checked { get; init; }
    public string? Language { get; init; }
    /// <summary>图片拿不到直链时的占位说明（如 FlowUs ossName 未签名），展开时明示不装有图。</summary>
    public string? PlaceholderNote { get; init; }

    public string PlainText => string.Concat(Segments.Select(s => s.Text));
}

/// <summary>抓到的一篇文档：卡面（标题/图标/封面/摘要）+ 块树（展开全文）。</summary>
public sealed class DocDocument
{
    public required string Title { get; init; }
    public string? IconText { get; init; }
    public string? IconUrl { get; init; }
    public string? CoverUrl { get; init; }
    public string Summary { get; init; } = "";
    public List<DocBlock> Blocks { get; init; } = new();
    public DateTimeOffset FetchedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>正文原文直渲（语雀 Lake HTML 走现有 HTML 管线，不经块树）。</summary>
    public string? MarkdownOverride { get; init; }
    /// <summary>正文抓到了没有（2026-12-16 WebView 降级层）：false = 只有元数据/OG 卡面
    /// （金山元数据、博客 OG、腾讯/飞书 OG 回落），详情展开走卡内 WebView 加载分享页，
    /// 不再停在「需在原页面查看」的元数据卡。MarkdownOverride 此时只是降级注明。</summary>
    public bool BodyAvailable { get; init; } = true;
    private string? _markdown;
    /// <summary>展开全文的 Markdown（块树转换，缓存一次）。</summary>
    public string Markdown => MarkdownOverride ?? (_markdown ??= DocMarkdown.Render(Blocks));
}

/// <summary>块树 → Markdown：复用应用内 MarkdownView 原生渲染（标题/列表/引用/代码/表格/图片全套已有）。</summary>
public static class DocMarkdown
{
    public static string Render(IReadOnlyList<DocBlock> blocks)
    {
        var sb = new StringBuilder();
        foreach (var b in blocks) RenderBlock(sb, b, 0);
        return sb.ToString().Trim();
    }

    private static void RenderBlock(StringBuilder sb, DocBlock b, int depth)
    {
        var indent = new string(' ', depth * 2);
        switch (b.Kind)
        {
            case DocBlockKind.Heading:
                sb.Append('\n').Append('#', Math.Clamp(b.Level, 1, 6)).Append(' ')
                  .Append(Inline(b.Segments)).Append("\n\n");
                break;
            case DocBlockKind.Bulleted:
                sb.Append(indent).Append("- ").Append(Inline(b.Segments)).Append('\n');
                break;
            case DocBlockKind.Numbered:
                sb.Append(indent).Append("1. ").Append(Inline(b.Segments)).Append('\n');
                break;
            case DocBlockKind.Todo:
                sb.Append(indent).Append(b.Checked ? "- [x] " : "- [ ] ").Append(Inline(b.Segments)).Append('\n');
                break;
            case DocBlockKind.Toggle:
            case DocBlockKind.Callout:
                sb.Append("> **").Append(Inline(b.Segments)).Append("**\n");
                break;
            case DocBlockKind.Quote:
                sb.Append("> ").Append(Inline(b.Segments)).Append("\n\n");
                break;
            case DocBlockKind.Code:
                sb.Append("```").Append(b.Language ?? "").Append('\n')
                  .Append(b.PlainText.TrimEnd('\n')).Append("\n```\n\n");
                break;
            case DocBlockKind.Divider:
                sb.Append("\n---\n\n");
                break;
            case DocBlockKind.Image:
                if (b.ImageUrl is { Length: > 0 } img)
                    sb.Append("![").Append(Escape(b.PlainText)).Append("](").Append(img).Append(")\n\n");
                else
                    sb.Append("> 🖼 ").Append(b.PlainText.Length > 0 ? b.PlainText : "图片")
                      .Append(b.PlaceholderNote is { } note ? $"（{note}）" : "").Append("\n\n");
                break;
            case DocBlockKind.FileLink:
            case DocBlockKind.ChildPage:
                var label = b.PlainText.Length > 0 ? b.PlainText : "链接";
                if (b.Kind == DocBlockKind.ChildPage) sb.Append("\n### ").Append(Escape(label)).Append("\n\n");
                else if (b.LinkUrl is { Length: > 0 } link)
                    sb.Append('[').Append(Escape(label)).Append("](").Append(link).Append(")\n\n");
                else sb.Append(Escape(label)).Append("\n\n");
                break;
            case DocBlockKind.Table:
                RenderTable(sb, b);
                break;
            case DocBlockKind.Unsupported:
                if (b.PlainText.Length > 0) sb.Append(Inline(b.Segments)).Append("\n\n");
                break;
            default: // Text
                if (b.Segments.Count > 0) sb.Append(Inline(b.Segments)).Append("\n\n");
                break;
        }
        var childDepth = b.Kind is DocBlockKind.Bulleted or DocBlockKind.Numbered or DocBlockKind.Todo
            ? depth + 1 : depth;
        foreach (var child in b.Children) RenderBlock(sb, child, childDepth);
        if (b.Kind is DocBlockKind.Bulleted or DocBlockKind.Numbered or DocBlockKind.Todo && depth == 0)
            sb.Append('\n');
    }

    private static void RenderTable(StringBuilder sb, DocBlock table)
    {
        var rows = table.Children.Where(c => c.Kind == DocBlockKind.TableRow).ToList();
        if (rows.Count == 0) return;
        var cols = rows.Max(r => Math.Max(1, r.Children.Count));
        string Cell(DocBlock row, int i) => i < row.Children.Count
            ? Inline(row.Children[i].Segments).Replace("|", "\\|").Replace("\n", " ") : "";
        sb.Append("| ").Append(string.Join(" | ", Enumerable.Range(0, cols).Select(i => Cell(rows[0], i)))).Append(" |\n");
        sb.Append("| ").Append(string.Join(" | ", Enumerable.Repeat("---", cols))).Append(" |\n");
        foreach (var row in rows.Skip(1))
            sb.Append("| ").Append(string.Join(" | ", Enumerable.Range(0, cols).Select(i => Cell(row, i)))).Append(" |\n");
        sb.Append('\n');
    }

    private static string Inline(IReadOnlyList<DocSegment> segments)
    {
        var sb = new StringBuilder();
        foreach (var s in segments)
        {
            if (s.Text.Length == 0) continue;
            if (s.Code) { sb.Append('`').Append(s.Text.Replace("`", "'")).Append('`'); continue; }
            var text = Escape(s.Text);
            if (s.Bold && s.Italic) text = "***" + text + "***";
            else if (s.Bold) text = "**" + text + "**";
            else if (s.Italic) text = "*" + text + "*";
            if (s.Strike) text = "~~" + text + "~~";
            if (s.Link is { Length: > 0 } link && link.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                text = "[" + text + "](" + link.Replace(" ", "%20").Replace(")", "%29") + ")";
            sb.Append(text);
        }
        return sb.ToString();
    }

    private static string Escape(string text) => text
        .Replace("\\", "\\\\").Replace("*", "\\*").Replace("_", "\\_")
        .Replace("`", "\\`").Replace("[", "\\[").Replace("]", "\\]");
}
