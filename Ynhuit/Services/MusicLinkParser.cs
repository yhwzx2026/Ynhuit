using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 正文音乐裸链接解析（2026-12-18）：网易云/QQ/汽水/酷狗/酷我/Spotify/YouTube Music。
/// 裸链接与 Markdown 链接都认，抽出成卡、正文里去掉（同 VideoLinkParser）。
/// 三道门核实（2026-12-18 沙箱未登录实测 + 平台形态）：
/// 网易云大陆可达、分享免费、song/detail 未登录可抓、outchain 官方播放器可播；
/// QQ 大陆可达、分享免费、musicu 详情未登录可抓，无官方未登录嵌入 → 降级外部打开；
/// 汽水/酷狗/酷我大陆可达、分享免费，短链/分享页 OG 可抓，无官方嵌入 → 降级；
/// Spotify/YTM 大陆不可达（标注）、oEmbed/embed 未登录可抓可试听，网络通时站内播。
/// </summary>
public static class MusicLinkParser
{
    private static readonly Regex MarkdownLinkRegex = new(
        @"!?\[([^\]]*)\]\((https?://[^\s)]+)\)", RegexOptions.Compiled);
    private static readonly Regex BareUrlRegex = new(
        @"https?://[^\s<>\]\)""]+", RegexOptions.Compiled);

    public static IReadOnlyList<MusicEmbed> Extract(string? body) => Split(body).Embeds;
    public static string? StripMusicLinks(string? body) => Split(body).DisplayBody;

    public static (string? DisplayBody, IReadOnlyList<MusicEmbed> Embeds) Split(string? body)
    {
        if (string.IsNullOrEmpty(body)) return (body, Array.Empty<MusicEmbed>());
        var embeds = new List<MusicEmbed>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var remove = new List<(int Start, int Length)>();
        foreach (Match m in MarkdownLinkRegex.Matches(body))
        {
            var url = TrimTrailingPunctuation(m.Groups[2].Value);
            if (TryParseMusicUrl(url) is not { } e) continue;
            if (seen.Add(Key(e))) embeds.Add(e);
            remove.Add((m.Index, m.Length));
        }
        foreach (Match m in BareUrlRegex.Matches(body))
        {
            if (remove.Exists(r => m.Index >= r.Start && m.Index < r.Start + r.Length)) continue;
            var url = TrimTrailingPunctuation(m.Value);
            if (TryParseMusicUrl(url) is not { } e) continue;
            if (seen.Add(Key(e))) embeds.Add(e);
            remove.Add((m.Index, url.Length));
        }
        var display = body;
        remove.Sort((a, b) => b.Start.CompareTo(a.Start));
        foreach (var (start, len) in remove) display = display.Remove(start, Math.Min(len, display.Length - start));
        display = Regex.Replace(display, @"(\r?\n){3,}", "\n\n").Trim();
        return (display.Length == 0 ? "" : display, embeds);

        static string Key(MusicEmbed e) => e.Platform + ":" + (e.TrackId ?? "short:" + e.ShortCode);
    }

    public static MusicEmbed? TryParseMusicUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        url = TrimTrailingPunctuation(url.Trim());
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var host = u.Host.ToLowerInvariant();
        var q = System.Web.HttpUtility.ParseQueryString(u.Query);
        // hash 路由（music.163.com/#/song?id= / kugou.com/song/#hash=）参数在 fragment 里
        var frag = u.Fragment.TrimStart('#');
        var fq = frag.Contains('?')
            ? System.Web.HttpUtility.ParseQueryString(frag[(frag.IndexOf('?') + 1)..])
            : System.Web.HttpUtility.ParseQueryString("");

        // 网易云：music.163.com/song?id= / /song/{id} / y.music.163.com/m/song?id= / 163cn.tv 短链
        if (host is "163cn.tv" or "www.163cn.tv")
        {
            var code = u.AbsolutePath.Trim('/');
            return code.Length > 0 ? new MusicEmbed(MusicPlatform.NetEase, null, code, url) : null;
        }
        if (host.EndsWith("music.163.com", StringComparison.Ordinal))
        {
            var id = q["id"] ?? fq["id"];
            if (string.IsNullOrEmpty(id))
            {
                var m = Regex.Match(u.AbsolutePath, @"^/(?:m/)?song/(\d+)");
                if (m.Success) id = m.Groups[1].Value;
            }
            return !string.IsNullOrEmpty(id) && id.All(char.IsDigit)
                ? new MusicEmbed(MusicPlatform.NetEase, id, null, url) : null;
        }
        // QQ 音乐分享形态（2026-12-19 扩）：y.qq.com/n/ryqq(_v2)/songDetail/{mid}、
        // i.y.qq.com/n2/m/share/details/song.html?songmid=、i2.y.qq.com/.../song.html?songmid=、
        // music.qq.com 同路径、c*.y.qq.com/base/fcgi-bin/u?__= 短链、playsong?songmid=
        if (host.EndsWith("y.qq.com", StringComparison.Ordinal) || host is "music.qq.com" or "www.music.qq.com")
        {
            var m = Regex.Match(u.AbsolutePath, @"/songDetail/([A-Za-z0-9]+)");
            if (m.Success) return new MusicEmbed(MusicPlatform.QQMusic, m.Groups[1].Value, null, url);
            var mid = q["songmid"] ?? q["songMid"] ?? fq["songmid"] ?? fq["songMid"];
            if (!string.IsNullOrEmpty(mid) && Regex.IsMatch(mid, @"^[A-Za-z0-9]+$"))
                return new MusicEmbed(MusicPlatform.QQMusic, mid, null, url);
            var code = q["__"];
            if (!string.IsNullOrEmpty(code)) return new MusicEmbed(MusicPlatform.QQMusic, null, code, url);
            // 分享页路径但 id 在 fragment/未知参数：当短链跟随跳转+页面抽 songmid
            if (u.AbsolutePath.Contains("/share/") || u.AbsolutePath.Contains("playsong") || u.AbsolutePath.Contains("/song"))
                return new MusicEmbed(MusicPlatform.QQMusic, null, u.AbsolutePath, url);
            return null;
        }
        // 汽水：qishui.douyin.com/s/{code} 分享短链
        if (host is "qishui.douyin.com")
        {
            var m = Regex.Match(u.AbsolutePath, @"^/s/([A-Za-z0-9]+)");
            return m.Success ? new MusicEmbed(MusicPlatform.Soda, null, m.Groups[1].Value, url) : null;
        }
        // 酷狗：kugou.com/song/#hash= / t*.kugou.com/song.html?id= / t*.kugou.com/{code} 短链
        if (host.EndsWith("kugou.com", StringComparison.Ordinal))
        {
            var hash = fq["hash"] ?? q["hash"];
            if (!string.IsNullOrEmpty(hash)) return new MusicEmbed(MusicPlatform.Kugou, hash, null, url);
            var id = q["id"];
            if (!string.IsNullOrEmpty(id)) return new MusicEmbed(MusicPlatform.Kugou, null, id, url);
            var code = u.AbsolutePath.Trim('/');
            return code.Length > 0 && !code.Contains('/')
                ? new MusicEmbed(MusicPlatform.Kugou, null, code, url) : null;
        }
        // 酷我：kuwo.cn/play_detail/{id} / m.kuwo.cn/newh5app/play_detail/{id}
        if (host.EndsWith("kuwo.cn", StringComparison.Ordinal))
        {
            var m = Regex.Match(u.AbsolutePath, @"/play_detail/(\d+)");
            return m.Success ? new MusicEmbed(MusicPlatform.Kuwo, m.Groups[1].Value, null, url) : null;
        }
        // Spotify：open.spotify.com/(intl-xx/)?track/{id}
        if (host is "open.spotify.com")
        {
            var m = Regex.Match(u.AbsolutePath, @"^/(?:intl-[a-z-]+/)?track/([A-Za-z0-9]+)");
            return m.Success ? new MusicEmbed(MusicPlatform.Spotify, m.Groups[1].Value, null, url) : null;
        }
        // YouTube Music：music.youtube.com/watch?v=
        if (host is "music.youtube.com")
        {
            var v = q["v"];
            return !string.IsNullOrEmpty(v) && Regex.IsMatch(v, @"^[A-Za-z0-9_-]{11}$")
                ? new MusicEmbed(MusicPlatform.YouTubeMusic, v, null, url) : null;
        }
        return null;
    }

    private static string TrimTrailingPunctuation(string url)
    {
        var i = url.Length;
        while (i > 0 && ".,;:!。，、；：！？）】》」』".Contains(url[i - 1])) i--;
        return url[..i];
    }
}

/// <summary>音乐元数据未登录抓取：网易云 song/detail、QQ musicu 详情、Spotify oEmbed，
/// 其余短链跟随跳转 + 分享页 OG。抓不到静默降级（平台名占位 + 外部打开），不抛 UI。</summary>
public static class MusicMetadataResolver
{
    private static readonly HttpClient Http = CreateHttp();
    public static bool ResolveEnabled { get; set; } = true;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MusicEmbed, Task<bool>> _inFlight = new();
    private static readonly object _lock = new();

    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Mobile Safari/537.36");
        return http;
    }

    public static Task<bool> TryResolveAsync(MusicEmbed embed, CancellationToken ct = default, bool retry = false)
    {
        if (embed is null || !ResolveEnabled) return Task.FromResult(false);
        lock (_lock)
        {
            if (_inFlight.TryGetValue(embed, out var running) && !running.IsCompleted) return running;
            if (retry) embed.ResetMetadataAttempt();
            if (embed.MetadataAttempted) return Task.FromResult(embed.Title is not null);
            embed.MarkMetadataAttempted();
            var task = ResolveCoreAsync(embed, ct);
            _inFlight.AddOrUpdate(embed, task);
            _ = task.ContinueWith(_ => _inFlight.Remove(embed), TaskScheduler.Default);
            return task;
        }
    }

    private static async Task<bool> ResolveCoreAsync(MusicEmbed embed, CancellationToken ct)
    {
        try
        {
            // 短链先跟随跳转拿 id（163cn/QQ 短链/酷狗/汽水）
            if (embed.NeedsResolution)
            {
                using var resp = await Http.GetAsync(embed.OriginalUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                var final = resp.RequestMessage?.RequestUri?.ToString() ?? "";
                var parsed = MusicLinkParser.TryParseMusicUrl(final);
                if (parsed?.TrackId is not null) embed.TryResolve(parsed.TrackId);
                if (embed.Title is null)
                {
                    var html = await resp.Content.ReadAsStringAsync(ct);
                    // QQ 分享页跳转后 id 可能只在页面里（songmid= / "songmid":"..."）
                    if (embed.TrackId is null)
                    {
                        var sm = Regex.Match(html, @"songmid[""']?\s*[:=]\s*[""']?([A-Za-z0-9]{10,})", RegexOptions.IgnoreCase);
                        if (sm.Success) embed.TryResolve(sm.Groups[1].Value);
                    }
                    ApplyOg(embed, html);
                }
            }
            if (embed.TrackId is not null && embed.Title is null)
            {
                switch (embed.Platform)
                {
                    case MusicPlatform.NetEase: await FetchNetEaseAsync(embed, ct); break;
                    case MusicPlatform.QQMusic: await FetchQQAsync(embed, ct); break;
                    case MusicPlatform.Spotify: await FetchSpotifyAsync(embed, ct); break;
                    case MusicPlatform.YouTubeMusic:
                        embed.SetMetadata(null, null, $"https://i.ytimg.com/vi/{embed.TrackId}/hqdefault.jpg", false);
                        await FetchOgPageAsync(embed, $"https://www.youtube.com/watch?v={embed.TrackId}", ct);
                        break;
                    case MusicPlatform.Kuwo:
                        await FetchOgPageAsync(embed, $"https://www.kuwo.cn/play_detail/{embed.TrackId}", ct);
                        break;
                    case MusicPlatform.Kugou:
                        await FetchOgPageAsync(embed, embed.OriginalUrl, ct);
                        break;
                }
            }
            return embed.Title is not null;
        }
        catch { return false; }
    }

    /// <summary>网易云真实流地址：与官方 outchain 播放器同一接口
    /// （/api/song/enhance/player/url?ids=[id]&br=128000，2026-12-19 拆 outchain JS 核实）。
    /// 上一批用的 outer 直链在自有包装页（baseUri com.ynhuit.duxiva）下被防盗链挡：
    /// 沙箱实测 outer 一律 302 跳 /404（无 Referer/163 Referer/应用 Referer 全一样），
    /// 真机表现为进度走字无声；player/url 返回带签名的 CDN 直链（VIP 给试听段），
    /// 塞进自有 audio 元素 seek/暂停/查进度全可控。拿不到（地区/VIP 无试听）返回 null，
    /// 调用方回落官方 outchain 页（有声、进度估算），不假装。</summary>
    public static async Task<string?> FetchNetEaseStreamUrlAsync(string trackId, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://music.163.com/api/song/enhance/player/url?ids=%5B{trackId}%5D&br=128000");
            req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return ParseNetEaseStreamUrl(await resp.Content.ReadAsStringAsync(ct));
        }
        catch { return null; }
    }

    /// <summary>player/url 响应抽流地址：data[0].url（null/空 = 无可播流）。探针可直验。</summary>
    public static string? ParseNetEaseStreamUrl(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0) return null;
            var url = data[0].TryGetProperty("url", out var u) ? u.GetString() : null;
            return !string.IsNullOrWhiteSpace(url)
                && (url.StartsWith("https://", StringComparison.Ordinal)
                    || url.StartsWith("http://", StringComparison.Ordinal)) ? url : null;
        }
        catch { return null; }
    }

    private static async Task FetchNetEaseAsync(MusicEmbed embed, CancellationToken ct)
    {
        var json = await Http.GetStringAsync(
            $"https://music.163.com/api/song/detail/?id={embed.TrackId}&ids=%5B{embed.TrackId}%5D", ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("songs", out var songs) || songs.GetArrayLength() == 0) return;
        var s = songs[0];
        var artist = s.TryGetProperty("artists", out var arts) && arts.GetArrayLength() > 0
            ? string.Join("/", arts.EnumerateArray().Select(a => a.GetProperty("name").GetString())) : null;
        var cover = s.TryGetProperty("album", out var alb) && alb.TryGetProperty("picUrl", out var pic)
            ? pic.GetString() : null;
        // fee 语义（网易云）：0 免费/无版权、1 VIP、4 购买专辑、8 非会员可免费播低音质。
        // 只有 1/4 是明确 VIP/付费才标金徽；8 以前被 fee!=0 误标（2026-12-31 报），未知值一律不标。
        var fee = s.TryGetProperty("fee", out var f) && f.ValueKind == JsonValueKind.Number
            && f.TryGetInt32(out var fv) ? fv : 0;
        var dur = s.TryGetProperty("duration", out var d) ? d.GetDouble() / 1000.0 : 0;
        embed.SetMetadata(s.GetProperty("name").GetString(), artist, cover, fee is 1 or 4, dur);
    }

    private static async Task FetchQQAsync(MusicEmbed embed, CancellationToken ct)
    {
        var data = Uri.EscapeDataString(
            "{\"songinfo\":{\"method\":\"get_song_detail_yqq\",\"module\":\"music.pf_song_detail_svr\",\"param\":{\"song_mid\":\""
            + embed.TrackId + "\"}}}");
        var json = await Http.GetStringAsync($"https://u.y.qq.com/cgi-bin/musicu.fcg?data={data}", ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("songinfo", out var si)
            || !si.TryGetProperty("data", out var dataEl)
            || !dataEl.TryGetProperty("track_info", out var t)) return;
        var artist = t.TryGetProperty("singer", out var singers)
            ? string.Join("/", singers.EnumerateArray().Select(a => a.GetProperty("name").GetString())) : null;
        string? cover = null;
        if (t.TryGetProperty("album", out var alb) && alb.TryGetProperty("mid", out var amid)
            && amid.GetString() is { Length: > 0 } m)
            cover = $"https://y.gtimg.cn/music/photo_new/T002R300x300M000{m}.jpg";
        // QQ：pay.pay_play 非 0 = 明确付费播放才标；字段缺失/类型不对一律不标（默认不显金徽）。
        var vip = t.TryGetProperty("pay", out var pay)
            && pay.TryGetProperty("pay_play", out var pp)
            && pp.ValueKind == JsonValueKind.Number && pp.TryGetInt32(out var ppv) && ppv != 0;
        var dur = t.TryGetProperty("interval", out var iv) ? iv.GetDouble() : 0;
        embed.SetMetadata(t.GetProperty("name").GetString(), artist, cover, vip, dur);
    }

    private static async Task FetchSpotifyAsync(MusicEmbed embed, CancellationToken ct)
    {
        var json = await Http.GetStringAsync(
            "https://open.spotify.com/oembed?url=" + Uri.EscapeDataString(embed.OriginalUrl), ct);
        using var doc = JsonDocument.Parse(json);
        var title = doc.RootElement.TryGetProperty("title", out var t) ? t.GetString() : null;
        var cover = doc.RootElement.TryGetProperty("thumbnail_url", out var th) ? th.GetString() : null;
        embed.SetMetadata(title, null, cover, false);
    }

    private static async Task FetchOgPageAsync(MusicEmbed embed, string url, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode) return;
        ApplyOg(embed, await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>分享页 OG 抽标题/封面（汽水/酷狗/酷我/YTM 兜底）。</summary>
    public static void ApplyOg(MusicEmbed embed, string? html)
    {
        if (string.IsNullOrEmpty(html)) return;
        string? Og(string prop)
        {
            var m = Regex.Match(html, $@"<meta[^>]*property=[""']og:{prop}[""'][^>]*content=[""']([^""']+)[""']",
                RegexOptions.IgnoreCase);
            if (!m.Success)
                m = Regex.Match(html, $@"<meta[^>]*content=[""']([^""']+)[""'][^>]*property=[""']og:{prop}[""']",
                    RegexOptions.IgnoreCase);
            return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value) : null;
        }
        var title = Og("title");
        if (string.IsNullOrWhiteSpace(title))
        {
            var tm = Regex.Match(html, @"<title[^>]*>([^<]+)</title>", RegexOptions.IgnoreCase);
            title = tm.Success ? System.Net.WebUtility.HtmlDecode(tm.Groups[1].Value).Trim() : null;
        }
        // 酷狗分享页 SSR：无 og/title，歌名歌手在页面 JSON 里（2026-12-19 真实短链实测）
        string? artist = null;
        var cover = Og("image");
        if (string.IsNullOrWhiteSpace(title))
        {
            var sm = Regex.Match(html, @"""songName""\s*:\s*""([^""]+)""");
            if (sm.Success) title = System.Net.WebUtility.HtmlDecode(sm.Groups[1].Value).Trim();
            var am = Regex.Match(html, @"""singerName""\s*:\s*""([^""]+)""");
            if (am.Success) artist = am.Groups[1].Value.Trim();
            var cm = Regex.Match(html, @"""album_img""\s*:\s*""([^""]+)""");
            if (cover is null && cm.Success) cover = cm.Groups[1].Value.Replace("{size}", "240");
        }
        embed.SetMetadata(string.IsNullOrWhiteSpace(title) ? null : title, artist, cover, embed.IsVip);
    }
}

/// <summary>正文音乐解析缓存（同 VideoBodyCache，按 Body 字符串）。</summary>
public sealed class MusicBodyCache
{
    private string? _key;
    private string? _display;
    private IReadOnlyList<MusicEmbed>? _embeds;
    public string? DisplayBody(string? body) => Get(body).Display;
    public IReadOnlyList<MusicEmbed> Embeds(string? body) => Get(body).Embeds;
    private (string? Display, IReadOnlyList<MusicEmbed> Embeds) Get(string? body)
    {
        if (_embeds is not null && _key == body) return (_display, _embeds);
        _key = body;
        (_display, _embeds) = MusicLinkParser.Split(body);
        return (_display, _embeds);
    }
}
