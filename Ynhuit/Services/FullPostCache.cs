using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 帖子全文缓存 + 在飞去重 + 并发上限（信息流卡片补图，2026-12-15）。
/// 云湖列表接口 content 只是部分预览，多图帖尾图常被截断在预览之外，卡片轮播只能解析前几张、
/// 预览还露半截裸链接。可疑卡片挂到视觉树时按 id 拉一次 post-detail 全文换上；
/// 同 id 只发一次、会话内缓存、失败负缓存 5 分钟、同时最多 3 个请求，不为整页信息流预拉。
/// 实例挂在 AppServices 上；探针可独立构造并注入假拉取。
/// </summary>
public sealed class FullPostCache
{
    private static readonly TimeSpan NegativeTtl = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _gate = new(3);
    private readonly object _lock = new();
    private readonly Dictionary<string, PostDto> _hits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _misses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<PostDto?>> _inFlight = new(StringComparer.Ordinal);

    public Task<PostDto?> ResolveAsync(string postId, Func<string, CancellationToken, Task<PostDto>> fetch,
        CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_hits.TryGetValue(postId, out var hit)) return Task.FromResult<PostDto?>(hit);
            if (_misses.TryGetValue(postId, out var missedAt) && DateTimeOffset.UtcNow - missedAt < NegativeTtl)
                return Task.FromResult<PostDto?>(null);
            if (_inFlight.TryGetValue(postId, out var running)) return running;
            var task = ResolveCoreAsync(postId, fetch, ct);
            if (!task.IsCompleted) _inFlight[postId] = task;
            return task;
        }
    }

    private async Task<PostDto?> ResolveCoreAsync(string postId,
        Func<string, CancellationToken, Task<PostDto>> fetch, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var post = await fetch(postId, ct).ConfigureAwait(false);
            if (post is null || post.Id != postId) throw new InvalidOperationException("full post id mismatch");
            lock (_lock) { _hits[postId] = post; _misses.Remove(postId); }
            return post;
        }
        catch
        {
            lock (_lock) _misses[postId] = DateTimeOffset.UtcNow;
            return null;
        }
        finally
        {
            _gate.Release();
            lock (_lock) _inFlight.Remove(postId);
        }
    }
}
