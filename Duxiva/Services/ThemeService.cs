using System;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Duxiva.Services;

/// <summary>自定义主题变体。「暗黑」= 纯黑背景（OLED），未覆盖的资源回退到 Dark。</summary>
public static class DxThemeVariants
{
    public static ThemeVariant Amoled { get; } = new("Amoled", ThemeVariant.Dark);
}

/// <summary>
/// 全局深/浅色：设置页「自动深色模式 / 深色模式 / 深色主题」写这里，MainView 订阅 Changed 切换 ThemeVariantScope。
/// 自动模式跟随系统（PlatformSettings），系统主题变化时实时更新。
/// </summary>
public partial class ThemeService : ObservableObject
{
    public const string NightTheme = "夜晚";   // i18n:keep 规范值
    public const string AmoledTheme = "暗黑";   // i18n:keep 规范值

    public ThemeService()
    {
        if (Application.Current?.PlatformSettings is { } ps)
            ps.ColorValuesChanged += (_, _) => { if (AutoDarkMode) Notify(); };
    }

    /// <summary>跟随系统。</summary>
    [ObservableProperty] public partial bool AutoDarkMode { get; set; } = true;

    /// <summary>手动深色（仅在 AutoDarkMode 关闭时生效）。</summary>
    [ObservableProperty] public partial bool DarkMode { get; set; } = true;

    /// <summary>深色主题：夜晚（默认深灰）/ 暗黑（纯黑）。</summary>
    [ObservableProperty] public partial string DarkTheme { get; set; } = NightTheme;

    /// <summary>系统当前是否为深色；拿不到平台设置（如无头测试）时视为深色，与截图一致。</summary>
    public static bool SystemIsDark =>
        Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant != PlatformThemeVariant.Light;

    public bool IsDark => AutoDarkMode ? SystemIsDark : DarkMode;

    public ThemeVariant Variant => !IsDark ? ThemeVariant.Light
        : DarkTheme == AmoledTheme ? DxThemeVariants.Amoled
        : ThemeVariant.Dark;

    public event EventHandler? Changed;

    partial void OnAutoDarkModeChanged(bool value)
    {
        // 关闭自动时以当前外观为起点，避免一关就跳色
        if (!value) DarkMode = SystemIsDark;
        Notify();
    }

    partial void OnDarkModeChanged(bool value) => Notify();
    partial void OnDarkThemeChanged(string value) => Notify();

    private void Notify()
    {
        OnPropertyChanged(nameof(IsDark));
        OnPropertyChanged(nameof(Variant));
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
