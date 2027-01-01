namespace Ynhuit.ListKit;

public readonly record struct PrefetchTask(RowKey Key, int Kind, double Distance, double EstimatedCostMs);

/// GapWorker 式 deadline 预取策略（纯逻辑，不接执行器）：预算内按 距离×方向 优先级取任务，
/// 历史耗时 EMA 预估 willFinishInTime。机制借鉴 AndroidX RecyclerView，代码自写。
public sealed class PrefetchScheduler
{
    private readonly Dictionary<int, double> _costEma = new();
    public void ReportCost(int kind, double actualMs) =>
        _costEma[kind] = _costEma.TryGetValue(kind, out var e) ? e * 0.7 + actualMs * 0.3 : actualMs;
    public double EstimateCost(int kind, double fallbackMs = 2) =>
        _costEma.TryGetValue(kind, out var e) ? e : fallbackMs;

    /// direction: +1 向下滚（下方任务优先），-1 向上。Distance 带符号（正=下方）。
    public IReadOnlyList<PrefetchTask> Plan(IReadOnlyList<PrefetchTask> candidates, double budgetMs, int direction)
    {
        var ordered = candidates
            .OrderBy(t => Math.Sign(t.Distance) == direction || t.Distance == 0 ? 0 : 1)
            .ThenBy(t => Math.Abs(t.Distance))
            .ToList();
        var picked = new List<PrefetchTask>();
        double spent = 0;
        foreach (var t in ordered)
        {
            double cost = EstimateCost(t.Kind, t.EstimatedCostMs);
            if (spent + cost > budgetMs) continue; // 超预算跳过，不超帧
            spent += cost;
            picked.Add(t);
        }
        return picked;
    }
}
