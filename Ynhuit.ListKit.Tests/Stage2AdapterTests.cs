using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Xunit;
using Ynhuit.ListKit.Avalonia;

namespace Ynhuit.ListKit.Tests;

/// 阶段二 Avalonia 适配层无头测试（约束5：无头结论不冒充真机）。
public class Stage2AdapterTests
{
    private static bool _initialized;
    private static void Init()
    {
        if (_initialized) return;
        _initialized = true;
        // 与 Stage2PerfTests 并行时 AppBuilder 可能已被对方 Setup（既有竞态，
        // 批次一基线即复现 1 次失败）：同配置已初始化则直接复用。
        try
        {
            AppBuilder.Configure<Application>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        }
        catch { /* 已初始化 */ }
    }

    private static (Window Win, VirtualListControl List) MakeList(int rows, AnchorMode mode = AnchorMode.Top)
    {
        Init();
        var list = new VirtualListControl(mode)
        {
            TemplateFactory = _ => new Border { Child = new TextBlock() },
            BindRow = (slot, row) =>
            {
                var border = (Border)slot.Control;
                ((TextBlock)border.Child!).Text = row.Key.Value;
                border.Height = 60 + (Math.Abs(row.Key.Value.GetHashCode()) % 5) * 30; // 不等高
            },
        };
        var win = new Window { Width = 400, Height = 800, Content = list };
        win.Show();
        list.SubmitSnapshot(Enumerable.Range(0, rows)
            .Select(i => new RowSnapshot($"r{i}", 1, i % 3)).ToList());
        Pump(list);
        return (win, list);
    }

    private static void Pump(VirtualListControl list, int frames = 5)
    {
        for (int i = 0; i < frames; i++)
        {
            Dispatcher.UIThread.RunJobs();
            list.PumpFrame();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public void TenThousandRows_RealizesOnlyWindow()
    {
        var (_, list) = MakeList(10_000);
        Assert.True(list.RealizedCount is > 0 and < 60, $"realized={list.RealizedCount}");
        Assert.True(list.Pool.CreatedCount < 60, $"created={list.Pool.CreatedCount}");
    }

    [Fact]
    public void LongScroll_RecyclesSlots_NoNewCreationExplosion()
    {
        var (_, list) = MakeList(10_000);
        int createdBefore = list.Pool.CreatedCount;
        for (int step = 0; step < 50; step++)
        {
            list.Engine.ScrollBy(4000);
            Pump(list, 30);
        }
        Assert.True(list.Engine.Offset > 100_000, $"offset={list.Engine.Offset}");
        Assert.True(list.Pool.RecycledCount > 0);
        Assert.True(list.Pool.CreatedCount - createdBefore < 60,
            $"created delta={list.Pool.CreatedCount - createdBefore}");
    }

    [Fact]
    public void SlotPool_StaleAsyncResult_RejectedByTripleValidation()
    {
        Init();
        var pool = new SlotPool();
        var slot = pool.Rent(0, "r1", 1, _ => new Border());
        var token = slot.CurrentToken;
        Assert.True(slot.Validate(token));
        pool.Return(slot);                       // 回收后旧 token 过期
        Assert.False(slot.Validate(token));
        var slot2 = pool.Rent(0, "r2", 1, _ => new Border()); // 同控件新租约
        Assert.False(slot2.Validate(token));     // Key/Generation 不等 → 拒
        Assert.True(slot2.Validate(slot2.CurrentToken));
        pool.Rebind(slot2, 2);                   // 涨版后旧 token 过期
        Assert.False(slot2.Validate(new SlotToken("r2", 1, slot2.LeaseGeneration - 1)));
    }

    [Fact]
    public void MeasureBridge_DedupesSameRevisionAndWidth_CoalescesInvalidation()
    {
        var engine = new ListEngine();
        engine.SetViewport(400, 800);
        engine.SubmitSnapshot(H.Rows(10));
        var bridge = new MeasureBridge(engine);
        bridge.Report("r0", 1, 400, 100);
        Assert.True(bridge.TryGetCached("r0", 1, 400, out var h));
        Assert.Equal(100, h);
        Assert.False(bridge.TryGetCached("r0", 2, 400, out _));  // Revision 变不去重
        Assert.False(bridge.TryGetCached("r0", 1, 300, out _));  // 约束宽变不去重
        bridge.Invalidate("r0"); bridge.Invalidate("r0"); bridge.Invalidate("r0");
        Assert.Single(bridge.DrainInvalid());                     // 多次失效合并一次
        Assert.False(bridge.HasPending);
    }

    [Fact]
    public void BottomMode_InitialStickBottom()
    {
        var (_, list) = MakeList(200, AnchorMode.Bottom);
        Pump(list, 30);
        Assert.True(list.Engine.IsNearBottom);
        Assert.True(list.Engine.Offset > 0);
    }

    [Fact]
    public void RowPosition_EqualsLedgerYMinusCoreOffset()
    {
        var (_, list) = MakeList(1000);
        list.Engine.ScrollBy(3000);
        Pump(list, 60);
        double offset = list.Engine.Offset;
        foreach (var child in list.Children.OfType<Border>())
        {
            var text = ((TextBlock)child.Child!).Text!;
            int i = list.Engine.Ledger.IndexOf(text);
            double expectedY = list.Engine.Ledger.TopOf(i) - offset;
            Assert.Equal(expectedY, child.Bounds.Y, 1);
        }
    }

    // ---- 批次一诊断埋点（只观测不改行为） ----

    private sealed class RecordingSink : IListKitCoreDiagnostics
    {
        public long CurrentFrameId => 7;
        public bool InFrameCallback => true;
        public List<OffsetWriteDiagnostic> Writes { get; } = new();
        public List<FlushFrameDiagnostic> Flushes { get; } = new();
        public void OnOffsetWrite(in OffsetWriteDiagnostic d) => Writes.Add(d);
        public void OnFlushFrame(in FlushFrameDiagnostic d) => Flushes.Add(d);
    }

    [Fact]
    public void CoreDiagnostics_OptionalSink_RecordsWritesAndFlushSources()
    {
        var sink = new RecordingSink();
        var engine = new ListEngine();
        engine.Diagnostics = sink;
        engine.SetViewport(400, 800);
        engine.SubmitSnapshot(H.Rows(1000));
        engine.ScrollBy(3000);
        for (int i = 0; i < 120 && engine.State != ScrollState.Idle; i++) engine.Tick(1.0 / 60);
        engine.ReportMeasuredHeight("r0", 1, 200);
        engine.BeginDrag();
        engine.DragBy(100);
        engine.EndDrag(0);
        engine.StateMachine.ApplyAnchorDelta(10);
        engine.ScrollToEnd(animated: false);
        engine.StateMachine.MaxOffset = 0;
        engine.StateMachine.ClampToBounds();

        Assert.Contains(sink.Flushes, f => f.Source == CoreDiagnosticSource.FlushFrameApplyRows);
        Assert.Contains(sink.Flushes, f => f.Source == CoreDiagnosticSource.FlushFrameTick);
        Assert.Contains(sink.Flushes, f => f.Source == CoreDiagnosticSource.FlushFrameReportMeasuredHeight);
        Assert.Contains(sink.Flushes, f => f.Source == CoreDiagnosticSource.FlushFrameEndDrag);
        Assert.Contains(sink.Flushes, f => f.Source == CoreDiagnosticSource.FlushFrameAnchorIdle);
        Assert.Contains(sink.Writes, w => w.Source == CoreDiagnosticSource.JumpTo && w.Effective);
        Assert.Contains(sink.Writes, w => w.Source == CoreDiagnosticSource.ClampToBounds && w.Effective);
        Assert.All(sink.Writes, w => Assert.Equal(7, w.FrameId));
        Assert.All(sink.Writes, w => Assert.True(w.InFrameCallback));
        Assert.Equal(engine.StateMachine.WriteCount, sink.Writes.Count(w => w.Effective));
        Assert.Equal(engine.StateMachine.FlushFrameCount, sink.Flushes.Count);
        // 写入前后值链：相邻有效写入的 After 应为下一次写入的 Before（无帧外改写者）
        var eff = sink.Writes.Where(w => w.Effective).ToList();
        for (int i = 1; i < eff.Count; i++) Assert.Equal(eff[i - 1].After, eff[i].Before, 3);
    }

    private static (Window Win, VirtualListControl List) MakeDiagList(int rows, bool detailed, bool withFactory = true)
    {
        Init();
        var list = new VirtualListControl { DetailedDiagnostics = detailed };
        if (withFactory)
        {
            list.TemplateFactory = _ => new Border { Child = new TextBlock() };
            list.BindRow = (slot, row) =>
            {
                var border = (Border)slot.Control;
                ((TextBlock)border.Child!).Text = row.Key.Value;
                border.Height = 60 + (Math.Abs(row.Key.Value.GetHashCode()) % 5) * 30;
            };
        }
        var win = new Window { Width = 400, Height = 800, Content = list };
        win.Show();
        list.SubmitSnapshot(Enumerable.Range(0, rows)
            .Select(i => new RowSnapshot($"r{i}", 1, i % 3)).ToList());
        Pump(list);
        return (win, list);
    }

    [Fact]
    public void Diagnostics_DetailedOn_RecordsRealizeEntriesSignatureAndExport()
    {
        var (_, list) = MakeDiagList(1000, detailed: true);
        list.Engine.ScrollBy(3000);
        Pump(list, 60);
        var d = list.Diagnostics;
        Assert.True(d.RealizeExecuted > 0);
        Assert.True(d.RealizeCallsByEntry(RealizeEntry.MeasureOverride) > 0);
        Assert.True(d.RealizeCallsByEntry(RealizeEntry.ArrangeOverride) > 0);
        Assert.Equal(d.RealizeExecuted, d.SignatureChangedCount + d.SignatureUnchangedCount);
        Assert.True(d.EnteredTotal > 0 && d.BindTotal >= d.EnteredTotal);
        Assert.True(d.OffsetWritesEffective > 0);
        Assert.True(d.FlushFramesBySource(CoreDiagnosticSource.FlushFrameTick) > 0);
        Assert.True(d.RingCount > 0);
        Assert.True(d.FrameSummaryStats().Frames > 0);
        string csv = d.ExportCsv();
        Assert.Contains("FrameSummary", csv);
        Assert.Contains("NOT MEASURED", csv);
        Assert.Contains("NOT Android presentation frame time", csv);
        Assert.Contains("current thread only", csv);
    }

    [Fact]
    public void Diagnostics_DetailedOff_NoRingNoCoreEvents_BasicCountersStillCount()
    {
        var (_, list) = MakeDiagList(1000, detailed: false);
        list.Engine.ScrollBy(3000);
        Pump(list, 60);
        var d = list.Diagnostics;
        Assert.Null(list.Engine.Diagnostics);
        Assert.Equal(0, d.RingCount);
        Assert.Equal(0, d.OffsetWritesEffective);
        Assert.Equal(0, d.FlushFrameCalls);
        Assert.True(d.RealizeCalls > 0, "basic counters stay on when detailed is off");
        Assert.True(d.FrameCallbacks > 0);
        list.DetailedDiagnostics = true;
        Pump(list, 5);
        Assert.NotNull(list.Engine.Diagnostics);
        Assert.True(d.RingCount > 0);
        list.DetailedDiagnostics = false;
        Assert.Null(list.Engine.Diagnostics);
    }

    [Fact]
    public void Diagnostics_RealizeEarlyExit_WhenNoTemplateFactory()
    {
        var (_, list) = MakeDiagList(100, detailed: true, withFactory: false);
        var d = list.Diagnostics;
        Assert.True(d.RealizeEarlyExits > 0);
        Assert.Equal(0, d.RealizeExecuted);
        Assert.Equal(d.RealizeCalls, d.RealizeEarlyExits);
    }

    [Fact]
    public void Diagnostics_DraggingZeroDisplacementFrames()
    {
        var (_, list) = MakeDiagList(1000, detailed: true);
        var d = list.Diagnostics;
        long zeroBefore = d.DraggingZeroDisplacementFrames;
        list.Engine.BeginDrag();
        Pump(list, 5); // 按住静止：Dragging 零位移帧
        Assert.True(d.DraggingZeroDisplacementFrames >= zeroBefore + 5,
            $"zero={d.DraggingZeroDisplacementFrames} before={zeroBefore}");
        long zeroAfterHold = d.DraggingZeroDisplacementFrames;
        list.Engine.DragBy(50);
        Pump(list, 1);
        Assert.Equal(zeroAfterHold, d.DraggingZeroDisplacementFrames);
        list.Engine.EndDrag(0);
    }

    [Fact]
    public void Diagnostics_AttachDetachAndFrameRequestLifecycle_Recorded()
    {
        var (win, list) = MakeDiagList(100, detailed: true);
        var d = list.Diagnostics;
        Assert.True(d.AttachCount >= 1);
        win.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.True(d.DetachCount >= 1);
        long requestsBefore = d.FrameRequestCalls;
        list.NotifyHeightChanged("r0"); // 卸载状态请求帧：记录结局，不修复卡死
        Assert.True(d.FrameRequestCalls > requestsBefore);
        Assert.True(list.IsFrameQueued, "dropped/coalesced request leaves _frameQueued=true (recorded, not fixed)");
        win.Content = list;
        Dispatcher.UIThread.RunJobs();
        Assert.True(d.AttachCount >= 2);
        Pump(list, 3); // 手动泵帧清队列，验证记录器不阻断后续帧
        Assert.True(d.FrameCallbacks > 0);
    }

    /// 批次一无头实测：同一万行列表先预热长滚，再详细开/关交替分块计时
    /// （同实例消除建表/JIT 漂移），各 4 块取中位数。
    /// 结果写 /tmp/listkit-diagnostic-batch1-measurement.txt（无头环境，不冒充真机；
    /// RAF 间隔为 PumpFrame 注入的 dt，非 Android 呈现帧时间；Render/GPU 未测）。
    /// 注意：与其它测试类并行跑全套时计时受污染，官方对照数据以单独过滤运行为准。
    [Fact]
    public void DiagnosticsMeasurement_DetailedOnOffComparison_WritesReport()
    {
        var (win, list) = MakeDiagList(10_000, detailed: true);
        void ScrollSteps(int steps)
        {
            for (int step = 0; step < steps; step++)
            {
                list.Engine.ScrollBy(2000);
                for (int i = 0; i < 30; i++) { Dispatcher.UIThread.RunJobs(); list.PumpFrame(); }
            }
        }
        ScrollSteps(50); // 预热丢弃（JIT/首帧布局/池填充）
        var runs = new List<(bool Detailed, double Ms, string Summary, double Offset, int Ring)>();
        foreach (bool detailed in new[] { false, true, true, false, false, true, true, false })
        {
            list.DetailedDiagnostics = detailed;
            list.Diagnostics.ResetCounters(); // 摘要只含本块
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var sw = Stopwatch.StartNew();
            ScrollSteps(25);
            sw.Stop();
            runs.Add((detailed, sw.Elapsed.TotalMilliseconds, list.Diagnostics.SummaryText(),
                list.Engine.Offset, list.Diagnostics.RingCount));
            if (detailed) Assert.True(list.Diagnostics.RingCount > 0);
            else Assert.Equal(0, list.Diagnostics.RingCount);
        }
        Assert.True(list.Engine.Offset > 400_000, $"offset={list.Engine.Offset}");
        double Median(bool detailed)
        {
            var v = runs.Where(r => r.Detailed == detailed).Select(r => r.Ms).OrderBy(x => x).ToList();
            return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
        }
        double off = Median(false), on = Median(true);
        var lines = new List<string>
        {
            "ListKit diagnostic batch1 headless measurement",
            "workload: same 10000-row list, warmup 50 steps discarded, then alternating blocks 25x(ScrollBy(2000)+30 PumpFrame+RunJobs)=750 pumped frames/block, detailed on/off x4 each",
            "note: headless, PumpFrame dt=1/60 injected; raf interval NOT Android presentation frame time; render/gpu NOT MEASURED",
            "note: run filtered alone for official numbers; full-suite parallel run contaminates timing",
        };
        foreach (var r in runs)
            lines.Add($"block detailed={(r.Detailed ? "on" : "off")} ms={r.Ms:F1} offset={r.Offset:F0} ring={r.Ring}");
        lines.Add($"median detailed_off_ms={off:F1} detailed_on_ms={on:F1} delta_ms={on - off:F1} delta_pct={(on - off) / off * 100:F2}");
        lines.Add("--- last detailed-on block summary ---");
        lines.Add(runs.Last(r => r.Detailed).Summary);
        lines.Add("--- last detailed-off block summary ---");
        lines.Add(runs.Last(r => !r.Detailed).Summary);
        File.WriteAllText("/tmp/listkit-diagnostic-batch1-measurement.txt", string.Join("\n", lines));
        win.Close();
        Dispatcher.UIThread.RunJobs();
    }

}
