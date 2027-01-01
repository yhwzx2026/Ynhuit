using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Ynhuit.Branding;

namespace Ynhuit.Controls;

/// <summary>圆形品牌图标（耳廓狐）：按 ActualThemeVariant 在浅/深版间切换（暗黑走深色版）。</summary>
public partial class BrandLogo : UserControl
{
    public static readonly StyledProperty<bool> LowerShadowProperty =
        AvaloniaProperty.Register<BrandLogo, bool>(nameof(LowerShadow));

    /// <summary>圆圈下半部分浅阴影（主页搜索框圆圈区分层级用，其余位置不开）。</summary>
    public bool LowerShadow
    {
        get => GetValue(LowerShadowProperty);
        set => SetValue(LowerShadowProperty, value);
    }

    private static Bitmap? _light;
    private static Bitmap? _dark;

    private static Bitmap Load(ref Bitmap? cache, string uri) =>
        cache ??= new Bitmap(AssetLoader.Open(new Uri(uri)));

    public BrandLogo()
    {
        InitializeComponent();
        ApplyVariant();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyVariant();   // 挂树前 ActualThemeVariant 可能为 null，挂上后按真实主题再选一次
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty) ApplyVariant();
        else if (change.Property == LowerShadowProperty) LowerShade.IsVisible = LowerShadow;
    }

    private void ApplyVariant() =>
        Img.Source = ActualThemeVariant == ThemeVariant.Light
            ? Load(ref _light, Brand.LogoLightUri)
            : Load(ref _dark, Brand.LogoDarkUri);
}
