using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using Duxiva.Services;
using SkiaSharp;

namespace Duxiva.Controls.Glass;

/// <summary>玻璃变体（principles.md）：Regular 默认；Clear 只用于富媒体上方；Tinted 用于主操作 / 选中态。</summary>
public enum GlassVariant { Regular, Clear, Tinted }

/// <summary>
/// 液态玻璃材质（Decorator：子内容画在玻璃上方，保持锐利）。
/// 渲染：ICustomDrawOperation 拿到 Skia 画布 → 裁剪到形状 → SaveLayer(Backdrop = 模糊 → 反向透镜位移 [→ 边缘色散] → 色彩提升)
/// → 底色 / 顶部光泽 → 内缘高光 + 高光闪点；形状外侧画柔和阴影。
/// 实测：Avalonia 合成器把同一窗口的控件画在同一个 SKSurface 上，Backdrop 能采到下方已绘制的内容（见 snap glass-demo）。
/// 档位读 <see cref="GlassSettings.Current"/>，实时生效。
/// </summary>
public class LiquidGlass : Decorator
{
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<LiquidGlass, CornerRadius>(nameof(CornerRadius), new CornerRadius(999));

    /// <summary>自定义形状（本地坐标，参数为控件尺寸）；设置后忽略 CornerRadius。</summary>
    public static readonly StyledProperty<Func<Size, SKPath>?> ShapeProviderProperty =
        AvaloniaProperty.Register<LiquidGlass, Func<Size, SKPath>?>(nameof(ShapeProvider));

    public static readonly StyledProperty<GlassVariant> VariantProperty =
        AvaloniaProperty.Register<LiquidGlass, GlassVariant>(nameof(Variant));

    /// <summary>底色；不设则按变体 + 深浅色主题取默认。</summary>
    public static readonly StyledProperty<Color?> TintColorProperty =
        AvaloniaProperty.Register<LiquidGlass, Color?>(nameof(TintColor));

    /// <summary>折射路径上的背景模糊（sigma，本地单位；golden：折射负责光学，模糊要轻）。Low 档（无折射）自动 +3。Clear 变体减半。</summary>
    public static readonly StyledProperty<double> BlurRadiusProperty =
        AvaloniaProperty.Register<LiquidGlass, double>(nameof(BlurRadius), 2.5);

    /// <summary>折射强度：测量 scale 的倍数（1 = 100%）。</summary>
    public static readonly StyledProperty<double> RefractionProperty =
        AvaloniaProperty.Register<LiquidGlass, double>(nameof(Refraction), 1.0);

    /// <summary>边缘色散（每通道 scale 差，±d）；NaN = 按尺寸自动（小控件强、长条弱）。</summary>
    public static readonly StyledProperty<double> DispersionProperty =
        AvaloniaProperty.Register<LiquidGlass, double>(nameof(Dispersion), double.NaN);

    public static readonly StyledProperty<LensProfile> ProfileProperty =
        AvaloniaProperty.Register<LiquidGlass, LensProfile>(nameof(Profile), LensProfile.Standard);

    /// <summary>按下：透镜略增强 + 提亮（只改 scale，不重建位移图）。</summary>
    public static readonly StyledProperty<bool> PressedProperty =
        AvaloniaProperty.Register<LiquidGlass, bool>(nameof(Pressed));

    /// <summary>连续按压量 0..1（由 <see cref="Motion.Jelly"/> 每帧写入）：透镜鼓起 + 提亮；与 Pressed 取大。</summary>
    public static readonly StyledProperty<double> PressAmountProperty =
        AvaloniaProperty.Register<LiquidGlass, double>(nameof(PressAmount));

    public static readonly StyledProperty<double> ShadowOpacityProperty =
        AvaloniaProperty.Register<LiquidGlass, double>(nameof(ShadowOpacity), 1.0);

    /// <summary>单控件覆盖全局档位（null = 跟随 GlassSettings）。用于截图对比。</summary>
    public static readonly StyledProperty<GlassQuality?> QualityOverrideProperty =
        AvaloniaProperty.Register<LiquidGlass, GlassQuality?>(nameof(QualityOverride));

    /// <summary>透镜放大倍率（绕中心，作用于采到的背景；1 = 不放大）。浮在内容上方的小透镜（ActionLens）用 1.03–1.06。</summary>
    public static readonly StyledProperty<double> MagnifyProperty =
        AvaloniaProperty.Register<LiquidGlass, double>(nameof(Magnify), 1.0);
    public double Magnify { get => GetValue(MagnifyProperty); set => SetValue(MagnifyProperty, value); }

    static LiquidGlass()
    {
        AffectsRender<LiquidGlass>(CornerRadiusProperty, ShapeProviderProperty, VariantProperty, TintColorProperty, BlurRadiusProperty,
            RefractionProperty, DispersionProperty, ProfileProperty, PressedProperty, PressAmountProperty, ShadowOpacityProperty, QualityOverrideProperty, MagnifyProperty);
    }

    public CornerRadius CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
    public Func<Size, SKPath>? ShapeProvider { get => GetValue(ShapeProviderProperty); set => SetValue(ShapeProviderProperty, value); }
    public GlassVariant Variant { get => GetValue(VariantProperty); set => SetValue(VariantProperty, value); }
    public Color? TintColor { get => GetValue(TintColorProperty); set => SetValue(TintColorProperty, value); }
    public double BlurRadius { get => GetValue(BlurRadiusProperty); set => SetValue(BlurRadiusProperty, value); }
    public double Refraction { get => GetValue(RefractionProperty); set => SetValue(RefractionProperty, value); }
    public double Dispersion { get => GetValue(DispersionProperty); set => SetValue(DispersionProperty, value); }
    public LensProfile Profile { get => GetValue(ProfileProperty); set => SetValue(ProfileProperty, value); }
    public bool Pressed { get => GetValue(PressedProperty); set => SetValue(PressedProperty, value); }
    public double PressAmount { get => GetValue(PressAmountProperty); set => SetValue(PressAmountProperty, value); }
    public double ShadowOpacity { get => GetValue(ShadowOpacityProperty); set => SetValue(ShadowOpacityProperty, value); }
    public GlassQuality? QualityOverride { get => GetValue(QualityOverrideProperty); set => SetValue(QualityOverrideProperty, value); }

    // 形状路径按尺寸缓存（UI 线程）；每帧交给绘制操作一份拷贝，由操作自行释放。
    private SKPath? _shape; private Size _shapeSize; private object? _shapeOwner;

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

    private SKPath GetShape(Size size)
    {
        object owner = (object?)ShapeProvider ?? CornerRadius;
        if (_shape is null || _shapeSize != size || !Equals(_shapeOwner, owner))
        {
            _shape?.Dispose();
            _shape = ShapeProvider is { } p ? p(size) : GlassShapes.RoundRect((float)size.Width, (float)size.Height, (float)CornerRadius.TopLeft);
            _shapeSize = size; _shapeOwner = owner;
        }
        return _shape;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var size = Bounds.Size;
        if (size.Width < 2 || size.Height < 2) return;
        var q = QualityOverride ?? GlassSettings.Current.Effective;
        var dark = ActualThemeVariant != ThemeVariant.Light;
        var shape = GetShape(size);
        var minSide = (float)Math.Min(size.Width, size.Height);

        GlassLensMap.Map? map = null;
        if (q >= GlassQuality.Medium)
            map = GlassLensMap.Get((float)size.Width, (float)size.Height, (float)CornerRadius.TopLeft,
                ShapeProvider is null ? null : shape, Profile, q == GlassQuality.High ? 2f : 1f);

        var disp = double.IsNaN(Dispersion) ? Math.Clamp(0.06 * 56 / Math.Max(minSide, 1), 0.012, 0.06) : Dispersion;
        // 长条（宽高比大）进一步压低色散，避免彩虹条纹
        var aspect = Math.Max(size.Width, size.Height) / Math.Max(1, minSide);
        if (double.IsNaN(Dispersion) && aspect > 4) disp *= 0.6;

        var press = Math.Clamp(Math.Max(Pressed ? 1.0 : 0.0, PressAmount), 0, 1.2);
        var p = new GlassParams
        {
            Size = size,
            Shape = new SKPath(shape),
            Quality = q,
            Variant = Variant,
            Tint = ResolveTint(dark),
            Dark = dark,
            Blur = (float)(BlurRadius * (Variant == GlassVariant.Clear ? 0.5 : 1)),
            Map = map,
            Strength = (float)(Refraction * (1 + 0.3 * press)),
            Dispersion = (float)disp,
            Pressed = press > 0.5,
            Press = (float)press,
            Shadow = (float)ShadowOpacity,
            Magnify = (float)(Magnify * (1 + 0.015 * press)),
        };
        context.Custom(new GlassDrawOp(p));
    }

    private SKColor ResolveTint(bool dark)
    {
        if (TintColor is { } c) return new SKColor(c.R, c.G, c.B, c.A);
        return (Variant, dark) switch
        {
            (GlassVariant.Clear, true) => new SKColor(18, 22, 30, 26),
            (GlassVariant.Clear, false) => new SKColor(255, 255, 255, 30),
            (GlassVariant.Tinted, _) => new SKColor(255, 69, 0, 150),       // 品牌橙红
            (_, true) => new SKColor(30, 36, 46, 56),                       // rgba(30,36,46,.22)
            (_, false) => new SKColor(255, 255, 255, 92),
        };
    }

    /// <summary>渲染耗时统计（毫秒，渲染线程累计）——截图工具 / 调试面板读取。</summary>
    public static class Diagnostics
    {
        private static long _ticks; private static int _count;
        public static void Add(long ticks) { System.Threading.Interlocked.Add(ref _ticks, ticks); System.Threading.Interlocked.Increment(ref _count); }
        public static (double totalMs, int count) Read() => (_ticks * 1000.0 / Stopwatch.Frequency, _count);
        public static void Reset() { _ticks = 0; _count = 0; }
    }

    internal sealed class GlassParams
    {
        public Size Size; public SKPath Shape = null!; public GlassQuality Quality; public GlassVariant Variant;
        public SKColor Tint; public bool Dark; public float Blur; public GlassLensMap.Map? Map;
        public float Strength; public float Dispersion; public bool Pressed; public float Press; public float Shadow; public float Magnify = 1;
    }

    private sealed class GlassDrawOp(GlassParams p) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = new Rect(p.Size).Inflate(new Thickness(16, 12, 16, 22));
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() => p.Shape.Dispose();

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature is null) return;
            using var lease = feature.Lease();
            var sw = Stopwatch.StartNew();
            GlassPainter.Paint(lease.SkCanvas, p);
            LiquidGlass.Diagnostics.Add(sw.ElapsedTicks);
        }
    }
}

/// <summary>纯 Skia 绘制（与 Avalonia 解耦，便于复用到 dock 底座等）。</summary>
internal static class GlassPainter
{
    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear, SKMipmapMode.None);

    public static void Paint(SKCanvas canvas, LiquidGlass.GlassParams p)
    {
        var w = (float)p.Size.Width; var h = (float)p.Size.Height;
        var rect = new SKRect(0, 0, w, h);
        var path = p.Shape;

        if (p.Quality == GlassQuality.Off)
        {
            // 最省：实心半透明底 + 1px 边，无模糊、无采样、无模糊阴影
            var solid = p.Variant == GlassVariant.Tinted ? p.Tint.WithAlpha((byte)Math.Max((int)p.Tint.Alpha, 230))
                : p.Dark ? new SKColor(34, 39, 48, 236) : new SKColor(248, 249, 251, 240);
            using var fill = new SKPaint { IsAntialias = true, Color = solid };
            canvas.DrawPath(path, fill);
            using var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1,
                Color = p.Dark ? new SKColor(255, 255, 255, 40) : new SKColor(0, 0, 0, 22) };
            canvas.DrawPath(path, border);
            return;
        }

        // 1) 柔和阴影：只画在形状外（Difference 裁剪），不让玻璃采到自己的阴影
        if (p.Shadow > 0)
        {
            canvas.Save();
            canvas.ClipPath(path, SKClipOperation.Difference, true);
            using var sh = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, (byte)(64 * p.Shadow)),
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 9) };
            canvas.Translate(0, 5); canvas.DrawPath(path, sh); canvas.Translate(0, -5);
            using var contact = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, (byte)(40 * p.Shadow)),
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.5f) };
            canvas.Translate(0, 1); canvas.DrawPath(path, contact); canvas.Translate(0, -1);
            canvas.Restore();
        }

        canvas.Save();
        canvas.ClipPath(path, SKClipOperation.Intersect, true);

        // 2) 背景材质
        using (var backdrop = BuildBackdrop(p, rect))
        {
            var lb = path.Bounds; lb.Inflate(1, 1);
            var rec = new SKCanvasSaveLayerRec { Bounds = lb, Backdrop = backdrop };
            canvas.SaveLayer(rec);
        }
        // 底色 + 顶部光泽（玻璃本体在层内，与背景一起合成）
        using (var tint = new SKPaint { Color = p.Tint }) canvas.DrawRect(rect, tint);
        using (var sheen = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h * 0.55f),
                new[] { new SKColor(255, 255, 255, (byte)Math.Clamp((p.Dark ? 22 : 30) + ((p.Dark ? 24 : 16) * p.Press), 0, 255)), SKColors.Transparent }, null, SKShaderTileMode.Clamp)
        }) canvas.DrawRect(rect, sheen);
        if (p.Press > 0.02f) using (var lift = new SKPaint { Color = new SKColor(255, 255, 255, (byte)Math.Clamp(18 * p.Press, 0, 255)) }) canvas.DrawRect(rect, lift);
        canvas.Restore();   // 合成层

        // 3) 高光闪点（High）：左上主闪点 + 右下弱反光，不做整面白色扫光
        // 闪点尺寸按控件短边，但封顶 140：弹窗这类大面上不铺一大团白雾（小控件 / dock 不受影响）
        var minSide = Math.Min(Math.Min(w, h), 140f);
        if (p.Quality == GlassQuality.High)
        {
            using var g1 = new SKPaint { BlendMode = SKBlendMode.Screen, Shader = SKShader.CreateRadialGradient(
                new SKPoint(Math.Min(w * 0.22f, minSide * 0.55f), Math.Min(h * 0.18f, minSide * 0.3f)), minSide * 0.55f,
                new[] { new SKColor(255, 255, 255, (byte)Math.Clamp(62 + 28 * p.Press, 0, 255)), SKColors.Transparent }, null, SKShaderTileMode.Clamp) };
            canvas.DrawRect(rect, g1);
            using var g2 = new SKPaint { BlendMode = SKBlendMode.Screen, Shader = SKShader.CreateRadialGradient(
                new SKPoint(w - Math.Min(w * 0.2f, minSide * 0.5f), h - Math.Min(h * 0.1f, minSide * 0.3f)), minSide * 0.4f,
                new[] { new SKColor(255, 255, 255, 26), SKColors.Transparent }, null, SKShaderTileMode.Clamp) };
            canvas.DrawRect(rect, g2);
        }

        // 4) 内缘：1px 边（上亮下次亮）+ 内侧细光圈表现厚度
        using (var rim = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f,   // 裁剪后只剩内侧 1px
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h),
                new[] { new SKColor(255, 255, 255, 150), new SKColor(255, 255, 255, 36), new SKColor(255, 255, 255, 80) },
                new[] { 0f, 0.55f, 1f }, SKShaderTileMode.Clamp)
        }) canvas.DrawPath(path, rim);
        using (var inner = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 5f,
            MaskFilter = p.Quality >= GlassQuality.Medium ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.6f) : null,
            Color = new SKColor(255, 255, 255, (byte)(p.Dark ? 16 : 26)),
        }) canvas.DrawPath(path, inner);

        canvas.Restore();   // 形状裁剪
    }

    private static SKColorFilter Lift(float saturate, float brightness, float contrast)
    {
        // 饱和度 → 对比度 → 亮度（golden：saturate 1.55 / brightness 1.10 / contrast 1.12 的温和版本）
        const float lr = 0.2126f, lg = 0.7152f, lb = 0.0722f;
        var s = saturate; var c = contrast * brightness; var t = (0.5f - 0.5f * contrast) * brightness;
        float[] m =
        {
            (lr + (1 - lr) * s) * c, (lg - lg * s) * c, (lb - lb * s) * c, 0, t,
            (lr - lr * s) * c, (lg + (1 - lg) * s) * c, (lb - lb * s) * c, 0, t,
            (lr - lr * s) * c, (lg - lg * s) * c, (lb + (1 - lb) * s) * c, 0, t,
            0, 0, 0, 1, 0,
        };
        return SKColorFilter.CreateColorMatrix(m);
    }

    private static SKColorFilter Channel(int ch)
    {
        var m = new float[20];
        m[ch * 5 + ch] = 1; m[18] = 1;
        return SKColorFilter.CreateColorMatrix(m);
    }

    private static SKImageFilter BuildBackdrop(LiquidGlass.GlassParams p, SKRect rect)
    {
        var blur = Math.Max(0.01f, p.Blur);
        SKImageFilter src;
        // 放大：绕中心缩放采样（透镜盖在图标 / 数字上时把内容略放大）
        SKImageFilter? mag = null;
        if (Math.Abs(p.Magnify - 1) > 0.001f)
        {
            var m = SKMatrix.CreateScale(p.Magnify, p.Magnify, rect.MidX, rect.MidY);
            mag = SKImageFilter.CreateMatrix(in m, Linear);
        }
        if (p.Quality == GlassQuality.Low && p.Blur <= 0.05f)
        {
            // 无模糊的 Low（内容上方的透镜：模糊会糊掉图标）：只放大 + 轻提色
            using var cfn = Lift(1.15f, 1.02f, 1.02f);
            var o = SKImageFilter.CreateColorFilter(cfn, mag);
            mag?.Dispose();
            return o;
        }
        if (p.Quality == GlassQuality.Low)
        {
            // 半分辨率模糊：缩小 → 模糊 → 放大
            var down = SKMatrix.CreateScale(0.5f, 0.5f);
            var up = SKMatrix.CreateScale(2f, 2f);
            using var d = SKImageFilter.CreateMatrix(in down, Linear, mag);
            using var b = SKImageFilter.CreateBlur((blur + 3) * 0.5f, (blur + 3) * 0.5f, SKShaderTileMode.Mirror, d);
            src = SKImageFilter.CreateMatrix(in up, Linear, b);
            using var cf0 = Lift(1.4f, 1.04f, 1.04f);
            var outLow = SKImageFilter.CreateColorFilter(cf0, src);
            src.Dispose(); mag?.Dispose();
            return outLow;
        }

        src = p.Blur <= 0.05f && mag is not null ? mag : SKImageFilter.CreateBlur(blur, blur, SKShaderTileMode.Mirror, mag);
        if (!ReferenceEquals(src, mag)) mag?.Dispose();
        SKImageFilter result = src;
        if (p.Map is { Scale: > 0 } map)
        {
            var scale = map.Scale * p.Strength;
            using var mapF = SKImageFilter.CreateImage(map.Image, new SKRect(0, 0, map.Image.Width, map.Image.Height), rect, Linear);
            if (p.Quality == GlassQuality.High && p.Dispersion > 0)
            {
                // 边缘色散：三通道各自位移，scale 差 ±d；中心恒等 → 只在边缘出现分色
                using var rD = SKImageFilter.CreateDisplacementMapEffect(SKColorChannel.R, SKColorChannel.G, scale * (1 + p.Dispersion), mapF, src);
                using var gD = SKImageFilter.CreateDisplacementMapEffect(SKColorChannel.R, SKColorChannel.G, scale, mapF, src);
                using var bD = SKImageFilter.CreateDisplacementMapEffect(SKColorChannel.R, SKColorChannel.G, scale * (1 - p.Dispersion), mapF, src);
                using var cr = Channel(0); using var cg = Channel(1); using var cb = Channel(2);
                using var r = SKImageFilter.CreateColorFilter(cr, rD);
                using var g = SKImageFilter.CreateColorFilter(cg, gD);
                using var b = SKImageFilter.CreateColorFilter(cb, bD);
                using var rg = SKImageFilter.CreateBlendMode(SKBlendMode.Plus, r, g);
                result = SKImageFilter.CreateBlendMode(SKBlendMode.Plus, rg, b);
            }
            else result = SKImageFilter.CreateDisplacementMapEffect(SKColorChannel.R, SKColorChannel.G, scale, mapF, src);
            src.Dispose();
        }
        using var cf = p.Quality == GlassQuality.High ? Lift(1.55f, 1.08f, 1.08f) : Lift(1.45f, 1.06f, 1.06f);
        var final = SKImageFilter.CreateColorFilter(cf, result);
        result.Dispose();
        return final;
    }
}
