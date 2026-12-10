using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Duxiva.Models;

namespace Duxiva.Services.Data.Mock;

/// <summary>
/// 收件箱假数据：10 条通知覆盖服务端全部类型（评论回复 / 帖子回复 / 提及 / 社区新帖 / 社区热门 / 版主移除），前 4 条未读。
/// 帖子和评论 id 取自 MockStore 里真实存在的帖子，点开能跳到帖子详情并高亮评论。每页 7 条，便于看到「加载更多」。
/// </summary>
public sealed class MockNotificationService : INotificationService
{
    private const int PageSize = 7;
    private readonly MockStore _store;
    private readonly object _lock = new();
    private readonly List<NotificationDto> _items;

    public MockNotificationService(MockStore store)
    {
        _store = store;
        _items = Build(store);
    }

    private static List<NotificationDto> Build(MockStore store)
    {
        var now = DateTimeOffset.UtcNow;
        string Ago(double minutes) => now.AddMinutes(-minutes).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        PostDto? Post(string id) => store.AllPosts().FirstOrDefault(p => p.Id == id);
        static string Snip(string s) => s.Length <= 200 ? s : s[..200];

        var pc = store.HomePost;                                   // Alienware 装机帖（有多层评论）
        var pcRoots = pc.Comments.Where(c => !c.IsApp).ToList();
        var deep = pcRoots.SelectMany(c => c.Replies).SelectMany(r => r.Replies).FirstOrDefault()   // 第三层
                   ?? pcRoots.SelectMany(c => c.Replies).FirstOrDefault();
        var pcReply2 = pcRoots.Skip(1).SelectMany(c => c.Replies).Skip(1).FirstOrDefault();
        var vibe = Post("t3_vibecoding_blackhole");
        var vibeC = vibe?.Comments.FirstOrDefault(c => !c.IsApp);
        var ice = Post("t3_travel_iceland");
        var iceC = ice?.Comments.FirstOrDefault(c => !c.IsApp);
        var aocChallenge = Post("t3_aoc_challenge");
        var aocTips = Post("t3_aoc_daily_tips");
        var aocCommon = Post("t3_aoc_commonwealth");

        var list = new List<NotificationDto>();
        var n = 0;
        void Add(string kind, bool read, double minutesAgo, string? actor, PostDto? post, CommentDto? comment, string? message = null, string? snippet = null)
        {
            if (post is null) return;
            list.Add(new NotificationDto
            {
                Id = $"ntf_{++n:00}", Kind = kind, Read = read, CreatedAt = Ago(minutesAgo), Actor = actor,
                Community = post.Subduxiva, PostId = post.Id, PostTitle = post.Title,
                CommentId = comment?.Id, CommentSnippet = comment is null ? snippet : Snip(comment.Body), Message = message,
            });
        }

        Add(NotificationKinds.CommentReply, false, 4, deep?.Author ?? "TheMiskeenBoy", pc, deep);
        Add(NotificationKinds.Mention, false, 26, vibeC?.Author ?? "pixel_pizza", vibe, vibeC);
        Add(NotificationKinds.PostReply, false, 95, iceC?.Author ?? "NordicRoads", ice, iceC);
        Add(NotificationKinds.CommunityPopular, false, 60 * 5, null, aocTips, null);
        Add(NotificationKinds.CommentReply, true, 60 * 20, pcReply2?.Author ?? "ThermalPasteChef", pc, pcReply2);
        Add(NotificationKinds.ModRemoval, true, 60 * 30, null, aocChallenge, null, "违反社区规则第 2 条：标题需要说明具体问题，请修改后重新发布。");
        Add(NotificationKinds.CommunityPost, true, 60 * 50, "aoc_helper", aocTips, null);
        Add(NotificationKinds.Mention, true, 60 * 24 * 4, "PolishWinged", aocCommon, null, snippet: "感谢 @Relevant-Sweet999 之前分享的外交顺序，照着打终于统一了联邦！");
        Add(NotificationKinds.PostReply, true, 60 * 24 * 8, null, vibe, null, snippet: "这个效果太酷了，能分享一下用的是什么引擎吗？");
        Add(NotificationKinds.CommunityPopular, true, 60 * 24 * 13, null, vibe, null);
        return list;
    }

    private static NotificationDto Copy(NotificationDto x) => new()
    {
        Id = x.Id, Kind = x.Kind, Read = x.Read, CreatedAt = x.CreatedAt, Actor = x.Actor, Community = x.Community,
        PostId = x.PostId, PostTitle = x.PostTitle, CommentId = x.CommentId, CommentSnippet = x.CommentSnippet, Message = x.Message,
    };

    public Task<PagedResult<NotificationDto>> ListAsync(string? cursor = null, CancellationToken ct = default) => _store.Reply(() =>
    {
        lock (_lock)
        {
            var start = cursor is not null && cursor.StartsWith('n') && int.TryParse(cursor[1..], out var s) ? s : 0;
            var page = _items.Skip(start).Take(PageSize).Select(Copy).ToList();
            var next = start + PageSize < _items.Count ? "n" + (start + PageSize) : null;
            return new PagedResult<NotificationDto> { Items = page, NextCursor = next };
        }
    }, ct);

    public Task<UnreadCount> GetUnreadCountAsync(CancellationToken ct = default) => _store.Reply(() =>
    {
        lock (_lock) return new UnreadCount { Count = _items.Count(x => !x.Read) };
    }, ct);

    public Task MarkReadAsync(string id, CancellationToken ct = default) => _store.Reply(() =>
    {
        lock (_lock)
        {
            var x = _items.FirstOrDefault(i => i.Id == id) ?? throw new ApiException("通知不存在", 404);
            x.Read = true;
        }
    }, ct);

    public Task<int> MarkAllReadAsync(string? upToId = null, CancellationToken ct = default) => _store.Reply(() =>
    {
        lock (_lock)
        {
            var from = upToId is null ? 0 : Math.Max(0, _items.FindIndex(i => i.Id == upToId));
            var marked = 0;
            for (var i = from; i < _items.Count; i++)
                if (!_items[i].Read) { _items[i].Read = true; marked++; }
            return marked;
        }
    }, ct);

    // 通知偏好（与服务端一致：默认全开，PUT 部分更新，空对象 400）
    private readonly NotificationSettings _settings = new() { PostReply = true, CommentReply = true, Mention = true, Community = true, Push = true };

    private NotificationSettings CopySettings() => new()
        { PostReply = _settings.PostReply, CommentReply = _settings.CommentReply, Mention = _settings.Mention, Community = _settings.Community, Push = _settings.Push };

    public Task<NotificationSettings> GetSettingsAsync(CancellationToken ct = default) => _store.Reply(() =>
    {
        lock (_lock) return CopySettings();
    }, ct);

    public Task<NotificationSettings> UpdateSettingsAsync(NotificationSettings patch, CancellationToken ct = default) => _store.Reply(() =>
    {
        lock (_lock)
        {
            if (patch.PostReply is null && patch.CommentReply is null && patch.Mention is null && patch.Community is null && patch.Push is null)
                throw new ApiException("at least one setting is required", 400);
            _settings.PostReply = patch.PostReply ?? _settings.PostReply;
            _settings.CommentReply = patch.CommentReply ?? _settings.CommentReply;
            _settings.Mention = patch.Mention ?? _settings.Mention;
            _settings.Community = patch.Community ?? _settings.Community;
            _settings.Push = patch.Push ?? _settings.Push;
            return CopySettings();
        }
    }, ct);
}
