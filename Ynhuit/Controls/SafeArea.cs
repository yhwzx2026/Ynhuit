using System;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;

namespace Ynhuit.Controls;

/// <summary>
/// 全出血页面（社区主页、个人主页）把横幅画到状态栏下面：
/// MainView 不再给这类页面让出顶部安全区，而是把状态栏高度写进可继承的 TopInset，
/// 页面里需要避让的元素用下面两个附加属性声明「状态栏以下」的尺寸。
/// </summary>
public static class SafeArea
{
    /// <summary>状态栏高度（可继承，由 MainView 设置；非全出血页面为 0）。</summary>
    public static readonly AttachedProperty<double> TopInsetProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("TopInset", typeof(SafeArea), inherits: true);

    /// <summary>元素在状态栏以下的高度：实际 Height = 值 + TopInset（横幅用）。</summary>
    public static readonly AttachedProperty<double> HeightBelowStatusBarProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("HeightBelowStatusBar", typeof(SafeArea), double.NaN);

    /// <summary>元素的顶部外边距（状态栏以下）：实际 Margin.Top = 值 + TopInset（悬浮顶栏用）。</summary>
    public static readonly AttachedProperty<double> TopMarginProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("TopMargin", typeof(SafeArea), double.NaN);

    /// <summary>冷启动首帧用的状态栏高度（Avalonia 单位；安卓上与 dp 相同）。
    /// 平台的 SafeAreaPadding 首帧常为 0、真实值随后才到：首帧先按这个值让出，顶栏就不会
    /// 先贴顶再下沉。来源：安卓 MainActivity 同步读的状态栏高度（首次启动也有效），或
    /// 上次真实值的磁盘缓存（safe-area.txt）。真实值到达后由 MainView 记下（RememberTop）。</summary>
    public static double InitialTop { get; private set; } = LoadCachedTop();

    /// <summary>系统状态栏高度的权威值（dp）：只由 MainActivity 每次实测
    /// <c>status_bar_height</c> dimen 写进，永不从磁盘缓存读。
    /// 冷启动下沉（2026-12-08 用户真机，整页低约 73dp）就是某个环节的 top 比它大得多：
    /// 脏 insets（p.Top 瞬态值）或脏缓存（RememberTop 记过脏值）都会让页面整体下沉，
    /// 而顶栏守卫拿 PageTop（同一个 top 算出来的）对比，量不到误差。ApplySafeArea
    /// 用这个权威值校验 top，差太多就不用脏值。</summary>
    public static double? SystemStatusBarHeight { get; private set; }

    /// <summary>MainActivity 实测状态栏高度后调用（OnCreate / OnResume）：同时更新
    /// 首帧用的 InitialTop 与权威值 SystemStatusBarHeight。</summary>
    public static void SetSystemStatusBarHeight(double v)
    {
        if (v <= 0 || v >= 500) return;
        SystemStatusBarHeight = v;
        SetInitialTop(v);
    }

    /// <summary>安卓 MainActivity 在 OnCreate 里同步读到的状态栏高度（dp）。</summary>
    public static void SetInitialTop(double v)
    {
        if (v <= 0 || v >= 500) return;
        if (Math.Abs(v - InitialTop) < 0.5) return;
        InitialTop = v;
        InitialTopChanged?.Invoke();
    }

    /// <summary>InitialTop 变了（MainActivity 重读状态栏高度）：MainView 重算安全区。</summary>
    public static event Action? InitialTopChanged;

    /// <summary>记下真实的状态栏高度（下次冷启动首帧用）。变化小于 0.5 时不写盘。</summary>
    public static void RememberTop(double v)
    {
        if (v <= 0 || v >= 500 || Math.Abs(v - InitialTop) < 0.5) return;
        InitialTop = v;
        try { Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!); File.WriteAllText(CachePath, v.ToString(CultureInfo.InvariantCulture)); } catch { }
    }

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "safe-area.txt");

    private static double LoadCachedTop()
    {
        try
        {
            var s = File.ReadAllText(CachePath);
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && v < 500) return v;
        }
        catch { }
        return 0;
    }

    public static double GetTopInset(Control c) => c.GetValue(TopInsetProperty);
    public static void SetTopInset(Control c, double v) => c.SetValue(TopInsetProperty, v);
    public static double GetHeightBelowStatusBar(Control c) => c.GetValue(HeightBelowStatusBarProperty);
    public static void SetHeightBelowStatusBar(Control c, double v) => c.SetValue(HeightBelowStatusBarProperty, v);
    public static double GetTopMargin(Control c) => c.GetValue(TopMarginProperty);
    public static void SetTopMargin(Control c, double v) => c.SetValue(TopMarginProperty, v);

    static SafeArea()
    {
        TopInsetProperty.Changed.AddClassHandler<Control>((c, _) => Apply(c));
        HeightBelowStatusBarProperty.Changed.AddClassHandler<Control>((c, _) => Apply(c));
        TopMarginProperty.Changed.AddClassHandler<Control>((c, _) => Apply(c));
    }

    private static void Apply(Control c)
    {
        var inset = GetTopInset(c);
        var h = GetHeightBelowStatusBar(c);
        if (!double.IsNaN(h)) c.Height = h + inset;
        var t = GetTopMargin(c);
        if (!double.IsNaN(t)) c.Margin = new Thickness(c.Margin.Left, t + inset, c.Margin.Right, c.Margin.Bottom);
    }
}
