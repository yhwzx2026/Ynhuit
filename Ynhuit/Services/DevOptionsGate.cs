namespace Ynhuit.Services;

/// <summary>
/// 开发者选项门（2026-12-17，2026-12-19 修）：Debug/Release 都默认隐藏，
/// 设置里连点版本号 5 次解锁，解锁持久化；开发者页内开关关闭重新隐藏。
/// </summary>
public static class DevOptionsGate
{
    public const int TapsToUnlock = 5;
    private static int _taps;

    public static bool IsVisible => UserSettings.Current.DeveloperOptionsUnlocked;

    /// <summary>点一次版本号。返回还差几次解锁；0 = 已解锁（本次或此前）。</summary>
    public static int TapVersion()
    {
        if (UserSettings.Current.DeveloperOptionsUnlocked) return 0;
        _taps++;
        if (_taps >= TapsToUnlock)
        {
            _taps = 0;
            UserSettings.Current.DeveloperOptionsUnlocked = true;
            return 0;
        }
        return TapsToUnlock - _taps;
    }

    /// <summary>关闭开发者选项：重新隐藏（连点计数清零，须再连点 5 次）。</summary>
    public static void Lock()
    {
        _taps = 0;
        UserSettings.Current.DeveloperOptionsUnlocked = false;
    }

    /// <summary>探针用：清零连点计数（不动持久化解锁定）。</summary>
    public static void ResetTapsForProbe() => _taps = 0;
}
