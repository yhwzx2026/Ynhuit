using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Rendering;
using Ynhuit.Platform;
using Ynhuit.Services.Perf;

namespace Ynhuit.Controls;

/// <summary>自绘展示区数据快照：绑定前在模型层算好，控件只读。
/// Blocks 为正文预览 runs 快照（正式信息流）；BodyPreview 为 A/B 原型纯文本兜底。</summary>
public sealed record DrawnPostSnapshot(
    string Header, string Age, string Initial, IBrush IconBrush,
    string Title, string? Flair, IBrush? FlairBrush, IBrush? FlairForeground,
    string BodyPreview, string ScoreText, string CommentText,
    IReadOnlyList<SnapshotBlock>? Blocks = null, bool AuthorIsBot = false,
    int TitleLines = CardMetrics.TitleLines, int BodyLines = 6,
    // 频道行右侧交互岛预留宽：菜单48+翻译40=88；有订阅胶囊时再加胶囊位（见 PostCardViewModel）
    double HeaderReserve = 88);

/// <summary>Channel=频道行（头像+频道名+时间）、Title=标题+标识、Body=正文预览：
/// 三区拆开各自按压弹簧反馈（2026-12-31），高度之和与原 Header 模式逐像素相同，
/// 不动 CardMetrics 定版卡高。Full/Header 保留给 A/B 原型页。</summary>
public enum DrawnDisplayMode { Full, Header, Body, Channel, Title }

/// <summary>自绘展示区调色板：UI 线程从主题资源解析一次，TextLayout 后台预建时带上。</summary>
internal readonly record struct DrawnPalette(
    IBrush Primary, IBrush Secondary, IBrush Divider, IBrush Link, IBrush Brand, IBrush Bg);

/// <summary>一张自绘展示区的全部 TextLayout + 定版高度。可在后台线程 Build，UI 线程只读/绘制。
/// 换绑时整份替换（Dispose 旧的一份），不逐个字段改。</summary>
internal sealed class DrawnLayout : IDisposable
{
    public const double Pad = 16, HeaderH = 28, FooterH = 22, BodyMaxH = 132;

    public TextLayout? Header, Initial, Title, Flair, Body, Footer;
    public List<(TextLayout Layout, SnapshotBlockKind Kind)>? Blocks;
    public double Height;
    public double FlairPillH, TitleSlotH;
    public bool Truncated;
    public DrawnPalette Palette;

    public void Dispose()
    {
        Header?.Dispose(); Initial?.Dispose(); Title?.Dispose(); Flair?.Dispose(); Body?.Dispose(); Footer?.Dispose();
        Header = Initial = Title = Flair = Body = Footer = null;
        if (Blocks is not null)
        {
            foreach (var (layout, _) in Blocks) layout.Dispose();
            Blocks = null;
        }
    }

    /// <summary>纯 TextLayout 构建（无控件/资源依赖）：UI 线程现建与后台预热共用同一份代码。</summary>
    public static DrawnLayout Build(DrawnPostSnapshot item, DrawnDisplayMode mode, double width, double scale, DrawnPalette palette)
    {
        var result = new DrawnLayout { Palette = palette };
        double S(double v) => Math.Round(v * scale, 1);
        var inner = Math.Max(50, width - Pad * 2);

        if (mode == DrawnDisplayMode.Body)
        {
            result.Blocks = new List<(TextLayout, SnapshotBlockKind)>();
            var bodyLines = Math.Max(0, item.BodyLines);
            // 实际槽高按内容算（预算封顶），与面板 CardMetrics.Height 同一份口径，
            // 短正文不再留整段空白；预算仍决定 BuildBlocks 截断行数。
            result.Height = CardMetrics.BodySlotHeight(item.Blocks, item.BodyPreview, bodyLines, inner, scale);
            result.Truncated = bodyLines > 0 && BuildBlocks(result, item, inner, S, bodyLines);
            return result;
        }

        if (mode == DrawnDisplayMode.Channel)
        {
            // 频道行：顶距12+头像行28+间隔6=HeaderFixed，与原 Header 头部段逐像素相同；
            // 右侧留订阅胶囊(有则)+翻译按钮+菜单岛位，频道名不挤岛。
            result.Header = Make(item.Header + "  " + item.Age + (item.AuthorIsBot ? "  AI" : ""),
                S(14), FontWeight.Normal, palette.Secondary, Math.Max(40, inner - 36 - item.HeaderReserve), S(20), noWrap: true);
            result.Initial = Make(item.Initial, S(13), FontWeight.Bold, Brushes.Black, 28, S(20), noWrap: true);
            result.Height = CardMetrics.HeaderFixed;
            return result;
        }
        if (mode == DrawnDisplayMode.Title)
        {
            // 标题段：实际 1~2 行槽位（短标题不留整行空白）+标识 1 行；
            // 行数从已建 TextLayout 量，与 CardMetrics.TitleSlotHeight 实测一致。
            var tLines = Math.Max(1, item.TitleLines);
            var tLineH = S(CardMetrics.TitleLineH);
            result.Title = Make(item.Title, S(17), FontWeight.Bold, palette.Primary, inner, tLines * tLineH,
                lineHeight: tLineH, maxLines: tLines);
            var tH = Math.Clamp((int)Math.Ceiling(result.Title.Height / tLineH - 0.001), 1, tLines) * tLineH;
            result.TitleSlotH = tH;
            result.Flair = item.Flair is { Length: > 0 }
                ? Make(item.Flair, S(13), FontWeight.Normal, item.FlairForeground ?? Brushes.White, inner - 16, S(18),
                    lineHeight: S(18), maxLines: 1)
                : null;
            result.FlairPillH = S(CardMetrics.FlairPillH);
            result.Height = tH + (result.Flair is null ? 0
                : CardMetrics.FlairGapTop + result.FlairPillH + CardMetrics.FlairGapBottom);
            return result;
        }

        // Header / Full：右侧留订阅胶囊(有则)+翻译按钮+菜单岛位，头部文字不挤岛。
        // 标题实际 1~2 行槽位（同 Title 模式口径）；标识固定 1 行。
        var titleLines = Math.Max(1, item.TitleLines);
        var titleLineH = S(CardMetrics.TitleLineH);
        var headerW = mode == DrawnDisplayMode.Header ? inner - 36 - item.HeaderReserve : inner - 36;
        result.Header = Make(item.Header + "  " + item.Age + (item.AuthorIsBot ? "  AI" : ""),
            S(14), FontWeight.Normal, palette.Secondary, Math.Max(40, headerW), S(20), noWrap: true);
        result.Initial = Make(item.Initial, S(13), FontWeight.Bold, Brushes.Black, 28, S(20), noWrap: true);
        result.Title = Make(item.Title, S(17), FontWeight.Bold, palette.Primary, inner, titleLines * titleLineH,
            lineHeight: titleLineH, maxLines: titleLines);
        var titleH = Math.Clamp((int)Math.Ceiling(result.Title.Height / titleLineH - 0.001), 1, titleLines) * titleLineH;
        result.TitleSlotH = titleH;
        result.Flair = item.Flair is { Length: > 0 }
            ? Make(item.Flair, S(13), FontWeight.Normal, item.FlairForeground ?? Brushes.White, inner - 16, S(18),
                lineHeight: S(18), maxLines: 1)
            : null;
        result.FlairPillH = S(CardMetrics.FlairPillH);
        var height = CardMetrics.HeaderFixed + titleH
            + (result.Flair is null ? 0 : CardMetrics.FlairGapTop + result.FlairPillH + CardMetrics.FlairGapBottom);
        if (mode == DrawnDisplayMode.Full)
        {
            result.Body = item.BodyPreview.Length > 0
                ? Make(item.BodyPreview, S(15), FontWeight.Normal, palette.Secondary, inner, S(21) * 6, lineHeight: S(21))
                : null;
            result.Footer = Make("↑ " + item.ScoreText + "    评论 " + item.CommentText,
                S(13), FontWeight.Normal, palette.Secondary, inner, S(20), noWrap: true);
            height += (result.Body is null ? 0 : 10 + result.Body.Height) + 10 + FooterH + 12 + 1;
        }
        result.Height = height;
        return result;
    }

    /// <summary>按逻辑行预算排正文块：标题按字号权重折算行数（H1=4/H2=3/H3=2/H4+=1，单块最高 4 行），
    /// 正文块按实际折行数；返回是否还有没展示完的内容（用于底部渐隐）。</summary>
    private static bool BuildBlocks(DrawnLayout result, DrawnPostSnapshot item, double inner, Func<double, double> S, int budgetLines)
    {
        var blocks = item.Blocks;
        if (blocks is null || blocks.Count == 0)
        {
            if (item.BodyPreview.Length == 0) return false;
            result.Body = Make(item.BodyPreview, S(15), FontWeight.Normal, result.Palette.Secondary, inner,
                budgetLines * S(CardMetrics.BodyLineH), lineHeight: S(CardMetrics.BodyLineH), maxLines: budgetLines);
            return false;
        }
        var bodyLineH = S(CardMetrics.BodyLineH);
        var used = 0;
        var truncated = false;
        for (var bi = 0; bi < blocks.Count; bi++)
        {
            var block = blocks[bi];
            var remaining = budgetLines - used;
            if (remaining <= 0) { truncated = true; break; }
            var heading = block.Kind == SnapshotBlockKind.Heading;
            var size = heading ? HeadingSize(block.Level, S) : S(15);
            var lineH = heading ? HeadingLineH(block.Level, S) : bodyLineH;
            var weight = heading ? HeadingWeight(block.Level) : 1;
            var indent = block.Kind == SnapshotBlockKind.Quote ? 14 : block.Kind == SnapshotBlockKind.ListItem ? 16 : 0;
            var maxH = remaining * bodyLineH;
            var layout = MakeRuns(result.Palette, block, size, lineH, inner - indent, maxH, remaining);
            var actualLines = Math.Max(1, (int)Math.Ceiling(layout.Height / lineH - 0.001));
            var cost = heading ? Math.Min(4, weight * actualLines) : actualLines;
            if (cost > remaining) { cost = remaining; truncated = true; }
            result.Blocks!.Add((layout, block.Kind));
            used += cost;
            if (cost >= remaining)
            {
                if (bi < blocks.Count - 1 || layout.Height >= maxH - 0.5) truncated = true;
                break;
            }
        }
        return truncated;
    }

    private static double HeadingSize(int level, Func<double, double> S) => level switch
    {
        <= 1 => S(21), 2 => S(19), 3 => S(17), _ => S(15),
    };

    private static double HeadingLineH(int level, Func<double, double> S) => level switch
    {
        <= 1 => S(28), 2 => S(26), 3 => S(24), _ => S(CardMetrics.BodyLineH),
    };

    private static int HeadingWeight(int level) => level switch
    {
        <= 1 => 4, 2 => 3, 3 => 2, _ => 1,
    };

    private static TextLayout MakeRuns(DrawnPalette palette, SnapshotBlock block, double size, double lineHeight,
        double maxWidth, double maxHeight, int maxLines)
    {
        var prefix = block.Kind == SnapshotBlockKind.ListItem ? "• " : "";
        var text = prefix;
        var spans = new List<Avalonia.Utilities.ValueSpan<TextRunProperties>>();
        foreach (var run in block.Runs)
        {
            var start = text.Length;
            text += run.Text;
            var weight = run.Kind is SnapshotRunKind.Bold or SnapshotRunKind.BoldItalic
                || block.Kind == SnapshotBlockKind.Heading ? FontWeight.Bold : FontWeight.Normal;
            var style = run.Kind is SnapshotRunKind.Italic or SnapshotRunKind.BoldItalic
                ? FontStyle.Italic : FontStyle.Normal;
            var brush = run.Kind == SnapshotRunKind.Link ? palette.Link
                : block.Kind == SnapshotBlockKind.Heading ? palette.Primary : palette.Secondary;
            var props = new GenericTextRunProperties(
                new Typeface(FontFamily.Default, style, weight), size,
                run.Kind == SnapshotRunKind.Strike
                    ? new TextDecorationCollection { new TextDecoration { Location = TextDecorationLocation.Strikethrough } }
                    : null, brush);
            spans.Add(new Avalonia.Utilities.ValueSpan<TextRunProperties>(start, run.Text.Length, props));
        }
        if (text.Length == 0) text = " ";
        return new TextLayout(text, new Typeface(FontFamily.Default), size, palette.Secondary,
            TextAlignment.Left, TextWrapping.Wrap, TextTrimming.CharacterEllipsis,
            maxWidth: maxWidth, maxHeight: maxHeight, lineHeight: lineHeight,
            maxLines: maxLines, textStyleOverrides: spans);
    }

    private static TextLayout Make(string text, double size, FontWeight weight, IBrush brush,
        double maxWidth, double maxHeight, bool noWrap = false, double lineHeight = 0, int maxLines = 0) =>
        new(text, new Typeface(FontFamily.Default, FontStyle.Normal, weight), size, brush,
            TextAlignment.Left, noWrap ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextTrimming.CharacterEllipsis, maxWidth: maxWidth, maxHeight: maxHeight,
            lineHeight: lineHeight, maxLines: maxLines);
}

/// <summary>后台预热键：同一快照 + 模式 + 宽度 + 字号系数 + 主题才算命中。</summary>
internal readonly struct DrawnPrebuildKey : IEquatable<DrawnPrebuildKey>
{
    private readonly DrawnPostSnapshot _item;
    private readonly DrawnDisplayMode _mode;
    private readonly double _width;
    private readonly double _scale;
    private readonly object? _theme;

    public DrawnPrebuildKey(DrawnPostSnapshot item, DrawnDisplayMode mode, double width, double scale, object? theme)
    {
        _item = item; _mode = mode;
        _width = Math.Round(width * 2) / 2;
        _scale = Math.Round(scale, 3);
        _theme = theme;
    }

    public bool Equals(DrawnPrebuildKey other) =>
        ReferenceEquals(_item, other._item) && _mode == other._mode
        && _width == other._width && _scale == other._scale && Equals(_theme, other._theme);

    public override bool Equals(object? obj) => obj is DrawnPrebuildKey k && Equals(k);
    public override int GetHashCode() =>
        HashCode.Combine(RuntimeHelpers.GetHashCode(_item), (int)_mode, _width, _scale, _theme);
}

/// <summary>TextLayout 后台预热池（2026-12-30）：数据到达/上一张卡绑定时后台线程把
/// 下一两张卡的自绘 TextLayout 建好；卡片滑入 Measure 时按 key 直接取用，不在滑动帧里塑形。
/// 实测（Avalonia 12 / .NET 10 无头）：4 线程并发建 TextLayout 无异常，单次约 0.4ms；
/// 真机若线程亲和不允许会抛异常，catch 后回落 UI 线程现建，行为不变。</summary>
internal static class DrawnPrebuild
{
    private const int MaxReady = 24;
    private static readonly object Gate = new();
    private static readonly Dictionary<DrawnPrebuildKey, DrawnLayout> Ready = new();
    private static readonly HashSet<DrawnPrebuildKey> Inflight = new();
    private static readonly Queue<DrawnPrebuildKey> Order = new();

    public static void Schedule(DrawnPrebuildKey key, DrawnPostSnapshot item, DrawnDisplayMode mode,
        double width, double scale, DrawnPalette palette)
    {
        lock (Gate)
        {
            if (Ready.ContainsKey(key) || !Inflight.Add(key)) return;
        }
        Task.Run(() =>
        {
            DrawnLayout? layout = null;
            try { layout = DrawnLayout.Build(item, mode, width, scale, palette); }
            catch { /* 后台建失败：下次 UI 线程现建兜底 */ }
            lock (Gate)
            {
                Inflight.Remove(key);
                if (layout is null) return;
                if (Ready.ContainsKey(key)) { layout.Dispose(); return; }
                Ready[key] = layout;
                Order.Enqueue(key);
                while (Order.Count > MaxReady)
                {
                    var old = Order.Dequeue();
                    if (Ready.Remove(old, out var dead)) dead.Dispose();
                }
            }
        });
    }

    public static DrawnLayout? Take(DrawnPrebuildKey key)
    {
        lock (Gate)
        {
            return Ready.Remove(key, out var layout) ? layout : null;
        }
    }
}

/// <summary>
/// 展示区自绘（Telegram 机制独立实现，正式信息流）：头部/标题/标识（Header 模式）、
/// 正文预览 runs（Body 模式）各收进一个 Control，零子控件；媒体/投票/分享/菜单/
/// 头像图保留真控件交互岛。TextLayout 按 (快照, 宽度, 主题, 字号档) 缓存，
/// 并可由相邻卡片在后台线程预热（DrawnPrebuild），Measure 只取现成布局、Render 只贴图。
/// </summary>
public sealed class DrawnPostDisplay : Control, ICustomHitTest
{
    public static readonly StyledProperty<DrawnPostSnapshot?> ItemProperty =
        AvaloniaProperty.Register<DrawnPostDisplay, DrawnPostSnapshot?>(nameof(Item));
    public static readonly StyledProperty<DrawnDisplayMode> ModeProperty =
        AvaloniaProperty.Register<DrawnPostDisplay, DrawnDisplayMode>(nameof(Mode));

    /// <summary>频道段按压弹簧进度 0~1（Channel 模式专用）：头像圆+首字+频道名
    /// 同一段一起缩放，叠加的头像图岛由 PostCardView 按同一进度同步变换
    /// （2026-12-31 用户最新规格「频道头像什么的也按旧的那个搞」；旧版头部
    /// 在真 Button 里，头像本就在 BreathFeedback 范围内）。</summary>
    public static readonly StyledProperty<double> ChannelPressLevelProperty =
        AvaloniaProperty.Register<DrawnPostDisplay, double>(nameof(ChannelPressLevel));

    static DrawnPostDisplay()
    {
        AffectsMeasure<DrawnPostDisplay>(ItemProperty, ModeProperty);
        AffectsRender<DrawnPostDisplay>(ItemProperty, ModeProperty, ChannelPressLevelProperty);
    }

    public DrawnPostSnapshot? Item { get => GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    public DrawnDisplayMode Mode { get => GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public double ChannelPressLevel { get => GetValue(ChannelPressLevelProperty); set => SetValue(ChannelPressLevelProperty, value); }

    private Motion.Spring? _channelSpring;

    /// <summary>频道段当前缩放系数（按满 0.96，回弹过冲钳制同旧版）：
    /// Render 的头像圆/首字/频道名与 PostCardView 的头像图岛共用这一个数，
    /// 保证同段同变换、不脱节。</summary>
    public double ChannelPressScale => 1 - 0.04 * Math.Max(ChannelPressLevel, -0.35);

    /// <summary>频道段弹簧（参数同 BreathFeedback：Press Snappy 520/38 初速 9、
    /// Release 320/22 回弹、缩放 0.96）；整控件不缩，Render 只变换
    /// 头像圆+首字+频道名这一段（锚点=头像中心，头像原地缩、频道名随段收）。</summary>
    public void SimulateChannelPress(bool pressed)
    {
        _channelSpring ??= new Motion.Spring(this, ChannelPressLevelProperty, BreathFeedback.PressSpring)
            { RestDelta = 0.002, RestVelocity = 0.02 };
        if (pressed)
        {
            _channelSpring.Config = BreathFeedback.PressSpring;
            _channelSpring.AnimateTo(1, Math.Max(_channelSpring.Velocity, BreathFeedback.PressKick));
        }
        else
        {
            _channelSpring.Config = BreathFeedback.ReleaseSpring;
            _channelSpring.AnimateTo(0);
        }
    }

    /// <summary>回收重绑时立即清零频道段缩放（停弹簧、进度归 0），
    /// 不让上一张卡的残留缩放/回弹带到下一张卡上。</summary>
    public void ResetChannelPress()
    {
        _channelSpring?.Snap(0);
        if (ChannelPressLevel != 0) ChannelPressLevel = 0;
    }

    private DrawnPostSnapshot? _laidItem;
    private DrawnDisplayMode _laidMode;
    private double _laidWidth = -1, _laidScale = -1, _height;
    private object? _themeKey;
    private DrawnLayout? _layout;

    // 最近一次实际布局的宽度/调色板/主题：给尚未布局的卡片（如紧凑卡）预热用
    private static double _lastWidth;
    private static DrawnPalette? _lastPalette;
    private static object? _lastTheme;

    public DrawnPostDisplay()
    {
        ClipToBounds = true;
    }

    /// <summary>整块可点：自绘控件没有 Background，默认命中测试只认画过字形的区域，
    /// 正文只有一行时点下半块空白会穿透到外层（收不到 Tapped、也没有按压反馈）。</summary>
    public bool HitTest(Point point) =>
        point.X >= 0 && point.Y >= 0 && point.X <= Bounds.Width && point.Y <= Bounds.Height;

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsInfinity(availableSize.Width) ? 412 : availableSize.Width;
        using (Ynhuit.Services.Perf.StallProbe.Enter("drawn.layout"))
            EnsureLayout(w);
        return new Size(w, _height);
    }

    /// <summary>后台预热：按本控件当前模式/宽度/字号/主题，为 snapshot 预建 TextLayout。
    /// 仅由 UI 线程调用（读主题资源、读 FontScale）；实际塑形在后台线程。</summary>
    public void Warm(DrawnPostSnapshot? snapshot)
    {
        if (snapshot is null) return;
        var width = _laidWidth > 0 ? _laidWidth : _lastWidth;
        if (width <= 0) return;
        var theme = _laidWidth > 0 ? _themeKey : _lastTheme;
        DrawnPalette? palette = _laidWidth > 0 ? ResolvePalette() : _lastPalette;
        if (palette is not { } p) return;
        var scale = _laidScale > 0 ? _laidScale : FontScale.Scale;
        var key = new DrawnPrebuildKey(snapshot, Mode, width, scale, theme);
        DrawnPrebuild.Schedule(key, snapshot, Mode, width, scale, p);
    }

    private void EnsureLayout(double width)
    {
        var item = Item;
        if (item is null) { _height = 0; return; }
        var theme = ActualThemeVariant;
        var scale = FontScale.Scale;
        if (ReferenceEquals(_laidItem, item) && _laidMode == Mode
            && Math.Abs(_laidWidth - width) < 0.5 && Math.Abs(_laidScale - scale) < 0.001
            && Equals(_themeKey, theme)) return;
        _laidItem = item; _laidMode = Mode; _laidWidth = width; _laidScale = scale; _themeKey = theme;
        var palette = ResolvePalette();
        _lastWidth = width; _lastPalette = palette; _lastTheme = theme;
        DisposeLayouts();
        var key = new DrawnPrebuildKey(item, Mode, width, scale, theme);
        var pre = DrawnPrebuild.Take(key);
        if (pre is not null)
        {
            Ynhuit.Services.Perf.StallProbe.Count("drawn.hit");
            _layout = pre;
        }
        else
        {
            Ynhuit.Services.Perf.StallProbe.Count("drawn.miss");
            using (Ynhuit.Services.Perf.StallProbe.Enter("drawn.build"))
                _layout = DrawnLayout.Build(item, Mode, width, scale, palette);
        }
        _height = _layout.Height;
    }

    private DrawnPalette ResolvePalette() => new(
        Res("Dx.Brush.TextPrimary", Brushes.White),
        Res("Dx.Brush.TextSecondary", Brushes.Gray),
        Res("Dx.Brush.Divider", Brushes.Gray),
        Res("Dx.Brush.Link", Brushes.DeepSkyBlue),
        Res("Dx.Brush.Brand", Brushes.Green),
        Res("Dx.Brush.Background", Brushes.Transparent));

    private IBrush Res(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var r) && r is IBrush b ? b : fallback;

    private void DisposeLayouts()
    {
        _layout?.Dispose();
        _layout = null;
    }

    public override void Render(DrawingContext context)
    {
        var item = Item;
        if (item is null || Bounds.Width <= 0) return;
        using var _probe = Ynhuit.Services.Perf.StallProbe.Enter("drawn.render");
        EnsureLayout(Bounds.Width);
        var layout = _layout;
        if (layout is null) return;
        if (Mode == DrawnDisplayMode.Body) { RenderBody(context, layout); return; }
        if (Mode == DrawnDisplayMode.Channel)
        {
            // 头像圆+首字+频道名同一段：绕头像中心一起弹簧缩放 0.96
            // （头像原地缩不跳位，频道名随段向头像收；头像图岛在 PostCardView
            // 按 ChannelPressScale 同步变换，锚点同为头像中心）。
            var k = ChannelPressScale;
            var anchorX = DrawnLayout.Pad + DrawnLayout.HeaderH / 2;
            var anchorY = 12 + DrawnLayout.HeaderH / 2;
            using var _seg = Math.Abs(k - 1) < 0.0005
                ? default(DrawingContext.PushedState)
                : context.PushTransform(
                    Matrix.CreateTranslation(-anchorX, -anchorY)
                    * Matrix.CreateScale(k, k)
                    * Matrix.CreateTranslation(anchorX, anchorY));
            context.DrawEllipse(item.IconBrush, null, new Rect(DrawnLayout.Pad, 12, DrawnLayout.HeaderH, DrawnLayout.HeaderH));
            if (layout.Initial is not null)
                layout.Initial.Draw(context, new Point(DrawnLayout.Pad + (DrawnLayout.HeaderH - layout.Initial.Width) / 2,
                    12 + (DrawnLayout.HeaderH - layout.Initial.Height) / 2));
            if (layout.Header is not null)
                layout.Header.Draw(context, new Point(DrawnLayout.Pad + 36,
                    12 + (DrawnLayout.HeaderH - layout.Header.Height) / 2));
            return;
        }
        if (Mode == DrawnDisplayMode.Title)
        {
            var ty = 0.0;
            layout.Title?.Draw(context, new Point(DrawnLayout.Pad, ty));
            ty += layout.TitleSlotH;
            if (layout.Flair is not null)
            {
                ty += CardMetrics.FlairGapTop;
                var pill = new Rect(DrawnLayout.Pad, ty, Math.Min(layout.Flair.Width + 16, Bounds.Width - DrawnLayout.Pad * 2), layout.FlairPillH);
                context.DrawRectangle(item.FlairBrush ?? layout.Palette.Divider, null, pill, 11, 11);
                layout.Flair.Draw(context, new Point(DrawnLayout.Pad + 8, ty + (layout.FlairPillH - layout.Flair.Height) / 2));
            }
            return;
        }
        var y = 12.0;
        context.DrawEllipse(item.IconBrush, null, new Rect(DrawnLayout.Pad, y, DrawnLayout.HeaderH, DrawnLayout.HeaderH));
        if (layout.Initial is not null)
            layout.Initial.Draw(context, new Point(DrawnLayout.Pad + (DrawnLayout.HeaderH - layout.Initial.Width) / 2, y + (DrawnLayout.HeaderH - layout.Initial.Height) / 2));
        layout.Header?.Draw(context, new Point(DrawnLayout.Pad + 36, y + (DrawnLayout.HeaderH - (layout.Header?.Height ?? 0)) / 2));
        y += DrawnLayout.HeaderH + 6;
        layout.Title?.Draw(context, new Point(DrawnLayout.Pad, y));
        y += layout.TitleSlotH;
        if (layout.Flair is not null)
        {
            y += CardMetrics.FlairGapTop;
            var pill = new Rect(DrawnLayout.Pad, y, Math.Min(layout.Flair.Width + 16, Bounds.Width - DrawnLayout.Pad * 2), layout.FlairPillH);
            context.DrawRectangle(item.FlairBrush ?? layout.Palette.Divider, null, pill, 11, 11);
            layout.Flair.Draw(context, new Point(DrawnLayout.Pad + 8, y + (layout.FlairPillH - layout.Flair.Height) / 2));
            y += layout.FlairPillH + CardMetrics.FlairGapBottom;
        }
        if (Mode != DrawnDisplayMode.Full) return;
        if (layout.Body is not null) { y += 10; layout.Body.Draw(context, new Point(DrawnLayout.Pad, y)); y += layout.Body.Height; }
        y += 10;
        layout.Footer?.Draw(context, new Point(DrawnLayout.Pad, y));
        context.DrawRectangle(layout.Palette.Divider, null, new Rect(0, Bounds.Height - 1, Bounds.Width, 1));
    }

    private void RenderBody(DrawingContext context, DrawnLayout layout)
    {
        var y = 10.0;
        var clipBottom = Bounds.Height;
        if (layout.Blocks is null || layout.Blocks.Count == 0) { layout.Body?.Draw(context, new Point(DrawnLayout.Pad, y)); return; }
        foreach (var (blockLayout, kind) in layout.Blocks)
        {
            if (y >= clipBottom) break;
            var indent = kind == SnapshotBlockKind.Quote ? 14 : kind == SnapshotBlockKind.ListItem ? 0 : 0;
            if (kind == SnapshotBlockKind.Quote)
                context.DrawRectangle(layout.Palette.Brand, null, new Rect(DrawnLayout.Pad, y + 2, 3, Math.Max(0, blockLayout.Height - 4)), 1.5, 1.5);
            blockLayout.Draw(context, new Point(DrawnLayout.Pad + indent, y));
            y += blockLayout.Height + CardMetrics.BodyBlockGap;
        }
        // 超高裁切渐隐：底部 30% 叠背景色渐变（同 MarkdownView 预览口径）。
        // 注意渐变起点必须用「背景色 + alpha=0」，不能用 Colors.Transparent（透明白）——
        // Skia 渐变按非预乘插值，深色主题下会从透明白渐变到深色，糊出一大片灰白。
        if (layout.Truncated && layout.Palette.Bg is ISolidColorBrush { Color: var bg } && bg.A > 0)
        {
            var slotH = Math.Max(0, Bounds.Height - CardMetrics.BodyTop);
            var fadeH = slotH * 0.3;
            if (fadeH > 0)
            {
                var brush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(0, bg.R, bg.G, bg.B), 0),
                        new GradientStop(bg, 1),
                    },
                };
                context.DrawRectangle(brush, null, new Rect(0, Bounds.Height - fadeH, Bounds.Width, fadeH));
            }
        }
    }
}
