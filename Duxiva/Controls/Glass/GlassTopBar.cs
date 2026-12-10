using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Duxiva.Controls.Glass;

/// <summary>
/// 透明顶栏容器：自身不画底色，垫一条 Edge=Top 的 <see cref="ProgressiveBlur"/>（页面最顶端最强，越过顶栏下沿 <see cref="Fade"/> 后为 0，
/// 带一层浅暗化保证文字可读），与 GlassDock 底部的渐进模糊上下对称。子元素 = 顶栏内容（圆形玻璃按钮、胶囊搜索框等），叠放。
/// 模糊从页面顶端（含状态栏区，即 Margin.Top 之上）一直铺到下沿 + Fade。
/// <see cref="PublishInset"/>：把顶栏下沿写进父容器的 <see cref="TopBarInset.ReserveProperty"/>，滚动区用 TopBarInset.PadTop 让出首屏。
/// 横幅页（社区 / 个人主页）不需要让出，设 False。
/// 静止不重绘：只在尺寸 / 主题 / 档位变化时失效。
/// </summary>
public class GlassTopBar : Panel
{
    public static readonly StyledProperty<double> FadeProperty =
        AvaloniaProperty.Register<GlassTopBar, double>(nameof(Fade), 26);

    public static readonly StyledProperty<bool> PublishInsetProperty =
        AvaloniaProperty.Register<GlassTopBar, bool>(nameof(PublishInset), true);

    /// <summary>暗化强度倍数（横幅上的顶栏可以略强）。</summary>
    public static readonly StyledProperty<double> DimProperty =
        AvaloniaProperty.Register<GlassTopBar, double>(nameof(Dim), 1.0);

    public double Fade { get => GetValue(FadeProperty); set => SetValue(FadeProperty, value); }
    public bool PublishInset { get => GetValue(PublishInsetProperty); set => SetValue(PublishInsetProperty, value); }
    public double Dim { get => GetValue(DimProperty); set => SetValue(DimProperty, value); }

    /// <summary>
    /// 顶端满模糊段（dp，从页面顶端算）。NaN = 自动：顶栏高于 56dp 时（多行：标题 + 分页 + 筛选），除最后 56dp 外全段满模糊，
    /// 让分页 / 筛选文字下面不透出内容重影；单行顶栏（只有玻璃按钮）整段渐进，与 dock 对称。
    /// </summary>
    public static readonly StyledProperty<double> HoldProperty =
        AvaloniaProperty.Register<GlassTopBar, double>(nameof(Hold), double.NaN);

    public double Hold { get => GetValue(HoldProperty); set => SetValue(HoldProperty, value); }

    private readonly ProgressiveBlur _blur = new() { Edge = BlurEdge.Top, BlurRadius = 12 };

    static GlassTopBar()
    {
        AffectsMeasure<GlassTopBar>(FadeProperty);
        AffectsArrange<GlassTopBar>(HoldProperty);
        VerticalAlignmentProperty.OverrideDefaultValue<GlassTopBar>(VerticalAlignment.Top);
    }

    public GlassTopBar()
    {
        ClipToBounds = false;
        Children.Insert(0, _blur);
    }

    /// <summary>测量 / 截图用：底下那条渐进模糊。</summary>
    public ProgressiveBlur Blur => _blur;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyTint();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty || change.Property == DimProperty) ApplyTint();
        else if (change.Property == BoundsProperty || change.Property == PublishInsetProperty) Publish();
    }

    private void ApplyTint()
    {
        var dark = ActualThemeVariant != ThemeVariant.Light;
        // 与 dock 的暗化同系；顶栏有文字，浅色略强一些（Off 档 ProgressiveBlur 会再自动加深）
        var a = Math.Clamp(Dim, 0, 3);
        _blur.DimColor = dark ? Color.FromArgb((byte)Math.Min(255, 84 * a), 0, 0, 0)
                              : Color.FromArgb((byte)Math.Min(255, 96 * a), 255, 255, 255);
    }

    private void Publish()
    {
        if (!PublishInset || Parent is not Control p) return;
        var reserve = Math.Ceiling(Bounds.Bottom);
        if (Math.Abs(TopBarInset.GetReserve(p) - reserve) > 0.5) TopBarInset.SetReserve(p, reserve);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = 0.0; var h = 0.0;
        foreach (var c in Children)
        {
            if (c == _blur) continue;
            c.Measure(availableSize);
            w = Math.Max(w, c.DesiredSize.Width); h = Math.Max(h, c.DesiredSize.Height);
        }
        _blur.Measure(new Size(double.IsInfinity(availableSize.Width) ? w : availableSize.Width, h + Fade + Margin.Top));
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var c in Children)
            if (c != _blur) c.Arrange(new Rect(finalSize));
        // 模糊从页面顶端（含状态栏 / Margin.Top）铺到下沿 + Fade；不参与点击
        _blur.Arrange(new Rect(-Margin.Left, -Margin.Top, finalSize.Width + Margin.Left + Margin.Right,
            finalSize.Height + Margin.Top + Fade));
        var hold = double.IsNaN(Hold) ? Math.Max(0, finalSize.Height - 56) : Hold;
        _blur.Hold = hold > 0 ? hold + Margin.Top : 0;
        return finalSize;
    }
}
