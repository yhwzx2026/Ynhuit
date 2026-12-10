using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Duxiva.Controls;

/// <summary>
/// 品牌绿圆弧加载圈。IsSpinning=true 时约 60fps 自转（DispatcherTimer 写角度后重绘：Avalonia 12 的 RenderTransform 没有动画器）；
/// IsSpinning=false 时按 Sweep（0..1）画一段静止圆弧，用作下拉刷新的拉动进度。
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

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private double _angle;
    private bool _attached;

    static Spinner()
    {
        AffectsRender<Spinner>(ForegroundProperty, SweepProperty, ThicknessProperty, IsSpinningProperty);
    }

    public Spinner()
    {
        Width = Height = 24;
        _timer.Tick += (_, _) => { _angle = (_angle + 7) % 360; InvalidateVisual(); };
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
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { base.OnDetachedFromVisualTree(e); _attached = false; _timer.Stop(); }

    private void UpdateTimer()
    {
        var run = IsSpinning && IsVisible && _attached;
        if (run && !_timer.IsEnabled) _timer.Start();
        else if (!run && _timer.IsEnabled) _timer.Stop();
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
