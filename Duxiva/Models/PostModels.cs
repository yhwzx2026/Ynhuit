using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Duxiva.Models;

public sealed class PostDto
{
    public string Id { get; set; } = "";
    public string Subduxiva { get; set; } = "";
    public string? SubduxivaColor { get; set; }
    /// <summary>社区图标地址（http(s):// / avares:// / Assets/Images 下的文件名）。</summary>
    public string? SubduxivaIcon { get; set; }
    public string? AuthorAvatar { get; set; }
    public string Author { get; set; } = "";
    /// <summary>作者云湖用户 id（post-list 的 senderId）：进他人主页时按 id 调 get-user，不再只靠昵称模糊搜（见 ProfileViewModel.Open）。</summary>
    public string AuthorId { get; set; } = "";
    /// <summary>作者是 bot：作者名旁显示蓝色 AI 标志（后端 author_is_bot / author_dxbots_ic）。</summary>
    public bool AuthorIsBot { get; set; }
    public string? AuthorDxbotsIc { get; set; }
    public string Age { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Flair { get; set; }
    public string? Image { get; set; }
    public double ImageAspect { get; set; } = 1;
    /// <summary>多图帖：按顺序的图片地址（JSON 字段 gallery）。有 2 张及以上时卡片 / 详情显示可左右滑动的图集；
    /// 为空时退回单图 <see cref="Image"/>。</summary>
    public List<string>? Gallery { get; set; }
    public string? Body { get; set; }
    /// <summary>云湖 contentType==2：正文是 Markdown，按 Markdown 渲染；1 是纯文本。</summary>
    public bool IsMarkdown { get; set; }
    public int Score { get; set; }
    public int CommentCount { get; set; }
    public int CrosspostCount { get; set; }
    /// <summary>转帖：被转载的原帖摘要（卡片里显示一张小的嵌入原帖卡片）。服务端暂无此字段（⏳ crosspost_parent），只有 Mock 会填。</summary>
    public CrosspostParent? CrosspostParent { get; set; }
    public List<CommentDto> Comments { get; set; } = new();

    /// <summary>视频帖：Mock 播放器用若干静帧模拟画面（真实项目换成视频地址）。</summary>
    public List<string>? VideoFrames { get; set; }
    /// <summary>真实视频流地址（HLS/DASH/MP4），接入 ExoPlayer/LibVLC 时使用；Mock 为空。</summary>
    public string? VideoUrl { get; set; }
    public int VideoSeconds { get; set; }
    public double VideoAspect { get; set; } = 0.48;
    public bool IsVideo => VideoFrames is { Count: > 0 } || !string.IsNullOrEmpty(VideoUrl);
    /// <summary>当前用户的投票：1 赞 / -1 踩 / 0 无。</summary>
    public int MyVote { get; set; }
    public bool IsSubscribed { get; set; }
    /// <summary>当前用户是否已保存 / 关注（帖子菜单「保存」「关注帖子」）。</summary>
    public bool IsSaved { get; set; }
    public bool IsFollowing { get; set; }
    /// <summary>帖子网页地址；为空时向 GetShareLinkAsync 申请。</summary>
    public string? Permalink { get; set; }
    /// <summary>帖子类型：text / link / image / video（服务端 kind）。链接帖没有正文，不能编辑。</summary>
    public string Kind { get; set; } = "text";
    /// <summary>当前用户是作者（服务端 viewer_is_author；Mock 按用户名比对）：菜单显示「编辑」「删除」。</summary>
    public bool IsMine { get; set; }
    /// <summary>作者改过正文（服务端 edited_at 非空）：时间后显示「• 已编辑」。</summary>
    public bool IsEdited { get; set; }
    /// <summary>作者已删除（服务端 deleted=true）：标题为「[已删除]」，正文 / 作者 / 媒体为空。</summary>
    public bool IsDeleted { get; set; }
    /// <summary>NSFW / 剧透标记（服务端 nsfw / spoiler；作者 PATCH /posts/{id}，版主 mark_nsfw 等）。</summary>
    public bool IsNsfw { get; set; }
    public bool IsSpoiler { get; set; }
    /// <summary>版主锁定（不能再评论）/ 置顶（服务端 locked / stickied）。</summary>
    public bool IsLocked { get; set; }
    public bool IsStickied { get; set; }
}

/// <summary>PATCH /posts/{id}（post.UpdateInput）：null 表示不改。标题不可改；链接帖不能带 body。</summary>
public sealed record UpdatePostRequest(string? Body = null, bool? Nsfw = null, bool? Spoiler = null)
{
    /// <summary>云湖编辑时用的 contentType：true = 2 Markdown，false = 1 纯文本（Duxiva 自有后端忽略）。</summary>
    public bool IsMarkdown { get; set; }
}

public sealed class CommentDto
{
    /// <summary>当前用户是否已保存 / 关注此评论（评论菜单）。</summary>
    public bool IsSaved { get; set; }
    public bool IsFollowing { get; set; }
    public string Id { get; set; } = "";
    public string Author { get; set; } = "";
    /// <summary>评论作者云湖用户 id（comment-list 的 senderId）：进他人主页时按 id 调 get-user。</summary>
    public string SenderId { get; set; } = "";
    /// <summary>作者是 bot（显示 AI 标志）。</summary>
    public bool AuthorIsBot { get; set; }
    public string Age { get; set; } = "";
    public string Body { get; set; } = "";
    public int Score { get; set; }
    public int Awards { get; set; }
    public bool Edited { get; set; }
    /// <summary>当前用户是作者（服务端 viewer_is_author）：评论菜单显示「编辑」「删除」。</summary>
    public bool IsMine { get; set; }
    /// <summary>作者已删除（服务端 deleted=true）：正文「[已删除]」、作者为空，回复保留在树里。</summary>
    public bool IsDeleted { get; set; }
    public bool IsApp { get; set; }
    public bool Collapsed { get; set; }
    public string? AvatarColor { get; set; }
    public string? AvatarUrl { get; set; }
    public int MyVote { get; set; }
    public List<CommentDto> Replies { get; set; } = new();
}

/// <summary>分页结果：Cursor 为空表示没有更多。</summary>
public sealed class PagedResult<T>
{
    public List<T> Items { get; set; } = new();
    public string? NextCursor { get; set; }
    public bool HasMore => !string.IsNullOrEmpty(NextCursor);
}

/// <summary>帖子内广告卡片。</summary>
public sealed class AdDto
{
    /// <summary>广告投放 Id（举报 / 隐藏 / 保存时作为 thingId）。</summary>
    public string Id { get; set; } = "";
    public string Advertiser { get; set; } = "";
    public string? Icon { get; set; }
    public string Text { get; set; } = "";
    public string? Image { get; set; }
    public string? ClickUrl { get; set; }
}

/// <summary>System.Text.Json 源生成：Android Release 裁剪/AOT 下不依赖反射。</summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PostDto))]
public partial class MockJsonContext : JsonSerializerContext;


// ---- 分享 / 帖子菜单 / 发帖 ----

/// <summary>分享链接（服务器生成的短链，如 https://duxiva.com/v/x/s/abc123）。</summary>
public sealed class ShareLink
{
    public string Url { get; set; } = "";
}

/// <summary>开关类请求：保存、关注。</summary>
public sealed class ToggleRequest
{
    public bool Value { get; set; }
}

public sealed class ReportRequest
{
    /// <summary>举报原因（规则编号或文字）；null = 尚未选择，由服务器返回原因列表页。</summary>
    public string? Reason { get; set; }
}

/// <summary>转帖里嵌入的原帖摘要。</summary>
public sealed class CrosspostParent
{
    public string Id { get; set; } = "";
    public string Subduxiva { get; set; } = "";
    public string? SubduxivaIcon { get; set; }
    public string Author { get; set; } = "";
    public string Age { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Thumb { get; set; }
    public int Score { get; set; }
    public int CommentCount { get; set; }

    public static CrosspostParent From(PostDto p) => new()
    {
        Id = p.Id, Subduxiva = p.Subduxiva, SubduxivaIcon = p.SubduxivaIcon, Author = p.Author, Age = p.Age, Title = p.Title,
        Thumb = p.IsVideo ? (p.VideoFrames is { Count: > 0 } f ? f[0] : p.Image) : p.Image, Score = p.Score, CommentCount = p.CommentCount,
    };
}

/// <summary>发帖请求。Kind：text / link / image / video / poll。</summary>
public sealed class CreatePostRequest
{
    public string Community { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    /// <summary>云湖 contentType：true = 2 Markdown，false = 1 纯文本（发稿页 Markdown 开关控制）。</summary>
    public bool IsMarkdown { get; set; }
    public string Kind { get; set; } = "text";
    public string? Url { get; set; }
    /// <summary>先通过 UploadMediaAsync 上传得到的媒体 Id。</summary>
    public List<string>? MediaIds { get; set; }
    /// <summary>「分享为帖子」：被引用的评论 Id。</summary>
    public string? QuotedCommentId { get; set; }
    /// <summary>「转载到社区」：被转载的帖子 Id。</summary>
    public string? CrosspostOf { get; set; }
    /// <summary>转帖目标是「我的个人主页」（m/自己）。服务端没有个人主页社区，Http 直接抛「该功能暂未开放」。</summary>
    public bool ToProfile { get; set; }
    public bool IsAma { get; set; }
    /// <summary>Kind = poll 时的选项和时长。</summary>
    public PollRequest? Poll { get; set; }
}

/// <summary>媒体上传结果。</summary>
public sealed class MediaUpload
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
}
