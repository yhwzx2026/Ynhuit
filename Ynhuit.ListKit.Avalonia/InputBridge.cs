using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Ynhuit.ListKit.Avalonia;

/// 输入桥：指针事件 → Core 拖动/测速意图。所有滚动意图进 Core 仲裁（约束1/2），
/// 本类不写 Offset。竖向拖动归引擎；横滑部件沿用 PreventGestureRecognition 约定自理。
public sealed class InputBridge
{
    private readonly ListEngine _engine;
    private readonly VelocityEstimator _velocity = new();
    private IPointer? _pointer;
    private double _lastY;

    public InputBridge(ListEngine engine) => _engine = engine;
    public bool IsDragging => _pointer is not null;
    /// 拖动开始/结束通知（控件据此请求帧）。
    public event Action? ActivityChanged;

    public void Attach(Control host)
    {
        host.PointerPressed += OnPressed;
        host.PointerMoved += OnMoved;
        host.PointerReleased += OnReleased;
        host.PointerCaptureLost += OnCaptureLost;
        host.PointerWheelChanged += OnWheel;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_pointer is not null) return;
        var host = (Control)sender!;
        _pointer = e.Pointer;
        _lastY = e.GetPosition(host).Y;
        _velocity.Clear();
        _velocity.AddSample(e.Timestamp / 1000.0, _lastY);
        e.Pointer.Capture(host);
        _engine.BeginDrag(); // 触摸打断 Fling/Settling（Core 仲裁）
        ActivityChanged?.Invoke();
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_pointer is null || e.Pointer != _pointer) return;
        var host = (Control)sender!;
        double y = e.GetPosition(host).Y;
        _velocity.AddSample(e.Timestamp / 1000.0, y);
        _engine.DragBy(_lastY - y); // 手指上滑 → Offset 增大
        _lastY = y;
        ActivityChanged?.Invoke();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pointer is null || e.Pointer != _pointer) return;
        _pointer = null;
        double v = -_velocity.Velocity(); // 指针速度取反 = Offset 速度
        _engine.EndDrag(v);
        ActivityChanged?.Invoke();
    }

    private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_pointer is null) return;
        _pointer = null;
        _engine.EndDrag(0);
        ActivityChanged?.Invoke();
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        _engine.ScrollBy(-e.Delta.Y * 60); // 程序滚动意图，Core 仲裁
        ActivityChanged?.Invoke();
        e.Handled = true;
    }
}
