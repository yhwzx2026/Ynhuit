namespace Ynhuit.ListKit;

public readonly record struct WindowItem(int Index, RowKey Key, double Y, double Height);
public readonly record struct WindowResult(IReadOnlyList<WindowItem> Items, double TotalHeight, double TopPad);

/// 窗口计算纯函数：账本+Offset+视口 → 可见区间与每行 Y。O(log n + k)。
public static class WindowCalculator
{
    public static WindowResult Compute(HeightLedger ledger, double offset, double viewport, double overscan, AnchorMode mode)
    {
        double total = ledger.TotalHeight;
        double topPad = mode == AnchorMode.Bottom ? Math.Max(0, viewport - total) : 0;
        if (ledger.Count == 0 || viewport <= 0) return new WindowResult([], total, topPad);
        double startY = Math.Max(0, offset - overscan);
        double endY = offset + viewport + overscan;
        int first = ledger.IndexAtY(startY);
        var items = new List<WindowItem>();
        double y = ledger.TopOf(first);
        for (int i = first; i < ledger.Count && y < endY; i++)
        {
            double h = ledger.HeightAt(i);
            items.Add(new WindowItem(i, ledger.Keys[i], y + topPad, h));
            y += h;
        }
        return new WindowResult(items, total, topPad);
    }
}
