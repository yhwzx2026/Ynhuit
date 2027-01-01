namespace Ynhuit.ListKit;

public sealed record UpdatePlan(
    IReadOnlyList<(int Index, RowSnapshot Row)> Inserts,
    IReadOnlyList<RowKey> Removes,
    IReadOnlyList<(RowKey Key, int ToIndex)> Moves,
    IReadOnlyList<RowSnapshot> Replaces,
    bool IsReset);

/// KeyedDiff：Insert/Remove/Move(LIS 最少移动)/Replace；编辑占比超阈值退化全量 reset。
/// 机制借鉴 Epoxy/VirtualListView 纪律，代码自写。
public static class KeyedDiff
{
    public static UpdatePlan Diff(IReadOnlyList<RowSnapshot> oldRows, IReadOnlyList<RowSnapshot> newRows, double resetThreshold = 0.6)
    {
        var oldIndex = new Dictionary<RowKey, int>(oldRows.Count);
        for (int i = 0; i < oldRows.Count; i++) oldIndex[oldRows[i].Key] = i;
        var newKeys = new HashSet<RowKey>(newRows.Select(r => r.Key));

        var removes = oldRows.Where(r => !newKeys.Contains(r.Key)).Select(r => r.Key).ToList();
        var inserts = new List<(int, RowSnapshot)>();
        var replaces = new List<RowSnapshot>();
        var keptOldIndices = new List<int>();
        var keptKeys = new List<RowKey>();
        for (int i = 0; i < newRows.Count; i++)
        {
            var r = newRows[i];
            if (!oldIndex.TryGetValue(r.Key, out var oi)) inserts.Add((i, r));
            else
            {
                keptOldIndices.Add(oi); keptKeys.Add(r.Key);
                if (oldRows[oi].Revision != r.Revision || oldRows[oi].TemplateId != r.TemplateId) replaces.Add(r);
            }
        }
        var lis = LongestIncreasingSubsequence(keptOldIndices);
        var moves = new List<(RowKey, int)>();
        int newPos = 0;
        var keptNewPos = new Dictionary<RowKey, int>();
        for (int i = 0; i < newRows.Count; i++) if (oldIndex.ContainsKey(newRows[i].Key)) keptNewPos[newRows[i].Key] = i;
        for (int i = 0; i < keptKeys.Count; i++)
            if (!lis.Contains(i)) moves.Add((keptKeys[i], keptNewPos[keptKeys[i]]));
        _ = newPos;

        int edits = inserts.Count + removes.Count + moves.Count + replaces.Count;
        bool reset = Math.Max(oldRows.Count, newRows.Count) > 0 &&
                     edits > resetThreshold * Math.Max(oldRows.Count, newRows.Count);
        return new UpdatePlan(inserts, removes, moves, replaces, reset);
    }

    private static HashSet<int> LongestIncreasingSubsequence(List<int> seq)
    {
        var tails = new List<int>(); var prev = new int[seq.Count]; var tailIdx = new List<int>();
        for (int i = 0; i < seq.Count; i++)
        {
            int lo = 0, hi = tails.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (tails[mid] < seq[i]) lo = mid + 1; else hi = mid; }
            if (lo == tails.Count) { tails.Add(seq[i]); tailIdx.Add(i); }
            else { tails[lo] = seq[i]; tailIdx[lo] = i; }
            prev[i] = lo > 0 ? tailIdx[lo - 1] : -1;
        }
        var result = new HashSet<int>();
        if (tailIdx.Count > 0)
            for (int i = tailIdx[^1]; i >= 0; i = prev[i]) result.Add(i);
        return result;
    }
}

/// generation 门：过期计划整批丢弃。
public sealed class GenerationGate
{
    private long _current;
    public long Next() => ++_current;
    public bool IsCurrent(long generation) => generation == _current;
    public void Invalidate() => _current++;
}
