using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Duxiva.Controls;

/// <summary>
/// 视频进度条：细轨道 + 白色已播放段 + 圆形拖柄。拖动或点击跳转，
/// 拖动时把新进度写回 Value（TwoWay）并触发 SeekRequested。
/// </summary>
public class VideoScrubber : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<VideoScrubber, double>(nameof(Value),
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<VideoScrubber, IBrush?>(nameof(TrackBrush), new SolidColorBrush(Color.Parse("#66FFFFFF")));

    public static readonly StyledProperty<IBrush?> FillBrushProperty =
        AvaloniaProperty.Register<VideoScrubber, IBrush?>(nameof(FillBrush), Brushes.White);

    static VideoScrubber()
    {
        AffectsRender<VideoScrubber>(ValueProperty, TrackBrushProperty, FillBrushProperty);
        HeightProperty.OverrideDefaultValue<VideoScrubber>(32);
    }

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public IBrush? TrackBrush { get => GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public IBrush? FillBrush { get => GetValue(FillBrushProperty); set => SetValue(FillBrushProperty, value); }

    /// <summary>用户拖动 / 点击产生的新进度（0..1）。</summary>
    public event EventHandler<double>? SeekRequested;

    private bool _dragging;
    private const double ThumbRadius = 9;
    private const double TrackHeight = 3;

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width - ThumbRadius * 2;
        if (w <= 0) return;
        var cy = Bounds.Height / 2;
        var v = Math.Clamp(Value, 0, 1);
        ctx.DrawRectangle(TrackBrush, null, new RoundedRect(new Rect(ThumbRadius, cy - TrackHeight / 2, w, TrackHeight), TrackHeight / 2));
        ctx.DrawRectangle(FillBrush, null, new RoundedRect(new Rect(ThumbRadius, cy - TrackHeight / 2, w * v, TrackHeight), TrackHeight / 2));
        var r = _dragging ? ThumbRadius + 2 : ThumbRadius;
        ctx.DrawEllipse(FillBrush, null, new Point(ThumbRadius + w * v, cy), r, r);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _dragging = true;
        e.Pointer.Capture(this);
        Update(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) Update(e.GetPosition(this).X);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    private void Update(double x)
    {
        var w = Bounds.Width - ThumbRadius * 2;
        if (w <= 0) return;
        var v = Math.Clamp((x - ThumbRadius) / w, 0, 1);
        Value = v;
        SeekRequested?.Invoke(this, v);
    }
}
