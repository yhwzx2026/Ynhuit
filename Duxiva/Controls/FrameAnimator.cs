using System;
using System.Diagnostics;
using Avalonia.Threading;

namespace Duxiva.Controls;

/// <summary>
/// 轻量逐帧补间：DispatcherTimer（约 60fps）把 from→to 按缓动写给回调。
/// 用于 Avalonia 12 里没有动画器的值（RenderTransform、自定义布局偏移），以及需要「按下 / 松开用不同时长和缓动」的场景。
/// 同一个实例再次 Start 会接着当前值继续，不会跳。
/// </summary>
public sealed class FrameAnimator
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private double _from, _to;
    private TimeSpan _duration;
    private Func<double, double> _ease = Easing.SineOut;
    private Action<double>? _apply;
    private Action? _done;

    public FrameAnimator() => _timer.Tick += (_, _) => Step();

    public bool IsRunning => _timer.IsEnabled;
    /// <summary>最近一次写出的值。</summary>
    public double Value { get; private set; }

    public void Start(double from, double to, TimeSpan duration, Func<double, double> ease, Action<double> apply, Action? done = null)
    {
        _from = from; _to = to; _duration = duration; _ease = ease; _apply = apply; _done = done;
        _clock.Restart();
        if (duration <= TimeSpan.Zero) { Finish(); return; }
        _timer.Start();
        Step();
    }

    public void Stop()
    {
        _timer.Stop();
        _clock.Stop();
    }

    private void Step()
    {
        var t = Math.Clamp(_clock.Elapsed.TotalMilliseconds / Math.Max(1, _duration.TotalMilliseconds), 0, 1);
        Value = _from + (_to - _from) * _ease(t);
        _apply?.Invoke(Value);
        if (t >= 1) Finish();
    }

    private void Finish()
    {
        _timer.Stop();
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
    }
}
