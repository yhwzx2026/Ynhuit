namespace Ynhuit.ListKit;

/// 滚动物理端口。阶段一只有纯 C# 假/兜底实现；OverScroller 阶段三再议，未启用。
public interface IScrollPhysics
{
    void StartFling(double offset, double velocity, double minOffset, double maxOffset);
    /// 推进 dt 秒，返回 (新偏移, 是否结束)。
    (double Offset, bool Finished) Step(double dt);
    void Abort();
    bool IsActive { get; }
}

public interface IFrameClock { double NowSeconds { get; } }

public sealed class ManualClock : IFrameClock
{
    public double NowSeconds { get; set; }
    public void Advance(double dt) => NowSeconds += dt;
}

/// 指数衰减兜底物理（桌面预留/单测替身）。
public sealed class DecayPhysics : IScrollPhysics
{
    private double _offset, _velocity, _min, _max;
    public bool IsActive { get; private set; }
    public void StartFling(double offset, double velocity, double minOffset, double maxOffset)
    { _offset = offset; _velocity = velocity; _min = minOffset; _max = maxOffset; IsActive = true; }
    public (double, bool) Step(double dt)
    {
        if (!IsActive) return (_offset, true);
        _offset += _velocity * dt;
        _velocity *= Math.Exp(-2.2 * dt);
        if (_offset <= _min) { _offset = _min; IsActive = false; }
        else if (_offset >= _max) { _offset = _max; IsActive = false; }
        else if (Math.Abs(_velocity) < 12) IsActive = false;
        return (_offset, !IsActive);
    }
    public void Abort() => IsActive = false;
}
