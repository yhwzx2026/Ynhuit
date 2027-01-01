using System;

namespace Ynhuit.Services.Perf;

/// <summary>
/// 调度器接线（最大利用率算法第 3/4 步）：FeedScroll 滚动事件喂预测窗口，
/// 快甩/反转时撤旧方向预取任务；帧时喂 AIMD，设置变化时调解码并发。
/// 纯机制独立实现。UI 线程调用。
/// </summary>
public static class FeedPerf
{
    public static FrameScheduler Scheduler { get; } = new();
    public static PredictiveWindow Window { get; } = new();
    public static AdaptiveController Adaptive { get; } = new(startDecodeWidthPx: 720);

    public static WindowSnapshot Current { get; private set; }
    private static long NowMs => Environment.TickCount64;

    static FeedPerf()
    {
        Adaptive.SettingsChanged += s =>
        {
            if (Images.ImageLoader.Current is Images.ImageLoader loader)
                loader.SetDecodeConcurrency(s.DecodeConcurrency);
        };
    }

    public static void OnScroll(double offset, double velocity, double viewport, double contentLength)
    {
        Current = Window.Update(offset, velocity, viewport, contentLength, NowMs);
        if (Current.DirectionReversed || Current.IsFastFling)
        {
            // 方向反转/快甩：旧方向与瞬态区预取整批撤回，算力留给落点区
            Scheduler.WithdrawLane(FrameLane.Prefetch);
            Scheduler.DropStale(NowMs, graceMs: 0);
        }
    }

    public static void OnFrame(double frameMs) => Adaptive.OnFrame(frameMs, NowMs);

    /// <summary>预取任务准入：价值密度门槛，快甩瞬态区不准入。</summary>
    public static bool AdmitPrefetch(string key, double deadlineMsFromNow, double costMs, double value)
    {
        if (Current.IsFastFling && value < 1) return false;
        var result = Scheduler.Enqueue(
            new FrameTask(key, FrameLane.Prefetch, NowMs + deadlineMsFromNow, costMs, value,
                Scheduler.CurrentGeneration, "prefetch"), NowMs);
        return result is AdmissionResult.Admitted or AdmissionResult.ReplacedExisting
            or AdmissionResult.EvictedLowerValue;
    }
}
