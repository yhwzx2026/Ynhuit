using System;
using System.Diagnostics;
using Avalonia.Threading;

namespace Ynhuit.Controls;

/// <summary>
/// 轻量逐帧补间：DispatcherTimer（约 60fps）把 from→to 按缓动写给回调。
/// 用于 Avalonia 12 里没有动画器的值（RenderTransform、自定义布局偏移），以及需要「按下 / 松开用不同时长和缓动」的场景。
/// 同一个实例再次 Start 会接着当前值继续，不会跳。
/// </summary>
public sealed class FrameAnimator
{
    // 2026-12-07：改挂 FrameClock（vsync 对齐），不再用 16ms DispatcherTimer。
    private bool _ticking;
    private readonly Action<TimeSpan> _onFrame;
    private readonly Stopwatch _clock = new();
    private double _from, _to;
    private TimeSpan _duration;
    private Func<double, double> _ease = Easing.SineOut;
    private Action<double>? _apply;
    private Action? _done;
    private bool _manual;
    private TimeSpan _manualElapsed;

    /// <summary>截图 / 测试用手动时钟：为 true 时不走 DispatcherTimer（无头下它基本不走），
    /// 所有运动中的补间只由 <see cref="AdvanceManual"/> 推进（定格任意时刻）。与 Spring.ManualClock 同款。</summary>
    public static bool ManualClock { get; set; }
    private static readonly System.Collections.Generic.List<FrameAnimator> Manual = new();

    /// <summary>手动时钟下把所有运动中的补间推进 seconds 秒（按 1/60s 帧步进）。</summary>
    public static void AdvanceManual(double seconds)
    {
        while (seconds > 1e-9)
        {
            var dt = Math.Min(1 / 60.0, seconds); seconds -= dt;
            foreach (var a in Manual.ToArray())
            {
                a._manualElapsed += TimeSpan.FromSeconds(dt);
                a.Step();
            }
        }
    }

    public FrameAnimator() => _onFrame = _ => Step();

    public bool IsRunning => _ticking || _manual;

    private void StartTicking() { if (_ticking) return; _ticking = true; FrameClock.Subscribe(_onFrame); }
    private void StopTicking() { if (!_ticking) return; _ticking = false; FrameClock.Unsubscribe(_onFrame); }
    /// <summary>最近一次写出的值。</summary>
    public double Value { get; private set; }

    public void Start(double from, double to, TimeSpan duration, Func<double, double> ease, Action<double> apply, Action? done = null)
    {
        _from = from; _to = to; _duration = duration; _ease = ease; _apply = apply; _done = done;
        _manual = ManualClock;
        _manualElapsed = TimeSpan.Zero;
        _clock.Restart();
        if (duration <= TimeSpan.Zero) { Finish(); return; }
        if (_manual)
        {
            if (!Manual.Contains(this)) Manual.Add(this);
            Step();
            return;
        }
        StartTicking();
        Step();
    }

    public void Stop()
    {
        StopTicking();
        _clock.Stop();
        _manual = false;
        Manual.Remove(this);
    }

    private void Step()
    {
        var elapsed = _manual ? _manualElapsed : _clock.Elapsed;
        var t = Math.Clamp(elapsed.TotalMilliseconds / Math.Max(1, _duration.TotalMilliseconds), 0, 1);
        Value = _from + (_to - _from) * _ease(t);
        _apply?.Invoke(Value);
        if (t >= 1) Finish();
    }

    private void Finish()
    {
        StopTicking();
        _manual = false;
        Manual.Remove(this);
        Value = _to;
        _apply?.Invoke(_to);
        var d = _done;
        _done = null;
        d?.Invoke();
    }

    /// <summary>常用缓动（t: 0..1）。</summary>
    public static class Easing
    {
        public static double SineOut(double t) => Math.Sin(t * Math.PI / 2);
        public static double SineInOut(double t) => -(Math.Cos(Math.PI * t) - 1) / 2;
        public static double CubicOut(double t) => 1 - Math.Pow(1 - t, 3);
        /// <summary>power3.inOut：页面 / Sheet 转场令牌（0.45–0.6s）用的缓动；搜索 morph 450ms 用它。</summary>
        public static double CubicInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }
}
