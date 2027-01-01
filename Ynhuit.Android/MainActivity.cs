using System;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using Ynhuit.Controls;
using Ynhuit.Platform;

namespace Ynhuit.Android;

[Activity(
    Name = "com.ynhuit.duxiva.MainActivity",
    Label = "Ynhuit",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@mipmap/ic_launcher",
    RoundIcon = "@mipmap/ic_launcher_round",
    // 桌面入口走 AndroidManifest 的 activity-alias 双入口（深/浅图标随主题切换），本体不是 launcher
    MainLauncher = false,
    Exported = true,
    // 软键盘：窗口不平移，由 MainView 读 InputPane 自己把页面抬到键盘上方
    WindowSoftInputMode = SoftInput.AdjustResize,
    // 旋转、分屏、折叠屏展开、深浅色切换都由 Avalonia 重新布局，不重建 Activity。
    // 不包含 FontScale：系统字体大小变化时重建 Activity，OnCreate 里重新读取系数。
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
public class MainActivity : AvaloniaMainActivity
{
    /// <summary>当前 Activity（视频全屏等必须拿到 Activity 才能做的事走这里；弱引用，不长期持有）。</summary>
    private static WeakReference<MainActivity>? _currentRef;
    public static MainActivity? Current =>
        _currentRef is not null && _currentRef.TryGetTarget(out var a) ? a : null;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        _currentRef = new WeakReference<MainActivity>(this);
        // 物理按压反馈（轻震动）：尽早注册 Android Vibrator 实现（工厂在 Application.CustomizeAppBuilder
        // 里已挂到 Haptics.PlatformFactory；App.Initialize 里还会再确认一次）。base.OnCreate 之前注册，
        // 首帧可点按时震动已就绪；Haptics.Register 只接受首个真实实现，重复注册无操作。
        if (Haptics.Current is NoOpHapticFeedback
            && Haptics.PlatformFactory?.Invoke() is { } haptics)
            Haptics.Register(haptics);
        // 系统「字体大小」（Avalonia 只按屏幕密度缩放，不读 fontScale）
        FontScale.SetSystemScale(Resources?.Configuration?.FontScale ?? 1f);
        // 冷启动首帧状态栏高度：Avalonia 的 SafeAreaPadding 首帧常为 0、真实值随后才到，
        // 顶栏会先贴顶再下沉。OnCreate 里同步读系统状态栏高度（dp；Avalonia 单位与 dp 相同），
        // 让 MainView 首帧就按正确值让出；真实 insets 到达后与之相同，不再跳变。
        var sbId = Resources?.GetIdentifier("status_bar_height", "dimen", "android");
        if (sbId is > 0 && Resources is not null && Resources.DisplayMetrics?.Density is { } density && density > 0)
            Controls.SafeArea.SetSystemStatusBarHeight(Resources.GetDimensionPixelSize(sbId.Value) / density);
        base.OnCreate(savedInstanceState);
    }

    protected override void OnDestroy()
    {
        if (Current == this) _currentRef = null;
        base.OnDestroy();
    }

    protected override void OnResume()
    {
        base.OnResume();
        // 回到前台时重读一次状态栏高度：OnCreate 里那次若因 Resources 未就绪读失败，
        // InitialTop 会一直沿用磁盘缓存的旧值、页面整体下沉；MainView 在 Activated 里
        // 重算安全区时会用上这个新值。
        var sbId = Resources?.GetIdentifier("status_bar_height", "dimen", "android");
        if (sbId is > 0 && Resources is not null && Resources.DisplayMetrics?.Density is { } density && density > 0)
            Controls.SafeArea.SetSystemStatusBarHeight(Resources.GetDimensionPixelSize(sbId.Value) / density);
    }
}
