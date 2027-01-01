using System;
using System.Collections.Generic;
using Avalonia.Threading;

namespace Ynhuit.Services;

/// <summary>
/// 滚动闸门（Telegram 动画闸门机制的独立实现）：信息流拖动/惯性期间，
/// 会改卡片高度的非紧急 UI 工作（全文回填应用、引用/文档卡回填、嵌入元数据
/// 解析、缓冲物化）一律排队，滚动停稳后才分片执行——滚动中禁止改高度，
/// 不与滑动帧抢 UI 线程、不触发整列重排+锚定补偿。
/// 2026-12-24 去掉 2.5s 看门狗：此前连续滑动超 2.5s 就强制执行，
/// 长甩时回填照样在滚动帧里改高（诊断核实）。现在只等停稳；
/// 同一 key 只保留最新一份（回收换绑不堆积），停稳后每 40ms 按 2.2ms
/// 预算切片排空，最坏帧有上界。
/// </summary>
public static class ScrollGate
{
    private static readonly TimeSpan IdleAfter = TimeSpan.FromMilliseconds(180);
    private static DateTime _lastActivity = DateTime.MinValue;
    private static readonly Dictionary<string, Action> Queue = new();
    private static readonly List<string> Order = new();
    private static DispatcherTimer? _timer;

    public static bool IsActive => DateTime.UtcNow - _lastActivity < IdleAfter;

    /// <summary>FeedScroll 在按下/Offset 变化时调用（UI 线程）。</summary>
    public static void NotifyActivity() => _lastActivity = DateTime.UtcNow;

    /// <summary>滚动中则延后到停稳分片执行；没在滚动立即执行。可任意线程调用，
    /// 非 UI 线程自动切回 UI 线程入队/执行（异步回填完成处直接调）。</summary>
    public static void PostWhenIdle(string key, Action action)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => PostWhenIdle(key, action), DispatcherPriority.Background);
            return;
        }
        if (!IsActive && Queue.Count == 0) { action(); return; }
        if (!Queue.ContainsKey(key)) Order.Add(key);
        Queue[key] = action;
        EnsureTimer();
    }

    private static void EnsureTimer()
    {
        _timer ??= new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(40),
        };
        if (_timer.IsEnabled) return;
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        if (Queue.Count == 0) { _timer?.Stop(); return; }
        if (IsActive) return;   // 还在滚：禁改高，继续等停稳（无看门狗强制）
        // UI 提交切片：每轮硬预算 2.2ms，超时顺延下一轮；至少跑一个防饿死。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var flushed = 0;
        while (Order.Count > 0 && (flushed == 0 || sw.Elapsed.TotalMilliseconds < 2.2))
        {
            var key = Order[0];
            Order.RemoveAt(0);
            if (!Queue.TryGetValue(key, out var action)) continue;
            Queue.Remove(key);
            flushed++;
            try { using var _probe = Ynhuit.Services.Perf.StallProbe.Enter("gate." + key.Split(':')[0]); action(); } catch { /* 延后工作失败不拖死闸门 */ }
            if (IsActive) break;   // 执行中用户又开始滚：剩下的继续等
        }
        if (Queue.Count == 0) _timer?.Stop();
    }
}
