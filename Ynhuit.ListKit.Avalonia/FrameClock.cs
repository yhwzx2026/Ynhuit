using Avalonia.Controls;

namespace Ynhuit.ListKit.Avalonia;

/// Avalonia 帧时钟适配（约束2）：TopLevel.RequestAnimationFrame 驱动实际渲染帧，
/// 不引入独立定时器。仅在需要时请求下一帧；每帧回调至多触发一次 Frame 事件。
public sealed class AvaloniaFrameClock : IFrameClock
{
    private TopLevel? _topLevel;
    private bool _requested;
    private TimeSpan _last;

    public double NowSeconds { get; private set; }
    public int FrameCount { get; private set; }
    /// 诊断观测（批次一，只读）：是否有待触发的 RAF 回调 / 是否已挂 TopLevel。
    public bool IsRequested => _requested;
    public bool HasTopLevel => _topLevel is not null;
    /// 每帧回调：参数为 dt 秒（帧时间戳差分，钳制 0..0.1）。
    public event Action<double>? Frame;

    public void Attach(TopLevel topLevel) => _topLevel = topLevel;
    public void Detach() { _topLevel = null; _requested = false; }

    /// 请求下一帧（重复请求合并为一次）。
    public void RequestFrame()
    {
        if (_topLevel is null || _requested) return;
        _requested = true;
        _topLevel.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan timestamp)
    {
        _requested = false;
        double dt = _last == TimeSpan.Zero ? 1.0 / 60 : (timestamp - _last).TotalSeconds;
        _last = timestamp;
        NowSeconds = timestamp.TotalSeconds;
        FrameCount++;
        Frame?.Invoke(Math.Clamp(dt, 0, 0.1));
    }
}
