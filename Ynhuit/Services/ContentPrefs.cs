using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 把 <see cref="UserSettings"/> 里的显示类设置翻译成各页面直接用的判断（集中一处，页面只调这里）。
/// 这些都只在本地生效：服务端没有对应的用户偏好接口（NSFW 过滤也是客户端过滤，服务端照常返回 NSFW 帖子）。
/// </summary>
public static class ContentPrefs
{
    private static UserSettings S => UserSettings.Current;

    /// <summary>显示成人内容关闭时，信息流 / 社区 / 侧栏信息流里不显示 NSFW 帖子。</summary>
    public static bool Visible(PostDto p) => !p.IsNsfw || S.ShowNsfw;

    /// <summary>NSFW 帖子的图片 / 视频封面是否虚化（点一下可查看）。</summary>
    public static bool BlurMedia(PostDto p) => p.IsNsfw && S.BlurNsfw;

    /// <summary>默认视图 = 紧凑：新建的卡片默认用紧凑样式（社区页版主栏仍可临时切换）。</summary>
    public static bool CompactByDefault => S.DefaultView == "紧凑";   // i18n:keep 规范值

    /// <summary>缩略图 = 从不显示：紧凑视图不显示右侧缩略图（卡片视图的大图不受影响）。</summary>
    public static bool ShowThumbnails => S.Thumbnails != "从不显示";   // i18n:keep 规范值

    /// <summary>
    /// 进入视频页 / 全屏查看器时是否自动播放。「仅 Wi-Fi」：客户端拿不到网络类型，按「始终」处理，但低数据模式下不自动播放。
    /// </summary>
    public static bool Autoplay => S.AutoplayMedia switch
    {
        "从不" => false,   // i18n:keep 规范值
        "仅 Wi-Fi" => !S.LowDataMode,   // i18n:keep 规范值
        _ => !S.LowDataMode,
    };

    /// <summary>低数据模式下图片按这个宽度解码（服务端没有缩略图尺寸，只能少占内存，不能少下载）。</summary>
    public const int LowDataDecodeWidth = 480;

    public static readonly string[] CommentSortLabels = { "最佳", "热门", "最新", "最早", "争议", "问答" };   // i18n:keep 规范值

    /// <summary>默认评论排序（中文选项）→ GET posts/{id}/comments?sort= 的值。</summary>
    public static string CommentSortKey => S.DefaultCommentSort switch
    {
        "热门" => "top",   // i18n:keep 规范值
        "最新" => "new",   // i18n:keep 规范值
        "最早" => "old",   // i18n:keep 规范值
        "争议" => "controversial",   // i18n:keep 规范值
        "问答" => "qa",   // i18n:keep 规范值
        _ => "best",
    };

    public static readonly string[] HomeSortLabels = { "热门", "最新", "最佳" };   // i18n:keep 规范值

    /// <summary>首页默认排序 → GET feed/home?sort=hot|new|top（服务端 feed 模块支持）。</summary>
    public static string HomeSortKey => S.HomeSort switch
    {
        "最新" => "new",   // i18n:keep 规范值
        "最佳" => "top",   // i18n:keep 规范值
        _ => "hot",
    };

    /// <summary>字体大小选项 → 字号系数（再乘系统字体缩放，总系数限制在 FontScale.Min~Max）。</summary>
    public static double FontFactor(string label) => label switch
    {
        "小" => 0.8,   // i18n:keep 规范值（2026-12-31：0.9 与默认差距太小，最小档再降）
        "大" => 1.15,   // i18n:keep 规范值
        "特大" => 1.3,   // i18n:keep 规范值
        _ => 1.0,
    };
}
