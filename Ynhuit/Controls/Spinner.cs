using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Ynhuit.Controls;

/// <summary>
/// 品牌绿圆弧加载圈。IsSpinning=true 时约 60fps 自转（DispatcherTimer 写角度后重绘：Avalonia 12 的 RenderTransform 没有动画器）；
/// IsSpinning=false 时按 Sweep（0..1）画一段静止圆弧。
/// </summary>
public sealed class Spinner : Control
{
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<Spinner, IBrush?>(nameof(Foreground));
    public static readonly StyledProperty<bool> IsSpinningProperty =
        AvaloniaProperty.Register<Spinner, bool>(nameof(IsSpinning), true);
    public static readonly StyledProperty<double> SweepProperty =
        AvaloniaProperty.Register<Spinner, double>(nameof(Sweep), 0.75);
    public static readonly StyledProperty<double> ThicknessProperty =
        AvaloniaProperty.Register<Spinner, double>(nameof(Thickness), 2.5);

    // 2026-12-07：角度按时间算（每秒 420°），挂 FrameClock。以前每次 16ms 计时器 +7°：UI 线程一忙、
    // 计时器晚到，转速就跟着掉，拉数据 / 建卡片时加载圈明显一顿一顿。
    private const double DegPerSecond = 420;
    private readonly Action<TimeSpan> _onFrame;
    private TimeSpan? _spinStart;
    private bool _ticking;
    private double _angle;
    private bool _attached;

    static Spinner()
    {
        AffectsRender<Spinner>(ForegroundProperty, SweepProperty, ThicknessProperty, IsSpinningProperty);
    }

    public Spinner()
    {
        Width = Height = 24;
        _onFrame = now =>
        {
            _spinStart ??= now;
            _angle = ((now - _spinStart.Value).TotalSeconds * DegPerSecond) % 360;
            InvalidateVisual();
        };
    }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public bool IsSpinning { get => GetValue(IsSpinningProperty); set => SetValue(IsSpinningProperty, value); }
    public double Sweep { get => GetValue(SweepProperty); set => SetValue(SweepProperty, value); }
    public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsSpinningProperty || change.Property == IsVisibleProperty) UpdateTimer();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); _attached = true; UpdateTimer(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { base.OnDetachedFromVisualTree(e); _attached = false; UpdateTimer(); }

    private void UpdateTimer()
    {
        var run = IsSpinning && IsVisible && _attached;
        if (run && !_ticking) { _ticking = true; _spinStart = null; FrameClock.Subscribe(_onFrame); }
        else if (!run && _ticking) { _ticking = false; FrameClock.Unsubscribe(_onFrame); }
    }

    public override void Render(DrawingContext context)
    {
        var brush = Foreground ?? (this.TryFindResource("Dx.Brush.Brand", ActualThemeVariant, out var r) ? r as IBrush : null) ?? Brushes.LimeGreen;
        var t = Thickness;
        var size = Math.Min(Bounds.Width, Bounds.Height) - t;
        if (size <= 0) return;
        var sweep = Math.Clamp(IsSpinning ? 0.75 : Sweep, 0, 0.999) * 360;
        if (sweep < 1) return;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var rad = size / 2;
        var start = (IsSpinning ? _angle : 0) - 90;
        Point P(double deg) => new(c.X + rad * Math.Cos(deg * Math.PI / 180), c.Y + rad * Math.Sin(deg * Math.PI / 180));
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(P(start), false);
            g.ArcTo(P(start + sweep), new Size(rad, rad), 0, sweep > 180, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(brush, t, lineCap: PenLineCap.Round), geo);
    }
}
