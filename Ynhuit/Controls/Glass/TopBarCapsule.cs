using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Metadata;
using Avalonia.Media;
using Avalonia.VisualTree;
using Ynhuit.Platform;
using Ynhuit.Services;

namespace Ynhuit.Controls.Glass;

/// <summary>
/// 顶栏尺寸口径（2026-12-15 用户：右上三钮相融成胶囊；同日真机反馈胶囊上下
/// 边间距太宽显胖，要求缩窄）：胶囊高 Chrome(48)，最小字号档（小，0.9）= 43.2，
/// 比 dock 胶囊 Chrome(56)/50.4 矮一圈；其他档位同走 FontScale.Chrome 缩放。
/// </summary>
public static class TopBarChrome
{
    /// <summary>顶栏圆钮直径 / 胶囊高（缩窄后 Chrome(48)，最小档 43.2）。</summary>
    public static double Diameter => FontScale.Chrome(48);

    /// <summary>胶囊内单格宽：比直径略窄，三格等距（最小档 39.6，总宽 118.8）。</summary>
    public static double CellWidth => FontScale.Chrome(44);

    /// <summary>顶栏图标（随胶囊缩窄调小，Chrome(20)，最小档 18）。</summary>
    public static double IconSize => FontScale.Chrome(20);

    /// <summary>单圆钮：宽高 = Diameter（附带把模板里的 PathIcon 缩到 IconSize）。</summary>
    public static readonly AttachedProperty<bool> DiameterProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Diameter", typeof(TopBarChrome));

    /// <summary>左胶囊 / 搜索框：高 = Diameter，圆角 = 半高。</summary>
    public static readonly AttachedProperty<bool> HeightToDockProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("HeightToDock", typeof(TopBarChrome));

    public static bool GetDiameter(Control c) => c.GetValue(DiameterProperty);
    public static void SetDiameter(Control c, bool v) => c.SetValue(DiameterProperty, v);
    public static bool GetHeightToDock(Control c) => c.GetValue(HeightToDockProperty);
    public static void SetHeightToDock(Control c, bool v) => c.SetValue(HeightToDockProperty, v);

    /// <summary>旧布局尺寸（设置关闭新版顶栏时恢复）：Diameter 默认 48、HeightToDock 按元素写。</summary>
    public static readonly AttachedProperty<double> OldSizeProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("OldSize", typeof(TopBarChrome), 48);

    /// <summary>旧尺寸是否走 Chrome 缩放（主页旧菜单/搜索胶囊是 Chrome(48)，其余写死值）。</summary>
    public static readonly AttachedProperty<bool> OldChromeProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("OldChrome", typeof(TopBarChrome));

    public static double GetOldSize(Control c) => c.GetValue(OldSizeProperty);
    public static void SetOldSize(Control c, double v) => c.SetValue(OldSizeProperty, v);
    public static bool GetOldChrome(Control c) => c.GetValue(OldChromeProperty);
    public static void SetOldChrome(Control c, bool v) => c.SetValue(OldChromeProperty, v);

    /// <summary>新版顶栏布局开关（设置，默认开）。</summary>
    public static bool Enabled => UserSettings.Current.NewTopBarLayout;

    /// <summary>只在新版顶栏布局时显示（旧布局整套保留在 XAML，开关切换即时生效）。</summary>
    public static readonly AttachedProperty<bool> ShowNewProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("ShowNew", typeof(TopBarChrome));

    /// <summary>只在旧版顶栏布局时显示。</summary>
    public static readonly AttachedProperty<bool> ShowOldProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("ShowOld", typeof(TopBarChrome));

    public static bool GetShowNew(Control c) => c.GetValue(ShowNewProperty);
    public static void SetShowNew(Control c, bool v) => c.SetValue(ShowNewProperty, v);
    public static bool GetShowOld(Control c) => c.GetValue(ShowOldProperty);
    public static void SetShowOld(Control c, bool v) => c.SetValue(ShowOldProperty, v);

    static TopBarChrome()
    {
        DiameterProperty.Changed.AddClassHandler<Control>((c, e) => OnFlag(c, e.NewValue is true));
        HeightToDockProperty.Changed.AddClassHandler<Control>((c, e) => OnFlag(c, e.NewValue is true));
        ShowNewProperty.Changed.AddClassHandler<Control>((c, e) => OnFlag(c, e.NewValue is true));
        ShowOldProperty.Changed.AddClassHandler<Control>((c, e) => OnFlag(c, e.NewValue is true));
    }

    private static readonly HashSet<Control> Hooked = new();

    private static void OnFlag(Control c, bool on)
    {
        if (!on) return;
        Apply(c);
        if (!Hooked.Add(c)) return;
        // 字号档变化时 MainView 会重建页面，但控件存活期间也要跟随；detach 时退订防泄漏。
        EventHandler handler = (_, _) => Apply(c);
        System.ComponentModel.PropertyChangedEventHandler settingsHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(UserSettings.NewTopBarLayout)) Apply(c);
        };
        c.AttachedToVisualTree += (_, _) =>
        {
            FontScale.Changed += handler;
            UserSettings.Current.PropertyChanged += settingsHandler;
            Apply(c);
        };
        c.DetachedFromVisualTree += (_, _) =>
        {
            FontScale.Changed -= handler;
            UserSettings.Current.PropertyChanged -= settingsHandler;
        };
        // 模板（GlassIconButton 里的 PathIcon）在 attach 后才建好，布局一轮后再补图标尺寸。
        c.LayoutUpdated += (_, _) => ApplyIcon(c);
    }

    private static void Apply(Control c)
    {
        var on = Enabled;
        if (GetShowNew(c)) c.IsVisible = on;
        if (GetShowOld(c)) c.IsVisible = !on;
        var old = GetOldChrome(c) ? FontScale.Chrome(GetOldSize(c)) : GetOldSize(c);
        var d = on ? Diameter : old;
        if (GetDiameter(c))
        {
            c.Width = d;
            c.Height = d;
            // 旧布局圆钮 Margin -2（布局槽 44）；新布局直径即槽宽
            c.Margin = on ? new Thickness(0) : new Thickness(-2);
            ApplyIcon(c);
        }
        if (GetHeightToDock(c))
        {
            c.Height = d;
            if (c is Border b) b.CornerRadius = new CornerRadius(d / 2);
            else if (c is Button btn) btn.CornerRadius = new CornerRadius(d / 2);
        }
    }

    private static void ApplyIcon(Control c)
    {
        if (!GetDiameter(c)) return;
        var s = Enabled ? IconSize : 22;
        foreach (var icon in c.GetVisualDescendants())
            if (icon is PathIcon p && (Math.Abs(p.Width - s) > 0.01 || Math.Abs(p.Height - s) > 0.01))
            {
                p.Width = s;
                p.Height = s;
            }
    }
}

/// <summary>
/// 顶栏右上按钮胶囊：原来三个独立玻璃圆钮相融成一个胶囊底（高 = Diameter，
/// 端圆 = 半高），图标在胶囊内等距，点按热区各自独立（每格一个 dx-bare Button，
/// 透明底盖满整格）。用法：子元素直接放 Button（Classes="dx-bare"，内容 PathIcon），
/// 尺寸由本控件统一写（格宽 CellWidth、高 Diameter、图标 IconSize），XAML 里别再写尺寸。
/// 隐藏的按钮不占格（个人主页搜索/分享未加载时胶囊自动变窄）。
/// </summary>
public class TopBarCapsule : Panel
{
    private readonly LiquidGlass _glass = new()
    {
        CornerRadius = new CornerRadius(999),
        Refraction = 0.8,
        Profile = LensProfile.Standard,
        ShadowOpacity = 0.7,
        IsHitTestVisible = false,
    };

    [Content]
    public Avalonia.Controls.Controls Buttons => Children;

    public TopBarCapsule()
    {
        Children.Add(_glass);
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        ApplySizes();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        FontScale.Changed += OnFontScaleChanged;
        ApplySizes();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        FontScale.Changed -= OnFontScaleChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnFontScaleChanged(object? sender, EventArgs e)
    {
        ApplySizes();
        InvalidateMeasure();
    }

    private void ApplySizes()
    {
        var d = TopBarChrome.Diameter;
        var cell = TopBarChrome.CellWidth;
        var icon = TopBarChrome.IconSize;
        Height = d;
        // 圆弧同心（用户 2026-12-15）：首格内容圆心 = 胶囊左端弧圆心、末格 = 右端弧圆心。
        // 格宽 cell < 直径 d，格心离端边 cell/2 < d/2，首格右移、末格左移 (d-cell)/2；
        // 放大镜字形圆心不在图标盒中心（Phosphor 256 画布圆心 112,112，偏左上 16/256），再补该偏移。
        var visible = Children.OfType<Button>().Where(b => b.IsVisible).ToList();
        var endShift = (d - cell) / 2;
        Geometry? magnifier = null;
        if (Application.Current?.TryFindResource("Ph.MagnifyingGlass", out var mg) == true) magnifier = mg as Geometry;
        for (var i = 0; i < visible.Count; i++)
        {
            var b = visible[i];
            double dx = visible.Count < 2 ? 0 : i == 0 ? endShift : i == visible.Count - 1 ? -endShift : 0;
            double dy = 0;
            if (b.Content is PathIcon mp && magnifier is not null && ReferenceEquals(mp.Data, magnifier))
            {
                var glyph = icon * 16.0 / 256.0;
                dx += glyph; dy += glyph;
            }
            if (b.Content is Control content)
                content.RenderTransform = dx == 0 && dy == 0 ? null : new TranslateTransform(dx, dy);
        }
        foreach (var child in Children)
        {
            if (child is not Button b) continue;
            b.Width = cell;
            b.Height = d;
            b.Margin = new Thickness(0);
            b.Padding = new Thickness(0);
            b.CornerRadius = new CornerRadius(d / 2);
            // 呼吸遮罩会溢出胶囊端圆，只留缩放反馈
            BreathFeedback.SetOverlay(b, false);
            if (b.Content is PathIcon p) { p.Width = icon; p.Height = icon; }
            // 头像格（帖子详情右端）：圆头像 Chrome(30)，在胶囊内居中
            else if (b.Content is Border avatar)
            {
                var a = FontScale.Chrome(30);
                avatar.Width = a;
                avatar.Height = a;
                avatar.CornerRadius = new CornerRadius(a / 2);
                avatar.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
                avatar.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            }
        }
    }

    private int VisibleCount()
    {
        var n = 0;
        foreach (var child in Children)
            if (child is Button b && b.IsVisible) n++;
        return n;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        ApplySizes();
        var w = VisibleCount() * TopBarChrome.CellWidth;
        var h = TopBarChrome.Diameter;
        foreach (var child in Children)
            if (child is Button b && b.IsVisible)
                b.Measure(new Size(TopBarChrome.CellWidth, h));
        _glass.Measure(new Size(w, h));
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _glass.Arrange(new Rect(finalSize));
        var cell = TopBarChrome.CellWidth;
        var x = 0.0;
        foreach (var child in Children)
        {
            if (child is not Button b) continue;
            if (!b.IsVisible)
            {
                b.Arrange(new Rect(x, 0, 0, finalSize.Height));
                continue;
            }
            b.Arrange(new Rect(x, 0, cell, finalSize.Height));
            x += cell;
        }
        return finalSize;
    }
}
