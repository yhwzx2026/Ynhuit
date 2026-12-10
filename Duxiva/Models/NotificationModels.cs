namespace Duxiva.Models;

/// <summary>
/// 收件箱里的一条通知（后端 notify.DTO 拍平后的界面模型）。Kind 取值与服务端一致：
/// post_reply / comment_reply / mention / community_post / community_popular / mod_removal；未知类型界面按「新通知」显示。
/// </summary>
public sealed class NotificationDto
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool Read { get; set; }
    /// <summary>RFC3339（UTC）。</summary>
    public string CreatedAt { get; set; } = "";
    /// <summary>触发通知的人；账号已注销时为 null。</summary>
    public string? Actor { get; set; }
    public string? Community { get; set; }
    public string? PostId { get; set; }
    public string? PostTitle { get; set; }
    public string? CommentId { get; set; }
    /// <summary>评论摘要（≤ 200 字）；评论已删除时为空。</summary>
    public string? CommentSnippet { get; set; }
    /// <summary>mod_removal：移除原因（可能为空）。</summary>
    public string? Message { get; set; }
}

/// <summary>未读数（GET notifications/unread-count）；Capped = 服务端只数到 1000。</summary>
public sealed class UnreadCount
{
    public int Count { get; set; }
    public bool Capped { get; set; }
}

/// <summary>
/// 通知偏好（GET/PUT me/notification-settings，服务端 notify.Setting 五个键）。null = 未设置 / PUT 时不改。
/// Community 同时控制 community_post 与 community_popular；Push 只管系统推送，应用内通知照常。
/// </summary>
public sealed class NotificationSettings
{
    public bool? PostReply { get; set; }
    public bool? CommentReply { get; set; }
    public bool? Mention { get; set; }
    public bool? Community { get; set; }
    public bool? Push { get; set; }
}

/// <summary>通知类型常量（与 duxiva-server internal/notify/model.go 一致）。</summary>
public static class NotificationKinds
{
    public const string PostReply = "post_reply";
    public const string CommentReply = "comment_reply";
    public const string Mention = "mention";
    public const string CommunityPost = "community_post";
    public const string CommunityPopular = "community_popular";
    public const string ModRemoval = "mod_removal";
}
