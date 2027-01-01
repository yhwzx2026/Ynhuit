using System;
using System.Collections.Generic;

namespace Ynhuit.Services.Perf;

/// <summary>调度车道。UI 提交只能在帧切片里跑；解码/网络在后台并发跑；
/// 预取最先被价值密度准入挡下、也最先被撤回。</summary>
public enum FrameLane
{
    UiCommit,
    Decode,
    Network,
    Prefetch,
}

/// <summary>入队结果。被拒不是异常：调用方据此决定丢弃还是稍后重试。</summary>
public enum AdmissionResult
{
    /// <summary>已入队。</summary>
    Admitted,
    /// <summary>同 key 旧任务被新任务顶替（回收换绑不堆积）。</summary>
    ReplacedExisting,
    /// <summary>队列满，顶掉了队列里价值密度最低的任务后入队。</summary>
    EvictedLowerValue,
    /// <summary>价值密度低于准入门槛，未入队。</summary>
    RejectedLowValueDensity,
    /// <summary>队列满且自身价值密度不高于队内最低者，未入队。</summary>
    RejectedQueueFull,
    /// <summary>代际已过期（页面已翻篇），未入队。</summary>
    RejectedStaleGeneration,
}

/// <summary>一个可调度任务。纯数据，不持有执行体：执行由调用方按 key 查表完成，
/// 这样调度核心可脱离 UI 单测。时间为单调毫秒（调用方注入，如 Stopwatch）。</summary>
/// <param name="Key">唯一键：同 key 重复入队顶替旧的，撤回/完成也按 key。</param>
/// <param name="Lane">车道。</param>
/// <param name="DeadlineMs">截止时刻（单调毫秒）。松弛 = 截止 - 现在 - 预测成本。</param>
/// <param name="CostP95Ms">入队时估计的 p95 成本（毫秒）；有同类历史样本时
/// 调度器改用 <see cref="CostModel"/> 的 EMA 预测查表。</param>
/// <param name="Value">价值（无量纲，调用方自定标尺，如可见收益/命中概率）。</param>
/// <param name="Generation">代际：小于调度器当前代际的任务视为过期。</param>
/// <param name="Kind">成本类别（查表键，如 "card-realize"/"decode-1080"）。空则只用 CostP95Ms。</param>
public sealed record FrameTask(
    string Key,
    FrameLane Lane,
    double DeadlineMs,
    double CostP95Ms,
    double Value,
    long Generation = 0,
    string Kind = "")
{
    /// <summary>价值密度 = 价值 / 成本，准入与满队顶替的比较标尺。</summary>
    public double ValueDensity => Value / Math.Max(CostP95Ms, 0.01);

    /// <summary>松弛量（毫秒）：还能拖多久不误截止。越小越急，≤0 表示现在就得跑。</summary>
    public double SlackMs(double nowMs, double predictedCostMs) => DeadlineMs - nowMs - predictedCostMs;
}

/// <summary>按任务类别记录实际成本的 EMA 模型：均值与平均绝对偏差双 EMA，
/// p95 估计 ≈ 均值 + 1.645σ（σ 由 MAD 换算）。样本太少时回退调用方估计。</summary>
public sealed class CostModel
{
    private sealed class Entry
    {
        public double Mean;
        public double Mad;
        public int Samples;
    }

    private readonly Dictionary<string, Entry> _byKind = new();
    private readonly object _gate = new();
    private readonly double _alpha;
    private readonly int _minSamples;

    /// <param name="alpha">EMA 权重（0..1），越大越跟随最近样本。</param>
    /// <param name="minSamples">少于此样本数不采信预测，回退 fallback。</param>
    public CostModel(double alpha = 0.25, int minSamples = 4)
    {
        _alpha = Math.Clamp(alpha, 0.01, 1.0);
        _minSamples = Math.Max(1, minSamples);
    }

    /// <summary>记录一次实际成本（毫秒）。非正值忽略（计时噪声）。</summary>
    public void Record(string kind, double actualMs)
    {
        if (string.IsNullOrEmpty(kind) || actualMs <= 0 || double.IsNaN(actualMs)) return;
        lock (_gate)
        {
            if (!_byKind.TryGetValue(kind, out var e))
            {
                _byKind[kind] = new Entry { Mean = actualMs, Mad = 0, Samples = 1 };
                return;
            }
            var dev = Math.Abs(actualMs - e.Mean);
            e.Mean += _alpha * (actualMs - e.Mean);
            e.Mad += _alpha * (dev - e.Mad);
            e.Samples++;
        }
    }

    /// <summary>查表预测 p95 成本；无足够样本时返回 <paramref name="fallbackMs"/>。</summary>
    public double PredictP95(string kind, double fallbackMs)
    {
        if (string.IsNullOrEmpty(kind)) return fallbackMs;
        lock (_gate)
        {
            if (!_byKind.TryGetValue(kind, out var e) || e.Samples < _minSamples) return fallbackMs;
            var sigma = 1.2533 * e.Mad; // MAD -> 正态 σ 的换算系数
            return Math.Max(0.01, e.Mean + 1.645 * sigma);
        }
    }

    public int SamplesOf(string kind)
    {
        lock (_gate) return _byKind.TryGetValue(kind, out var e) ? e.Samples : 0;
    }

    public void Clear()
    {
        lock (_gate) _byKind.Clear();
    }
}

/// <summary>
/// 帧调度核心（机制独立实现）：Least-Slack 排序 + 价值密度准入 + UI 提交切片。
///
/// 排序：同一车道内按松弛量升序（最急的先跑），并列时价值密度高者先，
/// 再并列按入队序（FIFO 防饿死）。预测成本优先查 <see cref="Costs"/> 的
/// EMA 表，查不到用任务自带 CostP95Ms——切片装箱与松弛计算都用同一预测值。
///
/// 准入：价值密度低于门槛直接拒；队列满时与队内最低密度者比较，
/// 高则顶掉它（UI 提交任务与松弛≤0 的任务不可被顶），低则拒。
///
/// 代际：翻页/换绑时 <see cref="BumpGeneration"/>，旧代际排队任务整批撤回，
/// 旧代际新入队直接拒——过期工作不进队列、更不进帧。
///
/// 线程安全：内部加锁，后台解码完成回调与 UI 线程可并发调用；
/// 时间一律由调用方以单调毫秒注入，核心不读时钟，可确定性单测。
/// </summary>
public sealed class FrameScheduler
{
    /// <summary>UI 提交切片的默认每帧预算（毫秒）：90Hz 帧长 11.1ms 里留给提交的一小片，
    /// 其余留给输入/布局/渲染。装箱按预测成本累计，不超此预算（见 TryTakeUiSlice 例外）。</summary>
    public const double DefaultUiSliceBudgetMs = 2.2;

    private sealed class Queued
    {
        public required FrameTask Task;
        public required long Seq;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Queued> _queued = new();
    private readonly int _maxQueued;
    private readonly double _minValueDensity;
    private long _seq;
    private long _generation;

    /// <param name="maxQueued">排队上限（全部车道合计）。</param>
    /// <param name="minValueDensity">价值密度准入门槛；0 = 不设门槛（满队顶替仍生效）。</param>
    public FrameScheduler(int maxQueued = 256, double minValueDensity = 0)
    {
        _maxQueued = Math.Max(1, maxQueued);
        _minValueDensity = Math.Max(0, minValueDensity);
    }

    /// <summary>成本查表（EMA）。完成任务时经 <see cref="Complete"/> 自动记录，
    /// 也可直接 Record 预热。</summary>
    public CostModel Costs { get; } = new();

    public long CurrentGeneration
    {
        get { lock (_gate) return _generation; }
    }

    public int QueuedCount
    {
        get { lock (_gate) return _queued.Count; }
    }

    public int QueuedCountOf(FrameLane lane)
    {
        lock (_gate)
        {
            var n = 0;
            foreach (var q in _queued.Values) if (q.Task.Lane == lane) n++;
            return n;
        }
    }

    /// <summary>任务的预测成本：查 EMA 表，查不到用自带 p95。</summary>
    public double PredictedCostMs(FrameTask task) => Costs.PredictP95(task.Kind, Math.Max(0.01, task.CostP95Ms));

    /// <summary>入队（准入判定见类注释）。nowMs 用于判断队内任务是否已不可顶替。</summary>
    public AdmissionResult Enqueue(FrameTask task, double nowMs)
    {
        ArgumentNullException.ThrowIfNull(task);
        lock (_gate)
        {
            if (task.Generation < _generation) return AdmissionResult.RejectedStaleGeneration;
            if (task.ValueDensity < _minValueDensity) return AdmissionResult.RejectedLowValueDensity;

            var replaced = _queued.Remove(task.Key);
            if (_queued.Count >= _maxQueued)
            {
                // 满队：找可顶替者中价值密度最低的（UI 提交与已到截止的不可顶）
                string? victimKey = null;
                var victimDensity = double.PositiveInfinity;
                foreach (var (key, q) in _queued)
                {
                    if (q.Task.Lane == FrameLane.UiCommit) continue;
                    if (q.Task.SlackMs(nowMs, PredictedCostMs(q.Task)) <= 0) continue;
                    if (q.Task.ValueDensity < victimDensity)
                    {
                        victimDensity = q.Task.ValueDensity;
                        victimKey = key;
                    }
                }
                if (victimKey is null || task.ValueDensity <= victimDensity)
                    return AdmissionResult.RejectedQueueFull;
                _queued.Remove(victimKey);
                _queued[task.Key] = new Queued { Task = task, Seq = _seq++ };
                return AdmissionResult.EvictedLowerValue;
            }

            _queued[task.Key] = new Queued { Task = task, Seq = _seq++ };
            return replaced ? AdmissionResult.ReplacedExisting : AdmissionResult.Admitted;
        }
    }

    /// <summary>撤回一个排队任务（已被取走执行的撤不回，返回 false）。</summary>
    public bool Withdraw(string key)
    {
        lock (_gate) return _queued.Remove(key);
    }

    /// <summary>撤回某车道全部排队任务，返回撤回数。</summary>
    public int WithdrawLane(FrameLane lane)
    {
        lock (_gate)
        {
            var keys = new List<string>();
            foreach (var (key, q) in _queued) if (q.Task.Lane == lane) keys.Add(key);
            foreach (var key in keys) _queued.Remove(key);
            return keys.Count;
        }
    }

    /// <summary>推进代际并撤回全部旧代际排队任务，返回撤回数。
    /// 新代际号 = 旧 + 1；之后入队应带新代际号。</summary>
    public int BumpGeneration()
    {
        lock (_gate)
        {
            _generation++;
            var keys = new List<string>();
            foreach (var (key, q) in _queued) if (q.Task.Generation < _generation) keys.Add(key);
            foreach (var key in keys) _queued.Remove(key);
            return keys.Count;
        }
    }

    /// <summary>丢弃已过期太久的任务（截止已过 graceMs 还没跑，多半没价值了），返回丢弃数。
    /// UI 提交任务不丢（提交晚了也得提交）。</summary>
    public int DropStale(double nowMs, double graceMs)
    {
        lock (_gate)
        {
            var keys = new List<string>();
            foreach (var (key, q) in _queued)
                if (q.Task.Lane != FrameLane.UiCommit && nowMs - q.Task.DeadlineMs > graceMs)
                    keys.Add(key);
            foreach (var key in keys) _queued.Remove(key);
            return keys.Count;
        }
    }

    /// <summary>某车道当前排队顺序（Least-Slack）的快照，不取走。诊断/单测用。</summary>
    public IReadOnlyList<FrameTask> Snapshot(FrameLane lane, double nowMs)
    {
        lock (_gate) return SortedLocked(lane, nowMs).ConvertAll(q => q.Task);
    }

    /// <summary>取走某车道最急的一个任务（后台车道派发用）。无任务返回 false。</summary>
    public bool TryTakeNext(FrameLane lane, double nowMs, out FrameTask? task)
    {
        lock (_gate)
        {
            var sorted = SortedLocked(lane, nowMs);
            if (sorted.Count == 0) { task = null; return false; }
            task = sorted[0].Task;
            _queued.Remove(task.Key);
            return true;
        }
    }

    /// <summary>
    /// 取一帧的 UI 提交切片：按 Least-Slack 顺序装箱，预测成本累计不超
    /// <paramref name="budgetMs"/>（默认 2.2ms）。装不下的任务跳过、继续找
    /// 更小的能装下的（提交彼此独立，跳过不破坏正确性），留到下一帧。
    /// 例外：整片一个都装不下、而队首松弛已 ≤0（再拖就误截止）时，
    /// 单独取队首、允许这一帧超预算——预算是装箱上限，不是饿死理由。
    /// 取走的任务从队列移除；执行完调用 <see cref="Complete"/> 回报实际成本。
    /// </summary>
    public bool TryTakeUiSlice(double nowMs, out IReadOnlyList<FrameTask> slice,
        double budgetMs = DefaultUiSliceBudgetMs)
    {
        lock (_gate)
        {
            var sorted = SortedLocked(FrameLane.UiCommit, nowMs);
            var taken = new List<FrameTask>();
            var usedMs = 0.0;
            foreach (var q in sorted)
            {
                var cost = PredictedCostMs(q.Task);
                if (usedMs + cost > budgetMs) continue; // 装不下，试后面的小任务
                taken.Add(q.Task);
                usedMs += cost;
            }
            if (taken.Count == 0 && sorted.Count > 0)
            {
                var head = sorted[0].Task;
                if (head.SlackMs(nowMs, PredictedCostMs(head)) <= 0)
                    taken.Add(head); // 误截止在即，超预算也得跑
            }
            foreach (var t in taken) _queued.Remove(t.Key);
            slice = taken;
            return taken.Count > 0;
        }
    }

    /// <summary>任务执行完毕：把实际成本记进 EMA 表，后续同类任务查表预测。</summary>
    public void Complete(FrameTask task, double actualMs)
    {
        ArgumentNullException.ThrowIfNull(task);
        Costs.Record(task.Kind, actualMs);
    }

    // Least-Slack 排序：松弛升序 -> 价值密度降序 -> 入队序升序。调用方须持锁。
    private List<Queued> SortedLocked(FrameLane lane, double nowMs)
    {
        var list = new List<Queued>();
        foreach (var q in _queued.Values) if (q.Task.Lane == lane) list.Add(q);
        list.Sort((a, b) =>
        {
            var sa = a.Task.SlackMs(nowMs, PredictedCostMs(a.Task));
            var sb = b.Task.SlackMs(nowMs, PredictedCostMs(b.Task));
            var c = sa.CompareTo(sb);
            if (c != 0) return c;
            c = b.Task.ValueDensity.CompareTo(a.Task.ValueDensity);
            return c != 0 ? c : a.Seq.CompareTo(b.Seq);
        });
        return list;
    }
}
