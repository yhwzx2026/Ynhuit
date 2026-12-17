using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Ynhuit.Controls.Motion;
using Ynhuit.ViewModels.Shell;

namespace Ynhuit.Views.Shell;

/// <summary>
/// 主框架：官方 SplitView 做抽屉（翻新第 2 步，见 axaml 注释：DrawerPage 的模板不适合做壳容器）。
/// 抽屉 = SplitView.Pane 里的 DrawerView（内容原样）；IsPaneOpen 双向绑 MainShellViewModel.IsDrawerOpen；
/// OpenPaneLength 最多 330dp、窄屏不超过屏宽 86%（沿用旧逻辑）。
/// 开合：汉堡键、点 pane 外区域（Overlay 轻触关闭）、选菜单自动关，走 SplitView 自带动画。
/// 手拖收起（2026-12-13 用户问“侧栏为啥不能手动拉右端收起”后补）：Avalonia 12.2.1 SplitView
/// 没有抽屉滑动手势/属性可套（只有 IsPaneOpen + 轻触遮罩），所以手写：打开态在侧栏上横向左拖，
/// 方向锁判横/竖（竖拖放行给社区列表滚动，点按不误伤），横拖接管后平移模板的 PART_PaneRoot
/// （背景+内容一起跟手，遮罩 LightDismissLayer 同步变淡）；松手过 1/3 宽或左甩够快就弹簧滑出
/// 再置 IsDrawerOpen=false（滑出完成才关，SplitView 自带关闭动画在已离屏的 pane 上播，不闪回），
/// 没过就带速度弹回。左边缘右滑打开不在范围，没做。
/// </summary>
public partial class MainShellView : UserControl
{
    /// <summary>侧栏手拖平移量（0 = 完全打开，负 = 向左拖出）。弹簧动画这个属性，回调里写进 PART_PaneRoot 的 TranslateTransform。</summary>
    public static readonly StyledProperty<double> DrawerOffsetProperty =
        AvaloniaProperty.Register<MainShellView, double>(nameof(DrawerOffset));

    public double DrawerOffset { get => GetValue(DrawerOffsetProperty); set => SetValue(DrawerOffsetProperty, value); }

    private static readonly SpringConfig SnapBackSpring = new(360, 37);   // 近临界阻尼，弹回不越过 0 露缝
    private static readonly SpringConfig CloseSpring = new(520, 46);      // 更硬，快速滑出（同 BottomSheetHost）

    private readonly TranslateTransform _paneTranslate = new();
    private Spring? _spring;
    private Control? _paneRoot;        // SplitView 模板 PART_PaneRoot（ClipToBounds，宽度动画 0↔OpenPaneLength）
    private Control? _scrim;           // 模板 LightDismissLayer（全屏 Rectangle，IsVisible 开关，无淡入淡出）

    private enum DragState { Idle, Tracking, Horizontal, Ignored }
    private DragState _drag = DragState.Idle;
    private IPointer? _dragPointer;
    private Point _dragStart;
    private double _lockDx;            // 方向锁成立时的 dx，之后以它为零点，锁定时不跳位
    private double _dragBaseX;         // 锁定时 DrawerOffset（通常 0，弹回途中再抓住时为当前值）
    private double _lastX, _velX;
    private DateTime _lastT;
    private bool _closingByDrag;       // 正在弹簧滑出，落定后置 IsDrawerOpen=false

    public MainShellView()
    {
        InitializeComponent();
        // 壳内页面宿主的模板：显式指定，不依赖逻辑树查找
        PageContent.ContentTemplate = new ViewLocator();
        // 手拖收起：handledEventsToo 观察，方向锁成立前不拦截，点按/竖滚照常
        DrawerPane.AddHandler(PointerPressedEvent, OnDrawerPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        DrawerPane.AddHandler(PointerMovedEvent, OnDrawerPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        DrawerPane.AddHandler(PointerReleasedEvent, OnDrawerPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        DrawerPane.AddHandler(PointerCaptureLostEvent, OnDrawerPointerCaptureLost, RoutingStrategies.Bubble, handledEventsToo: true);
        DrawerHost.PropertyChanged += OnDrawerHostPropertyChanged;
    }

    /// <summary>抽屉宽度：最多 330dp，窄屏（如 320dp 宽）时不超过屏宽的 86%。</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty && Bounds.Width > 0)
            DrawerHost.OpenPaneLength = Math.Min(330, Math.Round(Bounds.Width * 0.86));
        if (change.Property == DrawerOffsetProperty)
            ApplyOffset();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        FindTemplateParts();
        if (_paneRoot is null) LayoutUpdated += OnLayoutForParts;
    }

    private void OnLayoutForParts(object? sender, EventArgs e)
    {
        FindTemplateParts();
        if (_paneRoot is not null) LayoutUpdated -= OnLayoutForParts;
    }

    private void FindTemplateParts()
    {
        if (_paneRoot is not null) return;
        _paneRoot = DrawerHost.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => c.Name == "PART_PaneRoot");
        _scrim = DrawerHost.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => c.Name == "LightDismissLayer");
        if (_paneRoot is not null)
        {
            _paneRoot.RenderTransform = _paneTranslate;
            ApplyOffset();
        }
    }

    private double PaneWidth => DrawerHost.OpenPaneLength > 0 ? DrawerHost.OpenPaneLength : 330;

    /// <summary>平移 pane + 遮罩按进度变淡。只动 transform/opacity。</summary>
    private void ApplyOffset()
    {
        _paneTranslate.X = DrawerOffset;
        if (_scrim is not null)
            _scrim.Opacity = Math.Clamp(1 + DrawerOffset / PaneWidth, 0, 1);
    }

    private Spring Springy
    {
        get
        {
            if (_spring is null)
            {
                _spring = new Spring(this, DrawerOffsetProperty, SnapBackSpring) { RestDelta = 0.4, RestVelocity = 4 };
                _spring.Settled += OnSpringSettled;
            }
            return _spring;
        }
    }

    private void OnSpringSettled()
    {
        if (!_closingByDrag) return;
        _closingByDrag = false;
        // 已完全滑出屏外才真正关：SplitView 关闭动画（宽度 330→0）在离屏 pane 上播，看不见；
        // 遮罩被模板隐藏。平移/遮罩透明度留到下次打开时复位（见 OnDrawerHostPropertyChanged），
        // 现在复位会在宽度动画开始前闪回一帧完整侧栏。
        if (DataContext is MainShellViewModel vm) vm.IsDrawerOpen = false;
        else DrawerHost.SetCurrentValue(SplitView.IsPaneOpenProperty, false);
    }

    private void OnDrawerHostPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != SplitView.IsPaneOpenProperty) return;
        if (e.NewValue is true)
        {
            // 打开瞬间 pane 宽度还在从 0 动画、被 ClipToBounds 裁着，复位平移/遮罩不闪
            _closingByDrag = false;
            Springy.Stop();
            if (DrawerOffset != 0) Springy.Snap(0);
            if (_scrim is not null) _scrim.Opacity = 1;
        }
        else
        {
            // 外部关闭（汉堡/点外面/选菜单/返回键）：停掉手拖弹簧，状态清干净；
            // 平移不在这里复位（同上，怕闪回），下次打开时复位。
            _closingByDrag = false;
            _drag = DragState.Idle;
            Springy.Stop();
        }
    }

    private void OnDrawerPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!DrawerHost.IsPaneOpen || _closingByDrag || _drag != DragState.Idle) return;
        // 触摸/笔直接认；鼠标只认左键（右键拖不触发）
        if (e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _drag = DragState.Tracking;
        _dragPointer = e.Pointer;
        _dragStart = e.GetPosition(this);
        _velX = 0;
    }

    private void OnDrawerPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_drag is DragState.Idle or DragState.Ignored || !ReferenceEquals(e.Pointer, _dragPointer)) return;
        var pos = e.GetPosition(this);
        var dx = pos.X - _dragStart.X;
        var dy = pos.Y - _dragStart.Y;
        if (_drag == DragState.Tracking)
        {
            // 方向锁：位移过 10dp 才判；横向占优且向左才接管，竖向占优/向右放行（滚动/点按不受影响）
            if (Math.Abs(dx) <= 10 && Math.Abs(dy) <= 10) return;
            if (dx < -10 && Math.Abs(dx) > Math.Abs(dy) * 1.2)
            {
                _drag = DragState.Horizontal;
                _lockDx = dx;
                _dragBaseX = DrawerOffset;
                _lastX = DrawerOffset;
                _lastT = DateTime.UtcNow;
                _velX = 0;
                Springy.Stop();   // 弹回途中再抓住：停弹簧，位置不跳
                e.Pointer.Capture(DrawerPane);   // 从按钮/ScrollViewer 手里接管，点按不会误触发
                e.Handled = true;
            }
            else
            {
                _drag = DragState.Ignored;
                return;
            }
        }
        var x = Math.Clamp(_dragBaseX + (dx - _lockDx), -PaneWidth, 0);
        var now = DateTime.UtcNow;
        var dt = (now - _lastT).TotalSeconds;
        if (dt > 0.008)
        {
            // 单样本钳制：极短间隔的大位移（事件合并/卡顿）别把速度估爆，误判成左甩
            var sample = Math.Clamp((x - _lastX) / dt, -3000, 3000);
            _velX = 0.6 * _velX + 0.4 * sample;
            _lastX = x;
            _lastT = now;
        }
        Springy.Snap(x);
        e.Handled = true;
    }

    private void OnDrawerPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _dragPointer)) return;
        var wasHorizontal = _drag == DragState.Horizontal;
        _drag = DragState.Idle;
        _dragPointer = null;
        if (!wasHorizontal) return;   // 普通点按/竖滚：什么都不做，事件照常走
        e.Pointer.Capture(null);
        e.Handled = true;
        FinishDrag();
    }

    private void OnDrawerPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _dragPointer)) return;
        var wasHorizontal = _drag == DragState.Horizontal;
        _drag = DragState.Idle;
        _dragPointer = null;
        if (wasHorizontal) { _velX = 0; FinishDrag(); }
    }

    private void FinishDrag()
    {
        // 松手前停住超过 80ms：速度清零，不按之前的甩动误判
        if ((DateTime.UtcNow - _lastT).TotalMilliseconds > 80) _velX = 0;
        // 拖过 1/3 宽或左甩 >700dp/s 收起；否则带松手速度弹回
        if (DrawerOffset < -PaneWidth / 3 || _velX < -700)
        {
            _closingByDrag = true;
            if (MotionPrefs.Reduced) { Springy.Snap(-PaneWidth); OnSpringSettled(); return; }
            Springy.Config = CloseSpring;
            Springy.AnimateTo(-PaneWidth, Math.Min(0, _velX));
            if (!Springy.IsRunning) OnSpringSettled();
        }
        else
        {
            if (MotionPrefs.Reduced) { Springy.Snap(0); return; }
            Springy.Config = SnapBackSpring;
            Springy.AnimateTo(0, _velX);
        }
    }
}
