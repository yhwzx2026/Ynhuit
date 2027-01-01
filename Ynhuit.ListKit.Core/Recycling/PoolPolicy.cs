namespace Ynhuit.ListKit;

/// 回收池纯策略：分模板上限 + 总量上界。不持控件（控件在阶段二 Avalonia 适配层）。
public sealed class PoolPolicy
{
    private readonly Dictionary<int, int> _pooled = new();
    public PoolPolicy(int perTemplateCap, int totalCap) { PerTemplateCap = perTemplateCap; TotalCap = totalCap; }
    public int PerTemplateCap { get; }
    public int TotalCap { get; }
    public int TotalPooled => _pooled.Values.Sum();
    public int PooledOf(int templateId) => _pooled.TryGetValue(templateId, out var c) ? c : 0;

    /// 归还槽位：超上限返回 false（调用方直接释放控件）。
    public bool TryReturn(int templateId)
    {
        if (PooledOf(templateId) >= PerTemplateCap || TotalPooled >= TotalCap) return false;
        _pooled[templateId] = PooledOf(templateId) + 1;
        return true;
    }
    public bool TryTake(int templateId)
    {
        if (PooledOf(templateId) <= 0) return false;
        _pooled[templateId]--;
        return true;
    }
}

/// 槽位绑定令牌：异步完成须校验 generation，过期丢弃（实施说明 §3）。
public sealed class SlotLeaseSource
{
    private long _generation;
    public SlotLease Bind() => new(++_generation, this);
    public void Unbind() => _generation++;
    internal bool IsCurrent(long g) => g == _generation;
}
public readonly record struct SlotLease(long Generation, SlotLeaseSource Source)
{
    public bool IsCurrent => Source.IsCurrent(Generation);
}
