using System;
using SkiaSharp;

namespace Duxiva.Controls.Glass;

/// <summary>玻璃形状工具。</summary>
public static class GlassShapes
{
    /// <summary>圆角矩形；radius ≥ min(w,h)/2 时为胶囊 / 圆。</summary>
    public static SKPath RoundRect(float w, float h, float radius)
    {
        var r = Math.Clamp(radius, 0, Math.Min(w, h) / 2f);
        var p = new SKPath();
        p.AddRoundRect(new SKRoundRect(new SKRect(0, 0, w, h), r, r));
        return p;
    }

    /// <summary>
    /// 双圆公切线外包：小圆 + 大圆 + 两条外公切线围成的形状（右侧 dock 底座）。
    /// 两圆下沿都对齐到 bottomY（圆心 y = bottomY - r）。小圆可在大圆左或右侧（右侧时镜像）。
    /// </summary>
    public static SKPath TwoCircleTangentHull(float cxSmall, float rSmall, float cxBig, float rBig, float bottomY)
    {
        if (cxSmall > cxBig)
        {   // 小圆在右：镜像构造后翻转回来，保证路径方向一致
            var m = TwoCircleTangentHull(-cxSmall, rSmall, -cxBig, rBig, bottomY);
            m.Transform(SKMatrix.CreateScale(-1, 1));
            return m;
        }
        var p = new SKPath();
        var c1 = new SKPoint(cxSmall, bottomY - rSmall);
        var c2 = new SKPoint(cxBig, bottomY - rBig);
        var dx = c2.X - c1.X; var dy = c2.Y - c1.Y;
        var d = MathF.Sqrt(dx * dx + dy * dy);
        if (d <= MathF.Abs(rBig - rSmall) + 0.01f)
        {   // 一圆包含另一圆：退化成大圆
            var big = rBig >= rSmall ? (c2, rBig) : (c1, rSmall);
            p.AddCircle(big.Item1.X, big.Item1.Y, big.Item2);
            return p;
        }
        // 外公切线：单位法向 n 满足 n·(c2-c1)/d = (r1-r2)/d
        var theta = MathF.Atan2(dy, dx);
        var alpha = MathF.Acos(Math.Clamp((rSmall - rBig) / d, -1f, 1f));
        var aTop = theta - alpha;     // y 向下坐标系里，小圆在左时这是上切线
        var aBot = theta + alpha;

        static SKPoint On(SKPoint c, float r, float a) => new(c.X + r * MathF.Cos(a), c.Y + r * MathF.Sin(a));
        static float Deg(float a) => a * 180f / MathF.PI;

        p.MoveTo(On(c1, rSmall, aTop));
        p.LineTo(On(c2, rBig, aTop));
        var sweepBig = Deg(aBot - aTop);
        while (sweepBig <= 0) sweepBig += 360; while (sweepBig > 360) sweepBig -= 360;
        p.ArcTo(new SKRect(c2.X - rBig, c2.Y - rBig, c2.X + rBig, c2.Y + rBig), Deg(aTop), sweepBig, false);
        p.LineTo(On(c1, rSmall, aBot));
        p.ArcTo(new SKRect(c1.X - rSmall, c1.Y - rSmall, c1.X + rSmall, c1.Y + rSmall), Deg(aBot), 360 - sweepBig, false);
        p.Close();
        return p;
    }
}
