using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Ynhuit.Services.Perf;

/// <summary>正文预览快照的一段样式 run（颜色绘制时解析，主题切换不失效快照）。</summary>
public enum SnapshotRunKind { Normal, Bold, Italic, BoldItalic, Code, Link, Strike }

public sealed record SnapshotRun(string Text, SnapshotRunKind Kind);

public enum SnapshotBlockKind { Paragraph, Heading, Quote, ListItem, Code }

/// <summary>不可变显示列表块：runs + 几何提示，DrawnPostDisplay 只排版贴图。</summary>
public sealed record SnapshotBlock(SnapshotBlockKind Kind, IReadOnlyList<SnapshotRun> Runs, int Level = 0);

/// <summary>
/// 帖子展示快照（最大利用率算法第 1 步）：数据到达/VM 创建时（预载期、非滑动帧）
/// 把正文预览解析成 runs 块列表，绑定/实现帧只读快照，不再同步重建 Markdown 树。
/// 预览口径与 MarkdownView 预览一致：最多 4 块、图片交给轮播、代码块折成标签行。
/// </summary>
public static partial class PostSnapshotBuilder
{
    public const int MaxBlocks = 4;

    public static IReadOnlyList<SnapshotBlock> BuildBody(string? displayBody)
    {
        if (string.IsNullOrWhiteSpace(displayBody)) return Array.Empty<SnapshotBlock>();
        var blocks = new List<SnapshotBlock>(MaxBlocks);
        var lines = displayBody.Replace("\r\n", "\n").Split('\n');
        var para = new List<string>();
        var inCode = false;
        var codeLines = 0;

        void FlushPara()
        {
            if (para.Count == 0 || blocks.Count >= MaxBlocks) { para.Clear(); return; }
            var text = string.Join("\n", para).Trim();
            para.Clear();
            if (text.Length > 0)
                blocks.Add(new SnapshotBlock(SnapshotBlockKind.Paragraph, ParseInline(text)));
        }

        foreach (var raw in lines)
        {
            if (blocks.Count >= MaxBlocks) break;
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```"))
            {
                if (!inCode) { FlushPara(); inCode = true; codeLines = 0; }
                else
                {
                    inCode = false;
                    blocks.Add(new SnapshotBlock(SnapshotBlockKind.Code,
                        new[] { new SnapshotRun($"代码 · {codeLines} 行", SnapshotRunKind.Code) }));
                }
                continue;
            }
            if (inCode) { codeLines++; continue; }
            if (string.IsNullOrWhiteSpace(line)) { FlushPara(); continue; }
            var t = line.TrimStart();
            if (ImageOnly().IsMatch(t)) continue; // 图片交给轮播，预览不露标记
            var heading = Heading().Match(t);
            if (heading.Success)
            {
                FlushPara();
                blocks.Add(new SnapshotBlock(SnapshotBlockKind.Heading,
                    ParseInline(heading.Groups[2].Value), heading.Groups[1].Value.Length));
                continue;
            }
            if (t.StartsWith(">"))
            {
                FlushPara();
                blocks.Add(new SnapshotBlock(SnapshotBlockKind.Quote,
                    ParseInline(t.TrimStart('>', ' '))));
                continue;
            }
            var list = ListItem().Match(t);
            if (list.Success)
            {
                FlushPara();
                blocks.Add(new SnapshotBlock(SnapshotBlockKind.ListItem,
                    ParseInline(list.Groups[1].Value)));
                continue;
            }
            if (Rule().IsMatch(t)) { FlushPara(); continue; }
            para.Add(StripHtml(line));
        }
        if (inCode && blocks.Count < MaxBlocks)
            blocks.Add(new SnapshotBlock(SnapshotBlockKind.Code,
                new[] { new SnapshotRun($"代码 · {codeLines} 行", SnapshotRunKind.Code) }));
        FlushPara();
        return blocks;
    }

    private static string StripHtml(string s) =>
        HtmlTag().Replace(s, "").Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">");

    /// <summary>行内解析：粗/斜/粗斜/删除/代码/链接/图片 alt，只切 runs 不建控件。</summary>
    public static IReadOnlyList<SnapshotRun> ParseInline(string text)
    {
        var runs = new List<SnapshotRun>();
        var i = 0;
        var buf = new System.Text.StringBuilder();
        void Flush()
        {
            if (buf.Length > 0) { runs.Add(new SnapshotRun(buf.ToString(), SnapshotRunKind.Normal)); buf.Clear(); }
        }
        while (i < text.Length)
        {
            var rest = text.AsSpan(i);
            if (rest.StartsWith("![") || rest.StartsWith("["))
            {
                var m = Link().Match(text, i);
                if (m.Success && m.Index == i)
                {
                    Flush();
                    runs.Add(new SnapshotRun(m.Groups[1].Value, SnapshotRunKind.Link));
                    i += m.Length;
                    continue;
                }
            }
            if (rest.StartsWith("**") || rest.StartsWith("__"))
            {
                var end = text.IndexOf(text.Substring(i, 2), i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    Flush();
                    runs.Add(new SnapshotRun(StripInlineMarks(text[(i + 2)..end]), SnapshotRunKind.Bold));
                    i = end + 2;
                    continue;
                }
            }
            if (rest.StartsWith("~~"))
            {
                var end = text.IndexOf("~~", i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    Flush();
                    runs.Add(new SnapshotRun(StripInlineMarks(text[(i + 2)..end]), SnapshotRunKind.Strike));
                    i = end + 2;
                    continue;
                }
            }
            if (rest[0] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    runs.Add(new SnapshotRun(text[(i + 1)..end], SnapshotRunKind.Code));
                    i = end + 1;
                    continue;
                }
            }
            if (rest[0] is '*' or '_')
            {
                var end = text.IndexOf(rest[0], i + 1);
                if (end > i + 1)
                {
                    Flush();
                    runs.Add(new SnapshotRun(StripInlineMarks(text[(i + 1)..end]), SnapshotRunKind.Italic));
                    i = end + 1;
                    continue;
                }
            }
            buf.Append(rest[0]);
            i++;
        }
        Flush();
        return runs;
    }

    private static string StripInlineMarks(string s) =>
        Link().Replace(s, "$1").Replace("**", "").Replace("~~", "").Replace("`", "");

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")] private static partial Regex Heading();
    [GeneratedRegex(@"^(?:[-*+]|\d+[.)])\s+(.*)$")] private static partial Regex ListItem();
    [GeneratedRegex(@"^\s*(?:-{3,}|\*{3,}|_{3,})\s*$")] private static partial Regex Rule();
    [GeneratedRegex(@"^!\[[^\]]*\]\([^)]*\)\s*$")] private static partial Regex ImageOnly();
    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")] private static partial Regex Link();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex HtmlTag();
}
