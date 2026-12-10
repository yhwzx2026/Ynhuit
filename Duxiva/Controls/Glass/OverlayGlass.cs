using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Duxiva.Services;

namespace Duxiva.Controls.Glass;

/// <summary>
/// 全局浮层的玻璃底（抽屉 / 轻提示 / 弹出菜单）：Regular 液态玻璃 + 加厚底色（浮层上是文字，保证可读），子元素叠在上面保持锐利。
/// <see cref="Bleed"/>：玻璃向外多铺（LiquidGlass 只支持四角同半径），本面板按矩形裁掉 → 只圆贴边以外的角（抽屉 = 左侧 bleed，只圆右两角）。
/// 档位 Off = 不透明实色（Tinted 路径，无模糊，不透出正文重影）。静止 0 重绘。
/// </summary>
public class OverlayGlass : Panel
{
    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<OverlayGlass, double>(nameof(CornerRadius), 16);
    public static readonly StyledProperty<Thickness> BleedProperty =
        AvaloniaProperty.Register<OverlayGlass, Thickness>(nameof(Bleed));
    /// <summary>底色不透明度（0..255），深 / 浅色主题。</summary>
    public static readonly StyledProperty<byte> TintAlphaProperty =
        AvaloniaProperty.Register<OverlayGlass, byte>(nameof(TintAlpha), 200);
    public static readonly StyledProperty<double> RefractionProperty =
        AvaloniaProperty.Register<OverlayGlass, double>(nameof(Refraction), 0.4);
    public static readonly StyledProperty<double> ShadowOpacityProperty =
        AvaloniaProperty.Register<OverlayGlass, double>(nameof(ShadowOpacity), 0);

    public double CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
    public Thickness Bleed { get => GetValue(BleedProperty); set => SetValue(BleedProperty, value); }
    public byte TintAlpha { get => GetValue(TintAlphaProperty); set => SetValue(TintAlphaProperty, value); }
    public double Refraction { get => GetValue(RefractionProperty); set => SetValue(RefractionProperty, value); }
    public double ShadowOpacity { get => GetValue(ShadowOpacityProperty); set => SetValue(ShadowOpacityProperty, value); }

    private readonly LiquidGlass _glass = new()
    {
        Variant = GlassVariant.Regular, Profile = LensProfile.Soft, BlurRadius = 14, IsHitTestVisible = false,
    };

    public LiquidGlass Glass => _glass;

    public OverlayGlass()
    {
        Children.Insert(0, _glass);
        Sync();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        GlassSettings.Current.Changed += OnGlassChanged;
        ApplyTint();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        GlassSettings.Current.Changed -= OnGlassChanged;
    }

    private void OnGlassChanged(object? s, EventArgs e) => ApplyTint();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty || change.Property == TintAlphaProperty) ApplyTint();
        else if (change.Property == CornerRadiusProperty || change.Property == RefractionProperty
                 || change.Property == ShadowOpacityProperty || change.Property == BleedProperty) { Sync(); InvalidateMeasure(); }
    }

    private void Sync()
    {
        _glass.CornerRadius = new CornerRadius(CornerRadius);
        _glass.Refraction = Refraction;
        _glass.ShadowOpacity = ShadowOpacity;
        ClipToBounds = Bleed != default;
    }

    private void ApplyTint()
    {
        var dark = ActualThemeVariant != ThemeVariant.Light;
        if (GlassSettings.Current.Effective == GlassQuality.Off)
        {
            _glass.Variant = GlassVariant.Tinted;
            _glass.TintColor = dark ? Color.FromArgb(255, 24, 29, 36) : Color.FromArgb(255, 250, 251, 253);
        }
        else
        {
            _glass.Variant = GlassVariant.Regular;
            _glass.TintColor = dark ? Color.FromArgb(TintAlpha, 22, 27, 34) : Color.FromArgb((byte)Math.Min(255, TintAlpha + 12), 250, 251, 253);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = 0.0; var h = 0.0;
        foreach (var c in Children)
        {
            if (c == _glass) continue;
            c.Measure(availableSize);
            w = Math.Max(w, c.DesiredSize.Width); h = Math.Max(h, c.DesiredSize.Height);
        }
        var b = Bleed;
        _glass.Measure(new Size(w + b.Left + b.Right, h + b.Top + b.Bottom));
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var c in Children)
            if (c != _glass) c.Arrange(new Rect(finalSize));
        var b = Bleed;
        _glass.Arrange(new Rect(-b.Left, -b.Top, finalSize.Width + b.Left + b.Right, finalSize.Height + b.Top + b.Bottom));
        return finalSize;
    }
}
