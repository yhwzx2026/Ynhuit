// 第三方 CX 搜索（深度搜索用；不是云湖官方接口）。
//   POST https://api.qianlinjiaxi.qzz.io/QL-Yhcx_search.php
//   体 {"keyword","ai_split":false,"ai_summary":bool,"max_results":N}
//   返回 {"status":"success","results":[{"keyword","ba":[],"posts":[],"recommend":[],"groups":[]}],"summary":...}
// 规矩（用户定 + 实测）：
//   - 每 IP 每分钟只让调 10 次：客户端自己记调用时间，超了就跳过本次（静默回落到云湖搜索，不报错）。
//   - 结果与总结分开调：结果那次 ai_summary=false，先出结果；总结那次 ai_summary=true，
//     另起一调在后台跑（AI 生成慢还可能失败——summary 为 null / summary_error 有值都算失败），
//     总结到了再补到结果顶部，没到也不拖住结果。
//   - 2026-12-12 抓包实测（8 次，原始包在 goals/goal/hidden_files/cx-summary-probe-20261212/）：
//     ai_summary=true 与 false 返回形状完全一样（顶层只有 status/request/keywords/results/stats，
//     无 summary、无 summary_error），request 回显 ai_summary=true 说明服务端认参数但不生成，
//     耗时就是纯搜索耗时（max_results=3/10/100、ai_split 开关、默认参数全一样）。服务端 AI 总结
//     目前是死的，数据量大小无关。客户端因此：总结调用仍发（服务端恢复了自动生效，max_results
//     降到 3 少喂数据），拿不到就用已拉到的 CX 结果在本地拼兜底总结卡（BuildLocalSummary，
//     措辞明说 AI 不可用，不冒充 AI 生成）；失败诊断记进 crash.log（cx-summary）。
//   - 返回里 msgId、senderId 被脱敏成“根据隐私政策，此内容无法显示”，所以搜出来的群聊消息只能看，
//     没法直接跳进会话；ba/posts/recommend/groups 四个维度各自截断到 max_results。
//   - posts 的 content 是全文（不是列表接口那种“部分预览”），直接当正文用。
// 失败（HTTP 非 200 / status != success / 解析失败 / 超时 / 被限流）一律返回 null，
// 调用方当作“没有 CX 结果”继续用云湖搜索，绝不报错白屏。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;
using Ynhuit.Services.Data.Http;

namespace Ynhuit.Services.Data.Http;

/// <summary>CX 搜索返回的一条推荐群聊。</summary>
public sealed record CxRecommendGroup(string GroupId, string Name, string Introduction, int Headcount, string Category, string? AvatarUrl);

/// <summary>CX 搜索返回的一条群聊消息（只能看：msgId / senderId 已脱敏，跳不进会话）。</summary>
public sealed record CxGroupMessage(string GroupId, string GroupName, string SenderNickname, string? SenderAvatar, string Content, string TimeText, string Type);

/// <summary>CX 搜索返回的一组群聊消息（按群分）。</summary>
public sealed record CxGroupMessages(string GroupId, string GroupName, List<CxGroupMessage> Messages);

/// <summary>CX 搜索一次调用的全部结果（summary 另调，不在这里）。</summary>
public sealed class CxSearchResult
{
    public List<PostDto> Posts { get; init; } = new();
    public List<CommunityInfo> Communities { get; init; } = new();
    public List<CxRecommendGroup> RecommendGroups { get; init; } = new();
    public List<CxGroupMessages> Groups { get; init; } = new();
}

public sealed class CxSearchService
{
    public const string DefaultEndpoint = "https://api.qianlinjiaxi.qzz.io/QL-Yhcx_search.php";

    /// <summary>每 IP 每分钟 10 次：超过就跳过，不发请求。</summary>
    private const int MaxCallsPerMinute = 10;

    /// <summary>结果调用超时（实测搜索本身 4–7 秒，curl 全程 9–19 秒，留 30 秒）。</summary>
    private static readonly TimeSpan ResultsTimeout = TimeSpan.FromSeconds(30);

    /// <summary>总结调用超时（AI 生成慢 + 服务端重试 3 次，40 秒都未必够，放 150 秒；反正是后台跑，不拖结果）。</summary>
    private static readonly TimeSpan SummaryTimeout = TimeSpan.FromSeconds(150);

    private readonly HttpClient _http;
    private readonly string _endpoint;

    // 限流记账（静态：整个进程共用一个额度，跟服务端“每 IP”对齐）。
    private static readonly object _gate = new();
    private static readonly List<DateTimeOffset> _recentCalls = new();

    public CxSearchService(string? endpoint = null, HttpMessageHandler? handler = null)
    {
        _endpoint = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint;
        _http = handler is null
            ? new HttpClient(new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseProxy = true,   // 跟 YunhuApiClient 一致：走系统代理（海外经 egress 代理才能通）
            })
            : new HttpClient(handler);
    }

    /// <summary>结果调用（ai_summary=false）：返回四个维度的结果；被限流 / 失败返回 null。</summary>
    public Task<CxSearchResult?> SearchAsync(string keyword, CancellationToken ct = default) =>
        CallAsync(keyword, withSummary: false, maxResults: 50, ct);

    /// <summary>总结调用（ai_summary=true）：只取 summary 字段（Markdown 文本或 null）；被限流 / 失败返回 null。
    /// 2026-12-12 抓包：服务端目前不返回 summary（见文件头），这里仍发一调等它恢复；拿不到由调用方
    /// 用 BuildLocalSummary 兜底。失败时把诊断（HTTP 状态 / 顶层键 / summary_error / request 回显）
    /// 记进 crash.log，真机再出问题能查；不记完整响应正文。</summary>
    public async Task<string?> SummaryAsync(string keyword, CancellationToken ct = default)
    {
        // 少喂点数据：max_results=3（2026-12-12 实测 3/10/100 都拿不到 summary，纯为服务端恢复时
        // 让 AI 少读点、生成快一点，也少拉几百 KB 正文）。
        var (resp, diag) = await CallRawDiagAsync(keyword, withSummary: true, maxResults: 3, SummaryTimeout, ct).ConfigureAwait(false);
        var s = resp?["summary"] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;
        if (string.IsNullOrWhiteSpace(s))
        {
            try { App.LogText("cx-summary", diag); } catch { /* 日志失败绝不影响搜索 */ }
            return null;
        }
        return s;
    }

    /// <summary>本地兜底总结：服务端 AI 总结拿不到时，用已拉到的 CX 结果拼一份 Markdown 要点卡。
    /// 措辞明说 AI 总结暂时不可用，不冒充 AI 生成；帖子带 yunhu://post-detail?id= 内联链接
    /// （询问 tab 的 MarkdownView 点了跳帖子详情）。结果为空返回 null，不拼假总结。</summary>
    public static string? BuildLocalSummary(string keyword, CxSearchResult? result)
    {
        if (result is null) return null;
        var posts = result.Posts.Where(p => p.Id.Length > 0 && p.Title.Trim().Length > 0).Take(5).ToList();
        var groups = result.RecommendGroups.Take(3).ToList();
        var communities = result.Communities.Take(3).ToList();
        if (posts.Count == 0 && groups.Count == 0 && communities.Count == 0) return null;

        var sb = new StringBuilder();
        sb.AppendLine("**AI 总结暂时不可用**，下面是根据搜索结果整理的要点：");
        sb.AppendLine();
        var counts = new List<string>();
        if (result.Posts.Count > 0) counts.Add($"{result.Posts.Count} 篇相关帖子");
        if (result.RecommendGroups.Count > 0) counts.Add($"{result.RecommendGroups.Count} 个相关群聊");
        if (result.Communities.Count > 0) counts.Add($"{result.Communities.Count} 个相关社区");
        if (counts.Count > 0)
            sb.AppendLine($"搜“{keyword}”共找到 {string.Join("、", counts)}。");
        if (posts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("**相关帖子**");
            foreach (var p in posts)
            {
                var title = p.Title.Trim().Replace("[", "［").Replace("]", "］");
                var meta = string.Join(" · ", new[] { p.Subynhuit.Length > 0 ? "v/" + p.Subynhuit : "", p.Author }
                    .Where(x => x.Length > 0));
                sb.AppendLine(meta.Length > 0
                    ? $"- [{title}](yunhu://post-detail?id={p.Id})（{meta}）"
                    : $"- [{title}](yunhu://post-detail?id={p.Id})");
            }
        }
        if (communities.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("**相关社区**");
            foreach (var c in communities)
                sb.AppendLine($"- v/{c.Name}" + (string.IsNullOrWhiteSpace(c.Description) ? "" : $"：{Truncate(c.Description.Trim(), 60)}"));
        }
        if (groups.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("**相关群聊**");
            foreach (var g in groups)
            {
                var line = $"- {g.Name}" + (g.Headcount > 0 ? $"（{g.Headcount} 人）" : "");
                if (!string.IsNullOrWhiteSpace(g.Introduction)) line += $"：{Truncate(g.Introduction.Trim(), 60)}";
                sb.AppendLine(line);
            }
        }
        return sb.ToString().TrimEnd();

        static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
    }

    private async Task<CxSearchResult?> CallAsync(string keyword, bool withSummary, int maxResults, CancellationToken ct)
    {
        var resp = await CallRawAsync(keyword, withSummary, maxResults, ResultsTimeout, ct).ConfigureAwait(false);
        if (resp is null) return null;
        return Parse(resp);
    }

    /// <summary>发一次调用：限流检查 + 超时 + status 校验，失败返回 null（不抛）。</summary>
    private async Task<JsonObject?> CallRawAsync(string keyword, bool withSummary, int maxResults, TimeSpan timeout, CancellationToken ct) =>
        (await CallRawDiagAsync(keyword, withSummary, maxResults, timeout, ct).ConfigureAwait(false)).Obj;

    /// <summary>同 CallRawAsync，另带一行诊断文本（总结失败记日志用）：请求参数、HTTP 状态、耗时、
    /// 顶层键、summary 存在否、summary_error 原文（截断）、request 回显。绝不带完整响应正文。</summary>
    private async Task<(JsonObject? Obj, string Diag)> CallRawDiagAsync(
        string keyword, bool withSummary, int maxResults, TimeSpan timeout, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string Diag(string detail) =>
            $"keyword={keyword} ai_summary={withSummary} max_results={maxResults} elapsed={sw.Elapsed.TotalSeconds:0.0}s {detail}";
        if (string.IsNullOrWhiteSpace(keyword)) return (null, Diag("empty-keyword"));
        lock (_gate)
        {
            var cutoff = DateTimeOffset.UtcNow.AddSeconds(-60);
            _recentCalls.RemoveAll(t => t < cutoff);
            if (_recentCalls.Count >= MaxCallsPerMinute) return (null, Diag("throttled-local"));   // 被限流：跳过，不发请求
            _recentCalls.Add(DateTimeOffset.UtcNow);
        }
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            var body = new JsonObject
            {
                ["keyword"] = keyword,
                ["ai_split"] = false,
                ["ai_summary"] = withSummary,
                ["max_results"] = maxResults,
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            using var resp = await _http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            var http = (int)resp.StatusCode;
            if (!resp.IsSuccessStatusCode) return (null, Diag($"http={http}"));
            var text = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (JsonNode.Parse(text) is not JsonObject obj) return (null, Diag($"http={http} bytes={text.Length} not-json-object"));
            var keys = string.Join(",", obj.Select(kv => kv.Key));
            var summaryState = obj["summary"] switch
            {
                null => "absent",
                JsonValue v when v.TryGetValue<string>(out var s) => $"string len={s?.Length ?? 0}",
                var n => n.GetType().Name,
            };
            var summaryError = obj["summary_error"] is JsonValue ev && ev.TryGetValue<string>(out var et) && et is { Length: > 0 }
                ? et[..Math.Min(et.Length, 300)] : "";
            var echo = obj["request"]?.ToJsonString() ?? "";
            if (echo.Length > 300) echo = echo[..300] + "…";
            var detail = $"http={http} bytes={text.Length} keys=[{keys}] summary={summaryState}" +
                         (summaryError.Length > 0 ? $" summary_error={summaryError}" : "") +
                         (echo.Length > 0 ? $" request={echo}" : "");
            if (obj["status"] is JsonValue sv && sv.TryGetValue<string>(out var st) &&
                !string.Equals(st, "success", StringComparison.OrdinalIgnoreCase))
                return (null, Diag(detail + $" status={st}"));
            return (obj, Diag(detail));
        }
        catch (OperationCanceledException) { return (null, Diag("cancelled-or-timeout")); }
        catch (Exception e) { return (null, Diag($"error={e.GetType().Name}: {e.Message[..Math.Min(e.Message.Length, 200)]}")); }
    }

    /// <summary>解析 results[0] 四个维度：字段缺失 / 形状不对的行直接跳过，不让一行坏数据拖垮整批结果。</summary>
    private static CxSearchResult? Parse(JsonObject obj)
    {
        if (obj["results"] is not JsonArray results || results.Count == 0) return null;
        if (results[0] is not JsonObject r) return null;
        var parsed = new CxSearchResult();
        foreach (var p in r["posts"] as JsonArray ?? new JsonArray())
            if (p is JsonObject po && ParsePost(po) is { } post) parsed.Posts.Add(post);
        foreach (var b in r["ba"] as JsonArray ?? new JsonArray())
            if (b is JsonObject bo && ParseCommunity(bo) is { } comm) parsed.Communities.Add(comm);
        foreach (var g in r["recommend"] as JsonArray ?? new JsonArray())
            if (g is JsonObject go && ParseRecommendGroup(go) is { } grp) parsed.RecommendGroups.Add(grp);
        // 群聊消息：按 groupId 配推荐群的名字（配不上就只显示群聊 + groupId）；每群最多 3 条，总共最多 30 条。
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var g in parsed.RecommendGroups) names[g.GroupId] = g.Name;
        var total = 0;
        foreach (var g in r["groups"] as JsonArray ?? new JsonArray())
        {
            if (g is not JsonObject go) continue;
            var gid = YunhuJson.GetIdStr(go, "groupId");
            if (gid.Length == 0) continue;
            var name = names.TryGetValue(gid, out var n) ? n : "群聊";
            var msgs = new List<CxGroupMessage>();
            foreach (var m in go["messages"] as JsonArray ?? new JsonArray())
            {
                if (total >= 30 || msgs.Count >= 3) break;
                if (m is JsonObject mo && ParseGroupMessage(mo, gid, name) is { } msg)
                {
                    msgs.Add(msg);
                    total++;
                }
            }
            if (msgs.Count > 0) parsed.Groups.Add(new CxGroupMessages(gid, name, msgs));
        }
        return parsed;
    }

    /// <summary>CX 帖子 → PostDto：content 是全文（不是列表预览），直接当正文；没有评论数 / 头像，缺省处理。</summary>
    private static PostDto? ParsePost(JsonObject o)
    {
        var id = YunhuJson.GetIdStr(o, "postId");
        if (id.Length == 0) id = YunhuJson.GetIdStr(o, "id");
        if (id.Length == 0) return null;
        var title = YunhuJson.GetStr(o, "title");
        var ba = YunhuJson.GetStr(o, "ba");
        var content = YunhuJson.GetStr(o, "content");
        var images = Controls.MarkdownView.ExtractImageUrls(content);
        // baId 字段给了才透传（没给记 null 按普通板块，别把缺字段误判成默认主板块 baId=0）。
        long? baId = o["baId"] is null ? null : YunhuJson.GetLong(o, "baId");
        return new PostDto
        {
            Id = id,
            BaId = baId,
            Subynhuit = baId == 0 ? "" : ba,
            SubynhuitColor = ServerMappers.AvatarColor(ba),
            Author = YunhuJson.GetStr(o, "author"),
            Age = ServerMappers.Age(YunhuJson.GetStr(o, "createTime")),
            Title = title,
            Body = content,
            IsMarkdown = true,
            Score = YunhuJson.GetInt(o, "likeNum"),
            CommentCount = 0,
            Image = images.Count > 0 ? images[0] : null,
            Gallery = images.Count > 1 ? images : null,
        };
    }

    /// <summary>CX 分区 → CommunityInfo：ba 在实测里一直是空数组，字段名按云湖同款 + 常见变体容错，缺哪个都不崩。</summary>
    private static CommunityInfo? ParseCommunity(JsonObject o)
    {
        var name = YunhuMappers.FirstNonEmpty(YunhuJson.GetStr(o, "name"), YunhuJson.GetStr(o, "baName"));
        if (name.Length == 0) return null;
        var members = YunhuJson.GetLong(o, "memberNum");
        var posts = YunhuJson.GetLong(o, "postNum");
        var stats = members > 0 || posts > 0
            ? $"{ServerMappers.Count((int)Math.Min(members, int.MaxValue))} 成员 · {ServerMappers.Count((int)Math.Min(posts, int.MaxValue))} 帖"
            : null;
        return new CommunityInfo
        {
            Id = YunhuMappers.FirstNonEmpty(YunhuJson.GetIdStr(o, "id"), YunhuJson.GetIdStr(o, "baId"), name),
            Name = name,
            Icon = YunhuMappers.FirstNonEmpty(YunhuJson.GetStr(o, "avatar"), YunhuJson.GetStr(o, "avatarUrl")),
            IconColor = ServerMappers.AvatarColor(name),
            Description = YunhuJson.GetStr(o, "introduction"),
            StatsLine = stats,
        };
    }

    private static CxRecommendGroup? ParseRecommendGroup(JsonObject o)
    {
        var gid = YunhuJson.GetIdStr(o, "groupId");
        var name = YunhuJson.GetStr(o, "name");
        if (gid.Length == 0 || name.Length == 0) return null;
        return new CxRecommendGroup(
            gid, name,
            YunhuJson.GetStr(o, "introduction"),
            (int)YunhuJson.GetLong(o, "headcount"),
            YunhuJson.GetStr(o, "category"),
            YunhuMappers.FirstNonEmpty(YunhuJson.GetStr(o, "avatarUrl"), YunhuJson.GetStr(o, "avatar")));
    }

    /// <summary>群聊消息：图片类只留“［图片］”占位（content 是图片地址时不直接贴 URL）；其余类型原样显示内容文本。</summary>
    private static CxGroupMessage? ParseGroupMessage(JsonObject o, string groupId, string groupName)
    {
        var content = YunhuJson.GetStr(o, "content");
        var type = YunhuJson.GetStr(o, "type");
        if (type.Length == 0) type = "text";
        if (content.Length == 0 && type != "image") return null;
        if (type == "image") content = "［图片］";
        return new CxGroupMessage(
            groupId, groupName,
            YunhuJson.GetStr(o, "senderNickname"),
            YunhuMappers.FirstNonEmpty(YunhuJson.GetStr(o, "avatarUrl"), YunhuJson.GetStr(o, "avatar")),
            content, YunhuJson.GetStr(o, "timeText"), type);
    }
}
