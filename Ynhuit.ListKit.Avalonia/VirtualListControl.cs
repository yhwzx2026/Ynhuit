using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;

namespace Ynhuit.ListKit.Avalonia;

/// 虚拟列表控件（约束1）：不套 ScrollViewer、不自持偏移。行位置 = 账本 Y − Core Offset，
/// 视口裁剪靠 ClipToBounds + 窗口 overscan；一切滚动只经 Core 意图仲裁。
/// 批次一诊断埋点只观测：基础计数恒开，DetailedDiagnostics 开启后才做
/// 分段计时/窗口签名/环形缓冲/Core 事件注入；不改变滚动、虚拟化、布局、
/// 回收、锚定与帧调度行为（_frameQueued 等既有缺陷只记录不修复）。
public sealed class VirtualListControl : Panel
{
    private readonly ListEngine _engine;
    private readonly SlotPool _pool = new();
    private readonly MeasureBridge _measure;
    private readonly InputBridge _input;
    private readonly AvaloniaFrameClock _clock = new();
    private readonly ListKitDiagnostics _diag = new();
    private readonly Dictionary<RowKey, Slot> _realized = new();
    private IReadOnlyList<RowSnapshot> _rows = Array.Empty<RowSnapshot>();
    private readonly Dictionary<RowKey, RowSnapshot> _byKey = new();
    private double _width;
    private bool _frameQueued;
    private bool _isAttached;

    public VirtualListControl(AnchorMode mode = AnchorMode.Top)
    {
        _engine = new ListEngine(mode);
        _measure = new MeasureBridge(_engine);
        _input = new InputBridge(_engine);
        _input.Attach(this);
        _input.ActivityChanged += RequestFrame;
        _clock.Frame += OnFrame;
        ClipToBounds = true;
        Background = global::Avalonia.Media.Brushes.Transparent; // 命中测试
    }

    public ListEngine Engine => _engine;
    public SlotPool Pool => _pool;
    public MeasureBridge MeasureBridge => _measure;
    /// 诊断记录器（批次一）：聚合计数 + 环形缓冲 + CSV 导出。
    public ListKitDiagnostics Diagnostics => _diag;
    /// 详细埋点开关：开=分段计时/签名/环形缓冲/Core 事件；关=仅基础计数，
    /// Core 诊断接收方卸载（零事件构造）。切换不改变任何滚动/布局行为。
    public bool DetailedDiagnostics
    {
        get => _diag.DetailedEnabled;
        set
        {
            _diag.DetailedEnabled = value;
            _engine.Diagnostics = value ? _diag : null;
        }
    }
    /// 诊断观测：_frameQueued 当前值（只读，不修复其卡死缺陷）。
    public bool IsFrameQueued => _frameQueued;
    public bool IsAttachedToTree => _isAttached;
    public int RealizedCount => _realized.Count;
    public int ArrangeCount { get; private set; }
    public int TickCount { get; private set; }
    public double Overscan { get; set; } = 400;
    /// TemplateId → 新建行控件（池空时调用）。
    public Func<int, Control>? TemplateFactory { get; set; }
    /// 绑定回调：(槽位, 行快照)。异步写入须先 slot.Validate(token)。
    public Action<Slot, RowSnapshot>? BindRow { get; set; }
    public Action<Slot>? UnbindRow { get => _pool.OnUnbind; set => _pool.OnUnbind = value; }
    /// OnFrame 回调内部耗时样本（ms，环形保留最近 600）：只含 Tick+失效轮+
    /// InvalidateArrange+续帧请求，不含布局/渲染/GPU，不得称为帧耗时/呈现帧时间。
    public List<double> FrameTimesMs { get; } = new();

    public void SubmitSnapshot(IReadOnlyList<RowSnapshot> rows)
    {
        _rows = rows;
        _byKey.Clear();
        foreach (var r in rows) _byKey[r.Key] = r;
        _engine.SubmitSnapshot(rows);
        RequestFrame();
        InvalidateArrange();
    }

    /// 异步高度变化通知（图片定版等）：合并后帧内重测。
    public void NotifyHeightChanged(RowKey key)
    {
        _measure.Invalidate(key);
        RequestFrame();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        if (TopLevel.GetTopLevel(this) is { } tl) _clock.Attach(tl);
        _diag.NoteAttach(_frameQueued, _clock.IsRequested, _clock.HasTopLevel);
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // 只记录 Detach 时刻的 _frameQueued/时钟状态；不重置（缺陷修复不在本批）。
        _diag.NoteDetach(_frameQueued, _clock.IsRequested, _clock.HasTopLevel);
        _isAttached = false;
        _clock.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    private void RequestFrame()
    {
        bool queuedBefore = _frameQueued;
        if (_frameQueued)
        {
            _diag.NoteFrameRequest(FrameRequestOutcome.CoalescedAlreadyQueued,
                queuedBefore, _frameQueued, _clock.IsRequested, _clock.IsRequested, _clock.HasTopLevel, _isAttached);
            return;
        }
        _frameQueued = true;
        bool clockBefore = _clock.IsRequested;
        bool hasTopLevel = _clock.HasTopLevel;
        _clock.RequestFrame();
        var outcome = !hasTopLevel ? FrameRequestOutcome.DroppedNoTopLevel
            : clockBefore ? FrameRequestOutcome.ClockCoalesced
            : FrameRequestOutcome.Registered;
        _diag.NoteFrameRequest(outcome, queuedBefore, _frameQueued,
            clockBefore, _clock.IsRequested, hasTopLevel, _isAttached);
    }

    /// 每帧至多一次 Tick（约束2）；帧内测量失效合并处理，迭代上限 2 轮防布局循环（约束4）。
    private void OnFrame(double dt)
    {
        bool queuedBefore = _frameQueued;
        _frameQueued = false;
        bool detailed = _diag.DetailedEnabled;
        long frameStart = Stopwatch.GetTimestamp();
        _diag.BeginFrameCallback(dt, queuedBefore, _isAttached, _engine.State);
        var stateBefore = _engine.State;
        double offsetBefore = _engine.Offset;
        long tickStart = detailed ? Stopwatch.GetTimestamp() : 0;
        _engine.Tick(dt);
        TickCount++;
        double tickMs = detailed ? ElapsedMs(tickStart) : 0;
        if (detailed) _diag.NoteTickTiming(tickMs);
        if (stateBefore == ScrollState.Dragging)
            _diag.NoteDraggingFrame(Math.Abs(_engine.Offset - offsetBefore) < 0.0001);
        for (int round = 0; round < 2 && _measure.HasPending; round++)
        {
            _measure.DrainInvalid();
            Realize(RealizeEntry.OnFrameInvalidation);
        }
        InvalidateArrange();
        if (_engine.State != ScrollState.Idle || _measure.HasPending) RequestFrame();
        double internalMs = ElapsedMs(frameStart);
        FrameTimesMs.Add(internalMs);
        if (FrameTimesMs.Count > 600) FrameTimesMs.RemoveAt(0);
        _diag.EndFrameCallback(internalMs, tickMs, _engine.State, _engine.Offset, _realized.Count);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        bool detailed = _diag.DetailedEnabled;
        long start = detailed ? Stopwatch.GetTimestamp() : 0;
        _diag.NoteMeasureOverrideCall();
        double w = double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width;
        double h = double.IsInfinity(availableSize.Height) ? 600 : availableSize.Height;
        if (Math.Abs(w - _width) > 0.01 || Math.Abs(h - Bounds.Height) > 0.01)
        {
            _width = w;
            _engine.SetViewport(w, h);
        }
        Realize(RealizeEntry.MeasureOverride);
        var result = new Size(w, h);
        if (detailed) _diag.NoteMeasureOverrideTiming(ElapsedMs(start));
        return result;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        bool detailed = _diag.DetailedEnabled;
        long start = detailed ? Stopwatch.GetTimestamp() : 0;
        ArrangeCount++;
        _diag.NoteArrangeOverrideCall();
        if (Math.Abs(finalSize.Width - _width) > 0.01)
        {
            _width = finalSize.Width;
            _engine.SetViewport(finalSize.Width, finalSize.Height);
        }
        Realize(RealizeEntry.ArrangeOverride);
        long loopStart = detailed ? Stopwatch.GetTimestamp() : 0;
        double offset = _engine.Offset; // 只读 Core Offset（唯一写者）
        foreach (var (key, slot) in _realized)
        {
            int i = _engine.Ledger.IndexOf(key);
            if (i < 0) continue;
            double y = _engine.Ledger.TopOf(i) - offset;
            double h = _engine.Ledger.HeightAt(i);
            slot.Control.Arrange(new Rect(0, y, finalSize.Width, h));
        }
        if (detailed)
        {
            _diag.NoteArrangeLoopTiming(ElapsedMs(loopStart));
            _diag.NoteArrangeOverrideTiming(ElapsedMs(start));
        }
        return finalSize;
    }

    /// 窗口实现/回收：窗口外槽位归还池，窗口内新行出租绑定并测量回馈。
    private void Realize(RealizeEntry entry)
    {
        bool detailed = _diag.DetailedEnabled;
        long start = detailed ? Stopwatch.GetTimestamp() : 0;
        if (_width <= 0 || TemplateFactory is null)
        {
            _diag.NoteRealize(entry, earlyExit: true, signatureChanged: null, windowCount: 0,
                entered: 0, exited: 0, bind: 0, rebind: 0, unbind: 0,
                realizeMs: detailed ? ElapsedMs(start) : 0, bindMs: 0, measureMs: 0,
                measureActual: 0, measureDeduped: 0);
            return;
        }
        var window = _engine.ComputeWindow(Overscan);
        bool? signatureChanged = detailed ? _diag.NoteWindowSignature(WindowSignature(window)) : null;
        var wanted = new HashSet<RowKey>();
        foreach (var item in window.Items) wanted.Add(item.Key);

        int entered = 0, exited = 0, bind = 0, rebind = 0, unbind = 0;
        int measureActual = 0, measureDeduped = 0;
        double bindMs = 0, measureMs = 0;

        foreach (var (key, slot) in _realized.ToArray())
        {
            if (wanted.Contains(key)) continue;
            _realized.Remove(key);
            Children.Remove(slot.Control);
            exited++;
            unbind++; // Return 内含 OnUnbind 回调（未设置时为纯归还）
            _pool.Return(slot);
        }

        foreach (var item in window.Items)
        {
            if (!_byKey.TryGetValue(item.Key, out var row)) continue;
            if (!_realized.TryGetValue(item.Key, out var slot))
            {
                slot = _pool.Rent(row.TemplateId, row.Key, row.Revision, TemplateFactory);
                _realized[item.Key] = slot;
                Children.Add(slot.Control);
                entered++;
                bind++;
                bindMs += TimeBind(slot, row, detailed);
            }
            else if (slot.Revision != row.Revision)
            {
                _pool.Rebind(slot, row.Revision);
                rebind++;
                bind++;
                bindMs += TimeBind(slot, row, detailed);
            }
            var (actual, ms) = MeasureSlot(slot, row, detailed);
            if (actual) { measureActual++; measureMs += ms; }
            else measureDeduped++;
        }

        _diag.NoteRealize(entry, earlyExit: false, signatureChanged, window.Items.Count,
            entered, exited, bind, rebind, unbind,
            detailed ? ElapsedMs(start) : 0, bindMs, measureMs, measureActual, measureDeduped);
    }

    /// Bind 分段：只计 BindRow 回调本身（不含 Rent/Rebind 池操作）。
    private double TimeBind(Slot slot, RowSnapshot row, bool detailed)
    {
        if (!detailed)
        {
            BindRow?.Invoke(slot, row);
            return 0;
        }
        long start = Stopwatch.GetTimestamp();
        BindRow?.Invoke(slot, row);
        double ms = ElapsedMs(start);
        _diag.NoteBindTiming(ms);
        return ms;
    }

    /// Measure 分段：去重命中不计时（只计数）；真测计 Control.Measure+回馈 Core 全程
    /// （回馈含账本更新/锚定/FlushFrame，见报告口径）。
    private (bool Actual, double Ms) MeasureSlot(Slot slot, RowSnapshot row, bool detailed)
    {
        if (_measure.TryGetCached(row.Key, row.Revision, _width, out _)) return (false, 0); // 去重
        long start = detailed ? Stopwatch.GetTimestamp() : 0;
        slot.Control.Measure(new Size(_width, double.PositiveInfinity));
        double h = slot.Control.DesiredSize.Height;
        if (h > 0) _measure.Report(row.Key, row.Revision, _width, h);
        if (!detailed) return (true, 0);
        double ms = ElapsedMs(start);
        _diag.NoteMeasureTiming(ms);
        return (true, ms);
    }

    /// 窗口签名（仅详细时计算，只计数不缓存）：FNV-1a 混合约束宽、窗口行数、
    /// 每行 Index/Key/Revision/Y/Height（Y/Height 量化 0.1px）。不含 Offset：
    /// 同窗口内滚动签名不变，正是要测的候选缓存命中率；签名不变不等于可跳过
    /// Realize（实现集可能与窗口不一致），本批不据此跳过任何工作。
    private long WindowSignature(WindowResult window)
    {
        const long prime = 1099511628211L;
        long hash = unchecked((long)14695981039346656037UL);
        void Mix(long v) { hash = unchecked((hash ^ v) * prime); }
        Mix((long)(_width * 10));
        Mix(window.Items.Count);
        foreach (var item in window.Items)
        {
            Mix(item.Index);
            Mix(item.Key.Value.GetHashCode());
            Mix(_byKey.TryGetValue(item.Key, out var row) ? row.Revision : 0);
            Mix((long)(item.Y * 10));
            Mix((long)(item.Height * 10));
        }
        return hash;
    }

    private static double ElapsedMs(long startTimestamp) =>
        (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;

    /// 无头/性能测试用：同步推进一帧（等价帧回调内容，不引入定时器）。
    public void PumpFrame(double dt = 1.0 / 60) => OnFrame(dt);
}
