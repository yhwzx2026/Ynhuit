using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Duxiva.Controls.Motion;
using Duxiva.Services;

namespace Duxiva.Controls.Glass;

/// <summary>
/// 浮在按钮上方的液态玻璃透镜（帖子操作栏：投票胶囊 / 评论 / 分享 / 转帖）。
/// 子内容（按钮）照常绘制与命中；透镜是一个不可命中的 Clear <see cref="LiquidGlass"/>，ZIndex 在子内容之上，
/// 采样它下面的图标 / 数字 → 边缘折射 + 轻微放大 + 内缘高光 + 淡阴影（读起来像浮着的一颗玻璃）。
/// 按下（隧道 + handledEventsToo，不抢按钮的点击）→ Jelly 压扁 / 回弹，PressAmount 让透镜鼓起提亮。
/// 列表性能：档位封顶 <see cref="MaxQuality"/>（默认 Medium，无色散 / 闪点）；透镜宽度按 4dp 取整 → 位移图缓存命中；
/// 静止零重绘（只有 Jelly 弹簧运行时才标脏）。Off → 透镜隐藏，等同原来的纯按钮。
/// </summary>
public class ActionLens : Decorator
{
    public static readonly StyledProperty<GlassQuality> MaxQualityProperty =
        AvaloniaProperty.Register<ActionLens, GlassQuality>(nameof(MaxQuality), GlassQuality.Medium);
    /// <summary>透镜相对本控件的内缩（让出胶囊描边）。</summary>
    public static readonly StyledProperty<Thickness> LensInsetProperty =
        AvaloniaProperty.Register<ActionLens, Thickness>(nameof(LensInset), new Thickness(0.5));
    public static readonly StyledProperty<double> MagnifyProperty =
        AvaloniaProperty.Register<ActionLens, double>(nameof(Magnify), 1.045);

    public GlassQuality MaxQuality { get => GetValue(MaxQualityProperty); set => SetValue(MaxQualityProperty, value); }
    public Thickness LensInset { get => GetValue(LensInsetProperty); set => SetValue(LensInsetProperty, value); }
    public double Magnify { get => GetValue(MagnifyProperty); set => SetValue(MagnifyProperty, value); }

    private readonly LiquidGlass _lens;

    /// <summary>透镜本体（截图 / 测试驱动 Jelly 用）。</summary>
    public LiquidGlass Lens => _lens;

    public ActionLens()
    {
        _lens = new LiquidGlass
        {
            Variant = GlassVariant.Clear,
            BlurRadius = 0,             // 盖在图标上：不模糊，只折射 / 放大
            Refraction = 0.22,          // 只在外缘一圈折射：图标 / 数字在中心区保持不变形
            Profile = LensProfile.Thin,
            ShadowOpacity = 0.32,
            IsHitTestVisible = false,
            ZIndex = 1,
        };
        Jelly.SetDepth(_lens, 0.07);
        Jelly.SetShrink(_lens, 0.03);
        Jelly.Observe(_lens, InvalidateRow);   // 弹簧帧：整行标脏（相邻透镜的取样也在脏区内），避免小脏矩形边缘取样条纹
        VisualChildren.Add(_lens);
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, OnLost, RoutingStrategies.Bubble | RoutingStrategies.Direct, handledEventsToo: true);
        SyncQuality();
    }

    // 弹簧帧：本透镜 + 同一行的其它透镜都整颗重画（只标脏本透镜时，它的外扩脏区会盖到邻居半边，
    // 邻居在小脏矩形里重画 → 位移 / 放大采到脏区外上一帧的透镜输出 → 拖影）。标脏无背景的 Panel 不产生脏区。
    private void InvalidateRow()
    {
        _lens.InvalidateVisual();
        if (Parent is Panel row)
            foreach (var c in row.Children)
                if (c is ActionLens a && !ReferenceEquals(a, this) && a._lens.IsVisible) a._lens.InvalidateVisual();
    }

    private bool _down;
    private void OnPressed(object? s, PointerPressedEventArgs e)
    {
        if (!_lens.IsVisible || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _down = true; Jelly.Press(_lens, e.GetPosition(_lens));
    }
    private void OnReleased(object? s, PointerReleasedEventArgs e) { if (_down) { _down = false; Jelly.Release(_lens); } }
    private void OnLost(object? s, PointerCaptureLostEventArgs e) { if (_down) { _down = false; Jelly.Release(_lens); } }

    /// <summary>截图 / 测试：按下 → 立刻松开（同 Jelly.SimulateTap）。</summary>
    public void SimulateTap() { if (_lens.IsVisible) Jelly.SimulateTap(_lens); }
    public void SimulatePress() { if (_lens.IsVisible) Jelly.Press(_lens, haptic: false); }
    public void SimulateRelease() { if (_lens.IsVisible) Jelly.Release(_lens); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MaxQualityProperty) SyncQuality();
        else if (change.Property == MagnifyProperty) _lens.Magnify = Magnify;
        else if (change.Property == LensInsetProperty) InvalidateArrange();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        GlassSettings.Current.Changed += OnGlassChanged;
        _lens.Magnify = Magnify;
        SyncQuality();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        GlassSettings.Current.Changed -= OnGlassChanged;
        if (_down) { _down = false; Jelly.Reset(_lens); }
    }

    private void OnGlassChanged(object? s, EventArgs e) => SyncQuality();

    private void SyncQuality()
    {
        var g = GlassSettings.Current.Effective;
        var q = (GlassQuality)Math.Min((int)g, (int)MaxQuality);
        _lens.IsVisible = q != GlassQuality.Off;
        _lens.QualityOverride = q;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var r = base.ArrangeOverride(finalSize);
        var i = LensInset;
        var w = Math.Max(0, finalSize.Width - i.Left - i.Right);
        var h = Math.Max(0, finalSize.Height - i.Top - i.Bottom);
        // 宽度按 4dp 取整（分数宽度 → 同一张位移图），居中
        var qw = Math.Floor(w / 4) * 4;
        var x = i.Left + (w - qw) / 2;
        _lens.CornerRadius = new CornerRadius(h / 2);
        _lens.Arrange(new Rect(x, i.Top, qw, h));
        return r;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var s = base.MeasureOverride(availableSize);
        _lens.Measure(s);
        return s;
    }
}
