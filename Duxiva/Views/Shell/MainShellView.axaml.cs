using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Duxiva.Controls.Motion;
using Duxiva.ViewModels.Shell;

namespace Duxiva.Views.Shell;

/// <summary>
/// 主框架。抽屉 = 液态玻璃面板（OverlayGlass，左侧 bleed 只圆右两角）：
/// - 开合用弹簧推进 <see cref="DrawerOffsetProperty"/>（TranslateX）；遮罩不透明度跟随位置。
/// - 滑动中按速度把面板横向拉长（Jelly.Stretch，原点在左缘 → 右缘像水滴往前鼓），快到位时交给 Jelly.EndStretch 欠阻尼回弹 = 落定的水滴摆动。
/// - 面板上向左拖：跟手 + 橡皮筋拉伸，松手按距离 / 速度决定关闭或弹回。
/// - 关闭静止后 IsVisible=False（闲置 0 重绘）。减少动态效果（含玻璃 Off）→ 无形变。
/// </summary>
public partial class MainShellView : UserControl
{
    public static readonly StyledProperty<double> DrawerOffsetProperty =
        AvaloniaProperty.Register<MainShellView, double>(nameof(DrawerOffset), -400);

    public double DrawerOffset { get => GetValue(DrawerOffsetProperty); set => SetValue(DrawerOffsetProperty, value); }

    private static readonly SpringConfig OpenSpring = new(420, 40);    // ζ≈0.98：位移不过冲，摆动交给 Jelly
    private static readonly SpringConfig CloseSpring = new(560, 48);

    private readonly TranslateTransform _translate = new(-400, 0);
    private Spring? _spring;
    private bool _open, _handedOff, _dragging, _dragArmed;
    private Point _dragStart;
    private double _dragLastX, _dragVel;
    private DateTime _dragLastT;
    private MainShellViewModel? _vm;

    public MainShellView()
    {
        InitializeComponent();
        DrawerPanel.RenderTransform = _translate;
        Jelly.SetOriginX(DrawerPanel, 0); Jelly.SetOriginY(DrawerPanel, 0.5);
        DrawerPanel.AddHandler(PointerPressedEvent, OnDrawerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        DrawerPanel.AddHandler(PointerMovedEvent, OnDrawerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        DrawerPanel.AddHandler(PointerReleasedEvent, OnDrawerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        DrawerPanel.AddHandler(PointerCaptureLostEvent, (_, _) => { if (_dragging) FinishDrag(); }, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private double Hidden => -(DrawerPanel.Width + 24);

    private Spring Springy => _spring ??= CreateSpring();

    private Spring CreateSpring()
    {
        var s = new Spring(this, DrawerOffsetProperty, OpenSpring) { RestDelta = 0.4, RestVelocity = 4 };
        s.Settled += () => { if (!_open && !_dragging) { DrawerPanel.IsVisible = false; DrawerScrim.IsVisible = false; Jelly.Reset(DrawerPanel); } };
        return s;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as MainShellViewModel;
        if (_vm is not null) { _vm.PropertyChanged += OnVmChanged; SetOpen(_vm.IsDrawerOpen, animate: false); }
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainShellViewModel.IsDrawerOpen) && _vm is not null) SetOpen(_vm.IsDrawerOpen, animate: true);
    }

    private void SetOpen(bool open, bool animate)
    {
        if (open == _open && (animate || !open)) return;
        _open = open;
        DrawerScrim.IsHitTestVisible = open;
        if (open) { DrawerPanel.IsVisible = true; DrawerScrim.IsVisible = true; }
        if (!animate)
        {
            Springy.Snap(open ? 0 : Hidden);
            if (!open) { DrawerPanel.IsVisible = false; DrawerScrim.IsVisible = false; }
            return;
        }
        _handedOff = false;
        if (open && DrawerOffset > -1) Springy.Snap(Hidden);
        Springy.Config = open ? OpenSpring : CloseSpring;
        Springy.AnimateTo(open ? 0 : Hidden);
        if (!open) Jelly.EndStretch(DrawerPanel);
        if (!open && !Springy.IsRunning) { DrawerPanel.IsVisible = false; DrawerScrim.IsVisible = false; }   // 未挂到可视树：直接到终点
    }

    /// <summary>抽屉宽度：最多 330dp，窄屏（如 320dp 宽）时不超过屏宽的 86%。</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty && Bounds.Width > 0)
        {
            DrawerPanel.Width = Math.Min(330, Math.Round(Bounds.Width * 0.86));
            if (!_open && _spring?.IsRunning != true) Springy.Snap(Hidden);
        }
        else if (change.Property == DrawerOffsetProperty) OnOffset();
    }

    private void OnOffset()
    {
        var x = DrawerOffset;
        _translate.X = x;
        var w = Math.Max(1, DrawerPanel.Width + 24);
        DrawerScrim.Opacity = Math.Clamp(1 + x / w, 0, 1);
        if (_dragging || !_open || _spring is null || !_spring.IsRunning) return;
        // 滑入：速度 → 横向拉长（右缘鼓出）；距终点 < 36dp 交给欠阻尼果冻回弹（反踢让右缘先缩回再摆）
        if (!_handedOff && x > -36)
        {
            _handedOff = true;
            Jelly.EndStretch(DrawerPanel, -1.2);
        }
        else if (!_handedOff) Jelly.Stretch(DrawerPanel, Math.Max(0, _spring.Velocity) * 0.09, 0);
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainShellViewModel vm) vm.CloseDrawerCommand.Execute(null);
    }

    // ───────── 左拖关闭 ─────────

    private void OnDrawerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_open) return;
        _dragArmed = true; _dragging = false;
        _dragStart = e.GetPosition(this);
    }

    private void OnDrawerMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragArmed) return;
        var p = e.GetPosition(this);
        var dx = p.X - _dragStart.X; var dy = p.Y - _dragStart.Y;
        if (!_dragging)
        {
            if (Math.Abs(dy) > 12 && Math.Abs(dy) > Math.Abs(dx)) { _dragArmed = false; return; }   // 竖向 = 列表滚动
            if (dx > -10 || Math.Abs(dx) < Math.Abs(dy) * 1.2) return;
            _dragging = true; _dragStart = p; dx = 0;
            Springy.Stop();
            _dragLastX = DrawerOffset; _dragLastT = DateTime.UtcNow; _dragVel = 0;
            e.Pointer.Capture(DrawerPanel);
        }
        e.Handled = true;
        // 向左跟手；向右超出 = 橡皮筋
        var x = dx <= 0 ? dx : 24 * (1 - 1 / (1 + dx / 80));
        var now = DateTime.UtcNow; var dt = (now - _dragLastT).TotalSeconds;
        if (dt > 0.004) { _dragVel = 0.7 * ((x - _dragLastX) / dt) + 0.3 * _dragVel; _dragLastX = x; _dragLastT = now; }
        Springy.Snap(x);
        Jelly.Stretch(DrawerPanel, Math.Abs(dx) * 0.5, 0);   // 拖拽拉长（越拉越硬）
    }

    private void OnDrawerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragArmed = false;
        if (!_dragging) return;
        e.Handled = true;
        e.Pointer.Capture(null);
        FinishDrag();
    }

    private void FinishDrag()
    {
        _dragging = false;
        Jelly.EndStretch(DrawerPanel);
        if (DrawerOffset < -DrawerPanel.Width * 0.3 || _dragVel < -900)
        {
            Springy.Velocity = Math.Min(0, _dragVel);
            if (DataContext is MainShellViewModel vm) vm.CloseDrawerCommand.Execute(null);
        }
        else { _handedOff = true; Springy.Config = OpenSpring; Springy.AnimateTo(0, _dragVel); }
    }

    /// <summary>截图 / 测试：模拟左拖 dx 后停住（不松手）。</summary>
    public void SimulateDrag(double dx)
    {
        _dragging = true; Springy.Stop();
        Springy.Snap(Math.Min(0, dx));
        Jelly.Stretch(DrawerPanel, Math.Abs(dx) * 0.5, 0);
    }

    public void SimulateDragEnd() { _dragVel = 0; FinishDrag(); }
}
