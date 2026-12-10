using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Duxiva.Controls;

/// <summary>
/// 逐帧精灵图吉祥物（为看板娘预留）：一张横向 / 网格排列的序列帧 PNG，按 Fps 循环播放。
/// 例：Source="avares://Duxiva/Assets/Brand/Mascot/loading.png" Columns="6" FrameCount="24" Fps="24"。
/// 不可见时自动停表。
/// </summary>
public class SpriteMascot : Control
{
    public static readonly StyledProperty<string?> SourceProperty = AvaloniaProperty.Register<SpriteMascot, string?>(nameof(Source));
    public static readonly StyledProperty<int> ColumnsProperty = AvaloniaProperty.Register<SpriteMascot, int>(nameof(Columns), 1);
    public static readonly StyledProperty<int> FrameCountProperty = AvaloniaProperty.Register<SpriteMascot, int>(nameof(FrameCount), 1);
    public static readonly StyledProperty<double> FpsProperty = AvaloniaProperty.Register<SpriteMascot, double>(nameof(Fps), 24);

    public string? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public int Columns { get => GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public int FrameCount { get => GetValue(FrameCountProperty); set => SetValue(FrameCountProperty, value); }
    public double Fps { get => GetValue(FpsProperty); set => SetValue(FpsProperty, value); }

    /// <summary>当前帧（截图工具 / 测试可直接设）。</summary>
    public int Frame { get; set; }

    private Bitmap? _sheet;
    private DispatcherTimer? _timer;

    static SpriteMascot() => AffectsRender<SpriteMascot>(SourceProperty, ColumnsProperty, FrameCountProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            _sheet?.Dispose();
            _sheet = string.IsNullOrEmpty(Source) ? null : new Bitmap(AssetLoader.Open(new Uri(Source)));
        }
        else if (change.Property == FpsProperty && _timer is not null)
            _timer.Interval = TimeSpan.FromSeconds(1 / Math.Max(1, Fps));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1 / Math.Max(1, Fps)) };
        _timer.Tick += (_, _) => { if (IsEffectivelyVisible) { Frame = (Frame + 1) % Math.Max(1, FrameCount); InvalidateVisual(); } };
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer?.Stop();
        _timer = null;
    }

    public override void Render(DrawingContext context)
    {
        if (_sheet is null) return;
        var cols = Math.Max(1, Columns);
        var rows = (int)Math.Ceiling(Math.Max(1, FrameCount) / (double)cols);
        var fw = _sheet.PixelSize.Width / (double)cols;
        var fh = _sheet.PixelSize.Height / (double)rows;
        var src = new Rect(Frame % cols * fw, Frame / cols * fh, fw, fh);
        var scale = Math.Min(Bounds.Width / fw, Bounds.Height / fh);
        var w = fw * scale; var h = fh * scale;
        context.DrawImage(_sheet, src, new Rect((Bounds.Width - w) / 2, (Bounds.Height - h) / 2, w, h));
    }
}
