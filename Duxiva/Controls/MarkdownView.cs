// 轻量 Markdown 渲染（云湖 contentType=2 的帖子正文与评论用）。
// Duxiva 原来只有发帖侧往正文插 Markdown 标记（粗体/斜体/链接），没有任何渲染控件，
// 云湖侧 contentType 又被映射层直接丢掉，所以 Markdown 帖子一直原样露出标记。
// 不引入 Markdig 这类第三方库（包体积与离线还原风险），只实现论坛正文常用的子集：
// 标题、段落、粗体、斜体、删除线、行内代码、代码块（``` / ~~~，语言高亮、横向滚动、复制、长块折叠）、
// 链接、引用（可嵌套，内部任意块）、列表（缩进续行可含代码块等）、分隔线、图片、表格。
// 链接解析按 CommonMark 的要点：URL 里括号要平衡（维基百科式链接）、支持 [t](url "title")、
// 链接文本可嵌套方括号；裸 URL 同样括号平衡并去掉尾部中英文标点；支持 <url> 自动链接。
// 解析规则尽量保守：纯文本（无标记）原样显示为段落；`*`/`_` 只有满足左右边界时才算强调，
// 所以 "5*3"、"hello_world" 这类普通文本不会被误渲染；裸 URL 自动成链接。
using System;
using System.Collections.Generic;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Duxiva.Services;

namespace Duxiva.Controls;

public class MarkdownView : StackPanel
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Text));

    /// <summary>false = 纯文本模式（contentType=1 的帖子）：不解析标记，原样显示。</summary>
    public static readonly StyledProperty<bool> IsMarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, bool>(nameof(IsMarkdown), true);

    public static readonly StyledProperty<double> FontSizeProperty =
        AvaloniaProperty.Register<MarkdownView, double>(nameof(FontSize), 15);

    public static readonly StyledProperty<double> LineHeightProperty =
        AvaloniaProperty.Register<MarkdownView, double>(nameof(LineHeight), 0);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<MarkdownView, IBrush?>(nameof(Foreground));

    /// <summary>信息流卡片预览：不渲染图片（交给轮播）、最多 <see cref="PreviewMaxBlocks"/> 块、代码块只露前几行、链接不可点（点击整卡进详情）。</summary>
    public static readonly StyledProperty<bool> IsPreviewProperty =
        AvaloniaProperty.Register<MarkdownView, bool>(nameof(IsPreview));

    /// <summary>详情页：点正文里的图片执行此命令，参数为图片地址（详情页据此打开全屏查看器）。为空时图片不可点。</summary>
    public static readonly StyledProperty<System.Windows.Input.ICommand?> ImageTapCommandProperty =
        AvaloniaProperty.Register<MarkdownView, System.Windows.Input.ICommand?>(nameof(ImageTapCommand));
    public System.Windows.Input.ICommand? ImageTapCommand { get => GetValue(ImageTapCommandProperty); set => SetValue(ImageTapCommandProperty, value); }

    public const int PreviewMaxBlocks = 4, PreviewCodeLines = 6, CollapseCodeLines = 15, MaxQuoteDepth = 6;

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public bool IsPreview { get => GetValue(IsPreviewProperty); set => SetValue(IsPreviewProperty, value); }
    public bool IsMarkdown { get => GetValue(IsMarkdownProperty); set => SetValue(IsMarkdownProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public double LineHeight { get => GetValue(LineHeightProperty); set => SetValue(LineHeightProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    static MarkdownView()
    {
        TextProperty.Changed.AddClassHandler<MarkdownView>((v, _) => v.Rebuild());
        IsMarkdownProperty.Changed.AddClassHandler<MarkdownView>((v, _) => v.Rebuild());
        IsPreviewProperty.Changed.AddClassHandler<MarkdownView>((v, _) => v.Rebuild());
        FontSizeProperty.Changed.AddClassHandler<MarkdownView>((v, _) => v.Rebuild());
        LineHeightProperty.Changed.AddClassHandler<MarkdownView>((v, _) => v.Rebuild());
        ForegroundProperty.Changed.AddClassHandler<MarkdownView>((v, _) => v.Rebuild());
    }

    public MarkdownView()
    {
        Spacing = 8;
    }

    /// <summary>预览模式的最大高度：超出时裁切，底部 30% 渐隐（只在真的被截断时加遮罩，短文本不受影响）。</summary>
    public const double PreviewMaxHeight = 132;

    // 注意：渐隐遮罩必须是每个 MarkdownView 自己在 UI 线程上建的实例 Brush，不能是 static 共享的。
    // 之前它是 static readonly，YunhuMappers.ToPost 在后台线程调 MarkdownView.ExtractImageUrls 时会先触发
    // 静态构造，FadeMask 就被建在后台线程上；渲染线程读 Brush.Transform 时 VerifyAccess 抛
    // InvalidOperationException（"The calling thread cannot access this object"），进程直接闪退。
    // Mock 数据不走 ToPost，静态构造发生在 UI 线程，所以桌面 Mock 探针一直没崩；真云湖数据必崩。
    private readonly IBrush _fadeMask = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Colors.Black, 0.7), new GradientStop(Colors.Transparent, 1.0) },
    };

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        if (!IsPreview)
        {
            if (OpacityMask is not null) OpacityMask = null;
            return size;
        }
        ClipToBounds = true;
        var clipped = size.Height > PreviewMaxHeight;
        var mask = clipped ? _fadeMask : null;
        if (!ReferenceEquals(OpacityMask, mask)) OpacityMask = mask;
        return clipped ? size.WithHeight(PreviewMaxHeight) : size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!IsPreview) return base.ArrangeOverride(finalSize);
        // 子块按自己的完整高度排，超出部分由 ClipToBounds 裁掉
        var y = 0.0;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            var h = child.DesiredSize.Height;
            child.Arrange(new Rect(0, y, finalSize.Width, h));
            y += h + Spacing;
        }
        return finalSize;
    }

    // ---- 主题资源（找不到时用 Duxiva 深色默认值） ----
    private static IBrush Brush(string key, string fallback)
    {
        if (Application.Current is not null && Application.Current.TryFindResource(key, out var r) && r is IBrush b) return b;
        return new SolidColorBrush(Color.Parse(fallback));
    }

    private static FontFamily BodyFont
    {
        get
        {
            if (Application.Current is not null && Application.Current.TryFindResource("Dx.Font.BodyText", out var r) && r is FontFamily f) return f;
            return new FontFamily("fonts:Duxiva#Noto Sans SC, fonts:Duxiva#Noto Color Emoji, Noto Color Emoji, Segoe UI Emoji, Apple Color Emoji");
        }
    }

    private static FontFamily MonoFont
    {
        get
        {
            if (Application.Current is not null && Application.Current.TryFindResource("Dx.Font.Mono", out var r) && r is FontFamily f) return f;
            return new FontFamily("monospace");
        }
    }

    private IBrush TextBrush => Foreground ?? Brush("Dx.Brush.TextPrimary", "#E5EBEE");
    private IBrush SecondaryBrush => Brush("Dx.Brush.TextSecondary", "#8BA2AD");
    private IBrush DividerBrush => Brush("Dx.Brush.Divider", "#2A3236");
    private IBrush RaisedBrush => Brush("Dx.Brush.SurfaceRaised", "#20272B");
    private IBrush LinkBrush => Brush("Dx.Brush.Link", "#6CB6FF");
    private IBrush BrandBrush => Brush("Dx.Brush.Brand", "#22D36B");
    private double BodyLineHeight => LineHeight > 0 ? LineHeight : FontSize * 1.45;

    private TextBlock BodyTextBlock(string text, double size, FontWeight weight, IBrush? fg = null, double? lineHeight = null)
    {
        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = size,
            FontWeight = weight,
            FontFamily = BodyFont,
            Foreground = fg ?? TextBrush,
        };
        if ((lineHeight ?? BodyLineHeight) > 0) tb.LineHeight = lineHeight ?? BodyLineHeight;
        AppendInlines(tb.Inlines!, text);
        return tb;
    }

    /// <summary>渲染兜底：解析 / 布局抛异常时退化为纯文本，绝不让一张坏帖子崩掉整个进程。</summary>
    private void Rebuild()
    {
        try { RebuildCore(); }
        catch (Exception)
        {
            try
            {
                Children.Clear();
                // 不走 BodyTextBlock / AppendInlines（解析本身可能就是抛错点），直接放原文
                Children.Add(new TextBlock
                {
                    Text = Text ?? "",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = FontSize,
                    FontFamily = BodyFont,
                    Foreground = TextBrush,
                });
            }
            catch { Children.Clear(); }
        }
    }

    private void RebuildCore()
    {
        Children.Clear();
        var text = Text ?? "";
        if (text.Length == 0) return;
        if (!IsMarkdown)
        {
            // 纯文本帖：原样显示，不解析任何行内标记（之前走 BodyTextBlock 会把 **x** 渲染成粗体）
            var tb = BodyTextBlock("", FontSize, FontWeight.Normal);
            tb.Inlines!.Add(new Run(text) { FontFamily = BodyFont });
            if (IsPreview) { tb.MaxLines = 4; tb.TextTrimming = TextTrimming.CharacterEllipsis; }
            Children.Add(tb);
            return;
        }
        var lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        RenderBlocks(lines, Children, 0);
    }

    /// <summary>块级解析（递归）：引用剥掉一层 &gt; 后对内部行再调一次，所以嵌套引用、引用里的列表/代码/标题/表格都能渲染；
    /// 列表项下面缩进的续行（代码块、引用、段落）同样递归渲染进该项。</summary>
    private void RenderBlocks(string[] lines, Avalonia.Controls.Controls target, int depth)
    {
        var i = 0;
        while (i < lines.Length)
        {
            if (IsPreview && depth == 0 && target.Count >= PreviewMaxBlocks) return;
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) { i++; continue; }
            var trimmed = line.TrimStart();
            // 代码块 ``` 或 ~~~（闭合围栏须同字符且不短于开启围栏）
            if (TryFenceOpen(line, out var fch, out var flen, out var info))
            {
                var sb = new StringBuilder();
                i++;
                while (i < lines.Length && !IsFenceClose(lines[i], fch, flen))
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++;
                target.Add(CodeBlock(sb.ToString(), info));
                continue;
            }
            // 标题
            if (TryHeading(trimmed, out var level, out var head)) { target.Add(Heading(head, level)); i++; continue; }
            // 分隔线
            var t = line.Trim();
            if (t is "---" or "***" or "___") { target.Add(new Border { Height = 1, Background = DividerBrush, Margin = new Thickness(0, 4, 0, 4) }); i++; continue; }
            // 引用（可嵌套）
            if (IsQuoteLine(line))
            {
                var inner = new List<string>();
                while (i < lines.Length && IsQuoteLine(lines[i])) { inner.Add(StripQuote(lines[i])); i++; }
                var panel = new StackPanel { Spacing = 6 };
                if (depth + 1 >= MaxQuoteDepth)
                    panel.Children.Add(BodyTextBlock(string.Join("\n", inner), FontSize, FontWeight.Normal, SecondaryBrush));
                else
                    RenderBlocks(inner.ToArray(), panel.Children, depth + 1);
                target.Add(new Border
                {
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    BorderBrush = depth % 2 == 0 ? BrandBrush : DividerBrush,
                    Padding = new Thickness(10, 2, 0, 2),
                    Child = panel,
                });
                continue;
            }
            // 整行图片
            if (TryImage(t, out var alt, out var url)) { AddImage(target, url, alt); i++; continue; }
            // 列表
            if (TryListItem(line, out _, out _, out _, out _))
            {
                while (i < lines.Length && TryListItem(lines[i], out var ind, out var ord, out var num, out var txt))
                {
                    var lead = LeadingSpaces(lines[i]);
                    var contentCol = lead + (ord ? num.Length + 2 : 2);
                    i++;
                    // 续行：缩进 ≥ 项缩进 + 2 且不是新的列表项；中间的空行只有后面还有续行时才算
                    var cont = new List<string>();
                    var j = i;
                    while (j < lines.Length)
                    {
                        var l = lines[j];
                        if (string.IsNullOrWhiteSpace(l)) { cont.Add(""); j++; continue; }
                        if (LeadingSpaces(l) < lead + 2 || TryListItem(l, out _, out _, out _, out _)) break;
                        cont.Add(l[Math.Min(LeadingSpaces(l), contentCol)..]);
                        j++;
                        i = j;
                    }
                    while (cont.Count > 0 && cont[^1].Length == 0) cont.RemoveAt(cont.Count - 1);
                    target.Add(ListItem(ind, ord, num, txt, cont, depth));
                }
                continue;
            }
            // 表格（GFM：表头行 + 分隔行 + 数据行；分隔行定列数与对齐）
            if (IsTableStart(lines, i))
            {
                target.Add(TableBlock(lines, i, out var consumed));
                i += consumed;
                continue;
            }
            // 段落：连续非空行拼成一段（行间保留换行，不插空格，避免中文之间多出空格）。
            // 行里嵌了图片标记时（官方编辑器在光标处插入，图可能贴在文字中间），把图拆出来单独成块。
            var pb = new StringBuilder();
            void FlushPara()
            {
                if (pb.Length == 0) return;
                target.Add(BodyTextBlock(pb.ToString(), FontSize, FontWeight.Normal));
                pb.Clear();
            }
            while (i < lines.Length)
            {
                var l = lines[i];
                if (string.IsNullOrWhiteSpace(l)) break;
                if (IsBlockStart(l)) break;
                if (IsTableStart(lines, i)) break;
                if (SplitImageLine(l, out var segments))
                {
                    FlushPara();
                    foreach (var seg in segments)
                    {
                        if (seg.Url is not null) AddImage(target, seg.Url, seg.Alt);
                        else if (seg.Text.Trim().Length > 0) target.Add(BodyTextBlock(seg.Text.Trim(), FontSize, FontWeight.Normal));
                    }
                    i++;
                    continue;
                }
                if (pb.Length > 0) pb.Append('\n');
                pb.Append(l);
                i++;
            }
            FlushPara();
        }
    }

    private void AddImage(Avalonia.Controls.Controls target, string url, string alt)
    {
        if (IsPreview) return; // 预览里图片交给卡片轮播
        target.Add(ImageBlock(url, alt));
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

    private static bool IsQuoteLine(string line) => LeadingSpaces(line) < 4 && line.TrimStart().StartsWith('>');

    private static string StripQuote(string line)
    {
        var t = line.TrimStart();
        t = t[1..];
        return t.StartsWith(' ') ? t[1..] : t;
    }

    private static bool TryFenceOpen(string line, out char ch, out int len, out string info)
    {
        ch = '\0'; len = 0; info = "";
        if (LeadingSpaces(line) >= 4) return false;
        var t = line.TrimStart();
        if (t.Length < 3 || (t[0] != '`' && t[0] != '~')) return false;
        var c = t[0];
        var n = 0;
        while (n < t.Length && t[n] == c) n++;
        if (n < 3) return false;
        var rest = t[n..].Trim();
        if (c == '`' && rest.Contains('`')) return false;
        ch = c; len = n; info = rest;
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

    private static bool IsBlockStart(string line)
    {
        if (TryFenceOpen(line, out _, out _, out _)) return true;
        var t = line.TrimStart();
        if (TryHeading(t, out _, out _)) return true;
        var tr = line.Trim();
        if (tr is "---" or "***" or "___") return true;
        if (IsQuoteLine(line)) return true;
        if (TryImage(tr, out _, out _)) return true;
        return TryListItem(line, out _, out _, out _, out _);
    }

    private static bool TryHeading(string trimmed, out int level, out string text)
    {
        level = 0; text = "";
        var n = 0;
        while (n < trimmed.Length && trimmed[n] == '#') n++;
        if (n is < 1 or > 6) return false;
        if (n >= trimmed.Length || trimmed[n] != ' ') return false;
        level = n;
        text = trimmed[(n + 1)..].Trim();
        return text.Length > 0;
    }

    private static bool TryImage(string trimmed, out string alt, out string url)
    {
        alt = ""; url = "";
        if (!trimmed.StartsWith("![", StringComparison.Ordinal)) return false;
        // 整行图片：图片标记必须占满整行，后面还跟着文字时交给段落拆分（否则后面的文字会被吞掉）
        return TryLink(trimmed, 1, out alt, out url) && LinkEnd(trimmed, 1) == trimmed.Length;
    }

    /// <summary>
    /// 把一行按图片标记切成段：文本段（Text）与图片段（Url != null）。
    /// 行里没有任何图片标记返回 false。图片标记两种写法都认：标准 ![](url)，以及带空格的 ![] (url)（仅作容错）。
    /// </summary>
    private static bool SplitImageLine(string line, out List<(string Text, string Alt, string? Url)> segments)
    {
        segments = new List<(string, string, string?)>();
        var found = false;
        var textStart = 0;
        var i = 0;
        while (i < line.Length)
        {
            // HTML 图片 <img src="..."> 也拆成图片块（部分客户端发帖会带）
            if (line[i] == '<' && HtmlImg.Match(line, i) is { Success: true } hm && hm.Index == i)
            {
                var close = line.IndexOf('>', i + hm.Length - 1);
                if (close > 0)
                {
                    if (i > textStart) segments.Add((line[textStart..i], "", null));
                    segments.Add(("", "", System.Net.WebUtility.HtmlDecode(hm.Groups[1].Value)));
                    found = true;
                    i = close + 1;
                    textStart = i;
                    continue;
                }
            }
            if (line[i] == '!' && i + 1 < line.Length && line[i + 1] == '[' &&
                TryLink(line, i + 1, out var alt, out var url))
            {
                if (i > textStart) segments.Add((line[textStart..i], "", null));
                segments.Add(("", alt, url));
                found = true;
                i = LinkEnd(line, i + 1);
                textStart = i;
                continue;
            }
            i++;
        }
        if (!found) return false;
        if (textStart < line.Length) segments.Add((line[textStart..], "", null));
        return true;
    }

    private static bool TryListItem(string line, out int indent, out bool ordered, out string num, out string text)
    {
        indent = 0; ordered = false; num = ""; text = "";
        var i = 0;
        while (i < line.Length && line[i] == ' ') i++;
        indent = i / 2;
        if (i >= line.Length) return false;
        var rest = line[i..];
        if (rest.StartsWith("- ", StringComparison.Ordinal) || rest.StartsWith("* ", StringComparison.Ordinal))
        {
            text = rest[2..].Trim();
            return text.Length > 0;
        }
        var d = 0;
        while (d < rest.Length && rest[d] >= '0' && rest[d] <= '9') d++;
        if (d > 0 && d < rest.Length && rest[d] == '.' && d + 1 < rest.Length && rest[d + 1] == ' ')
        {
            ordered = true;
            num = rest[..d];
            text = rest[(d + 2)..].Trim();
            return text.Length > 0;
        }
        return false;
    }

    private enum TableAlign { Left, Center, Right }

    /// <summary>第 i 行是表格表头（本行含 |，下一行是分隔行）吗？分隔行每格至少一个 -，冒号定对齐。</summary>
    private static bool IsTableStart(string[] lines, int i)
    {
        if (i + 1 >= lines.Length) return false;
        if (!lines[i].Contains('|')) return false;
        if (!TryParseTableRow(lines[i], out _)) return false;
        return TryParseSeparatorRow(lines[i + 1], out _);
    }

    /// <summary>把一行按未转义的 | 切成格：首尾外框 | 可有可无；格内 \| 是转义的竖线。</summary>
    private static bool TryParseTableRow(string line, out List<string> cells)
    {
        cells = new List<string>();
        var t = line.Trim();
        if (t.Length == 0) return false;
        var cur = new StringBuilder();
        var anyPipe = false;
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i] == '\\' && i + 1 < t.Length && t[i + 1] == '|') { cur.Append('|'); i++; continue; }
            if (t[i] == '|') { cells.Add(cur.ToString().Trim()); cur.Clear(); anyPipe = true; continue; }
            cur.Append(t[i]);
        }
        cells.Add(cur.ToString().Trim());
        // 去掉首尾外框 | 产生的空串（只有一端有框也一样处理）
        if (cells.Count > 0 && cells[0].Length == 0) cells.RemoveAt(0);
        if (cells.Count > 0 && cells[^1].Length == 0) cells.RemoveAt(cells.Count - 1);
        return anyPipe && cells.Count > 0;
    }

    /// <summary>分隔行：每格由 - : 空格组成且至少一个 -；:--- 左、---: 右、:---: 居中、--- 默认左。</summary>
    private static bool TryParseSeparatorRow(string line, out List<TableAlign> aligns)
    {
        aligns = new List<TableAlign>();
        if (!TryParseTableRow(line, out var cells)) return false;
        foreach (var cell in cells)
        {
            var c = cell.Trim();
            if (c.Length == 0) return false;
            var ok = true;
            var dashes = 0;
            foreach (var ch in c)
            {
                if (ch == '-') dashes++;
                else if (ch != ':') { ok = false; break; }
            }
            if (!ok || dashes == 0) return false;
            var left = c.StartsWith(":", StringComparison.Ordinal);
            var right = c.EndsWith(":", StringComparison.Ordinal);
            aligns.Add(left && right ? TableAlign.Center : right ? TableAlign.Right : TableAlign.Left);
        }
        return aligns.Count > 0;
    }

    /// <summary>GFM 表格：表头行 + 分隔行 + 连续含 | 的数据行。列数以分隔行为准（多余的格丢弃，缺的补空）。
    /// 外框 Border + 每格一个带右边/下边框的 Border，表头加粗、底色微抬；格内支持行内 Markdown。</summary>
    private Control TableBlock(string[] lines, int start, out int consumed)
    {
        consumed = 0;
        TryParseTableRow(lines[start], out var header);
        TryParseSeparatorRow(lines[start + 1], out var aligns);
        var cols = aligns.Count;
        var rows = new List<List<string>> { header };
        var i = start + 2;
        while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && lines[i].Contains('|') && TryParseTableRow(lines[i], out var row))
        {
            rows.Add(row);
            i++;
        }
        consumed = i - start;
        var grid = new Grid();
        for (var c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (var r = 0; r < rows.Count; r++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var cellText = c < rows[r].Count ? rows[r][c] : "";
                var tb = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = FontSize,
                    FontFamily = BodyFont,
                    Foreground = TextBrush,
                    TextAlignment = aligns[c] switch { TableAlign.Center => TextAlignment.Center, TableAlign.Right => TextAlignment.Right, _ => TextAlignment.Left },
                };
                if (BodyLineHeight > 0) tb.LineHeight = BodyLineHeight;
                if (r == 0) tb.FontWeight = FontWeight.Bold;
                AppendInlines(tb.Inlines!, cellText);
                var cell = new Border
                {
                    BorderBrush = DividerBrush,
                    BorderThickness = new Thickness(0, 0, c < cols - 1 ? 1 : 0, r < rows.Count - 1 ? 1 : 0),
                    Padding = new Thickness(8, 6),
                    Background = r == 0 ? RaisedBrush : Brushes.Transparent,
                    Child = tb,
                };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return new Border
        {
            BorderBrush = DividerBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = grid,
        };
    }

    private TextBlock Heading(string text, int level)
    {
        var size = level switch { 1 => 22, 2 => 20, 3 => 18, 4 => 17, _ => FontSize };
        var tb = BodyTextBlock(text, size, FontWeight.Bold, null, size * 1.35);
        tb.Margin = new Thickness(0, 6, 0, 2);
        return tb;
    }

    private TextBlock CodeText(string code, string info, double size)
    {
        var tb = new TextBlock
        {
            FontFamily = MonoFont,
            FontSize = size,
            LineHeight = Math.Round(size * 1.5),
            Foreground = TextBrush,
            TextWrapping = TextWrapping.NoWrap,
        };
        if (!CodeHighlighter.TryHighlight(tb.Inlines!, code, info, MonoFont))
            tb.Inlines!.Add(new Run(code) { FontFamily = MonoFont });
        return tb;
    }

    /// <summary>代码块：顶部语言标签 + 复制；不自动换行，长行横向滚动；超过 <see cref="CollapseCodeLines"/> 行先折叠。
    /// 预览模式只露前 <see cref="PreviewCodeLines"/> 行，没有按钮也不滚动（整卡点击进详情）。</summary>
    private Control CodeBlock(string code, string info)
    {
        var size = Math.Max(12, FontSize - 2);
        var lines = code.Split('\n');
        var label = CodeHighlighter.DisplayName(info);
        var root = new Border
        {
            Background = RaisedBrush,
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
        };
        if (IsPreview)
        {
            // 卡片预览：代码块折成一行小标签「</> 代码 · Python · 2 行」，不再被预览高度上限压成一条残缺的深色带
            var name = string.IsNullOrEmpty(label) ? Loc.T("md.code") : $"{Loc.T("md.code")} · {label}";
            root.Padding = new Thickness(10, 5);
            root.CornerRadius = new CornerRadius(6);
            root.HorizontalAlignment = HorizontalAlignment.Left;
            root.Child = new TextBlock
            {
                Text = $"</>  {name} · {Loc.T("md.codeLines", lines.Length)}",
                FontSize = Math.Max(12, FontSize - 3), FontFamily = MonoFont,
                Foreground = Foreground, Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            return root;
        }

        var collapsible = lines.Length > CollapseCodeLines;
        var collapsedCode = collapsible ? string.Join('\n', lines[..CollapseCodeLines]) : code;
        var expanded = false;
        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Padding = new Thickness(12, 0, 12, 10),
            Content = CodeText(collapsedCode, info, size),
        };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(12, 4, 4, 2) };
        header.Children.Add(new TextBlock
        {
            Text = label.Length > 0 ? label : Loc.T("md.code"),
            FontSize = 12,
            FontFamily = BodyFont,
            Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var copyText = new TextBlock { Text = Loc.T("md.copy"), FontSize = 12, FontFamily = BodyFont, Foreground = LinkBrush };
        var copy = SmallButton(copyText);
        Grid.SetColumn(copy, 1);
        copy.Click += async (_, _) =>
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb is null) return;
            try { await cb.SetTextAsync(code); } catch { return; }
            copyText.Text = Loc.T("md.copied");
            DispatcherTimer.RunOnce(() => copyText.Text = Loc.T("md.copy"), TimeSpan.FromSeconds(1.5));
        };
        header.Children.Add(copy);

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(scroller);
        if (collapsible)
        {
            var moreText = new TextBlock { Text = Loc.T("md.expandCode", lines.Length), FontSize = 13, FontFamily = BodyFont, Foreground = LinkBrush };
            var more = SmallButton(moreText);
            more.HorizontalAlignment = HorizontalAlignment.Stretch;
            more.HorizontalContentAlignment = HorizontalAlignment.Center;
            more.Padding = new Thickness(0, 8);
            more.Click += (_, _) =>
            {
                expanded = !expanded;
                scroller.Content = CodeText(expanded ? code : collapsedCode, info, size);
                moreText.Text = expanded ? Loc.T("md.collapseCode") : Loc.T("md.expandCode", lines.Length);
            };
            stack.Children.Add(new Border { Height = 1, Background = DividerBrush });
            stack.Children.Add(more);
        }
        root.Child = stack;
        return root;
    }

    private static Button SmallButton(Control content) => new()
    {
        Content = content,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(8, 6),
        MinHeight = 0,
        MinWidth = 0,
        Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
    };

    private Control ImageBlock(string url, string alt)
    {
        // 背景不填色：填深色会在浅色主题下露黑边；透明时透出页面底色，两主题都对。
        var border = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true };
        var img = new Image { MaxHeight = 320, Stretch = Stretch.Uniform };
        // 详情 / 评论内联图按 1440 宽解码：云湖原图常 4000px+，不限宽一张就几十 MB（闪退排查头号嫌疑）
        RemoteImage.SetDecodeWidth(img, 1440);
        RemoteImage.SetUrl(img, url);
        if (alt.Length > 0) ToolTip.SetTip(img, alt);
        border.Child = img;
        // 命令在点按时才读取，绑定晚于 Text 到达也没关系
        border.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        border.Tapped += (_, e) =>
        {
            if (ImageTapCommand is { } cmd && cmd.CanExecute(url)) { cmd.Execute(url); e.Handled = true; }
        };
        return border;
    }

    private Control ListItem(int indent, bool ordered, string num, string text, List<string> continuation, int depth)
    {
        var panel = new DockPanel { Margin = new Thickness(indent * 16, 0, 0, 0) };
        var marker = new TextBlock
        {
            Text = ordered ? num + "." : "•",
            FontSize = FontSize,
            FontFamily = BodyFont,
            Foreground = SecondaryBrush,
            Margin = new Thickness(0, 0, 8, 0),
        };
        DockPanel.SetDock(marker, Dock.Left);
        panel.Children.Add(marker);
        var body = BodyTextBlock(text, FontSize, FontWeight.Normal);
        if (continuation.Count == 0 || depth + 1 >= MaxQuoteDepth)
        {
            panel.Children.Add(body);
            return panel;
        }
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(body);
        RenderBlocks(continuation.ToArray(), content.Children, depth + 1);
        panel.Children.Add(content);
        return panel;
    }

    // ---- 行内解析 ----
    // allowLinks=false：解析链接的显示文本时用（Markdown 不允许链接嵌套；裸 URL 做显示文本时
    // 若再按裸链接解析会无限递归——之前因此栈溢出过）。
    private void AppendInlines(InlineCollection inlines, string text, bool allowLinks = true)
    {
        var i = 0;
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length == 0) return;
            inlines.Add(new Run(plain.ToString()) { FontFamily = BodyFont });
            plain.Clear();
        }
        while (i < text.Length)
        {
            var c = text[i];
            // 转义
            if (c == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1])) { plain.Append(text[i + 1]); i += 2; continue; }
            // 行内代码
            if (c == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    inlines.Add(new Run(text[(i + 1)..end]) { FontFamily = MonoFont, Foreground = LinkBrush });
                    i = end + 1;
                    continue;
                }
            }
            // 图片行内：只显示 alt 文字
            if (c == '!' && i + 1 < text.Length && text[i + 1] == '[' && TryLink(text, i + 1, out var alt, out _))
            {
                plain.Append(alt);
                i = LinkEnd(text, i + 1);
                continue;
            }
            // 链接
            if (allowLinks && c == '[' && TryLink(text, i, out var linkText, out var linkUrl))
            {
                Flush();
                inlines.Add(LinkInline(linkText, linkUrl));
                i = LinkEnd(text, i);
                continue;
            }
            // 角括号自动链接 <https://example.com>
            if (allowLinks && c == '<' && i + 1 < text.Length && IsUrlStart(text, i + 1))
            {
                var close = text.IndexOf('>', i + 1);
                if (close > i + 1)
                {
                    var aUrl = text[(i + 1)..close];
                    if (!aUrl.Contains(' ') && !aUrl.Contains('\n'))
                    {
                        Flush();
                        inlines.Add(LinkInline(aUrl, aUrl));
                        i = close + 1;
                        continue;
                    }
                }
            }
            // 裸 URL 自动成链接：括号按深度平衡（维基百科式 URL 不会被截断），
            // 尾部去掉中英文标点（。 ， ； ： ！ ？ 、 ）等，不把句号/逗号吞进链接。
            if (allowLinks && IsUrlStart(text, i))
            {
                var end = ScanBareUrlEnd(text, i);
                var url = text[i..end];
                if (url.Length > 8)
                {
                    Flush();
                    inlines.Add(LinkInline(url, url));
                    i = end;
                    continue;
                }
            }
            // 删除线
            if (c == '~' && i + 1 < text.Length && text[i + 1] == '~' &&
                FindClosing(text, i + 2, "~~", out var sEnd))
            {
                Flush();
                var inner = new Span();
                AppendInlines(inner.Inlines, text[(i + 2)..sEnd], allowLinks);
                inner.TextDecorations = TextDecorations.Strikethrough;
                inlines.Add(inner);
                i = sEnd + 2;
                continue;
            }
            // 粗体 ** 或 ***
            if (c == '*' && FindEmphasis(text, i, '*', 2, out var bEnd, out var bLen))
            {
                Flush();
                var bold = new Bold();
                AppendInlines(bold.Inlines, text[(i + bLen)..bEnd], allowLinks);
                inlines.Add(bold);
                i = bEnd + bLen;
                continue;
            }
            // 斜体 * 或 _
            if ((c == '*' || c == '_') && FindEmphasis(text, i, c, 1, out var iEnd, out var iLen))
            {
                Flush();
                var italic = new Italic();
                AppendInlines(italic.Inlines, text[(i + iLen)..iEnd], allowLinks);
                inlines.Add(italic);
                i = iEnd + iLen;
                continue;
            }
            plain.Append(c);
            i++;
        }
        Flush();
    }

    private void OpenLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is not ("http" or "https")) return;
        _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(uri);
    }

    /// <summary>
    /// 行内链接：Avalonia 没有 Hyperlink 内联元素，用 InlineUIContainer 内嵌一个透明按钮
    /// （AiBadge 在帖子卡片里就是这么嵌的）。按钮去掉了最小高度与内边距，不撑高行高。
    /// </summary>
    private Inline LinkInline(string displayText, string url)
    {
        if (IsPreview)
        {
            // 预览里链接只着色不可点，避免抢走整卡的点击
            var span = new Span { Foreground = LinkBrush };
            AppendInlines(span.Inlines, displayText, allowLinks: false);
            return span;
        }
        var inner = new TextBlock
        {
            FontSize = FontSize,
            FontFamily = BodyFont,
            Foreground = LinkBrush,
            TextDecorations = TextDecorations.Underline,
        };
        if (BodyLineHeight > 0) inner.LineHeight = BodyLineHeight;
        AppendInlines(inner.Inlines!, displayText, allowLinks: false);
        var btn = new Button
        {
            Content = inner,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        btn.Click += (_, _) => OpenLink(url);
        return new InlineUIContainer { Child = btn, BaselineAlignment = BaselineAlignment.Center };
    }

    private static bool IsUrlTerminator(char c) => char.IsWhiteSpace(c) || c is ')' or ']' or '<' or '"' or '\'';

    /// <summary>裸 URL 的结束位置：括号按深度平衡（URL 里的 ( ) 成对保留，句末多余的 ) 不吞入），
    /// 再去掉尾部不能结尾的标点（英文 . , ; : ! ? 与中文 。 ， 、 ； ： ！ ？ 等）。
    /// 全角括号（（ ） 【 】 《 》 「 」 『 』 〈 〉）与中文标点（。 ， 、 ； ： ！ ？ … — ～ ·）
    /// 也截断 URL：中文正文常写“链接（说明）”“见 https://x，继续”，标点后没有空格，
    /// 不截断会把标点后的正文也吞进链接（只靠尾部去标点不够）。英文标点不截断（URL 路径里
    /// 本来就有 . 等，靠尾部去标点处理；且英文标点后常有空格，扫描会在空格处停下）。</summary>
    private static int ScanBareUrlEnd(string text, int start)
    {
        var depth = 0;
        var i = start;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c) || c is ']' or '<' or '"' or '\'' || IsCjkBreak(c)) break;
            if (c == '(') depth++;
            else if (c == ')')
            {
                if (depth == 0) break;
                depth--;
            }
            i++;
        }
        var end = i;
        while (end > start && IsTrailingUrlPunctuation(text[end - 1])) end--;
        return end;
    }

    /// <summary>中文标点 / 全角括号：裸 URL 扫描到这里就停（不是 URL 的一部分，也不是 URL 后的英文标点）。</summary>
    private static bool IsCjkBreak(char c) =>
        c is '（' or '）' or '【' or '】' or '《' or '》' or '「' or '」' or '『' or '』' or '〈' or '〉'
            or '。' or '，' or '、' or '；' or '：' or '！' or '？' or '…' or '—' or '～' or '·';

    private static bool IsTrailingUrlPunctuation(char c) =>
        c is '.' or ',' or ';' or ':' or '!' or '?' or '。' or '，' or '、' or '；' or '：' or '！' or '？' or '）' or '」' or '』' or '》' or '〉' or '】' or '…' or '~' or '—';

    private static bool IsEscapable(char c) => c is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or '#' or '+' or '-' or '.' or '!' or '~' or '>';

    private static bool IsUrlStart(string text, int i) =>
        text.AsSpan(i).StartsWith("https://", StringComparison.Ordinal) ||
        text.AsSpan(i).StartsWith("http://", StringComparison.Ordinal);

    /// <summary>
    /// 解析 [text](url)，成功返回文本与 URL（URL 只接受 http/https）。
    /// 官方嵌图就是标准 <c>![](url)</c>。渲染时图片标记（前面有 !）允许 ] 与 ( 之间有空白
    /// （仅作容错，普通链接仍要求紧贴，避免 "见 [a] (b)" 这类普通文本被误认成链接）。两种写法渲染结果一样。
    /// 括号按深度平衡扫描：URL 里可含括号（维基百科式链接）、链接文本可嵌套方括号；
    /// 支持 [t](url "title") 的可选标题（标题被丢弃，只取 URL）。
    /// </summary>
    private static bool TryLink(string text, int openBracket, out string linkText, out string url)
    {
        linkText = ""; url = "";
        if (!ScanLink(text, openBracket, out var closeBracket, out var closeParen, out var rawDest)) return false;
        var u = rawDest.Trim();
        // 可选标题：URL 后跟空白 + "title" 或 'title'，只取第一段作 URL
        var sp = u.IndexOfAny([' ', '\t']);
        if (sp >= 0)
        {
            var rest = u[(sp + 1)..].Trim();
            if (rest.Length < 2 || (rest[0] != '"' && rest[0] != '\'') || rest[^1] != rest[0]) return false;
            u = u[..sp];
        }
        if (u.Contains('\n')) return false;
        if (!u.StartsWith("http://", StringComparison.Ordinal) && !u.StartsWith("https://", StringComparison.Ordinal)) return false;
        linkText = text[(openBracket + 1)..closeBracket];
        var isImage = openBracket > 0 && text[openBracket - 1] == '!';
        if (linkText.Length == 0 && !isImage) return false;
        url = u;
        return true;
    }

    /// <summary>扫描 [text](url) 的结构：方括号按深度平衡（支持嵌套 [ ] 与转义 \]），
    /// 圆括号按深度平衡（支持 URL 里带括号与转义 \)）。成功返回 ] 与 ) 的位置及括号内原文。</summary>
    private static bool ScanLink(string text, int openBracket, out int closeBracket, out int closeParen, out string dest)
    {
        closeBracket = -1; closeParen = -1; dest = "";
        var depth = 0;
        for (var i = openBracket + 1; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length) { i++; continue; }
            if (text[i] == '[') depth++;
            else if (text[i] == ']')
            {
                if (depth == 0) { closeBracket = i; break; }
                depth--;
            }
        }
        if (closeBracket < 0) return false;
        var isImage = openBracket > 0 && text[openBracket - 1] == '!';
        var paren = closeBracket + 1;
        if (isImage)
        {
            while (paren < text.Length && (text[paren] == ' ' || text[paren] == '\t')) paren++;
        }
        if (paren >= text.Length || text[paren] != '(') return false;
        depth = 0;
        for (var i = paren + 1; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length) { i++; continue; }
            if (text[i] == '(') depth++;
            else if (text[i] == ')')
            {
                if (depth == 0) { closeParen = i; break; }
                depth--;
            }
        }
        if (closeParen < 0) return false;
        dest = text[(paren + 1)..closeParen];
        return true;
    }

    private static int LinkEnd(string text, int openBracket)
    {
        return ScanLink(text, openBracket, out _, out var closeParen, out _) ? closeParen + 1 : openBracket + 1;
    }

    /// <summary>找与起始分隔符配对的结束分隔符（同段内）；`_` 要求左右边界（避免 hello_world 误触发）。</summary>
    private static bool FindClosing(string text, int start, string delim, out int end)
    {
        end = -1;
        var idx = text.IndexOf(delim, start, StringComparison.Ordinal);
        while (idx >= 0)
        {
            if (idx > start && !char.IsWhiteSpace(text[idx - 1])) { end = idx; return true; }
            idx = text.IndexOf(delim, idx + 1, StringComparison.Ordinal);
        }
        return false;
    }

    /// <summary>找强调的结束分隔符。length=2 是 **，length=1 是 * 或 _。</summary>
    private static bool FindEmphasis(string text, int open, char marker, int length, out int close, out int closeLen)
    {
        close = -1; closeLen = length;
        var delim = new string(marker, length);
        // 开启条件：分隔符后不是空白
        if (open + length >= text.Length || char.IsWhiteSpace(text[open + length])) return false;
        // `_` 不能在词内开启（hello_world 不算）
        if (marker == '_' && open > 0 && !char.IsWhiteSpace(text[open - 1]) && !char.IsPunctuation(text[open - 1])) return false;
        var search = open + length;
        while (true)
        {
            var idx = text.IndexOf(delim, search, StringComparison.Ordinal);
            if (idx < 0) return false;
            // 结束条件：分隔符前不是空白；`_` 结束时后面要是结尾/空白/标点（避免词内闭合）
            var beforeOk = idx > open + length && !char.IsWhiteSpace(text[idx - 1]);
            var afterOk = marker != '_' || idx + length >= text.Length || char.IsWhiteSpace(text[idx + length]) || char.IsPunctuation(text[idx + length]);
            if (beforeOk && afterOk)
            {
                // 内容不能为空（** ** 不算）
                if (text[(open + length)..idx].Trim().Length == 0) return false;
                close = idx;
                return true;
            }
            search = idx + 1;
        }
    }

    private static readonly System.Text.RegularExpressions.Regex HtmlImg =
        new(@"<img\b[^>]*?\bsrc\s*=\s*[""']([^""']+)[""']", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>正文里出现的图片地址（按出现顺序去重，只要 http/https）：![](url) 与 &lt;img src&gt;，跳过代码块。
    /// 云湖帖子没有单独的图片字段，图都嵌在 Markdown 正文里，映射层用它填 Post.Images 给卡片轮播。</summary>
    public static List<string> ExtractImageUrls(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text)) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string u)
        {
            u = u.Trim();
            if (!u.StartsWith("http://", StringComparison.Ordinal) && !u.StartsWith("https://", StringComparison.Ordinal)) return;
            if (seen.Add(u)) result.Add(u);
        }
        var inFence = false; var fch = '\0'; var flen = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw;
            while (IsQuoteLine(line)) line = StripQuote(line);
            if (inFence) { if (IsFenceClose(line, fch, flen)) inFence = false; continue; }
            if (TryFenceOpen(line, out fch, out flen, out _)) { inFence = true; continue; }
            if (SplitImageLine(line, out var segs))
                foreach (var seg in segs) if (seg.Url is not null) Add(seg.Url);
            foreach (System.Text.RegularExpressions.Match m in HtmlImg.Matches(line)) Add(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value));
        }
        return result;
    }

    /// <summary>把 Markdown 粗略剥成纯文本（暂未用；预留给信息流卡片预览）。</summary>
    public static string ToPlainText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("```", StringComparison.Ordinal)) continue;
            if (TryParseSeparatorRow(line, out _)) continue;
            if (line.Contains('|') && TryParseTableRow(line, out var tableCells)) line = string.Join(" ", tableCells);
            if (TryHeading(line, out _, out var head)) line = head;
            else if (line.StartsWith("> ", StringComparison.Ordinal)) line = line[2..];
            else if (TryListItem(line, out _, out _, out _, out var item)) line = item;
            else if (line is "---" or "***" or "___") continue;
            if (TryImage(line, out var alt, out _)) line = alt;
            sb.Append(StripInline(line));
            sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    private static string StripInline(string text)
    {
        var sb = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '[' && TryLink(text, i, out var linkText, out _)) { sb.Append(linkText); i = LinkEnd(text, i); continue; }
            if (text[i] == '!' && i + 1 < text.Length && text[i + 1] == '[' && TryLink(text, i + 1, out var alt, out _)) { sb.Append(alt); i = LinkEnd(text, i + 1); continue; }
            if (text[i] is '*' or '_' or '~' or '`' or '\\') { i++; continue; }
            sb.Append(text[i]);
            i++;
        }
        return sb.ToString();
    }
}
