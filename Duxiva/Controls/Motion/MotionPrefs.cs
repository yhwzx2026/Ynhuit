using Duxiva.Services;

namespace Duxiva.Controls.Motion;

/// <summary>
/// 动效偏好：液态玻璃档位为 Off（用户手动关闭，或系统「减少透明度 / 高对比度 / 省电」自动降级）时视为「减少动态效果」，
/// 微交互退化为直接变色 + 数字更新。截图 / 测试可用 <see cref="ForceReduced"/> 强制。
/// </summary>
public static class MotionPrefs
{
    /// <summary>null = 跟随设置；true / false = 强制。</summary>
    public static bool? ForceReduced { get; set; }

    /// <summary>减少动态效果：强制值 → 设置 › 减少动态效果 → 玻璃档位 Off。</summary>
    public static bool Reduced => ForceReduced ?? (UserSettings.Current.ReduceMotion || GlassSettings.Current.Effective == GlassQuality.Off);
}
