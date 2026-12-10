using Avalonia;
using Avalonia.Controls;

namespace Duxiva.Controls;

/// <summary>
/// 液态玻璃 Dock（Views/Shell/GlassDock）让出的底部空间。Dock 按屏宽算好尺寸后把「Dock 高度 + 下边距 + 间隙」写进父容器的
/// 可继承属性 <see cref="ReserveProperty"/>；页面里的主滚动区域写 <c>c:DockInset.PadBottom="True"</c>，
/// 底部 Padding 就跟着变化，最后一条内容能滚到 Dock 上方，平时内容从 Dock 下面透过去。
/// </summary>
public static class DockInset
{
    public static readonly AttachedProperty<double> ReserveProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("Reserve", typeof(DockInset), 0, inherits: true);

    public static readonly AttachedProperty<bool> PadBottomProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("PadBottom", typeof(DockInset));

    /// <summary>悬浮按钮（如私聊列表右下角的「新建对话」）：Margin.Bottom = Reserve + Lift，始终浮在 Dock 上方。</summary>
    public static readonly AttachedProperty<double> LiftProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("Lift", typeof(DockInset), double.NaN);

    public static double GetLift(Control c) => c.GetValue(LiftProperty);
    public static void SetLift(Control c, double v) => c.SetValue(LiftProperty, v);

    public static double GetReserve(Control c) => c.GetValue(ReserveProperty);
    public static void SetReserve(Control c, double v) => c.SetValue(ReserveProperty, v);
    public static bool GetPadBottom(Control c) => c.GetValue(PadBottomProperty);
    public static void SetPadBottom(Control c, bool v) => c.SetValue(PadBottomProperty, v);

    static DockInset()
    {
        ReserveProperty.Changed.AddClassHandler<ScrollViewer>((s, _) => Apply(s));
        PadBottomProperty.Changed.AddClassHandler<ScrollViewer>((s, _) => Apply(s));
        ReserveProperty.Changed.AddClassHandler<Control>((c, _) => ApplyLift(c));
        LiftProperty.Changed.AddClassHandler<Control>((c, _) => ApplyLift(c));
    }

    private static void ApplyLift(Control c)
    {
        var lift = GetLift(c);
        if (double.IsNaN(lift)) return;
        var m = c.Margin;
        c.Margin = new Thickness(m.Left, m.Top, m.Right, GetReserve(c) + lift);
    }

    private static void Apply(ScrollViewer s)
    {
        if (!GetPadBottom(s)) return;
        var p = s.Padding;
        s.Padding = new Thickness(p.Left, p.Top, p.Right, GetReserve(s));
    }
}
