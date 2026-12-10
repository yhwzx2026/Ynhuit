using System.Collections.Generic;

namespace Duxiva.Services.Data.Http;

// 与 Go 服务端请求体逐字段一致的 DTO（服务端 DecodeJSON 开了 DisallowUnknownFields，多一个字段就 400）。
// 界面层的请求模型（Models/*）在 HttpServices 里转换成这些再发出。

/// <summary>POST /communities/{name}/posts（post.createRequest）。</summary>
public sealed class ServerCreatePostRequest
{
    public string Kind { get; set; } = "text";
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public string? Url { get; set; }
    public bool Nsfw { get; set; }
    public bool Spoiler { get; set; }
    public List<string>? MediaIds { get; set; }
}

/// <summary>PATCH /me（user.ProfileInput）：null 表示不改。</summary>
public sealed class ServerProfileRequest
{
    public string? DisplayName { get; set; }
    public string? Bio { get; set; }
    public string? AvatarUrl { get; set; }
}

/// <summary>PATCH /posts/{id}（post.updateRequest：body / nsfw / spoiler，null 不改）。</summary>
public sealed class ServerUpdatePostRequest
{
    public string? Body { get; set; }
    public bool? Nsfw { get; set; }
    public bool? Spoiler { get; set; }
}

/// <summary>PATCH /comments/{id}（comment.updateRequest：body 必填）。</summary>
public sealed class ServerUpdateCommentRequest
{
    public string Body { get; set; } = "";
}

/// <summary>POST /posts|comments/{id}/report（moderation.ReportInput）。</summary>
public sealed class ServerReportRequest
{
    public string? Reason { get; set; }
    public string? RuleId { get; set; }
    public string? Note { get; set; }
}

/// <summary>POST /media（media.uploadRequest）。</summary>
public sealed class ServerMediaUploadRequest
{
    public string ContentType { get; set; } = "";
    public long Size { get; set; }
}

/// <summary>POST /communities（community.createRequest）。</summary>
public sealed class ServerCreateCommunityRequest
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Visibility { get; set; } = "public";
    public bool Nsfw { get; set; }
}

// ---------------------------------------------------------------------------------------------
// 响应 DTO（B1-2 读模型）：与 duxiva-server 的 JSON 输出逐字段对应，ServerMappers 再转换成界面模型（Models/*）。
// 时间字段一律按字符串收（RFC3339），解析失败不影响整条数据。
// ---------------------------------------------------------------------------------------------

/// <summary>post.DTO（GET /posts/{id}、/feed/home、/feed/popular、/communities/{name}/posts、/users/{u}/posts、发帖返回）。</summary>
public sealed class ServerPost
{
    public string Id { get; set; } = "";
    public string? CommunityId { get; set; }
    public string Community { get; set; } = "";
    public string? AuthorId { get; set; }
    public string? Author { get; set; }
    public bool AuthorIsBot { get; set; }
    public string? AuthorDxbotsIc { get; set; }
    public string Kind { get; set; } = "text";
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public string? Url { get; set; }
    public string? Domain { get; set; }
    public bool Nsfw { get; set; }
    public bool Spoiler { get; set; }
    public int Score { get; set; }
    public double? UpvoteRatio { get; set; }
    public int Vote { get; set; }
    public bool Saved { get; set; }
    public bool Hidden { get; set; }
    public int CommentCount { get; set; }
    public List<ServerMedia>? Media { get; set; }
    public string? Permalink { get; set; }
    public string? CreatedAt { get; set; }
    public string? EditedAt { get; set; }
    public bool Deleted { get; set; }
    public bool Removed { get; set; }
    public ServerRemoval? Removal { get; set; }
    public bool Locked { get; set; }
    public bool Stickied { get; set; }
    public string? ClientId { get; set; }
    public bool ViewerIsAuthor { get; set; }
}

/// <summary>post.RemovalDTO：只给作者和版主。</summary>
public sealed class ServerRemoval
{
    public string? Reason { get; set; }
    public string? RemovedAt { get; set; }
    public bool ByAdmin { get; set; }
    public bool Filtered { get; set; }
}

/// <summary>media.DTO（帖子 media 数组、GET /media/{id}）。</summary>
public sealed class ServerMedia
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";          // image / video / embed
    public string? Status { get; set; }              // pending / processing / ready / failed
    public string? ContentType { get; set; }
    public string? Url { get; set; }
    public string? ThumbnailUrl { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double? DurationSeconds { get; set; }
    public long Bytes { get; set; }
    public bool Animated { get; set; }
    public ServerEmbed? Embed { get; set; }
    public string? FailureReason { get; set; }
    public string? CreatedAt { get; set; }
}

/// <summary>media.EmbedDTO（第三方视频外链）。</summary>
public sealed class ServerEmbed
{
    public string? Provider { get; set; }
    public string? ExternalId { get; set; }
    public string? EmbedUrl { get; set; }
    public string? WatchUrl { get; set; }
    public string? Title { get; set; }
    public string? Author { get; set; }
}

/// <summary>comment.DTO：评论树接口返回「前序遍历展平」的列表（parent_id / depth / more_cursor）。</summary>
public sealed class ServerComment
{
    public string Id { get; set; } = "";
    public string? PostId { get; set; }
    public string? ParentId { get; set; }
    public string? Community { get; set; }
    public string? AuthorId { get; set; }
    public string? Author { get; set; }
    public bool AuthorIsBot { get; set; }
    public string? AuthorDxbotsIc { get; set; }
    public string Body { get; set; } = "";
    public int Score { get; set; }
    public int Vote { get; set; }
    public bool Saved { get; set; }
    public int ReplyCount { get; set; }
    public int Depth { get; set; }
    public string? Permalink { get; set; }
    public string? CreatedAt { get; set; }
    public string? EditedAt { get; set; }
    public bool Deleted { get; set; }
    public bool Removed { get; set; }
    public ServerRemoval? Removal { get; set; }
    public string? Distinguished { get; set; }
    public string? MoreCursor { get; set; }
    public string? PostTitle { get; set; }
    public string? ClientId { get; set; }
    public bool ViewerIsAuthor { get; set; }
}

/// <summary>community.CommunityDTO。viewer_role：""（非成员/游客）/ member / moderator / owner。</summary>
public sealed class ServerCommunity
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Visibility { get; set; }
    public bool Nsfw { get; set; }
    public string? IconUrl { get; set; }
    public string? BannerUrl { get; set; }
    public int MemberCount { get; set; }
    public string? CreatedAt { get; set; }
    public string? ViewerRole { get; set; }
}

/// <summary>community.MemberDTO（GET /communities/{name}/members?role=）。</summary>
public sealed class ServerMember
{
    public string? UserId { get; set; }
    public string Username { get; set; } = "";
    public string? AvatarUrl { get; set; }
    public string? Role { get; set; }
    public string? JoinedAt { get; set; }
}

/// <summary>moderation.RuleDTO（GET /communities/{name}/rules）。</summary>
public sealed class ServerRule
{
    public string Id { get; set; } = "";
    public int Position { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string? AppliesTo { get; set; }
}

/// <summary>search.PopularCommunityDTO（/search/popular-communities、/search/suggest 的 communities）。</summary>
public sealed class ServerPopularCommunity
{
    public ServerCommunity Community { get; set; } = new();
    public string? Blurb { get; set; }
}

/// <summary>search.SuggestionsDTO。</summary>
public sealed class ServerSuggestions
{
    public List<TrendingQuery>? Queries { get; set; }
    public List<ServerPopularCommunity>? Communities { get; set; }
}

public sealed class TrendingQuery
{
    public string Query { get; set; } = "";
}

/// <summary>user.MeDTO（GET/PATCH /me、登录会话里的 user）与 user.PublicDTO（GET /users/{username}）的并集。</summary>
public sealed class ServerUser
{
    public string Id { get; set; } = "";
    public string Username { get; set; } = "";
    public string? Email { get; set; }
    public bool EmailVerified { get; set; }
    public string? DisplayName { get; set; }
    public string? Bio { get; set; }
    public string? AvatarUrl { get; set; }
    public int PostHrosto { get; set; }
    public int CommentHrosto { get; set; }
    public int Hrosto { get; set; }
    public string? Status { get; set; }
    public bool IsBot { get; set; }
    public string? DxbotsIc { get; set; }
    public bool IsAdmin { get; set; }
    public string? CreatedAt { get; set; }
}

/// <summary>auth.SessionDTO（POST /auth/register 201、/auth/login、/auth/refresh 200，外层仍是 {"data": …}）。</summary>
public sealed class ServerSession
{
    public ServerUser? User { get; set; }
    public string TokenType { get; set; } = "Bearer";
    public string AccessToken { get; set; } = "";
    public int ExpiresIn { get; set; }
    public string? AccessExpiresAt { get; set; }
    public string RefreshToken { get; set; } = "";
    public string? RefreshExpiresAt { get; set; }
}

/// <summary>POST /auth/register（auth.registerRequest）。</summary>
public sealed class ServerRegisterRequest
{
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
}

/// <summary>POST /auth/login（auth.loginRequest）：login 可以是用户名或邮箱。</summary>
public sealed class ServerLoginRequest
{
    public string Login { get; set; } = "";
    public string Password { get; set; } = "";
}

/// <summary>POST /auth/refresh（auth.refreshRequest）。/auth/logout 无请求体，靠 Bearer 识别会话。</summary>
public sealed class ServerRefreshRequest
{
    public string RefreshToken { get; set; } = "";
}

// ---------------------------------------------------------------------------------------------
// 收件箱（notify 模块，internal/notify/model.go DTO / handler.go）。
// ---------------------------------------------------------------------------------------------

/// <summary>notify.DTO（GET /notifications 列表项）。actor / community / post / comment 都可能为 null。</summary>
public sealed class ServerNotification
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool Read { get; set; }
    public string? CreatedAt { get; set; }
    public ServerNotificationActor? Actor { get; set; }
    public ServerNotificationCommunity? Community { get; set; }
    public ServerNotificationPost? Post { get; set; }
    public ServerNotificationComment? Comment { get; set; }
    public string? Message { get; set; }
}

public sealed class ServerNotificationActor { public string Username { get; set; } = ""; }
public sealed class ServerNotificationCommunity { public string Name { get; set; } = ""; }
public sealed class ServerNotificationPost { public string Id { get; set; } = ""; public string Title { get; set; } = ""; }
public sealed class ServerNotificationComment { public string Id { get; set; } = ""; public string Snippet { get; set; } = ""; }

/// <summary>GET /notifications/unread-count → {"count", "capped"}（capped：≥ 1000 时只数到 1000）。</summary>
public sealed class ServerUnreadCount
{
    public int Count { get; set; }
    public bool Capped { get; set; }
}

/// <summary>POST /notifications/read-all 请求体（notify.readAllRequest）：up_to 可选。</summary>
public sealed class ServerReadAllRequest
{
    public string? UpTo { get; set; }
}

/// <summary>GET/PUT /me/notification-settings（notify.Setting → bool）：post_reply / comment_reply / mention / community / push。
/// PUT 是部分更新：null 不序列化；服务端拒绝未知键（400）和空对象。</summary>
public sealed class ServerNotificationSettings
{
    public bool? PostReply { get; set; }
    public bool? CommentReply { get; set; }
    public bool? Mention { get; set; }
    public bool? Community { get; set; }
    public bool? Push { get; set; }
}

/// <summary>POST /notifications/read-all 响应 {"marked": n}。</summary>
public sealed class ServerReadAllResponse
{
    public int Marked { get; set; }
}

// ---------------------------------------------------------------------------------------------
// 收藏（saved 模块，第 14a 步：internal/saved/model.go ItemDTO / handler.go）。
// ---------------------------------------------------------------------------------------------

/// <summary>saved.ItemDTO（GET /me/saved 列表项）：type = post / comment，post 和 comment 恰好一个非 null；comment 带 post_title。</summary>
public sealed class ServerSavedItem
{
    public string Type { get; set; } = "";
    public string? SavedAt { get; set; }
    public ServerPost? Post { get; set; }
    public ServerComment? Comment { get; set; }
}

// ---------------------------------------------------------------------------------------------
// 版主后台（moderation 模块第 11 步：internal/moderation/model.go DTO / handler.go）。规则 GET 复用 ServerRule。
// ---------------------------------------------------------------------------------------------

/// <summary>PUT /communities/{name}/rules 请求体（moderation.rulesRequest）：整组替换。</summary>
public sealed class ServerRulesRequest
{
    public List<ServerRuleInput> Rules { get; set; } = new();
}

/// <summary>moderation.RuleInput：id 为空（省略）= 新规则。</summary>
public sealed class ServerRuleInput
{
    public string? Id { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string AppliesTo { get; set; } = "both";
}

/// <summary>moderation.QueueItemDTO（GET /communities/{name}/modqueue 列表项）。</summary>
public sealed class ServerQueueItem
{
    public string TargetType { get; set; } = "";
    public string TargetId { get; set; } = "";
    public int ReportCount { get; set; }
    public int SiteReportCount { get; set; }
    public List<ServerReasonCount>? Reasons { get; set; }
    public List<string>? Notes { get; set; }
    public string Status { get; set; } = "open";
    public string? Resolution { get; set; }
    public string? ResolvedBy { get; set; }
    public string? ResolvedAt { get; set; }
    public string? FirstReportedAt { get; set; }
    public string? LastReportedAt { get; set; }
    public ServerModPreview? Target { get; set; }
}

/// <summary>moderation.ReasonCountDTO。</summary>
public sealed class ServerReasonCount
{
    public string Reason { get; set; } = "";
    public string? Rule { get; set; }
    public int Count { get; set; }
}

/// <summary>moderation.PreviewDTO（版主视角的内容预览）。</summary>
public sealed class ServerModPreview
{
    public string PostId { get; set; } = "";
    public string? CommentId { get; set; }
    public string Community { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public string? Url { get; set; }
    public string? Author { get; set; }
    public bool AuthorIsBot { get; set; }
    public bool Deleted { get; set; }
    public bool Removed { get; set; }
    public ServerRemoval? Removal { get; set; }
    public bool Locked { get; set; }
    public bool Stickied { get; set; }
    public bool Nsfw { get; set; }
    public bool Spoiler { get; set; }
    public int Score { get; set; }
    public string? Permalink { get; set; }
    public string? CreatedAt { get; set; }
}

/// <summary>POST /posts|comments/{id}/mod 请求体（moderation.ActionInput）。</summary>
public sealed class ServerModActionRequest
{
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool NotifyAuthor { get; set; }
}

/// <summary>moderation.BanDTO。expires_at = null 为永久。</summary>
public sealed class ServerBan
{
    public string Username { get; set; } = "";
    public string? Reason { get; set; }
    public string? ModNote { get; set; }
    public string? ExpiresAt { get; set; }
    public string? BannedBy { get; set; }
    public string? CreatedAt { get; set; }
}

/// <summary>PUT /communities/{name}/bans/{username} 请求体（moderation.BanInput）：duration_days 省略 / null = 永久。</summary>
public sealed class ServerBanRequest
{
    public int? DurationDays { get; set; }
    public string Reason { get; set; } = "";
    public string ModNote { get; set; } = "";
}

/// <summary>moderation.LogDTO（GET /communities/{name}/modlog 列表项）。details 是任意 JSON 对象。</summary>
public sealed class ServerModLog
{
    public string Id { get; set; } = "";
    public string Action { get; set; } = "";
    public string? Actor { get; set; }
    public bool ByAdmin { get; set; }
    public bool ByAutomod { get; set; }
    public string TargetType { get; set; } = "";
    public string? TargetId { get; set; }
    public string? TargetUser { get; set; }
    public System.Text.Json.JsonElement Details { get; set; }
    public string? CreatedAt { get; set; }
}
