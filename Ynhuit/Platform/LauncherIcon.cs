using System;

namespace Ynhuit.Platform;

/// <summary>
/// 桌面启动图标深/浅切换：Android 用 activity-alias 双入口（深色版默认启用、浅色版默认禁用），
/// 主题变化时由平台实现 enable/disable 对应 alias。桌面/无头无实现，静默跳过。
/// 注意：切换 alias 时桌面图标可能短暂消失或位置变化（各启动器行为不同），真机待验。
/// </summary>
public static class LauncherIcon
{
    /// <summary>平台实现：参数 true=深色版入口、false=浅色版入口。Android 在 Application 里注册。</summary>
    public static Action<bool>? PlatformApply { get; set; }

    private static bool? _appliedDark;

    /// <summary>按当前主题同步桌面图标；同状态重复调用不重复切 alias（避免桌面图标反复闪）。</summary>
    public static void Apply(bool isDark)
    {
        if (_appliedDark == isDark || PlatformApply is null) return;   // 平台未注册时不记账，注册后首次调用仍生效
        _appliedDark = isDark;
        try { PlatformApply.Invoke(isDark); }
        catch { /* 平台切换失败不挡主题切换 */ }
    }
}
