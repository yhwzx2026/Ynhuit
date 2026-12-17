using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 仓库小卡元数据（简介/star/语言）的缓存 + 在飞去重（2026-12-13，照 QuotedPostCache 模式）。
/// 三家公开 API（2026-12-13 实测通，字段逐个核实过）：
/// - GitHub：GET https://api.github.com/repos/{owner}/{repo}（无 token 每 IP 60 次/小时，
///   实测 x-ratelimit-remaining 正常递减；字段 description / stargazers_count / language）
/// - Gitee：GET https://gitee.com/api/v5/repos/{owner}/{repo}
///   （字段 description / stargazers_count / language，与 GitHub 同名）
/// - GitLab：GET https://gitlab.com/api/v4/projects/{owner%2Frepo}
///   （字段 description / star_count；项目接口没有 language，不为它多发一次请求）
/// 拉到按 Key 缓存（会话内）；拉失败（仓库不存在/限流/断网）记负缓存 5 分钟，
/// 小卡回落只显示平台+owner/repo、照样能点，不白屏不报错、不重试轰炸。
/// 实例挂在 AppServices 上；探针可独立构造并注入假拉取。
/// </summary>
public sealed class RepoMetadataCache
{
    private static readonly TimeSpan NegativeTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(15);

    private readonly object _lock = new();
    private readonly Dictionary<string, RepoMetadata> _hits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _misses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<RepoMetadata?>> _inFlight = new(StringComparer.Ordinal);
    private readonly HttpClient _http;

    public RepoMetadataCache(HttpMessageHandler? handler = null)
    {
        _http = handler is null
            ? new HttpClient(new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseProxy = true,   // 与 YunhuApiClient/CxSearchService 一致：走系统代理
            })
            : new HttpClient(handler);
        _http.Timeout = FetchTimeout;
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Ynhuit/0.1");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
    }

    /// <summary>已缓存的元数据（不触发请求）；没有返回 null。</summary>
    public RepoMetadata? Peek(RepoEmbed embed)
    {
        lock (_lock) return _hits.TryGetValue(embed.Key, out var hit) ? hit : null;
    }

    /// <summary>探针/截图用：预置一条元数据（模拟已拉到）。</summary>
    public void Seed(RepoEmbed embed, RepoMetadata metadata)
    {
        lock (_lock) { _hits[embed.Key] = metadata; _misses.Remove(embed.Key); }
    }

    /// <summary>解析元数据：并发同仓库共享同一在飞任务；失败返回 null 且 5 分钟内不再重试。
    /// fetch 可注入（探针用假拉取）；不传走三家公开 API。</summary>
    public Task<RepoMetadata?> ResolveAsync(RepoEmbed embed,
        Func<RepoEmbed, CancellationToken, Task<RepoMetadata?>>? fetch = null,
        CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_hits.TryGetValue(embed.Key, out var hit)) return Task.FromResult<RepoMetadata?>(hit);
            if (_misses.TryGetValue(embed.Key, out var missedAt) && DateTimeOffset.UtcNow - missedAt < NegativeTtl)
                return Task.FromResult<RepoMetadata?>(null);
            if (_inFlight.TryGetValue(embed.Key, out var running)) return running;
            var task = ResolveCoreAsync(embed, fetch ?? FetchFromApiAsync, ct);
            if (!task.IsCompleted) _inFlight[embed.Key] = task;
            return task;
        }
    }

    private async Task<RepoMetadata?> ResolveCoreAsync(RepoEmbed embed,
        Func<RepoEmbed, CancellationToken, Task<RepoMetadata?>> fetch, CancellationToken ct)
    {
        try
        {
            var meta = await fetch(embed, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("repo metadata unavailable");
            lock (_lock) { _hits[embed.Key] = meta; _misses.Remove(embed.Key); }
            return meta;
        }
        catch
        {
            lock (_lock) _misses[embed.Key] = DateTimeOffset.UtcNow;
            return null;
        }
        finally
        {
            lock (_lock) _inFlight.Remove(embed.Key);
        }
    }

    /// <summary>三家公开 API 的请求地址（owner/repo 逐段转义；GitLab 项目路径整段转义，/ 变 %2F）。</summary>
    public static string ApiUrl(RepoEmbed embed) => embed.Platform switch
    {
        RepoPlatform.GitHub =>
            $"https://api.github.com/repos/{Uri.EscapeDataString(embed.Owner)}/{Uri.EscapeDataString(embed.Repo)}",
        RepoPlatform.Gitee =>
            $"https://gitee.com/api/v5/repos/{Uri.EscapeDataString(embed.Owner)}/{Uri.EscapeDataString(embed.Repo)}",
        _ => $"https://gitlab.com/api/v4/projects/{Uri.EscapeDataString(embed.FullName)}",
    };

    private async Task<RepoMetadata?> FetchFromApiAsync(RepoEmbed embed, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(ApiUrl(embed), ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;   // 404 不存在 / 403 限流等：回落兜底卡，负缓存防轰炸
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseMetadata(embed.Platform, json);
    }

    /// <summary>解析三家 API 响应（字段名 2026-12-13 实测核实）；形状不对返回 null 走兜底。</summary>
    public static RepoMetadata? ParseMetadata(RepoPlatform platform, string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        JsonObject? obj;
        try { obj = JsonNode.Parse(json) as JsonObject; }
        catch { return null; }
        if (obj is null) return null;
        var description = GetString(obj, "description");
        // GitHub/Gitee 是 stargazers_count，GitLab 是 star_count；language 只有 GitHub/Gitee 有。
        var stars = GetLong(obj, platform == RepoPlatform.GitLab ? "star_count" : "stargazers_count");
        var language = platform == RepoPlatform.GitLab ? null : GetString(obj, "language");
        if (description is null && stars is null && language is null) return null;
        return new RepoMetadata(
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            stars,
            string.IsNullOrWhiteSpace(language) ? null : language.Trim());
    }

    private static string? GetString(JsonObject obj, string key) =>
        obj[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static long? GetLong(JsonObject obj, string key)
    {
        if (obj[key] is not JsonValue v) return null;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<double>(out var d)) return (long)d;
        return null;
    }
}
