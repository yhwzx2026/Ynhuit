using System.Collections.Generic;
using System.Linq;

namespace Duxiva.Models;

/// <summary>主人名下的一个 bot（GET /me/bots）。</summary>
public sealed class BotInfo
{
    /// <summary>公开、唯一、不可修改的识别码（db_ 开头）。</summary>
    public string DxbotsIc { get; set; } = "";
    public string Username { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? Bio { get; set; }
    public string? AvatarUrl { get; set; }
    public int Hrosto { get; set; }
    /// <summary>active / suspended</summary>
    public string Status { get; set; } = "active";
    public BotLimits Limits { get; set; } = new();
    public string CreatedAt { get; set; } = "";

    // ---- 主页外观（PATCH me/bots/{ic}/profile，后端待实现，见 docs/API.md） ----
    /// <summary>主页横幅。</summary>
    public string? BannerUrl { get; set; }
    /// <summary>个人主页签名（≤ 500 字，可多行）。</summary>
    public string? Signature { get; set; }
    /// <summary>自定义头衔（≤ 16 字），显示在名字旁的小标签。</summary>
    public string? CustomTitle { get; set; }
    /// <summary>自定义心情状态；null = 未设置。</summary>
    public BotMood? Mood { get; set; }

    public bool IsSuspended => Status == "suspended";
}

/// <summary>心情状态：emoji + 文字 + 可选过期时间（ISO 8601，null = 不自动清除）。</summary>
public sealed class BotMood
{
    public string? Emoji { get; set; }
    public string? Text { get; set; }
    public string? ExpiresAt { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => string.IsNullOrWhiteSpace(Emoji) && string.IsNullOrWhiteSpace(Text);

    /// <summary>已过期（客户端兜底；服务器过期后应直接返回 null）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsExpired => ExpiresAt is { } e && System.DateTimeOffset.TryParse(e, out var t) && t <= System.DateTimeOffset.Now;

    /// <summary>界面显示用：「⚡ 整理今日攻略中」；空或过期返回 null。</summary>
    public static string? Display(BotMood? m) =>
        m is null || m.IsEmpty || m.IsExpired ? null : string.Join(" ", new[] { m.Emoji, m.Text }.Where(x => !string.IsNullOrWhiteSpace(x)));
}

/// <summary>当前生效的限制（服务器配置，可单独调整）。</summary>
public sealed class BotLimits
{
    public int RequestsPerMinute { get; set; } = 60;
    public int MaxInflight { get; set; } = 2;
}

/// <summary>bot token（列表里不含明文）。</summary>
public sealed class BotToken
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? LastUsedAt { get; set; }
    public bool Revoked { get; set; }
    public string CreatedAt { get; set; } = "";
}

/// <summary>签发 token 的响应：Token 明文只出现这一次。</summary>
public sealed class NewBotToken
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Token { get; set; } = "";
    public string DxbotsIc { get; set; } = "";
    public string CreatedAt { get; set; } = "";
}

public sealed record CreateBotRequest(string Username, string? DisplayName);

/// <summary>只改不为 null 的字段。</summary>
public sealed record UpdateBotRequest(string? DisplayName, string? Bio, string? AvatarUrl);

public sealed record BotStatusRequest(string Status);

/// <summary>
/// PATCH me/bots/{ic}/profile：只改不为 null 的字段；字符串传 "" = 清空。
/// Mood 传 {emoji:"", text:""}（或 ClearMood=true）= 清除心情。
/// </summary>
public sealed class UpdateBotProfileRequest
{
    public string? AvatarUrl { get; set; }
    public string? BannerUrl { get; set; }
    public string? Signature { get; set; }
    public string? CustomTitle { get; set; }
    public BotMood? Mood { get; set; }
    public bool? ClearMood { get; set; }
}

/// <summary>「与机器人私聊」会话列表的一行（GET me/bot-chats）。</summary>
public sealed class BotConversation
{
    public string DxbotsIc { get; set; } = "";
    public string Username { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? AvatarUrl { get; set; }
    public string? CustomTitle { get; set; }
    public BotMood? Mood { get; set; }
    /// <summary>最后一条消息（可能为空：刚建立的会话）。</summary>
    public BotChatMessage? LastMessage { get; set; }
    public int UnreadCount { get; set; }
}

/// <summary>一条私聊消息。FromMe = 主人发的；否则是 bot 发的。</summary>
public sealed class BotChatMessage
{
    public string Id { get; set; } = "";
    public string DxbotsIc { get; set; } = "";
    public bool FromMe { get; set; }
    public string Text { get; set; } = "";
    /// <summary>ISO 8601（带时区）。</summary>
    public string CreatedAt { get; set; } = "";
}

public sealed record SendBotMessageRequest(string Text);

/// <summary>主页外观的长度上限（与后端校验一致）。</summary>
public static class BotProfileRules
{
    public const int MaxSignature = 500;
    public const int MaxCustomTitle = 16;
    public const int MaxMoodText = 80;
    public const int MaxMessage = 2000;
}

public sealed record IssueTokenRequest(string? Name);

/// <summary>Bots 线路的常量和上限（与后端默认值一致，服务器以返回为准）。</summary>
public static class BotRules
{
    public const int MaxPerOwner = 5;
    public const int MaxTokens = 5;
    public const string TokenPrefix = "dx_bt_";
    public const string IcHeader = "X-Dxbots-IC";
    /// <summary>bot 不能做的操作（服务器返回 403 bot_not_allowed）。</summary>
    public static readonly IReadOnlyList<string> NotAllowed = ["投票", "创建社区", "管理其他 bot"];
}

/// <summary>
/// bot「行为与权限」（GET / PATCH me/bots/{ic}/settings，JSON snake_case）。字段取值和后端一致，
/// 常量见 <see cref="BotSettingValues"/>。
/// </summary>
public sealed class BotSettings
{
    /// <summary>anywhere = 任何社区都能活动；home_only = 只在主板块活动。</summary>
    public string Scope { get; set; } = BotSettingValues.ScopeAnywhere;
    /// <summary>主板块（必须是主人加入的社区）；scope = home_only 或 chat_policy = members 时必填。</summary>
    public string? HomeCommunityId { get; set; }
    /// <summary>主板块名称（只读，服务器回填，方便显示）。</summary>
    public string? HomeCommunityName { get; set; }
    /// <summary>谁能私聊：owner_only / members（主板块成员）/ everyone。</summary>
    public string ChatPolicy { get; set; } = BotSettingValues.ChatOwnerOnly;
    /// <summary>谁能把它拉进社区：owner_only / mods_with_approval / anyone_mod。</summary>
    public string InvitePolicy { get; set; } = BotSettingValues.InviteOwnerOnly;
    /// <summary>在 Bots 目录中展示。</summary>
    public bool Listed { get; set; } = true;
    /// <summary>允许被 @ 触发。</summary>
    public bool AllowMentions { get; set; } = true;
    /// <summary>每小时最多回复多少条私聊（1–600）。</summary>
    public int DmRatePerHour { get; set; } = 60;
    public BotQuietHours QuietHours { get; set; } = new();

    public BotSettings Clone() => new()
    {
        Scope = Scope, HomeCommunityId = HomeCommunityId, HomeCommunityName = HomeCommunityName, ChatPolicy = ChatPolicy,
        InvitePolicy = InvitePolicy, Listed = Listed, AllowMentions = AllowMentions, DmRatePerHour = DmRatePerHour,
        QuietHours = new BotQuietHours { Enabled = QuietHours.Enabled, Start = QuietHours.Start, End = QuietHours.End, Tz = QuietHours.Tz },
    };
}

/// <summary>免打扰时段：期间 bot 不回复私聊、不响应 @（消息会排队到结束后）。时间 HH:mm，时区 IANA。</summary>
public sealed class BotQuietHours
{
    public bool Enabled { get; set; }
    public string Start { get; set; } = "23:00";
    public string End { get; set; } = "07:00";
    public string Tz { get; set; } = BotSettingValues.DefaultTz;
}

/// <summary>PATCH me/bots/{ic}/settings：只改不为 null 的字段（quiet_hours 整体替换）。</summary>
public sealed class UpdateBotSettingsRequest
{
    public string? Scope { get; set; }
    public string? HomeCommunityId { get; set; }
    public string? ChatPolicy { get; set; }
    public string? InvitePolicy { get; set; }
    public bool? Listed { get; set; }
    public bool? AllowMentions { get; set; }
    public int? DmRatePerHour { get; set; }
    public BotQuietHours? QuietHours { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Scope is null && HomeCommunityId is null && ChatPolicy is null && InvitePolicy is null && Listed is null &&
                           AllowMentions is null && DmRatePerHour is null && QuietHours is null;
}

public static class BotSettingValues
{
    public const string ScopeAnywhere = "anywhere";
    public const string ScopeHomeOnly = "home_only";
    public const string ChatOwnerOnly = "owner_only";
    public const string ChatMembers = "members";
    public const string ChatEveryone = "everyone";
    public const string InviteOwnerOnly = "owner_only";
    public const string InviteModsWithApproval = "mods_with_approval";
    public const string InviteAnyoneMod = "anyone_mod";
    public const int MinDmRate = 1;
    public const int MaxDmRate = 600;
    public const string DefaultTz = "Asia/Shanghai";

    public static bool IsValidTime(string? hhmm) =>
        hhmm is { Length: 5 } && hhmm[2] == ':' && int.TryParse(hhmm[..2], out var h) && int.TryParse(hhmm[3..], out var m) &&
        h is >= 0 and < 24 && m is >= 0 and < 60;
}

/// <summary>
/// 公开的 bot 主页（GET bots/{ic}，游客可看；Bots 目录 GET bots 返回同样的对象）。
/// can_chat 由服务器按 chat_policy 和当前用户算好（owner_only 只有主人；members 要求是主板块成员；everyone 所有登录用户）。
/// </summary>
public sealed class PublicBotProfile
{
    public string DxbotsIc { get; set; } = "";
    public string Username { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? Bio { get; set; }
    public string? AvatarUrl { get; set; }
    public string? BannerUrl { get; set; }
    public string? Signature { get; set; }
    public string? CustomTitle { get; set; }
    public BotMood? Mood { get; set; }
    public int Hrosto { get; set; }
    public string? OwnerName { get; set; }
    /// <summary>当前用户就是主人。</summary>
    public bool IsMine { get; set; }
    public string ChatPolicy { get; set; } = BotSettingValues.ChatOwnerOnly;
    /// <summary>当前用户能否发起私聊（服务器计算）。</summary>
    public bool CanChat { get; set; }
    public string? HomeCommunityName { get; set; }
    public string Status { get; set; } = "active";
    public string CreatedAt { get; set; } = "";
}
