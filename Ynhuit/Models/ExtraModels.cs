using System.Collections.Generic;

namespace Ynhuit.Models;

// ---- 奖励（帖子菜单「奖励此帖子」、评论下方奖章按钮） ----

/// <summary>可赠送的奖励。Cost = 0 为免费奖励。</summary>
public sealed class AwardDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public double Cost { get; set; }
}

public sealed class AwardCatalog
{
    /// <summary>当前账户的金币余额（弹窗左上角）。</summary>
    public double Balance { get; set; }
    /// <summary>云湖金币投币模式：奖励项是金币金额档位，无图标/附言。</summary>
    public bool IsCoin { get; set; }
    public List<AwardDto> Awards { get; set; } = new();
    /// <summary>说明文案，如「该内容创作者不符合通过免费奖励赚取收益的条件。」</summary>
    public string? Notice { get; set; }
}

/// <summary>奖励目标：帖子（PostId+AuthorId）或评论（PostId+CommentId）。</summary>
public sealed record AwardTarget(string PostId, string? AuthorId = null, string? CommentId = null);

public sealed class GiveAwardRequest
{
    public string AwardId { get; set; } = "";
    public string? Message { get; set; }
}

// ---- 社区「关于」页 ----

public sealed class CommunityRule
{
    public string Title { get; set; } = "";
    public string? Detail { get; set; }
}

/// <summary>侧边栏文本小组件（如 Acquiring a Blackberry）。</summary>
public sealed class CommunityWidget
{
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
}

public sealed class CommunityModerator
{
    public string Name { get; set; } = "";
    /// <summary>用户 flair（白底标签）。</summary>
    public string? Flair { get; set; }
    /// <summary>蓝底的版主徽章文字，如「v/xxx Moderator」。</summary>
    public string? Badge { get; set; }
    public bool IsApp { get; set; }
}

public sealed class CommunityAbout
{
    /// <summary>描述：云湖模式下来自介绍载体帖正文（Markdown 原文，界面按 Markdown 渲染）；
    /// Mock/原生是纯文本，同样走 Markdown 渲染无碍。</summary>
    public string Description { get; set; } = "";
    public string? Topic { get; set; }
    /// <summary>社区规则 Markdown（云湖模式下来自规则载体帖正文）；非空时界面渲染它，
    /// 不再显示 <see cref="Rules"/> 列表（Mock/原生走列表）。</summary>
    public string? RulesMarkdown { get; set; }
    public List<CommunityRule> Rules { get; set; } = new();
    public List<CommunityWidget> Widgets { get; set; } = new();
    public List<CommunityModerator> Moderators { get; set; } = new();
    public List<string> InstalledApps { get; set; } = new();
}

public sealed class ModMailRequest
{
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
}

/// <summary>社区通知级别：all 全部新帖子 / popular 爆款帖 / off 关。</summary>
public sealed class NotificationLevelRequest
{
    public string Level { get; set; } = "off";
}

// ---- 个人主页 ----

public sealed class AchievementDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public bool Unlocked { get; set; }
    /// <summary>已解锁显示日期，未解锁显示进度文字，如「21/100 根香蕉」。</summary>
    public string? Subtitle { get; set; }
    /// <summary>0~1，未解锁且有进度时显示进度条；null 不显示。</summary>
    public double? Progress { get; set; }
    /// <summary>说明（如何解锁）。</summary>
    public string? Description { get; set; }
    /// <summary>解锁日期（yyyy/M/d），未解锁为 null。</summary>
    public string? UnlockedAt { get; set; }
    /// <summary>客户端 Phosphor 图标键（Ph.*）；为空时回退到 Ph.Trophy。</summary>
    public string? Glyph { get; set; }
}

public sealed class AchievementCategory
{
    public string Title { get; set; } = "";
    public int Unlocked { get; set; }
    public int Total { get; set; }
    public List<AchievementDto> Items { get; set; } = new();
}

/// <summary>「发帖数量」弹窗：帖子和评论总数（服务器每 24 小时更新）。</summary>
public sealed class ContributionStats
{
    public int Posts { get; set; }
    public int Comments { get; set; }
}

/// <summary>更换头像 / 横幅：先 UploadMediaAsync 拿到 mediaId 再提交。</summary>
public sealed class ProfileImageRequest
{
    public string MediaId { get; set; } = "";
}

// ---- 第三批（无原图，按 Ynhuit 风格补） ----

/// <summary>举报原因（举报弹窗的选项，由服务器下发，可按社区追加社区规则）。</summary>
public sealed class ReportReason
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Detail { get; set; }
}

/// <summary>投票帖：2~6 个选项，持续 1~7 天。</summary>
public sealed class PollRequest
{
    public List<string> Options { get; set; } = new();
    public int DurationDays { get; set; } = 3;
}

public sealed class GifDto
{
    public string Id { get; set; } = "";
    /// <summary>插入评论用的地址。</summary>
    public string Url { get; set; } = "";
    /// <summary>网格里的缩略图。</summary>
    public string PreviewUrl { get; set; } = "";
}

public sealed class CustomFeedDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string IconColor { get; set; } = "#7193FF";
    public int CommunityCount { get; set; }
    /// <summary>查询时传入的社区是否已在此信息流中。</summary>
    public bool Contains { get; set; }
}

public sealed class CreateCustomFeedRequest
{
    public string Name { get; set; } = "";
    /// <summary>创建时顺便加入的社区。</summary>
    public string? Community { get; set; }
}

public sealed class UserFlairDto
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string Background { get; set; } = "#DADADA";
    public string TextColor { get; set; } = "#0C1214";
}

public sealed class UserFlairOptions
{
    public List<UserFlairDto> Flairs { get; set; } = new();
    public string? CurrentId { get; set; }
    /// <summary>「在此社区显示我的标识」。</summary>
    public bool ShowFlair { get; set; } = true;
}

public sealed class SetUserFlairRequest
{
    public string? FlairId { get; set; }
    public bool ShowFlair { get; set; } = true;
}

/// <summary>个人资料上的社交链接（最多 5 个）。</summary>
public sealed class SocialLink
{
    public string Platform { get; set; } = "";
    public string Label { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed class SocialLinksRequest
{
    public List<SocialLink> Links { get; set; } = new();
}

/// <summary>翻译前的原文（菜单「显示原内容」）。</summary>
public sealed class OriginalContent
{
    public string? Title { get; set; }
    public string? Body { get; set; }
    public string? Language { get; set; }
}
