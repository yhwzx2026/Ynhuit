namespace Ynhuit.Models;

/// <summary>音乐来源平台（帖子正文裸链接解析结果，2026-12-18）。</summary>
public enum MusicPlatform
{
    NetEase,      // 网易云音乐
    QQMusic,      // QQ 音乐
    Soda,         // 汽水音乐
    Kugou,        // 酷狗音乐
    Kuwo,         // 酷我音乐
    Spotify,
    YouTubeMusic,
}

/// <summary>
/// 正文里的一个音乐嵌入。能站内播的（网易云 outchain / Spotify embed / YouTube Music 走 YouTube 嵌入）
/// EmbedUrl 非空；其余平台无官方未登录嵌入，降级为元数据卡 + 外部打开，DegradeNote 如实标注。
/// 元数据（歌名/歌手/封面/VIP）后台未登录抓取，抓不到显示平台名占位，不编造。
/// </summary>
public sealed class MusicEmbed
{
    public MusicEmbed(MusicPlatform platform, string? trackId, string? shortCode, string originalUrl)
    {
        Platform = platform;
        TrackId = trackId;
        ShortCode = shortCode;
        OriginalUrl = originalUrl;
    }

    public MusicPlatform Platform { get; }
    /// <summary>平台曲目 id（网易云数字 / QQ songmid / Spotify track id / YTM video id / 酷我数字 / 酷狗 hash）；短链未解析时 null。</summary>
    public string? TrackId { get; private set; }
    public string? ShortCode { get; }
    public string OriginalUrl { get; }
    public bool NeedsResolution => TrackId is null && ShortCode is not null;

    public string? Title { get; private set; }
    public string? Artist { get; private set; }
    public string? CoverUrl { get; private set; }
    /// <summary>VIP/付费曲（仅元数据明确判定：网易云 fee 1/4、QQ pay_play 非 0）；未知/免费为 false，不乱标。</summary>
    public bool IsVip { get; private set; }
    /// <summary>时长秒（元数据有才填，进度条用）；0 = 未知。</summary>
    public double DurationSeconds { get; private set; }
    public bool MetadataAttempted { get; private set; }
    internal void MarkMetadataAttempted() => MetadataAttempted = true;
    internal void ResetMetadataAttempt() => MetadataAttempted = false;

    public void SetMetadata(string? title, string? artist, string? cover, bool isVip, double durationSeconds = 0)
    {
        if (!string.IsNullOrWhiteSpace(title)) Title = title.Trim();
        if (!string.IsNullOrWhiteSpace(artist)) Artist = artist.Trim();
        if (!string.IsNullOrWhiteSpace(cover)) CoverUrl = cover;
        IsVip = isVip;
        if (durationSeconds > 0) DurationSeconds = durationSeconds;
    }

    internal bool TryResolve(string trackId)
    {
        if (TrackId is not null || string.IsNullOrEmpty(trackId)) return false;
        TrackId = trackId;
        return true;
    }

    public string PlatformName => Platform switch
    {
        MusicPlatform.NetEase => "网易云音乐",
        MusicPlatform.QQMusic => "QQ音乐",
        MusicPlatform.Soda => "汽水音乐",
        MusicPlatform.Kugou => "酷狗音乐",
        MusicPlatform.Kuwo => "酷我音乐",
        MusicPlatform.Spotify => "Spotify",
        _ => "YouTube Music",
    };

    /// <summary>站内播放地址；null = 不能站内播（降级外部打开）。
    /// 网易云官方 outchain 播放器（未登录可播免费曲、VIP 试听）；Spotify 官方 embed（未登录试听，
    /// 大陆网络不可达时加载失败走降级）；YouTube Music 走 YouTube 嵌入。</summary>
    public string? EmbedUrl => TrackId is null ? null : Platform switch
    {
        MusicPlatform.NetEase => $"https://music.163.com/m/outchain/player?type=2&id={TrackId}&auto=1&height=66",
        MusicPlatform.Spotify => $"https://open.spotify.com/embed/track/{TrackId}?utm_source=generator&autoplay=1",
        MusicPlatform.YouTubeMusic => $"https://www.youtube.com/embed/{TrackId}?autoplay=1&rel=0&enablejsapi=1",
        _ => null,
    };

    public bool CanPlayInApp => EmbedUrl is not null;

    /// <summary>降级标注 i18n key；能播的为 null。Spotify/YTM 大陆不可达也标注（加载失败时显示）。</summary>
    public string? DegradeNoteKey => Platform switch
    {
        MusicPlatform.QQMusic or MusicPlatform.Soda or MusicPlatform.Kugou or MusicPlatform.Kuwo
            => "music.degradeExternal",
        MusicPlatform.Spotify or MusicPlatform.YouTubeMusic => "music.degradeRegion",
        _ => null,
    };

    public string DisplayTitle => Title ?? PlatformName;
    public string DisplayArtist => Artist ?? "";
}
