using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Styling;
using Duxiva.Controls;
using Duxiva.Controls.Glass;
using Duxiva.Controls.Motion;
using Duxiva.Services;
using Duxiva.ViewModels.Shell;
using SkiaSharp;

namespace Duxiva.Views.Shell;

/// <summary>
/// Dock 几何（全部按屏宽算，单位 dp）。坐标系 = GlassDock 自身（高 = BlurH，底边 = 屏幕底）。
/// 底部按 7:3 分区：左 70% 里水平居中一个胶囊（高 H，两端半圆半径 r = H/2）；
/// 右 30% 里居中一个异形底座 = 小圆(r) + 大圆(R = 1.15r) + 两条外公切线；两圆下沿与胶囊下沿对齐。
/// </summary>
public readonly record struct DockMetrics(
    double Width, double Edge, double Bottom, double H, double R1, double R2, double D,
    double Pad, double ItemW, double CapW, double CapX, double BaseX, double BaseW, double BaseH,
    double BlurH, double Reserve, double IconSize)
{
    /// <summary>胶囊 / 两圆的共同下沿（GlassDock 坐标）。</summary>
    public double BottomY => BlurH - Bottom;
    public double CapY => BottomY - H;
    /// <summary>底座控件四周留 1px（形状不贴控件边，位移图 EDT 需要）；控件高取整，形状下沿 = 控件高 − 1，落在整像素上与胶囊下沿重合。</summary>
    public double BaseY => BottomY - BaseH + 1;
    /// <summary>底座本地坐标里两圆的共同下沿。</summary>
    public double ShapeBottom => BaseH - 1;
    /// <summary>底座本地坐标里的小圆 / 大圆圆心 x。</summary>
    public double SmallCx => 1 + R1;
    public double BigCx => 1 + R1 + D;

    /// <summary>dp 基准：胶囊高 64（r = 32，比原来 56 大一圈，手指好点）；窄屏按分区可用宽度缩小，最低 r = 20。
    /// 左右分区 6.7:3.3：412 宽时胶囊侧 (412×0.67−24)/8.6 ≈ 29、底座侧 (412×0.33−26)/3.91 ≈ 28，r 取 28、胶囊高 56；
    /// 原来 7:3 时底座侧只有 24.9，r 被卡在 24、胶囊只有 48 高，BaseRadius 再大也没用。宽屏上 r 能到 32、胶囊 64。</summary>
    public const double BaseRadius = 32, MinRadius = 20, BigRatio = 1.15, LeftSplit = 0.67;
    /// <summary>两圆圆心距 = 0.82 × (r + R)：两圆略交叠，公切线围成一整块。</summary>
    public const double CenterK = 0.82;
    /// <summary>胶囊单格宽 = 1.04 H；胶囊内边距 = 0.07 H。</summary>
    public const double ItemK = 1.04, PadK = 0.07;

    public static DockMetrics Compute(double width, int leftCount)
    {
        var w = Math.Max(1, width);
        var n = Math.Max(1, leftCount);
        var edge = Math.Round(Math.Clamp(w * 0.03, 8, 18));
        var bottom = Math.Round(Math.Clamp(w * 0.028, 10, 18));
        var baseK = 1 + BigRatio + CenterK * (1 + BigRatio);                 // 底座宽 / r
        var rRight = (w * (1 - LeftSplit) - 2 * edge - 2) / baseK;
        var rLeft = (w * LeftSplit - 2 * edge) / (2 * (ItemK * n + 2 * PadK));
        var r = Math.Floor(Math.Max(MinRadius, Math.Min(BaseRadius, Math.Min(rRight, rLeft))));
        var h = 2 * r;
        var big = BigRatio * r;
        var d = CenterK * (r + big);
        var pad = Math.Max(3, Math.Round(h * PadK));
        var itemW = Math.Round(h * ItemK);
        var capW = n * itemW + 2 * pad;
        var capX = Math.Round((w * LeftSplit - capW) / 2);
        var shapeW = r + d + big;
        var baseW = Math.Ceiling(shapeW) + 2;
        var baseX = Math.Round(w * LeftSplit + (w * (1 - LeftSplit) - shapeW) / 2 - 1);
        var blurH = bottom + Math.Ceiling(2 * big) + Math.Round(h * 0.5);
        var reserve = bottom + Math.Ceiling(2 * big) + 8;
        return new DockMetrics(w, edge, bottom, h, r, big, d, pad, itemW, capW, capX, baseX, baseW, Math.Ceiling(2 * big) + 2,
            blurH, reserve, Math.Round(h * 0.40));
    }
}

/// <summary>
/// 液态玻璃底部 Dock（替换旧的 FloatingNav 胶囊）。DataContext = <see cref="TabBarViewModel"/>（AppServices.Tabs），
/// 主外壳、社区主页、社区关于页共用。全宽渐进模糊垫底，左胶囊 + 右异形底座都是 <see cref="LiquidGlass"/>；没有任何文字。
/// 选中：图标点亮（实心 + 品牌色）+ 一枚玻璃选择透镜在胶囊里按弹簧滑动（拉伸随速度）；Bots 小圆选中时内嵌圆形透镜，
/// 「我的」选中时头像外圈品牌色。按下：所在玻璃 Pressed 形变 + 图标弹簧缩放。
/// 性能：只有弹簧运行时逐帧更新；静止时不重绘。玻璃档位（含 Off）由 LiquidGlass / ProgressiveBlur 自己读取。
/// </summary>
public sealed class GlassDock : Panel
{
    /// <summary>选择透镜在胶囊里的位置（单位 = 格，0 = 第一个图标）。</summary>
    public static readonly StyledProperty<double> LensPosProperty =
        AvaloniaProperty.Register<GlassDock, double>(nameof(LensPos));
    /// <summary>胶囊透镜显隐（0..1，选中项在右侧底座时收起）。</summary>
    public static readonly StyledProperty<double> LensShowProperty =
        AvaloniaProperty.Register<GlassDock, double>(nameof(LensShow));
    /// <summary>Bots 小圆里的圆形透镜（0..1）。</summary>
    public static readonly StyledProperty<double> BotLensProperty =
        AvaloniaProperty.Register<GlassDock, double>(nameof(BotLens));

    /// <summary>透镜落点果冻：到位瞬间接过速度拉伸量，欠阻尼摆两三下归零（水滴「啪」地吸附）。</summary>
    public static readonly StyledProperty<double> LensWobbleProperty =
        AvaloniaProperty.Register<GlassDock, double>(nameof(LensWobble));
    public double LensWobble { get => GetValue(LensWobbleProperty); set => SetValue(LensWobbleProperty, value); }

    public double LensPos { get => GetValue(LensPosProperty); set => SetValue(LensPosProperty, value); }
    public double LensShow { get => GetValue(LensShowProperty); set => SetValue(LensShowProperty, value); }
    public double BotLens { get => GetValue(BotLensProperty); set => SetValue(BotLensProperty, value); }

    public static readonly Color OnlineColor = Color.Parse("#14C8B4");

    private readonly ProgressiveBlur _blur = new() { Edge = BlurEdge.Bottom, BlurRadius = 12 };
    private readonly LiquidGlass _capsule = new() { Profile = LensProfile.Standard };
    private readonly LiquidGlass _base = new() { Profile = LensProfile.Standard };
    private readonly LiquidGlass _lens = new() { ShadowOpacity = 0.45, Profile = LensProfile.Thin, IsHitTestVisible = false };
    private readonly LiquidGlass _botLens = new() { ShadowOpacity = 0.35, Profile = LensProfile.Thin, IsHitTestVisible = false };
    private readonly SlotPanel _row;
    private readonly BasePanel _basePanel;
    private readonly Dictionary<string, DockItemView> _items = new();
    private readonly DockItemView _bot, _me;
    private readonly List<string> _order = new();
    private readonly Spring _lensSpring, _lensShowSpring, _botLensSpring, _lensWobbleSpring;
    private double _lensTarget;
    private bool _lensArriving;

    private TabBarViewModel? _vm;
    private DockMetrics _m;
    private bool _hasMetrics;
    private bool _primed;

    // ---- 透镜手指拖动 ----
    /// <summary>拖动阈值：横向移动超过 10dp 才算拖（小于它仍是点按）；吸附：松手时取最近的格。</summary>
    public const double LensDragThreshold = 10;

    /// <summary>已按下、未超过阈值（可能是点按，也可能是拖动的开始）。</summary>
    private bool _lensDragArmed;
    /// <summary>拖动进行中（已超过阈值）：透镜直接跟手指走，不经过弹簧。</summary>
    private bool _lensDragging;
    /// <summary>按下点（GlassDock 坐标）。</summary>
    private Point _dragStart;

    public GlassDock()
    {
        VerticalAlignment = VerticalAlignment.Bottom;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        ClipToBounds = false;

        _row = new SlotPanel(this) { Background = Brushes.Transparent };
        _row.Children.Add(_lens);
        _capsule.Child = _row;

        _basePanel = new BasePanel(this);
        _bot = new DockItemView(this, "bots", "Bots", "Ph.Robot", "Ph.RobotFill");
        _me = DockItemView.Avatar(this);
        _basePanel.Children.Add(_botLens);
        _basePanel.Children.Add(_bot);
        _basePanel.Children.Add(_me);
        _base.Child = _basePanel;
        _base.ShapeProvider = BaseShape;

        Children.Add(_blur);
        Children.Add(_capsule);
        Children.Add(_base);

        foreach (var (key, name, icon, fill) in new[]
                 {
                     ("home", Loc.T("dock.home"), "Ph.House", "Ph.HouseFill"),
                     ("create", Loc.T("dock.create"), "Ph.PlusCircle", "Ph.PlusCircleFill"),
                     ("inbox", Loc.T("dock.inbox"), "Ph.Bell", "Ph.BellFill"),
                     ("discover", Loc.T("dock.discover"), "Ph.Compass", "Ph.CompassFill"),
                 })
            _items[key] = new DockItemView(this, key, name, icon, fill);

        _lensSpring = new Spring(this, LensPosProperty, new SpringConfig(300, 24));
        _lensShowSpring = new Spring(this, LensShowProperty, SpringConfig.Snappy);
        _botLensSpring = new Spring(this, BotLensProperty, SpringConfig.Snappy);
        _lensWobbleSpring = new Spring(this, LensWobbleProperty, Jelly.WobbleSpring) { RestDelta = 0.002, RestVelocity = 0.05 };
        RebuildOrder();
    }

    internal DockMetrics Metrics => _m;

    // ───────────── 数据 ─────────────

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as TabBarViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmChanged;
        _primed = false;
        RebuildOrder();
        SyncAll();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UserSettings.Current.PropertyChanged += OnSettingsChanged;
        ActualThemeVariantChanged += OnThemeChanged;
        ApplyTints();
        PublishReserve();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        UserSettings.Current.PropertyChanged -= OnSettingsChanged;
        ActualThemeVariantChanged -= OnThemeChanged;
        _primed = false;
    }

    private void OnThemeChanged(object? s, EventArgs e) => ApplyTints();

    private void ApplyTints()
    {
        var dark = ActualThemeVariant != ThemeVariant.Light;
        _lens.TintColor = dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(150, 255, 255, 255);
        _botLens.TintColor = _lens.TintColor;
        _blur.DimColor = dark ? Color.FromArgb(70, 0, 0, 0) : Color.FromArgb(40, 255, 255, 255);
    }

    private void OnSettingsChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(UserSettings.DockOrder)) return;
        RebuildOrder();
        SyncSelection(animate: false);
    }

    private void OnVmChanged(object? s, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TabBarViewModel.Selected): SyncSelection(animate: true); break;
            case nameof(TabBarViewModel.ShowDiscover): RebuildOrder(); SyncSelection(animate: false); break;
            default: SyncBadges(); break;
        }
    }

    /// <summary>左侧顺序 = UserSettings.DockOrder（未知键忽略，缺的补在后面）；「社区推荐」按资格显示。</summary>
    private void RebuildOrder()
    {
        var saved = UserSettings.Current.DockOrder;
        var keys = saved.Where(_items.ContainsKey).Concat(UserSettings.DefaultDockOrder.Where(k => !saved.Contains(k))).Distinct()
            .Where(k => k != "discover" || (_vm?.ShowDiscover ?? false)).ToList();
        if (keys.SequenceEqual(_order) && _row.Children.Count == keys.Count + 1) return;
        _order.Clear(); _order.AddRange(keys);
        // 透镜保持第 0 个子元素（画在图标下面）
        while (_row.Children.Count > 1) _row.Children.RemoveAt(1);
        foreach (var k in keys) _row.Children.Add(_items[k]);
        _hasMetrics = false;
        InvalidateMeasure();
    }

    private void SyncAll()
    {
        if (_vm is null) return;
        _me.AvatarUrl = _vm.AvatarUrl;
        SyncBadges();
        SyncSelection(animate: false);
    }

    private void SyncBadges()
    {
        if (_vm is null) return;
        _me.AvatarUrl = _vm.AvatarUrl;
        _items["inbox"].SetBadge(_vm.HasInboxBadge ? _vm.InboxBadgeText : null);
        _bot.SetBadge(_vm.HasBotBadge ? _vm.BotBadgeText : null);
        _bot.Online = _vm.IsBotOnline;
        _me.Online = _vm.IsUserOnline;
    }

    private static string? KeyOf(AppTab t) => t switch
    {
        AppTab.Home => "home", AppTab.Inbox => "inbox", AppTab.Discover => "discover", _ => null,
    };

    private void SyncSelection(bool animate)
    {
        if (_vm is null) return;
        var sel = _vm.Selected;
        var key = KeyOf(sel);
        foreach (var (k, v) in _items) v.Selected = k == key;
        _bot.Selected = sel == AppTab.Bots;
        _me.Selected = sel == AppTab.Profile;

        var idx = key is null ? -1 : _order.IndexOf(key);
        animate &= _primed && TopLevel.GetTopLevel(this) is not null;
        if (idx >= 0)
        {
            if (!animate) { _lensSpring.Snap(idx); _lensShowSpring.Snap(1); }
            else
            {
                if (LensShow < 0.05) _lensSpring.Snap(idx);
                else if (Math.Abs(LensPos - idx) > 0.01)
                {
                    _lensTarget = idx; _lensArriving = !MotionPrefs.Reduced;
                    _lensWobbleSpring.Snap(0);
                    _lensSpring.AnimateTo(idx);
                }
                _lensShowSpring.AnimateTo(1);
            }
        }
        else if (animate) _lensShowSpring.AnimateTo(0);
        else _lensShowSpring.Snap(0);

        var bot = sel == AppTab.Bots ? 1 : 0;
        if (animate) _botLensSpring.AnimateTo(bot); else _botLensSpring.Snap(bot);
        _primed = true;
    }

    internal void Activate(string key)
    {
        if (_vm is null) return;
        var tab = key switch
        {
            "home" => AppTab.Home, "create" => AppTab.Create, "inbox" => AppTab.Inbox, "discover" => AppTab.Discover,
            "bots" => AppTab.Bots, _ => AppTab.Profile,
        };
        _vm.SelectCommand.Execute(tab);
    }

    internal void SetPressed(DockItemView item, bool pressed)
    {
        // 透镜鼓起量由 Jelly 按按压形变连续写入 PressAmount（代替布尔 Pressed 的硬切换）
        if (pressed) Jelly.SetGlass(item, item == _bot || item == _me ? _base : _capsule);
        InvalidateStrip();
    }

    // ───────────── 透镜手指拖动 ─────────────
    //
    // 手指按住透镜（实际是按住胶囊里的某个标签，透镜画在图标下面）或 dock 栏空白处横向拖动时，
    // 透镜跟手走；松手时吸附到最近的标签并切换到该标签。点按（移动 < 10dp）仍是点按。
    // 两条进入路径共用同一台状态机：
    //   - 按在标签上：DockItemView 捕获了指针，移动事件走 DockItemView.OnPointerMoved → 这里的 LensDragMove；
    //   - 按在胶囊空白处：事件冒泡到 GlassDock 自身的 OnPointerPressed/Moved/Released。
    // 拖动中停掉透镜弹簧、直接写 LensPos（OnPropertyChanged 里 UpdateLensTransform 实时跟手）；
    // 松手时调 Activate 走原来的切换路径，弹簧动画照常跑。Xvfb 下测不了真机触摸，需用户真机验证。

    /// <summary>按下：记录起点（可能是点按，也可能是拖动的开始）。</summary>
    internal void LensDragPress(Point pos)
    {
        _lensDragArmed = true;
        _lensDragging = false;
        _dragStart = pos;
    }

    /// <summary>移动：未超阈值时只判断；超阈值后进入拖动：停掉透镜弹簧、透镜立即显示，位置直接按手指 x 算（不经过弹簧）。</summary>
    internal void LensDragMove(Point pos)
    {
        if (!_lensDragArmed) return;
        if (!_lensDragging)
        {
            if (Math.Abs(pos.X - _dragStart.X) <= LensDragThreshold) return;
            // 进入拖动：停掉正在跑的透镜弹簧，透镜立即显示（哪怕当前选中的是 Bots / 我的，透镜本来是收起的）
            _lensDragging = true;
            _lensArriving = false;
            _lensSpring.Stop();
            _lensShowSpring.Snap(1);
        }
        if (!_hasMetrics || _order.Count == 0) return;
        // 手指 x → 格坐标：透镜左缘 = CapX + Pad + LensPos * ItemW，手指对准透镜中心
        var raw = (pos.X - _m.CapX - _m.Pad - _m.ItemW / 2) / _m.ItemW;
        LensPos = Math.Clamp(raw, 0, _order.Count - 1);
    }

    /// <summary>抬起：拖动中 → 吸附到最近的格并切换到该标签（弹簧动画）；只是点按 → 返回 false，由调用方走原来的点按逻辑。</summary>
    internal bool LensDragRelease()
    {
        var wasDragging = _lensDragging;
        _lensDragArmed = false;
        _lensDragging = false;
        if (!wasDragging) return false;
        if (!_hasMetrics || _order.Count == 0) return true;
        var idx = (int)Math.Round(Math.Clamp(LensPos, 0, _order.Count - 1));
        Activate(_order[idx]);
        return true;
    }

    /// <summary>指针捕获丢失：拖动中按取消处理，透镜弹回当前选中项。</summary>
    internal void LensDragCancel()
    {
        var wasDragging = _lensDragging;
        _lensDragArmed = false;
        _lensDragging = false;
        if (wasDragging) SyncSelection(animate: true);
    }

    /// <summary>按在胶囊空白处（没按到标签）：捕获指针，交给拖动状态机。</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var pos = e.GetPosition(this);
        if (!_hasMetrics || pos.X < _m.CapX || pos.X > _m.CapX + _m.CapW || pos.Y < _m.CapY || pos.Y > _m.CapY + _m.H) return;
        e.Pointer.Capture(this);
        LensDragPress(pos);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_lensDragArmed) LensDragMove(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_lensDragArmed) return;
        e.Pointer.Capture(null);
        LensDragRelease();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_lensDragArmed) LensDragCancel();
    }

    // ───────────── 动画回调 ─────────────

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LensPosProperty && _lensArriving && Math.Abs(LensPos - _lensTarget) < 0.12)
        {
            // 落点：把当前速度拉伸交给欠阻尼弹簧，并反向踢一下 → 先回缩成「圆滴」再摆两三下
            _lensArriving = false;
            _lensWobbleSpring.Snap(VelocityStretch());
            _lensWobbleSpring.AnimateTo(0, -4);
        }
        if (change.Property == LensPosProperty || change.Property == LensShowProperty || change.Property == LensWobbleProperty) { UpdateLensTransform(); InvalidateStrip(); }
        else if (change.Property == BotLensProperty) { UpdateBotLens(); InvalidateStrip(); }
        else if (change.Property == BoundsProperty) PublishReserve();
    }

    /// <summary>
    /// 动画帧里把整条 Dock（渐进模糊 + 两块玻璃）一起标脏。只标透镜自己的话，合成器只重放透镜那一小块脏矩形：
    /// 模糊 / 玻璃的 Backdrop 在裁剪边缘按 Clamp 取样，会在画面里留下竖条纹（inbox 截图实测）。只在弹簧运行时调用，静止不重绘。
    /// </summary>
    internal void InvalidateStrip()
    {
        _blur.InvalidateVisual();
        _capsule.InvalidateVisual();
        _base.InvalidateVisual();
    }

    private void UpdateLensTransform()
    {
        if (!_hasMetrics) return;
        var show = Math.Clamp(LensShow, 0, 1.2);
        _lens.IsVisible = show > 0.01;
        _lens.Opacity = Math.Clamp(show, 0, 1);
        // 液态拉伸：横向随速度拉长、纵向略收（体积感），静止时恢复 1
        // 移动中按速度拉长；落点后由果冻弹簧接管（可为负 = 短暂「高圆」）
        var stretch = _lensArriving ? VelocityStretch() : Math.Clamp(LensWobble, -0.2, 0.3);
        var sx = show * (1 + stretch);
        var sy = show / (1 + stretch * 0.5);
        var dx = LensPos * _m.ItemW;
        _lens.RenderTransform = new MatrixTransform(Matrix.CreateScale(sx, sy) * Matrix.CreateTranslation(dx, 0));
    }

    private double VelocityStretch() =>
        _lensSpring.IsRunning && !MotionPrefs.Reduced ? Math.Min(0.28, Math.Abs(_lensSpring.Velocity) * 0.045) : 0;

    private void UpdateBotLens()
    {
        var s = Math.Clamp(BotLens, 0, 1.2);
        _botLens.IsVisible = s > 0.01;
        _botLens.Opacity = Math.Clamp(s, 0, 1);
        _botLens.RenderTransform = new ScaleTransform(s, s);
    }

    // ───────────── 布局 ─────────────

    private SKPath BaseShape(Size size) =>
        GlassShapes.TwoCircleTangentHull((float)_m.SmallCx, (float)_m.R1, (float)_m.BigCx, (float)_m.R2, (float)_m.ShapeBottom);

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsInfinity(availableSize.Width) ? 411 : availableSize.Width;
        var m = DockMetrics.Compute(w, _order.Count);
        if (!_hasMetrics || m != _m)
        {
            _m = m; _hasMetrics = true;
            ApplyMetrics();
        }
        foreach (var c in Children) c.Measure(new Size(w, _m.BlurH));
        return new Size(w, _m.BlurH);
    }

    private void ApplyMetrics()
    {
        _capsule.Width = _m.CapW; _capsule.Height = _m.H;
        _capsule.CornerRadius = new CornerRadius(_m.H / 2);
        _base.Width = _m.BaseW; _base.Height = _m.BaseH;
        _base.ShapeProvider = null; _base.ShapeProvider = BaseShape;   // 尺寸变了：重建形状 / 位移图缓存键
        var lh = _m.H - 2 * _m.Pad;
        _lens.Width = _m.ItemW; _lens.Height = lh;
        _lens.CornerRadius = new CornerRadius(lh / 2);
        var bl = 2 * (_m.R1 - _m.Pad);
        _botLens.Width = bl; _botLens.Height = bl;
        _botLens.CornerRadius = new CornerRadius(bl / 2);
        foreach (var it in _items.Values) it.SetSize(_m.ItemW, _m.H, _m.IconSize);
        _bot.SetSize(2 * _m.R1, 2 * _m.R1, _m.IconSize);
        _me.SetSize(2 * _m.R2, 2 * _m.R2, 2 * (_m.R2 - _m.Pad));
        UpdateLensTransform();
        UpdateBotLens();
        PublishReserve();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _blur.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
        _capsule.Arrange(new Rect(_m.CapX, _m.CapY, _m.CapW, _m.H));
        _base.Arrange(new Rect(_m.BaseX, _m.BaseY, _m.BaseW, _m.BaseH));
        return finalSize;
    }

    private void PublishReserve()
    {
        if (Parent is not Control host || !_hasMetrics) return;
        var reserve = IsVisible ? _m.Reserve : 0;
        if (Math.Abs(DockInset.GetReserve(host) - reserve) > 0.5) DockInset.SetReserve(host, reserve);
    }

    /// <summary>胶囊内：透镜 + N 个等宽格。</summary>
    private sealed class SlotPanel(GlassDock dock) : Panel
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (var c in Children) c.Measure(Size.Infinity);
            return new Size(dock._m.CapW, dock._m.H);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var m = dock._m;
            for (var i = 0; i < Children.Count; i++)
            {
                var c = Children[i];
                if (c == dock._lens) c.Arrange(new Rect(m.Pad, m.Pad, m.ItemW, m.H - 2 * m.Pad));
                else c.Arrange(new Rect(m.Pad + (i - 1) * m.ItemW, 0, m.ItemW, m.H));
            }
            return finalSize;
        }
    }

    /// <summary>底座内：小圆（Bots）+ 大圆（我的）；命中测试按真实形状。</summary>
    private sealed class BasePanel(GlassDock dock) : Panel, ICustomHitTest
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (var c in Children) c.Measure(Size.Infinity);
            return new Size(dock._m.BaseW, dock._m.BaseH);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var m = dock._m;
            var bottom = m.ShapeBottom;
            var lr = m.R1 - m.Pad;
            dock._botLens.Arrange(new Rect(m.SmallCx - lr, bottom - m.R1 - lr, 2 * lr, 2 * lr));
            dock._bot.Arrange(new Rect(m.SmallCx - m.R1, bottom - 2 * m.R1, 2 * m.R1, 2 * m.R1));
            dock._me.Arrange(new Rect(m.BigCx - m.R2, bottom - 2 * m.R2, 2 * m.R2, 2 * m.R2));
            return finalSize;
        }

        public bool HitTest(Point p)
        {
            var m = dock._m;
            var b = m.ShapeBottom;
            static double D2(double x, double y) => x * x + y * y;
            if (D2(p.X - m.SmallCx, p.Y - (b - m.R1)) <= m.R1 * m.R1) return true;
            if (D2(p.X - m.BigCx, p.Y - (b - m.R2)) <= m.R2 * m.R2) return true;
            // 公切线之间的腰部
            return p.X >= m.SmallCx && p.X <= m.BigCx && p.Y >= b - 2 * m.R2 && p.Y <= b;
        }
    }
}

/// <summary>Dock 里的一个按钮：图标（描边 / 实心两态）或头像，可带红色角标与蓝绿在线点；按下弹簧缩放。没有文字（只有无障碍名）。</summary>
public sealed class DockItemView : Panel
{
    public static readonly StyledProperty<double> PressScaleProperty =
        AvaloniaProperty.Register<DockItemView, double>(nameof(PressScale), 1.0);
    public double PressScale { get => GetValue(PressScaleProperty); set => SetValue(PressScaleProperty, value); }

    private readonly GlassDock _dock;
    private readonly string _key;
    private readonly Control _content;
    private readonly PathIcon? _outline, _fill;
    private readonly Image? _avatar;
    private readonly Border? _ring;
    private readonly Border _badge;
    private readonly TextBlock _badgeText;
    private readonly Ellipse _dot;
    private readonly Spring _press;
    private readonly bool _isAvatar;
    private double _cs = 24;
    private bool _down;

    public DockItemView(GlassDock dock, string key, string name, string? icon, string? fill, bool avatar = false)
    {
        _dock = dock; _key = key; _isAvatar = avatar;
        Background = Brushes.Transparent;
        Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetName(this, name);
        Focusable = true;

        if (avatar)
        {
            _avatar = new Image { Stretch = Stretch.UniformToFill };
            RemoteImage.SetDecodeWidth(_avatar, 128);
            var clip = new Border { ClipToBounds = true, Child = _avatar };
            _ring = new Border { BorderThickness = new Thickness(2), IsVisible = false };
            _ring.Bind(Border.BorderBrushProperty, _ring.GetResourceObservable("Dx.Brush.Brand"));
            var p = new Panel { IsHitTestVisible = false };
            p.Children.Add(clip); p.Children.Add(_ring);
            _content = p;
        }
        else
        {
            _outline = new PathIcon { Data = Geo(icon!) };
            _outline.Bind(PathIcon.ForegroundProperty, _outline.GetResourceObservable("Dx.Brush.TextPrimary"));
            _fill = new PathIcon { Data = Geo(fill!), IsVisible = false };
            _fill.Bind(PathIcon.ForegroundProperty, _fill.GetResourceObservable("Dx.Brush.Brand"));
            var p = new Panel { IsHitTestVisible = false };
            p.Children.Add(_outline); p.Children.Add(_fill);
            _content = p;
        }

        _badgeText = new TextBlock { FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _badge = new Border { Child = _badgeText, IsVisible = false, IsHitTestVisible = false };
        _badge.Bind(Border.BackgroundProperty, _badge.GetResourceObservable("Dx.Brush.Danger"));
        _dot = new Ellipse { Fill = new SolidColorBrush(GlassDock.OnlineColor), IsVisible = false, IsHitTestVisible = false };
        _dot.Bind(Shape.StrokeProperty, _dot.GetResourceObservable("Dx.Brush.Background"));

        Children.Add(_content); Children.Add(_badge); Children.Add(_dot);
        _press = new Spring(this, PressScaleProperty, SpringConfig.Snappy);
        // 水滴按压：压扁 6% + 整体缩 8%（图标比按钮更「软」），松开果冻回弹；每帧连带标脏整条 dock
        Jelly.SetDepth(this, 0.06); Jelly.SetShrink(this, 0.08);
        Jelly.Observe(this, _dock.InvalidateStrip);
    }

    public static DockItemView Avatar(GlassDock dock) => new(dock, "me", Loc.T("dock.me"), null, null, avatar: true);

    private static Geometry? Geo(string key) =>
        Application.Current?.TryFindResource(key, out var r) == true ? r as Geometry : null;

    public string? AvatarUrl
    {
        set { if (_avatar is not null && RemoteImage.GetUrl(_avatar) != value) RemoteImage.SetUrl(_avatar, value); }
    }

    public bool Selected
    {
        set
        {
            if (_outline is not null) { _outline.IsVisible = !value; _fill!.IsVisible = value; }
            if (_ring is not null) _ring.IsVisible = value;
        }
    }

    public bool Online { set => _dot.IsVisible = value; }

    public void SetBadge(string? text)
    {
        _badge.IsVisible = text is not null;
        if (text is not null) _badgeText.Text = text;
    }

    /// <summary>格子尺寸 + 内容（图标 / 头像）边长；角标、在线点按内容边长等比。</summary>
    public void SetSize(double w, double h, double content)
    {
        Width = w; Height = h; _cs = content;
        _content.Width = content; _content.Height = content;
        if (_isAvatar)
        {
            ((Border)((Panel)_content).Children[0]).CornerRadius = new CornerRadius(content / 2);
            _ring!.CornerRadius = new CornerRadius(content / 2);
        }
        else { _outline!.Width = _outline.Height = content; _fill!.Width = _fill.Height = content; }
        var bh = Math.Round(Math.Clamp(content * (_isAvatar ? 0.38 : 0.72), 14, 18));
        _badge.Height = bh; _badge.MinWidth = bh; _badge.CornerRadius = new CornerRadius(bh / 2);
        _badge.Padding = new Thickness(Math.Round(bh * 0.24), 0);
        _badgeText.FontSize = Math.Round(bh * 0.62);
        var dot = Math.Round(Math.Clamp(content * (_isAvatar ? 0.26 : 0.4), 9, 13));
        _dot.Width = _dot.Height = dot; _dot.StrokeThickness = Math.Max(1.5, Math.Round(dot * 0.2));
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var c in Children) c.Measure(Size.Infinity);
        return new Size(Width, Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cx = finalSize.Width / 2; var cy = finalSize.Height / 2; var half = _cs / 2;
        _content.Arrange(new Rect(cx - half, cy - half, _cs, _cs));
        var bw = _badge.DesiredSize.Width; var bh = _badge.DesiredSize.Height;
        // 角标：左边缘固定在图标中线右侧，数字变长向右长；头像上放在右上 45° 边缘
        // Bots 小圆右侧紧挨着大圆：角标镜像到图标左上（右边缘固定在中线左侧，数字变长向左长）
        var bx = _isAvatar ? cx + half * 0.5 : _key == "bots" ? cx - half * 0.25 - bw : cx + half * 0.25;
        var by = _isAvatar ? cy - half * 0.95 : cy - half - bh * 0.3;
        _badge.Arrange(new Rect(Math.Round(bx), Math.Round(by), bw, bh));
        var d = _dot.Width;
        var k = _isAvatar ? 0.7071 : 0.78;   // 头像：圆周 45°；图标：右下角
        _dot.Arrange(new Rect(Math.Round(cx + half * k - d / 2), Math.Round(cy + half * k - d / 2), d, d));
        return finalSize;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PressScaleProperty)
        {
            var s = PressScale;
            RenderTransform = Math.Abs(s - 1) < 0.0005 ? null : new ScaleTransform(s, s);
            _dock.InvalidateStrip();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _down = true;
        e.Pointer.Capture(this);
        e.Handled = true;
        _dock.LensDragPress(e.GetPosition(_dock));
        _dock.SetPressed(this, true);
        Jelly.Press(this, e.GetPosition(this));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_down) return;
        _dock.LensDragMove(e.GetPosition(_dock));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_down) return;
        var inside = new Rect(Bounds.Size).Contains(e.GetPosition(this));
        Release();
        e.Pointer.Capture(null);
        e.Handled = true;
        if (_dock.LensDragRelease()) return;   // 拖动松手：已吸附并切换，不再按点按处理
        if (inside) _dock.Activate(_key);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_down) { _dock.LensDragCancel(); Release(); }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Enter or Key.Space) { _dock.Activate(_key); e.Handled = true; }
    }

    private void Release()
    {
        _down = false;
        _dock.SetPressed(this, false);
        Jelly.Release(this);
    }

    /// <summary>截图工具：模拟一次点按（按下 → 抬起 → 激活）。</summary>
    public void SimulateTap()
    {
        _dock.SetPressed(this, true);
        Jelly.SimulateTap(this);
        _down = false;
        _dock.SetPressed(this, false);
        _dock.Activate(_key);
    }
}
