// 算法来源：AOSP VelocityTracker 的 LSQ2 测速思想（二次最小二乘拟合求导），
// Apache-2.0。本文件为 C# 自写实现，未复制 AOSP 源码；登记见 THIRD_PARTY_NOTICES。
namespace Ynhuit.ListKit;

/// LSQ2 测速：只把最近 ~100ms 触点样本换算为松手速度 (px/s)，不判 Fling、不碰 Offset。
public sealed class VelocityEstimator
{
    private readonly List<(double T, double Y)> _samples = new();
    public void Clear() => _samples.Clear();
    public void AddSample(double tSeconds, double y)
    {
        _samples.Add((tSeconds, y));
        double cutoff = tSeconds - 0.100;
        _samples.RemoveAll(s => s.T < cutoff);
        if (_samples.Count > 20) _samples.RemoveRange(0, _samples.Count - 20);
    }

    public double Velocity()
    {
        int n = _samples.Count;
        if (n < 2) return 0;
        double t0 = _samples[^1].T;
        // 二次拟合 y = a + b·x + c·x²（x=t-t0≤0），速度 = b。样本不足/奇异退化线性。
        double sx = 0, sx2 = 0, sx3 = 0, sx4 = 0, sy = 0, sxy = 0, sx2y = 0;
        foreach (var (t, y) in _samples)
        {
            double x = t - t0, x2 = x * x;
            sx += x; sx2 += x2; sx3 += x2 * x; sx4 += x2 * x2; sy += y; sxy += x * y; sx2y += x2 * y;
        }
        if (n >= 3)
        {
            // 正规方程 3x3 高斯消元
            double[,] m = { { n, sx, sx2, sy }, { sx, sx2, sx3, sxy }, { sx2, sx3, sx4, sx2y } };
            for (int col = 0; col < 3; col++)
            {
                int piv = col;
                for (int r = col + 1; r < 3; r++) if (Math.Abs(m[r, col]) > Math.Abs(m[piv, col])) piv = r;
                if (Math.Abs(m[piv, col]) < 1e-12) goto Linear;
                for (int c = col; c < 4; c++) (m[col, c], m[piv, c]) = (m[piv, c], m[col, c]);
                for (int r = 0; r < 3; r++)
                {
                    if (r == col) continue;
                    double f = m[r, col] / m[col, col];
                    for (int c = col; c < 4; c++) m[r, c] -= f * m[col, c];
                }
            }
            return m[1, 3] / m[1, 1];
        }
    Linear:
        double denom = n * sx2 - sx * sx;
        return Math.Abs(denom) < 1e-12 ? 0 : (n * sxy - sx * sy) / denom;
    }
}
