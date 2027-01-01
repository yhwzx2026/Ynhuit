namespace Ynhuit.ListKit;

/// 稳定行身份（业务提供，如 postId/commentId）。Core 只比较相等与哈希。
public readonly record struct RowKey(string Value)
{
    public static implicit operator RowKey(string v) => new(v);
    public override string ToString() => Value;
}

/// 不可变行快照。Payload 对 Core 不透明，只透传不比较；判变只看 Revision。
public readonly record struct RowSnapshot(RowKey Key, long Revision, int TemplateId, object? Payload = null);

public enum AnchorMode { Top, Bottom }
public enum ScrollState { Idle, Dragging, Flinging, Settling }

/// 锚点快照：Key + 行顶相对视口顶偏移 + 邻行回退信息。
public readonly record struct AnchorSnapshot(RowKey Key, double RelativeY, RowKey? NextKey = null, RowKey? PrevKey = null);

public abstract record RowEdit
{
    public sealed record Insert(int Index, RowSnapshot Row) : RowEdit;
    public sealed record Remove(RowKey Key) : RowEdit;
    public sealed record Update(RowSnapshot Row) : RowEdit;
    public sealed record Move(RowKey Key, int ToIndex) : RowEdit;
}
