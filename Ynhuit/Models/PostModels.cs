using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Ynhuit.Models;

public sealed class PostDto
{
    public string Id { get; set; } = "";
    /// <summary>云湖板块 id（帖子对象的 baId）：0 = 默认主板块（未分区，Yhchat_MD3 同款判断 baId&gt;0 才有分区）；
    /// null = 来源没有板块 id（Mock / 原生后端 / CX 没给），按普通板块显示。默认主板块没有真板块：
    /// 详情/卡片不显示板块头像、v/名字和订阅按钮，Subynhuit 留空，不再回落假名“云湖”。</summary>
    public long? BaId { get; set; }
    [JsonIgnore]
    public bool IsDefaultBoard => BaId == 0;
    /// <summary>板块名已知才显示板块头部：baId=0（真主板块）与 baId&gt;0 但名字还没查到
    /// （缓存未命中、补拉在路上）都不显示，卡片走作者头部、详情不显示板块名/订阅；
    /// 补拉到真名经 BoardResolvedMessage 回填。永不回落假名“云湖”。</summary>
    [JsonIgnore]
    public bool HasKnownBoard => BaId != 0 && !string.IsNullOrWhiteSpace(Subynhuit);
    public string Subynhuit { get; set; } = "";
    public string? SubynhuitColor { get; set; }
    /// <summary>社区图标地址（http(s):// / avares:// / Assets/Images 下的文件名）。</summary>
    public string? SubynhuitIcon { get; set; }
    public string? AuthorAvatar { get; set; }
    public string Author { get; set; } = "";
    /// <summary>作者云湖用户 id（post-list 的 senderId）：进他人主页时按 id 调 get-user，不再只靠昵称模糊搜（见 ProfileViewModel.Open）。</summary>
    public string AuthorId { get; set; } = "";
    /// <summary>作者是 bot：作者名旁显示蓝色 AI 标志（后端 author_is_bot / author_dxbots_ic）。</summary>
    public bool AuthorIsBot { get; set; }
    public string? AuthorDxbotsIc { get; set; }
    public string Age { get; set; } = "";
    /// <summary>发帖时间（云湖 createTime，毫秒先归一化成秒；取不到为 null）。主页 fresh 加载的“新帖翻上来”
    /// 按它判定；只读展示用，不参与序列化以外的任何逻辑。</summary>
    [JsonIgnore]
    public DateTimeOffset? CreatedAt { get; set; }
    /// <summary>最后编辑时间（云湖帖子对象若带 updateTime/editTime 才有；取不到 null）。
    /// 板块载体帖多篇合格时取最新编辑的一篇，没这个字段就按 CreatedAt 比。</summary>
    [JsonIgnore]
    public DateTimeOffset? UpdatedAt { get; set; }
    public string Title { get; set; } = "";
    /// <summary>板块载体帖识别符（标题尾零宽帧，见 Services.BoardCarrierCodec）：解得出且内嵌板块 id
    /// 与本帖 BaId 一致才算载体候选；是不是真载体还要过作者校验（创建者/管理员），不在这里判。</summary>
    [JsonIgnore]
    public Services.BoardCarrier? Carrier
    {
        get
        {
            if (!ReferenceEquals(_carrierTitle, Title))
            {
                _carrierTitle = Title;
                var c = Services.BoardCarrierCodec.TryDecodeTitle(Title);
                _carrier = c is not null && BaId is { } ba && ba > 0 && c.BaId == ba ? c : null;
            }
            return _carrier;
        }
    }
    private string? _carrierTitle;
    private Services.BoardCarrier? _carrier;
    /// <summary>摘掉载体识别符的标题（置顶卡/详情标题显示用；识别符本身不可见，摘不摘视觉一样，
    /// 但复制标题时不带零宽串）。</summary>
    [JsonIgnore]
    public string DisplayTitle => Services.BoardCarrierCodec.StripMarker(Title);
    public string? Flair { get; set; }
    public string? Image { get; set; }
    public double ImageAspect { get; set; } // 0=未知（占位按 4:3 估算，勿用 1 冒充正方形）
    /// <summary>多图帖：按顺序的图片地址（JSON 字段 gallery）。有 2 张及以上时卡片 / 详情显示可左右滑动的图集；
    /// 为空时退回单图 <see cref="Image"/>。</summary>
    public List<string>? Gallery { get; set; }
    public string? Body { get; set; }
    /// <summary>卡片展示预建（数据到达时后台算好，见 Services.Perf.PostCardPrebuild）：
    /// 展示正文/嵌入清单/runs 快照，卡片绑定只读不在实现帧解析。正文变了按 Body 引用失效。</summary>
    [JsonIgnore]
    public Services.Perf.PostCardPrebuild? PrebuiltCard { get; set; }
    /// <summary>标识（flair）：正文头零宽载体解码（Services.FlairCodec）；载体损坏/被列表摘要截断时为 null，
    /// 回落 Mock/原生后端的 <see cref="Flair"/> 字段（默认蓝）。按 Body 内容缓存，Body 变了重解。</summary>
    [JsonIgnore]
    public Services.PostFlair? EffectiveFlair
    {
        get
        {
            if (!ReferenceEquals(_flairBody, Body))
            {
                _flairBody = Body;
                _flair = Services.FlairCodec.Detach(Body).Flair
                    ?? (string.IsNullOrEmpty(Flair) ? null : new Services.PostFlair(Flair, 0x00, 0x6C, 0xE0));
            }
            return _flair;
        }
    }
    private string? _flairBody;
    private Services.PostFlair? _flair;
    /// <summary>去标识载体的正文（展示/复制/转载/引用都用这个，载体不外泄不继承）。</summary>
    [JsonIgnore]
    public string? BodyNoFlair => Services.FlairCodec.Strip(Body);
    /// <summary>完整原文（复制正文时用这个，原视频/帖子链接原样保留；标识载体摘掉）。</summary>
    [JsonIgnore]
    public string? RawBody => BodyNoFlair;
    /// <summary>展示用正文：先抽掉已解析的引用帖子链接（改走引用微卡），再抽视频链接
    /// （改走视频卡片），多余空行压掉。</summary>
    [JsonIgnore]
    public string? DisplayBody => _videoBody.DisplayBody(_postLinkBody.DisplayBody(BodyNoFlair, Id));
    /// <summary>正文裸帖子链接解析出的被引用帖 id（转载/引用微卡数据源）；无/自引用为 null。</summary>
    [JsonIgnore]
    public string? QuotedPostId => _postLinkBody.QuotedPostId(BodyNoFlair, Id);
    private readonly Services.PostLinkBodyCache _postLinkBody = new();
    /// <summary>正文里解析出的 B 站 / YouTube 视频嵌入（按出现顺序，同个视频去重）。</summary>
    [JsonIgnore]
    public System.Collections.Generic.IReadOnlyList<VideoEmbed> VideoEmbeds => _videoBody.Embeds(BodyNoFlair);
    [JsonIgnore]
    public bool HasVideoEmbeds => VideoEmbeds.Count > 0;
    private readonly Services.VideoBodyCache _videoBody = new();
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
    /// <summary>云湖编辑时用的 contentType：true = 2 Markdown，false = 1 纯文本（Ynhuit 自有后端忽略）。</summary>
    public bool IsMarkdown { get; set; }
}

public sealed class CommentDto
{
    /// <summary>当前用户是否已保存 / 关注此评论（评论菜单）。</summary>
    public bool IsSaved { get; set; }
    public bool IsFollowing { get; set; }
    public string Id { get; set; } = "";
    /// <summary>父评论云湖 id（comment-list 的 parentId；"0" 或空 = 一级评论）：客户端重建评论树时用。</summary>
    public string ParentId { get; set; } = "";
    /// <summary>服务端说的直接回复数（comment-list / comment-reply-list 的 repliesNum；-1 = 响应里没给这个字段，
    /// 不知道有多少回复）。comment-list 的 replies[] 经常只嵌一部分：Replies.Count &lt; RepliesNum 时
    /// 列表不全，要调 comment-reply-list 补拉。仅服务端数据，不参与序列化。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int RepliesNum { get; set; } = -1;
    /// <summary>评论创建时间（comment-list 的 createTime，毫秒先归一化成秒；取不到为 null）：
    /// 重建树时校验父子时间（子评论不可能比父评论早）、@ 挂接时按时间找目标。只读展示用，不参与序列化。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? CreatedAt { get; set; }
    /// <summary>本地刚提交、还没在服务端列表里确认到的评论（提交后消失 bug 的 pending 保留）：为 true 时
    /// 列表刷新也不抹掉它，等服务端列表里出现同一条（同父级 + 同作者 + 同正文）再换成服务端版。仅客户端用。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPending { get; set; }
    /// <summary>本地提交时间（IsPending 的评论用）：超过 10 分钟还没在服务端列表里出现就不再保留，避免陈旧 pending 赖在树里。仅客户端用。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? SubmittedAt { get; set; }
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
    /// <summary>服务端总数（data.total）；未知为 null。</summary>
    public int? Total { get; set; }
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

/// <summary>分享链接（服务器生成的短链，如 https://ynhuit.com/v/x/s/abc123）。</summary>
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
    /// <summary>原帖板块 id：0 = 默认主板块，微卡 meta 不显示 v/名字（见 PostDto.BaId）。</summary>
    public long? BaId { get; set; }
    [JsonIgnore]
    public bool IsDefaultBoard => BaId == 0;
    [JsonIgnore]
    public bool HasKnownBoard => BaId != 0 && !string.IsNullOrWhiteSpace(Subynhuit);
    public string Subynhuit { get; set; } = "";
    public string? SubynhuitIcon { get; set; }
    public string Author { get; set; } = "";
    /// <summary>原帖作者云湖 id：引用卡判断规则/介绍载体是否合格（作者校验）用。</summary>
    public string AuthorId { get; set; } = "";
    public string Age { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Thumb { get; set; }
    public int Score { get; set; }
    public int CommentCount { get; set; }

    public static CrosspostParent From(PostDto p) => new()
    {
        Id = p.Id, BaId = p.BaId, Subynhuit = p.Subynhuit, SubynhuitIcon = p.SubynhuitIcon, Author = p.Author, AuthorId = p.AuthorId, Age = p.Age, Title = p.Title,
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

/// <summary>板块名补拉成功广播（ba/info 或响应自带 ba 对象）：已显示的卡片/详情按 BaId 回填真名与头像。</summary>
public sealed record BoardResolvedMessage(long BaId, string Name, string? Avatar);
