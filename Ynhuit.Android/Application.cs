using System;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Ynhuit.Controls;
using Ynhuit.Platform;

namespace Ynhuit.Android
{
    [Application]
    public class Application : AvaloniaAndroidApplication<App>
    {
        protected Application(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
        {
        }

        protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        {
            // 系统字体缩放要在 App.Initialize（加载 XAML）之前确定
            FontScale.SetSystemScale(Resources?.Configuration?.FontScale ?? 1f);
            // 物理按压反馈（轻震动）：把 Android Vibrator 实现挂到共享代码的 Haptics.PlatformFactory，
            // App.Initialize 在加载 XAML 前注册（MainActivity.OnCreate 里也会先行注册一次）。
            // 注意：AndroidManifest 须声明 android.permission.VIBRATE（normal 权限，安装即授予），
            // 否则 Vibrator 调用会被系统拒绝；实现里已包 try/catch，缺权限时静默无震动、不崩溃。
            Haptics.PlatformFactory = () => new AndroidHapticFeedback(this);
            // 视频播放器：共用一个系统 WebView 宿主（NativeControlHost + Android.Webkit.WebView），
            // 点哪张视频卡就挂哪张；桌面/无头没有宿主，点播放时走“外部打开”兜底。
            Ynhuit.Services.VideoPlayerPool.Current.PlatformFactory = () => new AndroidVideoWebViewHost();
            // ML Kit 端侧翻译（可选项）：只挂工厂，用户选了引擎点测试才下载模型，启动不碰。
            Ynhuit.Services.OnDeviceTranslate.PlatformFactory = () => new MlKitTranslator();
            // 桌面启动图标随主题深/浅切换：enable 对应 activity-alias、disable 另一个。
            // DONT_KILL_APP 避免切 alias 把正在运行的进程杀掉；桌面图标可能短暂消失/移位（启动器行为，真机待验）。
            Ynhuit.Platform.LauncherIcon.PlatformApply = isDark =>
            {
                var pm = PackageManager;
                if (pm is null || PackageName is null) return;
                void SetAlias(string name, bool enabled) => pm.SetComponentEnabledSetting(
                    new ComponentName(PackageName, name),
                    enabled ? global::Android.Content.PM.ComponentEnabledState.Enabled
                            : global::Android.Content.PM.ComponentEnabledState.Disabled,
                    global::Android.Content.PM.ComponentEnableOption.DontKillApp);
                // 先启用目标再禁用另一个，避免瞬间无 launcher 入口
                SetAlias(isDark ? "com.ynhuit.duxiva.MainActivityDark" : "com.ynhuit.duxiva.MainActivityLight", true);
                SetAlias(isDark ? "com.ynhuit.duxiva.MainActivityLight" : "com.ynhuit.duxiva.MainActivityDark", false);
            };
            // 应用内更新：下载校验后的 APK 交系统安装器（FileProvider 授权读）
            Ynhuit.Platform.ApkInstaller.PlatformInstall = apkPath =>
            {
                var file = new Java.IO.File(apkPath);
                var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(this, "com.ynhuit.duxiva.fileprovider", file);
                var intent = new Intent(Intent.ActionView);
                intent.SetDataAndType(uri, "application/vnd.android.package-archive");
                intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.GrantReadUriPermission);
                StartActivity(intent);
                return true;
            };
            // 默认字体 = 打包的 Noto Sans SC 子集，回退链见 Ynhuit/Platform/FontSetup.cs
            return base.CustomizeAppBuilder(builder)
            .WithInterFont()
            .UseYnhuitFonts();
        }

        /// <summary>
        /// 轻震动（Android 系统 Vibrator）。Tick = EffectClick，Confirm = EffectHeavyClick（API 29+，
        /// <see cref="VibrationEffect.CreatePredefined"/>）；API 29 以下回落 Vibrate(10) / Vibrate(25)。
        /// Vibrator 在首次触发时才解析（Application Context 长期持有，不泄漏 Activity）；
        /// 无马达、缺 VIBRATE 权限、厂商 ROM 异常时静默跳过，绝不抛到 UI。
        /// </summary>
        private sealed class AndroidHapticFeedback : IHapticFeedback
        {
            private readonly Context _context;
            private Vibrator? _vibrator;
            private bool _resolved;

            public AndroidHapticFeedback(Context context) => _context = context;

            public void Tick() => Vibrate(VibrationEffect.EffectClick, 10);

            public void Confirm() => Vibrate(VibrationEffect.EffectHeavyClick, 25);

            private void Vibrate(int predefinedEffect, long fallbackMs)
            {
                try
                {
                    if (!_resolved)
                    {
                        _resolved = true;
                        _vibrator = _context.GetSystemService(Context.VibratorService) as Vibrator;
                    }
                    if (_vibrator is null || !_vibrator.HasVibrator) return;
                    if (OperatingSystem.IsAndroidVersionAtLeast(29))
                    {
                        using var effect = VibrationEffect.CreatePredefined(predefinedEffect);
                        _vibrator.Vibrate(effect);
                    }
                    else
                    {
#pragma warning disable CA1422, CS0618 // Vibrate(long) 是 API 29 以下唯一的回落路径
                        _vibrator.Vibrate(fallbackMs);
#pragma warning restore CA1422, CS0618
                    }
                }
                catch { /* 无马达 / 缺权限 / 厂商 ROM 异常：静默 */ }
            }
        }
    }
}
