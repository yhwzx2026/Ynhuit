using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Duxiva.Models;

namespace Duxiva.Services.Data.Http;

/// <summary>
/// 服务端响应 DTO（ServerContracts.cs）→ 界面模型（Models/*）。界面模型保持不变，服务端缺的字段留默认值。
/// 纯函数、无 IO，便于单测；时间相对 <see cref="Now"/>（测试可替换）。
/// </summary>
public static class ServerMappers
{
    public static Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    private const string DeletedName = Loc.DeletedMarker;

    // ---------------- 帖子 ----------------

    public static PostDto ToPost(ServerPost s)
    {
        var p = new PostDto
        {
            Id = s.Id,
            Subduxiva = s.Community,
            Author = s.Author ?? DeletedName,
            AuthorIsBot = s.AuthorIsBot,
            AuthorDxbotsIc = s.AuthorDxbotsIc,
            Age = Age(s.CreatedAt),
            Title = s.Title,
            Body = string.IsNullOrEmpty(s.Body) ? null : s.Body,
            Score = s.Score,
            MyVote = Math.Sign(s.Vote),
            IsSaved = s.Saved,
            CommentCount = s.CommentCount,
            Permalink = string.IsNullOrEmpty(s.Permalink) ? null : s.Permalink,
            Kind = string.IsNullOrEmpty(s.Kind) ? "text" : s.Kind,
            IsMine = s.ViewerIsAuthor,
            IsEdited = !string.IsNullOrEmpty(s.EditedAt),
            IsDeleted = s.Deleted,
            IsNsfw = s.Nsfw, IsSpoiler = s.Spoiler, IsLocked = s.Locked, IsStickied = s.Stickied,
        };
        if (s.Deleted) { p.Title = string.IsNullOrEmpty(s.Title) ? DeletedName : s.Title; p.Body = null; return p; }   // 服务端已隐藏正文 / 作者 / 媒体
        // 链接帖：界面模型没有 url 字段，正文为空时把链接放进正文，至少能看到 / 点开（服务端 url / domain）。
        if (s.Kind == "link" && !string.IsNullOrEmpty(s.Url) && p.Body is null) p.Body = s.Url;

        var media = (s.Media ?? new()).Where(m => m.Status is null or "" or "ready").ToList();
        var images = media.Where(m => m.Kind == "image" && !string.IsNullOrEmpty(m.Url)).ToList();
        if (images.Count > 0)
        {
            p.Image = images[0].Url;
            p.ImageAspect = Aspect(images[0], p.ImageAspect);
            if (images.Count > 1) p.Gallery = images.Select(m => m.Url!).ToList();
        }
        if (media.FirstOrDefault(m => m.Kind is "video" or "embed") is { } v)
        {
            p.VideoUrl = v.Kind == "embed" ? v.Embed?.WatchUrl ?? v.Embed?.EmbedUrl ?? v.Url : v.Url;
            p.VideoSeconds = v.DurationSeconds is { } d ? (int)Math.Round(d) : 0;
            p.VideoAspect = Aspect(v, p.VideoAspect);
            if (p.Image is null && !string.IsNullOrEmpty(v.ThumbnailUrl)) { p.Image = v.ThumbnailUrl; p.ImageAspect = Aspect(v, p.ImageAspect); }
            if (string.IsNullOrEmpty(p.VideoUrl)) p.VideoUrl = null;
        }
        return p;
    }

    public static PagedResult<PostDto> ToPostPage(PagedResult<ServerPost> page) =>
        new() { Items = page.Items.Where(x => !x.Hidden).Select(ToPost).ToList(), NextCursor = page.NextCursor };

    /// <summary>宽 / 高（界面 MediaAspect 用的就是宽高比，0.8~2.0 之间裁剪）。</summary>
    private static double Aspect(ServerMedia m, double fallback) =>
        m.Width > 0 && m.Height > 0 ? Math.Round((double)m.Width / m.Height, 3) : fallback;

    // ---------------- 评论 ----------------

    public static CommentDto ToComment(ServerComment s)
    {
        var app = s.Distinguished == "automod";
        var author = s.Author ?? DeletedName;
        return new CommentDto
        {
            Id = s.Id,
            Author = author,
            AuthorIsBot = s.AuthorIsBot,
            Age = Age(s.CreatedAt),
            Score = s.Score,
            MyVote = Math.Sign(s.Vote),
            IsSaved = s.Saved,
            Edited = !string.IsNullOrEmpty(s.EditedAt),
            IsMine = s.ViewerIsAuthor,
            IsDeleted = s.Deleted,
            Body = s.Deleted && string.IsNullOrEmpty(s.Body) ? DeletedName : s.Body,
            IsApp = app,
            Collapsed = app,                      // AutoModerator 的置顶提示默认折叠（与 Mock 一致）
            AvatarColor = AvatarColor(author),
        };
    }

    /// <summary>
    /// 把前序展平的列表还原成树：按 parent_id 挂到父评论下；父评论不在本列表里（如 /comments/{id}/replies 的结果，
    /// 或者服务端分页截断）时作为根返回。服务端已按所选排序给出同级顺序，这里保持原顺序。
    /// </summary>
    public static List<CommentDto> BuildTree(IEnumerable<ServerComment> flat)
    {
        var roots = new List<CommentDto>();
        var byId = new Dictionary<string, CommentDto>();
        foreach (var s in flat)
        {
            if (byId.ContainsKey(s.Id)) continue;              // 续页重叠时去重
            var c = ToComment(s);
            byId[s.Id] = c;
            if (s.ParentId is { Length: > 0 } pid && byId.TryGetValue(pid, out var parent)) parent.Replies.Add(c);
            else roots.Add(c);
        }
        return roots;
    }

    /// <summary>界面排序 → 服务端 sort（best / top / new）。qa / controversial / old 服务端没有，退回 best。</summary>
    public static string CommentSort(string? sort) => sort is "top" or "new" or "best" ? sort : "best";

    // ---------------- 通知 ----------------

    public static NotificationDto ToNotification(ServerNotification s) => new()
    {
        Id = s.Id,
        Kind = s.Kind,
        Read = s.Read,
        CreatedAt = s.CreatedAt ?? "",
        Actor = s.Actor?.Username is { Length: > 0 } u ? u : null,
        Community = s.Community?.Name is { Length: > 0 } c ? c : null,
        PostId = s.Post?.Id is { Length: > 0 } pid ? pid : null,
        PostTitle = s.Post?.Title,
        CommentId = s.Comment?.Id is { Length: > 0 } cid ? cid : null,
        CommentSnippet = string.IsNullOrEmpty(s.Comment?.Snippet) ? null : s.Comment!.Snippet,
        Message = string.IsNullOrEmpty(s.Message) ? null : s.Message,
    };

    public static PagedResult<NotificationDto> ToNotificationPage(PagedResult<ServerNotification> page) =>
        new() { Items = page.Items.Select(ToNotification).ToList(), NextCursor = page.NextCursor };

    /// <summary>GET comments/{id}/context（根 → 父，按 depth）+ 目标本身 → 单链（每层 Replies 只有下一层）。</summary>
    public static CommentDto ToThread(IEnumerable<ServerComment> ancestors, ServerComment target)
    {
        var chain = ancestors.Where(a => a.Id != target.Id).Select(ToComment).Append(ToComment(target)).ToList();
        for (var i = 0; i < chain.Count - 1; i++) chain[i].Replies.Add(chain[i + 1]);
        return chain[0];
    }

    /// <summary>搜索命中的评论（comment.DTO 带 post_id / post_title / community）。</summary>
    public static SearchCommentHit ToSearchCommentHit(ServerComment s) => new()
    {
        Comment = ToComment(s),
        PostId = s.PostId ?? "",
        PostTitle = string.IsNullOrEmpty(s.PostTitle) ? DeletedName : s.PostTitle,
        Community = s.Community ?? "",
    };

    /// <summary>saved.ItemDTO → SavedItem；类型与内容对不上（服务端不会出现）时返回 null，列表里跳过。</summary>
    public static SavedItem? ToSavedItem(ServerSavedItem s) => s.Type switch
    {
        "post" when s.Post is not null => new SavedItem { Type = "post", SavedAt = s.SavedAt ?? "", Post = ToPost(s.Post) },
        "comment" when s.Comment is not null => new SavedItem { Type = "comment", SavedAt = s.SavedAt ?? "", Comment = ToSearchCommentHit(s.Comment) },
        _ => null,
    };

    // ---------------- 社区 ----------------

    public static CommunityInfo ToCommunity(ServerCommunity s) => new()
    {
        Id = s.Id,
        Name = s.Name,
        Icon = string.IsNullOrEmpty(s.IconUrl) ? null : s.IconUrl,
        Banner = string.IsNullOrEmpty(s.BannerUrl) ? null : s.BannerUrl,
        Description = s.Description ?? "",
        StatsLine = Loc.P("community.members", s.MemberCount, Count(s.MemberCount)),
        IsModerator = s.ViewerRole is "owner" or "moderator",
        IsSubscribed = !string.IsNullOrEmpty(s.ViewerRole),
    };

    public static PopularCommunity ToPopular(ServerPopularCommunity s) => new(ToCommunity(s.Community), s.Blurb ?? "");

    public static SearchSuggestions ToSuggestions(ServerSuggestions s) => new()
    {
        Queries = (s.Queries ?? new()).Select(q => new TrendingItem(q.Query)).ToList(),
        Communities = (s.Communities ?? new()).Select(ToPopular).ToList(),
    };

    /// <summary>社区「关于」：简介 + 规则 + 版主（owner 在前，按用户名去重）。</summary>
    public static CommunityAbout ToAbout(ServerCommunity c, IEnumerable<ServerRule>? rules, IEnumerable<ServerMember>? members)
    {
        var about = new CommunityAbout { Description = c.Description ?? "" };
        foreach (var r in (rules ?? Enumerable.Empty<ServerRule>()).OrderBy(r => r.Position))
            about.Rules.Add(new CommunityRule { Title = r.Title, Detail = string.IsNullOrEmpty(r.Description) ? null : r.Description });
        foreach (var m in members ?? Enumerable.Empty<ServerMember>())
            if (m.Username is { Length: > 0 } u && about.Moderators.All(x => x.Name != u))
                about.Moderators.Add(new CommunityModerator { Name = u });
        return about;
    }

    // ---------------- 账户 ----------------

    /// <summary>MeDTO / PublicDTO → AccountInfo。粉丝数、成就数、横幅、社交链接服务端暂无，留 0 / 空。</summary>
    public static AccountInfo ToAccount(ServerUser u) =>
        new(u.Username, u.AvatarUrl ?? "", u.Hrosto, AccountAge(u.CreatedAt), 0, 0)
        {
            Id = u.Id,
            DisplayName = string.IsNullOrEmpty(u.DisplayName) ? null : u.DisplayName,
            About = string.IsNullOrEmpty(u.Bio) ? null : u.Bio,
            IsBot = u.IsBot,
            DxbotsIc = u.DxbotsIc,
            JoinedAt = Parse(u.CreatedAt),
            PostHrosto = u.PostHrosto,
            CommentHrosto = u.CommentHrosto,
        };

    public static AuthResponse ToAuth(ServerSession s, bool isNewUser) => new()
    {
        AccessToken = s.AccessToken,
        RefreshToken = string.IsNullOrEmpty(s.RefreshToken) ? null : s.RefreshToken,
        ExpiresIn = s.ExpiresIn > 0 ? s.ExpiresIn : ExpiresFromStamp(s.AccessExpiresAt),
        Account = s.User is null ? null : ToAccount(s.User),
        IsNewUser = isNewUser,
    };

    private static int? ExpiresFromStamp(string? stamp) =>
        Parse(stamp) is { } t ? Math.Max(0, (int)(t - Now()).TotalSeconds) : null;

    // ---------------- 版主后台（moderation） ----------------

    public static ModRule ToModRule(ServerRule r) => new()
    {
        Id = r.Id, Position = r.Position, Title = r.Title, Description = r.Description ?? "", AppliesTo = r.AppliesTo ?? RuleAppliesTo.Both,
    };

    /// <summary>PUT rules 的一项；Id 为空时省略（新规则）。</summary>
    public static ServerRuleInput ToRuleInput(ModRule r) => new()
    {
        Id = string.IsNullOrEmpty(r.Id) ? null : r.Id, Title = r.Title, Description = r.Description ?? "", AppliesTo = r.AppliesTo,
    };

    public static ModQueueItem ToQueueItem(ServerQueueItem s) => new()
    {
        TargetType = s.TargetType, TargetId = s.TargetId, ReportCount = s.ReportCount, SiteReportCount = s.SiteReportCount,
        Reasons = s.Reasons?.Select(r => new ModReasonCount { Reason = r.Reason, Rule = string.IsNullOrEmpty(r.Rule) ? null : r.Rule, Count = r.Count }).ToList() ?? new(),
        Notes = s.Notes ?? new(), Status = s.Status, Resolution = s.Resolution, ResolvedBy = s.ResolvedBy, ResolvedAt = s.ResolvedAt,
        FirstReportedAt = s.FirstReportedAt ?? "", LastReportedAt = s.LastReportedAt ?? "", Target = s.Target is null ? null : ToModPreview(s.Target),
    };

    public static ModTargetPreview ToModPreview(ServerModPreview p) => new()
    {
        PostId = p.PostId, CommentId = p.CommentId, Community = p.Community, Title = p.Title, Body = p.Body ?? "",
        Url = string.IsNullOrEmpty(p.Url) ? null : p.Url, Author = p.Author, AuthorIsBot = p.AuthorIsBot, Deleted = p.Deleted,
        Removed = p.Removed, RemovalReason = p.Removal?.Reason, Filtered = p.Removal?.Filtered == true,
        Locked = p.Locked, Stickied = p.Stickied, Nsfw = p.Nsfw, Spoiler = p.Spoiler, Score = p.Score,
        Permalink = p.Permalink ?? "", CreatedAt = p.CreatedAt ?? "",
    };

    public static ModActionResult ToModResult(ServerPost p) => new()
    {
        TargetType = "post", TargetId = p.Id, Removed = p.Removed, RemovalReason = p.Removal?.Reason, Filtered = p.Removal?.Filtered == true,
        Locked = p.Locked, Stickied = p.Stickied, Nsfw = p.Nsfw, Spoiler = p.Spoiler, Post = ToPost(p),
    };

    public static ModActionResult ToModResult(ServerComment c) => new()
    {
        TargetType = "comment", TargetId = c.Id, Removed = c.Removed, RemovalReason = c.Removal?.Reason, Filtered = c.Removal?.Filtered == true,
        Comment = ToComment(c),
    };

    public static CommunityBan ToBan(ServerBan b) => new()
    {
        Username = b.Username, Reason = b.Reason ?? "", ModNote = b.ModNote ?? "", ExpiresAt = string.IsNullOrEmpty(b.ExpiresAt) ? null : b.ExpiresAt,
        BannedBy = b.BannedBy, CreatedAt = b.CreatedAt ?? "",
    };

    public static ModLogEntry ToModLog(ServerModLog l)
    {
        var d = new Dictionary<string, string>();
        if (l.Details.ValueKind == System.Text.Json.JsonValueKind.Object)
            foreach (var kv in l.Details.EnumerateObject())
                d[kv.Name] = kv.Value.ValueKind switch
                {
                    System.Text.Json.JsonValueKind.String => kv.Value.GetString() ?? "",
                    System.Text.Json.JsonValueKind.Null => "",
                    _ => kv.Value.GetRawText(),
                };
        return new ModLogEntry
        {
            Id = l.Id, Action = l.Action, Actor = l.Actor, ByAdmin = l.ByAdmin, ByAutoMod = l.ByAutomod, TargetType = l.TargetType,
            TargetId = l.TargetId, TargetUser = l.TargetUser, Details = d, CreatedAt = l.CreatedAt ?? "",
        };
    }

    // ---------------- 格式 ----------------

    public static DateTimeOffset? Parse(string? stamp) =>
        DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>卡片上的相对时间：刚刚 / 5 分钟 / 3 小时 / 2 天 / 4 个月 / 1 年（与 Mock 数据写法一致）。</summary>
    public static string Age(string? stamp)
    {
        if (Parse(stamp) is not { } t) return "";
        var d = Now() - t;
        if (d.TotalMinutes < 1) return "刚刚";   // i18n:keep 规范值
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} 分钟";   // i18n:keep 规范值
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} 小时";   // i18n:keep 规范值
        if (d.TotalDays < 30) return $"{(int)d.TotalDays} 天";   // i18n:keep 规范值
        if (d.TotalDays < 365) return $"{(int)(d.TotalDays / 30)} 个月";   // i18n:keep 规范值
        return $"{(int)(d.TotalDays / 365)} 年";   // i18n:keep 规范值
    }

    /// <summary>主页「账号年龄」：0 天 / 12 天 / 3 个月 / 2 年。</summary>
    public static string AccountAge(string? stamp)
    {
        if (Parse(stamp) is not { } t) return "";
        var days = Math.Max(0, (Now() - t).TotalDays);
        if (days < 30) return $"{(int)days} 天";   // i18n:keep 规范值
        if (days < 365) return $"{(int)(days / 30)} 个月";   // i18n:keep 规范值
        return $"{(int)(days / 365)} 年";   // i18n:keep 规范值
    }

    /// <summary>1234 → 1.2k，1100000 → 1.1m。</summary>
    public static string Count(int n) => n switch
    {
        >= 1_000_000 => (n / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "m",
        >= 1_000 => (n / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        _ => n.ToString(CultureInfo.InvariantCulture),
    };

    private static readonly string[] Palette = ["#46D160", "#FF8717", "#FFB0C8", "#24A0ED", "#FFD635", "#7193FF", "#FF585B", "#0DD3BB"];

    /// <summary>服务端没有评论头像：按用户名稳定地挑一个占位色（同一个人颜色不变）。</summary>
    public static string AvatarColor(string name)
    {
        uint h = 2166136261;
        foreach (var ch in name) h = (h ^ ch) * 16777619;
        return Palette[h % (uint)Palette.Length];
    }
}
