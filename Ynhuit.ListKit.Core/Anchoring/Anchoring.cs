namespace Ynhuit.ListKit;

/// Key 锚定捕获/解析：锚行被删下邻→上邻→静默放弃（不抛）。
public static class Anchoring
{
    public static AnchorSnapshot? Capture(HeightLedger ledger, double offset)
    {
        if (ledger.Count == 0) return null;
        int i = ledger.IndexAtY(offset);
        return new AnchorSnapshot(
            ledger.Keys[i],
            ledger.TopOf(i) - offset,
            i + 1 < ledger.Count ? ledger.Keys[i + 1] : (RowKey?)null,
            i > 0 ? ledger.Keys[i - 1] : (RowKey?)null);
    }

    /// 解析锚点目标 Offset；全删返回 null（静默放弃）。
    public static double? Resolve(HeightLedger ledger, AnchorSnapshot anchor)
    {
        foreach (var key in new[] { anchor.Key, anchor.NextKey, anchor.PrevKey })
        {
            if (key is { } k && ledger.IndexOf(k) is var i && i >= 0)
                return ledger.TopOf(i) - anchor.RelativeY;
        }
        return null;
    }
}
