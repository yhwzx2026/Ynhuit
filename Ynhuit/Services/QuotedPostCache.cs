using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 引用帖子摘要的缓存 + 在飞去重（转载/引用微卡，2026-12-12）。
/// 信息流里多张卡片引用同一原帖时只发一次 GetPostAsync；拉到的摘要按 id 缓存（会话内），
/// 拉失败（原帖已删 / 断网）记负缓存 5 分钟——回落占位、不无限重试，过了再有机会重试。
/// 只拉一层：引用帖自己的引用不再递归拉（摘要里不含它的引用卡）。
/// 实例挂在 AppServices 上（换账号/模式不串数据）；探针可独立构造并注入假拉取。
/// </summary>
public sealed class QuotedPostCache
{
    private static readonly TimeSpan NegativeTtl = TimeSpan.FromMinutes(5);

    private readonly object _lock = new();
    private readonly Dictionary<string, CrosspostParent> _hits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _misses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<CrosspostParent?>> _inFlight = new(StringComparer.Ordinal);

    /// <summary>已缓存的摘要（不触发请求）；没有返回 null。卡片回收/重绑时先查它，命中直接显示不闪。</summary>
    public CrosspostParent? Peek(string postId)
    {
        lock (_lock) return _hits.TryGetValue(postId, out var hit) ? hit : null;
    }

    /// <summary>探针/截图用：预置一条摘要（模拟已拉到）。</summary>
    public void Seed(CrosspostParent parent)
    {
        lock (_lock) { _hits[parent.Id] = parent; _misses.Remove(parent.Id); }
    }

    /// <summary>
    /// 按 id 解析引用帖摘要。fetch 是真正的拉取（AppServices 里传 Data.Feed.GetPostAsync）。
    /// 并发同 id 共享同一在飞任务；失败返回 null 且 5 分钟内不再重试。
    /// </summary>
    public Task<CrosspostParent?> ResolveAsync(string postId, Func<string, CancellationToken, Task<PostDto>> fetch,
        CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_hits.TryGetValue(postId, out var hit)) return Task.FromResult<CrosspostParent?>(hit);
            if (_misses.TryGetValue(postId, out var missedAt) && DateTimeOffset.UtcNow - missedAt < NegativeTtl)
                return Task.FromResult<CrosspostParent?>(null);
            if (_inFlight.TryGetValue(postId, out var running)) return running;
            var task = ResolveCoreAsync(postId, fetch, ct);
            // 同步就完成的任务（fetch 同步抛错）不进在飞表，免得负缓存过期后还拿到这份旧结果。
            if (!task.IsCompleted) _inFlight[postId] = task;
            return task;
        }
    }

    private async Task<CrosspostParent?> ResolveCoreAsync(string postId,
        Func<string, CancellationToken, Task<PostDto>> fetch, CancellationToken ct)
    {
        try
        {
            var post = await fetch(postId, ct).ConfigureAwait(false);
            // 拉回来的帖子 id 对不上（服务端形状异常）当失败处理，别把错帖挂到卡上。
            if (post is null || post.Id != postId) throw new InvalidOperationException("quoted post id mismatch");
            var parent = CrosspostParent.From(post);
            lock (_lock) { _hits[postId] = parent; _misses.Remove(postId); }
            return parent;
        }
        catch
        {
            lock (_lock) _misses[postId] = DateTimeOffset.UtcNow;
            return null;
        }
        finally
        {
            lock (_lock) _inFlight.Remove(postId);
        }
    }
}
