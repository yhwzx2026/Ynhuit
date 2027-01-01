namespace Ynhuit.ListKit;

public interface IListEngine : IDisposable
{
    void SubmitSnapshot(IReadOnlyList<RowSnapshot> rows);
    void ApplyEdits(IReadOnlyList<RowEdit> edits);
    void SetViewport(double width, double height);
    bool ScrollToKey(RowKey key, double alignment = 0);
    bool ScrollBy(double delta);
    void ScrollToEnd(bool animated = true, bool ownMessage = false);
    ScrollState State { get; }
    double Offset { get; }
    bool IsNearBottom { get; }
    AnchorSnapshot? CaptureAnchor();
    void RestoreAnchor(AnchorSnapshot anchor);
    void ReportMeasuredHeight(RowKey key, long revision, double height);
    void ReportHeightInvalidated(RowKey key);
    event Action<ScrollState>? StateChanged;
    event Action<AnchorSnapshot>? AnchorChanged;
    event Action? NearStart;
    event Action? NearEnd;
    event Action<int>? NewItemsBelow;
}

/// 门面：串行调度状态机/账本/窗口/更新。单线程模型，适配层负责投递。
public sealed class ListEngine : IListEngine
{
    private readonly ScrollStateMachine _sm;
    private readonly HeightLedger _ledger = new();
    private readonly GenerationGate _gate = new();
    private readonly AnchorMode _mode;
    private List<RowSnapshot> _rows = new();
    private double _viewportHeight;
    private AnchorSnapshot? _pendingRestore;
    private bool _nearStartLatched, _nearEndLatched;
    private double _lastAnchorNotifyOffset = double.NaN;

    public ListEngine(AnchorMode mode = AnchorMode.Top, IScrollPhysics? physics = null)
    {
        _mode = mode;
        _sm = new ScrollStateMachine(physics ?? new DecayPhysics());
        _sm.StateChanged += s => StateChanged?.Invoke(s);
    }

    public ScrollState State => _sm.State;
    public double Offset => _sm.Offset;
    public HeightLedger Ledger => _ledger;
    public ScrollStateMachine StateMachine => _sm;
    /// 可选诊断接收方透传（批次一埋点，只观测）；null 时 Core 零事件构造。
    public IListKitCoreDiagnostics? Diagnostics
    {
        get => _sm.Diagnostics;
        set => _sm.Diagnostics = value;
    }
    public IReadOnlyList<RowSnapshot> Rows => _rows;
    public bool IsNearBottom => _ledger.TotalHeight - (_sm.Offset + _viewportHeight) < Math.Max(_viewportHeight, 1);
    public event Action<ScrollState>? StateChanged;
    public event Action<AnchorSnapshot>? AnchorChanged;
    public event Action? NearStart;
    public event Action? NearEnd;
    public event Action<int>? NewItemsBelow;
    public void Dispose() { }

    public void SetViewport(double width, double height)
    {
        var anchor = Anchoring.Capture(_ledger, _sm.Offset);
        bool wasNearBottom = IsNearBottom;
        _viewportHeight = height;
        SyncMaxOffset();
        if (_mode == AnchorMode.Bottom && wasNearBottom) _sm.JumpTo(_sm.MaxOffset);
        else if (anchor is { } a && Anchoring.Resolve(_ledger, a) is { } target) _sm.JumpTo(target);
    }

    public void SubmitSnapshot(IReadOnlyList<RowSnapshot> rows)
    {
        long gen = _gate.Next();
        var plan = KeyedDiff.Diff(_rows, rows);
        if (!_gate.IsCurrent(gen)) return;
        ApplyRows(rows.ToList(), plan);
    }

    /// 后台 diff 完成回投：过期 generation 整批丢弃。
    public bool SubmitPlanned(long generation, IReadOnlyList<RowSnapshot> rows)
    {
        if (!_gate.IsCurrent(generation)) return false;
        ApplyRows(rows.ToList(), KeyedDiff.Diff(_rows, rows));
        return true;
    }
    public long BeginSnapshot() => _gate.Next();

    public void ApplyEdits(IReadOnlyList<RowEdit> edits)
    {
        var rows = _rows.ToList();
        foreach (var e in edits)
        {
            switch (e)
            {
                case RowEdit.Insert ins: rows.Insert(Math.Clamp(ins.Index, 0, rows.Count), ins.Row); break;
                case RowEdit.Remove rem: rows.RemoveAll(r => r.Key == rem.Key); break;
                case RowEdit.Update upd:
                    int ui = rows.FindIndex(r => r.Key == upd.Row.Key);
                    if (ui >= 0) rows[ui] = upd.Row; break;
                case RowEdit.Move mov:
                    int mi = rows.FindIndex(r => r.Key == mov.Key);
                    if (mi >= 0) { var r = rows[mi]; rows.RemoveAt(mi); rows.Insert(Math.Clamp(mov.ToIndex, 0, rows.Count), r); }
                    break;
            }
        }
        ApplyRows(rows, null);
    }

    private void ApplyRows(List<RowSnapshot> rows, UpdatePlan? plan)
    {
        var anchor = Anchoring.Capture(_ledger, _sm.Offset);
        bool wasNearBottom = IsNearBottom;
        int oldCount = _rows.Count;
        _rows = rows;
        _ledger.Rebuild(rows);
        SyncMaxOffset();
        if (_mode == AnchorMode.Bottom)
        {
            int added = rows.Count - oldCount;
            if (oldCount == 0) _sm.JumpTo(_sm.MaxOffset); // 初始贴底
            else if (wasNearBottom && added > 0) _sm.RequestProgramScroll(_sm.MaxOffset, "stick-bottom");
            else if (!wasNearBottom && added > 0 && plan is not null && plan.Inserts.All(i => i.Index >= oldCount))
                NewItemsBelow?.Invoke(added);
            else if (anchor is { } a && Anchoring.Resolve(_ledger, a) is { } t) _sm.ApplyAnchorDelta(t - _sm.Offset);
        }
        else if (anchor is { } a && Anchoring.Resolve(_ledger, a) is { } t)
            _sm.ApplyAnchorDelta(t - _sm.Offset); // 顶部插入/删除同帧保持锚行视觉位置
        _sm.FlushFrame(0, CoreDiagnosticSource.FlushFrameApplyRows);
        _sm.ClampToBounds();
        CheckNearEdges();
    }

    private void SyncMaxOffset() => _sm.MaxOffset = Math.Max(0, _ledger.TotalHeight - _viewportHeight);

    public bool ScrollToKey(RowKey key, double alignment = 0)
    {
        int i = _ledger.IndexOf(key);
        if (i < 0) return false;
        double target = _ledger.TopOf(i) - alignment * _viewportHeight;
        return _sm.RequestProgramScroll(target, "scroll-to-key");
    }
    public bool ScrollBy(double delta) => _sm.RequestProgramScroll(_sm.Offset + delta, "scroll-by");

    public void ScrollToEnd(bool animated = true, bool ownMessage = false)
    {
        if (ownMessage) _sm.RequestOwnSendScroll(() => _sm.MaxOffset);
        else if (animated) _sm.RequestProgramScroll(_sm.MaxOffset, "scroll-to-end");
        else _sm.JumpTo(_sm.MaxOffset);
    }

    public AnchorSnapshot? CaptureAnchor() => Anchoring.Capture(_ledger, _sm.Offset);

    public void RestoreAnchor(AnchorSnapshot anchor)
    {
        if (_sm.State is ScrollState.Dragging or ScrollState.Flinging) { _pendingRestore = anchor; return; }
        if (Anchoring.Resolve(_ledger, anchor) is { } t) _sm.JumpTo(t);
    }

    /// 用户拖动开始：作废 pending 恢复（静默）。
    public void BeginDrag() { _pendingRestore = null; _sm.BeginDrag(); }
    public void DragBy(double delta) => _sm.DragBy(delta);
    public void EndDrag(double velocity) => _sm.EndDrag(velocity);

    public void ReportMeasuredHeight(RowKey key, long revision, double height)
    {
        int i = _ledger.IndexOf(key);
        if (i < 0) return;
        double anchorY = _sm.Offset;
        bool aboveAnchor = _ledger.TopOf(i) + _ledger.HeightAt(i) <= anchorY;
        bool isLast = i == _ledger.Count - 1;
        if (!_ledger.ReportMeasured(key, revision, height, out var delta)) return;
        SyncMaxOffset();
        if (_mode == AnchorMode.Bottom && IsNearBottom && isLast)
            _sm.ApplyAnchorDelta(delta); // 贴底不变量优先
        else if (aboveAnchor)
            _sm.ApplyAnchorDelta(delta); // 锚上长高同帧平移，视觉不动
        _sm.FlushFrame(0, CoreDiagnosticSource.FlushFrameReportMeasuredHeight);
    }

    public void ReportHeightInvalidated(RowKey key) => _ledger.Invalidate(key);

    public WindowResult ComputeWindow(double overscan = 400) =>
        WindowCalculator.Compute(_ledger, _sm.Offset, _viewportHeight, overscan, _mode);

    /// 帧推进（适配层每帧调用）：合并写入 + 边缘事件 + 锚点节流通知。
    public void Tick(double dt)
    {
        _sm.FlushFrame(dt, CoreDiagnosticSource.FlushFrameTick);
        if (_sm.State == ScrollState.Idle && _pendingRestore is { } a)
        {
            _pendingRestore = null;
            if (Anchoring.Resolve(_ledger, a) is { } t) _sm.JumpTo(t);
        }
        CheckNearEdges();
        if (Math.Abs(_sm.Offset - _lastAnchorNotifyOffset) > 1 && CaptureAnchor() is { } anchor)
        {
            _lastAnchorNotifyOffset = _sm.Offset;
            AnchorChanged?.Invoke(anchor);
        }
    }

    private void CheckNearEdges()
    {
        bool nearStart = _sm.Offset < _viewportHeight;
        bool nearEnd = _ledger.TotalHeight - (_sm.Offset + _viewportHeight) < _viewportHeight;
        if (nearStart && !_nearStartLatched) { _nearStartLatched = true; NearStart?.Invoke(); }
        if (!nearStart) _nearStartLatched = false;
        if (nearEnd && !_nearEndLatched) { _nearEndLatched = true; NearEnd?.Invoke(); }
        if (!nearEnd) _nearEndLatched = false;
    }
}
