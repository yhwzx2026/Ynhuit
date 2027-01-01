using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Xunit;
using Ynhuit.ListKit.Avalonia;

namespace Ynhuit.ListKit.Tests;

/// 阶段二性能记录采集（无头环境，约束5：注明环境，不冒充真机）。
public class Stage2PerfTests
{
    [Fact]
    public void Perf_TenThousandRows_LongScroll()
    {
        try
        {
            AppBuilder.Configure<Application>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        }
        catch { /* 已初始化 */ }
        var list = new VirtualListControl
        {
            TemplateFactory = _ => new Border { Child = new TextBlock() },
            BindRow = (slot, row) =>
            {
                var b = (Border)slot.Control;
                ((TextBlock)b.Child!).Text = row.Key.Value;
                b.Height = 60 + (Math.Abs(row.Key.Value.GetHashCode()) % 5) * 30;
            },
        };
        var win = new Window { Width = 400, Height = 800, Content = list };
        win.Show();
        var sw = Stopwatch.StartNew();
        list.SubmitSnapshot(Enumerable.Range(0, 10_000).Select(i => new RowSnapshot($"r{i}", 1, i % 3)).ToList());
        for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); list.PumpFrame(); }
        double submitMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        int frames = 0;
        for (int step = 0; step < 100; step++)
        {
            list.Engine.ScrollBy(4000);
            for (int i = 0; i < 30; i++) { Dispatcher.UIThread.RunJobs(); list.PumpFrame(); frames++; }
        }
        double scrollMs = sw.Elapsed.TotalMilliseconds;
        var times = list.FrameTimesMs.OrderBy(t => t).ToList();
        double avg = times.Average();
        double p95 = times[(int)(times.Count * 0.95)];
        string report = string.Join("\n",
            $"submit10000_ms={submitMs:F1}",
            $"longScroll_frames={frames} total_ms={scrollMs:F1} offset={list.Engine.Offset:F0}",
            $"frame_avg_ms={avg:F3} frame_p95_ms={p95:F3} frame_max_ms={times[^1]:F3}",
            $"measure_count={list.MeasureBridge.MeasureCount} deduped={list.MeasureBridge.DedupedCount} reported={list.MeasureBridge.ReportedCount}",
            $"arrange_count={list.ArrangeCount} tick_count={list.TickCount}",
            $"created={list.Pool.CreatedCount} recycled={list.Pool.RecycledCount} released={list.Pool.ReleasedCount} pooled={list.Pool.PooledCount} realized={list.RealizedCount}");
        File.WriteAllText("/tmp/listkit-stage2-perf.txt", report);
        Assert.True(list.Engine.Offset > 200_000);
    }
}
