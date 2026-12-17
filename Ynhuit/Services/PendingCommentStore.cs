using System;
using System.Collections.Generic;
using System.Linq;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 刚提交、还没在服务端评论列表里确认到的评论（提交后消失 bug 的 pending 保留），按 postId 存。
/// 2026-12-09 之前它只是 PostDetailViewModel 的实例字段：退出帖子 VM 一销毁就丢了，重进新建 VM 时
/// _pendingComments 为空——服务端列表当时还没收录新评论的话，重进就看不到（用户真机：刚发时能显示，
/// 退出重进马上没了；通知证明服务端其实已收到）。改成 AppServices 级的存储后，退出重进、甚至从通知
/// 跳进来，10 分钟内、服务端列表还没收录时都仍显示“发送中”；服务端版一出现就换真身、从存储里清除。
/// 只放内存（不落盘）：应用重启后 pending 消失是可接受的——重启后直接拉服务端列表裁决。
/// </summary>
public sealed class PendingCommentStore
{
    /// <summary>超过这个时间还没在服务端列表里出现，就不再保留（和 MergePendingComments 的口径一致）。</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private readonly Dictionary<string, List<CommentDto>> _byPost = new(StringComparer.Ordinal);

    /// <summary>登记一条刚提交的评论（dto.Id == "0" 的本地拼装版）。</summary>
    public void Add(string postId, CommentDto dto)
    {
        if (string.IsNullOrEmpty(postId) || dto is null) return;
        lock (_lock)
        {
            if (!_byPost.TryGetValue(postId, out var list)) _byPost[postId] = list = new List<CommentDto>();
            if (!list.Contains(dto)) list.Add(dto);
        }
    }

    /// <summary>取某帖子当前未过期的 pending（副本；调用方合并后用 <see cref="Set"/> 写回仍未确认的）。</summary>
    public List<CommentDto> Take(string postId, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(postId)) return new List<CommentDto>();
        lock (_lock)
        {
            if (!_byPost.TryGetValue(postId, out var list)) return new List<CommentDto>();
            return list.Where(p => !IsExpired(p, now)).ToList();
        }
    }

    /// <summary>写回某帖子仍未确认的 pending（空 = 全部已确认或过期，清掉这一帖的记录）。</summary>
    public void Set(string postId, List<CommentDto> unconfirmed)
    {
        if (string.IsNullOrEmpty(postId)) return;
        lock (_lock)
        {
            if (unconfirmed is null || unconfirmed.Count == 0) _byPost.Remove(postId);
            else _byPost[postId] = unconfirmed.ToList();
        }
    }

    /// <summary>某帖子是否还有未过期的 pending（延迟对账的继续条件）。</summary>
    public bool Has(string postId)
    {
        if (string.IsNullOrEmpty(postId)) return false;
        lock (_lock)
        {
            return _byPost.TryGetValue(postId, out var list) && list.Any(p => !IsExpired(p, DateTimeOffset.UtcNow));
        }
    }

    /// <summary>全部清掉（换账户 / 退出登录时：pending 属于旧账户，不能带到新账户的帖子下面）。</summary>
    public void Clear()
    {
        lock (_lock) _byPost.Clear();
    }

    private static bool IsExpired(CommentDto p, DateTimeOffset now) =>
        p.SubmittedAt is { } at && now - at > Retention;
}
