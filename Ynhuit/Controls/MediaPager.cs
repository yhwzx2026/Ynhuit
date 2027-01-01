using System;
using System.Collections.Generic;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Ynhuit.Controls;

/// <summary>
/// 横向分页图片容器（一次一张，吸附翻页），信息流卡片、帖子详情、全屏查看器共用。
///
/// - 拖动 / 滑动翻页：水平位移超过页宽 18% 或快速甩动即翻页，否则弹回；首尾有阻尼。
///   竖向手势不拦截（交给外层 ScrollViewer）；水平拖动时 <c>PreventGestureRecognition</c>，避免被列表滚动抢走。
/// - 页码指示（<see cref="ShowIndicator"/>）：底部居中 <see cref="DotPager"/>（激活胶囊 24px / 圆点 6px、半透明遮罩，
///   超过 7 张降级为「1/N」）。桌面鼠标悬停时左右显示箭头按钮。
/// - 点按：<see cref="TapCommand"/>（参数 = 当前页序号）/ <see cref="ItemTapped"/>。
/// - 查看器模式（<see cref="ZoomEnabled"/>）：双击 2.5 倍缩放 / 还原（以点按位置为中心），双指捏合缩放（PinchGestureRecognizer），
///   鼠标滚轮缩放；放大后单指拖动平移（限制在图片范围内）。单击会延迟 ~260ms 以区分双击。
/// - 下滑关闭（<see cref="DismissEnabled"/>，未放大时竖向拖动）：<see cref="DismissProgress"/> 报告 0..1 供背景淡出，
///   超过阈值松手触发 <see cref="DismissRequested"/>，否则弹回。
/// </summary>
public class MediaPager : Panel
{
    public static readonly StyledProperty<IList<string>?> SourcesProperty =
        AvaloniaProperty.Register<MediaPager, IList<string>?>(nameof(Sources));

    public static readonly StyledProperty<int> IndexProperty =
        AvaloniaProperty.Register<MediaPager, int>(nameof(Index), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<Stretch> StretchProperty =
        AvaloniaProperty.Register<MediaPager, Stretch>(nameof(Stretch), Stretch.Uniform);

    /// <summary>宽 / 高；&gt;0 时高度按宽度换算（卡片），否则占满给定空间（查看器）。</summary>
    public static readonly StyledProperty<double> AspectRatioProperty =
        AvaloniaProperty.Register<MediaPager, double>(nameof(AspectRatio));

    /// <summary>首图加载后改用它的宽高比（限制在 <see cref="MinAspect"/>~<see cref="MaxAspect"/>）；加载前用 AspectRatio。</summary>
    public static readonly StyledProperty<bool> AutoAspectProperty =
        AvaloniaProperty.Register<MediaPager, bool>(nameof(AutoAspect));

    public const double MinAspect = 9.0 / 16, MaxAspect = 2.4; // 封顶只防极端长/宽图，9:16 与 16:9 都按真实比例

    public static readonly StyledProperty<bool> ZoomEnabledProperty =
        AvaloniaProperty.Register<MediaPager, bool>(nameof(ZoomEnabled));

    public static readonly StyledProperty<bool> DismissEnabledProperty =
        AvaloniaProperty.Register<MediaPager, bool>(nameof(DismissEnabled));

    public static readonly StyledProperty<bool> ShowIndicatorProperty =
        AvaloniaProperty.Register<MediaPager, bool>(nameof(ShowIndicator), true);

    /// <summary>页与页之间的间距（查看器里 16，翻页时能看到黑色缝隙）。</summary>
    public static readonly StyledProperty<double> PageGapProperty =
        AvaloniaProperty.Register<MediaPager, double>(nameof(PageGap));

    /// <summary>图片按此宽度解码（像素）：卡片默认 720（412dp×2 足够，解码量较 1080 降约 55%），详情 / 查看器 1440。
    /// 云湖原图常 4000px+，不限宽解码一张就几十 MB，首屏 20 帖并发直接 OOM 被系统杀掉（闪退排查头号嫌疑）。</summary>
    public static readonly StyledProperty<int> DecodeWidthProperty =
        AvaloniaProperty.Register<MediaPager, int>(nameof(DecodeWidth), 720);

    public int DecodeWidth { get => GetValue(DecodeWidthProperty); set => SetValue(DecodeWidthProperty, value); }

    public static readonly StyledProperty<ICommand?> TapCommandProperty =
        AvaloniaProperty.Register<MediaPager, ICommand?>(nameof(TapCommand));

    public IList<string>? Sources { get => GetValue(SourcesProperty); set => SetValue(SourcesProperty, value); }
    public int Index { get => GetValue(IndexProperty); set => SetValue(IndexProperty, value); }
    public Stretch Stretch { get => GetValue(StretchProperty); set => SetValue(StretchProperty, value); }
    public double AspectRatio { get => GetValue(AspectRatioProperty); set => SetValue(AspectRatioProperty, value); }
    public bool AutoAspect { get => GetValue(AutoAspectProperty); set => SetValue(AutoAspectProperty, value); }
    public bool ZoomEnabled { get => GetValue(ZoomEnabledProperty); set => SetValue(ZoomEnabledProperty, value); }
    public bool DismissEnabled { get => GetValue(DismissEnabledProperty); set => SetValue(DismissEnabledProperty, value); }
    public bool ShowIndicator { get => GetValue(ShowIndicatorProperty); set => SetValue(ShowIndicatorProperty, value); }
    public double PageGap { get => GetValue(PageGapProperty); set => SetValue(PageGapProperty, value); }
    public ICommand? TapCommand { get => GetValue(TapCommandProperty); set => SetValue(TapCommandProperty, value); }

    public event EventHandler<int>? ItemTapped;
    public event EventHandler<double>? DismissProgress;
    public event EventHandler? DismissRequested;

    public int Count => _pages.Count;
    public double Zoom => _zoom;

    private const double MaxZoom = 5, DoubleTapZoom = 2.5;
    private static readonly TimeSpan SnapDuration = TimeSpan.FromMilliseconds(280);

    private readonly List<Panel> _pages = new();
    private readonly List<Image> _images = new();
    // 懒加载记账：只给当前页及相邻页设了 Url 的页号（见 UpdateVisibleUrls）。
    private readonly HashSet<int> _urlSet = new();
    private int _loadedCenter = -1;
    // 框高按首图真实比例（封顶 MinAspect~MaxAspect），图片 Uniform 完整显示不裁切。
    // 首图未加载时用 AspectRatio 估算占位、不锁定；首图到达后定版锁定，
    // 后续页同框同规则。定版改高由 FeedScroll 锚定在 Idle 时补偿，不顶跳视口。
    private double _lockedAspect;
    private double _cachedAspect; // 首图 aspect 缓存查一次（TryGetAspect 含 SHA1，每次 Measure 查是热路径分配）
    private string? _firstSource;
    private object? _staleFirstSource; // 回收换帖时残留的旧首图位图，不参与比例/锁定
    // 点式分页器：滑动中按四舍五入的小数页位置实时更新（不等吸附结束）；不接收点击，点按仍交给翻页 / 打开查看器
    private readonly DotPager _dots = new() { Margin = new Thickness(0, 0, 0, 10), IsHitTestVisible = false };
    private Button? _prev, _next;
    private bool _hover;

    private readonly FrameAnimator _posAnim = new();
    private readonly FrameAnimator _zoomAnim = new();
    private readonly FrameAnimator _dismissAnim = new();
    private double _pos;          // 小数页位置
    private double _zoom = 1;
    private Vector _pan;
    private double _dismissY;
    private bool _settingIndex;

    private enum Drag { None, Pending, Horizontal, Vertical, Pan }
    private Drag _drag;
    private Point _start, _last;
    private double _startPos;
    private Vector _startPan;
    private ulong _lastMoveTs, _startTs;
    private double _velX, _velY;
    private DateTime _lastTapTime;
    private Point _lastTapPoint;
    private DispatcherTimer? _singleTapTimer;
    private bool _pinching;
    private double _pinchZoom0;
    private Vector _pinchPan0;

    public MediaPager()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        GestureRecognizers.Add(new PinchGestureRecognizer());
        AddHandler(PinchEvent, OnPinch);
        AddHandler(PinchEndedEvent, (_, _) => { _pinching = false; if (_zoom < 1.01) AnimateZoom(1, default); });
    }

    // ---------------------------------------------------------------- 属性变化

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourcesProperty) Rebuild();
        else if (change.Property == IndexProperty && !_settingIndex) GoTo(change.GetNewValue<int>(), animate: IsAttachedToVisualTree());
        else if (change.Property == StretchProperty) foreach (var i in _images) i.Stretch = Stretch;
        else if (change.Property == DecodeWidthProperty) foreach (var i in _images) RemoteImage.SetDecodeWidth(i, DecodeWidth);
        else if (change.Property == ShowIndicatorProperty) UpdateIndicator();
        else if (change.Property == AspectRatioProperty) InvalidateMeasure();
    }

    private bool IsAttachedToVisualTree() => TopLevel.GetTopLevel(this) is not null;

    private void Rebuild()
    {
        var src = Sources ?? Array.Empty<string>();
        var first = src.Count > 0 ? src[0] : null;
        if (first != _firstSource)
        {
            _firstSource = first; _lockedAspect = 0; _cachedAspect = 0;
            _staleFirstSource = _images.Count > 0 ? _images[0].Source : null;
            if (first is not null)
                _cachedAspect = Services.Images.ImageLoader.Current.TryGetAspect(first);
        }
        if (src.Count == _images.Count)
        {
            // 数量不变（如视频切换静帧）：只换已加载页的地址，未加载的页等它进入当前±1 再加载
            for (var i = 0; i < src.Count; i++)
                if (_urlSet.Contains(i) && RemoteImage.GetUrl(_images[i]) != src[i]) RemoteImage.SetUrl(_images[i], src[i]);
            UpdateVisibleUrls();
            InvalidateMeasure();
            return;
        }
        foreach (var p in _pages) Children.Remove(p);
        _pages.Clear();
        _images.Clear();
        _urlSet.Clear();
        _loadedCenter = -1;
        for (var i = 0; i < src.Count; i++)
        {
            var img = new Image
            {
                Stretch = Stretch,
                // 每页同框：后加载的页（第 3 张起懒加载）Source 到达后 DesiredSize 按源像素
                // 撑大、Panel 按 Desired 排版会整图放大裁切；强制 Stretch 对齐填满页框，
                // 所有页同一尺寸同一适配规则，与加载时机无关。
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute),
            };
            RemoteImage.SetDecodeWidth(img, DecodeWidth);
            // 不立即 SetUrl：见 UpdateVisibleUrls，只加载当前页及相邻页
            if (i == 0) img.PropertyChanged += (_, e) => { if (e.Property == Image.SourceProperty && AutoAspect) InvalidateMeasure(); };
            // 占位底色：远页懒加载未设 Url / 加载中时不露空白，划过去再加载（指示器点数即全部图片数）
            var page = new Panel { Children = { img } };
            if (this.TryFindResource("Dx.Brush.SurfaceRaised", ActualThemeVariant, out var ph) && ph is IBrush phb)
                page.Background = phb;
            _pages.Add(page);
            _images.Add(img);
            Children.Insert(i, page);
        }
        ResetZoom();
        _pos = Math.Clamp(Index, 0, Math.Max(0, src.Count - 1));
        EnsureChrome();
        UpdateIndicator();
        UpdateVisibleUrls();
        InvalidateMeasure();
    }

    /// <summary>懒加载：只给当前页及相邻页设 Url，远页清掉 Url（Source 置空，位图引用释放，
    /// 下次滑回来从内存/磁盘缓存重取，不重新下载）。
    /// 之前 Rebuild 给一页 20 帖全量 SetUrl，并发下载 + 原尺寸解码，低内存手机直接 OOM 被杀。</summary>
    private void UpdateVisibleUrls()
    {
        if (_images.Count == 0) return;
        var src = Sources ?? Array.Empty<string>();
        var cur = Math.Clamp((int)Math.Round(_pos), 0, _images.Count - 1);
        _loadedCenter = cur;
        for (var i = 0; i < _images.Count; i++)
        {
            if (Math.Abs(i - cur) <= 1)
            {
                if (!_urlSet.Contains(i) && i < src.Count)
                {
                    RemoteImage.SetUrl(_images[i], src[i]);
                    _urlSet.Add(i);
                }
            }
            else if (_urlSet.Remove(i))
            {
                RemoteImage.SetUrl(_images[i], null);
            }
        }
    }

    /// <summary>页码指示和箭头按钮放在图片之上（只创建一次）。</summary>
    private void EnsureChrome()
    {
        if (!Children.Contains(_dots)) Children.Add(_dots);
        if (_prev is null && Count > 1)
        {
            _prev = MakeArrow("Ph.CaretLeft", HorizontalAlignment.Left, -1);
            _next = MakeArrow("Ph.CaretRight", HorizontalAlignment.Right, +1);
            Children.Add(_prev);
            Children.Add(_next);
        }
        Children.Remove(_dots); Children.Add(_dots); // 保持在最上层
        if (_prev is not null) { Children.Remove(_prev); Children.Add(_prev); }
        if (_next is not null) { Children.Remove(_next); Children.Add(_next); }
    }

    private Button MakeArrow(string icon, HorizontalAlignment side, int dir)
    {
        var b = new Button
        {
            Width = 34, Height = 34, Margin = new Thickness(8, 0),
            HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false, Focusable = false,
        };
        b.Classes.Add("filled");
        if (this.TryFindResource("Dx.IconButton", out var theme) && theme is ControlTheme ct) b.Theme = ct;
        if (Application.Current?.TryFindResource(icon, out var g) == true) b.Content = g;
        b.Click += (_, e) => { GoTo(Index + dir, animate: true); e.Handled = true; };
        return b;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // 主题在挂到可视树后才能查到：补上箭头按钮的样式和图标
        foreach (var b in new[] { _prev, _next })
        {
            if (b is null) continue;
            if (b.Theme is null && this.TryFindResource("Dx.IconButton", out var theme) && theme is ControlTheme ct) b.Theme = ct;
        }
    }

    private void UpdateIndicator()
    {
        var n = Count;
        var cur = Math.Clamp((int)Math.Round(_pos), 0, Math.Max(0, n - 1));
        _dots.Count = n;
        _dots.SelectedIndex = cur;
        _dots.Opacity = ShowIndicator ? 1 : 0;
        if (_prev is not null && _next is not null)
        {
            _prev.IsVisible = ShowIndicator && _hover && n > 1 && cur > 0;
            _next.IsVisible = ShowIndicator && _hover && n > 1 && cur < n - 1;
        }
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _hover = e.Pointer.Type == PointerType.Mouse;
        UpdateIndicator();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = false;
        UpdateIndicator();
    }

    // ---------------------------------------------------------------- 布局

    protected override Size MeasureOverride(Size available)
    {
        var w = double.IsInfinity(available.Width) ? 400 : available.Width;
        var aspect = AspectRatio;
        if (_lockedAspect > 0) aspect = _lockedAspect;
        else if (AutoAspect && _cachedAspect > 0)
            // 暖盘时读图头记下的真实比例：首帧就定版框高，图片到达不再改高（消灭跳变源之一）
            aspect = Math.Clamp(_cachedAspect, MinAspect, MaxAspect);
        else if (AutoAspect && _images.Count > 0 && _firstSource is not null
                 && RemoteImage.GetUrl(_images[0]) == _firstSource
                 && _images[0].Source is { Size: { Width: > 0, Height: > 0 } sz })
            aspect = Math.Clamp(sz.Width / sz.Height, MinAspect, MaxAspect);
        var h = aspect > 0 ? w / aspect : double.IsInfinity(available.Height) ? w : available.Height;
        if (!double.IsInfinity(available.Height)) h = Math.Min(h, available.Height);
        var size = new Size(w, h);
        // 只 Measure 当前 ±1 页：远页不参与布局（页框尺寸由本控件统一给，远页 DesiredSize 无人用）
        var cur = Math.Clamp((int)Math.Round(_pos), 0, Math.Max(0, _pages.Count - 1));
        for (var i = 0; i < _pages.Count; i++)
            if (Math.Abs(i - cur) <= 1) _pages[i].Measure(size);
        _dots.Measure(available);
        _prev?.Measure(available);
        _next?.Measure(available);
        return size;
    }

    protected override Size ArrangeOverride(Size final)
    {
        // 只在首图位图确实属于当前首图 URL 时锁定：回收换帖后旧位图残留期间
        // 锁定会把上一帖的比例带过来（时好时坏、第二页方）。
        if (AutoAspect && _lockedAspect <= 0 && _images.Count > 0
            && _images[0].Source is { Size: { Width: > 0, Height: > 0 } fsz }
            && !ReferenceEquals(_images[0].Source, _staleFirstSource))
        {
            // 直接锁首图真实比例，不取 final 宽高比（占位帧排版会把占位比例锁死）
            _lockedAspect = Math.Clamp(fsz.Width / fsz.Height, MinAspect, MaxAspect);
            InvalidateMeasure();
        }
        var w = final.Width;
        var stride = w + PageGap;
        for (var i = 0; i < _pages.Count; i++)
        {
            var x = (i - _pos) * stride;
            var visible = x > -stride && x < stride;
            _pages[i].IsVisible = visible;
            if (!visible) continue; // 远页不 Arrange：滚动帧只排看得见的页
            var y = i == (int)Math.Round(_pos) ? _dismissY : 0;
            _pages[i].Arrange(new Rect(x, y, w, final.Height));
        }
        ArrangeAligned(_dots, final);
        if (_prev is not null) ArrangeAligned(_prev, final);
        if (_next is not null) ArrangeAligned(_next, final);
        return final;
    }

    private static void ArrangeAligned(Control c, Size final)
    {
        var d = c.DesiredSize;
        var m = c.Margin;
        var w = d.Width - m.Left - m.Right;
        var h = d.Height - m.Top - m.Bottom;
        var x = c.HorizontalAlignment switch
        {
            HorizontalAlignment.Left => m.Left,
            HorizontalAlignment.Right => final.Width - m.Right - w,
            _ => (final.Width - w) / 2,
        };
        var y = c.VerticalAlignment switch
        {
            VerticalAlignment.Top => m.Top,
            VerticalAlignment.Bottom => final.Height - m.Bottom - h,
            _ => (final.Height - h) / 2,
        };
        c.Arrange(new Rect(x - m.Left, y - m.Top, d.Width, d.Height));
    }

    // ---------------------------------------------------------------- 翻页

    public void GoTo(int index, bool animate)
    {
        if (Count == 0) return;
        index = Math.Clamp(index, 0, Count - 1);
        if ((int)Math.Round(_pos) != index) ResetZoom();
        if (!animate || Bounds.Width <= 0)
        {
            _posAnim.Stop();
            SetPos(index);
            CommitIndex(index);
            return;
        }
        var from = _pos;
        var dur = TimeSpan.FromMilliseconds(Math.Clamp(Math.Abs(index - from) * SnapDuration.TotalMilliseconds, 120, 420));
        _posAnim.Start(from, index, dur, FrameAnimator.Easing.CubicOut, SetPos, () => CommitIndex(index));
    }

    private void SetPos(double p)
    {
        _pos = p;
        // 滑到新页附近时才加载该页图片（拖动中每帧都调，UpdateVisibleUrls 内部只在页号变时才动 Url）
        UpdateVisibleUrls();
        InvalidateArrange();
        UpdateIndicator();
    }

    private void CommitIndex(int i)
    {
        _settingIndex = true;
        try { Index = i; }
        finally { _settingIndex = false; }
        UpdateIndicator();
    }

    // ---------------------------------------------------------------- 缩放

    private Image? CurrentImage => _images.Count == 0 ? null : _images[Math.Clamp((int)Math.Round(_pos), 0, _images.Count - 1)];

    private void ResetZoom()
    {
        _zoomAnim.Stop();
        _zoom = 1;
        _pan = default;
        foreach (var i in _images) i.RenderTransform = null;
    }

    private void ApplyZoom()
    {
        if (CurrentImage is not { } img) return;
        img.RenderTransform = _zoom <= 1.0001 && _pan == default ? null
            : new MatrixTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_pan));
    }

    /// <summary>图片在页面内实际显示的矩形（Uniform 留黑边时小于页面）。</summary>
    private Rect ContentRect()
    {
        var size = Bounds.Size;
        if (CurrentImage?.Source is { } src && Stretch == Stretch.Uniform && src.Size.Width > 0 && src.Size.Height > 0)
        {
            var s = Math.Min(size.Width / src.Size.Width, size.Height / src.Size.Height);
            var w = src.Size.Width * s;
            var h = src.Size.Height * s;
            return new Rect((size.Width - w) / 2, (size.Height - h) / 2, w, h);
        }
        return new Rect(size);
    }

    private Vector ClampPan(double z, Vector pan)
    {
        var r = ContentRect();
        var size = Bounds.Size;
        double Axis(double p, double start, double len, double view)
        {
            var scaled = len * z;
            if (scaled <= view) return (view - scaled) / 2 - start * z;
            return Math.Clamp(p, view - (start + len) * z, -start * z);
        }
        return new Vector(Axis(pan.X, r.X, r.Width, size.Width), Axis(pan.Y, r.Y, r.Height, size.Height));
    }

    private void AnimateZoom(double targetZoom, Point focus)
    {
        var z0 = _zoom;
        var p0 = _pan;
        var p1 = targetZoom <= 1 ? default : ClampPan(targetZoom, (Vector)focus - (Vector)focus * targetZoom);
        _zoomAnim.Start(0, 1, TimeSpan.FromMilliseconds(260), FrameAnimator.Easing.CubicOut, t =>
        {
            _zoom = z0 + (targetZoom - z0) * t;
            _pan = p0 + (p1 - p0) * t;
            ApplyZoom();
        });
    }

    /// <summary>以 focus 为中心切换 2.5 倍 / 原始大小（双击）。</summary>
    public void ToggleZoom(Point focus) => AnimateZoom(_zoom > 1.01 ? 1 : DoubleTapZoom, focus);

    private void ZoomAround(Point origin, double newZoom, double baseZoom, Vector basePan)
    {
        newZoom = Math.Clamp(newZoom, 1, MaxZoom);
        var content = ((Vector)origin - basePan) / baseZoom;
        _zoom = newZoom;
        _pan = ClampPan(newZoom, (Vector)origin - content * newZoom);
        ApplyZoom();
    }

    private void OnPinch(object? sender, PinchEventArgs e)
    {
        if (!ZoomEnabled) return;
        if (!_pinching)
        {
            _pinching = true;
            _drag = Drag.None;
            _zoomAnim.Stop();
            _pinchZoom0 = _zoom;
            _pinchPan0 = _pan;
        }
        var o = e.ScaleOrigin;
        // 早期版本给的是 0..1 的相对坐标
        if (o.X <= 1 && o.Y <= 1) o = new Point(o.X * Bounds.Width, o.Y * Bounds.Height);
        ZoomAround(o, _pinchZoom0 * e.Scale, _pinchZoom0, _pinchPan0);
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!ZoomEnabled || e.Delta.Y == 0) return;
        _zoomAnim.Stop();
        ZoomAround(e.GetPosition(this), _zoom * Math.Pow(1.15, e.Delta.Y), _zoom, _pan);
        e.Handled = true;
    }

    // ---------------------------------------------------------------- 指针

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_pinching || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _drag = Drag.Pending;
        _start = _last = e.GetPosition(this);
        _startPos = _pos;
        _startPan = _pan;
        _startTs = _lastMoveTs = e.Timestamp;
        _velX = _velY = 0;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag == Drag.None || _pinching) return;
        var p = e.GetPosition(this);
        Vector d = (Vector)p - (Vector)_start;
        var dt = Math.Max(1, (double)(e.Timestamp - _lastMoveTs));
        _velX = 0.6 * _velX + 0.4 * (p.X - _last.X) / dt;
        _velY = 0.6 * _velY + 0.4 * (p.Y - _last.Y) / dt;
        _last = p;
        _lastMoveTs = e.Timestamp;

        if (_drag == Drag.Pending)
        {
            if (Math.Abs(d.X) < 8 && Math.Abs(d.Y) < 8) return;
            if (ZoomEnabled && _zoom > 1.01) _drag = Drag.Pan;
            else if (Math.Abs(d.X) > Math.Abs(d.Y) && Count > 1) { _drag = Drag.Horizontal; _posAnim.Stop(); _startPos = _pos; _start = p; }
            else if (DismissEnabled && Math.Abs(d.Y) >= Math.Abs(d.X)) { _drag = Drag.Vertical; _dismissAnim.Stop(); _start = new Point(p.X, p.Y - _dismissY); }
            else { _drag = Drag.None; return; } // 竖向滑动：交给外层列表滚动
            e.Pointer.Capture(this);
            d = (Vector)p - (Vector)_start;
        }

        e.PreventGestureRecognition();
        e.Handled = true;
        switch (_drag)
        {
            case Drag.Horizontal:
            {
                var w = Math.Max(1, Bounds.Width + PageGap);
                var pos = _startPos - d.X / w;
                // 首尾阻尼
                if (pos < 0) pos *= 0.35;
                else if (pos > Count - 1) pos = Count - 1 + (pos - (Count - 1)) * 0.35;
                SetPos(pos);
                break;
            }
            case Drag.Vertical:
                _dismissY = d.Y;
                InvalidateArrange();
                DismissProgress?.Invoke(this, Math.Min(1, Math.Abs(_dismissY) / 320));
                break;
            case Drag.Pan:
                _pan = ClampPan(_zoom, _startPan + d);
                ApplyZoom();
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var drag = _drag;
        _drag = Drag.None;
        if (_pinching) return;
        var p = e.GetPosition(this);
        switch (drag)
        {
            case Drag.Pending:
                if (e.InitialPressMouseButton == MouseButton.Left || e.Pointer.Type != PointerType.Mouse) OnTap(p);
                break;
            case Drag.Horizontal:
                e.Pointer.Capture(null);
                Settle();
                e.Handled = true;
                break;
            case Drag.Vertical:
                e.Pointer.Capture(null);
                if (Math.Abs(_dismissY) > 110 || Math.Abs(_velY) > 0.9) DismissRequested?.Invoke(this, EventArgs.Empty);
                else
                {
                    var y0 = _dismissY;
                    _dismissAnim.Start(y0, 0, TimeSpan.FromMilliseconds(240), FrameAnimator.Easing.CubicOut, y =>
                    {
                        _dismissY = y;
                        InvalidateArrange();
                        DismissProgress?.Invoke(this, Math.Min(1, Math.Abs(y) / 320));
                    });
                }
                e.Handled = true;
                break;
            case Drag.Pan:
                e.Pointer.Capture(null);
                e.Handled = true;
                break;
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag == Drag.Horizontal) { _drag = Drag.None; Settle(); }
        else if (_drag == Drag.Vertical) { _drag = Drag.None; _dismissY = 0; InvalidateArrange(); DismissProgress?.Invoke(this, 0); }
        else _drag = Drag.None;
    }

    /// <summary>松手吸附：位移超过 18% 页宽或快速甩动则翻到下一 / 上一页。</summary>
    private void Settle()
    {
        var baseIndex = (int)Math.Round(_startPos);
        var delta = _pos - baseIndex;
        var target = baseIndex;
        if (delta > 0.18 || _velX < -0.45) target = baseIndex + 1;
        else if (delta < -0.18 || _velX > 0.45) target = baseIndex - 1;
        GoTo(target, animate: true);
    }

    private void OnTap(Point p)
    {
        if (!ZoomEnabled) { RaiseTap(); return; }
        var now = DateTime.UtcNow;
        if ((now - _lastTapTime).TotalMilliseconds < 300 && Point.Distance(p, _lastTapPoint) < 40)
        {
            _singleTapTimer?.Stop();
            _lastTapTime = default;
            ToggleZoom(p);
            return;
        }
        _lastTapTime = now;
        _lastTapPoint = p;
        _singleTapTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _singleTapTimer.Stop();
        _singleTapTimer.Tick -= OnSingleTapTimer;
        _singleTapTimer.Tick += OnSingleTapTimer;
        _singleTapTimer.Start();
    }

    private void OnSingleTapTimer(object? sender, EventArgs e)
    {
        _singleTapTimer?.Stop();
        RaiseTap();
    }

    private void RaiseTap()
    {
        var i = Math.Clamp((int)Math.Round(_pos), 0, Math.Max(0, Count - 1));
        ItemTapped?.Invoke(this, i);
        if (TapCommand is { } cmd && cmd.CanExecute(i)) cmd.Execute(i);
    }
}
