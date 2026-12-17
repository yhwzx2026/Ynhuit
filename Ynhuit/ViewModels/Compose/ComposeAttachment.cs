using Ynhuit.Services;
using Ynhuit.Models;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.ViewModels.Compose;

public enum AttachmentKind { QuotedComment, Crosspost }

/// <summary>发帖页正文下方的引用卡片：「分享为帖子」引用的评论，或「转载到社区」的原帖。</summary>
public sealed class ComposeAttachment
{
    public AttachmentKind Kind { get; init; }
    /// <summary>评论 Id 或帖子 Id，提交时放进 CreatePostRequest。</summary>
    public string SourceId { get; init; } = "";
    public string? AvatarUrl { get; init; }
    public string Header { get; init; } = "";
    public string Age { get; init; } = "";
    public string? Title { get; init; }
    public string? Body { get; init; }
    public bool HasTitle => !string.IsNullOrEmpty(Title);
    /// <summary>转载卡片右侧缩略图（原帖图片 / 视频封面）。</summary>
    public string? ThumbUrl { get; init; }
    public bool HasThumb => !string.IsNullOrEmpty(ThumbUrl);
    /// <summary>转载卡片第一行：v/xxx • 15 小时 • m/author。</summary>
    public string? MetaLine { get; init; }
    public bool HasBody => !string.IsNullOrEmpty(Body);
    /// <summary>默认社区：转载时不预选，引用评论时预选原帖所在社区。</summary>
    public string? SuggestedCommunity { get; init; }
    public string? SuggestedTitle { get; init; }

    public static ComposeAttachment FromComment(CommentViewModel c, PostDto post) => new()
    {
        Kind = AttachmentKind.QuotedComment, SourceId = c.Id, AvatarUrl = c.AvatarUrl,
        Header = c.Author, Age = Loc.Age(c.Age), Body = c.Body, SuggestedCommunity = post.Subynhuit,
    };

    public static ComposeAttachment FromPost(PostDto p) => new()
    {
        Kind = AttachmentKind.Crosspost, SourceId = p.Id,
        // 默认主板块（baId=0）没有板块头像/名字：用作者头像，meta 不带 v/。
        AvatarUrl = p.IsDefaultBoard ? p.AuthorAvatar : p.SubynhuitIcon,
        Header = p.IsDefaultBoard ? p.Author : "v/" + p.Subynhuit,
        Age = Loc.Age(p.Age), Title = p.Title, Body = p.BodyNoFlair, SuggestedTitle = p.Title,
        ThumbUrl = p.IsVideo ? (p.VideoFrames is { Count: > 0 } f ? f[0] : p.Image) : p.Image,
        MetaLine = p.IsDefaultBoard ? $"{Loc.Age(p.Age)} • {p.Author}" : $"v/{p.Subynhuit} • {Loc.Age(p.Age)} • {p.Author}",
    };
}
