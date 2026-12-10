using System;
using System.Collections.Generic;
using SkiaSharp;

namespace Duxiva.Controls.Glass;

/// <summary>透镜轮廓：只改变位移衰减曲线，测量 / 缓存 / 色散结构不变。</summary>
public enum LensProfile { Thin, Standard, Soft, Prominent }

/// <summary>
/// 反向透镜位移图（inverse lens mapping），按 尺寸 / 形状 / 轮廓 / 超采样 缓存。
/// 规则（golden-glass-style）：
///  1. 有符号距离 d（内部为负）；2. 边框带 pull = smoothstep(-bezel, 0, d) 再 smoothstep 一次，带外中心为恒等；
///  3. 位移沿内法线把采样点拉向内部（放大边缘），加 0.06·bezel 的正弦弯曲；
///  4. 测量最大位移，range = max · spread，R/G = d/(2·range)+0.5；5. 最外 ~1.5px 渐隐到中性；
///  6. Skia 位移滤镜的 scale = 2·range（本地单位，测量值，不靠猜）。
/// 强度 / 色散只改 scale，不重建位图。
/// </summary>
public static class GlassLensMap
{
    public sealed record Map(SKImage Image, float Scale, string Key, float Width, float Height);

    private const int CacheLimit = 48;
    private static readonly Dictionary<string, Map> Cache = new();
    private static readonly LinkedList<string> Lru = new();
    private static readonly object Gate = new();

    public const float BezelRatio = 0.62f;
    public const float Spread = 0.58f;

    /// <summary>取（或生成）位移图。shapeKey 区分形状（圆角矩形用半径，自定义路径用路径数据）。</summary>
    public static Map? Get(float w, float h, float cornerRadius, SKPath? customPath, LensProfile profile, float supersample)
    {
        if (w < 4 || h < 4) return null;
        var rw = MathF.Round(w); var rh = MathF.Round(h);
        var shapeKey = customPath is null ? "rr" + MathF.Round(Math.Min(cornerRadius, Math.Min(rw, rh) / 2f), 1) : "p" + customPath.ToSvgPathData().GetHashCode();
        var key = $"{rw}x{rh}|{shapeKey}|{profile}|{supersample}";
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var hit)) { Lru.Remove(key); Lru.AddFirst(key); return hit; }
        }
        var map = Build(rw, rh, cornerRadius, customPath, profile, supersample, key);
        lock (Gate)
        {
            Cache[key] = map; Lru.AddFirst(key);
            while (Lru.Count > CacheLimit) { var old = Lru.Last!.Value; Lru.RemoveLast(); Cache.Remove(old); /* SKImage 交给 GC，渲染线程可能仍在用 */ }
        }
        return map;
    }

    private static float Smooth(float e0, float e1, float x)
    {
        var t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3 - 2 * t);
    }

    private static Map Build(float w, float h, float radius, SKPath? path, LensProfile profile, float ss, string key)
    {
        var W = Math.Max(4, (int)MathF.Ceiling(w * ss)); var H = Math.Max(4, (int)MathF.Ceiling(h * ss));
        var sx = w / W; var sy = h / H;   // 位图像素 → 本地单位
        var sd = new float[W * H];        // 有符号距离（本地单位，内部为负）
        float inscribed;

        if (path is null)
        {
            var r = Math.Clamp(radius, 0, Math.Min(w, h) / 2f);
            var hx = w / 2f; var hy = h / 2f;
            for (var y = 0; y < H; y++)
                for (var x = 0; x < W; x++)
                {
                    var px = MathF.Abs((x + 0.5f) * sx - hx) - hx + r;
                    var py = MathF.Abs((y + 0.5f) * sy - hy) - hy + r;
                    var ox = MathF.Max(px, 0); var oy = MathF.Max(py, 0);
                    sd[y * W + x] = MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(px, py), 0) - r;
                }
            inscribed = Math.Min(w, h) / 2f;
        }
        else inscribed = PathSdf(path, W, H, sx, sy, sd);

        var bezel = BezelRatio * inscribed * profile switch { LensProfile.Thin => 0.72f, LensProfile.Soft => 1.1f, _ => 1f };
        var magnify = profile switch { LensProfile.Prominent => 1.35f, LensProfile.Soft => 0.85f, LensProfile.Thin => 1.05f, _ => 1.15f };
        var fadePx = 1.5f;

        var dxs = new float[W * H]; var dys = new float[W * H];
        var max = 0f;
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var i = y * W + x;
                var d = sd[i];
                if (d >= 0 || d < -bezel) continue;
                // 法线：有符号距离场的梯度（指向外侧）
                var xl = sd[y * W + Math.Max(0, x - 1)]; var xr = sd[y * W + Math.Min(W - 1, x + 1)];
                var yu = sd[Math.Max(0, y - 1) * W + x]; var yd = sd[Math.Min(H - 1, y + 1) * W + x];
                var gx = (xr - xl) / sx; var gy = (yd - yu) / sy;
                var gl = MathF.Sqrt(gx * gx + gy * gy);
                if (gl < 1e-5f) continue;
                gx /= gl; gy /= gl;
                var pull = Smooth(-bezel, 0, d);
                var eased = profile == LensProfile.Soft ? MathF.Pow(Smooth(0, 1, pull), 1.6f)
                    : profile == LensProfile.Thin ? Smooth(0.25f, 1, pull) : Smooth(0, 1, pull);
                var mag = eased * bezel * magnify + 0.06f * bezel * MathF.Sin(MathF.PI * pull);
                mag *= Smooth(0, fadePx, -d);   // 最外 1.5px 渐隐到中性
                // 反向映射：输出像素从内侧采样 → 位移指向内法线
                var vx = -gx * mag; var vy = -gy * mag;
                dxs[i] = vx; dys[i] = vy;
                max = MathF.Max(max, MathF.Max(MathF.Abs(vx), MathF.Abs(vy)));
            }

        var range = MathF.Max(1e-3f, max * Spread);
        using var bmp = new SKBitmap(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var span = bmp.GetPixelSpan();
        for (var i = 0; i < W * H; i++)
        {
            var R = Math.Clamp(dxs[i] / (2 * range) + 0.5f, 0f, 1f);
            var G = Math.Clamp(dys[i] / (2 * range) + 0.5f, 0f, 1f);
            span[i * 4 + 0] = (byte)MathF.Round(R * 255);
            span[i * 4 + 1] = (byte)MathF.Round(G * 255);
            span[i * 4 + 2] = 128;
            span[i * 4 + 3] = 255;
        }
        var img = SKImage.FromBitmap(bmp);   // 拷贝像素
        return new Map(img, max > 0 ? 2 * range : 0, key, w, h);
    }

    /// <summary>自定义路径：栅格化成掩码 → 欧氏距离变换（Felzenszwalb）内外各一次 → 有符号距离。返回内切圆半径。</summary>
    private static float PathSdf(SKPath path, int W, int H, float sx, float sy, float[] sd)
    {
        // 四周留 Pad 像素的外部区域：形状贴边时距离场 / 法线仍然正确
        const int Pad = 4;
        int PW = W + 2 * Pad, PH = H + 2 * Pad;
        using var mask = new SKBitmap(new SKImageInfo(PW, PH, SKColorType.Alpha8, SKAlphaType.Premul));
        using (var c = new SKCanvas(mask))
        {
            c.Clear(SKColors.Transparent);
            c.Translate(Pad, Pad);
            c.Scale(1 / sx, 1 / sy);
            using var p = new SKPaint { IsAntialias = false, Color = SKColors.White };
            c.DrawPath(path, p);
        }
        var a = mask.GetPixelSpan();
        var rowBytes = mask.RowBytes;
        const float Inf = 1e20f;
        var fin = new float[PW * PH]; var fout = new float[PW * PH];
        for (var y = 0; y < PH; y++)
            for (var x = 0; x < PW; x++)
            {
                var inside = a[y * rowBytes + x] > 127;
                fin[y * PW + x] = inside ? Inf : 0; fout[y * PW + x] = inside ? 0 : Inf;
            }
        Edt2D(fin, PW, PH); Edt2D(fout, PW, PH);
        var px = MathF.Sqrt(sx * sy);   // 近似：各向同性像素
        var full = new float[PW * PH];
        for (var i = 0; i < PW * PH; i++)
        {
            var din = MathF.Sqrt(fin[i]); var dout = MathF.Sqrt(fout[i]);
            full[i] = din > 0 ? -(din - 0.5f) * px : (dout - 0.5f) * px;
        }
        // 轻度平滑（3x3 盒），让法线更连续；再裁回 W×H
        var inscribed = 0f;
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                int cx = x + Pad, cy = y + Pad; var s = 0f;
                for (var j = -1; j <= 1; j++) for (var k = -1; k <= 1; k++) s += full[(cy + j) * PW + cx + k];
                var v = s / 9f;
                sd[y * W + x] = v;
                inscribed = MathF.Max(inscribed, -v);
            }
        return inscribed;
    }

    private static void Edt2D(float[] f, int W, int H)
    {
        var n = Math.Max(W, H);
        var buf = new float[n]; var d = new float[n]; var v = new int[n]; var z = new float[n + 1];
        for (var x = 0; x < W; x++)
        {
            for (var y = 0; y < H; y++) buf[y] = f[y * W + x];
            Edt1D(buf, H, d, v, z);
            for (var y = 0; y < H; y++) f[y * W + x] = d[y];
        }
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++) buf[x] = f[y * W + x];
            Edt1D(buf, W, d, v, z);
            for (var x = 0; x < W; x++) f[y * W + x] = d[x];
        }
    }

    private static void Edt1D(float[] f, int n, float[] d, int[] v, float[] z)
    {
        var k = 0; v[0] = 0; z[0] = float.NegativeInfinity; z[1] = float.PositiveInfinity;
        for (var q = 1; q < n; q++)
        {
            var s = ((f[q] + q * q) - (f[v[k]] + v[k] * v[k])) / (2f * q - 2f * v[k]);
            while (s <= z[k])
            {
                k--;
                s = ((f[q] + q * q) - (f[v[k]] + v[k] * v[k])) / (2f * q - 2f * v[k]);
            }
            k++; v[k] = q; z[k] = s; z[k + 1] = float.PositiveInfinity;
        }
        k = 0;
        for (var q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            var dq = q - v[k];
            d[q] = dq * dq + f[v[k]];
        }
    }
}
