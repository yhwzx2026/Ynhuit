namespace Ynhuit.ListKit;

public enum HeightState { Unmeasured, Measured, Stale }

/// 高度账本：有序键数组 + Fenwick 前缀和 + 模板均高估算。复杂度见实施说明 §1。
public sealed class HeightLedger
{
    public const double DefaultEstimate = 120;
    private RowKey[] _keys = [];
    private long[] _revisions = [];
    private int[] _templates = [];
    private double[] _heights = [];
    private HeightState[] _states = [];
    private double[] _bit = [0];
    private readonly Dictionary<RowKey, int> _index = new();
    private readonly Dictionary<int, (double Sum, int Count)> _templateStats = new();

    public int Count => _keys.Length;
    public double TotalHeight { get; private set; }
    public IReadOnlyList<RowKey> Keys => _keys;

    public double EstimateFor(int templateId) =>
        _templateStats.TryGetValue(templateId, out var s) && s.Count > 0 ? s.Sum / s.Count : DefaultEstimate;

    /// 整表重建 O(n)；同 Key+Revision 的已测高度保留，Revision 变则转 Stale 待重测。
    public void Rebuild(IReadOnlyList<RowSnapshot> rows)
    {
        var old = new Dictionary<RowKey, (long Rev, double H, HeightState S)>(_keys.Length);
        for (int i = 0; i < _keys.Length; i++) old[_keys[i]] = (_revisions[i], _heights[i], _states[i]);
        int n = rows.Count;
        _keys = new RowKey[n]; _revisions = new long[n]; _templates = new int[n];
        _heights = new double[n]; _states = new HeightState[n];
        _index.Clear();
        for (int i = 0; i < n; i++)
        {
            var r = rows[i];
            _keys[i] = r.Key; _revisions[i] = r.Revision; _templates[i] = r.TemplateId;
            _index[r.Key] = i;
            if (old.TryGetValue(r.Key, out var o) && o.S != HeightState.Unmeasured)
            {
                _heights[i] = o.H;
                _states[i] = o.Rev == r.Revision ? o.S : HeightState.Stale;
            }
            else { _heights[i] = EstimateFor(r.TemplateId); _states[i] = HeightState.Unmeasured; }
        }
        _bit = new double[n + 1];
        TotalHeight = 0;
        for (int i = 0; i < n; i++) { _bit[i + 1] += _heights[i]; TotalHeight += _heights[i]; int j = i + 1 + ((i + 1) & -(i + 1)); if (j <= n) _bit[j] += _bit[i + 1]; }
    }

    public int IndexOf(RowKey key) => _index.TryGetValue(key, out var i) ? i : -1;
    public double HeightAt(int i) => _heights[i];
    public HeightState StateAt(int i) => _states[i];
    public long RevisionAt(int i) => _revisions[i];

    /// 行顶 Y（前缀和）O(log n)。
    public double TopOf(int i)
    {
        double s = 0;
        for (int x = i; x > 0; x -= x & -x) s += _bit[x];
        return s;
    }

    /// 按 Y 定位行下标 O(log n)；越界钳制。
    public int IndexAtY(double y)
    {
        if (_keys.Length == 0) return -1;
        if (y <= 0) return 0;
        if (y >= TotalHeight) return _keys.Length - 1;
        int idx = 0;
        for (int step = HighestPow2(_keys.Length); step > 0; step >>= 1)
        {
            int next = idx + step;
            if (next <= _keys.Length && _bit[next] <= y) { y -= _bit[next]; idx = next; }
        }
        return Math.Min(idx, _keys.Length - 1);
    }
    private static int HighestPow2(int n) { int p = 1; while (p << 1 <= n) p <<= 1; return p; }

    /// 回喂已测高度。旧 Revision 丢弃返回 false；返回高度增量。
    public bool ReportMeasured(RowKey key, long revision, double height, out double delta)
    {
        delta = 0;
        if (!_index.TryGetValue(key, out var i) || revision < _revisions[i] || height <= 0) return false;
        _revisions[i] = revision;
        delta = height - _heights[i];
        if (_states[i] == HeightState.Measured && Math.Abs(delta) < 0.01) { _states[i] = HeightState.Measured; return true; }
        if (_states[i] == HeightState.Measured) AdjustStats(_templates[i], delta, 0);
        else AdjustStats(_templates[i], height, 1);
        _heights[i] = height; _states[i] = HeightState.Measured;
        TotalHeight += delta;
        for (int x = i + 1; x < _bit.Length; x += x & -x) _bit[x] += delta;
        return true;
    }

    /// 失效：只涨状态为 Stale（合并单飞——重复失效无副作用），保留旧高待重测。
    public bool Invalidate(RowKey key)
    {
        if (!_index.TryGetValue(key, out var i) || _states[i] == HeightState.Unmeasured) return false;
        _states[i] = HeightState.Stale;
        return true;
    }

    private void AdjustStats(int t, double sumDelta, int countDelta)
    {
        _templateStats.TryGetValue(t, out var s);
        _templateStats[t] = (s.Sum + sumDelta, s.Count + countDelta);
    }
}
