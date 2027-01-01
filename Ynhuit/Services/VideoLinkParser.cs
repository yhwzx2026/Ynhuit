using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 帖子正文里的 B 站 / YouTube / niconico / AcFun 视频链接解析器。
/// 认两种写法：裸链接（https://…）和 Markdown 链接（[文字](url)），带参数的也认；
/// 一个正文里有多个视频链接时全部抽出来（同个视频去重一次）。
/// </summary>
public static class VideoLinkParser
{
    /// <summary>Markdown 链接（含图片写法 ![alt](url)）：整段跨度都要从展示正文里去掉，不能只去 URL 留下空文本。</summary>
    private static readonly Regex MarkdownLinkRegex = new(
        @"!?\[([^\]]*)\]\((https?://[^\s)]+)\)", RegexOptions.Compiled);
    /// <summary>裸链接：不含空白、&lt;&gt;、) ] " 这些收尾标点。</summary>
    private static readonly Regex BareUrlRegex = new(
        @"https?://[^\s<>\]\)""]+", RegexOptions.Compiled);
    private static readonly Regex BilibiliVideoRegex = new(
        @"(?:www\.|m\.)?bilibili\.com/video/(BV[0-9A-Za-z]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex B23Regex = new(
        @"b23\.tv/([A-Za-z0-9]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex YouTubeIdRegex = new(
        @"(?:youtube\.com/(?:watch\?[^ \s]*?|shorts/|embed/|live/)|youtu\.be/)([A-Za-z0-9_-]{11})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    /// <summary>niconico 视频号：sm/nm/so 前缀 + 数字（watch 页与 nico.ms 短链同形）。</summary>
    private static readonly Regex NiconicoIdRegex = new(
        @"^/(?:watch/)?((?:sm|nm|so)\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    /// <summary>AcFun：/v/ac数字，可带 _分P 后缀。</summary>
    private static readonly Regex AcFunPathRegex = new(
        @"^/v/ac(\d+)(?:_(\d+))?", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>正文里解析出的全部视频嵌入（按出现顺序，同个视频去重）。</summary>
    public static IReadOnlyList<VideoEmbed> Extract(string? body)
    {
        var (_, embeds) = Split(body);
        return embeds;
    }

    /// <summary>展示用正文：已解析的视频链接（Markdown 链接整段、裸链接整条）去掉，多余空行压掉。</summary>
    public static string? StripVideoLinks(string? body)
    {
        var (display, _) = Split(body);
        return display;
    }

    /// <summary>一次解析出展示正文 + 视频嵌入两件（供 <see cref="VideoBodyCache"/> 缓存）。</summary>
    public static (string? DisplayBody, IReadOnlyList<VideoEmbed> Embeds) Split(string? body)
    {
        if (string.IsNullOrEmpty(body)) return (body, Array.Empty<VideoEmbed>());
        var embeds = new List<VideoEmbed>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var remove = new List<(int Start, int Length)>();

        // 1) Markdown 链接先认：[文字](url) / ![alt](url)，整段跨度记下来。
        foreach (Match m in MarkdownLinkRegex.Matches(body))
        {
            var url = TrimTrailingPunctuation(m.Groups[2].Value);
            if (TryParseVideoUrl(url) is not { } e) continue;
            // 重复出现的同个视频只出一张卡，但正文里的每一处都要去掉。
            if (seen.Add(Key(e))) embeds.Add(e);
            remove.Add((m.Index, m.Length));
        }
        // 2) 裸链接：落在 Markdown 链接跨度里的不重复认（上面已处理过）。
        foreach (Match m in BareUrlRegex.Matches(body))
        {
            if (remove.Exists(r => m.Index >= r.Start && m.Index < r.Start + r.Length)) continue;
            var url = TrimTrailingPunctuation(m.Value);
            if (TryParseVideoUrl(url) is not { } e) continue;
            if (seen.Add(Key(e))) embeds.Add(e);
            // 裸链接的删除跨度：只删 URL 本身（前后标点是正文的一部分，留着）。
            remove.Add((m.Index, url.Length));
        }

        var display = body;
        // 从后往前删，跨度下标才不会错位。
        remove.Sort((a, b) => b.Start.CompareTo(a.Start));
        foreach (var (start, len) in remove) display = display.Remove(start, Math.Min(len, display.Length - start));
        // 删链接后留下的空行压掉：连续 3 个以上换行只留 2 个，首尾空白去掉。
        display = Regex.Replace(display, @"(\r?\n){3,}", "\n\n").Trim();
        return (display.Length == 0 ? "" : display, embeds);

        static string Key(VideoEmbed e) => e.Platform + ":" + (e.VideoId ?? "b23:" + e.ShortCode) + (e.Part > 0 ? "_" + e.Part : "");
    }

    /// <summary>单个 URL 是不是四家视频链接；是则返回嵌入，不是返回 null。</summary>
    public static VideoEmbed? TryParseVideoUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        url = TrimTrailingPunctuation(url.Trim());
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var host = u.Host.ToLowerInvariant();

        // B 站短链：b23.tv/xxxx——要跟随跳转才能拿到 BV 号，解析时先记 ShortCode，卡片挂载时再解析。
        if (host is "b23.tv" or "www.b23.tv")
        {
            var m = B23Regex.Match(url);
            if (m.Success) return new VideoEmbed(VideoPlatform.Bilibili, null, m.Groups[1].Value, url);
            return null;
        }
        // B 站长链：bilibili.com/video/BV…（av 号没有离线转 BV 的办法，不认，留在正文里）。
        if (host.EndsWith("bilibili.com", StringComparison.Ordinal))
        {
            var m = BilibiliVideoRegex.Match(url);
            if (m.Success) return new VideoEmbed(VideoPlatform.Bilibili, m.Groups[1].Value, null, url);
            return null;
        }
        // YouTube：watch?v= / shorts/ / embed/ / live/ / youtu.be/（www/m/music 子域都认）。
        if (host is "youtu.be" or "www.youtu.be" || host.EndsWith("youtube.com", StringComparison.Ordinal))
        {
            var m = YouTubeIdRegex.Match(url);
            if (!m.Success && host is "youtu.be" or "www.youtu.be")
                m = Regex.Match(u.AbsolutePath, @"^/([A-Za-z0-9_-]{11})");
            if (m.Success) return new VideoEmbed(VideoPlatform.YouTube, m.Groups[1].Value, null, url);
            return null;
        }
        // niconico：nicovideo.jp/watch/sm…（www/sp/embed 子域）与 nico.ms/sm… 短链。
        if (host is "nico.ms" or "www.nico.ms" || host.EndsWith("nicovideo.jp", StringComparison.Ordinal))
        {
            var m = NiconicoIdRegex.Match(u.AbsolutePath);
            if (m.Success) return new VideoEmbed(VideoPlatform.Niconico, m.Groups[1].Value.ToLowerInvariant(), null, url);
            return null;
        }
        // AcFun：acfun.cn/v/ac数字（_分P 后缀）与移动分享页 m.acfun.cn/v/?ac=数字&part=N。
        if (host.EndsWith("acfun.cn", StringComparison.Ordinal))
        {
            var m = AcFunPathRegex.Match(u.AbsolutePath);
            if (m.Success)
            {
                var part = m.Groups[2].Success && int.TryParse(m.Groups[2].Value, out var pn) ? pn : 0;
                return new VideoEmbed(VideoPlatform.AcFun, m.Groups[1].Value, null, url, part);
            }
            var q = System.Web.HttpUtility.ParseQueryString(u.Query);
            var ac = q["ac"];
            if (!string.IsNullOrEmpty(ac) && ac.All(char.IsDigit))
            {
                var part = int.TryParse(q["part"], out var pn) ? pn : 0;
                return new VideoEmbed(VideoPlatform.AcFun, ac, null, url, part);
            }
            return null;
        }
        return null;
    }

    /// <summary>句末标点（链接后面跟的 . , ; ! 等）不是 URL 的一部分，去掉再解析。</summary>
    private static string TrimTrailingPunctuation(string url)
    {
        var i = url.Length;
        while (i > 0 && ".,;:!".Contains(url[i - 1])) i--;
        return url[..i];
    }
}

/// <summary>
/// b23.tv 短链解析：跟随跳转，终点 URL 里就是 BV 号。
/// 离线 / 超时 / 跳转后不是视频页时返回 false，调用方走兜底图（不抛到 UI）。
/// 后台解析只试一次（避免列表滚动时反复请求）；点播放时带 retry: true 可再试。
/// </summary>
public static class VideoLinkResolver
{
    private static readonly HttpClient Http = CreateHttp();

    // 正在进行的解析（按 VideoEmbed 实例去重）：后台 attach 解析和点播放重试可能撞上，
    // 同一个短链只发一次请求，后到的直接等同一份结果——否则两路并发各跑十几秒，
    // 超时下重试那路先超时失败（沙箱实测单次请求 13.3 秒）。任务完成即清掉，失败后重试能再发。
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VideoEmbed, Task<bool>> _inFlight = new();
    private static readonly object _inFlightLock = new();
    // 正在进行的封面请求（按 VideoEmbed 实例去重，与 _inFlight 同款做法）。
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VideoEmbed, Task<bool>> _coverInFlight = new();

    private static HttpClient CreateHttp()
    {
        // B 站视频页是 gzip 压缩的 HTML（155KB → 解压后读），必须开自动解压，否则读到的是一堆二进制。
        var handler = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        // b23.tv 对无 UA 的请求可能不跳转/给验证页：用安卓 Chrome 的 UA 当浏览器访问。
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Mobile Safari/537.36");
        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept",
            "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        return http;
    }

    /// <summary>测试用：探针里关掉，避免网络影响截图确定性；真机默认 true。</summary>
    public static bool ResolveEnabled { get; set; } = true;

    public static Task<bool> TryResolveB23Async(VideoEmbed embed, CancellationToken ct = default, bool retry = false)
    {
        if (embed is null || !embed.NeedsResolution || !ResolveEnabled) return Task.FromResult(false);
        lock (_inFlightLock)
        {
            // 已有请求在飞：后到的调用（点播放重试撞上后台 attach 解析）直接等同一份结果，不重复发请求。
            if (_inFlight.TryGetValue(embed, out var running) && !running.IsCompleted)
                return running;
            if (retry) embed.ResetResolutionAttempt();
            if (embed.ResolutionAttempted) return Task.FromResult(false);
            embed.MarkResolutionAttempted();
            var task = ResolveCoreAsync(embed, ct);
            _inFlight.AddOrUpdate(embed, task);
            _ = task.ContinueWith(_ => _inFlight.Remove(embed), TaskScheduler.Default);
            return task;
        }
    }

    private static async Task<bool> ResolveCoreAsync(VideoEmbed embed, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync($"https://b23.tv/{embed.ShortCode}",
                HttpCompletionOption.ResponseHeadersRead, ct);
            var final = resp.RequestMessage?.RequestUri?.ToString() ?? "";
            var m = Regex.Match(final, @"bilibili\.com/video/(BV[0-9A-Za-z]+)", RegexOptions.IgnoreCase);
            if (!m.Success || !embed.TryResolve(m.Groups[1].Value))
            { App.LogVideo($"b23 resolve failed short={embed.ShortCode} status={(int)resp.StatusCode} final={final}"); return false; }
            App.LogVideo($"b23 resolved short={embed.ShortCode} -> {m.Groups[1].Value}");
            // BV 号到手后顺手取封面（后台跑，不堵播放；取不到不影响“已解析”，卡片仍用兜底图 + 播放键）。
            _ = TryFetchCoverAsync(embed, ct);
            return true;
        }
        catch (Exception ex) { App.LogVideo($"b23 resolve error short={embed.ShortCode} {ex.GetType().Name}: {ex.Message}"); return false; }
    }

    /// <summary>封面：B 站视频页取 hdslb 封面；niconico 嵌入页取签名缩略图（直链 .L 实测 404）；AcFun 移动页取 cover。
    /// 优先 og:image（实测两个视频页都有：i2.hdslb.com/bfs/archive/…jpg@1200w_630h），
    /// 其次 "__INITIAL_STATE__" 里的 "pic"，再次任意 bfs/archive jpg；
    /// 视图 API（api.bilibili.com/x/web-interface/view）只当备选——出口 IP 下它返回 HTML 出错页，
    /// 解析不到就失败，不判死刑（返回 false，卡片继续用兜底图）。
    /// 与 TryResolveB23Async 同款去重：同一个 embed 只发一次封面请求，后到的等同一份结果。</summary>
    public static Task<bool> TryFetchCoverAsync(VideoEmbed embed, CancellationToken ct = default, bool retry = false)
    {
        if (embed is null || embed.Platform == VideoPlatform.YouTube || embed.VideoId is null
            || embed.CoverUrl is not null || !ResolveEnabled) return Task.FromResult(false);
        lock (_inFlightLock)
        {
            if (_coverInFlight.TryGetValue(embed, out var running) && !running.IsCompleted)
                return running;
            if (retry) embed.ResetCoverAttempt();
            if (embed.CoverAttempted) return Task.FromResult(false);
            embed.MarkCoverAttempted();
            var task = FetchCoverCoreAsync(embed, ct);
            _coverInFlight.AddOrUpdate(embed, task);
            _ = task.ContinueWith(_ => _coverInFlight.Remove(embed), TaskScheduler.Default);
            return task;
        }
    }

    private static readonly Regex OgImageRegex = new(
        @"<meta[^>]*property=[""']og:image[""'][^>]*content=[""']([^""']+)[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex OgImageReversedRegex = new(
        @"<meta[^>]*content=[""']([^""']+)[""'][^>]*property=[""']og:image[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex PicJsonRegex = new(
        @"""pic""\s*:\s*""(https?://[^""]*hdslb\.com/bfs/archive/[^""]+\.jpg[^""]*)""", RegexOptions.Compiled);
    private static readonly Regex ArchiveJpgRegex = new(
        @"https?://i\d\.hdslb\.com/bfs/archive/[A-Za-z0-9]+\.jpg(?:@[0-9A-Za-z_]+)?", RegexOptions.Compiled);

    private static async Task<bool> FetchCoverCoreAsync(VideoEmbed embed, CancellationToken ct)
    {
        try
        {
            // 封面只是预览：15 秒拿不到就放弃，不拖解析/播放。
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            var token = cts.Token;
            // niconico / AcFun：各取一页抽封面（抽不到走兜底图，不判死刑）。
            if (embed.Platform is VideoPlatform.Niconico or VideoPlatform.AcFun)
            {
                using var resp = await Http.GetAsync(embed.EmbedUrl!,
                    HttpCompletionOption.ResponseHeadersRead, token);
                if (!resp.IsSuccessStatusCode)
                { App.LogVideo($"cover failed platform={embed.Platform} id={embed.VideoId} status={(int)resp.StatusCode}"); return false; }
                var page = await resp.Content.ReadAsStringAsync(token);
                var cover = embed.Platform == VideoPlatform.Niconico
                    ? TryExtractNiconicoCover(page) : TryExtractAcFunCover(page);
                var okCover = cover is not null && embed.SetCover(cover);
                App.LogVideo($"cover {(okCover ? "ok" : "miss")} platform={embed.Platform} id={embed.VideoId}");
                return okCover;
            }
            // 1) 视频页 HTML（gzip 由 HttpClient 自动解压）
            using (var resp = await Http.GetAsync($"https://www.bilibili.com/video/{embed.VideoId}",
                HttpCompletionOption.ResponseHeadersRead, token))
            {
                if (resp.IsSuccessStatusCode)
                {
                    var html = await resp.Content.ReadAsStringAsync(token);
                    if (TryExtractCover(html) is { } url)
                    { var okB = embed.SetCover(url); App.LogVideo($"cover {(okB ? "ok" : "miss")} platform=Bilibili id={embed.VideoId} via=page"); return okB; }
                }
            }
            // 2) 备选：视图 API（返回 JSON 时 "pic" 就是封面；返回 HTML 出错页时解析不到，直接失败）
            using (var resp = await Http.GetAsync($"https://api.bilibili.com/x/web-interface/view?bvid={embed.VideoId}",
                HttpCompletionOption.ResponseHeadersRead, token))
            {
                if (!resp.IsSuccessStatusCode)
                { App.LogVideo($"cover failed platform=Bilibili id={embed.VideoId} via=api status={(int)resp.StatusCode}"); return false; }
                var json = await resp.Content.ReadAsStringAsync(token);
                var m = Regex.Match(json, @"""pic""\s*:\s*""(https?://[^""]+)""");
                var okApi = m.Success && embed.SetCover(m.Groups[1].Value.Replace("\\/", "/"));
                App.LogVideo($"cover {(okApi ? "ok" : "miss")} platform=Bilibili id={embed.VideoId} via=api");
                return okApi;
            }
        }
        catch (Exception ex) { App.LogVideo($"cover error platform={embed.Platform} id={embed.VideoId} {ex.GetType().Name}: {ex.Message}"); return false; }
    }

    /// <summary>从视频页 HTML 里抽封面地址（优先 og:image → "pic" → 任意 bfs/archive jpg）。</summary>
    public static string? TryExtractCover(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var text = html.Replace("\\/", "/");
        foreach (var re in new[] { OgImageRegex, OgImageReversedRegex, PicJsonRegex })
        {
            var m = re.Match(text);
            if (m.Success && IsCoverUrl(m.Groups[1].Value)) return m.Groups[1].Value;
        }
        var a = ArchiveJpgRegex.Match(text);
        return a.Success ? a.Value : null;
    }

    private static readonly Regex NicoListingRegex = new(
        @"""listing""\s*:\s*""(https?://[^""]*nimg\.jp[^""]*)""", RegexOptions.Compiled);
    private static readonly Regex NicoOgpRegex = new(
        @"""ogp""\s*:\s*""(https?://[^""]*nimg\.jp[^""]*)""", RegexOptions.Compiled);
    private static readonly Regex AcFunCoverRegex = new(
        @"""(?:cover|videoCover)""\s*:\s*""(https?://[^""]*acfun\.cn[^""]*)""", RegexOptions.Compiled);

    /// <summary>niconico 嵌入页抽封面：listing（320x180 签名 webp）优先，其次 ogp。页面 JSON 是 HTML 转义的，先还原。</summary>
    public static string? TryExtractNiconicoCover(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var text = System.Net.WebUtility.HtmlDecode(html).Replace("\\/", "/");
        foreach (var re in new[] { NicoListingRegex, NicoOgpRegex })
        {
            var m = re.Match(text);
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }

    private static readonly Regex AcFunStreamRegex = new(
        @"""qualityLabel""\s*:\s*""([^""]+)""[^}]*?""height""\s*:\s*(\d+)[^}]*?""cdnUrls""\s*:\s*\[\{""url""\s*:\s*""(https?://[^""]+\.m3u8[^""]*)""",
        RegexOptions.Compiled);
    private static readonly Regex AcFunTitleRegex = new(
        @"<title>([^<]+)</title>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>AcFun 移动页 playInfo 抽 m3u8：多清晰度取中档（优先 720P 档，否则按高度中位）。
    /// 返回 (标题, 封面, m3u8)；抽不到 m3u8 时 m3u8 为 null。m3u8 带 pkey 时效，只现抓不缓存。</summary>
    public static (string? Title, string? Cover, string? M3u8) TryExtractAcFunStream(string? html)
    {
        if (string.IsNullOrEmpty(html)) return (null, null, null);
        var text = html.Replace("\\/", "/");
        var title = AcFunTitleRegex.Match(text) is { Success: true } tm
            ? System.Net.WebUtility.HtmlDecode(tm.Groups[1].Value).Trim() : null;
        var cover = TryExtractAcFunCover(text);
        var streams = new List<(int Height, string Url)>();
        foreach (Match m in AcFunStreamRegex.Matches(text))
            if (int.TryParse(m.Groups[2].Value, out var h)) streams.Add((h, m.Groups[3].Value));
        if (streams.Count == 0)
        {
            var any = Regex.Match(text, @"https?://[^"" ]+\.m3u8[^"" ]*");
            return (title, cover, any.Success ? any.Value : null);
        }
        streams.Sort((a, b) => a.Height.CompareTo(b.Height));
        var pick = streams.FirstOrDefault(x => x.Height is >= 700 and <= 800);
        if (pick.Url is null) pick = streams[streams.Count / 2];
        return (title, cover, pick.Url);
    }

    /// <summary>点开 AcFun 卡时现抓移动页解析 m3u8（不缓存，pkey 有时效）；顺手补封面。</summary>
    public static async Task<string?> TryFetchAcFunStreamAsync(VideoEmbed embed, CancellationToken ct = default)
    {
        if (embed is null || embed.Platform != VideoPlatform.AcFun || embed.EmbedUrl is null || !ResolveEnabled)
            return null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var resp = await Http.GetAsync(embed.EmbedUrl,
                HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode)
            { App.LogVideo($"acfun stream failed id={embed.VideoId} status={(int)resp.StatusCode}"); return null; }
            var html = await resp.Content.ReadAsStringAsync(cts.Token);
            var (_, cover, m3u8) = TryExtractAcFunStream(html);
            if (cover is not null) embed.SetCover(cover);
            if (m3u8 is null) App.LogVideo($"acfun stream parse miss id={embed.VideoId} status={(int)resp.StatusCode} len={html.Length}");
            else App.LogVideo($"acfun stream ok id={embed.VideoId} host={new Uri(m3u8).Host}");
            return m3u8;
        }
        catch (Exception ex) { App.LogVideo($"acfun stream error id={embed.VideoId} {ex.GetType().Name}: {ex.Message}"); return null; }
    }

    /// <summary>AcFun 移动分享页 JSON 抽 cover（tx-free-imgs.acfun.cn）。</summary>
    public static string? TryExtractAcFunCover(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var m = AcFunCoverRegex.Match(html.Replace("\\/", "/"));
        return m.Success ? m.Groups[1].Value : null;
    }

    private static bool IsCoverUrl(string? url) =>
        url is not null && url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
        && url.Contains("hdslb.com/bfs/archive/", StringComparison.Ordinal)
        && url.Contains(".jpg", StringComparison.Ordinal);
}

/// <summary>
/// 正文解析结果的一次缓存（PostDto / 帖子 VM 各持一份，按 Body 字符串做 key）：
/// 同一正文反复读 DisplayBody / VideoEmbeds 时不重复跑正则，解析出的 VideoEmbed 实例也保持同一份
/// （b23 解析状态、播放状态不会因为重新解析丢掉）。
/// </summary>
public sealed class VideoBodyCache
{
    private string? _key;
    private string? _display;
    private IReadOnlyList<VideoEmbed>? _embeds;

    public string? DisplayBody(string? body) => Get(body).Display;
    public IReadOnlyList<VideoEmbed> Embeds(string? body) => Get(body).Embeds;

    private (string? Display, IReadOnlyList<VideoEmbed> Embeds) Get(string? body)
    {
        if (_embeds is not null && _key == body) return (_display, _embeds);
        _key = body;
        (_display, _embeds) = VideoLinkParser.Split(body);
        return (_display, _embeds);
    }
}
