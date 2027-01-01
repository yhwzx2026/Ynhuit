using System;
using System.Collections.Generic;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Ynhuit.Services.Perf;
using Ynhuit.ViewModels.Feed;

namespace Ynhuit.Controls;

/// <summary>
/// 信息流卡片定版尺寸（2026-12-30 定版，2026-12-31 修标题/正文间大空隙）。
///
/// 类型分档只决定正文预览的「行数上限」（预算），不再决定实际槽高：
///   纯文字 ........ 上限 6 行（无媒体无引用）
///   纯文字+引用 ... 上限 3 行（引用微卡固定占位）
///   图片/视频 ..... 上限 2 行（图片固定 3:2 框 / 视频框固定 300）
///   无正文 ........ 0 行
/// 实际槽高按内容算（槽高仍可预计算、与渲染一致，回收面板滚动不跳）：
///   标题：与自绘同一参数的 TextLayout 实测 1~2 行（短标题不再留一整行空白，
///         这正是「标题与正文预览间大空隙」的来源），按 (标题,宽度,字号) 缓存在 VM 上；
///   正文：按块估算实际折行（CJK=1em、拉丁词贪心折行，见 EstimateLines），
///         槽高 = min(预算, 实际) 对应的渲染高 + 块间距，与 DrawnPostDisplay
///         共用 BodySlotHeight 一份口径；估算偏少时预览按预算截断+渐隐，
///         估算偏多时最多多留不到一行。
/// Markdown 标题按字号折算预算行数（块内多行时按行数乘权重，单块最高 4 行）：
///   H1(#) 21pt → 4 行；H2(##) 19pt → 3 行；H3(###) 17pt → 2 行；H4~H6 15pt 粗体 → 1 行。
/// </summary>
public static class CardMetrics
{
    public const int TitleLines = 2;   // 标题行数上限（实际 1~2 行实测）
    public const double TitleLineH = 23;
    public const double BodyLineH = 21;
    public const double HeaderFixed = 12 + 28 + 6;          // 顶距 + 头像行 + 间隔
    public const double FlairGapTop = 8, FlairPillH = 22, FlairGapBottom = 4;
    public const double BodyTop = 10;
    // ImageAspect 须与 PostCardView 图片框 AspectRatio 同步（2026-12-31 密度收紧 4:3→3:2）；
    // VideoH = 封面实际高 300（原 360 与实际差 60，视频卡白留空槽，同批对齐）。
    public const double MediaTop = 10, ImageAspect = 3.0 / 2.0, VideoH = 300;
    public const double QuoteTop = 10, QuoteCardH = 111;
    public const double ActionH = 62, DividerH = 1;
    public const double EmbedGap = 10, MusicH = 72, DocH = 56;
    /// <summary>正文块间距（DrawnPostDisplay.RenderBody 块间 6px，槽高必须算进去）。</summary>
    public const double BodyBlockGap = 6;

    public static double S(double v, double scale) => Math.Round(v * scale, 1);

    /// <summary>正文预览行数预算（上限）：由媒体/引用/是否紧凑决定；实际槽高再按内容收。</summary>
    public static int BodyLines(PostCardViewModel vm)
    {
        if (vm.IsCompact || !vm.HasBodyText) return 0;
        if (vm.IsVideo) return 2;
        if (vm.ShowImagePager) return 2;
        if (vm.HasCrosspost) return 3;
        return 6;
    }

    /// <summary>标题实际槽高：与自绘标题同一 TextLayout 参数实测行数（1~2 行）。
    /// 面板对全部条目反复问高度，结果按 (标题引用,宽度,字号) 缓存在 VM 上，
    /// 同一卡只实测一次；标题变化（编辑/翻译）引用变了自动重测。</summary>
    public static double TitleSlotHeight(PostCardViewModel vm, double width, double scale)
    {
        var inner = Math.Max(50, width - 32);
        var cache = vm.TitleSlotCache;
        if (cache is { } c && ReferenceEquals(c.Title, vm.Title)
            && Math.Abs(c.Width - width) < 0.5 && Math.Abs(c.Scale - scale) < 0.001)
            return c.Height;
        var h = TitleSlotHeightOf(vm.Title, inner, scale);
        vm.TitleSlotCache = (vm.Title, width, scale, h);
        return h;
    }

    /// <summary>标题文本在 inner 宽下的实际槽高（DrawnPostDisplay 标题段共用同一口径：
    /// 它从已建好的 Title TextLayout 量行数，结果与这里一致）。</summary>
    public static double TitleSlotHeightOf(string? title, double inner, double scale)
    {
        var lineH = S(TitleLineH, scale);
        if (string.IsNullOrEmpty(title)) return lineH;
        using var layout = new TextLayout(title,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold),
            S(17, scale), Brushes.Black, TextAlignment.Left, TextWrapping.Wrap,
            TextTrimming.CharacterEllipsis, maxWidth: inner, maxHeight: TitleLines * lineH,
            lineHeight: lineH, maxLines: TitleLines);
        var lines = Math.Clamp((int)Math.Ceiling(layout.Height / lineH - 0.001), 1, TitleLines);
        return lines * lineH;
    }

    public static double HeaderHeight(bool hasFlair, double scale, double titleSlotH) =>
        HeaderFixed + titleSlotH
        + (hasFlair ? FlairGapTop + S(FlairPillH, scale) + FlairGapBottom : 0);

    /// <summary>
    /// 正文预览实际槽高：按块估算折行，渲染高封顶在预算内。
    /// blocks 为空且无纯文本兜底时回 0（只有图片的正文不再留整段空白槽）。
    /// DrawnPostDisplay 的 Body 段高度直接用这一份，面板与渲染逐像素一致。
    /// </summary>
    public static double BodySlotHeight(
        IReadOnlyList<SnapshotBlock>? blocks, string? bodyPreview,
        int budgetLines, double inner, double scale)
    {
        if (budgetLines <= 0) return 0;
        var bodyLineH = S(BodyLineH, scale);
        if (blocks is null || blocks.Count == 0)
        {
            if (string.IsNullOrWhiteSpace(bodyPreview)) return 0;
            var lines = Math.Min(budgetLines,
                EstimateLines(bodyPreview, S(15, scale), inner, bold: false));
            return lines <= 0 ? 0 : BodyTop + lines * bodyLineH;
        }

        var usedCost = 0;
        double renderH = 0;
        var shown = 0;
        foreach (var block in blocks)
        {
            var remaining = budgetLines - usedCost;
            if (remaining <= 0) break;
            var heading = block.Kind == SnapshotBlockKind.Heading;
            var size = heading ? HeadingSize(block.Level, scale) : S(15, scale);
            var lineH = heading ? HeadingLineH(block.Level, scale) : bodyLineH;
            var weight = heading ? HeadingWeight(block.Level) : 1;
            var indent = block.Kind == SnapshotBlockKind.Quote ? 14
                : block.Kind == SnapshotBlockKind.ListItem ? 16 : 0;
            var text = BlockText(block);
            if (text.Length == 0) continue;
            var estLines = Math.Max(1, EstimateLines(text, size, Math.Max(40, inner - indent), bold: heading));
            var cost = heading ? Math.Min(4, weight * estLines) : estLines;
            shown++;
            if (cost > remaining)
            {
                // 超预算：渲染封顶在剩余预算高（与 BuildBlocks 的 maxHeight 同口径），渐隐提示截断
                renderH += remaining * bodyLineH;
                usedCost = budgetLines;
                break;
            }
            renderH += estLines * lineH;
            usedCost += cost;
        }
        if (shown == 0 || renderH <= 0) return 0;
        return BodyTop + renderH + (shown - 1) * BodyBlockGap;
    }

    private static string BlockText(SnapshotBlock block)
    {
        var prefix = block.Kind == SnapshotBlockKind.ListItem ? "• " : "";
        if (block.Runs.Count == 1) return prefix + block.Runs[0].Text;
        var sb = new System.Text.StringBuilder(prefix);
        foreach (var run in block.Runs) sb.Append(run.Text);
        return sb.ToString();
    }

    private static double HeadingSize(int level, double scale) => level switch
    {
        <= 1 => S(21, scale), 2 => S(19, scale), 3 => S(17, scale), _ => S(15, scale),
    };

    private static double HeadingLineH(int level, double scale) => level switch
    {
        <= 1 => S(28, scale), 2 => S(26, scale), 3 => S(24, scale), _ => S(BodyLineH, scale),
    };

    private static int HeadingWeight(int level) => level switch
    {
        <= 1 => 4, 2 => 3, 3 => 2, _ => 1,
    };

    /// <summary>
    /// 估算文本在 maxWidth 下的折行数：CJK/全角按 1em、拉丁按字符宽贪心折词，
    /// 显式换行分段累计。宽度系数略偏大（+2%）使估算行数通常 ≥ 实际，
    /// 宁可多留不到一行，也不要槽高不够把正文裁掉半行。
    /// </summary>
    public static int EstimateLines(string text, double fontSize, double maxWidth, bool bold)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0) return 0;
        var factor = (bold ? 1.04 : 1.0) * 1.02;
        var total = 0;
        foreach (var segment in text.Split('\n'))
        {
            if (segment.Length == 0) { total++; continue; }
            var lines = 1;
            var lineW = 0.0;
            var i = 0;
            while (i < segment.Length)
            {
                // 一个不可断单元：拉丁词（连续非空格非 CJK）或单个 CJK/空格
                var start = i;
                var c = segment[i];
                if (IsWide(c) || c == ' ')
                {
                    i++;
                }
                else
                {
                    while (i < segment.Length && segment[i] != ' ' && !IsWide(segment[i])) i++;
                }
                var unitW = 0.0;
                for (var j = start; j < i; j++) unitW += CharWidth(segment[j]) * fontSize * factor;
                if (lineW > 0 && lineW + unitW > maxWidth)
                {
                    lines++;
                    lineW = 0;
                    if (c == ' ') continue;   // 行首空格不占宽
                }
                if (unitW > maxWidth)
                {
                    // 超长单词硬断：占满若干整行，余数留在当前行
                    var full = (int)(unitW / maxWidth);
                    lines += full;
                    lineW = unitW - full * maxWidth;
                }
                else lineW += unitW;
            }
            total += lines;
        }
        return total;
    }

    private static bool IsWide(char c) =>
        c >= 0x1100 && (c <= 0x115F || c >= 0x2E80);   // CJK/全角/假名/韩文等按 1em

    private static double CharWidth(char c)
    {
        if (IsWide(c)) return 1.0;
        if (c == ' ') return 0.28;
        if (c is 'i' or 'l' or 'j' or 'f' or 't' or 'r' or '.' or ',' or ':' or ';'
            or '\'' or '|' or '!' or '(' or ')' or '[' or ']') return 0.32;
        if (c is 'm' or 'w' or 'M' or 'W') return 0.86;
        if (c >= 'A' && c <= 'Z') return 0.66;
        if (c >= '0' && c <= '9') return 0.56;
        return 0.52;
    }

    public static double QuoteHeight(double scale) => QuoteTop + S(QuoteCardH, scale);

    /// <summary>紧凑卡：固定内边距 20 + 操作行 32 + 头部行 S(18) + 标题 2 行 S(50)（含 3 间距）。</summary>
    public static double CompactHeight(double scale) => 20 + 32 + S(18, scale) + S(50, scale);

    /// <summary>整卡高度（像素）：面板布局、卡片 Measure 共用这一份口径。</summary>
    public static double Height(PostCardViewModel vm, double width, double scale)
    {
        if (vm.IsCompact) return Math.Ceiling(CompactHeight(scale)) + 1;
        var inner = Math.Max(50, width - 32);
        double h = HeaderHeight(vm.HasFlair, scale, TitleSlotHeight(vm, width, scale));
        if (vm.ShowImagePager) h += MediaTop + inner / ImageAspect;
        else if (vm.IsVideo) h += MediaTop + VideoH;
        if (vm.HasDisplayBody) h += BodySlotHeightCached(vm, inner, scale);
        if (vm.HasCrosspost) h += QuoteHeight(scale);
        if (vm.HasVideoEmbeds) h += EmbedGap + vm.VideoEmbeds.Count * (inner * 9.0 / 16.0 + EmbedGap);
        if (vm.HasMusicEmbeds) h += EmbedGap + vm.MusicEmbeds.Count * (S(MusicH, scale) + EmbedGap);
        if (vm.HasDocCards) h += EmbedGap + vm.DocCards.Count * (S(DocH, scale) + EmbedGap);
        // +2：各子控件按 1px 布局取整后相加可能比理论值多 1~2px，留出余量避免裁掉分隔线
        return Math.Ceiling(h + ActionH + DividerH) + 2;
    }

    /// <summary>正文槽高缓存：面板每拍对全部条目问高度，估算只在
    /// (正文块引用,预算,宽度,字号) 变化时重算。</summary>
    private static double BodySlotHeightCached(PostCardViewModel vm, double inner, double scale)
    {
        var budget = vm.PreviewBodyLines;
        var cache = vm.BodySlotCache;
        if (cache is { } c && ReferenceEquals(c.Blocks, vm.BlocksForMetrics)
            && c.Budget == budget && Math.Abs(c.Inner - inner) < 0.5
            && Math.Abs(c.Scale - scale) < 0.001)
            return c.Height;
        var h = BodySlotHeight(vm.BlocksForMetrics, vm.DisplayBody, budget, inner, scale);
        vm.BodySlotCache = (vm.BlocksForMetrics, budget, inner, scale, h);
        return h;
    }
}
