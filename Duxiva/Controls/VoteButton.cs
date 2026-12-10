using System;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Duxiva.Controls.Motion;

namespace Duxiva.Controls;

/// <summary>
/// 投票按钮（「顶」/「踩」）的微交互。就是一个 Button（StyleKey 仍是 Button，Dx.IconButton 主题和
/// <c>Button.vote-up.on</c> 等样式照常生效），方向由 class <c>vote-up</c> / <c>vote-down</c> 决定，
/// 已投状态由 class <c>on</c> 决定（XAML 照旧 <c>Classes.on="{Binding Vote.IsUp}"</c>）。
///
/// 只有用户点击才播放（列表复用 / 刷新导致的状态变化不动）：
/// - 顶（变为已投）：图标 1 → 0.8 → 1.2 → 1（最后一段 BackOut 回弹），颜色灰 → 红，
///   三圈彩色描边圆环从按钮向外扩散并淡出（画在 AdornerLayer 上，不占布局、不被卡片裁剪），
///   右侧 <see cref="RollingNumber"/> 向上滚（旧数字上滑出、新数字从下方滑入）。共 560ms。
/// - 踩（变为已投）：同样的缩放弹跳（520ms），用自己的颜色，没有圆环，数字向下滚。
/// - 取消（任一方向）：快速反向 1 → 0.88 → 1（240ms），没有圆环，数字反向滚。
/// - 减少动态效果（<see cref="MotionPrefs.Reduced"/>，液态玻璃 Off）：只直接变色 + 数字更新。
///
/// 动画是时间 t 的纯函数（<see cref="ApplyAt"/>），逐帧由 TopLevel.RequestAnimationFrame 推进；
/// 截图工具可用 <see cref="SimulateTap"/>（manualClock）+ <see cref="Seek"/> 定格任意时刻。
/// 同一行里的计数器自动查找：同一父面板里的第一个 <see cref="RollingNumber"/>，也可用 <see cref="Counter"/> 指定。
/// </summary>
public class VoteButton : Button
{
    /// <summary>图标缩放（动画推进的自定义属性，回调里写进图标的 ScaleTransform）。</summary>
    public static readonly StyledProperty<double> PopProperty =
        AvaloniaProperty.Register<VoteButton, double>(nameof(Pop), 1.0);

    /// <summary>显式指定计数器（不设时在同一父面板里找）。</summary>
    public static readonly StyledProperty<RollingNumber?> CounterProperty =
        AvaloniaProperty.Register<VoteButton, RollingNumber?>(nameof(Counter));

    public double Pop { get => GetValue(PopProperty); set => SetValue(PopProperty, value); }
    public RollingNumber? Counter { get => GetValue(CounterProperty); set => SetValue(CounterProperty, value); }

    protected override Type StyleKeyOverride => typeof(Button);

    public enum Kind { None, UpOn, DownOn, Off }

    // ---- 时间轴（ms） ----
    public const double PressEnd = 90, PeakEnd = 250, SettleEnd = 520;   // 缩放：1→0.8→1.2→1
    public const double OnTotal = 560;                                    // 顶 / 踩：含圆环
    public const double OffTotal = 240;                                   // 取消：快速反向
    public const double ColorMs = 160;
    public const double RollStart = 40, RollEnd = 320;
    public const double OffRollEnd = 220;
    public static readonly double[] RingStarts = [30, 110, 190];
    public const double RingDuration = 370;                               // 190 + 370 = 560

    /// <summary>最近一次动画的实测时长（ms，含最后一帧），用于自动校验。</summary>
    public static double LastMeasuredMs { get; private set; }

    private readonly ScaleTransform _scale = new(1, 1);
    private Visual? _icon;
    private Kind _kind;
    private RollingNumber? _counter;
    private bool _rollUp;
    private bool _rolls;
    private VoteBurst? _burst;
    private AdornerLayer? _layer;
    private Color _fromColor, _toColor, _counterFrom, _counterTo;
    private readonly SolidColorBrush _animBrush = new();
    private readonly SolidColorBrush _counterBrush = new();
    private IDisposable? _fgToken, _counterFgToken;
    private readonly Stopwatch _clock = new();
    private bool _manual;
    private bool _running;
    private int _generation;

    /// <summary>动画是否正在播放。</summary>
    public bool IsPlaying => _running;

    public static double TotalFor(Kind k) => k switch { Kind.UpOn => OnTotal, Kind.DownOn => SettleEnd, Kind.Off => OffTotal, _ => 0 };

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _icon = null;
    }

    private Visual? Icon
    {
        get
        {
            if (_icon is { } i && i.IsAttachedToVisualTree()) return i;
            _icon = this.GetVisualDescendants().OfType<PathIcon>().FirstOrDefault() as Visual
                    ?? this.GetVisualDescendants().OfType<Control>().Skip(1).FirstOrDefault();
            if (_icon is not null)
            {
                _icon.RenderTransform = _scale;
                _icon.RenderTransformOrigin = RelativePoint.Center;
            }
            return _icon;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PopProperty)
        {
            _ = Icon;
            var v = change.GetNewValue<double>();
            _scale.ScaleX = v; _scale.ScaleY = v;
        }
    }

    private bool IsUpButton => !Classes.Contains("vote-down");
    private bool IsOn => Classes.Contains("on");

    private RollingNumber? FindCounter()
    {
        if (Counter is { } c) return c;
        if (this.GetVisualParent() is Panel p) return p.Children.OfType<RollingNumber>().FirstOrDefault();
        return null;
    }

    protected override void OnClick() => Tap(manualClock: false, () => base.OnClick());

    /// <summary>截图 / 测试：走与真实点击相同的流程（执行 Command）。manualClock = 不自动推进，用 <see cref="Seek"/> 定格。</summary>
    public void SimulateTap(bool manualClock) =>
        Tap(manualClock, () => { if (Command?.CanExecute(CommandParameter) == true) Command.Execute(CommandParameter); });

    private void Tap(bool manualClock, Action click)
    {
        Finish();   // 上一次还没播完：直接收尾，从新状态重新开始
        var wasOn = IsOn;
        var counter = FindCounter();
        counter?.Capture();
        // 点击前的颜色（未投的灰 / 白）
        var from = CurrentColor(this);
        var cFrom = counter is not null ? CurrentColor(counter) : default;

        click();

        var isOn = IsOn;
        if (isOn == wasOn) { counter?.BeginRoll(true); counter?.EndRoll(); return; }
        _kind = isOn ? (IsUpButton ? Kind.UpOn : Kind.DownOn) : Kind.Off;
        // 新数字从下方升上来：顶变为已投、或取消踩
        _rollUp = IsUpButton == isOn;
        _counter = counter;
        _rolls = counter?.BeginRoll(_rollUp) == true;

        if (MotionPrefs.Reduced)
        {
            // 减少动态效果：直接变色 + 数字更新
            counter?.EndRoll();
            _kind = Kind.None; _counter = null;
            LastMeasuredMs = 0;
            return;
        }

        _fromColor = from; _toColor = CurrentColor(this);
        if (counter is not null) { _counterFrom = cFrom; _counterTo = CurrentColor(counter); }
        _animBrush.Color = _fromColor;
        _fgToken = SetValue(ForegroundProperty, _animBrush, BindingPriority.Animation);
        if (counter is not null)
        {
            _counterBrush.Color = _counterFrom;
            _counterFgToken = counter.SetValue(TextBlock.ForegroundProperty, _counterBrush, BindingPriority.Animation);
        }
        if (_kind == Kind.UpOn) AddBurst();

        _manual = manualClock;
        _running = true;
        _clock.Restart();
        var gen = ++_generation;
        ApplyAt(0);
        if (!manualClock)
        {
            if (TopLevel.GetTopLevel(this) is { } top) top.RequestAnimationFrame(_ => OnFrame(gen));
            else { Finish(); return; }
            // 兜底：渲染循环暂停（窗口最小化等）时也按时收尾，不让动画优先级的前景色一直占着
            DispatcherTimer.RunOnce(() => { if (gen == _generation && _running && !_manual) { LastMeasuredMs = _clock.Elapsed.TotalMilliseconds; Finish(); } },
                TimeSpan.FromMilliseconds(TotalFor(_kind) + 120));
        }
    }

    private void OnFrame(int gen)
    {
        if (!_running || gen != _generation || _manual) return;
        var t = _clock.Elapsed.TotalMilliseconds;
        var total = TotalFor(_kind);
        if (t >= total) { LastMeasuredMs = t; Finish(); return; }
        ApplyAt(t);
        // 保持渲染循环活跃：后段只剩很小的变化时，RequestAnimationFrame 也要继续被调度到
        InvalidateVisual();
        if (TopLevel.GetTopLevel(this) is { } top) top.RequestAnimationFrame(_ => OnFrame(gen));
        else Finish();
    }

    /// <summary>截图用：把正在进行的（manualClock）动画定格到 t 毫秒；t ≥ 总时长时收尾。</summary>
    public void Seek(double ms)
    {
        if (!_running) return;
        if (ms >= TotalFor(_kind)) { LastMeasuredMs = TotalFor(_kind); Finish(); return; }
        ApplyAt(ms);
    }

    /// <summary>t 毫秒时的全部视觉状态（纯函数）。</summary>
    public void ApplyAt(double t)
    {
        switch (_kind)
        {
            case Kind.UpOn:
            case Kind.DownOn:
                Pop = OnScale(t);
                if (_rolls && _counter is not null) _counter.RollProgress = Seg(t, RollStart, RollEnd);
                break;
            case Kind.Off:
                Pop = OffScale(t);
                if (_rolls && _counter is not null) _counter.RollProgress = Seg(t, 0, OffRollEnd);
                break;
            default: return;
        }
        var c = Seg(t, 0, ColorMs);
        c = 1 - (1 - c) * (1 - c);
        _animBrush.Color = Lerp(_fromColor, _toColor, c);
        if (_counter is not null) _counterBrush.Color = Lerp(_counterFrom, _counterTo, c);
        _burst?.SetTime(t);
    }

    /// <summary>顶 / 踩的缩放：0–90ms 1→0.8（ease-in），90–250ms 0.8→1.2（cubic-out），250–520ms 1.2→1（BackOut，略低于 1 后回到 1）。</summary>
    public static double OnScale(double t)
    {
        if (t <= 0) return 1;
        if (t < PressEnd) { var u = t / PressEnd; return 1 - 0.2 * u * u; }
        if (t < PeakEnd) { var u = (t - PressEnd) / (PeakEnd - PressEnd); return 0.8 + 0.4 * (1 - Math.Pow(1 - u, 3)); }
        if (t < SettleEnd) { var u = (t - PeakEnd) / (SettleEnd - PeakEnd); return 1.2 - 0.2 * OvershootEasing.BackOut(u, 2.2); }
        return 1;
    }

    /// <summary>取消：1 → 0.88（80ms）→ 1（cubic-out，到 240ms）。</summary>
    public static double OffScale(double t)
    {
        if (t <= 0) return 1;
        if (t < 80) { var u = t / 80; return 1 - 0.12 * u * u; }
        if (t < OffTotal) { var u = (t - 80) / (OffTotal - 80); return 0.88 + 0.12 * (1 - Math.Pow(1 - u, 3)); }
        return 1;
    }

    private static double Seg(double t, double a, double b) => Math.Clamp((t - a) / (b - a), 0, 1);

    private static Color Lerp(Color a, Color b, double k) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * k), (byte)Math.Round(a.R + (b.R - a.R) * k),
        (byte)Math.Round(a.G + (b.G - a.G) * k), (byte)Math.Round(a.B + (b.B - a.B) * k));

    private static Color CurrentColor(AvaloniaObject o)
    {
        var b = o is TextBlock tb ? tb.Foreground : (o as TemplatedControl)?.Foreground;
        return b is ISolidColorBrush s ? Color.FromArgb((byte)(s.Color.A * Math.Clamp(s.Opacity, 0, 1)), s.Color.R, s.Color.G, s.Color.B) : Colors.Gray;
    }

    private void AddBurst()
    {
        var icon = Icon as Control ?? this;
        var layer = AdornerLayer.GetAdornerLayer(icon);
        if (layer is null) return;
        _burst = new VoteBurst { Colors = RingColors(_toColor) };
        AdornerLayer.SetAdornedElement(_burst, icon);
        AdornerLayer.SetIsClipEnabled(_burst, false);   // 不被卡片 / 列表裁剪
        layer.Children.Add(_burst);
        _layer = layer;
    }

    /// <summary>圆环配色：主色 + 偏橙 + 偏粉，三圈依次使用。</summary>
    private static Color[] RingColors(Color main) =>
        [main, Color.FromRgb(0xFF, 0x8A, 0x3D), Color.FromRgb(0xFF, 0x5C, 0xA8)];

    private void Finish()
    {
        if (!_running && _kind == Kind.None) return;
        _running = false;
        _generation++;
        Pop = 1;
        _counter?.EndRoll();
        _fgToken?.Dispose(); _fgToken = null;
        _counterFgToken?.Dispose(); _counterFgToken = null;
        if (_burst is not null) { _layer?.Children.Remove(_burst); _burst = null; _layer = null; }
        _counter = null;
        _kind = Kind.None;
        _clock.Stop();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Finish();
        base.OnDetachedFromVisualTree(e);
    }
}

/// <summary>
/// 「顶」的扩散圆环：画在 AdornerLayer 上、以被装饰的图标为中心，三圈依次向外扩散、变细并淡出。
/// 自身不响应点击；ClipToBounds = false，圆环画到控件边界以外。
/// </summary>
public sealed class VoteBurst : Control
{
    public Color[] Colors { get; set; } = [Avalonia.Media.Colors.Red];
    private double _t;

    public VoteBurst()
    {
        IsHitTestVisible = false;
        ClipToBounds = false;
    }

    public void SetTime(double ms) { _t = ms; InvalidateVisual(); }

    /// <summary>第 i 圈在 t 时的 (半径, 线宽, 不透明度)；不可见时 opacity = 0。</summary>
    public static (double Radius, double Thickness, double Opacity) Ring(int i, double t, double baseRadius)
    {
        var u = (t - VoteButton.RingStarts[i]) / VoteButton.RingDuration;
        if (u <= 0 || u >= 1) return (0, 0, 0);
        var e = 1 - Math.Pow(1 - u, 3);
        var r0 = baseRadius * 0.55;
        var r1 = baseRadius * (1.55 + 0.35 * i);
        var opacity = Math.Min(1, u * 6) * Math.Pow(1 - u, 1.4);
        return (r0 + (r1 - r0) * e, 2.6 - 1.8 * u, opacity);
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width; var h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        var center = new Point(w / 2, h / 2);
        var baseRadius = Math.Max(w, h) / 2 + 4;
        for (var i = 0; i < VoteButton.RingStarts.Length; i++)
        {
            var (r, th, op) = Ring(i, _t, baseRadius);
            if (op <= 0.01) continue;
            var c = Colors[i % Colors.Length];
            var pen = new Pen(new SolidColorBrush(c, op), th);
            context.DrawEllipse(null, pen, center, r, r);
        }
    }
}
