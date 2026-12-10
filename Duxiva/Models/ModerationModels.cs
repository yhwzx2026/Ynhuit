using System.Collections.Generic;

namespace Duxiva.Models;

// 版主后台（后端 moderation 模块第 11 步：internal/moderation/handler.go、model.go）的界面模型。
// 只给社区 owner / 版主；其他人调用时服务端 403（details.reason = not_moderator）。时间一律 RFC3339（UTC）。

/// <summary>社区规则（GET / PUT communities/{name}/rules）。Id 为空 = 新规则（PUT 时由服务端生成）。</summary>
public sealed class ModRule
{
    public string? Id { get; set; }
    /// <summary>从 1 开始的顺序（PUT 按列表顺序重排，提交时忽略）。</summary>
    public int Position { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>post / comment / both（<see cref="RuleAppliesTo"/>）。</summary>
    public string AppliesTo { get; set; } = RuleAppliesTo.Both;
}

public static class RuleAppliesTo
{
    public const string Post = "post";
    public const string Comment = "comment";
    public const string Both = "both";
    /// <summary>每个社区最多 15 条规则（服务端 MaxRules）。</summary>
    public const int MaxRules = 15;
}

/// <summary>版主队列里的一项：一个被举报 / 被 AutoMod 拦下的帖子或评论的汇总 + 内容预览。</summary>
public sealed class ModQueueItem
{
    /// <summary>post / comment。</summary>
    public string TargetType { get; set; } = "";
    public string TargetId { get; set; } = "";
    public int ReportCount { get; set; }
    /// <summary>其中按站规（非社区规则）举报的次数。</summary>
    public int SiteReportCount { get; set; }
    /// <summary>按原因的次数，次数多的在前。</summary>
    public List<ModReasonCount> Reasons { get; set; } = new();
    /// <summary>最近 5 条举报备注（不带举报人）。</summary>
    public List<string> Notes { get; set; } = new();
    /// <summary>open / resolved（<see cref="ModQueueStatus"/>）。</summary>
    public string Status { get; set; } = ModQueueStatus.Open;
    /// <summary>处理结果（remove / approve / dismiss_reports …），未处理为 null。</summary>
    public string? Resolution { get; set; }
    /// <summary>处理的版主；管理员处理或未处理时为 null。</summary>
    public string? ResolvedBy { get; set; }
    public string? ResolvedAt { get; set; }
    public string FirstReportedAt { get; set; } = "";
    public string LastReportedAt { get; set; } = "";
    /// <summary>内容预览；内容已不存在时为 null。</summary>
    public ModTargetPreview? Target { get; set; }
}

/// <summary>按原因的举报数。Reason 为 community_rule 时 Rule 是规则标题，automod 时是 AutoMod 规则名。</summary>
public sealed class ModReasonCount
{
    public string Reason { get; set; } = "";
    public string? Rule { get; set; }
    public int Count { get; set; }
}

/// <summary>队列里的内容预览（版主视角，被移除的内容也显示原文）。</summary>
public sealed class ModTargetPreview
{
    public string PostId { get; set; } = "";
    /// <summary>评论时为评论 id，帖子时为 null。</summary>
    public string? CommentId { get; set; }
    public string Community { get; set; } = "";
    /// <summary>帖子标题（评论时是所在帖子的标题）。</summary>
    public string Title { get; set; } = "";
    /// <summary>正文前 500 字。</summary>
    public string Body { get; set; } = "";
    public string? Url { get; set; }
    /// <summary>作者；已注销为 null。</summary>
    public string? Author { get; set; }
    public bool AuthorIsBot { get; set; }
    public bool Deleted { get; set; }
    public bool Removed { get; set; }
    public string? RemovalReason { get; set; }
    /// <summary>被 AutoMod 暂时隐藏，等版主批准。</summary>
    public bool Filtered { get; set; }
    public bool Locked { get; set; }
    public bool Stickied { get; set; }
    public bool Nsfw { get; set; }
    public bool Spoiler { get; set; }
    public int Score { get; set; }
    public string Permalink { get; set; } = "";
    public string CreatedAt { get; set; } = "";
}

public static class ModQueueStatus
{
    public const string Open = "open";
    public const string Resolved = "resolved";
}

/// <summary>版主操作（POST posts|comments/{id}/mod 的 action；评论只支持 remove / approve / dismiss_reports）。</summary>
public static class ModActions
{
    public const string Remove = "remove";
    public const string Approve = "approve";
    public const string DismissReports = "dismiss_reports";
    public const string Lock = "lock";
    public const string Unlock = "unlock";
    public const string Sticky = "sticky";
    public const string Unsticky = "unsticky";
    public const string MarkNsfw = "mark_nsfw";
    public const string UnmarkNsfw = "unmark_nsfw";
    public const string MarkSpoiler = "mark_spoiler";
    public const string UnmarkSpoiler = "unmark_spoiler";
    // 只出现在版务日志里
    public const string Ban = "ban";
    public const string Unban = "unban";
    public const string EditRules = "edit_rules";
    public const string Filter = "filter";
    public const string Report = "report";
    public const string Reply = "reply";
    public const string EditAutoMod = "edit_automod";

    public static readonly IReadOnlySet<string> CommentActions = new HashSet<string> { Remove, Approve, DismissReports };
}

/// <summary>版主操作参数。Reason：remove 时显示给作者（≤ 300 字），其他动作只记进日志；NotifyAuthor：remove 时给作者发 mod_removal 通知。</summary>
public sealed record ModActionRequest(string Action, string? Reason = null, bool NotifyAuthor = false);

/// <summary>版主操作后目标的最新状态（服务端返回完整的帖子 / 评论 DTO，这里拍平出版务字段，并带上界面模型）。</summary>
public sealed class ModActionResult
{
    /// <summary>post / comment。</summary>
    public string TargetType { get; set; } = "";
    public string TargetId { get; set; } = "";
    public bool Removed { get; set; }
    public string? RemovalReason { get; set; }
    public bool Filtered { get; set; }
    /// <summary>以下四项只对帖子有意义。</summary>
    public bool Locked { get; set; }
    public bool Stickied { get; set; }
    public bool Nsfw { get; set; }
    public bool Spoiler { get; set; }
    public PostDto? Post { get; set; }
    public CommentDto? Comment { get; set; }
}

/// <summary>社区封禁（GET communities/{name}/bans，只给版主看）。</summary>
public sealed class CommunityBan
{
    public string Username { get; set; } = "";
    /// <summary>被封的人能看到的原因（≤ 300 字）。</summary>
    public string Reason { get; set; } = "";
    /// <summary>只有版主看得到的备注（≤ 500 字）。</summary>
    public string ModNote { get; set; } = "";
    /// <summary>到期时间；null = 永久。</summary>
    public string? ExpiresAt { get; set; }
    public bool IsPermanent => string.IsNullOrEmpty(ExpiresAt);
    /// <summary>执行封禁的版主；管理员或已注销时为 null。</summary>
    public string? BannedBy { get; set; }
    public string CreatedAt { get; set; } = "";
}

/// <summary>封禁参数。DurationDays：1..365，null = 永久。对同一人再次封禁 = 修改期限 / 原因。</summary>
public sealed record BanRequest(int? DurationDays, string? Reason = null, string? ModNote = null)
{
    public const int MaxDays = 365;
}

/// <summary>版务日志项。管理员操作 Actor 为 null、ByAdmin = true；AutoMod 操作 Actor = "AutoModerator"、ByAutoMod = true。</summary>
public sealed class ModLogEntry
{
    public string Id { get; set; } = "";
    public string Action { get; set; } = "";
    public string? Actor { get; set; }
    public bool ByAdmin { get; set; }
    public bool ByAutoMod { get; set; }
    /// <summary>post / comment / user / rules / automod。</summary>
    public string TargetType { get; set; } = "";
    public string? TargetId { get; set; }
    public string? TargetUser { get; set; }
    /// <summary>details 的顶层字段（reason / duration_days / rule_name …），值转成字符串；嵌套对象保留原 JSON。</summary>
    public Dictionary<string, string> Details { get; set; } = new();
    public string CreatedAt { get; set; } = "";
}
