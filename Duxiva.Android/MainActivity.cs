using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using Duxiva.Controls;
using Duxiva.Platform;

namespace Duxiva.Android;

[Activity(
    Name = "com.ynhuit.app.MainActivity",
    Label = "Ynhuit",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@mipmap/ic_launcher",
    RoundIcon = "@mipmap/ic_launcher_round",
    MainLauncher = true,
    // 软键盘：窗口不平移，由 MainView 读 InputPane 自己把页面抬到键盘上方
    WindowSoftInputMode = SoftInput.AdjustResize,
    // 旋转、分屏、折叠屏展开、深浅色切换都由 Avalonia 重新布局，不重建 Activity。
    // 不包含 FontScale：系统字体大小变化时重建 Activity，OnCreate 里重新读取系数。
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
public class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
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
            Controls.SafeArea.SetInitialTop(Resources.GetDimensionPixelSize(sbId.Value) / density);
        base.OnCreate(savedInstanceState);
    }
}
