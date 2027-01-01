using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Ynhuit.Platform;
using Ynhuit.ViewModels.Compose;

namespace Ynhuit.Views.Compose;

public partial class CreatePostView : UserControl
{
    private CreatePostViewModel? _vm;
    private TextBox? _focusedBodyBox;

    public CreatePostView()
    {
        InitializeComponent();
        ApplyChrome();
        // 工具栏按焦点切换：标题获焦 → 简版，正文获焦 → 完整版。
        TitleBox.GotFocus += (_, _) => { if (_vm is not null) _vm.IsBodyFocused = false; };
        BodyBox.GotFocus += (_, _) => { if (_vm is not null) _vm.IsBodyFocused = true; _focusedBodyBox = BodyBox; };
        // 普通模式分段文本框获焦同样切完整版，并记住焦点段（格式按钮作用在它上面）
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox tb && tb.Classes.Contains("segment"))
            {
                _focusedBodyBox = tb;
                if (_vm is not null) _vm.IsBodyFocused = true;
            }
        }, RoutingStrategies.Bubble);
        BodyBox.PropertyChanged += (_, e) =>
        {
            // 文本变了才增量刷新高亮；光标移动只换当前行底色（旧版两者都全文重建，
            // 大文档每击键/移光标近秒级卡顿）
            if (e.Property == TextBox.TextProperty) RefreshHighlight();
            else if (e.Property == TextBox.SelectionStartProperty) UpdateCaretLine();
        };
        MdHighlight.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1)
            {
                _visualCache.Clear();
                RefreshGutterHeights();
            }
        };
        InstallScrollArbitration();
        InstallScrubber();
        FontScale.Changed += OnFontScaleChanged;
        Unloaded += (_, _) => FontScale.Changed -= OnFontScaleChanged;
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null)
            {
                _vm.WrapSelection -= OnWrap; _vm.InsertText -= OnInsert;
                _vm.FindNextRequested -= OnFindNext; _vm.OutlineJumpRequested -= OnOutlineJump;
                _vm.PropertyChanged -= OnVmPropertyChanged;
            }
            _vm = DataContext as CreatePostViewModel;
            if (_vm is not null)
            {
                _vm.WrapSelection += OnWrap; _vm.InsertText += OnInsert;
                _vm.FindNextRequested += OnFindNext; _vm.OutlineJumpRequested += OnOutlineJump;
                _vm.PropertyChanged += OnVmPropertyChanged;
                ApplyMode();
                RefreshHighlight();
            }
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // 降级态字色是降级时按主题烘的，编辑中切深浅色要重取，不然浅色下白字白底
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty && _degraded)
            BodyBox.Foreground = this.TryFindResource("Dx.Brush.TextPrimary", ActualThemeVariant, out var r) && r is IBrush b
                ? b : new SolidColorBrush(Color.Parse("#E5EBEE"));
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CreatePostViewModel.IsMarkdown) or nameof(CreatePostViewModel.IsPreview))
        {
            ApplyMode();
            RefreshHighlight();
        }
        // Body 变化经绑定同步到 BodyBox.Text，由 TextProperty 触发高亮，不再重复刷一遍
    }

    /// <summary>标题两模式同大字号纯文本。预览时编辑区收起只留预览。</summary>
    private void ApplyMode()
    {
        if (_vm is null) return;
        TitleBox.TextWrapping = TextWrapping.Wrap;
        BodyBox.LineHeight = EditorLineHeight; // 与高亮层同源行高，防光标窜行（见 EditorLineHeight 注释）
        MdEditorBorder.IsVisible = _vm.IsMarkdown && !_vm.IsPreview;
        // MD 模式右侧滚动指示条隐藏，位置指示改走左侧绿条上的可拖指示器
        EditorScroller.VerticalScrollBarVisibility = _vm.IsMarkdown
            ? Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden
            : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        MdScrubberLayer.IsVisible = _vm.IsMarkdown && !_vm.IsPreview;
        UpdateScrubber();
    }

    private void ApplyChrome()
    {
        CloseButton.Width = CloseButton.Height = FontScale.Chrome(53);
        CloseButton.CornerRadius = new CornerRadius(FontScale.Chrome(27));
        CloseIcon.Width = CloseIcon.Height = FontScale.Chrome(24);
        CommunityButton.Height = FontScale.Chrome(53);
        CommunityButton.CornerRadius = new CornerRadius(FontScale.Chrome(27));
        CaretIcon.Width = CaretIcon.Height = FontScale.Chrome(22);
        PostButton.Height = PostButton.MinHeight = FontScale.Chrome(53);
        ToolbarBorder.Height = FontScale.Chrome(65);
        ApplyToolbarChrome(FormatToolbar);
        ApplyToolbarChrome(SimpleToolbar);
        ApplyToolbarChrome(NormalToolbar);
        ApplyToolbarChrome(FixedToolbar);
    }

    private static void ApplyToolbarChrome(StackPanel panel)
    {
        foreach (var child in panel.Children)
        {
            if (child is Button b)
            {
                if (b.Classes.Contains("tool"))
                {
                    b.Width = b.Height = FontScale.Chrome(48);
                    b.CornerRadius = new CornerRadius(FontScale.Chrome(24));
                    if (b.Content is PathIcon icon) { icon.Width = icon.Height = FontScale.Chrome(22); }
                }
                else if (b.Classes.Contains("md"))
                {
                    b.Height = FontScale.Chrome(48);
                    b.CornerRadius = new CornerRadius(FontScale.Chrome(24));
                }
            }
            else if (child is Border divider)
            {
                divider.Height = FontScale.Chrome(28);
            }
        }
    }

    private void OnFontScaleChanged(object? sender, EventArgs e)
    {
        ApplyChrome();
        BodyBox.LineHeight = EditorLineHeight;
        _visualCache.Clear();
        foreach (var st in _lines)
        {
            st.Hl.MinHeight = EditorLineHeight;
            st.Gut.Height = (_showGutter ? VisualLines(st.Text) : 1) * EditorLineHeight;
        }
    }

    private TextBox TargetBox => _vm is { IsMarkdown: true } ? BodyBox : _focusedBodyBox ?? BodyBox;

    private void OnWrap(object? sender, (string Prefix, string Suffix) m)
    {
        var box = TargetBox;
        var text = box.Text ?? "";
        int a = Math.Min(box.SelectionStart, box.SelectionEnd), b = Math.Max(box.SelectionStart, box.SelectionEnd);
        a = Math.Clamp(a, 0, text.Length); b = Math.Clamp(b, 0, text.Length);
        box.Text = text[..a] + m.Prefix + text[a..b] + m.Suffix + text[b..];
        box.SelectionStart = a + m.Prefix.Length;
        box.SelectionEnd = b + m.Prefix.Length;
        box.Focus();
    }

    private void OnInsert(object? sender, string text)
    {
        var box = TargetBox;
        var t = box.Text ?? "";
        int a = Math.Min(box.SelectionStart, box.SelectionEnd), b = Math.Max(box.SelectionStart, box.SelectionEnd);
        a = Math.Clamp(a, 0, t.Length); b = Math.Clamp(b, 0, t.Length);
        box.Text = t[..a] + text + t[b..];
        box.SelectionStart = box.SelectionEnd = a + text.Length;
        box.Focus();
    }

    private void OnFindNext(object? sender, string needle)
    {
        var box = BodyBox;
        var text = box.Text ?? "";
        var from = Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), 0, text.Length);
        var idx = text.IndexOf(needle, from, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) idx = text.IndexOf(needle, 0, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return;
        box.Focus();
        box.SelectionStart = idx;
        box.SelectionEnd = idx + needle.Length;
    }

    private void OnOutlineJump(object? sender, string heading)
    {
        var text = BodyBox.Text ?? "";
        var idx = text.IndexOf(heading, StringComparison.Ordinal);
        if (idx < 0) return;
        BodyBox.Focus();
        BodyBox.SelectionStart = BodyBox.SelectionEnd = idx + heading.Length;
    }

    // ---- MD 语法高亮 + 当前行底色 + 代码块行号列（逐行增量） ----
    // 旧版每击键/移光标全文重建：Split+逐行正则+逐行 TextLayout 量折行+上千 Run 重建+
    // 整块 TextBlock 重排，教程全文（6310 字/445 行）无头量测击键 1.9s、移光标 0.88s。
    // 现版：高亮层与行号列逐行一个 TextBlock，只重建改动行（公共前后缀 diff 切片），
    // 折行数按 (行文本,宽度) 缓存，光标移动只换两行底色。超大文档降级纯文本编辑并明示。
    private static readonly IBrush Brand = new SolidColorBrush(Color.Parse("#22D36B"));
    private static readonly IBrush CodeBrush = new SolidColorBrush(Color.Parse("#E8A33D"));
    private static readonly IBrush LinkBrush2 = new SolidColorBrush(Color.Parse("#5B9BD5"));

    // 阈值按量测定的：教程全文 6310 字/445 行时高亮层 890 个逐行控件的布局级联
    // 让粘贴 ~2s、击键 ~200ms（无头）；4000 字/250 行以下增量高亮击键个位数 ms 级。
    private const int DegradeChars = 4000;
    private const int DegradeLines = 250;
    // 基准行高 22。FontScale 只缩放 TextBlock 的 LineHeight（高亮层），不缩放 TextBox 的
    // （BodyBox 不是 TextBlock）——字号系数 !=1 时两层行高差逐行累计，光标窜行、删错行
    // （真机反馈，探针量测 scale=1.15 时偏差累计 342dp）。有效行高统一按系数算，
    // BodyBox 在代码里显式设，高亮层 MinHeight/行号列高度也用它（这两处 handler 不缩放）。
    private const double EditorLineHeightBase = 22;
    private static double EditorLineHeight => EditorLineHeightBase * FontScale.Scale;

    private sealed class LineState
    {
        public string Text = "";
        public bool InFence;
        public bool IsFence;
        public int Number;
        public TextBlock Hl = null!;
        public TextBlock Gut = null!;
        public List<Run> Runs = new();
    }

    private readonly List<LineState> _lines = new();
    private readonly Dictionary<(string, int), int> _visualCache = new();
    private Typeface? _typeface;
    private string _lastText = "\0";
    private int _caretLine = -1;
    private bool _degraded;
    private bool _showGutter;
    private int _gutterDigits = 1;

    private void RefreshHighlight()
    {
        if (_vm is null || !_vm.IsMarkdown) return;
        var text = BodyBox.Text ?? "";
        var lineCount = 1;
        foreach (var c in text) if (c == '\n') lineCount++;
        var degrade = text.Length > DegradeChars || lineCount > DegradeLines;
        if (degrade != _degraded) SetDegraded(degrade);
        if (_degraded) { _lastText = text; return; }
        if (text == _lastText) { UpdateCaretLine(); return; }
        _lastText = text;

        var lines = text.Split('\n');
        // 围栏状态与行号（>=4 行代码块才编号），纯字符串扫描，便宜
        var inFenceArr = new bool[lines.Length];
        var isFenceArr = new bool[lines.Length];
        var numberArr = new int[lines.Length];
        var inFence = false;
        var fenceStart = -1;
        var numbered = new HashSet<int>();
        for (var i = 0; i < lines.Length; i++)
        {
            var t = lines[i].TrimStart();
            if (t.StartsWith("```") || t.StartsWith("~~~"))
            {
                isFenceArr[i] = true;
                if (!inFence) { inFence = true; fenceStart = i; }
                else
                {
                    inFence = false;
                    if (i - fenceStart - 1 >= 4)
                        for (var j = fenceStart + 1; j < i; j++) numbered.Add(j);
                }
            }
            inFenceArr[i] = inFence;
        }
        if (inFence && lines.Length - fenceStart - 1 >= 4)
            for (var j = fenceStart + 1; j < lines.Length; j++) numbered.Add(j);
        var codeNo = 0;
        var maxNumber = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var t = lines[i].TrimStart();
            if ((t.StartsWith("```") || t.StartsWith("~~~")) && inFenceArr[i]) codeNo = 0;
            if (numbered.Contains(i)) { numberArr[i] = ++codeNo; maxNumber = Math.Max(maxNumber, codeNo); }
        }

        // 公共前后缀 diff：只切片替换改动区间，尾部行控件原样保留
        var old = _lines;
        var prefix = 0;
        while (prefix < old.Count && prefix < lines.Length && old[prefix].Text == lines[prefix]) prefix++;
        var suffix = 0;
        while (suffix < old.Count - prefix && suffix < lines.Length - prefix
               && old[old.Count - 1 - suffix].Text == lines[lines.Length - 1 - suffix]) suffix++;
        var removeCount = old.Count - prefix - suffix;
        var insertCount = lines.Length - prefix - suffix;
        for (var i = 0; i < removeCount; i++)
        {
            MdHighlight.Children.RemoveAt(prefix);
            MdGutter.Children.RemoveAt(prefix);
            old.RemoveAt(prefix);
        }
        for (var i = 0; i < insertCount; i++)
        {
            var st = new LineState { Hl = NewLineBlock(), Gut = NewGutterBlock() };
            old.Insert(prefix + i, st);
            MdHighlight.Children.Insert(prefix + i, st.Hl);
            MdGutter.Children.Insert(prefix + i, st.Gut);
        }
        // 改动区间 + 状态（围栏/编号）变化的行才重建 Run；其余行不动
        for (var i = 0; i < lines.Length; i++)
        {
            var st = old[i];
            var dirty = st.Text != lines[i] || st.InFence != inFenceArr[i]
                        || st.IsFence != isFenceArr[i] || st.Number != numberArr[i];
            st.Text = lines[i]; st.InFence = inFenceArr[i]; st.IsFence = isFenceArr[i]; st.Number = numberArr[i];
            if (dirty) BuildLine(st, i);
        }
        var digits = Math.Max(1, maxNumber.ToString().Length);
        if (digits != _gutterDigits)
        {
            _gutterDigits = digits;
            foreach (var st in old) st.Gut.Width = GutterWidth();
        }
        _showGutter = numbered.Count > 0;
        MdGutter.IsVisible = _showGutter;
        _caretLine = -1; // 强制当前行底色重刷（行号可能已移位）
        UpdateCaretLine();
    }

    private double GutterWidth() => Math.Max(18, _gutterDigits * 9.5);

    private TextBlock NewLineBlock() => new()
    {
        FontSize = 15,
        LineHeight = EditorLineHeightBase, // FontScale handler 会乘系数，与 BodyBox 有效行高一致
        MinHeight = EditorLineHeight,
        UseLayoutRounding = false,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = BodyBox.FontFamily,
    };

    private TextBlock NewGutterBlock() => new()
    {
        FontSize = 15,
        LineHeight = EditorLineHeightBase,
        TextAlignment = TextAlignment.Right,
        UseLayoutRounding = false,
        Opacity = 0.65,
        Width = GutterWidth(),
        Foreground = this.TryFindResource("Dx.Brush.TextSecondary", ActualThemeVariant, out var r) && r is IBrush b
            ? b : new SolidColorBrush(Color.Parse("#8BA2AD")),
    };

    private void BuildLine(LineState st, int index)
    {
        st.Runs.Clear();
        var inlines = st.Hl.Inlines!;
        inlines.Clear();
        var bg = index == _caretLine ? CurrentLineBrush() : null;
        if (st.InFence || st.IsFence)
        {
            var run = new Run(st.Text) { Foreground = st.IsFence ? Brand : CodeBrush, Background = bg };
            st.Runs.Add(run); inlines.Add(run);
        }
        else
        {
            AddHighlightedLine(st, bg);
            foreach (var r in st.Runs) inlines.Add(r);
        }
        st.Gut.Text = st.Number > 0 ? st.Number.ToString() : "";
        // 无编号代码块时行号列隐藏，不必逐行量折行（大文档粘贴省一轮 TextLayout）
        st.Gut.Height = (_showGutter ? VisualLines(st.Text) : 1) * EditorLineHeight;
    }

    private void RefreshGutterHeights()
    {
        if (_degraded || !MdGutter.IsVisible) return;
        foreach (var st in _lines)
            st.Gut.Height = VisualLines(st.Text) * EditorLineHeight;
    }

    private int VisualLines(string line)
    {
        var width = MdHighlight.Bounds.Width;
        if (width <= 0 || line.Length == 0) return 1;
        var key = (line, (int)width);
        if (_visualCache.TryGetValue(key, out var cached)) return cached;
        int count;
        try
        {
            _typeface ??= new Typeface(BodyBox.FontFamily);
            var layout = new Avalonia.Media.TextFormatting.TextLayout(line,
                _typeface.Value, 15 * FontScale.Scale, null, TextAlignment.Left,
                TextWrapping.Wrap, null, null, FlowDirection.LeftToRight, width);
            count = Math.Max(1, layout.TextLines.Count);
        }
        catch { count = 1; }
        if (_visualCache.Count > 4000) _visualCache.Clear();
        _visualCache[key] = count;
        return count;
    }

    private void UpdateCaretLine()
    {
        if (_vm is null || !_vm.IsMarkdown || _degraded) return;
        var text = BodyBox.Text ?? "";
        var caret = Math.Clamp(BodyBox.SelectionStart, 0, text.Length);
        var line = 0;
        for (var i = 0; i < caret; i++) if (text[i] == '\n') line++;
        if (line == _caretLine) return;
        if (_caretLine >= 0 && _caretLine < _lines.Count)
            foreach (var r in _lines[_caretLine].Runs) r.Background = null;
        _caretLine = line;
        if (line < _lines.Count)
        {
            var bg = CurrentLineBrush();
            foreach (var r in _lines[line].Runs) r.Background = bg;
        }
    }

    /// <summary>超大文档降级：关高亮层/行号，编辑框恢复正常字色，状态栏明示。功能不丢，删到阈值下自动恢复。</summary>
    private void SetDegraded(bool degrade)
    {
        _degraded = degrade;
        LargeDocNotice.IsVisible = degrade;
        MdHighlight.IsVisible = !degrade;
        if (degrade)
        {
            MdGutter.IsVisible = false;
            MdHighlight.Children.Clear();
            MdGutter.Children.Clear();
            _lines.Clear();
            _caretLine = -1;
            BodyBox.Foreground = this.TryFindResource("Dx.Brush.TextPrimary", ActualThemeVariant, out var r) && r is IBrush b
                ? b : new SolidColorBrush(Color.Parse("#E5EBEE"));
        }
        else
        {
            BodyBox.Foreground = Brushes.Transparent;
            _lastText = "\0"; // 强制全量重建高亮层
        }
    }

    private IBrush CurrentLineBrush()
        => ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light
            ? new SolidColorBrush(Color.Parse("#1422D36B"))
            : new SolidColorBrush(Color.Parse("#1F22D36B"));

    private void AddHighlightedLine(LineState st, IBrush? bg)
    {
        var line = st.Text;
        // 手动前缀判断代替逐行三条正则（大文档粘贴时 445 行 x3 正则不便宜）
        var hashes = 0;
        while (hashes < line.Length && hashes < 7 && line[hashes] == '#') hashes++;
        if (hashes is >= 1 and <= 6 && hashes < line.Length && line[hashes] == ' ')
        {
            st.Runs.Add(new Run(line[..(hashes + 1)]) { Foreground = Brand, FontWeight = FontWeight.Bold, Background = bg });
            st.Runs.Add(new Run(line[(hashes + 1)..]) { FontWeight = FontWeight.Bold, Background = bg });
            return;
        }
        if (line.StartsWith(">") && !line.StartsWith(">!"))
        {
            var cut = line.Length > 1 && line[1] == ' ' ? 2 : 1;
            st.Runs.Add(new Run(line[..cut]) { Foreground = Brand, Background = bg });
            AddInlineSpans(st, line[cut..], bg);
            return;
        }
        var indent = 0;
        while (indent < line.Length && line[indent] == ' ') indent++;
        var rest = line[indent..];
        var markerLen = 0;
        if (rest.Length > 1 && (rest[0] is '-' or '*' or '+') && rest[1] == ' ') markerLen = 2;
        else
        {
            var d = 0;
            while (d < rest.Length && char.IsDigit(rest[d])) d++;
            if (d > 0 && d + 1 < rest.Length && rest[d] == '.' && rest[d + 1] == ' ') markerLen = d + 2;
        }
        if (markerLen > 0)
        {
            st.Runs.Add(new Run(line[..(indent + markerLen)]) { Foreground = Brand, Background = bg });
            AddInlineSpans(st, line[(indent + markerLen)..], bg);
            return;
        }
        AddInlineSpans(st, line, bg);
    }

    private static readonly char[] InlineSpecials = { '*', '~', '`', '[', '!' };
    private static readonly Regex InlineSpan = new(
        @"(\*\*[^*]+\*\*|~~[^~]+~~|`[^`]+`|!\[[^\]]*\]\([^)]*\)|\[[^\]]+\]\([^)]*\)|\[\^[^\]]+\]|\^\[[^\]]*\]|>![^<]*!<(?:#[0-9A-Fa-f]{6})?)",
        RegexOptions.Compiled);

    private void AddInlineSpans(LineState st, string text, IBrush? bg)
    {
        if (text.IndexOfAny(InlineSpecials) < 0)
        {
            st.Runs.Add(new Run(text) { Background = bg });
            return;
        }
        var pos = 0;
        foreach (Match m in InlineSpan.Matches(text))
        {
            if (m.Index > pos) st.Runs.Add(new Run(text[pos..m.Index]) { Background = bg });
            var v = m.Value;
            var brush = v.StartsWith("`") ? CodeBrush
                : v.StartsWith("[") && v.Contains("](") || v.StartsWith("![") ? LinkBrush2
                : Brand;
            st.Runs.Add(new Run(v)
            {
                Foreground = brush,
                FontWeight = v.StartsWith("**") ? FontWeight.Bold : FontWeight.Normal,
                Background = bg,
            });
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) st.Runs.Add(new Run(text[pos..]) { Background = bg });
        if (text.Length == 0) st.Runs.Add(new Run("") { Background = bg });
    }

    // ---- 触摸滚动/选区手势仲裁 ----

    // ---- MD 模式左侧位置进度指示器 ----
    // 正文无框后贴左缘（中心 x=7，内容左边距 18 不压字），视口固定覆盖层：
    // 静止是超窄竖胶囊，正文滚动时跟随文档比例；按住拖动变圆形 + 左侧行号提示，
    // 拖到哪文档滚到哪（比例映射编辑区高度），松手停在该处并收回胶囊。
    private bool _scrubbing;
    private IPointer? _scrubPointer;

    private void InstallScrubber()
    {
        EditorScroller.ScrollChanged += (_, _) => { if (!_scrubbing) UpdateScrubber(); };
        MdScrubberLayer.SizeChanged += (_, _) => UpdateScrubber();
        MdScrubberHit.PointerPressed += (_, e) =>
        {
            _scrubbing = true;
            _scrubPointer = e.Pointer;
            e.Pointer.Capture(MdScrubberHit);
            SetScrubberVisual(dragging: true);
            ScrubTo(e.GetPosition(MdScrubberLayer).Y);
            e.Handled = true;
        };
        MdScrubberHit.PointerMoved += (_, e) =>
        {
            if (!_scrubbing || !ReferenceEquals(e.Pointer, _scrubPointer)) return;
            ScrubTo(e.GetPosition(MdScrubberLayer).Y);
            e.Handled = true;
        };
        void EndScrub(PointerEventArgs e)
        {
            if (!_scrubbing || !ReferenceEquals(e.Pointer, _scrubPointer)) return;
            _scrubbing = false;
            _scrubPointer = null;
            e.Pointer.Capture(null);
            SetScrubberVisual(dragging: false);
            UpdateScrubber();
            e.Handled = true;
        }
        MdScrubberHit.PointerReleased += (_, e) => EndScrub(e);
        MdScrubberHit.PointerCaptureLost += (_, e) =>
        {
            if (!_scrubbing) return;
            _scrubbing = false;
            _scrubPointer = null;
            SetScrubberVisual(dragging: false);
            UpdateScrubber();
        };
    }

    private void SetScrubberVisual(bool dragging)
    {
        if (dragging)
        {
            MdScrubberThumb.Width = 24; MdScrubberThumb.Height = 24;
            MdScrubberThumb.CornerRadius = new CornerRadius(12);
            MdScrubberThumb.Margin = new Thickness(-5, 0, 0, 0); // 圆心 x=7，正文无框后贴左缘不压文字
            MdScrubberLabel.IsVisible = true;
        }
        else
        {
            MdScrubberThumb.Width = 5; MdScrubberThumb.Height = 30;
            MdScrubberThumb.CornerRadius = new CornerRadius(2.5);
            MdScrubberThumb.Margin = new Thickness(4.5, 0, 0, 0); // 胶囊中心 x=7，与圆同轴，左缘不压正文
            MdScrubberLabel.IsVisible = false;
        }
    }

    /// <summary>指示器轨道（视口内）：顶部留标题区，底部留呼吸空间。</summary>
    private (double Top, double Height) ScrubberTrack()
    {
        var h = MdScrubberLayer.Bounds.Height;
        var top = 56.0;
        return (top, Math.Max(40, h - top - 16));
    }

    /// <summary>编辑区在滚动内容里的顶部与高度；拿不到时回落整页 extent。</summary>
    private (double Top, double Height) EditorSpan()
    {
        if (EditorScroller.Content is Visual content &&
            MdEditorBorder.TranslatePoint(new Point(0, 0), content) is { } pt &&
            MdEditorBorder.Bounds.Height > 0)
            return (pt.Y, MdEditorBorder.Bounds.Height);
        return (0, Math.Max(1, EditorScroller.Extent.Height));
    }

    private double ScrubFraction()
    {
        var (top, height) = EditorSpan();
        var range = Math.Max(1, height - EditorScroller.Viewport.Height);
        return Math.Clamp((EditorScroller.Offset.Y - top) / range, 0, 1);
    }

    private void UpdateScrubber()
    {
        if (!MdScrubberLayer.IsVisible || MdScrubberLayer.Bounds.Height <= 0) return;
        var (trackTop, trackHeight) = ScrubberTrack();
        var y = trackTop + ScrubFraction() * trackHeight;
        Canvas.SetLeft(MdScrubberHit, 0);
        Canvas.SetTop(MdScrubberHit, y - MdScrubberHit.Height / 2);
        if (_scrubbing) UpdateScrubberLabel(y);
    }

    private void UpdateScrubberLabel(double centerY)
    {
        var lines = Math.Max(1, (BodyBox.Text ?? "").Split('\n').Length);
        var line = 1 + (int)Math.Round(ScrubFraction() * (lines - 1));
        MdScrubberLine.Text = line.ToString();
        Canvas.SetLeft(MdScrubberLabel, 22);
        Canvas.SetTop(MdScrubberLabel, centerY - 13);
    }

    private void ScrubTo(double layerY)
    {
        var (trackTop, trackHeight) = ScrubberTrack();
        var f = Math.Clamp((layerY - trackTop) / trackHeight, 0, 1);
        var (top, height) = EditorSpan();
        var range = Math.Max(1, height - EditorScroller.Viewport.Height);
        var maxY = Math.Max(0, EditorScroller.Extent.Height - EditorScroller.Viewport.Height);
        EditorScroller.Offset = new Vector(EditorScroller.Offset.X, Math.Clamp(top + f * range, 0, maxY));
        var y = trackTop + f * trackHeight;
        Canvas.SetLeft(MdScrubberHit, 0);
        Canvas.SetTop(MdScrubberHit, y - MdScrubberHit.Height / 2);
        UpdateScrubberLabel(y);
    }

    // 编辑区在外层 ScrollViewer 里，TextBox 会把竖滑拖成选区导致滚不动（用户真机反馈）。
    // 判定按时间+位移分（2026-12-14 重做，用户：分不清滑动时间长短、空白处误触挡滚动）：
    // - 按下后手指移动过（>8dp）就永不进选区：竖向过 12dp 且占优 → 滚动（恢复按下前
    //   光标/选区、手动 offset、松手惯性），慢拖快滑都算滚动；
    // - 原地长按约 450ms 且无明显位移、且按在文字上 → 放行选区拖拽；
    // - 点按（短时小位移）→ 落光标（空白区点按按最近位置落）；
    // - 空白处（编辑框内无文字区/边框区）竖滑同样滚动，不误触成光标移动。
    // 鼠标/笔不介入。已选中时竖滑同样滚动，选区不被扩/丢。
    private enum TouchDrag { Idle, Tracking, Scrolling, Selecting, Ignored }
    private TouchDrag _touchDrag = TouchDrag.Idle;
    private IPointer? _touchPointer;
    private TextBox? _touchBox;
    private Point _touchStart;
    private Point _touchLast;
    private double _touchStartOffsetY;
    private int _touchSelStart, _touchSelEnd;
    private double _scrollVelY;
    private DateTime _touchLastT;
    private DateTime _touchDownT;
    private double _touchMaxDisp;
    private bool _touchOnText;
    private bool _touchSourceIsBox;
    private int _touchAnchorIdx;
    private Avalonia.Threading.DispatcherTimer? _longPressTimer;
    private Avalonia.Threading.DispatcherTimer? _flingTimer;

    private void InstallScrollArbitration()
    {
        EditorScroller.AddHandler(PointerPressedEvent, OnEditorPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        EditorScroller.AddHandler(PointerMovedEvent, OnEditorPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        EditorScroller.AddHandler(PointerReleasedEvent, OnEditorPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        EditorScroller.AddHandler(PointerCaptureLostEvent, OnEditorPointerCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>正文框内坐标 → 最近字符下标（钳制在排版范围内）。</summary>
    private static int HitIndexAt(TextBox box, Point inBox)
    {
        var pres = box.GetVisualDescendants()
            .OfType<Avalonia.Controls.Presenters.TextPresenter>().FirstOrDefault();
        if (pres is null) return box.SelectionStart;
        var p = box.TranslatePoint(inBox, pres) ?? inBox;
        var clamped = new Point(Math.Clamp(p.X, 0, Math.Max(0, pres.Bounds.Width)),
            Math.Clamp(p.Y, 0, Math.Max(0, pres.TextLayout.Height - 1)));
        return Math.Clamp(pres.TextLayout.HitTestPoint(clamped).TextPosition,
            0, (box.Text ?? "").Length);
    }

    private void OnEditorPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        StopFling();
        if (e.Pointer.Type != PointerType.Touch) return;
        // 文字区：正文框本体；空白区：MD 编辑边框内非按钮处（高亮层/内边距/框下空白）
        // 按压源常是 TextBox 内部 presenter，不是框本体：按祖先认框
        TextBox? box = e.Source as TextBox
            ?? (e.Source as Visual)?.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
        _touchSourceIsBox = box is not null;
        if (box is null)
        {
            if (_vm is not { IsMarkdown: true } || e.Source is not Visual src
                || (src != MdEditorBorder && !MdEditorBorder.IsVisualAncestorOf(src)) || e.Source is Button)
                return;
            box = BodyBox;
        }
        _touchDrag = TouchDrag.Tracking;
        _touchPointer = e.Pointer;
        _touchBox = box;
        _touchStart = _touchLast = e.GetPosition(EditorScroller);
        _touchStartOffsetY = EditorScroller.Offset.Y;
        _touchSelStart = box.SelectionStart;
        _touchSelEnd = box.SelectionEnd;
        _scrollVelY = 0;
        _touchDownT = _touchLastT = DateTime.UtcNow;
        _touchMaxDisp = 0;
        // 按在文字上还是空白处：落点在正文排版范围内算文字（长按选区只认文字区）
        var inBox = e.GetPosition(box);
        _touchOnText = _touchSourceIsBox && inBox.Y >= 0
            && inBox.Y <= (box.GetVisualDescendants()
                .OfType<Avalonia.Controls.Presenters.TextPresenter>().FirstOrDefault()?.TextLayout.Height ?? 0);
        _touchAnchorIdx = HitIndexAt(box, e.GetPosition(box));
        _longPressTimer?.Stop();
        _longPressTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _longPressTimer.Tick += (_, _) =>
        {
            _longPressTimer?.Stop();
            // 长按选区只认「原地没动 + 按在文字上」；移动过或空白处不进选区，继续等滚动/点按判定
            if (_touchDrag == TouchDrag.Tracking && _touchMaxDisp <= 8 && _touchOnText)
            {
                _touchDrag = TouchDrag.Selecting;
                // 捕获到外层滚动器：后续移动只走仲裁扩选，不让 TextBox 把选区重置成光标
                _touchPointer?.Capture(EditorScroller);
            }
        };
        _longPressTimer.Start();
    }

    private void OnEditorPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_touchDrag is TouchDrag.Idle or TouchDrag.Ignored) return;
        if (!ReferenceEquals(e.Pointer, _touchPointer)) return;
        if (_touchDrag == TouchDrag.Selecting)
        {
            // 长按选区自己扩选：TextBox 触摸拖动只移光标不扩选（探针证实），
            // 以按下点为锚、当前点命中位置为另一端。
            if (_touchBox is not null)
            {
                var idx = HitIndexAt(_touchBox, e.GetPosition(_touchBox));
                _touchBox.SelectionStart = Math.Min(_touchAnchorIdx, idx);
                _touchBox.SelectionEnd = Math.Max(_touchAnchorIdx, idx);
            }
            e.Handled = true;
            return;
        }
        var pos = e.GetPosition(EditorScroller);
        var dx = pos.X - _touchStart.X;
        var dy = pos.Y - _touchStart.Y;
        // 长按判定在移动事件里按时间做：按下 >=450ms、此前无明显位移、按在文字上 → 选区
        if (_touchDrag == TouchDrag.Tracking && _touchOnText && _touchMaxDisp <= 8
            && (DateTime.UtcNow - _touchDownT).TotalMilliseconds >= 450)
        {
            _touchDrag = TouchDrag.Selecting;
            _longPressTimer?.Stop();
            e.Pointer.Capture(EditorScroller);
        }
        _touchMaxDisp = Math.Max(_touchMaxDisp, Math.Sqrt(dx * dx + dy * dy));
        if (_touchDrag == TouchDrag.Tracking)
        {
            // 手指已在移动：取消长按选区资格，之后只判滚动/横向选区
            if (_touchMaxDisp > 8) _longPressTimer?.Stop();
            if (Math.Abs(dx) <= 12 && Math.Abs(dy) <= 12) return;
            if (Math.Abs(dy) > 12 && Math.Abs(dy) > Math.Abs(dx) * 1.2)
            {
                _touchDrag = TouchDrag.Scrolling;
                _longPressTimer?.Stop();
                // 撤销拖拽已扩出的选区/空白处误落的光标，恢复按下前状态，滚动不改光标/选区
                if (_touchBox is not null)
                {
                    _touchBox.SelectionStart = _touchSelStart;
                    _touchBox.SelectionEnd = _touchSelEnd;
                }
                e.Pointer.Capture(EditorScroller);
            }
            else
            {
                _touchDrag = TouchDrag.Ignored;
                _longPressTimer?.Stop();
                return;
            }
        }
        var now = DateTime.UtcNow;
        var dt = (now - _touchLastT).TotalSeconds;
        if (dt > 0.008)
        {
            var sample = Math.Clamp((pos.Y - _touchLast.Y) / dt, -4000, 4000);
            _scrollVelY = 0.6 * _scrollVelY + 0.4 * sample;
            _touchLast = pos;
            _touchLastT = now;
        }
        EditorScroller.Offset = new Vector(EditorScroller.Offset.X, _touchStartOffsetY - dy);
        e.Handled = true;
    }

    private void OnEditorPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _touchPointer)) return;
        var wasScrolling = _touchDrag == TouchDrag.Scrolling;
        var wasTracking = _touchDrag == TouchDrag.Tracking;
        var box = _touchBox;
        var sourceIsBox = _touchSourceIsBox;
        _touchDrag = TouchDrag.Idle;
        _touchPointer = null;
        _touchBox = null;
        _longPressTimer?.Stop();
        if (wasScrolling)
        {
            e.Pointer.Capture(null);
            e.Handled = true;
            if (Math.Abs(_scrollVelY) > 60) StartFling();
            return;
        }
        // 空白区点按（没按在正文框本体上）：按最近文字位置落光标
        if (wasTracking && !sourceIsBox && box is not null
            && _touchMaxDisp <= 8 && (DateTime.UtcNow - _touchDownT).TotalMilliseconds < 450)
        {
            var idx = HitIndexAt(box, e.GetPosition(box));
            box.Focus();
            box.SelectionStart = box.SelectionEnd = idx;
        }
    }

    private void OnEditorPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _touchPointer)) return;
        if (_touchDrag == TouchDrag.Selecting) return; // 自己捕获到滚动器触发的丢失，不算结束
        _touchDrag = TouchDrag.Idle;
        _touchPointer = null;
        _touchBox = null;
        _longPressTimer?.Stop();
    }

    private void StartFling()
    {
        StopFling();
        var vel = -_scrollVelY; // offset 方向与手指方向相反
        var last = DateTime.UtcNow;
        _flingTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _flingTimer.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            var dt = Math.Min(0.05, (now - last).TotalSeconds);
            last = now;
            var maxY = Math.Max(0, EditorScroller.Extent.Height - EditorScroller.Viewport.Height);
            var y = Math.Clamp(EditorScroller.Offset.Y + vel * dt, 0, maxY);
            EditorScroller.Offset = new Vector(EditorScroller.Offset.X, y);
            vel *= Math.Exp(-dt * 3.2);
            if (Math.Abs(vel) < 25 || y <= 0 || y >= maxY) StopFling();
        };
        _flingTimer.Start();
    }

    private void StopFling()
    {
        _flingTimer?.Stop();
        _flingTimer = null;
    }
}
