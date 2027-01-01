using System;

namespace Ynhuit.Platform;

/// <summary>系统安装器打开本地 APK：Android 平台实现注册（FileProvider + ACTION_VIEW）；无实现返回 false。</summary>
public static class ApkInstaller
{
    public static Func<string, bool>? PlatformInstall { get; set; }

    public static bool Install(string apkPath)
    {
        try { return PlatformInstall?.Invoke(apkPath) ?? false; }
        catch { return false; }
    }
}
