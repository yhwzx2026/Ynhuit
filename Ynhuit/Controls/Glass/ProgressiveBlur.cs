using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Ynhuit.Services;
using SkiaSharp;

namespace Ynhuit.Controls.Glass;

/// <summary>模糊最强的一侧。Top = 顶栏（向上越来越糊），Bottom = 底部 dock 区。</summary>
public enum BlurEdge { Top, Bottom }

/// <summary>
/// 渐进模糊：从 Edge 一侧的完整模糊平滑过渡到另一侧的 0。
/// 实现：N 层叠加，每层 SaveLayer(Backdrop = blur σᵢ) 后用 DstIn 渐变遮罩淡出，覆盖长度逐层缩短 →
/// 越靠边缘叠加的模糊越多（等效 σ = √Σσᵢ²），远端为原图。可选暗化渐变保证顶栏文字可读。
/// 不拦截点击（IsHitTestVisible=false）。
/// </summary>
public class ProgressiveBlur : Control
{
    public static readonly StyledProperty<BlurEdge> EdgeProperty =
        AvaloniaProperty.Register<ProgressiveBlur, BlurEdge>(nameof(Edge));

    /// <summary>边缘处的最大模糊（sigma）。</summary>
    public static readonly StyledProperty<double> BlurRadiusProperty =
        AvaloniaProperty.Register<ProgressiveBlur, double>(nameof(BlurRadius), 14);

    /// <summary>暗化 / 着色渐变（边缘处颜色，向内淡出）。透明 = 不着色。</summary>
    public static readonly StyledProperty<Color> DimColorProperty =
        AvaloniaProperty.Register<ProgressiveBlur, Color>(nameof(DimColor), Colors.Transparent);

    public static readonly StyledProperty<GlassQuality?> QualityOverrideProperty =
        AvaloniaProperty.Register<ProgressiveBlur, GlassQuality?>(nameof(QualityOverride));

    /// <summary>
    /// 从边缘起「满模糊」的长度（dp）：[0, Hold] 所有层都完全覆盖（σ = BlurRadius），之后才开始渐进淡出。
    /// 默认 0 = 整段渐进（dock）。高的顶栏（搜索结果三行、收件箱两行）用它保证文字行下面是完整模糊，不透出内容重影。
    /// </summary>
    public static readonly StyledProperty<double> HoldProperty =
        AvaloniaProperty.Register<ProgressiveBlur, double>(nameof(Hold));

    static ProgressiveBlur()
    {
        AffectsRender<ProgressiveBlur>(EdgeProperty, BlurRadiusProperty, DimColorProperty, QualityOverrideProperty, HoldProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<ProgressiveBlur>(false);
    }

    public BlurEdge Edge { get => GetValue(EdgeProperty); set => SetValue(EdgeProperty, value); }
    public double BlurRadius { get => GetValue(BlurRadiusProperty); set => SetValue(BlurRadiusProperty, value); }
    public Color DimColor { get => GetValue(DimColorProperty); set => SetValue(DimColorProperty, value); }
    public GlassQuality? QualityOverride { get => GetValue(QualityOverrideProperty); set => SetValue(QualityOverrideProperty, value); }
    public double Hold { get => GetValue(HoldProperty); set => SetValue(HoldProperty, value); }

    /// <summary>深浅色切换后重绘（Render 里按 ActualThemeVariant 取底色；不订阅的话切主题后玻璃停在旧配色）。</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == Avalonia.Controls.ThemeVariantScope.ActualThemeVariantProperty) InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        GlassSettings.Current.Changed += OnGlassChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        GlassSettings.Current.Changed -= OnGlassChanged;
    }

    private void OnGlassChanged(object? s, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return;
        var q = QualityOverride ?? GlassSettings.Current.Effective;
        var d = DimColor;
        context.Custom(new Op(new Rect(Bounds.Size), Edge, (float)BlurRadius, new SKColor(d.R, d.G, d.B, d.A), q,
            (float)Math.Clamp(Hold, 0, Bounds.Height)));
    }

    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear, SKMipmapMode.None);

    private sealed class Op(Rect bounds, BlurEdge edge, float blur, SKColor dim, GlassQuality q, float hold) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            var f = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (f is null) return;
            using var lease = f.Lease();
            var sw = Stopwatch.StartNew();
            Paint(lease.SkCanvas);
            LiquidGlass.Diagnostics.Add(sw.ElapsedTicks);
        }

        private void Paint(SKCanvas c)
        {
            var w = (float)bounds.Width; var h = (float)bounds.Height;
            var top = edge == BlurEdge.Top;
            SKPoint P(float t) => new(0, top ? t * h : h - t * h);   // t=0 边缘，t=1 远端（暗化用整段）
            // 模糊层：[0, hold] 满覆盖，渐进段在 (hold, h]
            var span = Math.Max(1f, h - hold);
            SKPoint B(float t) { var y = hold + t * span; return new(0, top ? y : h - y); }

            // Off：不模糊，只画（加深一点的）暗化渐变保证可读
            var steps = q switch { GlassQuality.Off => 0, GlassQuality.Low => 2, _ => 3 };   // High 不再加层：第 4 层几乎看不出差别却贵
            for (var i = 0; i < steps; i++)
            {
                // 第 i 层：覆盖 [0, len_i]，len 逐层缩短；σ 均分使 √Σσ² ≈ blur
                var len = 1f - i / (float)steps * 0.75f;
                var sigma = blur / MathF.Sqrt(steps);
                if (q == GlassQuality.Low) sigma *= 0.8f;
                var reach = hold + span * len;
                var r = top ? new SKRect(0, 0, w, reach) : new SKRect(0, h - reach, w, h);
                c.Save();
                c.ClipRect(r);
                // 半分辨率模糊（大 σ 下与全分辨率无差别，CPU 省约 3/4）
                using (var down = SKImageFilter.CreateMatrix(SKMatrix.CreateScale(0.5f, 0.5f), Linear))
                using (var bl = SKImageFilter.CreateBlur(sigma * 0.5f, sigma * 0.5f, SKShaderTileMode.Mirror, down))
                using (var bf = SKImageFilter.CreateMatrix(SKMatrix.CreateScale(2f, 2f), Linear, bl))
                {
                    var rec = new SKCanvasSaveLayerRec { Bounds = r, Backdrop = bf };
                    c.SaveLayer(rec);
                }
                // DstIn 遮罩：边缘 1 → 本层末端 0（平滑曲线，避免台阶）
                using (var mask = new SKPaint
                {
                    BlendMode = SKBlendMode.DstIn,
                    Shader = SKShader.CreateLinearGradient(B(0), B(len),
                        new[] { SKColors.White, SKColors.White, new SKColor(255, 255, 255, 140), new SKColor(255, 255, 255, 40), SKColors.Transparent },
                        new[] { 0f, 0.35f, 0.62f, 0.84f, 1f }, SKShaderTileMode.Clamp),
                }) c.DrawRect(r, mask);
                c.Restore();   // layer
                c.Restore();   // clip
            }

            var opaque = q == GlassQuality.Off && dim.Alpha == 255;   // 顶栏实色分支（见 GlassTopBar.ApplyTint）
            var dimA = q == GlassQuality.Off ? Math.Min(255, dim.Alpha * 1.6f + (dim.Alpha > 0 ? 20 : 0)) : dim.Alpha;
            if (dimA > 0)
            {
                using var p = new SKPaint
                {
                    Shader = SKShader.CreateLinearGradient(P(0), P(1),
                        new[] { dim.WithAlpha((byte)dimA), dim.WithAlpha((byte)(opaque ? dimA : dimA * (hold > 0 ? 0.7f : 0.45f))), dim.WithAlpha(0) },
                        new[] { 0f, hold > 0 ? Math.Clamp(hold / h, 0.05f, 0.9f) : 0.5f, 1f }, SKShaderTileMode.Clamp),
                };
                c.DrawRect(new SKRect(0, 0, w, h), p);
            }
        }
    }
}
