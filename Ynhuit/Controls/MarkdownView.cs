// 轻量 Markdown 渲染（云湖 contentType=2 的帖子正文与评论用）。
// Ynhuit 原来只有发帖侧往正文插 Markdown 标记（粗体/斜体/链接），没有任何渲染控件，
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
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ynhuit.Services;

namespace Ynhuit.Controls;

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

    /// <summary>点正文里的云湖内部深链（yunhu://post-detail?...）执行此命令，参数为链接地址（详情页据此跳帖子详情）。
    /// 为空时内部深链点按无动作；http(s) 链接不走这里，仍走系统浏览器。</summary>
    public static readonly StyledProperty<System.Windows.Input.ICommand?> LinkTapCommandProperty =
        AvaloniaProperty.Register<MarkdownView, System.Windows.Input.ICommand?>(nameof(LinkTapCommand));
    public System.Windows.Input.ICommand? LinkTapCommand { get => GetValue(LinkTapCommandProperty); set => SetValue(LinkTapCommandProperty, value); }

    /// <summary>只渲染脚注区（帖子详情正文切段时脚注区是独立段，引用在别的文本段里）：
    /// 设置后忽略 Text，只出分隔线 + 编号脚注列表。普通用法不用设，Text 里的脚注会自动收集渲染。</summary>
    public static readonly StyledProperty<System.Collections.Generic.IReadOnlyList<FootnoteItem>?> FootnoteItemsProperty =
        AvaloniaProperty.Register<MarkdownView, System.Collections.Generic.IReadOnlyList<FootnoteItem>?>(nameof(FootnoteItems));
    public System.Collections.Generic.IReadOnlyList<FootnoteItem>? FootnoteItems
    {
        get => GetValue(FootnoteItemsProperty);
        set => SetValue(FootnoteItemsProperty, value);
    }

    public const int PreviewMaxBlocks = 4, PreviewCodeLines = 6, CollapseCodeLines = 15, MaxQuoteDepth = 6;

    // 链接引用定义 [id]: url（注释 [文本]: # 同形，定义行不渲染）；父级（详情正文）传给脚注/折叠块等嵌套渲染
    private System.Collections.Generic.IReadOnlyDictionary<string, string>? _inheritedLinkRefs;
    private System.Collections.Generic.IReadOnlyDictionary<string, string>? _linkRefs;

    private MarkdownView NestedMarkdown(string text, double fontSize)
    {
        var md = new MarkdownView
        {
            IsMarkdown = true,
            IsPreview = IsPreview, // 预览嵌套（HTML 块/引用）同样不渲染图、不超块数，高度可估算
            FontSize = fontSize,
            LineHeight = BodyLineHeight > 0 ? Math.Max(0, BodyLineHeight - (FontSize - fontSize)) : 0,
            Foreground = Foreground,
            ImageTapCommand = ImageTapCommand,
            LinkTapCommand = LinkTapCommand,
        };
        md._inheritedLinkRefs = _linkRefs ?? _inheritedLinkRefs;
        md.Text = text;
        return md;
    }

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
        FootnoteItemsProperty.Changed.AddClassHandler<MarkdownView>((v, _) => v.Rebuild());
    }

    public MarkdownView()
    {
        Spacing = 8;
        // 露面补建不能只靠 IsEffectivelyVisible 属性通知：祖先 IsVisible 切换时它不向后代发
        // OnPropertyChanged（真机预览切出来一片黑、探针复现），布局一跑就检查脏标记兜底。
        LayoutUpdated += (_, _) =>
        {
            if ((_rebuildDirty || (_builtOnce && !Equals(_builtVariant, ActualThemeVariant))) && IsEffectivelyVisible)
                Rebuild();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // 嵌套视图（HTML 块/折叠块/脚注）Text 在挂树前就设好，当时不可见只记了脏标记；
        // 挂树前已按 App 深色构建、挂到浅色作用域的，主题不一致也重建（颜色烘在 Run 里）
        if ((_rebuildDirty || (_builtOnce && !Equals(_builtVariant, ActualThemeVariant))) && IsEffectivelyVisible)
            Rebuild();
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

    // ---- 主题资源（找不到时用 Ynhuit 深色默认值） ----
    // 按控件自己的主题取色：浅色主题是页面级 ThemeVariant 覆盖，Application 级查到的是深色字典——
    // 改前浅色详情页正文/评论是 #E5EBEE（近白）白底白字，无头截图实测。
    private IBrush Brush(string key, string fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var r0) && r0 is IBrush b0) return b0;
        if (Application.Current is not null && Application.Current.TryFindResource(key, ActualThemeVariant, out var r) && r is IBrush b) return b;
        return new SolidColorBrush(Color.Parse(fallback));
    }

    private static FontFamily BodyFont
    {
        get
        {
            if (Application.Current is not null && Application.Current.TryFindResource("Dx.Font.BodyText", out var r) && r is FontFamily f) return f;
            return new FontFamily("fonts:Ynhuit#Noto Sans SC, fonts:Ynhuit#Noto Color Emoji, Noto Color Emoji, Segoe UI Emoji, Apple Color Emoji");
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
        // 含行内公式时行高自动：固定行高会裁掉分数/根号的上下伸出部分
        if (!text.Contains('$') && (lineHeight ?? BodyLineHeight) > 0) tb.LineHeight = lineHeight ?? BodyLineHeight;
        AppendInlines(tb.Inlines!, text);
        return tb;
    }

    /// <summary>渲染兜底：解析 / 布局抛异常时退化为纯文本，绝不让一张坏帖子崩掉整个进程。</summary>
    private Avalonia.Styling.ThemeVariant? _builtVariant;
    private bool _builtOnce;   // 挂树前构建时 ActualThemeVariant 为 null，不能拿它当「没构建过」

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // 挂到树上后 / 切主题后主题变了：按新主题重建（颜色在 Rebuild 时烘进 Run/TextBlock）
        if (change.Property == Avalonia.Controls.ThemeVariantScope.ActualThemeVariantProperty && _builtOnce && !Equals(_builtVariant, ActualThemeVariant))
            Rebuild();
        // 不可见期间攒下的重建，露面时补一次（发帖预览没打开时每击键全量解析是编辑卡顿主因之一）
        if (change.Property.Name == nameof(IsEffectivelyVisible) && IsEffectivelyVisible && _rebuildDirty)
            Rebuild();
    }

    private bool _rebuildDirty;
    private string? _builtText;
    private (bool Md, bool Preview, double Font, double Line, IBrush? Fg, object? Footnotes) _builtSig;

    private void Rebuild()
    {
        if (!IsEffectivelyVisible) { _rebuildDirty = true; return; }
        // 同签名跳过：回收重绑同一帖、Foreground/主题等属性连环通知时不重复解析建树
        var sig = (IsMarkdown, IsPreview, FontSize, LineHeight, Foreground, (object?)FootnoteItems);
        if (_builtOnce && _builtText == Text && _builtSig == sig
            && Equals(_builtVariant, ActualThemeVariant) && Children.Count > 0)
        { _rebuildDirty = false; return; }
        _builtText = Text; _builtSig = sig;
        _rebuildDirty = false;
        _builtVariant = ActualThemeVariant; _builtOnce = true;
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
        // 只渲染脚注区模式（详情页切段后的脚注段）
        if (FootnoteItems is { Count: > 0 } items)
        {
            AddFootnoteSection(items);
            return;
        }
        var text = Text ?? "";
        // 信息流预览：列表 content 常在图片/链接标记中间被截断，半截标记不露裸链接（全文由卡片后台补拉）
        // 预览框高上限 132/最多 4 块：输入先截 2400 字，长帖不在实现帧里全量解析排版
        if (IsPreview && text.Length > 2400) text = text[..2400];
        if (IsPreview) text = StripTruncatedTail(text);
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
        // 脚注预处理：定义抽走、引用编号成上标标记，脚注区拼到正文末尾。
        // 预览模式不渲染脚注区，且未定义引用也编号（定义可能被列表预览截断，不让 [^1] 原文漏进卡片）。
        // 详情页正文切段时预处理已在切段前做过（引用/定义跨段），段内文本只剩上标标记，这里再过一遍无副作用。
        var doc = MarkdownFootnotes.Process(text, numberUndefined: IsPreview);
        var rawLines = doc.Body.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        var lines = ExtractLinkRefDefinitions(rawLines, out var localRefs);
        if (localRefs.Count > 0 || _inheritedLinkRefs is not null)
        {
            var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (_inheritedLinkRefs is not null) foreach (var kv in _inheritedLinkRefs) merged[kv.Key] = kv.Value;
            foreach (var kv in localRefs) merged[kv.Key] = kv.Value;
            _linkRefs = merged;
        }
        RenderBlocks(lines, Children, 0);
        if (!IsPreview && doc.HasFootnotes) AddFootnoteSection(doc.Footnotes);
    }

    /// <summary>脚注区：分隔线 + 编号列表。每条左侧编号按钮点按回跳到引用处（多处引用回第一处），
    /// 内容走嵌套 MarkdownView（多段落/列表/加粗/链接都按 Markdown 渲染，链接点按走同一 LinkTap）。
    /// 条目 Tag = footnote:N、引用按钮 Tag = footnote-ref:N，点按时在同一 ScrollViewer 里找对方滚动。</summary>
    private void AddFootnoteSection(System.Collections.Generic.IReadOnlyList<FootnoteItem> items)
    {
        Children.Add(new Border { Height = 1, Background = DividerBrush, Margin = new Thickness(0, 6, 0, 2) });
        foreach (var item in items)
        {
            var panel = new DockPanel { Tag = $"footnote:{item.Number}" };
            var numText = new TextBlock
            {
                Text = $"{item.Number}.",
                FontSize = Math.Max(12, FontSize - 2),
                FontFamily = BodyFont,
                Foreground = BrandBrush,
                FontWeight = FontWeight.SemiBold,
            };
            var numBtn = SmallButton(numText);
            numBtn.Padding = new Thickness(0, 2, 8, 2);
            numBtn.VerticalAlignment = VerticalAlignment.Top;
            numBtn.Tag = $"footnote-back:{item.Number}";
            var number = item.Number;
            numBtn.Click += (_, _) => ScrollToFootnoteTag($"footnote-ref:{number}");
            DockPanel.SetDock(numBtn, Dock.Left);
            panel.Children.Add(numBtn);
            var content = NestedMarkdown(item.Content, Math.Max(13, FontSize - 1));
            panel.Children.Add(content);
            Children.Add(panel);
        }
    }

    /// <summary>点引用跳脚注 / 点脚注编号回引用：在最近的 ScrollViewer 里按 Tag 找目标控件滚过去。
    /// 找不到（目标段还没生成/不在同一滚动区）就什么都不做，不报错。</summary>
    private void ScrollToFootnoteTag(string tag)
    {
        var scroller = this.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
        if (scroller?.Content is not Visual content) return;
        var target = content.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => c.Tag as string == tag);
        if (target is null) return;
        if (target.TranslatePoint(new Point(0, 0), content) is not { } pt) return;
        var max = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        // 顶部留 72 给详情页顶栏/呼吸空间，别把目标贴到屏幕最上沿
        scroller.Offset = new Vector(scroller.Offset.X, Math.Clamp(pt.Y - 72, 0, max));
    }

    /// <summary>块级解析（递归）：引用剥掉一层 &gt; 后对内部行再调一次，所以嵌套引用、引用里的列表/代码/标题/表格都能渲染；
    /// 列表项下面缩进的续行（代码块、引用、段落）同样递归渲染进该项。</summary>
    private void RenderBlocks(string[] lines, Avalonia.Controls.Controls target, int depth)
    {
        // 引用块/列表续行里的链接引用定义与注释同样抽走（教程注释示例就写在引用块里）
        lines = ExtractLinkRefDefinitions(lines, out var localRefs);
        if (localRefs.Count > 0)
        {
            var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (_linkRefs is not null) foreach (var kv in _linkRefs) merged[kv.Key] = kv.Value;
            foreach (var kv in localRefs) merged[kv.Key] = kv.Value;
            _linkRefs = merged;
        }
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
            // 块级公式 $$...$$（可跨行；未闭合当普通段落不吞正文）
            if (trimmed.StartsWith("$$", StringComparison.Ordinal))
            {
                var collected = new List<string> { trimmed[2..] };
                var closed = collected[0].TrimEnd().EndsWith("$$", StringComparison.Ordinal) && collected[0].Trim().Length > 2;
                var j = i;
                while (!closed && j + 1 < lines.Length)
                {
                    j++;
                    var l = lines[j];
                    if (l.TrimEnd().EndsWith("$$", StringComparison.Ordinal))
                    {
                        collected.Add(l.TrimEnd()[..^2]);
                        closed = true;
                    }
                    else collected.Add(l);
                }
                if (closed)
                {
                    var latex = string.Join("\n", collected).Trim();
                    if (latex.EndsWith("$$", StringComparison.Ordinal)) latex = latex[..^2].Trim();
                    target.Add(MathBlock(latex, "$$" + latex + "$$"));
                    i = j + 1;
                    continue;
                }
            }
            // 标题
            if (TryHeading(trimmed, out var level, out var head)) { target.Add(Heading(head, level)); i++; continue; }
            // 分隔线
            var t = line.Trim();
            if (IsDivider(t)) { target.Add(new Border { Height = 1, Background = DividerBrush, Margin = new Thickness(0, 4, 0, 4) }); i++; continue; }
            // 完整 HTML 文档外壳：DOCTYPE/html/body 标签行与 head 整段（meta/title/style）不渲染，
            // 只渲 body 内容。粘一整篇 HTML 文档进编辑器预览时不露外壳原文、也不吞正文。
            if (IsHtmlDocShellStart(t, out var shellTag))
            {
                if (shellTag == "head")
                {
                    // head 收集到 </head> 整段丢弃（未闭合则吞到文末，和 style 同规矩）
                    while (i < lines.Length)
                    {
                        var closes = lines[i].Contains("</head", StringComparison.OrdinalIgnoreCase);
                        i++;
                        if (closes) break;
                    }
                }
                else i++;
                continue;
            }
            // HTML 折叠块 <details><summary>标题</summary>内容</details>（可跨行、可嵌套、未闭合吞到文末也不露标签）
            if (IsDetailsStart(t))
            {
                var collected = new List<string>();
                var nest = 0;
                while (i < lines.Length)
                {
                    collected.Add(lines[i]);
                    nest += CountTag(lines[i], "<details") - CountTag(lines[i], "</details");
                    i++;
                    if (nest <= 0) break;
                }
                target.Add(DetailsBlock(string.Join("\n", collected)));
                continue;
            }
            // HTML 块（特色兼容：云湖官方只在聊天区渲染 HTML，我们文章/评论/聊天同一渲染器都认）
            if (TryHtmlBlockTag(t, out var htmlTag))
            {
                var collected = new List<string>();
                var hasCloseAhead = lines.Skip(i).Any(l => l.Contains("</" + htmlTag, StringComparison.OrdinalIgnoreCase));
                var nest = 0;
                while (i < lines.Length)
                {
                    if (collected.Count > 0 && !hasCloseAhead && string.IsNullOrWhiteSpace(lines[i])) break;
                    collected.Add(lines[i]);
                    nest += CountTag(lines[i], "<" + htmlTag) - CountTag(lines[i], "</" + htmlTag);
                    i++;
                    if (nest <= 0) break;
                    if (!hasCloseAhead && i < lines.Length && string.IsNullOrWhiteSpace(lines[i])) break;
                }
                var htmlControl = HtmlBlock(string.Join("\n", collected));
                if (htmlControl is not null) target.Add(htmlControl);
                continue;
            }
            // 引用（可嵌套）
            if (IsQuoteLine(line))
            {
                var inner = new List<string>();
                while (i < lines.Length)
                {
                    if (IsQuoteLine(lines[i])) { inner.Add(StripQuote(lines[i])); i++; continue; }
                    if (string.IsNullOrWhiteSpace(lines[i]))
                    {
                        var j = i;
                        while (j < lines.Length && string.IsNullOrWhiteSpace(lines[j])) j++;
                        if (j < lines.Length && IsQuoteLine(lines[j])) { inner.Add(""); i++; continue; }
                        break;
                    }
                    // 懒续行（CommonMark）：引用段落的下一行没写 > 也算引用内续行；块级起始行不算
                    if (inner.Count > 0 && inner[^1].Trim().Length > 0 && !IsBlockStart(lines[i]) && !IsTableStart(lines, i))
                    { inner.Add(lines[i]); i++; continue; }
                    break;
                }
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
                var counters = new Dictionary<int, int>();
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
                    // 有序序号自动规整：同层连续计数（源码 1/6/3 渲染 1/2/3），首项序号作起点；无序项打断同层计数
                    var displayNum = num;
                    if (ord)
                    {
                        if (!counters.TryGetValue(ind, out var next)) next = int.TryParse(num, out var start) ? start : 1;
                        displayNum = next.ToString();
                        counters[ind] = next + 1;
                        foreach (var k in counters.Keys.Where(k => k > ind).ToList()) counters.Remove(k);
                    }
                    else
                    {
                        foreach (var k in counters.Keys.Where(k => k >= ind).ToList()) counters.Remove(k);
                    }
                    target.Add(ListItem(ind, ord, displayNum, txt, cont, depth));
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
                // 孤儿括号行（整行只有 [ 或 ](1)）：多行裸引用的残留首尾，直接丢弃，不打断段落。
                if (IsOrphanBracketLine(l)) { i++; continue; }
                if (SplitImageLine(l, out var segments))
                {
                    FlushPara();
                    for (var si = 0; si < segments.Count; si++)
                    {
                        var seg = segments[si];
                        // 图片对比：图 + 零宽标记 + 图（紧贴）→ 横向并排双图
                        if (seg.Url is not null && si + 2 < segments.Count
                            && segments[si + 1].Url is null
                            && segments[si + 1].Text.Trim() == Services.ImageCompare.Marker
                            && segments[si + 2].Url is not null)
                        {
                            AddImagePair(target, seg, segments[si + 2]);
                            si += 2;
                            continue;
                        }
                        if (seg.Url is not null) AddImage(target, seg.Url, seg.Alt, seg.LinkUrl);
                        else
                        {
                            // 孤标记（缺图/位置不对）摘掉，不露不可见碎片占行
                            var txt = seg.Text.Replace(Services.ImageCompare.Marker, "").Trim();
                            if (txt.Length > 0) target.Add(BodyTextBlock(txt, FontSize, FontWeight.Normal));
                        }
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

    private void AddImage(Avalonia.Controls.Controls target, string url, string alt, string? linkUrl = null)
    {
        if (IsPreview) return; // 预览里图片交给卡片轮播
        target.Add(ImageBlock(url, alt, linkUrl));
    }

    /// <summary>图片对比双图并排：等宽各半、同高裁切对齐，点图看大图（各自 ImageBlock 逻辑）。</summary>
    private void AddImagePair(Avalonia.Controls.Controls target,
        (string Text, string Alt, string? Url, string? LinkUrl) a,
        (string Text, string Alt, string? Url, string? LinkUrl) b)
    {
        if (IsPreview) return; // 信息流预览交给卡片轮播，不弄坏卡片高度
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        var left = ImageBlock(a.Url!, a.Alt, a.LinkUrl, fixedHeight: 200);
        var right = ImageBlock(b.Url!, b.Alt, b.LinkUrl, fixedHeight: 200);
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        target.Add(grid);
    }

    /// <summary>分隔线：--- / *** / ___ 及更长或带空格的同字符写法（- - -）。</summary>
    private static bool IsDivider(string t)
    {
        if (t.Length < 3 || t[0] is not ('-' or '*' or '_')) return false;
        var count = 0;
        foreach (var c in t)
        {
            if (c == t[0]) count++;
            else if (c is not (' ' or '\t')) return false;
        }
        return count >= 3;
    }

    /// <summary>完整 HTML 文档外壳行：&lt;!DOCTYPE / &lt;html / &lt;/html / &lt;body / &lt;/body /
    /// &lt;head / &lt;meta / &lt;link / &lt;base / &lt;title 开头（行首）。head 需整段收集丢弃，其余只丢本行。</summary>
    private static bool IsHtmlDocShellStart(string trimmed, out string tag)
    {
        tag = "";
        if (trimmed.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)) { tag = "doctype"; return true; }
        if (trimmed.Length < 3 || trimmed[0] != '<') return false;
        var s = trimmed[1] == '/' ? trimmed[2..] : trimmed[1..];
        var i = 0;
        while (i < s.Length && char.IsLetterOrDigit(s[i])) i++;
        if (i == 0) return false;
        tag = s[..i].ToLowerInvariant();
        if (tag is not ("html" or "head" or "body" or "meta" or "link" or "base" or "title")) { tag = ""; return false; }
        return i >= s.Length || s[i] is '>' or ' ' or '\t' or '/';
    }

    private static bool IsDetailsStart(string trimmed) =>
        trimmed.StartsWith("<details", StringComparison.OrdinalIgnoreCase) &&
        (trimmed.Length == 8 || trimmed[8] is '>' or ' ' or '\t');

    private static int CountTag(string line, string tag)
    {
        var count = 0; var idx = 0;
        while ((idx = line.IndexOf(tag, idx, StringComparison.OrdinalIgnoreCase)) >= 0) { count++; idx += tag.Length; }
        return count;
    }

    /// <summary>HTML 折叠块：标题行可点展开/收起，内容按 Markdown 渲染（嵌套 MarkdownView）。
    /// 默认收起，&lt;details open&gt; 默认展开；预览只露标题。原始标签绝不露给用户。</summary>
    private Control DetailsBlock(string html)
    {
        var open = System.Text.RegularExpressions.Regex.IsMatch(html, @"^\s*<details[^>]*\bopen\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var summaryMatch = System.Text.RegularExpressions.Regex.Match(html, @"<summary[^>]*>(.*?)</summary>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        var title = summaryMatch.Success ? summaryMatch.Groups[1].Value.Trim() : "详情";
        // 只剥最外层 details 与第一个 summary，内层折叠块保留给嵌套渲染
        var body = html;
        var outerOpen = System.Text.RegularExpressions.Regex.Match(body, @"<details[^>]*>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (outerOpen.Success) body = body.Remove(outerOpen.Index, outerOpen.Length);
        var outerClose = body.LastIndexOf("</details>", StringComparison.OrdinalIgnoreCase);
        if (outerClose >= 0) body = body.Remove(outerClose, "</details>".Length);
        var firstSummary = System.Text.RegularExpressions.Regex.Match(body, @"<summary[^>]*>.*?</summary>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        if (firstSummary.Success) body = body.Remove(firstSummary.Index, firstSummary.Length);
        body = body.Trim('\n', '\r', ' ', '\t');

        var expanded = open && !IsPreview;
        var titleBlock = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = FontSize,
            FontFamily = BodyFont,
            Foreground = TextBrush,
            FontWeight = FontWeight.SemiBold,
        };
        if (BodyLineHeight > 0) titleBlock.LineHeight = BodyLineHeight;
        void SetTitle()
        {
            titleBlock.Inlines!.Clear();
            titleBlock.Inlines.Add(new Run(expanded ? "▼ " : "▶ ") { FontFamily = BodyFont, Foreground = BrandBrush });
            AppendInlines(titleBlock.Inlines, title, allowLinks: false);
        }
        SetTitle();
        var header = SmallButton(titleBlock);
        header.HorizontalAlignment = HorizontalAlignment.Stretch;
        header.HorizontalContentAlignment = HorizontalAlignment.Left;
        header.Padding = new Thickness(2, 4);
        var bodyView = NestedMarkdown(body, FontSize);
        bodyView.IsVisible = expanded;
        header.Click += (_, _) =>
        {
            expanded = !expanded;
            bodyView.IsVisible = expanded;
            SetTitle();
        };
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(header);
        if (body.Length > 0) stack.Children.Add(bodyView);
        return new Border
        {
            BorderBrush = DividerBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6),
            Child = stack,
        };
    }

    private static readonly HashSet<string> HtmlBlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "center", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "ul", "ol", "li",
        "hr", "table", "pre", "script", "style", "section", "article", "header", "footer", "main",
        "aside", "figure", "figcaption", "address", "dl", "dt", "dd", "form", "fieldset", "details",
    };

    private static bool TryHtmlBlockTag(string trimmed, out string tag)
    {
        tag = "";
        if (trimmed.Length < 3 || trimmed[0] != '<' || !char.IsLetter(trimmed[1])) return false;
        var i = 1;
        while (i < trimmed.Length && (char.IsLetterOrDigit(trimmed[i]) || trimmed[i] == '-')) i++;
        tag = trimmed[1..i].ToLowerInvariant();
        return HtmlBlockTags.Contains(tag) && (i >= trimmed.Length || trimmed[i] is '>' or ' ' or '\t' or '/');
    }

    /// <summary>HTML 块渲染：转成等价 Markdown 再走现有块渲染（表格/列表/引用/标题复用同一套），
    /// center 居中、div 颜色等 Markdown 表达不了的用嵌套视图属性补。script/style 整块丢弃。</summary>
    private Control? HtmlBlock(string html)
    {
        var trimmed = html.TrimStart();
        if (TryHtmlBlockTag(trimmed, out var outer) && outer is "script" or "style") return null;
        if (outer == "hr") return new Border { Height = 1, Background = DividerBrush, Margin = new Thickness(0, 4, 0, 4) };

        var alignCenter = outer == "center";
        var outerColor = (IBrush?)null;
        var outerBg = (IBrush?)null;
        var innerHtml = html;
        {
            var openEnd = html.IndexOf('>');
            var closeStart = html.LastIndexOf("</" + outer, StringComparison.OrdinalIgnoreCase);
            if (openEnd > 0 && closeStart > openEnd)
            {
                var attrs = html[..openEnd];
                if (attrs.Contains("text-align:center", StringComparison.OrdinalIgnoreCase) ||
                    attrs.Contains("text-align: center", StringComparison.OrdinalIgnoreCase) ||
                    attrs.Contains("align=\"center\"", StringComparison.OrdinalIgnoreCase))
                    alignCenter = true;
                outerBg = ParseStyleColor(attrs, "background-color") ?? ParseStyleColor(attrs, "background");
                // 作者色与背景同色不可见时丢弃，回落主题文字色（浅色模式近白字白底）
                outerColor = VisibleAuthorColor(ParseStyleColor(attrs, "color"), outerBg);
                if (outer is "center" or "div" or "section" or "article" or "main" or "aside" or "figure" or "form" or "fieldset")
                    innerHtml = html[(openEnd + 1)..closeStart];
            }
        }
        var md = HtmlToMarkdown(innerHtml);
        if (md.Trim().Length == 0) return null;
        var view = NestedMarkdown(md, FontSize);
        if (outerColor is not null) view.Foreground = outerColor;
        if (alignCenter)
        {
            foreach (var tb in view.GetVisualDescendants().OfType<TextBlock>())
                tb.TextAlignment = TextAlignment.Center;
            view.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        // 作者给了背景就一并渲染（深色卡片配浅字才成立），只给字色不给背景时上面已做可见性兜底
        if (outerBg is not null)
            return new Border { Background = outerBg, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8), Child = view };
        return view;
    }

    /// <summary>HTML 转 Markdown（块级结构）：标题/段落/列表（嵌套+ol 起始号）/引用/表格（对齐）/pre/hr/dl；
    /// 行内标签原样保留交给行内解析（b/i/a/span 颜色/sub/sup/mark 等）；script/style/注释剥掉。</summary>
    private static string HtmlToMarkdown(string html)
    {
        var sb = new StringBuilder();
        var listStack = new List<(bool Ordered, int Next)>();
        var quoteDepth = 0;
        var inTable = false;
        var tableRows = new List<List<(string Text, string Align, bool Header)>>();
        List<(string, string, bool)>? curRow = null;
        var cellBuf = new StringBuilder();
        var cellAlign = ""; var cellHeader = false; var inCell = false;
        string? preBuf = null;

        void NewLine(int count = 1)
        {
            var trailing = 0;
            for (var k = sb.Length - 1; k >= 0 && sb[k] == '\n'; k--) trailing++;
            for (var k = trailing; k < count; k++) sb.Append('\n');
        }
        void AppendText(string text)
        {
            if (preBuf is not null) { preBuf += System.Net.WebUtility.HtmlDecode(text); return; }
            if (inCell) { cellBuf.Append(text); return; }
            if (text.Trim().Length == 0 && (sb.Length == 0 || sb[^1] == '\n')) return;
            if (quoteDepth > 0 && (sb.Length == 0 || sb[^1] == '\n'))
                sb.Append(string.Concat(Enumerable.Repeat("> ", quoteDepth)));
            sb.Append(text);
        }

        var i = 0;
        while (i < html.Length)
        {
            var lt = html.IndexOf('<', i);
            if (lt < 0) { AppendText(html[i..]); break; }
            if (lt > i) AppendText(html[i..lt]);
            if (html.AsSpan(lt).StartsWith("<!--", StringComparison.Ordinal))
            {
                var commentEnd = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                i = commentEnd < 0 ? html.Length : commentEnd + 3;
                continue;
            }
            var gt = html.IndexOf('>', lt);
            if (gt < 0) { AppendText(html[lt..]); break; }
            var tagRaw = html[(lt + 1)..gt].Trim();
            i = gt + 1;
            var closing = tagRaw.StartsWith('/');
            if (closing) tagRaw = tagRaw[1..].TrimStart();
            if (tagRaw.EndsWith('/')) tagRaw = tagRaw[..^1].TrimEnd();
            var sp = tagRaw.IndexOfAny([' ', '\t', '\n']);
            var tag = (sp >= 0 ? tagRaw[..sp] : tagRaw).ToLowerInvariant();
            var attrs = sp >= 0 ? tagRaw[(sp + 1)..] : "";
            if (tag.Length == 0 || !char.IsLetter(tag[0])) { AppendText(html[lt..(gt + 1)]); continue; }

            if (tag is "script" or "style")
            {
                if (!closing)
                {
                    var closeIdx = html.IndexOf("</" + tag, i, StringComparison.OrdinalIgnoreCase);
                    if (closeIdx >= 0)
                    {
                        var closeGt = html.IndexOf('>', closeIdx);
                        i = closeGt < 0 ? html.Length : closeGt + 1;
                    }
                    else i = html.Length;
                }
                continue;
            }
            if (preBuf is not null && tag != "pre") continue;
            switch (tag)
            {
                case "br": AppendText("\n"); break;
                case "hr": NewLine(2); sb.Append("---"); NewLine(2); break;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    if (!closing) { NewLine(2); sb.Append('#', tag[1] - '0').Append(' '); }
                    else NewLine(2);
                    break;
                case "p" or "div" or "section" or "article" or "header" or "footer" or "main" or "aside"
                    or "figure" or "figcaption" or "address" or "form" or "fieldset" or "center":
                    NewLine(2);
                    break;
                case "blockquote":
                    if (!closing) { NewLine(2); quoteDepth++; }
                    else { quoteDepth = Math.Max(0, quoteDepth - 1); NewLine(2); }
                    break;
                case "ul" or "ol":
                    if (!closing)
                    {
                        var start = 1;
                        var startMatch = System.Text.RegularExpressions.Regex.Match(attrs, @"start\s*=\s*[""']?(\d+)",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (startMatch.Success) int.TryParse(startMatch.Groups[1].Value, out start);
                        listStack.Add((tag == "ol", start));
                        if (listStack.Count == 1) NewLine(2);
                    }
                    else
                    {
                        if (listStack.Count > 0) listStack.RemoveAt(listStack.Count - 1);
                        NewLine(listStack.Count == 0 ? 2 : 1);
                    }
                    break;
                case "li":
                    if (!closing)
                    {
                        NewLine(1);
                        sb.Append(' ', Math.Max(0, listStack.Count - 1) * 4);
                        if (listStack.Count > 0 && listStack[^1].Ordered)
                        {
                            sb.Append(listStack[^1].Next).Append(". ");
                            listStack[^1] = (true, listStack[^1].Next + 1);
                        }
                        else sb.Append("- ");
                    }
                    break;
                case "input":
                    if (attrs.Contains("checkbox", StringComparison.OrdinalIgnoreCase))
                        AppendText(attrs.Contains("checked", StringComparison.OrdinalIgnoreCase) ? "[x] " : "[ ] ");
                    break;
                case "dl": NewLine(2); break;
                case "dt": if (!closing) { NewLine(1); sb.Append("**"); } else { sb.Append("**"); NewLine(1); } break;
                case "dd": if (!closing) { NewLine(1); sb.Append("- "); } break;
                case "pre":
                    if (!closing) preBuf = "";
                    else
                    {
                        NewLine(2);
                        sb.Append("```\n").Append((preBuf ?? "").Trim('\n')).Append("\n```");
                        preBuf = null;
                        NewLine(2);
                    }
                    break;
                case "table":
                    if (!closing) { inTable = true; tableRows.Clear(); }
                    else
                    {
                        inTable = false;
                        if (tableRows.Count > 0)
                        {
                            NewLine(2);
                            var cols = tableRows.Max(r => r.Count);
                            for (var r = 0; r < tableRows.Count; r++)
                            {
                                sb.Append("| ");
                                for (var c = 0; c < cols; c++)
                                    sb.Append(c < tableRows[r].Count ? tableRows[r][c].Text.Trim().Replace("|", "\\|") : "").Append(" | ");
                                NewLine(1);
                                if (r == 0)
                                {
                                    sb.Append("| ");
                                    for (var c = 0; c < cols; c++)
                                    {
                                        var align = c < tableRows[0].Count ? tableRows[0][c].Align : "";
                                        sb.Append(align switch { "center" => ":---:", "right" => "---:", _ => "---" }).Append(" | ");
                                    }
                                    NewLine(1);
                                }
                            }
                            NewLine(1);
                        }
                    }
                    break;
                case "tr":
                    if (inTable)
                    {
                        if (!closing) curRow = new List<(string, string, bool)>();
                        else if (curRow is not null) { tableRows.Add(curRow); curRow = null; }
                    }
                    break;
                case "td" or "th":
                    if (inTable && curRow is not null)
                    {
                        if (!closing)
                        {
                            inCell = true; cellBuf.Clear(); cellHeader = tag == "th";
                            cellAlign = attrs.Contains("center", StringComparison.OrdinalIgnoreCase) ? "center"
                                : attrs.Contains("right", StringComparison.OrdinalIgnoreCase) ? "right" : "";
                        }
                        else
                        {
                            inCell = false;
                            curRow.Add((cellBuf.ToString().Replace("\n", " "), cellAlign, cellHeader));
                        }
                    }
                    break;
                case "thead" or "tbody" or "tfoot" or "caption":
                    if (tag == "caption" && !closing) NewLine(2);
                    break;
                default:
                    if (inCell) cellBuf.Append('<').Append(closing ? "/" : "").Append(tagRaw).Append('>');
                    else AppendText("<" + (closing ? "/" : "") + tagRaw + ">");
                    break;
            }
        }
        if (preBuf is not null) { NewLine(2); sb.Append("```\n").Append(preBuf.Trim('\n')).Append("\n```"); }
        return sb.ToString();
    }

    /// <summary>从 style/属性里取颜色并校验（#hex / rgb() / 常见色名），非法返回 null 忽略。</summary>
    private static IBrush? ParseStyleColor(string attrs, string property)
    {
        var m = System.Text.RegularExpressions.Regex.Match(attrs,
            @"(?<![-\w])" + property + @"\s*[:=]\s*[""']?\s*([^;""']+)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        return TryParseCssColor(m.Groups[1].Value.Trim(), out var brush) ? brush : null;
    }

    private static bool TryParseCssColor(string value, out IBrush brush)
    {
        brush = Brushes.Transparent;
        var v = value.Trim().ToLowerInvariant();
        var rgb = System.Text.RegularExpressions.Regex.Match(v, @"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})");
        if (rgb.Success)
        {
            brush = new SolidColorBrush(Color.FromRgb(
                byte.Parse(rgb.Groups[1].Value), byte.Parse(rgb.Groups[2].Value), byte.Parse(rgb.Groups[3].Value)));
            return true;
        }
        if (System.Text.RegularExpressions.Regex.IsMatch(v, @"^#[0-9a-f]{3,8}$") &&
            Color.TryParse(v, out var hexColor))
        { brush = new SolidColorBrush(hexColor); return true; }
        var named = new Dictionary<string, string>
        {
            ["red"] = "#FF0000", ["blue"] = "#0000FF", ["green"] = "#008000", ["orange"] = "#FFA500",
            ["purple"] = "#800080", ["pink"] = "#FFC0CB", ["yellow"] = "#FFFF00", ["gray"] = "#808080",
            ["grey"] = "#808080", ["black"] = "#000000", ["white"] = "#FFFFFF", ["brown"] = "#A52A2A",
            ["cyan"] = "#00FFFF", ["magenta"] = "#FF00FF", ["lime"] = "#00FF00", ["navy"] = "#000080",
            ["teal"] = "#008080", ["gold"] = "#FFD700", ["silver"] = "#C0C0C0",
        };
        if (named.TryGetValue(v, out var hex) && Color.TryParse(hex, out var namedColor))
        { brush = new SolidColorBrush(namedColor); return true; }
        return false;
    }

    /// <summary>作者显式颜色的可见性兜底：与背景（作者背景优先，否则当前主题底色）对比度太低
    /// （如浅色模式里作者为深色底写的近白字、背景又没渲染出来）时返回 null，调用方回落主题文字色。
    /// 对比度够的作者色原样保留。真机截图 2026-12-15：浅色详情 HTML 正文全白字。</summary>
    private IBrush? VisibleAuthorColor(IBrush? color, IBrush? background = null)
    {
        if (color is not SolidColorBrush fg) return color;
        var bg = background is SolidColorBrush b ? b.Color
            : ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light ? Colors.White : Color.Parse("#0C1214");
        static double Lum(Color c)
        {
            static double F(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B);
        }
        var l1 = Lum(fg.Color); var l2 = Lum(bg);
        var ratio = (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
        return ratio >= 2.2 ? color : null;
    }

    /// <summary>抽走链接引用定义行 [id]: url 与注释 [文本]: #（定义不渲染，引用处按 id 查）。
    /// 只认整行定义且目标是 #锚点/带 scheme/域名形态，避免把普通「[说明]: 文字」行误吞。代码块内不抽。</summary>
    private static string[] ExtractLinkRefDefinitions(string[] lines, out Dictionary<string, string> refs)
    {
        refs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<string>(lines.Length);
        var inFence = false; var fch = '\0'; var flen = 0;
        foreach (var line in lines)
        {
            if (inFence)
            {
                kept.Add(line);
                if (IsFenceClose(line, fch, flen)) inFence = false;
                continue;
            }
            if (TryFenceOpen(line, out fch, out flen, out _)) { inFence = true; kept.Add(line); continue; }
            if (TryLinkRefDefinition(line, out var id, out var url))
            {
                if (!refs.ContainsKey(id)) refs[id] = url;
                continue;
            }
            kept.Add(line);
        }
        return kept.ToArray();
    }

    private static bool TryLinkRefDefinition(string line, out string id, out string url)
    {
        id = ""; url = "";
        var indent = LeadingSpaces(line);
        if (indent > 3) return false;
        var t = line[indent..].TrimEnd();
        if (!t.StartsWith('[') || t.StartsWith("[^", StringComparison.Ordinal)) return false;
        var close = t.IndexOf("]:", StringComparison.Ordinal);
        if (close <= 1) return false;
        id = NormalizeRefId(t[1..close]);
        if (id.Length == 0) return false;
        var rest = t[(close + 2)..].Trim();
        if (rest.Length == 0) return false;
        // 目标 + 可选标题
        string dest;
        if (rest.StartsWith('<'))
        {
            var gt = rest.IndexOf('>');
            if (gt <= 1) return false;
            dest = rest[1..gt];
            rest = rest[(gt + 1)..].Trim();
        }
        else
        {
            var sp = rest.IndexOfAny([' ', '\t']);
            dest = sp >= 0 ? rest[..sp] : rest;
            rest = sp >= 0 ? rest[(sp + 1)..].Trim() : "";
        }
        if (rest.Length > 0 && !(rest.Length >= 2 && rest[0] is '"' or '\'' or '(' && rest[^1] is '"' or '\'' or ')'))
            return false;
        if (!TryNormalizeLinkDest(dest, out url)) return false;
        return true;
    }

    private static string NormalizeRefId(string id) =>
        string.Join(" ", id.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <summary>链接目标归一：带 scheme 原样、#锚点原样、www./域名形态补 https://、mailto:/tel: 原样；其余不认。</summary>
    private static bool TryNormalizeLinkDest(string dest, out string url)
    {
        url = "";
        var u = dest.Trim();
        if (u.Length == 0) return false;
        if (u.StartsWith('<') && u.EndsWith('>') && u.Length > 2) u = u[1..^1];
        u = System.Net.WebUtility.HtmlDecode(u);
        if (u.Contains(' ') || u.Contains('\n')) return false;
        if (HasUriScheme(u) || u.StartsWith('#') ||
            u.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            u.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
        { url = u; return true; }
        // 无协议域名：www.yhchat.com/c/p/29935、yhchat.com/path（教程里大量这种写法）
        var host = u.Split('/')[0];
        if (host.Contains('.') && host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-') &&
            host.Split('.').Last() is { Length: >= 2 } tld && tld.All(char.IsLetter))
        { url = "https://" + u; return true; }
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
        if (IsDivider(tr)) return true;
        if (IsDetailsStart(tr)) return true;
        if (IsHtmlDocShellStart(tr, out _)) return true;
        if (TryHtmlBlockTag(tr, out _)) return true;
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
        // 末尾装饰 #（## 标题 ##）剥掉；紧贴文字的 #tag 不剥
        var hashRun = 0;
        while (hashRun < text.Length && text[text.Length - 1 - hashRun] == '#') hashRun++;
        if (hashRun > 0 && (hashRun == text.Length || text[text.Length - 1 - hashRun] is ' ' or '\t'))
            text = text[..(text.Length - hashRun)].TrimEnd();
        return text.Length > 0;
    }

    private static bool TryImage(string trimmed, out string alt, out string url)
    {
        alt = ""; url = "";
        if (!trimmed.StartsWith("![", StringComparison.Ordinal)) return false;
        // 整行图片：图片标记必须占满整行，后面还跟着文字时交给段落拆分（否则后面的文字会被吞掉）。
        // 图片只认 http(s)：yunhu:// 这类内部链接不是图片，返回 false 让段落按行内处理（显示 alt 文本）。
        return TryLink(trimmed, 1, out alt, out url) && IsHttpUrl(url) && LinkEnd(trimmed, 1) == trimmed.Length;
    }

    /// <summary>图片只认 http(s)：云湖内部深链（yunhu://...）不是图片，下不下来，绝不能进 ImageBlock。</summary>
    private static bool IsHttpUrl(string u) =>
        u.StartsWith("http://", StringComparison.Ordinal) || u.StartsWith("https://", StringComparison.Ordinal);

    /// <summary>
    /// 把一行按图片标记切成段：文本段（Text）与图片段（Url != null）。
    /// 行里没有任何图片标记返回 false。图片标记两种写法都认：标准 ![](url)，以及带空格的 ![] (url)（仅作容错）。
    /// </summary>
    private static bool SplitImageLine(string line, out List<(string Text, string Alt, string? Url, string? LinkUrl)> segments)
    {
        segments = new List<(string, string, string?, string?)>();
        var found = false;
        var textStart = 0;
        var i = 0;
        while (i < line.Length)
        {
            // HTML 图片 <img src="..."> 也拆成图片块（部分客户端发帖会带）；只认 http(s)，内部链接不进图片块。
            if (line[i] == '<' && HtmlImg.Match(line, i) is { Success: true } hm && hm.Index == i)
            {
                var close = line.IndexOf('>', i + hm.Length - 1);
                var src = System.Net.WebUtility.HtmlDecode(hm.Groups[1].Value);
                if (close > 0 && IsHttpUrl(src))
                {
                    if (i > textStart) segments.Add((line[textStart..i], "", null, null));
                    segments.Add(("", "", src, null));
                    found = true;
                    i = close + 1;
                    textStart = i;
                    continue;
                }
            }
            // 图片标记：只认 http(s) 才拆成图片块；yunhu:// 这类内部链接不拆，留在文本段里，
            // 段落渲染时按行内图片降级显示 alt 文本（绝不能把后面的正文一起拖垮）。
            // 嵌套链接 [![alt](img)](url)：点图跳外链，图片照常成块
            if (line[i] == '[' && i + 2 < line.Length && line[i + 1] == '!' && line[i + 2] == '[' &&
                TryLink(line, i + 2, out var nAlt, out var nImg) && IsHttpUrl(nImg) &&
                LinkEnd(line, i + 2) < line.Length && line[LinkEnd(line, i + 2)] == ']' &&
                TryLink(line, i, out _, out var nLink))
            {
                if (i > textStart) segments.Add((line[textStart..i], "", null, null));
                segments.Add(("", nAlt, nImg, nLink));
                found = true;
                i = LinkEnd(line, i);
                textStart = i;
                continue;
            }
            if (line[i] == '!' && i + 1 < line.Length && line[i + 1] == '[' &&
                TryLink(line, i + 1, out var alt, out var url) && IsHttpUrl(url))
            {
                if (i > textStart) segments.Add((line[textStart..i], "", null, null));
                segments.Add(("", alt, url, null));
                found = true;
                i = LinkEnd(line, i + 1);
                textStart = i;
                continue;
            }
            i++;
        }
        if (!found) return false;
        if (textStart < line.Length) segments.Add((line[textStart..], "", null, null));
        return true;
    }

    private static bool TryListItem(string line, out int indent, out bool ordered, out string num, out string text)
    {
        indent = 0; ordered = false; num = ""; text = "";
        var i = 0;
        while (i < line.Length && line[i] == ' ') i++;
        // 缩进层级：2/3/4 空格都算一级嵌套（教程两种规格混用），6-8 空格二级，依此类推
        indent = i == 0 ? 0 : Math.Max(1, (i + 2) / 4);
        if (i >= line.Length) return false;
        var rest = line[i..];
        if (rest.Length >= 2 && rest[0] is '-' or '*' or '+' && rest[1] is ' ' or '\t')
        {
            text = rest[1..].Trim();
            return text.Length > 0;
        }
        var d = 0;
        while (d < rest.Length && rest[d] >= '0' && rest[d] <= '9') d++;
        if (d > 0 && d <= 9 && d < rest.Length && rest[d] is '.' or ')' && d + 1 < rest.Length && rest[d + 1] is ' ' or '\t')
        {
            ordered = true;
            num = rest[..d];
            text = rest[(d + 1)..].Trim();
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
        if (!CodeHighlighter.TryHighlight(tb.Inlines!, code, info, MonoFont, ActualThemeVariant != Avalonia.Styling.ThemeVariant.Light))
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
        // 行号：4 行起显示，3 行及以内不显示；行号列在横滚区外固定，折行续行不占号
        // （代码不自动换行，续行问题不存在）；复制走原文不带行号。
        var showNumbers = lines.Length >= 4;
        TextBlock? gutter = null;
        Control CodeArea(string text, int count)
        {
            var scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Padding = new Thickness(showNumbers ? 8 : 12, 0, 12, 10),
                Content = CodeText(text, info, size),
            };
            if (!showNumbers) return scroller;
            gutter = new TextBlock
            {
                FontFamily = MonoFont, FontSize = size, LineHeight = Math.Round(size * 1.5),
                Foreground = SecondaryBrush, Opacity = 0.7, TextAlignment = TextAlignment.Right,
                Text = string.Join("\n", Enumerable.Range(1, count)),
            };
            var dock = new DockPanel();
            var gutterBorder = new Border
            {
                Padding = new Thickness(10, 0, 8, 10),
                BorderBrush = DividerBrush, BorderThickness = new Thickness(0, 0, 1, 0),
                Child = gutter,
            };
            DockPanel.SetDock(gutterBorder, Dock.Left);
            dock.Children.Add(gutterBorder);
            dock.Children.Add(scroller);
            return dock;
        }
        var codeArea = CodeArea(collapsedCode, collapsible ? CollapseCodeLines : lines.Length);

        // 语言标右上角，复制紧随其右
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(12, 4, 4, 2) };
        var langLabel = new TextBlock
        {
            Text = label.Length > 0 ? label : Loc.T("md.code"),
            FontSize = 12, FontFamily = BodyFont, Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(langLabel, 1);
        header.Children.Add(langLabel);
        var copyText = new TextBlock { Text = Loc.T("md.copy"), FontSize = 12, FontFamily = BodyFont, Foreground = LinkBrush };
        var copy = SmallButton(copyText);
        Grid.SetColumn(copy, 2);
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
        stack.Children.Add(codeArea);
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
                var idx = stack.Children.IndexOf(codeArea);
                codeArea = CodeArea(expanded ? code : collapsedCode, expanded ? lines.Length : CollapseCodeLines);
                stack.Children[idx] = codeArea;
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

    private Control ImageBlock(string url, string alt, string? linkUrl = null, double fixedHeight = 0)
    {
        // 加载中/失败必须有占位高度：旧版 Image 未加载时高度 0，发帖预览切过去只剩一个空胶囊轮廓，
        // 用户以为图片预览不了（2026-12-14 真机截图）；云湖图床慢，加载期长，占位不能省。
        var border = new Border
        {
            CornerRadius = new CornerRadius(12), ClipToBounds = true,
            Background = RaisedBrush, MinHeight = fixedHeight > 0 ? fixedHeight : 180,
        };
        if (fixedHeight > 0) border.Height = fixedHeight;
        var img = new Image
        {
            MaxHeight = fixedHeight > 0 ? fixedHeight : 320,
            Stretch = fixedHeight > 0 ? Stretch.UniformToFill : Stretch.Uniform,
        };
        if (fixedHeight > 0) img.Height = fixedHeight;
        var placeholder = new TextBlock
        {
            Text = Loc.T("md.imageLoading"), FontSize = 14, FontFamily = BodyFont,
            Foreground = SecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(16),
        };
        void UpdatePlaceholder()
        {
            var loaded = img.Source is not null;
            placeholder.IsVisible = !loaded;
            placeholder.Text = RemoteImage.GetLoadFailed(img) ? Loc.T("md.imageFailedRetry") : Loc.T("md.imageLoading");
            border.MinHeight = loaded && fixedHeight <= 0 ? 0 : fixedHeight > 0 ? fixedHeight : 180;
            border.Background = loaded ? null : RaisedBrush;
        }
        img.PropertyChanged += (_, e) =>
        {
            if (e.Property == Image.SourceProperty || e.Property == RemoteImage.LoadFailedProperty)
                UpdatePlaceholder();
        };
        // 详情 / 评论内联图按 1440 宽解码：云湖原图常 4000px+，不限宽一张就几十 MB（闪退排查头号嫌疑）
        RemoteImage.SetDecodeWidth(img, 1440);
        RemoteImage.SetUrl(img, url);
        UpdatePlaceholder();
        if (alt.Length > 0) ToolTip.SetTip(img, alt);
        border.Child = new Panel { Children = { img, placeholder } };
        // 命令在点按时才读取，绑定晚于 Text 到达也没关系
        border.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        border.Tapped += (_, e) =>
        {
            // 加载失败：点占位重试（重置 Url 触发 RemoteImage 重新加载），不进查看器/外链
            if (RemoteImage.GetLoadFailed(img))
            {
                RemoteImage.SetUrl(img, null);
                RemoteImage.SetUrl(img, url);
                UpdatePlaceholder();
                e.Handled = true;
                return;
            }
            // 嵌套链接 [![alt](img)](url)：点图跳外链（云湖深链走 LinkTapCommand），不进图片查看器
            if (linkUrl is not null)
            {
                if (linkUrl.StartsWith("yunhu://", StringComparison.OrdinalIgnoreCase) &&
                    LinkTapCommand is { } lcmd && lcmd.CanExecute(linkUrl)) lcmd.Execute(linkUrl);
                else OpenLink(linkUrl);
                e.Handled = true;
                return;
            }
            if (ImageTapCommand is { } cmd && cmd.CanExecute(url)) { cmd.Execute(url); e.Handled = true; }
        };
        return border;
    }

    private Control ListItem(int indent, bool ordered, string num, string text, List<string> continuation, int depth)
    {
        var panel = new DockPanel { Margin = new Thickness(indent * 16, 0, 0, 0) };
        // 任务列表 - [x] / - [ ]：复选框标记（只读展示，勾选状态来自原文）
        bool? task = null;
        if (!ordered && text.Length >= 3 && text[0] == '[' && text[2] == ']' &&
            (text.Length == 3 || text[3] is ' ' or '\t'))
        {
            if (text[1] is 'x' or 'X') task = true;
            else if (text[1] == ' ') task = false;
            if (task is not null) text = text[3..].TrimStart();
        }
        Control marker = task is { } done
            ? new CheckBox
            {
                IsChecked = done,
                IsEnabled = false,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Top,
            }
            : new TextBlock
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
            // 脚注上标标记（预处理换好的私用区字符包编号）：渲染成品牌色小号 [N] 上标，可点跳脚注区
            if (c == MarkdownFootnotes.MarkerStart)
            {
                var end = text.IndexOf(MarkdownFootnotes.MarkerEnd, i + 1);
                if (end > i + 1 && int.TryParse(text[(i + 1)..end], out var fn))
                {
                    Flush();
                    inlines.Add(FootnoteRefInline(fn));
                    i = end + 1;
                    continue;
                }
            }
            // 行内公式 $...$（$$...$$ 在段落内也认）；代码块/行内代码里的 $ 不进这里，\$ 走转义。
            // 货币防误认：内容纯数字/金额、首尾空格、无闭合都不算公式。
            if (c == '$' && TryInlineMath(text, i, out var mathLatex, out var mathEnd))
            {
                Flush();
                inlines.Add(MathInline(mathLatex, text[i..mathEnd]));
                i = mathEnd;
                continue;
            }
            // 转义
            if (c == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1])) { plain.Append(text[i + 1]); i += 2; continue; }
            // 行内代码：`code` 与 ``含`反引号``（同长反引号串配对，内容换行折成空格）
            if (c == '`')
            {
                var run = 0;
                while (i + run < text.Length && text[i + run] == '`') run++;
                var close = FindCodeSpanClose(text, i + run, run);
                if (close > i + run)
                {
                    Flush();
                    var code = text[(i + run)..close].Replace('\n', ' ');
                    if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Trim().Length > 0)
                        code = code[1..^1];
                    inlines.Add(new Run(code) { FontFamily = MonoFont, Foreground = LinkBrush });
                    i = close + run;
                    continue;
                }
                plain.Append('`', run);
                i += run;
                continue;
            }
            // 图片行内：只显示 alt 文字（目标是裸编号时也一样，破图不留 ![alt](1) 碎片）
            if (c == '!' && i + 1 < text.Length && text[i + 1] == '[' && (TryLink(text, i + 1, out var alt, out _) || TryBareReference(text, i + 1, out alt)))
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
            // 引用链接 [text][id] / [text][] / [id]（定义行已抽走，注释 [文本]: # 同形）
            if (allowLinks && c == '[' && TryReferenceLink(text, i, out var refDisplay, out var refUrl, out var refEnd))
            {
                Flush();
                inlines.Add(LinkInline(refDisplay, refUrl));
                i = refEnd;
                continue;
            }
            // 空目标链接 [text]()：脚注示例里常见，只显链接文字（链接色、不可点），不把 []( ) 碎片留在正文
            if (allowLinks && c == '[' && ScanLink(text, i, out var eClose, out var eParen, out var eDest) &&
                eDest.Trim().Length == 0 && eClose > i + 1)
            {
                Flush();
                var span = new Span { Foreground = LinkBrush };
                AppendInlines(span.Inlines, text[(i + 1)..eClose], allowLinks: false);
                inlines.Add(span);
                i = eParen + 1;
                continue;
            }
            // 裸引用 [text](1)：云湖帖子里常见的引用/脚注标记，目标是裸编号、没有 scheme，
            // 不是可点链接——渲染成普通文本（内层链接照常解析），不把 [ 和 ](1) 裸留在正文里。
            if (allowLinks && c == '[' && TryBareReference(text, i, out var refText))
            {
                Flush();
                AppendInlines(inlines, refText, allowLinks);
                i = LinkEnd(text, i);
                continue;
            }
            // 角括号自动链接 <https://example.com> / <yunhu://post-detail?id=1> / <a@b.com>
            if (allowLinks && c == '<' && i + 1 < text.Length)
            {
                var close = text.IndexOf('>', i + 1);
                if (close > i + 1)
                {
                    var aUrl = text[(i + 1)..close];
                    if (!aUrl.Contains(' ') && !aUrl.Contains('\n') && !aUrl.Contains('<') &&
                        (HasUriScheme(aUrl) || (aUrl.Contains('@') && aUrl.Contains('.'))))
                    {
                        Flush();
                        inlines.Add(LinkInline(aUrl, aUrl.Contains('@') && !HasUriScheme(aUrl) ? "mailto:" + aUrl : aUrl));
                        i = close + 1;
                        continue;
                    }
                }
            }
            // 行内 HTML：<br> 换行、<b>/<strong>/<i>/<em>/<u>/<s>/<del>/<code> 格式、<a href> 链接，其余标签剥掉不露
            if (c == '<' && TryInlineHtml(text, i, allowLinks, out var htmlInline, out var htmlEnd))
            {
                Flush();
                if (htmlInline is not null) inlines.Add(htmlInline);
                i = htmlEnd;
                continue;
            }
            // 裸 URL 自动成链接：括号按深度平衡（维基百科式 URL 不会被截断），
            // 尾部去掉中英文标点（。 ， ； ： ！ ？ 、 ）等，不把句号/逗号吞进链接。
            if (allowLinks && IsUrlStart(text, i))
            {
                var end = ScanBareUrlEnd(text, i);
                var url = text[i..end];
                if (url.Length > 8 && TryNormalizeLinkDest(url, out var normUrl))
                {
                    Flush();
                    inlines.Add(LinkInline(url, normUrl));
                    i = end;
                    continue;
                }
            }
            // 删除线 ~单波浪~ / ~~双波浪~~、粗体 **、斜体 *、粗斜体 ***、下划线版 __/_/___
            // 分隔符串感知解析：单 * 开头不会被当 ** 跨段吞字（旧漏渲染根因）
            if (c is '*' or '_' or '~' && TryParseDelimiter(text, i, allowLinks, out var delimInline, out var delimEnd))
            {
                Flush();
                inlines.Add(delimInline);
                i = delimEnd;
                continue;
            }
            // HTML 实体 &amp; &lt; &nbsp; 等
            if (c == '&' && TryEntity(text, i, out var entity, out var entityEnd))
            {
                plain.Append(entity);
                i = entityEnd;
                continue;
            }
            plain.Append(c);
            i++;
        }
        Flush();
    }

    /// <summary>行内公式扫描：$...$ / $$...$$，内容不跨行、首尾非空格、非纯金额数字。</summary>
    private static bool TryInlineMath(string text, int start, out string latex, out int end)
    {
        latex = ""; end = start;
        var dbl = start + 1 < text.Length && text[start + 1] == '$';
        var open = start + (dbl ? 2 : 1);
        if (open >= text.Length || char.IsWhiteSpace(text[open])) return false;
        var close = dbl ? text.IndexOf("$$", open, StringComparison.Ordinal)
                        : text.IndexOf('$', open);
        if (close <= open) return false;
        var content = text[open..close];
        if (content.Contains('\n') || char.IsWhiteSpace(content[^1])) return false;
        // 纯金额（$5、$1,000.50）不算公式；含字母/命令/运算符才算
        if (!content.Any(ch => char.IsLetter(ch) || ch == '\\')) return false;
        latex = content.Trim();
        end = close + (dbl ? 2 : 1);
        return latex.Length > 0;
    }

    /// <summary>公式控件（CSharpMath 原生排版）；语法错误返回 null，调用方降级原文。</summary>
    private CSharpMath.Avalonia.MathView? TryMathView(string latex, double size)
    {
        try
        {
            var view = new CSharpMath.Avalonia.MathView
            {
                LaTeX = LatexMath.Preprocess(latex),
                FontSize = (float)size,
                DisplayErrorInline = false,
            };
            if (TextBrush is ISolidColorBrush solid) view.TextColor = solid.Color;
            return string.IsNullOrEmpty(view.ErrorMessage) ? view : null;
        }
        catch { return null; }
    }

    private Inline MathInline(string latex, string original)
    {
        var view = TryMathView(latex, FontSize);
        if (view is null) return new Run(original) { FontFamily = BodyFont };
        return new InlineUIContainer { Child = view, BaselineAlignment = BaselineAlignment.Center };
    }

    /// <summary>块级公式：居中、略放大；语法错误降级原文段落。</summary>
    private Control MathBlock(string latex, string original)
    {
        var view = TryMathView(latex, FontSize * 1.15);
        if (view is null) return BodyTextBlock(original, FontSize, FontWeight.Normal);
        view.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border { Child = view, Margin = new Thickness(0, 6, 0, 6), HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    /// <summary>脚注引用上标 [N]：品牌色小字、抬高基线；非预览可点，跳到脚注区对应条目。
    /// 预览里只着色不可点（整卡点击进详情，和链接同规矩）。</summary>
    private Inline FootnoteRefInline(int number)
    {
        var size = Math.Max(10, FontSize * 0.72);
        if (IsPreview)
        {
            var tb = new TextBlock
            {
                Text = $"[{number}]",
                FontFamily = BodyFont,
                FontSize = size,
                Foreground = BrandBrush,
            };
            return new InlineUIContainer { Child = tb, BaselineAlignment = BaselineAlignment.Center };
        }
        var inner = new TextBlock
        {
            Text = $"[{number}]",
            FontSize = size,
            FontFamily = BodyFont,
            Foreground = BrandBrush,
            FontWeight = FontWeight.SemiBold,
        };
        var btn = new Button
        {
            Content = inner,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(1, 0),
            MinWidth = 0,
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = $"footnote-ref:{number}",
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        btn.Click += (_, _) => ScrollToFootnoteTag($"footnote:{number}");
        return new InlineUIContainer { Child = btn, BaselineAlignment = BaselineAlignment.Center };
    }

    /// <summary>普通外链打开钩子（AppServices 注册，读「打开链接」设置决定应用内/浏览器）。
    /// 未注册（探针/桌面独立）时回落系统浏览器。</summary>
    public static System.Action<string>? ExternalLinkOpener;

    private void OpenLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is not ("http" or "https" or "mailto" or "tel")) return;
        if (ExternalLinkOpener is { } opener) { opener(url); return; }
        _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(uri);
    }

    /// <summary>
    /// 行内链接：Avalonia 没有 Hyperlink 内联元素，用 InlineUIContainer 内嵌一个透明按钮
    /// （AiBadge 在帖子卡片里就是这么嵌的）。按钮去掉了最小高度与内边距，不撑高行高。
    /// InlineUIContainer 是原子盒、不能跨行断开：长 URL 整段塞一个盒子会溢出与正文重叠
    /// （2026-12-17 真机报）。长纯文本显示切成 ≤18 字符的小段、每段一个同 URL 按钮，
    /// 文本布局在段间断行；含行内标记的显示文本不切（切了会拆坏标记），保持整段。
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
        Inline MakeChunk(string chunk, bool parseMarkup)
        {
            var inner = new TextBlock
            {
                FontSize = FontSize,
                FontFamily = BodyFont,
                Foreground = LinkBrush,
                TextDecorations = TextDecorations.Underline,
            };
            if (BodyLineHeight > 0) inner.LineHeight = BodyLineHeight;
            if (parseMarkup) AppendInlines(inner.Inlines!, chunk, allowLinks: false);
            else inner.Inlines!.Add(new Run(chunk) { FontFamily = BodyFont });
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
            btn.Click += (_, _) =>
            {
                // 云湖内部深链交给页面处理（跳帖子详情）；http(s) 仍走系统浏览器；其他 scheme 点按无动作。
                if (url.StartsWith("yunhu://", StringComparison.OrdinalIgnoreCase) &&
                    LinkTapCommand is { } cmd && cmd.CanExecute(url)) { cmd.Execute(url); return; }
                OpenLink(url);
            };
            return new InlineUIContainer { Child = btn, BaselineAlignment = BaselineAlignment.Center };
        }
        // URL 里的 _ ~ 是字面字符不是标记，按纯文本切；非 URL 显示含标记才不切
        bool plain = displayText.Contains("://") || displayText.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            || displayText.IndexOfAny(new[] { '*', '_', '~', '`', '[', '<', '$', '\\' }) < 0;
        if (!plain || displayText.Length <= 18) return MakeChunk(displayText, parseMarkup: true);
        var chunks = new Span();
        int pos = 0;
        while (pos < displayText.Length)
        {
            int len = Math.Min(18, displayText.Length - pos);
            if (pos + len < displayText.Length)
            {
                // 优先在标点后断（/ . ? & = - # : ; , 与空格），断点太靠前就硬切
                int best = -1;
                for (int k = pos + 8; k < pos + len; k++)
                    if (displayText[k] is '/' or '.' or '?' or '&' or '=' or '-' or '#' or ':' or ';' or ',' or ' ')
                        best = k + 1;
                if (best > pos) len = best - pos;
            }
            chunks.Inlines.Add(MakeChunk(displayText.Substring(pos, len), parseMarkup: false));
            pos += len;
        }
        return chunks;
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

    private static bool IsEscapable(char c) => c is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or '#' or '+' or '-' or '.' or '!' or '~' or '>' or '$';

    private static bool IsUrlStart(string text, int i) =>
        text.AsSpan(i).StartsWith("https://", StringComparison.Ordinal) ||
        text.AsSpan(i).StartsWith("http://", StringComparison.Ordinal) ||
        text.AsSpan(i).StartsWith("yunhu://", StringComparison.Ordinal) ||
        (text.AsSpan(i).StartsWith("www.", StringComparison.Ordinal) &&
         (i == 0 || char.IsWhiteSpace(text[i - 1]) || char.IsPunctuation(text[i - 1])));

    /// <summary>
    /// 解析 [text](url)，成功返回文本与 URL（目标必须带 scheme，如 https://、yunhu://；没 scheme 的不认）。
    /// 官方嵌图就是标准 <c>![](url)</c>。渲染时图片标记（前面有 !）允许 ] 与 ( 之间有空白
    /// （仅作容错，普通链接仍要求紧贴，避免 "见 [a] (b)" 这类普通文本被误认成链接）。两种写法渲染结果一样。
    /// 括号按深度平衡扫描：URL 里可含括号（维基百科式链接）、链接文本可嵌套方括号；
    /// 支持 [t](url "title") 的可选标题（标题被丢弃，只取 URL）。
    /// 注意：这里只认结构 + scheme，是不是图片由调用方再按 IsHttpUrl 判断——
    /// yunhu:// 这类内部链接当链接渲染（点按走 LinkTapCommand），绝不能进 ImageBlock。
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
        // 目标认带 scheme（https://、yunhu://）、#锚点、mailto:/tel:、无协议域名（www.yhchat.com/c/p/1 补 https://）；
        // 裸编号 [a](1) 仍不认（那是云湖引用标记，走 TryBareReference）。
        if (!TryNormalizeLinkDest(u, out var normalized)) return false;
        linkText = text[(openBracket + 1)..closeBracket];
        var isImage = openBracket > 0 && text[openBracket - 1] == '!';
        if (linkText.Length == 0 && !isImage) return false;
        url = normalized;
        return true;
    }

    /// <summary>裸引用 [text](1)：结构是合法的 [text](dest)，但 dest 是裸编号/标识（无 scheme、无斜杠、无空格），
    /// 不是可点链接（云湖帖子里的引用/脚注标记）。返回 true 时 linkText 为方括号内的原文。</summary>
    private static bool TryBareReference(string text, int openBracket, out string linkText)
    {
        linkText = "";
        if (!ScanLink(text, openBracket, out var closeBracket, out _, out var rawDest)) return false;
        var u = rawDest.Trim();
        var sp = u.IndexOfAny([' ', '\t']);
        if (sp >= 0) u = u[..sp];
        if (u.Contains('\n')) return false;
        if (!IsBareToken(u)) return false;
        linkText = text[(openBracket + 1)..closeBracket];
        if (linkText.Length == 0) return false;
        return true;
    }

    /// <summary>裸标识吗：字母/数字/_/-，1–32 字符（脚注编号、引用 id 之类）；含 scheme、斜杠、空格、点的都不是。</summary>
    private static bool IsBareToken(string u)
    {
        if (u.Length < 1 || u.Length > 32) return false;
        foreach (var ch in u)
            if (!char.IsLetterOrDigit(ch) && ch is not ('_' or '-')) return false;
        return true;
    }

    /// <summary>孤儿括号行吗：整行只有 [ 或 ](裸编号)——多行裸引用的残留首尾，正文里没有可读内容，直接丢弃。
    /// 真链接的收尾 ](https://...) 目标带 scheme/斜杠，不会被误丢。</summary>
    private static bool IsOrphanBracketLine(string line)
    {
        var t = line.Trim();
        if (t == "[") return true;
        if (t.Length >= 4 && t[0] == ']' && t[1] == '(' && t[^1] == ')' && IsBareToken(t[2..^1])) return true;
        return false;
    }

    /// <summary>目标带 scheme 吗（scheme://...，如 https://、yunhu://）：是就认作链接目标；没 scheme 的不认。</summary>
    private static bool HasUriScheme(string u)
    {
        var sep = u.IndexOf("://", StringComparison.Ordinal);
        if (sep < 2) return false;
        if (!char.IsLetter(u[0])) return false;
        for (var i = 1; i < sep; i++)
            if (!char.IsLetterOrDigit(u[i]) && u[i] is not ('+' or '-' or '.')) return false;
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

    /// <summary>找同长反引号串的代码段闭合位置。</summary>
    private static int FindCodeSpanClose(string text, int start, int run)
    {
        var j = start;
        while (j < text.Length)
        {
            if (text[j] != '`') { j++; continue; }
            var m = 0;
            while (j + m < text.Length && text[j + m] == '`') m++;
            if (m == run) return j;
            j += m;
        }
        return -1;
    }

    /// <summary>引用链接 [text][id] / [text][] / [id]，id 查引用定义表。</summary>
    private bool TryReferenceLink(string text, int open, out string display, out string url, out int end)
    {
        display = ""; url = ""; end = open;
        if (_linkRefs is null || _linkRefs.Count == 0) return false;
        var depth = 0; var close = -1;
        for (var i = open + 1; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length) { i++; continue; }
            if (text[i] == '[') depth++;
            else if (text[i] == ']') { if (depth == 0) { close = i; break; } depth--; }
        }
        if (close <= open + 1) return false;
        var label = text[(open + 1)..close];
        if (label.StartsWith('^')) return false;
        // [text][id] / [text][]
        if (close + 1 < text.Length && text[close + 1] == '[')
        {
            var close2 = text.IndexOf(']', close + 2);
            if (close2 >= 0)
            {
                var id2 = text[(close + 2)..close2];
                var key = NormalizeRefId(id2.Length == 0 ? label : id2);
                if (_linkRefs.TryGetValue(key, out var u2))
                { display = label; url = u2; end = close2 + 1; return true; }
                return false;
            }
        }
        // 快捷引用 [id]（后面紧跟 ( 的是普通链接形态，已在前面处理过）
        if (close + 1 < text.Length && text[close + 1] == '(') return false;
        if (_linkRefs.TryGetValue(NormalizeRefId(label), out var u))
        { display = label; url = u; end = close + 1; return true; }
        return false;
    }

    private static bool TryEntity(string text, int open, out string decoded, out int end)
    {
        decoded = ""; end = open;
        var semi = text.IndexOf(';', open + 1);
        if (semi <= open + 1 || semi - open > 12) return false;
        var body = text[(open + 1)..semi];
        if (!body.All(c => char.IsLetterOrDigit(c) || c == '#')) return false;
        var d = System.Net.WebUtility.HtmlDecode(text[open..(semi + 1)]);
        if (d == text[open..(semi + 1)]) return false;
        decoded = d; end = semi + 1;
        return true;
    }

    /// <summary>行内 HTML：&lt;br&gt;、&lt;b&gt;/&lt;strong&gt;/&lt;i&gt;/&lt;em&gt;/&lt;u&gt;/&lt;s&gt;/&lt;del&gt;/&lt;code&gt;、
    /// &lt;a href&gt;、&lt;img alt&gt;；其余标签剥掉只留内文，原始标签不露给用户。</summary>
    private bool TryInlineHtml(string text, int open, bool allowLinks, out Inline? inline, out int end)
    {
        inline = null; end = open;
        var i = open + 1;
        var closing = i < text.Length && text[i] == '/';
        if (closing) i++;
        if (i >= text.Length || !char.IsLetter(text[i])) return false;
        var nameStart = i;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '-')) i++;
        var tag = text[nameStart..i].ToLowerInvariant();
        var gt = text.IndexOf('>', i);
        if (gt < 0) return false;
        var attrs = text[i..gt];
        end = gt + 1;
        if (closing) return true; // 孤立闭合标签剥掉
        if (tag is "script" or "style")
        {
            // 安全：脚本/样式整段丢弃，不执行不显示原文
            var closeIdx = text.IndexOf("</" + tag, end, StringComparison.OrdinalIgnoreCase);
            if (closeIdx >= 0)
            {
                var closeGt = text.IndexOf('>', closeIdx);
                end = closeGt < 0 ? text.Length : closeGt + 1;
            }
            else end = text.Length;
            return true;
        }
        if (tag == "br") { inline = new Run("\n") { FontFamily = BodyFont }; return true; }
        if (tag == "input")
        {
            if (attrs.Contains("checkbox", StringComparison.OrdinalIgnoreCase))
                inline = new Run(attrs.Contains("checked", StringComparison.OrdinalIgnoreCase) ? "☑ " : "☐ ")
                    { FontFamily = BodyFont };
            return true;
        }
        if (tag == "img")
        {
            var altMatch = System.Text.RegularExpressions.Regex.Match(attrs, @"alt\s*=\s*[""']([^""']*)[""']",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (altMatch.Success && altMatch.Groups[1].Value.Length > 0)
                inline = new Run(altMatch.Groups[1].Value) { FontFamily = BodyFont };
            return true;
        }
        if (tag is "b" or "strong" or "i" or "em" or "u" or "s" or "del" or "strike" or "code" or "a"
            or "sub" or "sup" or "mark" or "kbd" or "small" or "big" or "font" or "span" or "ins"
            or "abbr" or "cite" or "dfn" or "var" or "samp" or "tt" or "q")
        {
            var closeTag = "</" + tag + ">";
            var closeIdx = text.IndexOf(closeTag, end, StringComparison.OrdinalIgnoreCase);
            if (closeIdx < 0) return true; // 未闭合：只剥开标签，内文照常解析
            var inner = text[end..closeIdx];
            end = closeIdx + closeTag.Length;
            if (tag == "a")
            {
                var href = System.Text.RegularExpressions.Regex.Match(attrs, @"href\s*=\s*[""']([^""']*)[""']",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (allowLinks && href.Success && TryNormalizeLinkDest(href.Groups[1].Value, out var aUrl))
                { inline = LinkInline(inner, aUrl); return true; }
                var spanA = new Span();
                AppendInlines(spanA.Inlines, inner, allowLinks);
                inline = spanA;
                return true;
            }
            if (tag is "code" or "kbd" or "samp" or "tt")
            {
                var codeSpan = new Span { FontFamily = MonoFont, Foreground = LinkBrush };
                if (tag == "kbd") codeSpan.Background = RaisedBrush;
                AppendInlines(codeSpan.Inlines, inner, allowLinks: false);
                inline = codeSpan;
                return true;
            }
            if (tag is "sub" or "sup")
            {
                var sub = new TextBlock
                {
                    FontSize = Math.Max(10, FontSize * 0.72),
                    FontFamily = BodyFont,
                    Foreground = TextBrush,
                };
                AppendInlines(sub.Inlines!, inner, allowLinks);
                inline = new InlineUIContainer
                {
                    Child = sub,
                    BaselineAlignment = tag == "sub" ? BaselineAlignment.Subscript : BaselineAlignment.Superscript,
                };
                return true;
            }
            Inline wrapped;
            if (tag is "b" or "strong") wrapped = new Bold();
            else if (tag is "i" or "em" or "cite" or "dfn" or "var") wrapped = new Italic();
            else
            {
                var span = new Span();
                switch (tag)
                {
                    case "u" or "ins": span.TextDecorations = TextDecorations.Underline; break;
                    case "s" or "del" or "strike": span.TextDecorations = TextDecorations.Strikethrough; break;
                    case "mark": span.Background = new SolidColorBrush(Color.Parse("#66FDE68A")); break;
                    case "small": span.FontSize = FontSize * 0.85; break;
                    case "big": span.FontSize = FontSize * 1.18; break;
                    case "font":
                        if (VisibleAuthorColor(ParseStyleColor(attrs, "color")) is { } fontColor) span.Foreground = fontColor;
                        break;
                    case "span":
                        var spanBg0 = ParseStyleColor(attrs, "background-color");
                        if (VisibleAuthorColor(ParseStyleColor(attrs, "color"), spanBg0) is { } spanColor) span.Foreground = spanColor;
                        if (spanBg0 is { } spanBg) span.Background = spanBg;
                        if (attrs.Contains("font-weight:bold", StringComparison.OrdinalIgnoreCase) ||
                            attrs.Contains("font-weight: bold", StringComparison.OrdinalIgnoreCase))
                            span.FontWeight = FontWeight.Bold;
                        if (attrs.Contains("font-style:italic", StringComparison.OrdinalIgnoreCase) ||
                            attrs.Contains("font-style: italic", StringComparison.OrdinalIgnoreCase))
                            span.FontStyle = FontStyle.Italic;
                        if (attrs.Contains("underline", StringComparison.OrdinalIgnoreCase))
                            span.TextDecorations = TextDecorations.Underline;
                        if (attrs.Contains("line-through", StringComparison.OrdinalIgnoreCase))
                            span.TextDecorations = TextDecorations.Strikethrough;
                        break;
                }
                wrapped = span;
            }
            var inlines = wrapped is Span sp2 ? sp2.Inlines
                : wrapped is Bold bo ? bo.Inlines : ((Italic)wrapped).Inlines;
            if (tag == "q") inlines.Add(new Run("“") { FontFamily = BodyFont });
            AppendInlines(inlines, inner, allowLinks);
            if (tag == "q") inlines.Add(new Run("”") { FontFamily = BodyFont });
            inline = wrapped;
            return true;
        }
        // details/summary/div/p/span/font 等：剥标签，内文由外层继续解析
        return true;
    }

    /// <summary>
    /// 分隔符串感知的强调/删除线解析（* / _ / ~）。
    /// 旧实现按子串找 **，单 * 开头（*斜体* 后面又有 **粗体**）会被当粗体开启符跨段吞字，
    /// ***粗斜***、*斜 **粗** 斜*、__粗体__、~单删~ 全漏——这是用户报的「**文字**偶尔漏渲染」主根因。
    /// 这里按分隔符串长度配对：1=斜/单删、2=粗/双删、3=粗斜；嵌套同号分隔符用深度计数；
    /// 结尾多出的分隔符若对应内容里未闭合的内层开启符则归内层（**粗 *斜***、*斜 **粗***）。
    /// 开启符后/闭合符前是空白不算（** 文本 ** 不生效，教程同款）；_ 不在 ASCII 词内触发（hello_world），
    /// 但紧贴中文算边界（_斜体_中文、中文_斜体_ 都认）。
    /// </summary>
    private bool TryParseDelimiter(string text, int open, bool allowLinks, out Inline inline, out int end)
    {
        inline = null!; end = open;
        var marker = text[open];
        var run = 0;
        while (open + run < text.Length && text[open + run] == marker) run++;
        var afterOpen = open + run;
        if (afterOpen >= text.Length || char.IsWhiteSpace(text[afterOpen])) return false;
        if (marker == '_' && open > 0 && char.IsAsciiLetterOrDigit(text[open - 1])) return false;

        int[] candidates = marker == '~'
            ? (run >= 2 ? [2] : [1])
            : run switch { 1 => [1], 2 => [2], 3 => [3, 2, 1], _ => [2] };

        foreach (var use in candidates)
        {
            var contentStart = open + use;
            if (contentStart >= text.Length) continue;
            var depth = 0;
            var nestedDepth = new Dictionary<int, int>();
            var j = contentStart;
            var rejected = false;
            while (j < text.Length && !rejected)
            {
                var c = text[j];
                if (c == '\\' && j + 1 < text.Length) { j += 2; continue; }
                if (c == '`')
                {
                    var cr = 0;
                    while (j + cr < text.Length && text[j + cr] == '`') cr++;
                    var cc = FindCodeSpanClose(text, j + cr, cr);
                    j = cc > j ? cc + cr : j + cr;
                    continue;
                }
                if (c == MarkdownFootnotes.MarkerStart)
                {
                    var me = text.IndexOf(MarkdownFootnotes.MarkerEnd, j + 1);
                    if (me > j) { j = me + 1; continue; }
                }
                if (c == '[' && ScanLink(text, j, out _, out var linkClose, out _)) { j = linkClose + 1; continue; }
                if (c != marker) { j++; continue; }

                var m = 0;
                while (j + m < text.Length && text[j + m] == marker) m++;
                var prev = text[j - 1];
                var next = j + m < text.Length ? text[j + m] : '\0';
                var canClose = !char.IsWhiteSpace(prev) &&
                    (marker != '_' || next == '\0' || !char.IsAsciiLetterOrDigit(next));
                var canOpenRun = next != '\0' && !char.IsWhiteSpace(next) &&
                    (marker != '_' || !char.IsAsciiLetterOrDigit(prev));

                if (m < use) { j += m; continue; } // 内层更小的分隔符（粗体里的斜体星号）
                if (!canClose)
                {
                    if (canOpenRun)
                    {
                        if (m == use) depth++;
                        else nestedDepth[m] = nestedDepth.GetValueOrDefault(m) + 1;
                    }
                    j += m;
                    continue;
                }
                if (depth > 0 && m == use) { depth--; j += m; continue; }

                var closeStart = j;
                if (m > use)
                {
                    var excess = m - use;
                    if (HasUnmatchedOpener(text[contentStart..j], marker, excess))
                        closeStart = j + excess; // 多出的分隔符先闭内层
                    else if (nestedDepth.GetValueOrDefault(m) > 0)
                    { nestedDepth[m]--; j += m; continue; } // 内层大分隔符的闭合，跳过
                    // 否则在本串处闭合，多出的分隔符留在后面
                }
                var content = text[contentStart..closeStart];
                if (content.Trim().Length == 0) { j += m; continue; }
                // ***a** b*：按 ** 解析内容以 * 开头是错的，退到按 * 解析（斜体包粗体）
                if (use < run && use == 2 && content.StartsWith(marker)) { rejected = true; break; }

                inline = BuildDelimiterInline(marker, use, content, allowLinks);
                end = closeStart + use;
                return true;
            }
        }
        return false;
    }

    private Inline BuildDelimiterInline(char marker, int use, string content, bool allowLinks)
    {
        if (marker == '~')
        {
            var span = new Span { TextDecorations = TextDecorations.Strikethrough };
            AppendInlines(span.Inlines, content, allowLinks);
            return span;
        }
        if (use == 1)
        {
            var italic = new Italic();
            AppendInlines(italic.Inlines, content, allowLinks);
            return italic;
        }
        if (use == 2)
        {
            var bold = new Bold();
            AppendInlines(bold.Inlines, content, allowLinks);
            return bold;
        }
        var both = new Bold();
        var innerItalic = new Italic();
        AppendInlines(innerItalic.Inlines, content, allowLinks);
        both.Inlines.Add(innerItalic);
        return both;
    }

    /// <summary>内容里有没有未闭合的长度为 size 的分隔符开启串（结尾多出的分隔符该不该归内层）。</summary>
    private static bool HasUnmatchedOpener(string content, char marker, int size)
    {
        var net = 0;
        var j = 0;
        while (j < content.Length)
        {
            if (content[j] == '\\' && j + 1 < content.Length) { j += 2; continue; }
            if (content[j] != marker) { j++; continue; }
            var m = 0;
            while (j + m < content.Length && content[j + m] == marker) m++;
            if (m == size)
            {
                var prev = j > 0 ? content[j - 1] : '\0';
                var next = j + m < content.Length ? content[j + m] : '\0';
                var canOpen = next != '\0' && !char.IsWhiteSpace(next);
                var canClose = prev != '\0' && !char.IsWhiteSpace(prev);
                if (canOpen && !canClose) net++;
                else if (canClose && !canOpen) net--;
                else if (canOpen && canClose && net == 0) net++;
                else if (canOpen && canClose) net--;
            }
            j += m;
        }
        return net > 0;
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

    private static readonly System.Text.RegularExpressions.Regex TruncatedTail =
        new(@"(!\[[^\]\n]*(\]\([^)\n]*)?|\[[^\]\n]*\]\([^)\n]*|<img\b[^>\n]*)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>正文尾巴是不是被列表预览截断的半截图片/链接标记（如 ![](https://…60832f 无闭合）。
    /// 云湖列表接口 content 只是部分预览，常在标记中间切断（真机截图 2026-12-15）。</summary>
    public static bool HasTruncatedTail(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var t = text.TrimEnd();
        var m = TruncatedTail.Match(t);
        return m.Success && (m.Index == 0 || t[m.Index - 1] != '\\');
    }

    /// <summary>摘掉尾部半截图片/链接标记，预览不露裸 Markdown 链接；完整正文原样返回。</summary>
    public static string StripTruncatedTail(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var t = text.TrimEnd();
        var m = TruncatedTail.Match(t);
        if (!m.Success || (m.Index > 0 && t[m.Index - 1] == '\\')) return text;
        return t[..m.Index].TrimEnd();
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
            // 脚注引用/定义标记剥掉，不漏进纯文本
            if (text[i] == '[' && i + 1 < text.Length && text[i + 1] == '^')
            {
                var close = text.IndexOf(']', i + 2);
                if (close > i) { i = close + 1; if (i < text.Length && text[i] == ':') i++; continue; }
            }
            if (text[i] == '[' && TryLink(text, i, out var linkText, out _)) { sb.Append(linkText); i = LinkEnd(text, i); continue; }
            if (text[i] == '[' && TryBareReference(text, i, out var refText)) { sb.Append(StripInline(refText)); i = LinkEnd(text, i); continue; }
            if (text[i] == '!' && i + 1 < text.Length && text[i + 1] == '[' && TryLink(text, i + 1, out var alt, out _)) { sb.Append(alt); i = LinkEnd(text, i + 1); continue; }
            if (text[i] is '*' or '_' or '~' or '`' or '\\') { i++; continue; }
            sb.Append(text[i]);
            i++;
        }
        return sb.ToString();
    }
}
