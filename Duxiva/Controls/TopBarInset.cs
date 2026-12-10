using Avalonia;
using Avalonia.Controls;

namespace Duxiva.Controls;

/// <summary>
/// 透明顶栏（<see cref="Glass.GlassTopBar"/>）让出的顶部空间，对应底部的 <see cref="DockInset"/>。
/// 顶栏量好自身下沿后把它写进父容器的可继承属性 <see cref="ReserveProperty"/>；页面主滚动区写
/// <c>c:TopBarInset.PadTop="True"</c>，顶部 Padding 跟着变化：第一条内容从顶栏下方开始，滚动时内容从顶栏下面透过去。
/// 下拉刷新（PullRefresh）也读这个值，让刷新圈从顶栏下沿出现。
/// </summary>
public static class TopBarInset
{
    public static readonly AttachedProperty<double> ReserveProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("Reserve", typeof(TopBarInset), 0, inherits: true);

    public static readonly AttachedProperty<bool> PadTopProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("PadTop", typeof(TopBarInset));

    public static double GetReserve(Control c) => c.GetValue(ReserveProperty);
    public static void SetReserve(Control c, double v) => c.SetValue(ReserveProperty, v);
    public static bool GetPadTop(Control c) => c.GetValue(PadTopProperty);
    public static void SetPadTop(Control c, bool v) => c.SetValue(PadTopProperty, v);

    static TopBarInset()
    {
        ReserveProperty.Changed.AddClassHandler<ScrollViewer>((s, _) => Apply(s));
        PadTopProperty.Changed.AddClassHandler<ScrollViewer>((s, _) => Apply(s));
    }

    private static void Apply(ScrollViewer s)
    {
        if (!GetPadTop(s)) return;
        var p = s.Padding;
        s.Padding = new Thickness(p.Left, GetReserve(s), p.Right, p.Bottom);
    }
}
