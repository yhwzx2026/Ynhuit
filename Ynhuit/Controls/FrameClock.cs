using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Ynhuit.Controls;

/// <summary>
/// 跟屏幕刷新对齐的帧时钟（2026-12-07）。以前 FrameAnimator / Spinner / PostSkeleton 各自用 16ms 的 DispatcherTimer：
/// 定时器不跟 vsync 走，60Hz 下每隔几帧就有一帧被跳过或重复（动效看起来一顿一顿），
/// 90/120Hz 屏上还被锁死在约 60 次/秒；UI 线程一忙，计时器又会积压后成串触发。
/// 现在统一挂在 TopLevel.RequestAnimationFrame 上：每个渲染帧回调一次，所有订阅者共用一次请求。
/// 拿不到 TopLevel（还没挂到窗口上）时退回 16ms DispatcherTimer。
/// </summary>
public static class FrameClock
{
    private static TopLevel? _top;
    private static readonly List<Action<TimeSpan>> Subs = new();
    private static bool _requested;
    private static readonly DispatcherTimer Fallback = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    // 连续失败计数：Fire 里一次异常不再直接退订（见 Fire 注释）。
    private static readonly Dictionary<Action<TimeSpan>, int> Failures = new();
    // 看门狗：RequestAnimationFrame 丢帧自愈（2026-12-08：FrameClock 死掉后 Spinner 不转、FrameAnimator 补间不动。探针 pull-freeze 实测：
    // 静止 300ms 只有 1 次 tick、requested 卡 true）。
    // 实现：常驻 100ms 计时器（有订阅者时才跑），每跳检查一次：帧已请求、且超过 100ms
    // 没回调，就当这帧丢了，先 Fire 一次（订阅者按时间推进、不饿死），再重请求下一帧。
    // 必须是惰性创建（首次 Subscribe 时在 UI 线程上建）：静态初始化时创建的
    // DispatcherTimer，Start 后 IsEnabled 仍是 false（探针实测）；RunOnce 在无头空闲时
    // 也不触发。常驻计时器在无头空闲时仍能跳（探针的 wd 计时器实测）。
    private static DispatcherTimer? _watchdog;
    private static TimeSpan _lastFireAt;

    static FrameClock()
    {
        Fallback.Tick += (_, _) => Fire(Clock.Elapsed);
    }

    private static void EnsureWatchdog()
    {
        if (_watchdog is not null) return;
        var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };
        t.Tick += (_, _) => WatchdogCheck();
        _watchdog = t;
        t.Start();
    }

    /// <summary>看门狗检查（测试用反射直调，见探针 pull-freeze）：帧丢了就推进一次并重请求。</summary>
    private static void WatchdogCheck()
    {
        if (Subs.Count == 0) { _watchdog?.Stop(); return; }
        if (!_requested) return;
        if (Clock.Elapsed - _lastFireAt <= TimeSpan.FromMilliseconds(100)) return;
        // 请求的帧丢了：先把订阅者推进一次，再重请求
        _requested = false;
        Fire(Clock.Elapsed);
        Kick();
    }

    /// <summary>MainView 挂到窗口时设置。</summary>
    public static void Attach(TopLevel? top)
    {
        _top = top;
        _requested = false;
        Kick();
    }

    public static void Subscribe(Action<TimeSpan> onFrame)
    {
        if (!Subs.Contains(onFrame)) Subs.Add(onFrame);
        EnsureWatchdog();
        Kick();
    }

    public static void Unsubscribe(Action<TimeSpan> onFrame)
    {
        Subs.Remove(onFrame);
        Failures.Remove(onFrame);
        if (Subs.Count == 0) { Fallback.Stop(); _watchdog?.Stop(); }
    }

    private static void Kick()
    {
        if (Subs.Count == 0) return;
        EnsureWatchdog();
        if (_top is { } top)
        {
            Fallback.Stop();
            if (_requested) return;
            _requested = true;
            top.RequestAnimationFrame(OnFrame);
        }
        else if (!Fallback.IsEnabled) Fallback.Start();
    }

    private static void OnFrame(TimeSpan _)
    {
        _requested = false;
        Fire(Clock.Elapsed);
        Kick();
    }

    private static void Fire(TimeSpan now)
    {
        _lastFireAt = now;
        if (Subs.Count == 0) { Fallback.Stop(); return; }
        foreach (var s in Subs.ToArray())
        {
            try { s(now); Failures[s] = 0; }
            // 一次异常就退订会把订阅者永久冻住（Spinner/FrameAnimator 的 _ticking
            // 还留在 true，UpdateTimer/StartTicking 不会再给它重订；且异常可能只是
            // detach 瞬间的竞态）。连续 3 帧都抛才退订——持续坏掉的才摘掉。
            catch (Exception) { if (Failures.TryGetValue(s, out var n) && n + 1 >= 3) Unsubscribe(s); else Failures[s] = (Failures.TryGetValue(s, out var m) ? m : 0) + 1; }
        }
    }
}
