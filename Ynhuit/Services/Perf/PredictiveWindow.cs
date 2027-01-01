using System;
using System.Collections.Generic;

namespace Ynhuit.Services.Perf;

/// <summary>滚动方向。Offset 增大（内容上移、向后翻）为 Forward。</summary>
public enum ScrollDirection
{
    None,
    Forward,
    Backward,
}

/// <summary>一次窗口计算的结果（像素空间）。窗口 = 应物化/预取的区间，
/// 已按内容边界夹紧；可见区与落点区都包含在内（快甩瞬态除外，见类注释）。</summary>
public readonly record struct WindowSnapshot(
    double OffsetPx,
    double VelocityPxPerSec,
    double LandingOffsetPx,
    ScrollDirection Direction,
    bool IsFastFling,
    bool DirectionReversed,
    double WindowStartPx,
    double WindowEndPx,
    double AheadPx,
    double BehindPx,
    double SettleMs);

/// <summary>
/// 预测窗口（机制独立实现）：由当前 offset + 速度预测摩擦落点，
/// 据此给出前后不对称的物化/预取窗口。
///
/// 摩擦模型：指数衰减 v(t)=v₀·e^(−kt)，落点距离 = v₀/k，
/// 停稳时间（速度降到阈值）= ln(v₀/v阈)/k。k 可调，默认贴近移动端惯性手感。
///
/// 窗口策略：
/// - 慢速/静止：可见区前后各留基础边距（方向侧略多）。
/// - 滑动中：前方边距随速度线性放大（速度 × 前瞻时间），后方收窄但不为零
///   （回滚一小步不该白屏）。
/// - 快甩瞬态（速度超阈值或预测行程超数个视口）：途经区不物化——窗口
///   只覆盖落点附近一屏多，中间整段跳过；速度降回阈值下自动恢复常规窗口。
/// - 方向反转：带迟滞判定（反向速度须超阈值），反转当帧前后边距立即互换，
///   并在快照里标记 DirectionReversed，调用方据此撤回旧方向预取。
///
/// 纯计算、无 UI 依赖；时间由调用方注入（单调毫秒），可确定性单测。
/// 非线程安全：预期只在 UI 线程的滚动事件里调用。
/// </summary>
public sealed class PredictiveWindow
{
    private readonly double _frictionK;          // 1/s
    private readonly double _fastFlingVelocity;  // px/s
    private readonly double _fastFlingViewports; // 预测行程/视口数
    private readonly double _lookaheadSec;       // 前方边距 = 速度 × 此值
    private readonly double _baseMarginViewports;
    private readonly double _reversalVelocity;   // px/s，反转判定迟滞阈值
    private readonly double _settleVelocity;     // px/s，视为停稳

    private double _lastOffsetPx;
    private double _lastMs = double.NaN;
    private double _velocityEma;
    private ScrollDirection _direction = ScrollDirection.None;

    public PredictiveWindow(
        double frictionK = 2.2,
        double fastFlingVelocityPxPerSec = 2600,
        double fastFlingViewports = 3.0,
        double lookaheadSec = 0.35,
        double baseMarginViewports = 0.6,
        double reversalVelocityPxPerSec = 300,
        double settleVelocityPxPerSec = 40)
    {
        _frictionK = Math.Max(0.1, frictionK);
        _fastFlingVelocity = Math.Max(1, fastFlingVelocityPxPerSec);
        _fastFlingViewports = Math.Max(0.5, fastFlingViewports);
        _lookaheadSec = Math.Max(0, lookaheadSec);
        _baseMarginViewports = Math.Max(0, baseMarginViewports);
        _reversalVelocity = Math.Max(1, reversalVelocityPxPerSec);
        _settleVelocity = Math.Max(1, settleVelocityPxPerSec);
    }

    /// <summary>累计方向反转次数（诊断用）。</summary>
    public int ReversalCount { get; private set; }

    /// <summary>当前已确认方向（迟滞后）。</summary>
    public ScrollDirection Direction => _direction;

    /// <summary>指数摩擦下的落点 offset（未夹紧到内容边界）。</summary>
    public double LandingOffset(double offsetPx, double velocityPxPerSec)
        => offsetPx + velocityPxPerSec / _frictionK;

    /// <summary>速度衰减到停稳阈值还需多少毫秒。</summary>
    public double SettleMs(double velocityPxPerSec)
    {
        var v = Math.Abs(velocityPxPerSec);
        return v <= _settleVelocity ? 0 : Math.Log(v / _settleVelocity) / _frictionK * 1000.0;
    }

    /// <summary>t 秒后的预测 offset（指数摩擦积分）。</summary>
    public double OffsetAt(double offsetPx, double velocityPxPerSec, double afterSec)
        => offsetPx + velocityPxPerSec / _frictionK * (1 - Math.Exp(-_frictionK * Math.Max(0, afterSec)));

    /// <summary>用显式速度更新（滚动控件能给出速度时走这条）。</summary>
    /// <param name="contentLengthPx">内容总长；≤0 表示未知，不夹紧上界。</param>
    public WindowSnapshot Update(double offsetPx, double velocityPxPerSec,
        double viewportPx, double contentLengthPx, double nowMs)
    {
        _lastOffsetPx = offsetPx;
        _lastMs = nowMs;
        _velocityEma = velocityPxPerSec;
        return Compute(offsetPx, velocityPxPerSec, viewportPx, contentLengthPx);
    }

    /// <summary>只有 offset 时用相邻采样差分 + EMA 估速度。采样间隔异常
    /// （≤0 或 &gt;250ms，如切后台回来）时速度归零，不拿陈旧差分预测。</summary>
    public WindowSnapshot UpdateFromOffset(double offsetPx,
        double viewportPx, double contentLengthPx, double nowMs)
    {
        var velocity = 0.0;
        if (!double.IsNaN(_lastMs))
        {
            var dtMs = nowMs - _lastMs;
            if (dtMs > 0 && dtMs <= 250)
            {
                var instant = (offsetPx - _lastOffsetPx) / dtMs * 1000.0;
                _velocityEma += 0.5 * (instant - _velocityEma);
                velocity = _velocityEma;
            }
            else
            {
                _velocityEma = 0;
            }
        }
        _lastOffsetPx = offsetPx;
        _lastMs = nowMs;
        return Compute(offsetPx, velocity, viewportPx, contentLengthPx);
    }

    /// <summary>重置状态（换列表/跳回顶部时调用，避免旧速度污染新窗口）。</summary>
    public void Reset()
    {
        _lastMs = double.NaN;
        _velocityEma = 0;
        _direction = ScrollDirection.None;
        ReversalCount = 0;
    }

    /// <summary>把像素窗口映射到等高条目的下标区间 [Start, End]（含端点）。
    /// 窗口为空或条目数为 0 时返回 (-1, -1)。</summary>
    public static (int Start, int End) IndexRangeUniform(
        WindowSnapshot window, double itemHeightPx, int itemCount)
    {
        if (itemHeightPx <= 0 || itemCount <= 0 || window.WindowEndPx <= window.WindowStartPx)
            return (-1, -1);
        var start = Math.Clamp((int)Math.Floor(window.WindowStartPx / itemHeightPx), 0, itemCount - 1);
        var end = Math.Clamp((int)Math.Ceiling(window.WindowEndPx / itemHeightPx) - 1, start, itemCount - 1);
        return (start, end);
    }

    /// <summary>把像素窗口映射到不等高条目的下标区间：prefixOffsetsPx[i] 是
    /// 第 i 条的起始 offset，长度 = 条目数（或条目数+1，末位为总长亦可）。
    /// 二分查找，O(log n)。</summary>
    public static (int Start, int End) IndexRange(
        WindowSnapshot window, IReadOnlyList<double> prefixOffsetsPx)
    {
        ArgumentNullException.ThrowIfNull(prefixOffsetsPx);
        var n = prefixOffsetsPx.Count;
        if (n == 0 || window.WindowEndPx <= window.WindowStartPx) return (-1, -1);
        // Start = 最后一个起始 offset ≤ 窗口起点的条目
        var start = UpperBound(prefixOffsetsPx, window.WindowStartPx) - 1;
        // End = 最后一个起始 offset < 窗口终点的条目
        var end = LowerBound(prefixOffsetsPx, window.WindowEndPx) - 1;
        start = Math.Clamp(start, 0, n - 1);
        end = Math.Clamp(end, start, n - 1);
        return (start, end);
    }

    private WindowSnapshot Compute(double offsetPx, double velocityPxPerSec,
        double viewportPx, double contentLengthPx)
    {
        viewportPx = Math.Max(1, viewportPx);
        var maxOffset = contentLengthPx > 0 ? Math.Max(0, contentLengthPx - viewportPx) : double.PositiveInfinity;
        var landing = Math.Clamp(LandingOffset(offsetPx, velocityPxPerSec), 0, maxOffset);
        var travelPx = Math.Abs(landing - offsetPx);
        var speed = Math.Abs(velocityPxPerSec);

        // 方向判定带迟滞：反向速度超阈值才算反转，微抖不翻边距
        var reversed = false;
        var instant = velocityPxPerSec > _reversalVelocity ? ScrollDirection.Forward
            : velocityPxPerSec < -_reversalVelocity ? ScrollDirection.Backward
            : ScrollDirection.None;
        if (instant != ScrollDirection.None)
        {
            if (_direction != ScrollDirection.None && instant != _direction)
            {
                reversed = true;
                ReversalCount++;
            }
            _direction = instant;
        }
        var direction = _direction;

        var fastFling = speed >= _fastFlingVelocity
            || travelPx >= _fastFlingViewports * viewportPx;

        double start, end, ahead, behind;
        if (fastFling)
        {
            // 瞬态：只覆盖落点附近，途经区整段跳过不物化
            var margin = _baseMarginViewports * viewportPx;
            start = landing - margin;
            end = landing + viewportPx + margin;
            ahead = direction == ScrollDirection.Backward ? margin : viewportPx + margin;
            behind = direction == ScrollDirection.Backward ? viewportPx + margin : margin;
        }
        else
        {
            var baseMargin = _baseMarginViewports * viewportPx;
            var lead = Math.Min(speed * _lookaheadSec, 2.0 * viewportPx);
            // 前方 = 基础边距 + 速度前瞻（且至少覆盖到落点可见区），后方 = 基础边距的一半
            var forwardMargin = Math.Max(baseMargin + lead, travelPx);
            var backwardMargin = baseMargin * 0.5;
            if (direction == ScrollDirection.Backward)
            {
                ahead = backwardMargin;
                behind = forwardMargin;
            }
            else
            {
                ahead = forwardMargin;
                behind = backwardMargin;
            }
            start = offsetPx - behind;
            end = offsetPx + viewportPx + ahead;
        }

        start = Math.Max(0, start);
        if (contentLengthPx > 0) end = Math.Min(contentLengthPx, end);
        if (end < start) end = start;

        return new WindowSnapshot(
            OffsetPx: offsetPx,
            VelocityPxPerSec: velocityPxPerSec,
            LandingOffsetPx: landing,
            Direction: direction,
            IsFastFling: fastFling,
            DirectionReversed: reversed,
            WindowStartPx: start,
            WindowEndPx: end,
            AheadPx: ahead,
            BehindPx: behind,
            SettleMs: SettleMs(velocityPxPerSec));
    }

    // 第一个 > value 的下标
    private static int UpperBound(IReadOnlyList<double> a, double value)
    {
        int lo = 0, hi = a.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (a[mid] <= value) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    // 第一个 >= value 的下标
    private static int LowerBound(IReadOnlyList<double> a, double value)
    {
        int lo = 0, hi = a.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (a[mid] < value) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
}
