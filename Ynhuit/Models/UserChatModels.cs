using System;

namespace Ynhuit.Models;

/// <summary>
/// 用户私信会话（收件箱「消息」Tab 的一行）：一人 / 一群的聊天会话，不是 bot 会话。
/// 云湖来源：POST /v1/conversation/list（protobuf，字段号见 Murexide conversation.proto）。
/// </summary>
public sealed class UserConversation
{
    /// <summary>云湖 chat_id（会话唯一标识；单聊是对方 userId，群聊是群 id）。</summary>
    public string ChatId { get; set; } = "";
    /// <summary>云湖 chat_type：1 = 单聊，2 = 群聊，3 = 其他（频道等）。</summary>
    public int ChatType { get; set; }

    /// <summary>是不是社区助手通知会话：chat_id 是机器人 ID 且 chat_type 是机器人（3）。只比 chat_id 不够——人类 id 与机器人 id 是两个命名空间。</summary>
    public static bool IsAssistant(UserConversation c) =>
        string.Equals(c.ChatId, UserChatTypes.CommunityAssistantId, StringComparison.Ordinal) && c.ChatType == UserChatTypes.Bot;
    public bool IsGroup => ChatType == 2;
    /// <summary>显示名：备注名优先，其次是对方/群名。</summary>
    public string Name { get; set; } = "";
    public string? AvatarUrl { get; set; }
    /// <summary>最后一条消息的文本摘要；非文本消息（图片等）时云湖给空，这里填 “[消息]”。</summary>
    public string Preview { get; set; } = "";
    /// <summary>最后一条消息时间（ISO 8601，UTC），给相对时间显示用。</summary>
    public string CreatedAt { get; set; } = "";
    public int UnreadCount { get; set; }
    /// <summary>群里有人 @ 我（at &gt; 0）。</summary>
    public bool HasMention { get; set; }
    public bool DoNotDisturb { get; set; }
}

/// <summary>云湖 chat_type 取值（Murexide conversation.proto / ChatScreen 用法：1 单聊、2 群聊、3 机器人）。</summary>
public static class UserChatTypes
{
    public const int Private = 1;
    public const int Group = 2;
    /// <summary>机器人会话（社区助手通知走这条；聊天页里只读渲染，不发消息）。</summary>
    public const int Bot = 3;

    /// <summary>社区助手机器人 ID（用户提供，2026-12-07 经官方分享页交叉验证：名称“社区助手(2901)”、简介“社区通知机器人”）。通知就是与它的对话。</summary>
    public const string CommunityAssistantId = "61504323";
}

/// <summary>群聊资料（POST /v1/group/info，protobuf group.proto info.Group_data）：
/// 分享页/群详情只用头像、名、简介、分类；成员数/建群时间不展示（用户定），故不映射。</summary>
public sealed class GroupInfo
{
    public string GroupId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? AvatarUrl { get; set; }
    public string Introduction { get; set; } = "";
    public string CategoryName { get; set; } = "";
    /// <summary>进群免审核（direct_join）。</summary>
    public bool DirectJoin { get; set; }
    /// <summary>我的权限等级（permisson_level：群主 100、管理员 2、普通成员/非成员待真机核对，不单独据此判成员）。</summary>
    public int PermissionLevel { get; set; }
}

/// <summary>yhfx 分享链接解析结果（POST /v1/share/info → data.share）：
/// chat_id/chat_type/chat_name/imageUrl + 分享人 user_id（邀请人名片用，名字/头像再按 id 查）。</summary>
public sealed class ShareTargetInfo
{
    public string ChatId { get; set; } = "";
    public int ChatType { get; set; }
    public string ChatName { get; set; } = "";
    public string? ImageUrl { get; set; }
    public string InviterId { get; set; } = "";
}
