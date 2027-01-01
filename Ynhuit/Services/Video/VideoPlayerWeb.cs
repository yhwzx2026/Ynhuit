using System;

namespace Ynhuit.Services;

/// <summary>
/// 视频播放器的 Web 侧策略（共享代码，安卓宿主与探针共用）。
///
/// YouTube 错误 153 的根因（2026-12-08 真机）：YouTube 从 2025-07-09 起要求嵌入播放器通过
/// HTTP Referer 标识嵌入方；直接导航到 youtube.com/embed/… 没有 Referer，播放器 JS 在客户端
/// 按嵌入上下文判，直接报“视频播放器配置错误 / 错误 153”。修法：把 iframe 包进一个有真实 baseUrl
/// 的 HTML 文档里加载（官方 NativeWebView.NavigateToString → Android 侧 loadDataWithBaseURL），
/// baseUrl 用应用标识 https://com.ynhuit.duxiva，embed 地址上加 origin 参数、iframe 加
/// referrerpolicy="strict-origin-when-cross-origin"。不要用 youtube.com 当 origin/baseUrl，
/// 那样会被拒为 Error 152。视频本身禁不禁嵌入与此无关（WDFteWnWu-g 的 oEmbed 200、允许嵌入，
/// 照样报 153，就是配置问题）。
///
/// B 站跳浏览器的根因（2026-12-08 真机，同一版）：player.bilibili.com/player.html 里有一段
/// isMobileDevice 脚本——移动端 UA（安卓 WebView 的 UA 含 AppleWebKit.*Mobile）下，
/// 刚加载就 location.href 跳到 //www.bilibili.com/blackboard/webplayer/mbplayer.html（移动版
/// 播放器）。导航守卫的放行名单里原来只有 player.bilibili.com，www.bilibili.com 被当外部链接
/// 拦走、直接跳系统浏览器，表现就是“点播放 → 白屏一闪 → 跳浏览器”。修法：放行名单加
/// www.bilibili.com/blackboard/webplayer/（只放这条播放器路径，www.bilibili.com/video/… 等
/// 其他链接仍走外部浏览器）。两条测试视频都是 B 站 App 分享的竖屏/故事链接，但这条跳转与
/// story 参数无关——任何 B 站嵌入在移动端 UA 下都会跳，故事视频不是特殊情况。
///
/// 白屏一闪：WebView 默认底色是白的，挂载后嵌入页还没画出来那一瞬就是白的；宿主在适配器建好时
/// 把系统 WebView 的底色设成黑（embed 页本身也是黑底），挂载瞬间不再闪白。
/// </summary>
public static class VideoPlayerWeb
{
    /// <summary>YouTube 包装页的 baseUri（应用标识；也是 iframe 发出的 Referer/Origin 的来源）。</summary>
    public static readonly Uri YouTubeBaseUri = new("https://com.ynhuit.duxiva");

    /// <summary>是不是 YouTube 嵌入地址（直接导航会报 153 的那类，必须走包装页）。</summary>
    public static bool IsYouTubeEmbed(string? url) =>
        url is not null && (url.Contains("youtube.com/embed/", StringComparison.Ordinal)
            || url.Contains("youtube-nocookie.com/embed/", StringComparison.Ordinal));

    /// <summary>
    /// YouTube 嵌入包装页：iframe 包一层 embed 地址（带 origin 参数与 referrerpolicy），
    /// 用 <see cref="YouTubeBaseUri"/> 当 baseUri 经 NavigateToString 加载。
    /// 注意：iframe 的 src 在 HTML 属性里，&amp; 必须转义成 &amp;amp;（WebUtility.HtmlEncode 负责）。
    /// </summary>
    public static string BuildYouTubePlayerHtml(string embedUrl)
    {
        var src = embedUrl.Contains("origin=", StringComparison.Ordinal)
            ? embedUrl
            : embedUrl + (embedUrl.Contains('?') ? "&" : "?") + "origin=https%3A%2F%2Fcom.ynhuit.duxiva";
        var escaped = System.Net.WebUtility.HtmlEncode(src);
        return "<!DOCTYPE html><html><head><meta name=\"viewport\" content=\"width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no\">"
            + "<style>html,body{margin:0;padding:0;background:#000;height:100%;overflow:hidden}iframe{position:absolute;top:0;left:0;width:100%;height:100%;border:0}</style></head><body>"
            + "<iframe src=\"" + escaped + "\" referrerpolicy=\"strict-origin-when-cross-origin\" "
            + "allow=\"accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture; web-share\" allowfullscreen></iframe>"
            + "</body></html>";
    }

    /// <summary>
    /// AcFun 极简 HTML5 播放页：移动页 playInfo 里的 m3u8 直链塞进 video 标签，
    /// 安卓 WebView 原生 HLS 播放（不引 hls.js/CDN）；m3u8 带 pkey 时效，点开现抓不缓存。
    /// baseUri 同 YouTube 包装页用应用标识。
    /// </summary>
    public static string BuildHlsPlayerHtml(string m3u8Url)
    {
        var escaped = System.Net.WebUtility.HtmlEncode(m3u8Url);
        return "<!DOCTYPE html><html><head><meta name=\"viewport\" content=\"width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no\">"
            + "<style>html,body{margin:0;padding:0;background:#000;height:100%;overflow:hidden}video{position:absolute;top:0;left:0;width:100%;height:100%}</style></head><body>"
            + "<video src=\"" + escaped + "\" controls autoplay playsinline></video>"
            + "</body></html>";
    }

    /// <summary>
    /// 导航守卫放行名单：播放器自己的地址才允许在 WebView 里跳，其他链接一律走系统浏览器。
    /// 含 YouTube 包装页的 baseUri（com.ynhuit.duxiva）与 B 站移动版播放器
    /// （www.bilibili.com/blackboard/webplayer/mbplayer.html，见本文件顶部注释）。
    /// </summary>
    public static bool IsEmbedUrl(string? url)
    {
        if (url is "about:blank") return true;
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        var h = u.Host.ToLowerInvariant();
        if (h is "player.bilibili.com"
            or "www.youtube.com" or "www.youtube-nocookie.com" or "m.youtube.com" or "music.youtube.com"
            or "embed.nicovideo.jp" or "m.acfun.cn"
            or "com.ynhuit.duxiva") return true;
        // AcFun 移动分享页可能跳 www 的 /v/ 页（同站播放页）；其他 acfun 路径仍走外部。
        // 音乐嵌入：网易云 outchain 播放器、Spotify embed（其余同站路径走外部）。
        // 网易云 outchain 302 跳 /m/outchain/（2026-12-19 真机：没放行被守卫外跳浏览器、无声假进度）
        if ((h is "music.163.com" or "y.music.163.com")
            && (u.AbsolutePath.StartsWith("/outchain/", StringComparison.Ordinal)
                || u.AbsolutePath.StartsWith("/m/outchain/", StringComparison.Ordinal))) return true;
        if (h == "open.spotify.com" && u.AbsolutePath.StartsWith("/embed/", StringComparison.Ordinal)) return true;
        if ((h is "www.acfun.cn" or "acfun.cn") && u.AbsolutePath.StartsWith("/v/", StringComparison.Ordinal)) return true;
        // B 站嵌入页在移动端 UA 下自己跳到移动版播放器 mbplayer.html（同站跳转，不是外部链接）。
        if (h == "www.bilibili.com" && u.AbsolutePath.StartsWith("/blackboard/webplayer/", StringComparison.Ordinal)) return true;
        return false;
    }
}
