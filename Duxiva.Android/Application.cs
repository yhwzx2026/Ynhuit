using System;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Duxiva.Controls;
using Duxiva.Platform;

namespace Duxiva.Android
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
            // 默认字体 = 打包的 Noto Sans SC 子集，回退链见 Duxiva/Platform/FontSetup.cs
            return base.CustomizeAppBuilder(builder)
            .WithInterFont()
            .UseDuxivaFonts();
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
