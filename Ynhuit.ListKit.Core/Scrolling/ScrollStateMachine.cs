namespace Ynhuit.ListKit;

/// Offset 单一写者：所有意图经此仲裁，同帧合并一次写入。规则见架构 §十二.2 与实施说明 §2。
public sealed class ScrollStateMachine
{
    private readonly IScrollPhysics _physics;
    private double _offset;
    private double _pendingAnchorDelta;
    private double _dragDelta;
    private double? _settlingTarget;
    private Func<double>? _pendingOwnSendResolve;

    public ScrollStateMachine(IScrollPhysics physics) => _physics = physics;
    public ScrollState State { get; private set; } = ScrollState.Idle;
    public double Offset => _offset;
    public double MaxOffset { get; set; }
    public int WriteCount { get; private set; }
    /// FlushFrame 累计调用次数（诊断计数，只观测；含无写入的空调用）。
    public int FlushFrameCount { get; private set; }
    /// 可选诊断接收方（批次一埋点）。null 时零事件构造，Core 不依赖它运行。
    public IListKitCoreDiagnostics? Diagnostics { get; set; }
    public event Action<ScrollState>? StateChanged;
    public event Action<string>? IntentRejected;

    private void SetState(ScrollState s)
    {
        if (State == s) return;
        bool ok = (State, s) switch
        {
            (ScrollState.Idle, _) => true,
            (ScrollState.Dragging, ScrollState.Flinging or ScrollState.Idle or ScrollState.Settling) => true,
            (ScrollState.Flinging, ScrollState.Idle or ScrollState.Dragging or ScrollState.Settling) => true,
            (ScrollState.Settling, ScrollState.Idle or ScrollState.Dragging or ScrollState.Flinging) => true,
            _ => false,
        };
        if (!ok) throw new InvalidOperationException($"非法状态转移 {State} -> {s}");
        State = s;
        StateChanged?.Invoke(s);
    }

    private void Write(double value, CoreDiagnosticSource source)
    {
        double before = _offset;
        double clamped = Math.Clamp(value, 0, Math.Max(0, MaxOffset));
        bool effective = Math.Abs(clamped - _offset) >= 0.0001;
        _offset = clamped;
        if (effective) WriteCount++;
        if (Diagnostics is { } diag)
            diag.OnOffsetWrite(new OffsetWriteDiagnostic(
                diag.CurrentFrameId, diag.InFrameCallback, source, before, clamped, effective, WriteCount));
    }

    /// 触摸按下：打断 Fling/Settling，作废普通 pending（自己发送 pending 保留到松手，见说明 §2）。
    public void BeginDrag()
    {
        _physics.Abort();
        _settlingTarget = null;
        SetState(ScrollState.Dragging);
    }

    public void DragBy(double delta) { if (State == ScrollState.Dragging) _dragDelta += delta; }

    /// 松手：速度达阈值进 Fling，否则 Idle 并同帧执行挂起的自己发送贴底。
    public void EndDrag(double velocity, double flingThreshold = 120)
    {
        if (State != ScrollState.Dragging) return;
        FlushFrame(0, CoreDiagnosticSource.FlushFrameEndDrag);
        if (Math.Abs(velocity) >= flingThreshold)
        {
            _pendingOwnSendResolve = null;
            _physics.StartFling(_offset, velocity, 0, MaxOffset);
            SetState(ScrollState.Flinging);
        }
        else
        {
            SetState(ScrollState.Idle);
            if (_pendingOwnSendResolve is { } resolve)
            {
                _pendingOwnSendResolve = null; 
                StartSettling(resolve());
            }
        }
    }

    /// 锚定修正增量：并入当帧写入，绝不停稳补截。Idle 时立即同帧修正。
    public void ApplyAnchorDelta(double delta)
    {
        if (Math.Abs(delta) < 0.0001) return;
        _pendingAnchorDelta += delta;
        if (State == ScrollState.Idle) FlushFrame(0, CoreDiagnosticSource.FlushFrameAnchorIdle);
    }

    /// 普通程序滚动。Fling 中拒绝、拖动中作废通知，返回是否受理。
    public bool RequestProgramScroll(double target, string what = "program")
    {
        switch (State)
        {
            case ScrollState.Flinging:
                IntentRejected?.Invoke(what); return false;
            case ScrollState.Dragging:
                IntentRejected?.Invoke(what); return false;
            default:
                StartSettling(target); return true;
        }
    }

    /// 自己发送贴底：锚定级。拖动中挂 pending 松手执行，其余立即打断执行。
    public void RequestOwnSendScroll(Func<double> resolveTarget)
    {
        if (State == ScrollState.Dragging) { _pendingOwnSendResolve = resolveTarget; return; }
        _physics.Abort();
        StartSettling(resolveTarget());
    }

    /// 直接定位（锚点恢复/初始定位）：仅 Idle/Settling 受理。
    public bool JumpTo(double target)
    {
        if (State is ScrollState.Dragging or ScrollState.Flinging) return false;
        _settlingTarget = null;
        SetState(ScrollState.Idle);
        Write(target + _pendingAnchorDelta, CoreDiagnosticSource.JumpTo); _pendingAnchorDelta = 0;
        return true;
    }

    private void StartSettling(double target)
    {
        _settlingTarget = Math.Clamp(target, 0, Math.Max(0, MaxOffset));
        SetState(ScrollState.Settling);
    }

    /// 帧推进：一帧至多一次 Offset 写入（拖动增量+Fling 步进+锚定增量+Settling 合并）。
    /// source 仅供诊断归因（批次一埋点），不影响合并与写入行为。
    public void FlushFrame(double dt, CoreDiagnosticSource source = CoreDiagnosticSource.FlushFrameDirect)
    {
        FlushFrameCount++;
        double offsetBefore = _offset;
        int writesBefore = WriteCount;
        double next = _offset;
        bool dirty = false;
        if (State == ScrollState.Dragging && _dragDelta != 0) { next += _dragDelta; _dragDelta = 0; dirty = true; }
        if (State == ScrollState.Flinging)
        {
            var (o, finished) = _physics.Step(dt);
            next = o; dirty = true;
            if (finished) SetState(ScrollState.Idle);
        }
        if (State == ScrollState.Settling && _settlingTarget is { } target)
        {
            double step = Math.Max(600 * dt, Math.Abs(target - next) * Math.Min(1, dt * 10));
            next = Math.Abs(target - next) <= Math.Max(step, 0.5) ? target : next + Math.Sign(target - next) * step;
            dirty = true;
            if (next == target) { _settlingTarget = null; SetState(ScrollState.Idle); }
        }
        if (_pendingAnchorDelta != 0) { next += _pendingAnchorDelta; _pendingAnchorDelta = 0; dirty = true; }
        if (dirty) Write(next, source);
        else if (_offset > MaxOffset) Write(MaxOffset, source); // 内容缩短越界同帧钳回
        if (Diagnostics is { } diag)
            diag.OnFlushFrame(new FlushFrameDiagnostic(
                diag.CurrentFrameId, diag.InFrameCallback, source, dt, offsetBefore, _offset, WriteCount - writesBefore));
    }

    /// MaxOffset 变化后钳制（内容缩短不等 Idle）。
    public void ClampToBounds() { if (_offset > MaxOffset) Write(MaxOffset, CoreDiagnosticSource.ClampToBounds); }
}
