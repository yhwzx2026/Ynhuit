using System.Collections.Generic;
using System.Linq;
using Duxiva.Models;

namespace Duxiva.Services.Data.Mock;

/// <summary>奖励、社区「关于」、成就的假数据。</summary>
public static class MockExtras
{
    private static readonly string[] AwardNames =
    [
        "祈祷", "温暖", "震惊", "心碎", "吃瓜",
        "庆祝", "击掌", "第一", "星星眼", "安心",
        "感动", "无语", "握手", "笑哭", "好奇",
        "疑惑", "干杯", "大哭", "好吃", "爱心",
        "金便便", "大脑", "光明会", "钻石", "愤怒",
    ];

    public static AwardCatalog Awards() => new()
    {
        Balance = 0,
        Notice = "该内容创作者不符合通过免费奖励赚取收益的条件。",
        Awards = AwardNames.Select((n, i) => new AwardDto
        {
            Id = $"award_{i:00}", Name = n, Icon = $"award_{i:00}.png",
            Cost = i < 5 ? 0 : i < 15 ? 15 : i < 20 ? 25 : 50,
        }).ToList(),
    };

    public static CommunityAbout About(CommunityInfo c) => new()
    {
        Description = c.Description,
        Topic = c.Topic,
        Rules =
        [
            new() { Title = "Be respectful, no personal insults/bashing", Detail = "Treat other members the way you want to be treated. Personal attacks will be removed." },
            new() { Title = $"Submitted content must be related to {c.Name}", Detail = "Off-topic posts will be removed." },
            new() { Title = "Sales", Detail = "Buying and selling is allowed, but the mod team takes no responsibility for trades." },
            new() { Title = "No Politics" },
            new() { Title = "No AI generated content" },
            new() { Title = "Ban evasion/Alt Usage" },
            new() { Title = "Use Correct Tag when Posting", Detail = "Pick the flair that best describes your post." },
            new() { Title = "Non-English Content", Detail = "Please include an English translation or summary." },
            new() { Title = "Brigading" },
            new() { Title = "Inflammatory content or submission titles" },
            new() { Title = "Spam" },
        ],
        Widgets =
        [
            new()
            {
                Title = "New here?",
                Body = $"Welcome to v/{c.Name}! Read the rules before posting, search before asking, and use the correct flair.\n\n" +
                       "Screenshots, mods, maps and scenario files are all welcome. Please credit the original creator when sharing someone else's work.",
            },
        ],
        Moderators =
        [
            new() { Name = "enchantedspring", Flair = "Veteran player since Age of Civilizations II" },
            new() { Name = "brazilian_thunder", Badge = $"v/{c.Name} Moderator" },
            new() { Name = "ricarroni", Badge = $"v/{c.Name} Moderator" },
            new() { Name = "AutoModerator", IsApp = true },
            new() { Name = "admin-tattler", IsApp = true },
        ],
        InstalledApps = ["Admin Tattler"],
    };

    public static List<AchievementCategory> Achievements() =>
    [
        Cat("初来乍到",
            Done("registered", "Ynhuit 注册者", "Ph.IdentificationCard", "创建你的 Ynhuit 账户", "2026/9/26"),
            Done("protected", "受保护账户", "Ph.ShieldCheck", "绑定邮箱或手机，开启账户保护", "2026/9/26"),
            Done("first_post", "初次发声", "Ph.NotePencil", "发布你的第一篇帖子", "2026/9/28"),
            Todo("newbie", "新成员", "Ph.ChatCircle", "发表 10 条评论", 3, 10, "条评论")),
        Cat("探索",
            Done("explorer", "地球村村民", "Ph.Compass", "加入 3 个社区", "2026/9/29"),
            Todo("globetrotter", "环球旅人", "Ph.Globe", "加入 20 个社区", 7, 20, "个社区"),
            Todo("bot_friend", "机器人之友", "Ph.Robot", "与 Bot 私聊 5 次", 1, 5, "次私聊")),
        Cat("连续活跃与声望",
            Done("streak7", "连续 7 天", "Ph.Fire", "连续 7 天访问 Ynhuit", "2026/10/6"),
            Todo("streak30", "连续 30 天", "Ph.Fire", "连续 30 天访问 Ynhuit", 18, 30, "天"),
            Todo("hrosto1k", "千点 Hrosto", "Ph.Trophy", "累计获得 1000 Hrosto", 420, 1000, "Hrosto"),
            Todo("legend", "传奇创作者", "Ph.Medal", "单篇帖子获得 10000 赞", 0, 10000, "赞")),
    ];

    private static AchievementDto Done(string id, string name, string glyph, string desc, string date) =>
        new() { Id = id, Name = name, Glyph = glyph, Description = desc, Unlocked = true, UnlockedAt = date, Subtitle = date, Progress = 1 };

    private static AchievementDto Todo(string id, string name, string glyph, string desc, int cur, int total, string unit) =>
        new() { Id = id, Name = name, Glyph = glyph, Description = desc, Subtitle = $"{cur}/{total} {unit}", Progress = (double)cur / total };

    private static AchievementCategory Cat(string title, params AchievementDto[] items) =>
        new() { Title = title, Unlocked = items.Count(i => i.Unlocked), Total = items.Length, Items = [.. items] };

    // ---- 第三批 ----
    private static readonly Dictionary<string, OriginalContent> Originals = new()
    {
        ["t3_aoc_challenge"] = new() { Title = "Challenge?", Language = "en" },
        ["t3_vibecoding_blackhole"] = new()
        {
            Title = "I made an AR see-through black hole out of pizza emojis that you can put in your living room.",
            Body = "So this started as a black hole tuning tool for a game I'm building. Then I figured it could be a standalone app.",
            Language = "en",
        },
    };

    public static OriginalContent Original(MockStore store, string thingId)
    {
        if (Originals.TryGetValue(thingId, out var o)) return o;
        var post = store.AllPosts().FirstOrDefault(p => p.Id == thingId);
        if (post is not null) return new() { Title = post.Title, Body = post.Body, Language = "en" };
        CommentDto? Find(IEnumerable<CommentDto> list)
        {
            foreach (var c in list) { if (c.Id == thingId) return c; if (Find(c.Replies) is { } r) return r; }
            return null;
        }
        foreach (var p in store.AllPosts())
            if (Find(p.Comments) is { } c) return new() { Body = c.Body, Language = "en" };
        throw new ApiException("找不到原文", 404);
    }

    public static List<UserFlairDto> UserFlairs() =>
    [
        new() { Id = "f_newbie", Text = "新玩家", Background = "#46D160", TextColor = "#0C1214" },
        new() { Id = "f_vet", Text = "Veteran player", Background = "#FFFFFF", TextColor = "#0C1214" },
        new() { Id = "f_modder", Text = "Modder", Background = "#7193FF", TextColor = "#FFFFFF" },
        new() { Id = "f_map", Text = "Map maker", Background = "#FFB000", TextColor = "#0C1214" },
        new() { Id = "f_aoh3", Text = "Age of History 3", Background = "#0A6CD8", TextColor = "#FFFFFF" },
    ];

    private static readonly (string Tag, int Icon)[] GifTags =
    [
        ("哈哈 lol", 13), ("鼓掌 clap", 6), ("赞 like", 7), ("哭 cry", 17), ("惊讶 wow", 2), ("爱心 love", 19),
        ("庆祝 party", 5), ("干杯 cheers", 16), ("生气 angry", 24), ("思考 think", 15), ("吃瓜 popcorn", 4), ("心碎 sad", 3),
    ];

    public static List<GifDto> Gifs(string? query) => GifTags
        .Where(g => string.IsNullOrWhiteSpace(query) || g.Tag.Contains(query.Trim(), System.StringComparison.OrdinalIgnoreCase))
        .Select(g => new GifDto { Id = "gif_" + g.Icon, PreviewUrl = $"award_{g.Icon:00}.png", Url = $"https://giphy.com/gifs/mock-{g.Icon}" })
        .ToList();

    public static List<ReportReason> ReportReasons() =>
    [
        new() { Id = "community-rule", Title = "违反社区规则", Detail = "违反了 v/ 社区的某条规则" },
        new() { Id = "harassment", Title = "骚扰", Detail = "骚扰、欺凌或恐吓某人" },
        new() { Id = "violence", Title = "威胁暴力", Detail = "鼓励、美化或煽动暴力" },
        new() { Id = "hate", Title = "仇恨", Detail = "基于身份或弱势群体宣扬仇恨" },
        new() { Id = "minor", Title = "涉及未成年人的不当内容" },
        new() { Id = "pii", Title = "分享个人信息", Detail = "未经同意公开他人的私人信息" },
        new() { Id = "nonconsensual", Title = "未经同意的私密媒体" },
        new() { Id = "prohibited", Title = "违禁交易" },
        new() { Id = "impersonation", Title = "冒充他人" },
        new() { Id = "manipulation", Title = "操纵投票或内容" },
        new() { Id = "nsfw", Title = "未标记为成人内容" },
        new() { Id = "spam", Title = "垃圾信息", Detail = "重复、无关或误导性内容" },
        new() { Id = "copyright", Title = "侵犯知识产权" },
        new() { Id = "self-harm", Title = "自残或自杀" },
    ];
}
