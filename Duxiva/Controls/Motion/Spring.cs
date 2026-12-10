using System;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;

namespace Duxiva.Controls.Motion;

/// <summary>弹簧参数预设（质量 1）。</summary>
public readonly record struct SpringConfig(double Stiffness, double Damping, double Mass = 1)
{
    /// <summary>干脆、几乎不过冲：按钮按下 / 抬起。</summary>
    public static SpringConfig Snappy => new(520, 38);
    /// <summary>明显回弹：dock 图标、点赞弹跳。</summary>
    public static SpringConfig Bouncy => new(380, 16);
    /// <summary>柔和：面板展开、玻璃形变。</summary>
    public static SpringConfig Gentle => new(170, 24);

    /// <summary>阻尼比 ζ = c / (2√(km))；&lt;1 过冲。</summary>
    public double DampingRatio => Damping / (2 * Math.Sqrt(Stiffness * Mass));
}

/// <summary>
/// 阻尼弹簧积分器：每帧通过 TopLevel.RequestAnimationFrame 推进，把值写进一个 double StyledProperty
/// （Avalonia 12 的 RenderTransform 没有动画器，所以动画自定义 double 属性，再在属性回调里改变换）。
/// 半隐式欧拉 + 固定 1/240s 子步，帧间隔钳制到 1/20s；可在运动中改目标（保留速度，手势连续）。
/// 未挂到可视树时直接跳到目标值。
/// </summary>
public sealed class Spring
{
    private readonly Visual _target;
    private readonly StyledProperty<double> _property;
    private TimeSpan? _last;
    private bool _running;

    public Spring(Visual target, StyledProperty<double> property, SpringConfig? config = null)
    {
        _target = target; _property = property;
        Config = config ?? SpringConfig.Bouncy;
        Value = target.GetValue(property);
        Target = Value;
    }

    public SpringConfig Config { get; set; }
    public double Value { get; private set; }
    public double Velocity { get; set; }
    public double Target { get; private set; }
    public bool IsRunning => _running;

    /// <summary>静止判定阈值（值与速度）。</summary>
    public double RestDelta { get; set; } = 0.0005;
    public double RestVelocity { get; set; } = 0.005;

    /// <summary>到达静止时触发（每次 AnimateTo 一次）。</summary>
    public event Action? Settled;

    /// <summary>截图 / 测试用手动时钟：为 true 时不请求帧，所有运动中的弹簧只由 <see cref="AdvanceManual"/> 推进（定格任意时刻）。</summary>
    public static bool ManualClock { get; set; }
    private static readonly System.Collections.Generic.List<Spring> Manual = new();

    /// <summary>手动时钟下把所有运动中的弹簧推进 dt 秒（按 1/60s 帧步进，写回属性）。</summary>
    public static void AdvanceManual(double seconds)
    {
        while (seconds > 1e-9)
        {
            var dt = Math.Min(1 / 60.0, seconds); seconds -= dt;
            foreach (var sp in Manual.ToArray()) sp.Tick(dt);
        }
    }

    public void AnimateTo(double target, double? initialVelocity = null)
    {
        Target = target;
        if (initialVelocity is { } v) Velocity = v;
        Value = _target.GetValue(_property);
        if (TopLevel.GetTopLevel(_target) is not { } top) { Snap(target); return; }
        if (ManualClock) { _running = true; if (!Manual.Contains(this)) Manual.Add(this); return; }
        if (_running) return;
        _running = true; _last = null;
        top.RequestAnimationFrame(OnFrame);
    }

    /// <summary>立即跳到某值并停止。</summary>
    public void Snap(double value)
    {
        _running = false; Velocity = 0; Value = value; Target = value;
        _target.SetValue(_property, value);
    }

    public void Stop() => _running = false;

    private void Tick(double dt)
    {
        if (!_running) { Manual.Remove(this); return; }
        Step(dt);
        _target.SetValue(_property, Value);
        if (Math.Abs(Value - Target) < RestDelta && Math.Abs(Velocity) < RestVelocity)
        {
            _running = false; Value = Target; Velocity = 0; Manual.Remove(this);
            _target.SetValue(_property, Value);
            Settled?.Invoke();
        }
    }

    private void OnFrame(TimeSpan now)
    {
        if (!_running) return;
        if (ManualClock) { if (!Manual.Contains(this)) Manual.Add(this); return; }
        var dt = _last is { } l ? (now - l).TotalSeconds : 1 / 60.0;
        _last = now;
        dt = Math.Clamp(dt, 0, 1 / 20.0);
        Step(dt);
        _target.SetValue(_property, Value);
        if (Math.Abs(Value - Target) < RestDelta && Math.Abs(Velocity) < RestVelocity)
        {
            _running = false; Value = Target; Velocity = 0;
            _target.SetValue(_property, Value);
            Settled?.Invoke();
            return;
        }
        if (TopLevel.GetTopLevel(_target) is { } top) top.RequestAnimationFrame(OnFrame);
        else Snap(Target);
    }

    /// <summary>推进 dt 秒（也可脱离 UI 用于测试 / 预计算曲线）。</summary>
    public void Step(double dt)
    {
        const double h = 1 / 240.0;
        var k = Config.Stiffness; var c = Config.Damping; var m = Math.Max(1e-4, Config.Mass);
        while (dt > 1e-9)
        {
            var s = Math.Min(h, dt);
            var a = (-k * (Value - Target) - c * Velocity) / m;
            Velocity += a * s;
            Value += Velocity * s;
            dt -= s;
        }
    }

    /// <summary>预计算一条弹簧曲线（0→1），用于关键帧 / 校验时长。</summary>
    public static double[] Sample(SpringConfig cfg, int frames, double fps = 60)
    {
        var v = 0.0; var x = 0.0; var r = new double[frames];
        for (var i = 0; i < frames; i++)
        {
            for (var j = 0; j < 4; j++)
            {
                var s = 1 / (fps * 4);
                var a = (-cfg.Stiffness * (x - 1) - cfg.Damping * v) / cfg.Mass;
                v += a * s; x += v * s;
            }
            r[i] = x;
        }
        return r;
    }
}

/// <summary>回弹缓动（BackOut）：越过终点 Amount 后回落。可直接用于 Avalonia Animation 的 Easing。</summary>
public sealed class OvershootEasing : Easing
{
    /// <summary>过冲强度（1.70158 ≈ 10% 过冲）。</summary>
    public double Amount { get; set; } = 1.70158;

    public override double Ease(double t) => BackOut(t, Amount);

    public static double BackOut(double t, double s = 1.70158)
    {
        t = Math.Clamp(t, 0, 1) - 1;
        return 1 + (s + 1) * t * t * t + s * t * t;
    }
}

/// <summary>常用动效曲线。</summary>
public static class MotionCurves
{
    /// <summary>
    /// 「顶」按钮缩放曲线：1 → 0.8（按下）→ 1.2（回弹）→ 1，t∈[0,1]。
    /// 0–25% 缩到 0.8（ease-in），25–60% 弹到 1.2（ease-out），60–100% 回 1（ease-out）。
    /// </summary>
    public static double PopScale(double t)
    {
        t = Math.Clamp(t, 0, 1);
        if (t < 0.25) { var u = t / 0.25; return 1 - 0.2 * u * u; }
        if (t < 0.6) { var u = (t - 0.25) / 0.35; var e = 1 - (1 - u) * (1 - u) * (1 - u); return 0.8 + 0.4 * e; }
        { var u = (t - 0.6) / 0.4; var e = 1 - (1 - u) * (1 - u) * (1 - u); return 1.2 - 0.2 * e; }
    }
}
