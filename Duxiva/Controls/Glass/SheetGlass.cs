using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Duxiva.Services;

namespace Duxiva.Controls.Glass;

/// <summary>
/// 底部弹窗 / 弹出菜单的玻璃底：Regular 液态玻璃，只圆上面两个角。
/// 做法：玻璃（四角同半径，LiquidGlass 的解析圆角位移图，免 EDT）向下多铺 <see cref="BottomBleed"/>，本面板按矩形裁掉下面那截 →
/// 视觉上只有顶部圆角，底边贴屏幕。子元素（弹窗内容）叠在玻璃上，保持锐利。
/// 材质比顶栏按钮「厚」：弹窗里是成段文字，底色更实、模糊更大、折射很轻（liquid-glass-ref：文字多的面用 Regular + 加强底色保证可读）。
/// 档位 Off = 不透明实色底（无模糊，避免文字重影）。不拦截点击以外的任何东西；静止 0 重绘。
/// </summary>
public class SheetGlass : Panel
{
    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<SheetGlass, double>(nameof(CornerRadius), 24);

    public double CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }

    private const double BottomBleed = 48;

    private readonly LiquidGlass _glass = new()
    {
        Variant = GlassVariant.Regular, Profile = LensProfile.Soft, Refraction = 0.35, BlurRadius = 16,
        ShadowOpacity = 0, IsHitTestVisible = false,
    };

    public LiquidGlass Glass => _glass;

    public SheetGlass()
    {
        ClipToBounds = true;
        Children.Insert(0, _glass);
        _glass.CornerRadius = new CornerRadius(CornerRadius);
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
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty) ApplyTint();
        else if (change.Property == CornerRadiusProperty) _glass.CornerRadius = new CornerRadius(CornerRadius);
    }

    private void ApplyTint()
    {
        var dark = ActualThemeVariant != ThemeVariant.Light;
        if (GlassSettings.Current.Effective == GlassQuality.Off)
        {
            // Off：弹窗里是成段文字，半透明会透出下面的正文重影 → 用 Tinted 的实色路径（不透明底 + 1px 边），无模糊
            _glass.Variant = GlassVariant.Tinted;
            _glass.TintColor = dark ? Color.FromArgb(255, 24, 29, 36) : Color.FromArgb(255, 250, 251, 253);
        }
        else
        {
            _glass.Variant = GlassVariant.Regular;
            _glass.TintColor = dark ? Color.FromArgb(196, 22, 27, 34) : Color.FromArgb(208, 250, 251, 253);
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
        _glass.Measure(new Size(double.IsInfinity(availableSize.Width) ? w : availableSize.Width, h + BottomBleed));
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var c in Children)
            if (c != _glass) c.Arrange(new Rect(finalSize));
        _glass.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height + BottomBleed));
        return finalSize;
    }
}
