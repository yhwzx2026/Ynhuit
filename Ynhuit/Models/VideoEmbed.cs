namespace Ynhuit.Models;

/// <summary>视频来源平台（帖子正文里的视频链接解析结果）。</summary>
public enum VideoPlatform
{
    Bilibili,
    YouTube,
    Niconico,
    AcFun,
}

/// <summary>
/// 帖子正文里的一个视频嵌入（<see cref="Services.VideoLinkParser"/> 的解析结果）。
/// EmbedUrl 为 null 时不能站内播放（b23.tv 短链还没解析出 BV 号）：卡片先显示兜底图 + 播放键，
/// 点播放时现解析；解析失败才进失败态（同样兜底图），点播放键可重试。
/// </summary>
public sealed class VideoEmbed
{
    public VideoEmbed(VideoPlatform platform, string? videoId, string? shortCode, string originalUrl, int part = 0)
    {
        Platform = platform;
        VideoId = videoId;
        ShortCode = shortCode;
        OriginalUrl = originalUrl;
        Part = part;
    }

    public VideoPlatform Platform { get; }
    /// <summary>B 站 BV 号 / YouTube 视频 id / niconico 的 sm·nm·so 号 / AcFun 数字号；b23.tv 短链未解析出来时为 null。</summary>
    public string? VideoId { get; private set; }
    /// <summary>b23.tv 短链码（仅 B 站短链有）；已解析出 BV 号后仍保留，供“外部打开”与去重用。</summary>
    public string? ShortCode { get; }
    /// <summary>正文里的原始链接（复制正文时原样保留；“外部打开”也用它）。</summary>
    public string OriginalUrl { get; }
    /// <summary>AcFun 分 P（ac123_2 / part=2）；0 = 无分 P。其他平台恒 0。</summary>
    public int Part { get; }
    /// <summary>b23.tv 短链、还没解析出 BV 号。</summary>
    public bool NeedsResolution => VideoId is null && ShortCode is not null;
    /// <summary>短链解析已试过一次（后台只试一次，避免列表滚动时反复请求；点播放时可带重试再试）。</summary>
    public bool ResolutionAttempted { get; private set; }
    /// <summary>清掉已试标记（点播放重试解析时用）。</summary>
    internal void ResetResolutionAttempt() => ResolutionAttempted = false;
    /// <summary>播放器地址（VideoId 为 null 时为 null，不能站内播放）。autoplay 只在用户点了播放、真正挂载时才生效。</summary>
    public string? EmbedUrl => VideoId is null ? null : Platform switch
    {
        VideoPlatform.Bilibili => $"https://player.bilibili.com/player.html?bvid={VideoId}&autoplay=1&high_quality=1",
        VideoPlatform.YouTube => $"https://www.youtube.com/embed/{VideoId}?autoplay=1&rel=0",
        // niconico 官方嵌入页（2026-12-17 实测 embed.nicovideo.jp/watch/sm9 未登录 200）。
        VideoPlatform.Niconico => $"https://embed.nicovideo.jp/watch/{VideoId}",
        // AcFun 无官方外链播放器：卡内 WebView 加载移动分享页（实测 www 链接移动 UA 跳
        // m.acfun.cn/v/?ac=数字、分 P 跳 &part=N，页面带播放器与封面 JSON）。
        _ => Part > 0
            ? $"https://m.acfun.cn/v/?ac={VideoId}&part={Part}"
            : $"https://m.acfun.cn/v/?ac={VideoId}",
    };
    /// <summary>预览缩略图：YouTube 有固定格式的静态缩略图；B 站是视频页解析到的封面（CoverUrl，取不到时 null 走兜底图）。</summary>
    public string? ThumbnailUrl => Platform switch
    {
        VideoPlatform.YouTube when VideoId is not null => $"https://i.ytimg.com/vi/{VideoId}/hqdefault.jpg",
        VideoPlatform.Bilibili or VideoPlatform.Niconico or VideoPlatform.AcFun => CoverUrl,
        _ => null,
    };
    /// <summary>封面（B 站视频页 hdslb / niconico 嵌入页签名缩略图 / AcFun 移动页 cover）；YouTube 不用这字段。</summary>
    public string? CoverUrl { get; private set; }
    /// <summary>封面已试过一次（取不到时不再反复请求视频页；点播放重试时可清掉再试）。</summary>
    public bool CoverAttempted { get; private set; }
    /// <summary>清掉封面已试标记（点播放重试时用）。</summary>
    internal void ResetCoverAttempt() => CoverAttempted = false;
    /// <summary>记下封面（已有封面时不再覆盖）。</summary>
    internal bool SetCover(string url)
    {
        if (CoverUrl is not null || string.IsNullOrEmpty(url)) return false;
        CoverUrl = url;
        return true;
    }
    internal void MarkCoverAttempted() => CoverAttempted = true;
    public string PlatformName => Platform switch
    {
        VideoPlatform.Bilibili => "哔哩哔哩",
        VideoPlatform.YouTube => "YouTube",
        VideoPlatform.Niconico => "niconico",
        _ => "AcFun",
    };

    internal bool TryResolve(string videoId)
    {
        if (VideoId is not null || string.IsNullOrEmpty(videoId)) return false;
        VideoId = videoId;
        return true;
    }

    internal void MarkResolutionAttempted() => ResolutionAttempted = true;
}
