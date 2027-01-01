using System;

namespace Ynhuit.Services.Perf;

/// <summary>热状态（平台热等级的粗粒度映射，调用方负责翻译系统信号）。</summary>
public enum ThermalLevel
{
    Nominal,
    Fair,
    Serious,
    Critical,
}

/// <summary>当前生效档位：AIMD 状态与热上限取小后的结果，调用方直接照此执行。</summary>
public readonly record struct AdaptiveSettings(
    int PrefetchWindowItems,
    int DecodeConcurrency,
    int DecodeWidthPx,
    bool PrefetchEnabled,
    ThermalLevel Thermal);

/// <summary>
/// 自适应控制器（机制独立实现）：AIMD 调节预取窗口 / 解码并发 / 解码宽，
/// 热状态在此之上再压一层上限（降档不销毁 AIMD 状态，凉下来自动恢复）。
///
/// AIMD：拥塞（帧时超预算占比过高，或调度器报截止未达）时乘性收缩——
/// 窗口 ×β、并发按比例降、解码宽下梯一档；持续顺畅时加性恢复——
/// 窗口每评估周期 +α，并发/解码宽攒够顺畅周期数才升一档（升得慢、降得快，
/// 避免在临界点来回震荡）。乘性收缩带冷却：一个拥塞纪元只收缩一次，
/// 冷却期内不回升。
///
/// 热降档：Fair 起逐级封顶并发/解码宽/窗口比例，Critical 关预取、
/// 并发压到 1。热上限只作用于生效值，AIMD 内部状态照常演进。
///
/// 纯计算、无平台依赖；时间由调用方注入（单调毫秒），可确定性单测。
/// 非线程安全：预期只在 UI 线程喂帧时/热信号。
/// </summary>
public sealed class AdaptiveController
{
    /// <summary>解码宽梯子（像素），升降档沿此梯走，不取任意值。</summary>
    public static readonly int[] DecodeWidthLadder = { 360, 540, 720, 1080, 1440 };

    private readonly double _frameBudgetMs;
    private readonly double _evalIntervalMs;
    private readonly double _cooldownMs;
    private readonly double _beta;            // 乘性收缩因子
    private readonly double _alphaItems;      // 加性恢复：每顺畅周期窗口 +α 条
    private readonly int _goodCyclesToStepUp; // 并发/宽度升一档需攒的顺畅周期
    private readonly int _minWindowItems;
    private readonly int _maxWindowItems;
    private readonly int _maxConcurrency;

    // AIMD 内部状态（未叠加热上限）
    private double _windowItems;
    private int _concurrency;
    private int _widthIndex;
    private ThermalLevel _thermal = ThermalLevel.Nominal;

    // 评估窗口统计
    private double _evalStartMs = double.NaN;
    private int _framesInWindow;
    private int _jankInWindow;
    private double _cooldownUntilMs = double.NegativeInfinity;
    private int _goodStreak;

    private AdaptiveSettings _current;

    public AdaptiveController(
        double frameBudgetMs = 11.1,       // 90Hz 帧长；60Hz 设备传 16.7
        double evalIntervalMs = 500,
        double cooldownMs = 1500,
        double beta = 0.7,
        double alphaItems = 2,
        int goodCyclesToStepUp = 4,
        int startWindowItems = 24,
        int minWindowItems = 8,
        int maxWindowItems = 60,
        int startConcurrency = 2,
        int maxConcurrency = 4,
        int startDecodeWidthPx = 1080)
    {
        _frameBudgetMs = Math.Max(1, frameBudgetMs);
        _evalIntervalMs = Math.Max(50, evalIntervalMs);
        _cooldownMs = Math.Max(0, cooldownMs);
        _beta = Math.Clamp(beta, 0.1, 0.95);
        _alphaItems = Math.Max(0.1, alphaItems);
        _goodCyclesToStepUp = Math.Max(1, goodCyclesToStepUp);
        _minWindowItems = Math.Max(1, minWindowItems);
        _maxWindowItems = Math.Max(_minWindowItems, maxWindowItems);
        _maxConcurrency = Math.Max(1, maxConcurrency);
        _windowItems = Math.Clamp(startWindowItems, _minWindowItems, _maxWindowItems);
        _concurrency = Math.Clamp(startConcurrency, 1, _maxConcurrency);
        _widthIndex = NearestWidthIndex(startDecodeWidthPx);
        _current = Effective();
    }

    /// <summary>当前生效档位。</summary>
    public AdaptiveSettings Current => _current;

    /// <summary>生效档位变化时触发（AIMD 调整或热降档/恢复）。</summary>
    public event Action<AdaptiveSettings>? SettingsChanged;

    /// <summary>喂一帧帧时。攒满一个评估周期后判定拥塞/顺畅并调整。
    /// 掉帧判定：帧时 &gt; 1.5×预算；周期内掉帧占比 &gt; 20% 视为拥塞。</summary>
    public void OnFrame(double frameMs, double nowMs)
    {
        if (double.IsNaN(_evalStartMs)) _evalStartMs = nowMs;
        _framesInWindow++;
        if (frameMs > _frameBudgetMs * 1.5) _jankInWindow++;
        if (nowMs - _evalStartMs < _evalIntervalMs) return;

        var congested = _framesInWindow > 0 && (double)_jankInWindow / _framesInWindow > 0.20;
        _evalStartMs = nowMs;
        _framesInWindow = 0;
        _jankInWindow = 0;
        if (congested) ApplyCongestion(nowMs);
        else ApplyGoodCycle(nowMs);
    }

    /// <summary>外部拥塞信号（如调度器截止未达、解码队列积压）：立即乘性收缩（受冷却约束）。</summary>
    public void ReportCongestion(double nowMs) => ApplyCongestion(nowMs);

    /// <summary>外部顺畅信号：记一个顺畅周期（冷却期内不回升）。</summary>
    public void ReportGoodCycle(double nowMs) => ApplyGoodCycle(nowMs);

    /// <summary>热状态变化：立即重算生效档位（降档即刻生效，不等评估周期）。</summary>
    public void SetThermalLevel(ThermalLevel level)
    {
        if (_thermal == level) return;
        _thermal = level;
        Publish();
    }

    private void ApplyCongestion(double nowMs)
    {
        _goodStreak = 0;
        if (nowMs < _cooldownUntilMs) return; // 同一拥塞纪元只收缩一次
        _cooldownUntilMs = nowMs + _cooldownMs;
        _windowItems = Math.Max(_minWindowItems, _windowItems * _beta);
        var reduced = Math.Max(1, (int)Math.Ceiling(_concurrency * _beta));
        if (reduced == _concurrency && _concurrency > 1) reduced--; // 取整后没降也要真降一档
        _concurrency = reduced;
        _widthIndex = Math.Max(0, _widthIndex - 1);
        Publish();
    }

    private void ApplyGoodCycle(double nowMs)
    {
        if (nowMs < _cooldownUntilMs) return; // 冷却期内不回升
        _windowItems = Math.Min(_maxWindowItems, _windowItems + _alphaItems);
        if (++_goodStreak >= _goodCyclesToStepUp)
        {
            _goodStreak = 0;
            _concurrency = Math.Min(_maxConcurrency, _concurrency + 1);
            _widthIndex = Math.Min(DecodeWidthLadder.Length - 1, _widthIndex + 1);
        }
        Publish();
    }

    // 生效值 = AIMD 状态与热上限取小。热上限表：并发 / 解码宽 / 窗口比例 / 预取开关。
    private AdaptiveSettings Effective()
    {
        var (maxConcurrency, maxWidthPx, windowScale, prefetch) = _thermal switch
        {
            ThermalLevel.Fair => (3, 720, 0.75, true),
            ThermalLevel.Serious => (2, 540, 0.5, true),
            ThermalLevel.Critical => (1, 360, 0.25, false),
            _ => (int.MaxValue, int.MaxValue, 1.0, true),
        };
        var items = (int)Math.Round(_windowItems * windowScale);
        items = Math.Clamp(items, Math.Min(4, _minWindowItems), _maxWindowItems);
        return new AdaptiveSettings(
            PrefetchWindowItems: items,
            DecodeConcurrency: Math.Min(_concurrency, maxConcurrency),
            DecodeWidthPx: Math.Min(DecodeWidthLadder[_widthIndex], maxWidthPx),
            PrefetchEnabled: prefetch,
            Thermal: _thermal);
    }

    private void Publish()
    {
        var next = Effective();
        if (next == _current) return;
        _current = next;
        SettingsChanged?.Invoke(next);
    }

    private static int NearestWidthIndex(int widthPx)
    {
        var best = 0;
        for (var i = 1; i < DecodeWidthLadder.Length; i++)
            if (Math.Abs(DecodeWidthLadder[i] - widthPx) < Math.Abs(DecodeWidthLadder[best] - widthPx))
                best = i;
        return best;
    }
}
