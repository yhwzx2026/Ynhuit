using Ynhuit.Services;

namespace Ynhuit.Controls.Motion;

/// <summary>
/// 动效偏好：只跟用户「减少动态效果」开关走（2026-12-24 与液态玻璃档位解绑）。
/// 此前 Reduced = 减少动效 || 玻璃 Off，而启动强制玻璃 Off（App.axaml.cs），
/// 于是果冻形变/点赞动画/底部弹窗弹入/侧栏弹簧/提示淡入永远被砍——玻璃是
/// 材质档位，不该连带关动效。截图 / 测试可用 <see cref="ForceReduced"/> 强制。
/// </summary>
public static class MotionPrefs
{
    /// <summary>null = 跟随设置；true / false = 强制。</summary>
    public static bool? ForceReduced { get; set; }

    /// <summary>减少动态效果：强制值 → 设置 › 减少动态效果。</summary>
    public static bool Reduced => ForceReduced ?? UserSettings.Current.ReduceMotion;
}
