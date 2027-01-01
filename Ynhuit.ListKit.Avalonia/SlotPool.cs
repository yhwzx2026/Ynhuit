using Avalonia.Controls;

namespace Ynhuit.ListKit.Avalonia;

/// 槽位租约三元组（约束3）：异步结果写入控件前必须全等校验。
public readonly record struct SlotToken(RowKey Key, long Revision, long LeaseGeneration);

/// 一个可回收行槽位：控件本体 + 当前绑定身份 + 协作取消源。
public sealed class Slot
{
    internal Slot(int templateId, Control control) { TemplateId = templateId; Control = control; }
    public int TemplateId { get; }
    public Control Control { get; }
    public RowKey? Key { get; internal set; }
    public long Revision { get; internal set; }
    public long LeaseGeneration { get; internal set; }
    public bool IsBound => Key is not null;
    internal CancellationTokenSource? Cts { get; set; }
    public CancellationToken Token => Cts?.Token ?? CancellationToken.None;
    public SlotToken CurrentToken => new(Key ?? default, Revision, LeaseGeneration);

    /// 异步结果写入前校验：Key/Revision/LeaseGeneration 三者全等才放行。
    /// CancellationToken 取消不能替代此校验（取消后到达的结果在此被拒）。
    public bool Validate(SlotToken token) =>
        IsBound && token.Key == Key && token.Revision == Revision && token.LeaseGeneration == LeaseGeneration;
}

/// 控件回收池：分模板、PoolPolicy 上限。解绑顺序：取消 → Unbind 回调 → 清 DataContext → 入池/释放。
public sealed class SlotPool
{
    private readonly Dictionary<int, Stack<Slot>> _pools = new();
    private readonly PoolPolicy _policy;
    private long _generation;

    public SlotPool(int perTemplateCap = 24, int totalCap = 96) => _policy = new PoolPolicy(perTemplateCap, totalCap);
    public int CreatedCount { get; private set; }
    public int RecycledCount { get; private set; }
    public int ReleasedCount { get; private set; }
    public int PooledCount => _policy.TotalPooled;

    /// 业务解绑通知（释放图片/订阅等）；在清 DataContext 之前调用。
    public Action<Slot>? OnUnbind { get; set; }

    public Slot Rent(int templateId, RowKey key, long revision, Func<int, Control> factory)
    {
        Slot slot;
        if (_pools.TryGetValue(templateId, out var stack) && stack.Count > 0 && _policy.TryTake(templateId))
        {
            slot = stack.Pop();
            RecycledCount++;
        }
        else
        {
            slot = new Slot(templateId, factory(templateId));
            CreatedCount++;
        }
        slot.Key = key;
        slot.Revision = revision;
        slot.LeaseGeneration = ++_generation; // 每次出租新代次，旧异步结果自动过期
        slot.Cts = new CancellationTokenSource();
        return slot;
    }

    /// 同槽位内容涨版：更新 Revision 并换代次，旧异步结果过期。
    public void Rebind(Slot slot, long revision)
    {
        slot.Revision = revision;
        slot.LeaseGeneration = ++_generation;
        slot.Cts?.Cancel();
        slot.Cts = new CancellationTokenSource();
    }

    public void Return(Slot slot)
    {
        slot.Cts?.Cancel();                 // 1 协作取消（不替代三元组校验）
        OnUnbind?.Invoke(slot);             // 2 业务解绑
        slot.Control.DataContext = null;    // 3 清引用，不持有业务强引用
        slot.Key = null;
        slot.LeaseGeneration = ++_generation; // 入池即过期，迟到结果被拒
        slot.Cts?.Dispose();
        slot.Cts = null;
        if (_policy.TryReturn(slot.TemplateId))
        {
            if (!_pools.TryGetValue(slot.TemplateId, out var stack))
                _pools[slot.TemplateId] = stack = new Stack<Slot>();
            stack.Push(slot);
        }
        else ReleasedCount++; // 超上限直接释放
    }
}
