using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;

namespace Duxiva.Controls;

/// <summary>
/// 信息流容器：包住页面的主 ScrollViewer，提供
/// 1) 下拉刷新：滚动到顶部时向下拖（触摸 / 鼠标），或在顶部继续向上滚滚轮，顶部出现品牌绿加载圈；超过阈值松手执行 RefreshCommand，
///    命令（IAsyncRelayCommand 时等待完成）结束后加载圈收回。
///    （Avalonia 的 RefreshContainer 只认触摸 / 笔的 PullGesture，桌面和无头截图里无法触发，样式也难统一，所以自己实现。）
/// 2) 滚到底自动加载：离底部 LoadMoreThreshold 以内执行 LoadMoreCommand（防重入由 VM / AsyncRelayCommand 负责）。
/// 用法：&lt;c:PullRefresh RefreshCommand="{Binding RefreshCommand}" LoadMoreCommand="{Binding LoadMoreCommand}"&gt;&lt;ScrollViewer .../&gt;&lt;/c:PullRefresh&gt;
/// </summary>
public sealed class PullRefresh : Panel
{
    public static readonly StyledProperty<ICommand?> RefreshCommandProperty =
        AvaloniaProperty.Register<PullRefresh, ICommand?>(nameof(RefreshCommand));
    public static readonly StyledProperty<ICommand?> LoadMoreCommandProperty =
        AvaloniaProperty.Register<PullRefresh, ICommand?>(nameof(LoadMoreCommand));
    public static readonly StyledProperty<double> LoadMoreThresholdProperty =
        AvaloniaProperty.Register<PullRefresh, double>(nameof(LoadMoreThreshold), 400);

    public ICommand? RefreshCommand { get => GetValue(RefreshCommandProperty); set => SetValue(RefreshCommandProperty, value); }
    public ICommand? LoadMoreCommand { get => GetValue(LoadMoreCommandProperty); set => SetValue(LoadMoreCommandProperty, value); }
    public double LoadMoreThreshold { get => GetValue(LoadMoreThresholdProperty); set => SetValue(LoadMoreThresholdProperty, value); }

    private const double Trigger = 72;    // 松手即刷新的拉动距离
    private const double MaxPull = 120;
    private const double Rest = 64;       // 刷新中加载圈停留位置
    private const double Size = 40;

    private readonly Border _indicator;
    private readonly Spinner _spinner;
    private readonly TranslateTransform _shift = new();
    private readonly FrameAnimator _anim = new();
    private readonly DispatcherTimer _wheelIdle = new() { Interval = TimeSpan.FromMilliseconds(260) };
    private ScrollViewer? _sv;
    private double _pull, _startY, _wheel;
    private bool _tracking, _refreshing;

    public PullRefresh()
    {
        ClipToBounds = true;
        _spinner = new Spinner { Width = 22, Height = 22, IsSpinning = false, Sweep = 0 };
        _indicator = new Border
        {
            Width = Size, Height = Size, CornerRadius = new CornerRadius(Size / 2),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = BoxShadows.Parse("0 2 8 0 #50000000"),
            IsHitTestVisible = false, Opacity = 0, ZIndex = 100,
            RenderTransform = _shift, Child = _spinner,
        };
        _indicator.Bind(Border.BackgroundProperty, _indicator.GetResourceObservable("Dx.Brush.Surface"));
        _spinner.Bind(Spinner.ForegroundProperty, _spinner.GetResourceObservable("Dx.Brush.Brand"));
        Children.Add(_indicator);
        Apply(0);

        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel, handledEventsToo: true);
        _wheelIdle.Tick += (_, _) => { _wheelIdle.Stop(); _wheel = 0; if (!_refreshing) SnapTo(0); };
    }

    /// <summary>当前是否在刷新中（截图 / 测试用）。</summary>
    public bool IsRefreshing => _refreshing;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(Hook, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_sv is not null) _sv.ScrollChanged -= OnScrollChanged;
        _sv = null;
        _anim.Stop();
        _wheelIdle.Stop();
    }

    private void Hook()
    {
        if (_sv is not null) return;
        _sv = Children.OfType<ScrollViewer>().FirstOrDefault()
              ?? Children.Where(c => c != _indicator).SelectMany(c => c.GetVisualDescendants()).OfType<ScrollViewer>().FirstOrDefault();
        if (_sv is not null) _sv.ScrollChanged += OnScrollChanged;
    }

    // ---------------- 滚到底自动加载 ----------------

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_sv is null || LoadMoreCommand is not { } cmd) return;
        if (_sv.Extent.Height <= 0) return;
        if (_sv.Offset.Y + _sv.Viewport.Height >= _sv.Extent.Height - LoadMoreThreshold && cmd.CanExecute(null))
            cmd.Execute(null);
    }

    // ---------------- 下拉刷新 ----------------

    private bool AtTop => _sv is null || _sv.Offset.Y <= 0.5;

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_refreshing || RefreshCommand is null || !AtTop) { _tracking = false; return; }
        _tracking = true;
        _startY = e.GetPosition(this).Y;
        _anim.Stop();
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!_tracking) return;
        if (!AtTop && _pull <= 0) { _tracking = false; return; }
        var dy = e.GetPosition(this).Y - _startY;
        // 往上滑 = 普通滚动：立刻放手，本次手势后续 PointerMoved 直接 return，不再每帧参与滚动路径
        if (dy < -4 && _pull <= 0) { _tracking = false; return; }
        // 8px 以内的抖动不算下拉：点卡片 / 轻滑时指示器不闪、不每帧 Apply
        if (dy < 8 && _pull <= 0) return;
        Apply(Math.Clamp((dy - 8) * 0.5, 0, MaxPull));
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_tracking) return;
        _tracking = false;
        if (_pull > 10)
        {
            // 拉动过：不让松手变成点击卡片
            e.Handled = true;
            e.Pointer.Capture(null);
        }
        if (_pull >= Trigger) _ = RunRefreshAsync();
        else SnapTo(0);
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_refreshing || RefreshCommand is null || !AtTop || e.Delta.Y <= 0) { _wheel = 0; return; }
        _wheel += e.Delta.Y;
        _anim.Stop();
        Apply(Math.Min(MaxPull, _wheel * 24));
        _wheelIdle.Stop();
        if (_pull >= Trigger) { _wheel = 0; _ = RunRefreshAsync(); }
        else _wheelIdle.Start();
    }

    /// <summary>直接触发一次下拉刷新（截图 / 外部调用）。</summary>
    public Task RefreshAsync() => RunRefreshAsync();

    private async Task RunRefreshAsync()
    {
        if (_refreshing || RefreshCommand is not { } cmd) return;
        _refreshing = true;
        _spinner.IsSpinning = true;
        SnapTo(Rest);
        var started = DateTime.UtcNow;
        try
        {
            if (cmd is IAsyncRelayCommand a) await a.ExecuteAsync(null);
            else if (cmd.CanExecute(null)) cmd.Execute(null);
        }
        catch (Exception) { /* VM 自己报错 */ }
        // 至少转 450ms 再收回；回到 UI 线程上用 DispatcherTimer 计时（不依赖 await 的同步上下文）
        var left = TimeSpan.FromMilliseconds(450) - (DateTime.UtcNow - started);
        Dispatcher.UIThread.Post(() =>
        {
            void Finish() => SnapTo(0, () => { _spinner.IsSpinning = false; _refreshing = false; });
            if (left > TimeSpan.FromMilliseconds(1)) DispatcherTimer.RunOnce(Finish, left);
            else Finish();
        });
    }

    private void SnapTo(double target, Action? done = null) =>
        _anim.Start(_pull, target, TimeSpan.FromMilliseconds(220), FrameAnimator.Easing.CubicOut, Apply, done);

    private void Apply(double pull)
    {
        _pull = pull;
        // 透明顶栏页面：刷新圈从顶栏下沿出现（TopBarInset.Reserve，可继承；普通页面为 0）
        _shift.Y = pull - Size - 4 + TopBarInset.GetReserve(this);
        _indicator.Opacity = Math.Clamp(pull / 36, 0, 1);
        if (!_spinner.IsSpinning) _spinner.Sweep = Math.Clamp(pull / Trigger, 0, 1) * 0.8;
    }
}
