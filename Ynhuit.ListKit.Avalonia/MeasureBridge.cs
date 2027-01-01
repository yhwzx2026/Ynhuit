namespace Ynhuit.ListKit.Avalonia;

/// 测量回馈桥（约束4）：(Key,Revision,约束宽) 去重、异步失效合并单飞、帧内统一 Flush。
public sealed class MeasureBridge
{
    private readonly ListEngine _engine;
    private readonly Dictionary<RowKey, (long Revision, double Width, double Height)> _last = new();
    private readonly HashSet<RowKey> _pendingInvalid = new();

    public MeasureBridge(ListEngine engine) => _engine = engine;
    public int MeasureCount { get; private set; }
    public int DedupedCount { get; private set; }
    public int ReportedCount { get; private set; }
    public bool HasPending => _pendingInvalid.Count > 0;

    /// 相同 Revision+相同约束宽已测过 → 返回缓存高度，不重复 Measure、不回喂。
    public bool TryGetCached(RowKey key, long revision, double width, out double height)
    {
        if (_last.TryGetValue(key, out var e) && e.Revision == revision && Math.Abs(e.Width - width) < 0.01)
        {
            height = e.Height;
            DedupedCount++;
            return true;
        }
        height = 0;
        return false;
    }

    /// 记录一次真实测量并回喂 Core；高度变化 ≤0.5px 不回喂（防抖动循环）。
    public void Report(RowKey key, long revision, double width, double height)
    {
        MeasureCount++;
        bool had = _last.TryGetValue(key, out var e);
        _last[key] = (revision, width, height);
        if (had && e.Revision == revision && Math.Abs(e.Height - height) <= 0.5) return;
        _engine.ReportMeasuredHeight(key, revision, height);
        ReportedCount++;
    }

    /// 异步高度变化（图片定版等）：同 Key 多次失效合并为一次待重测。
    public void Invalidate(RowKey key) => _pendingInvalid.Add(key);

    /// 帧内统一处理待失效：返回需重测的 Key 集合（已清空，单飞）。
    public IReadOnlyCollection<RowKey> DrainInvalid()
    {
        if (_pendingInvalid.Count == 0) return Array.Empty<RowKey>();
        var keys = _pendingInvalid.ToArray();
        _pendingInvalid.Clear();
        foreach (var k in keys)
        {
            _last.Remove(k); // 强制下次真测
            _engine.ReportHeightInvalidated(k);
        }
        return keys;
    }
}
