using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Ynhuit.ListKit.Avalonia;

/// Realize 调用入口（批次一埋点：区分三处调用，不只数总次数）。
public enum RealizeEntry
{
    OnFrameInvalidation = 0,
    MeasureOverride = 1,
    ArrangeOverride = 2,
}

/// VirtualListControl.RequestFrame 的结局（帧请求生命周期观测，不改变调度）。
public enum FrameRequestOutcome
{
    /// 已向 FrameClock 注册 RAF 回调。
    Registered = 0,
    /// _frameQueued 已为 true，本次请求被合并（未触达 FrameClock）。
    CoalescedAlreadyQueued = 1,
    /// FrameClock 已有待触发回调，本次注册被时钟层合并。
    ClockCoalesced = 2,
    /// 无 TopLevel（未挂载/已卸载），请求被丢弃；此时 _frameQueued 已置 true，
    /// 即既有疑似卡死缺陷的复现信号（本批只记录不修复）。
    DroppedNoTopLevel = 3,
}

public enum ListKitDiagnosticEventKind
{
    FrameCallbackStart = 0,
    FrameSummary = 1,
    OffsetWrite = 2,
    FlushFrame = 3,
    Realize = 4,
    Attach = 5,
    Detach = 6,
    FrameRequest = 7,
}

/// 环形缓冲中的一条诊断事件（纯值类型，写入零分配）。
/// 字段按 Kind 取用，CSV 导出时无关列留空；口径见 docs/listkit-diagnostic-batch1.md。
public struct ListKitDiagnosticEvent
{
    public ListKitDiagnosticEventKind Kind;
    public long Sequence;
    public long FrameId;
    public long TimestampTicks;
    public bool InFrameCallback;
    public bool Attached;
    public bool FrameQueued;
    public bool ClockRequested;
    public bool HasTopLevel;
    public bool EarlyExit;
    public bool Effective;
    /// -1=未知/提前退出，0=窗口签名未变，1=已变。
    public sbyte SignatureChanged;
    /// Realize 入口 / Core 来源 / FrameRequest 结局（按 Kind 解释）。
    public int EntryOrSource;
    public int Outcome;
    public int State;
    public int WindowCount;
    public int Entered;
    public int Exited;
    public int Bind;
    public int Rebind;
    public int Unbind;
    public int RealizeCalls;
    public int RealizeExecuted;
    public int RealizeEarlyExits;
    public int OffsetWrites;
    public int FlushCalls;
    public int MeasureActual;
    public int MeasureDeduped;
    public int GcGen0;
    public int GcGen1;
    public int GcGen2;
    /// 当前线程分配字节增量（GC.GetAllocatedBytesForCurrentThread），非全进程。
    public long AllocCurrentThreadBytes;
    public double OffsetBefore;
    public double OffsetAfter;
    /// FrameSummary/Start=RAF 回调间隔 ms（dt 钳制后）；FlushFrame=dt ms。
    public double DtOrIntervalMs;
    public double InternalMs;
    public double TickMs;
    public double RealizeMs;
    public double BindMs;
    public double MeasureMs;
    public double ArrangeLoopMs;
    public double MeasureOverrideMs;
    public double ArrangeOverrideMs;
}

/// 分段计时聚合（仅详细埋点开启时更新）。
public struct SegmentStats
{
    public long Count;
    public double TotalMs;
    public double MaxMs;
    public double AvgMs => Count == 0 ? 0 : TotalMs / Count;
    internal void Add(double ms)
    {
        Count++;
        TotalMs += ms;
        if (ms > MaxMs) MaxMs = ms;
    }
}

/// ListKit 诊断记录器（批次一，只观测不改行为）。
/// 两级开关：基础计数（整数自增）恒开；DetailedEnabled 开启后才做
/// 环形缓冲事件记录、分段计时、窗口签名、GC 采样，并作为 Core 可选诊断
/// 接收方注入。关闭详细时 Core 侧零事件构造。环形缓冲首次开启详细时
/// 预分配，事件写入零分配、绝不写文件；导出时才生成 CSV 文本。
/// RAF 回调间隔是应用层回调 dt（钳制 0..0.1s），不是 Android 实际呈现帧时间；
/// Render/GPU 阶段未测。
public sealed class ListKitDiagnostics : IListKitCoreDiagnostics
{
    public const int DefaultRingCapacity = 8192;
    private readonly int _ringCapacity;
    private ListKitDiagnosticEvent[]? _ring;
    private int _ringHead; // 下一写入位置
    private long _sequence;
    private bool _detailed;
    private long _lastSignature;
    private bool _hasSignature;

    // 帧回调内 GC 采样起点（仅详细）
    private long _frameAllocStart;
    private int _frameGen0Start, _frameGen1Start, _frameGen2Start;
    // 上一帧摘要时的聚合快照（摘要窗口=自上一回调结束以来，含其间布局/输入）
    private Snapshot _lastSummary;

    public ListKitDiagnostics(int ringCapacity = DefaultRingCapacity) =>
        _ringCapacity = Math.Max(64, ringCapacity);

    public bool DetailedEnabled
    {
        get => _detailed;
        set
        {
            _detailed = value;
            if (value) _ring ??= new ListKitDiagnosticEvent[_ringCapacity]; // 预分配，之后零分配写入
        }
    }

    // ---- IListKitCoreDiagnostics ----
    public long CurrentFrameId { get; private set; }
    public bool InFrameCallback { get; private set; }

    // ---- 基础计数（恒开） ----
    public long AttachCount { get; private set; }
    public long DetachCount { get; private set; }
    public long FrameRequestCalls { get; private set; }
    public long FrameRequestsRegistered { get; private set; }
    public long FrameRequestsCoalescedQueued { get; private set; }
    public long FrameRequestsClockCoalesced { get; private set; }
    public long FrameRequestsDroppedNoTopLevel { get; private set; }
    public long FrameCallbacks { get; private set; }
    public long CallbacksWhileDetached { get; private set; }
    public long RealizeCalls { get; private set; }
    public long RealizeExecuted { get; private set; }
    public long RealizeEarlyExits { get; private set; }
    private readonly long[] _realizeCallsByEntry = new long[3];
    private readonly long[] _realizeEarlyByEntry = new long[3];
    public long RealizeCallsByEntry(RealizeEntry e) => _realizeCallsByEntry[(int)e];
    public long RealizeEarlyExitsByEntry(RealizeEntry e) => _realizeEarlyByEntry[(int)e];
    public long EnteredTotal { get; private set; }
    public long ExitedTotal { get; private set; }
    public long BindTotal { get; private set; }
    public long RebindTotal { get; private set; }
    public long UnbindTotal { get; private set; }
    public long MeasureSlotActualTotal { get; private set; }
    public long MeasureSlotDedupedTotal { get; private set; }
    public long MeasureOverrideCalls { get; private set; }
    public long ArrangeOverrideCalls { get; private set; }
    public long DraggingFrames { get; private set; }
    /// Dragging 状态下 Tick 后 Offset 未变的帧回调数（按住静止等）。
    public long DraggingZeroDisplacementFrames { get; private set; }

    // ---- 详细计数（仅 DetailedEnabled） ----
    public long SignatureChangedCount { get; private set; }
    public long SignatureUnchangedCount { get; private set; }
    public long OffsetWriteAttempts { get; private set; }
    public long OffsetWritesEffective { get; private set; }
    public long OffsetWritesNoOp { get; private set; }
    public long OffsetWritesInFrameCallback { get; private set; }
    public long OffsetWritesOutOfFrameCallback { get; private set; }
    public long FlushFrameCalls { get; private set; }
    private readonly long[] _writesBySource = new long[8];
    private readonly long[] _flushBySource = new long[8];
    public long OffsetWritesBySource(CoreDiagnosticSource s) => _writesBySource[(int)s];
    public long FlushFramesBySource(CoreDiagnosticSource s) => _flushBySource[(int)s];
    /// 单个摘要窗口内 Offset 有效写入最大值（同周期多次提交的直接证据）。
    public int MaxEffectiveWritesPerSummaryWindow { get; private set; }
    public long RingEventsWritten { get; private set; }
    public long RingEventsOverwritten { get; private set; }
    public int RingCount => _ring is null ? 0 : (int)Math.Min(RingEventsWritten, _ringCapacity);

    public SegmentStats TickSegment;
    public SegmentStats RealizeSegment;
    public SegmentStats BindSegment;
    public SegmentStats MeasureSegment;
    public SegmentStats ArrangeLoopSegment;
    public SegmentStats MeasureOverrideSegment;
    public SegmentStats ArrangeOverrideSegment;
    /// OnFrame 回调内部耗时（Tick+失效轮+InvalidateArrange+续帧请求），非呈现帧时间。
    public SegmentStats OnFrameInternalSegment;
    /// RAF 回调间隔（dt，钳制 0..100ms，首帧默认 16.7ms），非 Android 呈现帧时间。
    public SegmentStats RafCallbackIntervalSegment;
    /// OnFrame 回调内当前线程分配字节累计（非全进程分配）。
    public long AllocCurrentThreadBytesTotal { get; private set; }
    public long GcGen0CollectionsInCallback { get; private set; }
    public long GcGen1CollectionsInCallback { get; private set; }
    public long GcGen2CollectionsInCallback { get; private set; }

    private struct Snapshot
    {
        public long RealizeCalls, RealizeExecuted, RealizeEarlyExits;
        public long Entered, Exited, Bind, Rebind, Unbind;
        public long MeasureActual, MeasureDeduped;
        public long OffsetWritesEffective, FlushCalls;
        public double RealizeMs, BindMs, MeasureMs, ArrangeLoopMs, MeasureOverrideMs, ArrangeOverrideMs;
    }

    private Snapshot TakeSnapshot() => new()
    {
        RealizeCalls = RealizeCalls, RealizeExecuted = RealizeExecuted, RealizeEarlyExits = RealizeEarlyExits,
        Entered = EnteredTotal, Exited = ExitedTotal, Bind = BindTotal, Rebind = RebindTotal, Unbind = UnbindTotal,
        MeasureActual = MeasureSlotActualTotal, MeasureDeduped = MeasureSlotDedupedTotal,
        OffsetWritesEffective = OffsetWritesEffective, FlushCalls = FlushFrameCalls,
        RealizeMs = RealizeSegment.TotalMs, BindMs = BindSegment.TotalMs, MeasureMs = MeasureSegment.TotalMs,
        ArrangeLoopMs = ArrangeLoopSegment.TotalMs, MeasureOverrideMs = MeasureOverrideSegment.TotalMs,
        ArrangeOverrideMs = ArrangeOverrideSegment.TotalMs,
    };

    private void WriteEvent(in ListKitDiagnosticEvent e)
    {
        if (!_detailed || _ring is null) return;
        var copy = e;
        copy.Sequence = ++_sequence;
        copy.TimestampTicks = Stopwatch.GetTimestamp();
        if (RingEventsWritten >= _ringCapacity) RingEventsOverwritten++;
        _ring[_ringHead] = copy;
        _ringHead = (_ringHead + 1) % _ringCapacity;
        RingEventsWritten++;
    }

    // ---- 控件侧通知（基础计数恒记，事件仅详细） ----

    public void NoteAttach(bool frameQueued, bool clockRequested, bool hasTopLevel)
    {
        AttachCount++;
        WriteEvent(new ListKitDiagnosticEvent
        {
            Kind = ListKitDiagnosticEventKind.Attach, FrameId = CurrentFrameId,
            Attached = true, FrameQueued = frameQueued, ClockRequested = clockRequested, HasTopLevel = hasTopLevel,
        });
    }

    public void NoteDetach(bool frameQueued, bool clockRequested, bool hasTopLevel)
    {
        DetachCount++;
        WriteEvent(new ListKitDiagnosticEvent
        {
            Kind = ListKitDiagnosticEventKind.Detach, FrameId = CurrentFrameId,
            Attached = false, FrameQueued = frameQueued, ClockRequested = clockRequested, HasTopLevel = hasTopLevel,
        });
    }

    public void NoteFrameRequest(FrameRequestOutcome outcome, bool queuedBefore, bool queuedAfter,
        bool clockRequestedBefore, bool clockRequestedAfter, bool hasTopLevel, bool attached)
    {
        FrameRequestCalls++;
        switch (outcome)
        {
            case FrameRequestOutcome.Registered: FrameRequestsRegistered++; break;
            case FrameRequestOutcome.CoalescedAlreadyQueued: FrameRequestsCoalescedQueued++; break;
            case FrameRequestOutcome.ClockCoalesced: FrameRequestsClockCoalesced++; break;
            case FrameRequestOutcome.DroppedNoTopLevel: FrameRequestsDroppedNoTopLevel++; break;
        }
        WriteEvent(new ListKitDiagnosticEvent
        {
            Kind = ListKitDiagnosticEventKind.FrameRequest, FrameId = CurrentFrameId,
            InFrameCallback = InFrameCallback, Attached = attached,
            FrameQueued = queuedAfter, ClockRequested = clockRequestedAfter, HasTopLevel = hasTopLevel,
            EntryOrSource = (int)outcome, Outcome = queuedBefore ? 1 : 0,
        });
    }

    /// 帧回调开始：帧标识自增（恒开，廉价），详细时采样 GC 起点并写事件。
    public void BeginFrameCallback(double dtSeconds, bool frameQueuedBefore, bool attached, ScrollState state)
    {
        CurrentFrameId++;
        InFrameCallback = true;
        FrameCallbacks++;
        if (!attached) CallbacksWhileDetached++;
        if (!_detailed) return;
        RafCallbackIntervalSegment.Add(dtSeconds * 1000);
        _frameAllocStart = GC.GetAllocatedBytesForCurrentThread();
        _frameGen0Start = GC.CollectionCount(0);
        _frameGen1Start = GC.CollectionCount(1);
        _frameGen2Start = GC.CollectionCount(2);
        WriteEvent(new ListKitDiagnosticEvent
        {
            Kind = ListKitDiagnosticEventKind.FrameCallbackStart, FrameId = CurrentFrameId,
            InFrameCallback = true, Attached = attached, FrameQueued = frameQueuedBefore,
            State = (int)state, DtOrIntervalMs = dtSeconds * 1000,
        });
    }

    /// 帧回调结束：写帧摘要（窗口=自上一回调结束以来，含其间布局/输入事件；
    /// GC 增量只覆盖本回调内部）。Render/GPU 未测，不在此摘要内。
    public void EndFrameCallback(double internalMs, double tickMs, ScrollState state, double offset, int realizedCount)
    {
        InFrameCallback = false;
        if (!_detailed) { _lastSummary = TakeSnapshot(); return; }
        OnFrameInternalSegment.Add(internalMs);
        long alloc = GC.GetAllocatedBytesForCurrentThread() - _frameAllocStart;
        int g0 = GC.CollectionCount(0) - _frameGen0Start;
        int g1 = GC.CollectionCount(1) - _frameGen1Start;
        int g2 = GC.CollectionCount(2) - _frameGen2Start;
        AllocCurrentThreadBytesTotal += alloc;
        GcGen0CollectionsInCallback += g0;
        GcGen1CollectionsInCallback += g1;
        GcGen2CollectionsInCallback += g2;
        var now = TakeSnapshot();
        int writes = (int)(now.OffsetWritesEffective - _lastSummary.OffsetWritesEffective);
        if (writes > MaxEffectiveWritesPerSummaryWindow) MaxEffectiveWritesPerSummaryWindow = writes;
        WriteEvent(new ListKitDiagnosticEvent
        {
            Kind = ListKitDiagnosticEventKind.FrameSummary, FrameId = CurrentFrameId,
            State = (int)state, WindowCount = realizedCount,
            RealizeCalls = (int)(now.RealizeCalls - _lastSummary.RealizeCalls),
            RealizeExecuted = (int)(now.RealizeExecuted - _lastSummary.RealizeExecuted),
            RealizeEarlyExits = (int)(now.RealizeEarlyExits - _lastSummary.RealizeEarlyExits),
            Entered = (int)(now.Entered - _lastSummary.Entered),
            Exited = (int)(now.Exited - _lastSummary.Exited),
            Bind = (int)(now.Bind - _lastSummary.Bind),
            Rebind = (int)(now.Rebind - _lastSummary.Rebind),
            Unbind = (int)(now.Unbind - _lastSummary.Unbind),
            MeasureActual = (int)(now.MeasureActual - _lastSummary.MeasureActual),
            MeasureDeduped = (int)(now.MeasureDeduped - _lastSummary.MeasureDeduped),
            OffsetWrites = writes,
            FlushCalls = (int)(now.FlushCalls - _lastSummary.FlushCalls),
            GcGen0 = g0, GcGen1 = g1, GcGen2 = g2, AllocCurrentThreadBytes = alloc,
            OffsetAfter = offset, InternalMs = internalMs, TickMs = tickMs,
            RealizeMs = now.RealizeMs - _lastSummary.RealizeMs,
            BindMs = now.BindMs - _lastSummary.BindMs,
            MeasureMs = now.MeasureMs - _lastSummary.MeasureMs,
            ArrangeLoopMs = now.ArrangeLoopMs - _lastSummary.ArrangeLoopMs,
            MeasureOverrideMs = now.MeasureOverrideMs - _lastSummary.MeasureOverrideMs,
            ArrangeOverrideMs = now.ArrangeOverrideMs - _lastSummary.ArrangeOverrideMs,
        });
        _lastSummary = now;
    }

    public void NoteDraggingFrame(bool zeroDisplacement)
    {
        DraggingFrames++;
        if (zeroDisplacement) DraggingZeroDisplacementFrames++;
    }

    public void NoteMeasureOverrideCall() => MeasureOverrideCalls++;
    public void NoteArrangeOverrideCall() => ArrangeOverrideCalls++;
    public void NoteTickTiming(double ms) { if (_detailed) TickSegment.Add(ms); }
    public void NoteBindTiming(double ms) { if (_detailed) BindSegment.Add(ms); }
    public void NoteMeasureTiming(double ms) { if (_detailed) MeasureSegment.Add(ms); }
    public void NoteArrangeLoopTiming(double ms) { if (_detailed) ArrangeLoopSegment.Add(ms); }
    public void NoteMeasureOverrideTiming(double ms) { if (_detailed) MeasureOverrideSegment.Add(ms); }
    public void NoteArrangeOverrideTiming(double ms) { if (_detailed) ArrangeOverrideSegment.Add(ms); }

    /// 窗口签名比较（仅详细时由控件计算签名后调用）：返回是否与上次已执行
    /// Realize 的签名不同。只计数不缓存、不跳过任何 Realize。
    public bool NoteWindowSignature(long signature)
    {
        bool changed = !_hasSignature || signature != _lastSignature;
        _lastSignature = signature;
        _hasSignature = true;
        if (changed) SignatureChangedCount++; else SignatureUnchangedCount++;
        return changed;
    }

    public void NoteRealize(RealizeEntry entry, bool earlyExit, bool? signatureChanged, int windowCount,
        int entered, int exited, int bind, int rebind, int unbind,
        double realizeMs, double bindMs, double measureMs, int measureActual, int measureDeduped)
    {
        RealizeCalls++;
        _realizeCallsByEntry[(int)entry]++;
        if (earlyExit)
        {
            RealizeEarlyExits++;
            _realizeEarlyByEntry[(int)entry]++;
        }
        else
        {
            RealizeExecuted++;
            EnteredTotal += entered;
            ExitedTotal += exited;
            BindTotal += bind;
            RebindTotal += rebind;
            UnbindTotal += unbind;
            MeasureSlotActualTotal += measureActual;
            MeasureSlotDedupedTotal += measureDeduped;
        }
        if (!_detailed) return;
        RealizeSegment.Add(realizeMs);
        WriteEvent(new ListKitDiagnosticEvent
        {
            Kind = ListKitDiagnosticEventKind.Realize, FrameId = CurrentFrameId,
            InFrameCallback = InFrameCallback, EntryOrSource = (int)entry,
            EarlyExit = earlyExit, SignatureChanged = signatureChanged is null ? (sbyte)-1 : signatureChanged.Value ? (sbyte)1 : (sbyte)0,
            WindowCount = windowCount, Entered = entered, Exited = exited,
            Bind = bind, Rebind = rebind, Unbind = unbind,
            MeasureActual = measureActual, MeasureDeduped = measureDeduped,
            RealizeMs = realizeMs, BindMs = bindMs, MeasureMs = measureMs,
        });
    }

    // ---- Core 可选诊断回调（仅详细开启时注入） ----

    public void OnOffsetWrite(in OffsetWriteDiagnostic d)
    {
        OffsetWriteAttempts++;
        if (d.Effective) OffsetWritesEffective++; else OffsetWritesNoOp++;
        if (d.InFrameCallback) OffsetWritesInFrameCallback++; else OffsetWritesOutOfFrameCallback++;
        _writesBySource[(int)d.Source]++;
        WriteEvent(new ListKitDiagnosticEvent
        {
            Kind = ListKitDiagnosticEventKind.OffsetWrite, FrameId = d.FrameId,
            InFrameCallback = d.InFrameCallback, EntryOrSource = (int)d.Source,
            Effective = d.Effective, OffsetBefore = d.Before, OffsetAfter = d.After,
            Outcome = d.WriteCountAfter,
        });
    }

    public void OnFlushFrame(in FlushFrameDiagnostic d)
    {
        FlushFrameCalls++;
        _flushBySource[(int)d.Source]++;
        WriteEvent(new ListKitDiagnosticEvent
        {
            Kind = ListKitDiagnosticEventKind.FlushFrame, FrameId = d.FrameId,
            InFrameCallback = d.InFrameCallback, EntryOrSource = (int)d.Source,
            OffsetWrites = d.EffectiveWrites, OffsetBefore = d.OffsetBefore, OffsetAfter = d.OffsetAfter,
            DtOrIntervalMs = d.Dt * 1000,
        });
    }

    /// 清空聚合与环形缓冲（帧标识/序号保持单调，避免导出后对账混淆）。
    public void ResetCounters()
    {
        AttachCount = DetachCount = 0;
        FrameRequestCalls = FrameRequestsRegistered = FrameRequestsCoalescedQueued = 0;
        FrameRequestsClockCoalesced = FrameRequestsDroppedNoTopLevel = 0;
        FrameCallbacks = CallbacksWhileDetached = 0;
        RealizeCalls = RealizeExecuted = RealizeEarlyExits = 0;
        Array.Clear(_realizeCallsByEntry); Array.Clear(_realizeEarlyByEntry);
        EnteredTotal = ExitedTotal = BindTotal = RebindTotal = UnbindTotal = 0;
        MeasureSlotActualTotal = MeasureSlotDedupedTotal = 0;
        MeasureOverrideCalls = ArrangeOverrideCalls = 0;
        DraggingFrames = DraggingZeroDisplacementFrames = 0;
        SignatureChangedCount = SignatureUnchangedCount = 0;
        OffsetWriteAttempts = OffsetWritesEffective = OffsetWritesNoOp = 0;
        OffsetWritesInFrameCallback = OffsetWritesOutOfFrameCallback = 0;
        FlushFrameCalls = 0;
        Array.Clear(_writesBySource); Array.Clear(_flushBySource);
        MaxEffectiveWritesPerSummaryWindow = 0;
        RingEventsWritten = RingEventsOverwritten = 0;
        _ringHead = 0;
        _hasSignature = false;
        TickSegment = RealizeSegment = BindSegment = MeasureSegment = default;
        ArrangeLoopSegment = MeasureOverrideSegment = ArrangeOverrideSegment = default;
        OnFrameInternalSegment = RafCallbackIntervalSegment = default;
        AllocCurrentThreadBytesTotal = 0;
        GcGen0CollectionsInCallback = GcGen1CollectionsInCallback = GcGen2CollectionsInCallback = 0;
        _lastSummary = TakeSnapshot();
    }

    /// 按序枚举环形缓冲现存事件（导出/统计时用，非高频路径）。
    public IEnumerable<ListKitDiagnosticEvent> EventsInOrder()
    {
        if (_ring is null) yield break;
        int count = RingCount;
        int start = RingEventsWritten > _ringCapacity ? _ringHead : 0;
        for (int i = 0; i < count; i++)
            yield return _ring[(start + i) % _ringCapacity];
    }

    /// 帧摘要统计（导出/刷新时扫描环形缓冲计算 p95，非高频路径）。
    public (int Frames, double InternalAvgMs, double InternalP95Ms, double InternalMaxMs,
        double IntervalAvgMs, double IntervalP95Ms) FrameSummaryStats()
    {
        var internals = new List<double>();
        var intervals = new List<double>();
        double lastInterval = 0;
        foreach (var e in EventsInOrder())
        {
            if (e.Kind == ListKitDiagnosticEventKind.FrameCallbackStart) lastInterval = e.DtOrIntervalMs;
            else if (e.Kind == ListKitDiagnosticEventKind.FrameSummary)
            {
                internals.Add(e.InternalMs);
                intervals.Add(lastInterval);
            }
        }
        if (internals.Count == 0) return (0, 0, 0, 0, 0, 0);
        internals.Sort(); intervals.Sort();
        double P95(List<double> v) => v[Math.Min(v.Count - 1, (int)(v.Count * 0.95))];
        return (internals.Count, internals.Average(), P95(internals), internals[^1],
            intervals.Average(), P95(intervals));
    }

    private static string F(double v) => v.ToString("F3", CultureInfo.InvariantCulture);

    /// 聚合摘要文本（测试页展示/导出日志头）。口径标注随文本一并给出。
    public string SummaryText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"detailed={(DetailedEnabled ? "on" : "off")} frameId={CurrentFrameId} callbacks={FrameCallbacks} callbacksWhileDetached={CallbacksWhileDetached}");
        sb.AppendLine($"attach={AttachCount} detach={DetachCount} frameReq calls={FrameRequestCalls} registered={FrameRequestsRegistered} coalescedQueued={FrameRequestsCoalescedQueued} clockCoalesced={FrameRequestsClockCoalesced} droppedNoTopLevel={FrameRequestsDroppedNoTopLevel}");
        sb.AppendLine($"realize calls={RealizeCalls} executed={RealizeExecuted} earlyExits={RealizeEarlyExits} byEntry[onFrame={RealizeCallsByEntry(RealizeEntry.OnFrameInvalidation)} measure={RealizeCallsByEntry(RealizeEntry.MeasureOverride)} arrange={RealizeCallsByEntry(RealizeEntry.ArrangeOverride)}] earlyByEntry[onFrame={RealizeEarlyExitsByEntry(RealizeEntry.OnFrameInvalidation)} measure={RealizeEarlyExitsByEntry(RealizeEntry.MeasureOverride)} arrange={RealizeEarlyExitsByEntry(RealizeEntry.ArrangeOverride)}]");
        sb.AppendLine($"signature changed={SignatureChangedCount} unchanged={SignatureUnchangedCount} (detailed only; count only, no cache)");
        sb.AppendLine($"entered={EnteredTotal} exited={ExitedTotal} bind={BindTotal} rebind={RebindTotal} unbind={UnbindTotal} measureSlot actual={MeasureSlotActualTotal} deduped={MeasureSlotDedupedTotal}");
        sb.AppendLine($"measureOverrideCalls={MeasureOverrideCalls} arrangeOverrideCalls={ArrangeOverrideCalls} draggingFrames={DraggingFrames} draggingZeroDisplacement={DraggingZeroDisplacementFrames}");
        sb.AppendLine($"offsetWrites attempts={OffsetWriteAttempts} effective={OffsetWritesEffective} noop={OffsetWritesNoOp} inFrameCallback={OffsetWritesInFrameCallback} outOfFrameCallback={OffsetWritesOutOfFrameCallback} maxEffectivePerSummaryWindow={MaxEffectiveWritesPerSummaryWindow} (detailed only)");
        sb.AppendLine($"flushFrame calls={FlushFrameCalls} (detailed only)");
        foreach (CoreDiagnosticSource s in Enum.GetValues<CoreDiagnosticSource>())
            sb.AppendLine($"  source {s}: writes={OffsetWritesBySource(s)} flush={FlushFramesBySource(s)}");
        sb.AppendLine($"segment ms avg/max/count (detailed only, nested: bind+measure inside realize; realize inside measure/arrange override):");
        sb.AppendLine($"  tick={F(TickSegment.AvgMs)}/{F(TickSegment.MaxMs)}/{TickSegment.Count} realize={F(RealizeSegment.AvgMs)}/{F(RealizeSegment.MaxMs)}/{RealizeSegment.Count} bind={F(BindSegment.AvgMs)}/{F(BindSegment.MaxMs)}/{BindSegment.Count} measureSlot={F(MeasureSegment.AvgMs)}/{F(MeasureSegment.MaxMs)}/{MeasureSegment.Count}");
        sb.AppendLine($"  arrangeLoop={F(ArrangeLoopSegment.AvgMs)}/{F(ArrangeLoopSegment.MaxMs)}/{ArrangeLoopSegment.Count} measureOverride={F(MeasureOverrideSegment.AvgMs)}/{F(MeasureOverrideSegment.MaxMs)}/{MeasureOverrideSegment.Count} arrangeOverride={F(ArrangeOverrideSegment.AvgMs)}/{F(ArrangeOverrideSegment.MaxMs)}/{ArrangeOverrideSegment.Count}");
        sb.AppendLine($"onFrameInternal ms avg={F(OnFrameInternalSegment.AvgMs)} max={F(OnFrameInternalSegment.MaxMs)} count={OnFrameInternalSegment.Count} (callback internal only, NOT presentation frame time)");
        var fs = FrameSummaryStats();
        sb.AppendLine($"frameSummary frames={fs.Frames} internalMs avg={F(fs.InternalAvgMs)} p95={F(fs.InternalP95Ms)} max={F(fs.InternalMaxMs)} rafIntervalMs avg={F(fs.IntervalAvgMs)} p95={F(fs.IntervalP95Ms)} (ring-resident summaries only)");
        sb.AppendLine($"rafCallbackInterval ms avg={F(RafCallbackIntervalSegment.AvgMs)} max={F(RafCallbackIntervalSegment.MaxMs)} count={RafCallbackIntervalSegment.Count} (app RAF dt clamped 0..100ms, NOT Android presentation frame time)");
        sb.AppendLine($"gc inCallback allocCurrentThreadBytes={AllocCurrentThreadBytesTotal} (current thread only) collections gen0={GcGen0CollectionsInCallback} gen1={GcGen1CollectionsInCallback} gen2={GcGen2CollectionsInCallback}");
        sb.AppendLine("render/gpu: NOT MEASURED");
        sb.AppendLine($"ring capacity={_ringCapacity} stored={RingCount} written={RingEventsWritten} overwritten={RingEventsOverwritten}");
        return sb.ToString();
    }

    /// 导出 CSV（仅导出时生成文本；高频路径从不写文件）。
    public string ExportCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# ListKit diagnostics batch1 export");
        sb.AppendLine("# raf interval = app RAF callback dt clamped 0..100ms, NOT Android presentation frame time");
        sb.AppendLine("# alloc = GC.GetAllocatedBytesForCurrentThread delta inside OnFrame callback, current thread only");
        sb.AppendLine("# render/gpu: NOT MEASURED");
        sb.AppendLine($"# ring capacity={_ringCapacity} stored={RingCount} written={RingEventsWritten} overwritten={RingEventsOverwritten}");
        foreach (var line in SummaryText().Split('\n', StringSplitOptions.RemoveEmptyEntries))
            sb.AppendLine("# " + line.TrimEnd('\r'));
        sb.AppendLine("seq,kind,frame_id,in_frame_callback,attached,frame_queued,clock_requested,has_top_level,entry_or_source,outcome,state,early_exit,signature_changed,effective,window_count,entered,exited,bind,rebind,unbind,realize_calls,realize_executed,realize_early_exits,offset_writes,flush_calls,measure_actual,measure_deduped,gc_gen0,gc_gen1,gc_gen2,alloc_current_thread_bytes,offset_before,offset_after,dt_or_interval_ms,internal_ms,tick_ms,realize_ms,bind_ms,measure_ms,arrange_loop_ms,measure_override_ms,arrange_override_ms");
        foreach (var e in EventsInOrder())
        {
            string entry = e.Kind switch
            {
                ListKitDiagnosticEventKind.Realize => ((RealizeEntry)e.EntryOrSource).ToString(),
                ListKitDiagnosticEventKind.OffsetWrite or ListKitDiagnosticEventKind.FlushFrame =>
                    ((CoreDiagnosticSource)e.EntryOrSource).ToString(),
                ListKitDiagnosticEventKind.FrameRequest => ((FrameRequestOutcome)e.EntryOrSource).ToString(),
                _ => "",
            };
            sb.Append(e.Sequence).Append(',').Append(e.Kind).Append(',').Append(e.FrameId).Append(',')
              .Append(e.InFrameCallback ? 1 : 0).Append(',').Append(e.Attached ? 1 : 0).Append(',')
              .Append(e.FrameQueued ? 1 : 0).Append(',').Append(e.ClockRequested ? 1 : 0).Append(',')
              .Append(e.HasTopLevel ? 1 : 0).Append(',').Append(entry).Append(',')
              .Append(e.Outcome).Append(',').Append((ScrollState)e.State).Append(',')
              .Append(e.EarlyExit ? 1 : 0).Append(',').Append(e.SignatureChanged).Append(',')
              .Append(e.Effective ? 1 : 0).Append(',').Append(e.WindowCount).Append(',')
              .Append(e.Entered).Append(',').Append(e.Exited).Append(',').Append(e.Bind).Append(',')
              .Append(e.Rebind).Append(',').Append(e.Unbind).Append(',')
              .Append(e.RealizeCalls).Append(',').Append(e.RealizeExecuted).Append(',').Append(e.RealizeEarlyExits).Append(',')
              .Append(e.OffsetWrites).Append(',').Append(e.FlushCalls).Append(',')
              .Append(e.MeasureActual).Append(',').Append(e.MeasureDeduped).Append(',')
              .Append(e.GcGen0).Append(',').Append(e.GcGen1).Append(',').Append(e.GcGen2).Append(',')
              .Append(e.AllocCurrentThreadBytes).Append(',')
              .Append(F(e.OffsetBefore)).Append(',').Append(F(e.OffsetAfter)).Append(',')
              .Append(F(e.DtOrIntervalMs)).Append(',').Append(F(e.InternalMs)).Append(',')
              .Append(F(e.TickMs)).Append(',').Append(F(e.RealizeMs)).Append(',')
              .Append(F(e.BindMs)).Append(',').Append(F(e.MeasureMs)).Append(',')
              .Append(F(e.ArrangeLoopMs)).Append(',').Append(F(e.MeasureOverrideMs)).Append(',')
              .Append(F(e.ArrangeOverrideMs)).AppendLine();
        }
        return sb.ToString();
    }
}
