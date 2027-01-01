using System;
using System.Collections.Generic;

namespace Ynhuit.Models;

public sealed record AccountInfo(string Name, string Avatar, int Hrosto, string AccountAge, int Followers, int Achievements)
{
    public string Id { get; init; } = "";
    public string? DisplayName { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? About { get; init; }
    /// <summary>云湖个人资料字段（get-user-data）：性别 1-男 2-女 3-其他（0/未知为 null）、
    /// 生日 Unix 秒（UTC 零点）、所在地省/市/区 + GB/T 2260 locationCode。Mock/原生为空。</summary>
    public int? Gender { get; init; }
    public long? Birthday { get; init; }
    public string? Province { get; init; }
    public string? City { get; init; }
    public string? District { get; init; }
    public string? LocationCode { get; init; }
    public string? Banner { get; init; }
    public List<SocialLink> SocialLinks { get; init; } = new();
    /// <summary>bot 账号（主页显示 AI 标志）；DxbotsIc 是它公开的唯一识别码。</summary>
    public bool IsBot { get; init; }
    public string? DxbotsIc { get; init; }
    /// <summary>注册时间（服务端 created_at）；未知时为 null，「关于」里不显示。</summary>
    public System.DateTimeOffset? JoinedAt { get; init; }
    /// <summary>发帖 / 评论 Hrosto（服务端 post_hrosto / comment_hrosto），「关于」里分开显示。</summary>
    public int PostHrosto { get; init; }
    public int CommentHrosto { get; init; }
    /// <summary>云湖 get-user 详情（Murexide 同源）：online_day/continuous_online_day/register_time；
    /// 创建的板块个数走 ba/list-by-create。未知为 null，关于页不显示。</summary>
    public int? OnlineDays { get; init; }
    public int? ContinuousOnlineDays { get; init; }
    public string? RegisterTime { get; init; }
    public int? CreatedBoardCount { get; init; }
}

public sealed record PinnedPost(string Title, string? Image)
{
    public string? PostId { get; init; }
}

public sealed record TrendingItem(string Query);

/// <summary>搜索页「热门社区」一行：社区 + 一句当下热议。</summary>
public sealed record PopularCommunity(CommunityInfo Community, string Blurb);

/// <summary>搜索联想结果。</summary>
public sealed class SearchSuggestions
{
    public List<TrendingItem> Queries { get; set; } = new();
    public List<PopularCommunity> Communities { get; set; } = new();
}

/// <summary>创建社区向导提交的内容。AvatarUrl：板块头像的云湖图床公开地址（ba/create 要求真实 URL，空串/缺省会被服务端以 yunhu_1100 拒掉）。</summary>
public sealed record CreateCommunityRequest(string Name, string Description, string Type, bool IsNsfw, List<string> Topics, string AvatarUrl = "");

/// <summary>编辑个人资料提交的内容。</summary>
public sealed record UpdateProfileRequest(string? DisplayName, string? About, bool IsNsfw, bool ContentVisible)
{
    /// <summary>云湖 save-user-data 字段：null = 本次不改（服务端沿用现有值，不清掉）。</summary>
    public int? Gender { get; init; }
    public long? Birthday { get; init; }
    public string? Province { get; init; }
    public string? City { get; init; }
    public string? District { get; init; }
    public string? LocationCode { get; init; }
}

/// <summary>分区关注者（ba/follower-list）：userLevel 0=普通成员，2=分区管理员。</summary>
public sealed record BaFollower(string UserId, string Nickname, string AvatarUrl, int UserLevel);

public sealed class CommunityInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Icon { get; init; }
    public string IconColor { get; init; } = "#8BA2AD";
    public string? Banner { get; init; }
    public string Description { get; set; } = "";
    public string? StatsLine { get; init; }
    public string? ActivityLine { get; init; }
    public string? Topic { get; init; }
    public bool IsModerator { get; set; }
    public bool IsSubscribed { get; set; }
    /// <summary>刚创建时自动关注失败（云湖创建不自动关注、客户端补关注也没成）：向导据此提示手动关注，不挡创建。</summary>
    public bool AutoFollowFailed { get; set; }
    /// <summary>创建成功后自动发介绍载体帖失败（向导描述没存上）：向导据此提示可去版主工具补，不挡创建。</summary>
    public bool IntroCarrierFailed { get; set; }
    /// <summary>介绍载体帖 id（分享时附 yhchat.com/c/p/{id} 作外部落地）；无载体为空。</summary>
    public string? IntroPostId { get; set; }
    /// <summary>板块创建者云湖 user_id（ba/info 的 baCreater）：载体帖作者校验用；Mock/原生为空。</summary>
    public string CreatorId { get; set; } = "";
    /// <summary>板块管理员云湖 user_id 列表（ba/info 的 baMangers，后端拼写）：载体帖作者校验用。</summary>
    public List<string> ManagerIds { get; set; } = new();
    public bool IsNew { get; set; }
    /// <summary>社区通知级别：all / popular / off（铃铛弹窗）。</summary>
    public string NotificationLevel { get; set; } = "off";
    /// <summary>已静音：隐藏此社区的所有内容。</summary>
    public bool IsMuted { get; set; }
    public List<string> Flairs { get; init; } = new();
    public List<PinnedPost> Essence { get; init; } = new();   // 精华索引载体解析出的原帖（云湖）；Mock 为演示数据
    public List<PostDto> Posts { get; init; } = new();
}

/// <summary>
/// 本地假数据（社区、账户、搜索热门）。只被 Services/Data/Mock 下的 Mock 服务读取，
/// ViewModel 不再直接引用它 —— 接后端时换成 Http 服务即可，界面代码不用动。
/// </summary>
public static class MockCatalog
{
    public const string Img = "avares://Ynhuit/Assets/Images/";

    public static readonly List<AccountInfo> Accounts = new()
    {
        new("Coderroring", "avatar_coderroring.png", 128, "2 年", 3, 5)
            { JoinedAt = System.DateTimeOffset.Now.AddDays(-731), PostHrosto = 120, CommentHrosto = 8, About = "写代码，也写攻略。v/AgeOfCivilization 老玩家。" },
        new("Relevant-Sweet999", "avatar_me.png", 1, "0 天", 0, 3) { JoinedAt = System.DateTimeOffset.Now.AddHours(-5), PostHrosto = 0, CommentHrosto = 1 },
    };

    public static readonly List<TrendingItem> Trending = new()
    {
        new("Jev AI Model"), new("Gemini 4 Pro Leak"), new("Buy It For Life Recommendations"),
        new("Pentagon UFO File Release"), new("Teen Romance TV Shows 2026"),
        new("Trump Threatens 30% Tariffs on EU and Mexico"),
    };

    public static readonly CommunityInfo AgeOfCivilization = new()
    {
        Name = "AgeOfCivilization",
        Icon = "aoc_icon.png",
        Banner = "aoc_banner.jpg",
        Description = "一个提问、分享内容和讨论大战略游戏《历史时代》系列（前身为《文明时代》）的社区，该系列游戏由Łukasz Jakowski开发。",
        StatsLine = "11.4k Inventing the Wheel...",
        ActivityLine = "318 Reconquering the Homeland...",
        Topic = "Strategy Games",
        IsSubscribed = true,
        Flairs = new() { "全部", "Age of History 3", "Question", "Discussion", "Meme" },
        Essence = new()
        {
            // Mock：置顶卡片指向社区里已有的帖子，点开能进详情
            new("临时版主绩效民意调查", "aoc_pinned.jpg") { PostId = "t3_aoc_challenge" },
            new("加入我们的Discord服务器！", null) { PostId = "t3_aoc_commonwealth" },
            new("v/AgeOfCivilization 规则", null) { PostId = "t3_aoc_daily_tips" },
        },
        Posts = new()
        {
            new PostDto
            {
                Id = "t3_aoc_challenge", SubynhuitIcon = "aoc_icon.png",
                Subynhuit = "AgeOfCivilization", Author = "Ok-Researcher-7724", Age = "3 小时",
                Title = "挑战？", Flair = "Question", Image = Img + "aoc_post.jpg", ImageAspect = 0.44,
                Score = 24, CommentCount = 11,
            },
            new PostDto
            {
                Id = "t3_aoc_commonwealth", SubynhuitIcon = "aoc_icon.png",
                Subynhuit = "AgeOfCivilization", Author = "PolishWinged", Age = "6 小时",
                Title = "Finally united the Commonwealth after 300 turns", Flair = "Discussion",
                Body = "Took forever but it was worth it. Any tips for holding the eastern border?",
                Score = 87, CommentCount = 19,
            },
            new PostDto
            {
                Id = "t3_aoc_daily_tips", SubynhuitIcon = "aoc_icon.png", AuthorAvatar = "aoc_icon.png",
                Subynhuit = "AgeOfCivilization", Author = "aoc_helper", AuthorIsBot = true, AuthorDxbotsIc = "db_k7d2qx4mvz6p3hna", Age = "8 小时",
                Title = "每日攻略：开局前 30 回合怎么扩张最稳？", Flair = "Guide",
                Body = "今天整理了本周讨论最多的三条建议：先拿相邻小国、留够金币维持稳定度、别过早宣战大国。欢迎补充！",
                Score = 41, CommentCount = 6,
            },
        },
    };

    /// <summary>第五阶段：v/vibecoding 的视频帖（AR 黑洞）</summary>
    public static readonly PostDto VideoPost = new()
    {
        Id = "t3_vibecoding_blackhole",
        Subynhuit = "vibecoding", Author = "timcorin", Age = "5 小时",
        SubynhuitIcon = "icon_vibecoding.png", AuthorAvatar = "avatar_timcorin.png",
        Title = "我制作了一个由比萨表情符号构成的增强现实透视黑洞，你可以把它放在客厅里。",
        Body = "所以这开始是我正在构建的游戏中的一个黑洞调节工具。然后我想，它完全可以成为一个独立的应用程序。接着我添加了一个设计师。然后我又加上了表情符号... 没有显示的是一个相当不必要的深度编辑器，你可以更改黑洞的大小、形状和“真实”设置，然后是有趣的颜色、纹理、面相、照片！、表情符号等等。你还可以直接在屏幕上以3D方式玩它，当它出现在一个星系中时，可以先睹瞧瞧我正在研发的游戏世界。感受到Claude Code的氛围。如果没有它，我是绝对做不出来的！现在已经在应用商店上线了。如果你对此类东西感兴趣，看看吧！玩得开心！[https://apps.apple.com/app/id6810945165](https://apps.apple.com/app/id6810945165) 很高兴回答关于这个构建的任何问题。",
        VideoFrames = new() { Img + "video_frame1.jpg", Img + "video_frame2.jpg" },
        VideoSeconds = 48, VideoAspect = 0.48,
        Score = 63, CommentCount = 29, CrosspostCount = 0,
        Comments = new()
        {
            new CommentDto { Author = "pixel_wrangler", Age = "4 小时", Score = 21, AvatarColor = "#FF8717",
                Body = "The pizza emojis getting sucked in is weirdly satisfying. How are you handling occlusion with the furniture?",
                Replies = new()
                {
                    new CommentDto { Author = "timcorin", Age = "4 小时", Score = 14, AvatarColor = "#FFB0C8",
                        Body = "ARKit scene depth + a cheap mesh of the room. Claude Code wrote most of the shader glue, honestly." },
                } },
            new CommentDto { Author = "vibe_digest", AuthorIsBot = true, Age = "3 小时", Score = 12, AvatarColor = "#4A9EFF",
                Body = "帖子摘要：作者用 ARKit 深度 + 房间网格做遮挡，Claude Code 写了大部分着色器胶水代码，App Store 已上线。" },
            new CommentDto { Author = "vibes_only_dev", Age = "3 小时", Score = 9, AvatarColor = "#46D160",
                Body = "这个太酷了，安卓版有计划吗？" },
            new CommentDto { Author = "NeutronStarGuy", Age = "2 小时", Score = 5, AvatarColor = "#7193FF",
                Body = "Physically it should spaghettify the pizza first. 10/10 anyway." },
        },
    };

    /// <summary>多图帖（6 张，图集 + 「1/6」角标）：首页信息流第二条。</summary>
    public static readonly PostDto GalleryPost = new()
    {
        Id = "t3_travel_iceland", Subynhuit = "TravelPhotos", SubynhuitColor = "#4A9EFF",
        Author = "northbound_lens", Age = "2 小时",
        Title = "冰岛环岛自驾 7 天，挑了 6 张最喜欢的照片", Flair = "Discussion",
        Body = "一号公路一圈走下来，最难忘的是第五天晚上的极光。路线和花费在评论里，有问题可以问。",
        Gallery = new()
        {
            "gallery_iceland1.jpg", "gallery_iceland2.jpg", "gallery_iceland3.jpg",
            "gallery_iceland4.jpg", "gallery_iceland5.jpg", "gallery_iceland6.jpg",
        },
        Image = "gallery_iceland1.jpg", ImageAspect = 1408.0 / 768,
        Score = 2140, CommentCount = 86,
        Comments = new()
        {
            new CommentDto { Author = "fjord_hopper", Age = "1 小时", Score = 48, AvatarColor = "#46D160",
                Body = "第四张太美了！极光是几月份拍的？" },
            new CommentDto { Author = "northbound_lens", Age = "1 小时", Score = 31, AvatarColor = "#FFB0C8",
                Body = "十月初，运气很好连着两晚都有。" },
        },
    };

    public static readonly CommunityInfo TravelPhotos = new()
    {
        Name = "TravelPhotos", IconColor = "#4A9EFF",
        Description = "分享旅行中拍到的照片。",
        StatsLine = "2.3m 位成员", ActivityLine = "5.6k 在线", Topic = "Travel",
        Posts = new() { GalleryPost },
    };

    public static readonly CommunityInfo PcBuild = new()
    {
        Name = "PcBuild", IconColor = "#E8E8E8",
        Description = "Everything about building, upgrading and rating PCs.",
        StatsLine = "1.2m 位成员", ActivityLine = "3.1k 在线", Topic = "Technology",
    };

    public static readonly CommunityInfo VibeCoding = new()
    {
        Name = "vibecoding", Icon = "icon_vibecoding.png",
        Description = "Coding by vibes: AI pair programming, agents and the tools around them.",
        StatsLine = "86k 位成员", ActivityLine = "412 在线", Topic = "Programming", IsSubscribed = true,
        Posts = new() { VideoPost },
    };

    /// <summary>搜索页「热门社区」</summary>
    public static readonly List<PopularCommunity> PopularCommunities = new()
    {
        new(new CommunityInfo { Name = "classicwow", Icon = "icon_classicwow.png", Description = "World of Warcraft Classic.", StatsLine = "1.1m 位成员" },
            "Players critique lazy storytelling in Skyborne starting zone"),
        new(new CommunityInfo { Name = "TwentiesIndia", Icon = "icon_twentiesindia.png", Description = "A community for Indians in their twenties.", StatsLine = "512k 位成员" },
            "Discussion on double standards in relationship roles and food choices"),
        new(new CommunityInfo { Name = "FitTheWord", Icon = "icon_fittheword.png", Description = "Fit the word into the picture.", StatsLine = "38k 位成员" },
            "Users rank popular conspiracy theories in a community poll"),
        new(new CommunityInfo { Name = "OnlineFriend", Icon = "icon_onlinefriend.png", Description = "Find friends online.", StatsLine = "690k 位成员" },
            "Young woman seeks gaming and running friends for casual chat"),
    };

    public static IEnumerable<CommunityInfo> AllCommunities()
    {
        yield return AgeOfCivilization;
        yield return VibeCoding;
        yield return PcBuild;
        yield return TravelPhotos;
        foreach (var c in PopularCommunities) yield return c.Community;
    }
}
