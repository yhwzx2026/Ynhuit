using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Ynhuit.Services;

namespace Ynhuit.Controls.Glass;

/// <summary>
/// 透明顶栏容器：自身不画底色，垫一条 Edge=Top 的 <see cref="ProgressiveBlur"/>（页面最顶端最强，越过顶栏下沿 <see cref="Fade"/> 后为 0，
/// 带一层浅暗化保证文字可读），与 GlassDock 底部的渐进模糊上下对称。子元素 = 顶栏内容（圆形玻璃按钮、胶囊搜索框等），叠放。
/// 模糊从页面顶端（含状态栏区，即 Margin.Top 之上）一直铺到下沿 + Fade。
/// <see cref="PublishInset"/>：把顶栏下沿写进父容器的 <see cref="TopBarInset.ReserveProperty"/>，滚动区用 TopBarInset.PadTop 让出首屏。
/// 横幅页（社区 / 个人主页）不需要让出，设 False。
/// 静止不重绘：只在尺寸 / 主题 / 档位变化时失效。
/// </summary>
public class GlassTopBar : Panel
{
    public static readonly StyledProperty<double> FadeProperty =
        AvaloniaProperty.Register<GlassTopBar, double>(nameof(Fade), 26);

    public static readonly StyledProperty<bool> PublishInsetProperty =
        AvaloniaProperty.Register<GlassTopBar, bool>(nameof(PublishInset), true);

    /// <summary>暗化强度倍数（横幅上的顶栏可以略强）。</summary>
    public static readonly StyledProperty<double> DimProperty =
        AvaloniaProperty.Register<GlassTopBar, double>(nameof(Dim), 1.0);

    public double Fade { get => GetValue(FadeProperty); set => SetValue(FadeProperty, value); }
    public bool PublishInset { get => GetValue(PublishInsetProperty); set => SetValue(PublishInsetProperty, value); }
    public double Dim { get => GetValue(DimProperty); set => SetValue(DimProperty, value); }

    /// <summary>不透明底色：打开后在栏后垫一块实色底（栏高内全实色，下沿 Fade 内渐隐到透明），滚动内容不再透出来和标题文字重叠。
    /// 默认关（其他页保持玻璃效果）；收件箱顶栏开（2026-12-07 用户报顶栏透明重叠，通知 Tab 和消息 Tab 共用这条顶栏，一起覆盖）。</summary>
    public static readonly StyledProperty<bool> OpaqueBackgroundProperty =
        AvaloniaProperty.Register<GlassTopBar, bool>(nameof(OpaqueBackground), false);

    public bool OpaqueBackground { get => GetValue(OpaqueBackgroundProperty); set => SetValue(OpaqueBackgroundProperty, value); }

    /// <summary>
    /// 顶端满模糊段（dp，从页面顶端算）。NaN = 自动：顶栏高于 56dp 时（多行：标题 + 分页 + 筛选），除最后 56dp 外全段满模糊，
    /// 让分页 / 筛选文字下面不透出内容重影；单行顶栏（只有玻璃按钮）整段渐进，与 dock 对称。
    /// </summary>
    public static readonly StyledProperty<double> HoldProperty =
        AvaloniaProperty.Register<GlassTopBar, double>(nameof(Hold), double.NaN);

    public double Hold { get => GetValue(HoldProperty); set => SetValue(HoldProperty, value); }

    private readonly ProgressiveBlur _blur = new() { Edge = BlurEdge.Top, BlurRadius = 12 };

    /// <summary>不透明底色层（OpaqueBackground 开时才有）：盖住栏高 + 下沿 Fade，渐变实色。</summary>
    private Border? _bg;

    static GlassTopBar()
    {
        AffectsMeasure<GlassTopBar>(FadeProperty);
        AffectsArrange<GlassTopBar>(HoldProperty);
        VerticalAlignmentProperty.OverrideDefaultValue<GlassTopBar>(VerticalAlignment.Top);
    }

    public GlassTopBar()
    {
        ClipToBounds = false;
        Children.Insert(0, _blur);
        // 顶栏位置守卫：见冷启动下沉（IMPLEMENTATION.md「顶栏冷启动下沉」）。
        LayoutUpdated += (_, _) => GuardPosition();
    }

    /// <summary>位置守卫触发次数（调试 / 探针用）：布局正常时为 0。</summary>
    public static int PositionCorrections { get; private set; }

    /// <summary>
    /// 页面顶边在窗口里的 Y（可继承附加属性，由 MainView 在 ApplySafeArea 里写到 PageHost 上：
    /// 桌面标题条高度 + PageHost.Margin.Top）。守卫用它算顶栏在窗口里应有的位置，
    /// 这样页面整体下沉（父容器本身沉了，相对父容器量不到，v2 的盲区）也能被发现。
    /// </summary>
    public static readonly AttachedProperty<double> PageTopProperty =
        AvaloniaProperty.RegisterAttached<GlassTopBar, double>("PageTop", typeof(GlassTopBar), 0, inherits: true);

    public static double GetPageTop(Control c) => c.GetValue(PageTopProperty);
    public static void SetPageTop(Control c, double v) => c.SetValue(PageTopProperty, v);

    /// <summary>页面整体下沉的上报次数（调试 / 探针用）。</summary>
    public static int PageSinkReports { get; private set; }

    /// <summary>
    /// 页面整体下沉时触发：栏自己的布局是对的（Bounds.Y ≈ 设计 Margin.Top），
    /// 但它在窗口里的位置比 PageTop + 设计 Margin.Top 低——沉的是父容器 / 页面，
    /// 栏自己修不了（改 Margin 会打坏 Reserve 与首帖位置），由 MainView 重算安全区。
    /// 同一轮下沉只报一次，位置回来后复位。订阅方：MainView。
    /// </summary>
    public static event Action<GlassTopBar>? PageSinkDetected;

    /// <summary>最近一次窗口层检查量到的值（调试 / 探针用）。</summary>
    public double LastWindowY { get; private set; }
    public double LastExpectedY { get; private set; }

    /// <summary>测试 / 诊断用：立即跑一次完整位置守卫（布局层 + 渲染层 + 窗口层）。</summary>
    public void CheckNow() => GuardPosition();

    /// <summary>
    /// 顶栏位置守卫 v3：v2 只在 attach 后 30 帧 + 安全区变化后 10 帧里检查，
    /// 冷启动偏移可以出现在那之后（信息流数据 2 秒才到、骨架撤掉、图片陆续加载），
    /// 守卫停了就再也等不到下一次检查——2026-12-08 用户真机仍下沉。
    /// v3 改成常驻：布局事件 + 安全区变化 + 首帧照旧，另加 1 秒定时器兜底
    /// （只量两次 TranslatePoint，挂起时跳过，开销可忽略；detach 即停）。
    /// 另补 v2 的两个盲区：① 只量相对父容器，父容器本身沉了看不见（C2/C3），
    /// 现在加窗口层检查（相对 TopLevel，与 PageTop + 设计 Margin.Top 对比），
    /// 页面整体下沉时上报 MainView 重算安全区；② 只用 RenderTransform 纠，
    /// 布局层沉了（Bounds.Y 偏了）时 Reserve 跟着错、首帖也一起沉，
    /// 现在布局层偏了直接用 Margin.Top 纠回，Bounds.Bottom 与首帖位置一起回。
    /// 纠正顺序：先布局层（改 Margin 会重布局，本轮只做这一件、等结算），
    /// 再渲染层（v2 原样），最后窗口层（只上报、不动手）。
    /// </summary>
    private TopLevel? _topLevel;
    private int _frameChecksLeft;
    private bool _frameLoopRunning;
    private int _frameGeneration;
    private DispatcherTimer? _guardTimer;
    private double _attachMarginTop;
    private bool _pageSinkReported;

    /// <summary>
    /// 设计 Margin.Top：挂到视觉树时 Margin.Top 的值（首页为 0；全出血页由
    /// SafeArea.TopMargin 管时，设计值 = TopMargin + TopInset，现算现取）。
    /// 守卫自己的 Margin 纠正不改它；TopMargin/TopInset 变了设计值跟着变。
    /// </summary>
    private double DesignMarginTop
    {
        get
        {
            var tm = SafeArea.GetTopMargin(this);
            return double.IsNaN(tm) ? _attachMarginTop : tm + SafeArea.GetTopInset(this);
        }
    }

    /// <summary>
    /// 顶栏位置守卫：条在父容器里的设计位置是 Margin.Top（正常为 0）。
    /// 安卓冷启动首帧，条偶尔会被布局到比设计位置低约一个栏高的地方（内容留白正常、只条下沉；
    /// ContentPage 安全区与首帧 insets 实测都正常，见 IMPLEMENTATION.md），且 Bounds 不一定反映
    /// 这次偏移，所以用 TranslatePoint 量相对父容器的实际渲染位置；偏了就用一个不参与布局的
    /// RenderTransform 把它平移回去。数学：渲染位置 = 布局位置 + 当前变换，
    /// 新变换 = 当前变换 −（渲染位置 − 设计位置），直接求解、不触发重布局、不会振荡；
    /// 底下的布局偏移消失时，下一帧自动算回 0 并撤掉变换。条上没有别的 RenderTransform
    /// （Jelly 只动里面的按钮），若遇到非平移变换则不动它。
    /// </summary>
    private void GuardPosition()
    {
        if (Parent is not Visual parent) return;
        // —— 布局层：条自己的布局 Y（Bounds.Y）应等于设计 Margin.Top。
        // 偏了说明布局时就被放低了（不是渲染变换），只纠渲染层没用：Bounds.Bottom
        // 跟着偏，Reserve 与首帖位置一起沉。用 Margin.Top 直接求解纠回布局，
        // Bounds.Bottom 与 Reserve 一起回；本轮只做这一件，等布局结算后再量渲染层。
        var designTop = DesignMarginTop;
        var layoutErr = Bounds.Y - designTop;
        if (Math.Abs(layoutErr) >= 1)
        {
            Margin = new Thickness(Margin.Left, Margin.Top - layoutErr, Margin.Right, Margin.Bottom);
            PositionCorrections++;
            return;
        }
        // —— 渲染层（v2 原样）：布局对、渲染偏（残留变换 / 祖先变换）时用不参与布局的
        // RenderTransform 反向纠正；非平移变换不动它。
        if (RenderTransform is not null && RenderTransform is not TranslateTransform) return;
        var pt = this.TranslatePoint(new Point(0, 0), parent);
        if (pt is null) return;
        // 注意：对 designTop 量，不是 Margin.Top——布局层纠过之后 Margin.Top 已是补偿值，
        // 再对它量会把栏多推一次。
        var err = pt.Value.Y - designTop;
        var currentY = RenderTransform is TranslateTransform cur ? cur.Y : 0;
        var next = currentY - err;
        if (Math.Abs(next) < 0.5)
        {
            if (RenderTransform is not null) { RenderTransform = null; PositionCorrections++; }
        }
        else if (RenderTransform is not TranslateTransform old || Math.Abs(old.Y - next) >= 0.5)
        {
            RenderTransform = new TranslateTransform(0, next);
            PositionCorrections++;
        }
        // —— 窗口层：页面整体下沉检测（只上报、不动手）。
        CheckPageSink();
    }

    /// <summary>
    /// 窗口层检查：栏在窗口里的位置应为 PageTop + 设计 Margin.Top。
    /// 布局层已对（Bounds.Y ≈ 设计值）但窗口位置偏了 → 沉的是父容器 / 页面本身，
    /// 栏改 Margin 会打坏 Reserve 与首帖位置，所以只上报一次（MainView 重算安全区），
    /// 位置回来后复位、可再报。
    /// </summary>
    private void CheckPageSink()
    {
        if (_topLevel is null || !IsArrangeValid || Bounds.Height <= 0) return;
        var expected = GetPageTop(this) + DesignMarginTop;
        var pt = this.TranslatePoint(new Point(0, 0), _topLevel);
        if (pt is null) return;
        LastWindowY = pt.Value.Y;
        LastExpectedY = expected;
        if (Math.Abs(pt.Value.Y - expected) < 0.5) { _pageSinkReported = false; return; }
        if (Math.Abs(Bounds.Y - DesignMarginTop) >= 0.5 || _pageSinkReported) return;
        _pageSinkReported = true;
        PageSinkReports++;
        PageSinkDetected?.Invoke(this);
    }

    /// <summary>测量 / 截图用：底下那条渐进模糊。</summary>
    public ProgressiveBlur Blur => _blur;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyTint();
        UpdateBackground();
        _attachMarginTop = Margin.Top;
        _pageSinkReported = false;
        // 守卫 v2 的两个新增触发点（见上面注释）：真实安全区到达 + 首帧渲染。
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel?.InsetsManager is { } insets)
            insets.SafeAreaChanged += OnSafeAreaChanged;
        GuardPosition();
        ArmFrameChecks(30);
        // v3 兜底定时器：偏移可以出现在 30 帧窗口之后（冷启动数据晚到），
        // 每秒再量一次；detach 即停。
        _guardTimer?.Stop();
        _guardTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _guardTimer.Tick += (_, _) => GuardPosition();
        _guardTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _guardTimer?.Stop();
        _guardTimer = null;
        if (_topLevel?.InsetsManager is { } insets)
            insets.SafeAreaChanged -= OnSafeAreaChanged;
        _topLevel = null;
        _frameChecksLeft = 0;
        _frameLoopRunning = false;
        _frameGeneration++;
        _pageSinkReported = false;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e)
    {
        // 真实安全区到达：页边距会变、布局会重跑，但守卫在布局中量到的可能是
        // 提交前的位置，下一帧再量一次才准。
        ArmFrameChecks(10);
        GuardPosition();
    }

    private void ArmFrameChecks(int frames)
    {
        _frameChecksLeft = Math.Max(_frameChecksLeft, frames);
        if (_frameLoopRunning) return;
        _frameLoopRunning = true;
        RequestFrame(++_frameGeneration);
    }

    private void RequestFrame(int gen)
    {
        var tl = _topLevel;
        if (tl is null || gen != _frameGeneration || _frameChecksLeft <= 0)
        {
            _frameLoopRunning = false;
            return;
        }
        tl.RequestAnimationFrame(_ =>
        {
            if (gen != _frameGeneration) return;
            GuardPosition();
            if (_topLevel is null || --_frameChecksLeft <= 0)
            {
                _frameLoopRunning = false;
                return;
            }
            RequestFrame(gen);
        });
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty || change.Property == DimProperty) { ApplyTint(); UpdateBackground(); }
        else if (change.Property == BoundsProperty || change.Property == PublishInsetProperty) Publish();
        if (change.Property == BoundsProperty) { GuardPosition(); UpdateBackground(); }
        else if (change.Property == OpaqueBackgroundProperty) { ApplyTint(); UpdateBackground(); }
        else if (change.Property == PageTopProperty) GuardPosition();
    }

    /// <summary>不透明底色层：实色取当前主题的页面底色（Dx.Color.Background）——按控件自己的主题查，
    /// Application 级查到的是深色字典（浅色是页面级 ThemeVariant 覆盖），改前浅色收件箱顶栏是 #0C1214 黑底。
    /// 栏高内全实色，下沿 Fade 内渐隐到透明。height &lt; 0 时用当前 Bounds 高度（布局完成后才准；首次布局前先给全实色，布局完成后再按栏高重算断点）。</summary>
    private void UpdateBackground(double height = -1)
    {
        if (!OpaqueBackground)
        {
            if (_bg is not null) { Children.Remove(_bg); _bg = null; }
            return;
        }
        if (_bg is null)
        {
            _bg = new Border { IsHitTestVisible = false };
            Children.Insert(1, _bg);
        }
        var h = height >= 0 ? height : Bounds.Height;
        _bg.Background = BackgroundBrush(h);
    }

    private IBrush BackgroundBrush(double h)
    {
        var color = Color.FromRgb(0x0C, 0x12, 0x14);
        if (this.TryFindResource("Dx.Color.Background", ActualThemeVariant, out var r) && r is Color found) color = found;
        else if (Application.Current?.TryFindResource("Dx.Color.Background", ActualThemeVariant, out var r2) == true && r2 is Color found2) color = found2;
        var solid = Color.FromArgb(255, color.R, color.G, color.B);
        if (h <= 0 || Fade <= 0) return new SolidColorBrush(solid);
        var clear = Color.FromArgb(0, color.R, color.G, color.B);
        var cut = h / (h + Fade);
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(solid, 0),
                new GradientStop(solid, cut),
                new GradientStop(clear, 1),
            },
        };
    }

    private void ApplyTint()
    {
        var dark = ActualThemeVariant != ThemeVariant.Light;
        // 与 dock 的暗化同系；顶栏有文字，浅色略强一些（Off 档 ProgressiveBlur 会再自动加深）
        var a = Math.Clamp(Dim, 0, 3);
        // 玻璃关（Ynhuit 启动强制 Off）：没有模糊，半透明暗化挡不住正文——滚动时帖子标题和搜索胶囊叠字。
        // 所以 Off 档下实色顶栏只给开了 OpaqueBackground 的顶栏（收件箱）；其他页的顶栏仍走下面的半透明暗化。
        // 不加这道门的话，这块实色遮挡布会铺到每一个有 GlassTopBar 的页面上（主页/信息流/搜索/社区全中招，
        // 2026-12-07 用户报：收件箱的顶部遮挡布跑到个人主页去了）。取色按控件自己的主题（同 MarkdownView 的教训：
        // Application 级是深色字典，浅色下会取成 #0C1214）。
        if (OpaqueBackground && GlassSettings.Current.Quality == GlassQuality.Off && a > 0
            && this.TryFindResource("Dx.Brush.Background", ActualThemeVariant, out var bg) && bg is ISolidColorBrush sb)
        {
            _blur.DimColor = Color.FromArgb(255, sb.Color.R, sb.Color.G, sb.Color.B);
            if (!_solid) { _solid = true; InvalidateArrange(); }
            return;
        }
        if (_solid) { _solid = false; InvalidateArrange(); }
        _blur.DimColor = dark ? Color.FromArgb((byte)Math.Min(255, 84 * a), 0, 0, 0)
                              : Color.FromArgb((byte)Math.Min(255, 96 * a), 255, 255, 255);
    }

    /// <summary>Off 档实色顶栏（只在 OpaqueBackground 开时进此分支）：实色铺满整条顶栏（含状态栏），只在下沿 Fade 段渐隐。</summary>
    private bool _solid;

    private void Publish()
    {
        if (!PublishInset || Parent is not Control p) return;
        var reserve = Math.Ceiling(Bounds.Bottom);
        if (Math.Abs(TopBarInset.GetReserve(p) - reserve) > 0.5) TopBarInset.SetReserve(p, reserve);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = 0.0; var h = 0.0;
        foreach (var c in Children)
        {
            if (c == _blur || c == _bg) continue;
            c.Measure(availableSize);
            w = Math.Max(w, c.DesiredSize.Width); h = Math.Max(h, c.DesiredSize.Height);
        }
        _blur.Measure(new Size(double.IsInfinity(availableSize.Width) ? w : availableSize.Width, h + Fade + Margin.Top));
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var c in Children)
            if (c != _blur && c != _bg) c.Arrange(new Rect(finalSize));
        // 模糊从页面顶端（含状态栏 / Margin.Top）铺到下沿 + Fade；不参与点击
        _blur.Arrange(new Rect(-Margin.Left, -Margin.Top, finalSize.Width + Margin.Left + Margin.Right,
            finalSize.Height + Margin.Top + Fade));
        var hold = double.IsNaN(Hold) ? Math.Max(0, finalSize.Height - 56) : Hold;
        _blur.Hold = _solid ? finalSize.Height + Margin.Top : hold > 0 ? hold + Margin.Top : 0;
        // 不透明底色：盖住栏高，再往下延 Fade 渐隐（渐变断点按栏高算，见 UpdateBackground）。
        UpdateBackground(finalSize.Height);
        if (_bg is not null) _bg.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height + Fade));
        return finalSize;
    }
}
