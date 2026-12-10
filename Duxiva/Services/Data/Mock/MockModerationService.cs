using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Duxiva.Models;

namespace Duxiva.Services.Data.Mock;

/// <summary>
/// 版主后台假数据，按社区懒加载、存在内存里（改动在本次运行内可见）：
/// 规则 4 条；队列取该社区真实存在的帖子 / 评论（3 条待处理 + 1 条已处理）；封禁 2 条（1 永久 + 1 七天）；日志 3 条。
/// 每页 10 条（"o&lt;偏移&gt;" 游标）。当前账户在 Mock 里视为所有社区的版主。
/// </summary>
public sealed class MockModerationService(MockStore store) : IModerationService
{
    private const int PageSize = 10;
    private readonly object _lock = new();
    private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModActionResult> _targets = new();   // 帖子 / 评论 id → 版务状态
    private int _seq;

    private sealed class State
    {
        public List<ModRule> Rules = new();
        public List<ModQueueItem> Queue = new();
        public List<CommunityBan> Bans = new();
        public List<ModLogEntry> Log = new();   // 新 → 旧
    }

    private static string Ago(double minutes) =>
        DateTimeOffset.UtcNow.AddMinutes(-minutes).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Snip(string? s) => s is null ? "" : s.Length <= 500 ? s : s[..500] + "…";

    private State For(string community)
    {
        if (_states.TryGetValue(community, out var st)) return st;
        st = new State();
        var n = 0;
        string Rid() => $"rule_{community.ToLowerInvariant()}_{++n}";
        st.Rules.AddRange(new[]
        {
            new ModRule { Id = Rid(), Position = 1, Title = "友善交流", Description = "禁止人身攻击、骚扰和歧视性言论，对事不对人。", AppliesTo = RuleAppliesTo.Both },
            new ModRule { Id = Rid(), Position = 2, Title = "标题需说明具体问题", Description = "求助帖请在标题里写清楚问题，不要只写「求助」「急」。", AppliesTo = RuleAppliesTo.Post },
            new ModRule { Id = Rid(), Position = 3, Title = "禁止广告和引流", Description = "未经版主同意不得发布推广链接、二维码或私信引流。", AppliesTo = RuleAppliesTo.Both },
            new ModRule { Id = Rid(), Position = 4, Title = "剧透请打标签", Description = "涉及新版本或剧情的内容请标记剧透。", AppliesTo = RuleAppliesTo.Post },
        });

        var posts = store.AllPosts().Where(p => string.Equals(p.Subduxiva, community, StringComparison.OrdinalIgnoreCase)).ToList();
        var comments = posts.SelectMany(p => MockStore.Flatten(p.Comments).Where(c => !c.IsApp && !string.IsNullOrEmpty(c.Id)).Select(c => (c, p))).ToList();
        ModTargetPreview PostPreview(PostDto p) => new()
        {
            PostId = p.Id, Community = p.Subduxiva, Title = p.Title, Body = Snip(p.Body), Author = p.Author, AuthorIsBot = p.AuthorIsBot,
            Score = p.Score, Permalink = p.Permalink ?? $"/v/{p.Subduxiva}/comments/{p.Id}", CreatedAt = Ago(60 * 26),
        };
        ModTargetPreview CommentPreview(CommentDto c, PostDto p) => new()
        {
            PostId = p.Id, CommentId = c.Id, Community = p.Subduxiva, Title = p.Title, Body = Snip(c.Body), Author = c.Author,
            AuthorIsBot = c.AuthorIsBot, Score = c.Score, Permalink = $"/v/{p.Subduxiva}/comments/{p.Id}/_/{c.Id}", CreatedAt = Ago(60 * 8),
        };
        if (posts.Count > 0)
            st.Queue.Add(new ModQueueItem
            {
                TargetType = "post", TargetId = posts[0].Id, ReportCount = 3, SiteReportCount = 1,
                Reasons = { new() { Reason = "community_rule", Rule = "标题需说明具体问题", Count = 2 }, new() { Reason = "spam", Count = 1 } },
                Notes = { "标题看不出要问什么", "同样的内容昨天也发过" }, FirstReportedAt = Ago(60 * 5), LastReportedAt = Ago(40), Target = PostPreview(posts[0]),
            });
        if (comments.Count > 0)
            st.Queue.Add(new ModQueueItem
            {
                TargetType = "comment", TargetId = comments[0].c.Id, ReportCount = 2, SiteReportCount = 2,
                Reasons = { new() { Reason = "harassment", Count = 2 } }, Notes = { "阴阳怪气，针对楼主" },
                FirstReportedAt = Ago(90), LastReportedAt = Ago(12), Target = CommentPreview(comments[0].c, comments[0].p),
            });
        if (comments.Count > 1)
        {
            var (c, p) = comments[^1];
            var prev = CommentPreview(c, p); prev.Removed = true; prev.Filtered = true; prev.RemovalReason = "命中 AutoMod 规则：外部链接";
            st.Queue.Add(new ModQueueItem
            {
                TargetType = "comment", TargetId = c.Id, ReportCount = 1, Reasons = { new() { Reason = "automod", Rule = "外部链接", Count = 1 } },
                FirstReportedAt = Ago(3), LastReportedAt = Ago(3), Target = prev,
            });
        }
        if (posts.Count > 1)
            st.Queue.Add(new ModQueueItem
            {
                TargetType = "post", TargetId = posts[1].Id, ReportCount = 1, SiteReportCount = 1, Reasons = { new() { Reason = "misinformation", Count = 1 } },
                Status = ModQueueStatus.Resolved, Resolution = ModActions.DismissReports, ResolvedBy = store.Me.Name, ResolvedAt = Ago(60 * 20),
                FirstReportedAt = Ago(60 * 30), LastReportedAt = Ago(60 * 30), Target = PostPreview(posts[1]),
            });
        st.Queue.Sort((a, b) => string.CompareOrdinal(b.LastReportedAt, a.LastReportedAt));

        st.Bans.Add(new CommunityBan { Username = "spam_king_88", Reason = "多次发布广告链接", ModNote = "第三次了，直接永久", BannedBy = store.Me.Name, CreatedAt = Ago(60 * 24 * 6) });
        st.Bans.Add(new CommunityBan { Username = "AngryGamer42", Reason = "人身攻击其他用户（规则 1）", ModNote = "先封七天观察", ExpiresAt = DateTimeOffset.UtcNow.AddDays(5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), BannedBy = store.Me.Name, CreatedAt = Ago(60 * 24 * 2) });

        st.Log.Add(new ModLogEntry { Id = NextLogId(), Action = ModActions.Ban, Actor = store.Me.Name, TargetType = "user", TargetUser = "AngryGamer42", Details = { ["duration_days"] = "7", ["reason"] = "人身攻击其他用户（规则 1）" }, CreatedAt = Ago(60 * 24 * 2) });
        if (comments.Count > 1)
            st.Log.Add(new ModLogEntry { Id = NextLogId(), Action = ModActions.Filter, Actor = "AutoModerator", ByAutoMod = true, TargetType = "comment", TargetId = comments[^1].c.Id, TargetUser = comments[^1].c.Author, Details = { ["rule_name"] = "外部链接" }, CreatedAt = Ago(3) });
        st.Log.Add(new ModLogEntry { Id = NextLogId(), Action = ModActions.EditRules, Actor = store.Me.Name, TargetType = "rules", Details = { ["count"] = "4" }, CreatedAt = Ago(60 * 24 * 10) });
        st.Log.Sort((a, b) => string.CompareOrdinal(b.CreatedAt, a.CreatedAt));
        _states[community] = st;
        return st;
    }

    private static readonly HashSet<string> LoggedActions = new()
    {
        ModActions.Remove, ModActions.Approve, ModActions.Lock, ModActions.Unlock, ModActions.Sticky, ModActions.Unsticky, ModActions.MarkNsfw,
        ModActions.UnmarkNsfw, ModActions.MarkSpoiler, ModActions.UnmarkSpoiler, ModActions.DismissReports, ModActions.Ban, ModActions.Unban,
        ModActions.EditRules, ModActions.Filter, ModActions.Report, ModActions.Reply, ModActions.EditAutoMod,
    };

    private string NextLogId() => $"log_mock{Interlocked.Increment(ref _seq)}";

    private void AddLog(State st, string action, string targetType, string? targetId, string? targetUser, Dictionary<string, string>? details = null) =>
        st.Log.Insert(0, new ModLogEntry
        {
            Id = NextLogId(), Action = action, Actor = store.Me.Name, TargetType = targetType, TargetId = targetId, TargetUser = targetUser,
            Details = details ?? new(), CreatedAt = Ago(0),
        });

    private static ModRule Copy(ModRule r) => new() { Id = r.Id, Position = r.Position, Title = r.Title, Description = r.Description, AppliesTo = r.AppliesTo };

    public Task<List<ModRule>> GetRulesAsync(string community, CancellationToken ct = default) => store.Reply(() =>
    {
        lock (_lock) return For(community).Rules.Select(Copy).ToList();
    }, ct);

    public Task<List<ModRule>> SetRulesAsync(string community, IReadOnlyList<ModRule> rules, CancellationToken ct = default) => store.Reply(() =>
    {
        if (rules.Count > RuleAppliesTo.MaxRules) throw new ApiException($"最多 {RuleAppliesTo.MaxRules} 条规则", 400, code: "validation_failed");
        foreach (var r in rules)
        {
            if (string.IsNullOrWhiteSpace(r.Title) || r.Title.Trim().Length > 100) throw new ApiException("规则标题为 1–100 个字", 400, code: "validation_failed");
            if (r.AppliesTo is not (RuleAppliesTo.Post or RuleAppliesTo.Comment or RuleAppliesTo.Both)) throw new ApiException("applies_to 不合法", 400, code: "validation_failed");
        }
        lock (_lock)
        {
            var st = For(community);
            var known = st.Rules.Select(r => r.Id).ToHashSet();
            if (rules.FirstOrDefault(r => !string.IsNullOrEmpty(r.Id) && !known.Contains(r.Id)) is { } bad)
                throw new ApiException("规则不存在：" + bad.Id, 400, code: "validation_failed");
            st.Rules = rules.Select((r, i) => new ModRule
            {
                Id = string.IsNullOrEmpty(r.Id) ? store.NextId("rule") : r.Id, Position = i + 1, Title = r.Title.Trim(),
                Description = r.Description?.Trim() ?? "", AppliesTo = r.AppliesTo,
            }).ToList();
            AddLog(st, ModActions.EditRules, "rules", null, null, new() { ["count"] = st.Rules.Count.ToString(CultureInfo.InvariantCulture) });
            return st.Rules.Select(Copy).ToList();
        }
    }, ct);

    public Task<PagedResult<ModQueueItem>> GetModQueueAsync(string community, string status = ModQueueStatus.Open, string? kind = null,
        string? cursor = null, CancellationToken ct = default) => store.Reply(() =>
    {
        if (status is not (ModQueueStatus.Open or ModQueueStatus.Resolved)) throw new ApiException("status 只能是 open / resolved", 400, code: "validation_failed");
        if (kind is not (null or "" or "post" or "comment")) throw new ApiException("kind 只能是 post / comment", 400, code: "validation_failed");
        lock (_lock)
        {
            var items = For(community).Queue.Where(q => q.Status == status && (string.IsNullOrEmpty(kind) || q.TargetType == kind));
            if (status == ModQueueStatus.Resolved) items = items.OrderByDescending(q => q.ResolvedAt, StringComparer.Ordinal);
            return MockStore.Page(items, cursor, PageSize);
        }
    }, ct);

    private ModActionResult StateOf(string type, string id, PostDto? post, CommentDto? comment)
    {
        if (!_targets.TryGetValue(id, out var s))
            _targets[id] = s = new ModActionResult { TargetType = type, TargetId = id };
        s.Post = post; s.Comment = comment;
        return s;
    }

    private void Resolve(string targetId, string resolution)
    {
        foreach (var st in _states.Values)
            foreach (var q in st.Queue.Where(q => q.TargetId == targetId && q.Status == ModQueueStatus.Open))
            {
                q.Status = ModQueueStatus.Resolved; q.Resolution = resolution; q.ResolvedBy = store.Me.Name; q.ResolvedAt = Ago(0);
            }
    }

    private static ModActionResult Snapshot(ModActionResult s) => new()
    {
        TargetType = s.TargetType, TargetId = s.TargetId, Removed = s.Removed, RemovalReason = s.RemovalReason, Filtered = s.Filtered,
        Locked = s.Locked, Stickied = s.Stickied, Nsfw = s.Nsfw, Spoiler = s.Spoiler, Post = s.Post, Comment = s.Comment,
    };

    public Task<ModActionResult> ModeratePostAsync(string postId, ModActionRequest request, CancellationToken ct = default) => store.Reply(() =>
    {
        lock (_lock)
        {
            var p = store.AllPosts().FirstOrDefault(x => x.Id == postId) ?? throw new ApiException("帖子不存在", 404, code: "not_found");
            var s = StateOf("post", postId, p, null);
            Apply(s, request, isPost: true);
            var st = For(p.Subduxiva);
            AddLog(st, request.Action, "post", postId, p.Author, Details(request));
            return Snapshot(s);
        }
    }, ct);

    public Task<ModActionResult> ModerateCommentAsync(string commentId, ModActionRequest request, CancellationToken ct = default) => store.Reply(() =>
    {
        lock (_lock)
        {
            var (c, p) = store.FindComment(commentId) ?? throw new ApiException("评论不存在", 404, code: "not_found");
            if (!ModActions.CommentActions.Contains(request.Action)) throw new ApiException("评论不支持该操作：" + request.Action, 400, code: "validation_failed");
            var s = StateOf("comment", commentId, p, c);
            s.Post = null;
            Apply(s, request, isPost: false);
            AddLog(For(p.Subduxiva), request.Action, "comment", commentId, c.Author, Details(request));
            return Snapshot(s);
        }
    }, ct);

    private static Dictionary<string, string> Details(ModActionRequest r) =>
        string.IsNullOrWhiteSpace(r.Reason) ? new() : new() { ["reason"] = r.Reason.Trim() };

    private void Apply(ModActionResult s, ModActionRequest r, bool isPost)
    {
        if ((r.Reason?.Length ?? 0) > 300) throw new ApiException("原因最多 300 字", 400, code: "validation_failed");
        switch (r.Action)
        {
            case ModActions.Remove: s.Removed = true; s.Filtered = false; s.RemovalReason = r.Reason?.Trim() ?? ""; Resolve(s.TargetId, r.Action); break;
            case ModActions.Approve: s.Removed = false; s.Filtered = false; s.RemovalReason = null; Resolve(s.TargetId, r.Action); break;
            case ModActions.DismissReports: Resolve(s.TargetId, r.Action); break;
            case ModActions.Lock when isPost: s.Locked = true; break;
            case ModActions.Unlock when isPost: s.Locked = false; break;
            case ModActions.Sticky when isPost: s.Stickied = true; break;
            case ModActions.Unsticky when isPost: s.Stickied = false; break;
            case ModActions.MarkNsfw when isPost: s.Nsfw = true; break;
            case ModActions.UnmarkNsfw when isPost: s.Nsfw = false; break;
            case ModActions.MarkSpoiler when isPost: s.Spoiler = true; break;
            case ModActions.UnmarkSpoiler when isPost: s.Spoiler = false; break;
            default: throw new ApiException("不支持的操作：" + r.Action, 400, code: "validation_failed");
        }
    }

    private static CommunityBan Copy(CommunityBan b) => new()
    {
        Username = b.Username, Reason = b.Reason, ModNote = b.ModNote, ExpiresAt = b.ExpiresAt, BannedBy = b.BannedBy, CreatedAt = b.CreatedAt,
    };

    public Task<PagedResult<CommunityBan>> GetBansAsync(string community, string? cursor = null, CancellationToken ct = default) => store.Reply(() =>
    {
        lock (_lock) return MockStore.Page(For(community).Bans.Select(Copy), cursor, PageSize);
    }, ct);

    public Task<CommunityBan> BanUserAsync(string community, string username, BanRequest request, CancellationToken ct = default) => store.Reply(() =>
    {
        if (request.DurationDays is { } d && (d < 1 || d > BanRequest.MaxDays)) throw new ApiException("封禁天数为 1–365，或留空表示永久", 400, code: "validation_failed");
        if ((request.Reason?.Length ?? 0) > 300 || (request.ModNote?.Length ?? 0) > 500) throw new ApiException("原因最多 300 字，备注最多 500 字", 400, code: "validation_failed");
        if (string.IsNullOrWhiteSpace(username)) throw new ApiException("用户不存在", 404, code: "not_found");
        if (string.Equals(username, store.Me.Name, StringComparison.OrdinalIgnoreCase))
            throw new ApiException("不能封禁版主", 403, code: "forbidden");
        lock (_lock)
        {
            var st = For(community);
            st.Bans.RemoveAll(b => string.Equals(b.Username, username, StringComparison.OrdinalIgnoreCase));
            var ban = new CommunityBan
            {
                Username = username, Reason = request.Reason?.Trim() ?? "", ModNote = request.ModNote?.Trim() ?? "", BannedBy = store.Me.Name, CreatedAt = Ago(0),
                ExpiresAt = request.DurationDays is { } days ? DateTimeOffset.UtcNow.AddDays(days).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : null,
            };
            st.Bans.Insert(0, ban);
            var det = new Dictionary<string, string> { ["duration_days"] = request.DurationDays?.ToString(CultureInfo.InvariantCulture) ?? "permanent" };
            if (!string.IsNullOrEmpty(ban.Reason)) det["reason"] = ban.Reason;
            AddLog(st, ModActions.Ban, "user", null, username, det);
            return Copy(ban);
        }
    }, ct);

    public Task UnbanUserAsync(string community, string username, CancellationToken ct = default) => store.Reply(() =>
    {
        lock (_lock)
        {
            var st = For(community);
            if (string.IsNullOrWhiteSpace(username)) throw new ApiException("用户不存在", 404, code: "not_found");
            if (st.Bans.RemoveAll(b => string.Equals(b.Username, username, StringComparison.OrdinalIgnoreCase)) > 0)   // 没被封：幂等
                AddLog(st, ModActions.Unban, "user", null, username);
        }
    }, ct);

    public Task<PagedResult<ModLogEntry>> GetModLogAsync(string community, string? action = null, string? cursor = null, CancellationToken ct = default) => store.Reply(() =>
    {
        if (!string.IsNullOrEmpty(action) && !LoggedActions.Contains(action)) throw new ApiException("未知的操作类型：" + action, 400, code: "validation_failed");
        lock (_lock)
        {
            var items = For(community).Log.Where(l => string.IsNullOrEmpty(action) || l.Action == action)
                .Select(l => new ModLogEntry
                {
                    Id = l.Id, Action = l.Action, Actor = l.Actor, ByAdmin = l.ByAdmin, ByAutoMod = l.ByAutoMod, TargetType = l.TargetType,
                    TargetId = l.TargetId, TargetUser = l.TargetUser, Details = new(l.Details), CreatedAt = l.CreatedAt,
                });
            return MockStore.Page(items, cursor, PageSize);
        }
    }, ct);
}
