using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;

namespace Ynhuit.Services.Data.Mock;

/// <summary>Mock 服务共享的内存数据（来自 MockCatalog 和 Assets/Mock/*.json），修改只在本次运行内有效。</summary>
public sealed class MockStore
{
    private readonly int _latency;
    // 静态：截图工具一个进程里会建多个 MockStore，目录里的静态帖子 / 评论已带上一个 store 分配的 id，新 id 不能与之重复
    private static int _seq;

    public MockStore(int latencyMs)
    {
        _latency = latencyMs;
        HomePost = MockDataService.LoadPost();
        SeedMyComments();
        foreach (var p in AllPosts()) AssignIds(p.Comments, p.Id);
        SeedSaved();
    }

    // ---- 个人主页：我的评论 / 已保存（B1-5） ----

    /// <summary>当前账户在 v/AgeOfCivilization 两个帖子下的评论（「评论」Tab 有内容；这两个帖子的详情页不在其他截图里）。</summary>
    private void SeedMyComments()
    {
        var me = MockCatalog.Accounts[1].Name;
        var posts = MockCatalog.AgeOfCivilization.Posts;
        CommentDto Mine(string age, int score, string body) => new() { Author = me, AvatarUrl = "avatar_me.png", Age = age, Score = score, MyVote = 1, Body = body };
        if (posts[1].Comments.All(c => c.Author != me))
        {
            posts[1].Comments.Add(Mine("2 小时", 12, "东线建议先修要塞再扩军，稳定度掉得没那么快。"));
            posts[1].Comments.Add(Mine("5 小时", 3, "300 回合也太有毅力了，恭喜！"));
        }
        if (posts[0].Comments.All(c => c.Author != me))
            posts[0].Comments.Add(Mine("1 天", 7, "试过一次，开局就被北边的大国宣战了，建议先结盟。"));
    }

    /// <summary>已保存（新 → 旧）：(类型, id, 保存时间)。帖子 / 评论的 IsSaved 与这里同步。</summary>
    public List<(string Type, string Id, DateTimeOffset At)> Saved { get; } = new();

    private void SeedSaved()
    {
        var now = DateTimeOffset.Now;
        void Add(string type, string id, double hoursAgo) => SetSaved(type, id, true, now.AddHours(-hoursAgo));
        Add("post", MockCatalog.GalleryPost.Id, 1);
        Add("comment", MockCatalog.VideoPost.Comments[0].Id, 3);
        Add("post", MockCatalog.AgeOfCivilization.Posts[2].Id, 20);
        Add("comment", MockCatalog.GalleryPost.Comments[0].Id, 30);
        Add("post", MockCatalog.AgeOfCivilization.Posts[1].Id, 50);
    }

    /// <summary>保存 / 取消保存（幂等）；找不到帖子 / 评论时 404（与服务端一致）。</summary>
    public void SetSaved(string type, string id, bool saved, DateTimeOffset? at = null)
    {
        if (type == "post")
        {
            var p = AllPosts().FirstOrDefault(x => x.Id == id) ?? throw new ApiException("post not found", 404, code: "not_found");
            p.IsSaved = saved;
        }
        else
        {
            var c = FindComment(id)?.Comment ?? throw new ApiException("comment not found", 404, code: "not_found");
            c.IsSaved = saved;
        }
        Saved.RemoveAll(x => x.Id == id);
        if (saved) Saved.Insert(0, (type, id, at ?? DateTimeOffset.Now));
        Saved.Sort((a, b) => b.At.CompareTo(a.At));
    }

    /// <summary>按 id 找评论和它所在的帖子。</summary>
    public (CommentDto Comment, PostDto Post)? FindComment(string id)
    {
        foreach (var p in AllPosts())
            if (Flatten(p.Comments).FirstOrDefault(c => c.Id == id) is { } c) return (c, p);
        return null;
    }

    public static IEnumerable<CommentDto> Flatten(IEnumerable<CommentDto> list) =>
        list.SelectMany(c => new[] { c }.Concat(Flatten(c.Replies)));

    /// <summary>"o&lt;偏移&gt;" 游标分页（与搜索一致）。</summary>
    public static PagedResult<T> Page<T>(IEnumerable<T> all, string? cursor, int size)
    {
        var list = all.ToList();
        var start = cursor is { Length: > 1 } c && c[0] == 'o' && int.TryParse(c[1..], out var o) ? o : 0;
        return new PagedResult<T> { Items = list.Skip(start).Take(size).ToList(), NextCursor = start + size < list.Count ? "o" + (start + size) : null };
    }

    /// <summary>用户名 → 公开资料：账户、bot（我的和别人的）、帖子 / 评论作者；都不是时 null。</summary>
    public AccountInfo? FindUser(string username)
    {
        bool Is(string n) => string.Equals(n, username, StringComparison.OrdinalIgnoreCase);
        if (Is(Me.Name)) return Me;
        if (MockCatalog.Accounts.FirstOrDefault(a => Is(a.Name)) is { } a) return a;
        if (Bots.Concat(OtherBots.Select(x => x.Bot)).FirstOrDefault(b => Is(b.Username)) is { } b)
            return new AccountInfo(b.Username, b.AvatarUrl ?? "", b.Hrosto, b.CreatedAt, 0, 0)
                { DisplayName = b.DisplayName, About = b.Bio, IsBot = true, DxbotsIc = b.DxbotsIc, PostHrosto = b.Hrosto };
        foreach (var p in AllPosts())
        {
            if (Is(p.Author))
                return new AccountInfo(p.Author, p.AuthorAvatar ?? "", p.Score, "1 年", 0, 0)
                    { IsBot = p.AuthorIsBot, DxbotsIc = p.AuthorDxbotsIc, JoinedAt = DateTimeOffset.Now.AddDays(-400), PostHrosto = p.Score };
            if (Flatten(p.Comments).FirstOrDefault(c => !c.IsApp && Is(c.Author)) is { } c)
                return new AccountInfo(c.Author, c.AvatarUrl ?? "", Math.Max(0, c.Score), "1 年", 0, 0)
                    { IsBot = c.AuthorIsBot, JoinedAt = DateTimeOffset.Now.AddDays(-400), CommentHrosto = Math.Max(0, c.Score) };
        }
        return null;
    }

    public PostDto HomePost { get; }
    public AccountInfo Me { get; set; } = MockCatalog.Accounts[1];
    public HashSet<string> Favorites { get; } = new();

    /// <summary>我的 Bots（Mock 预置三个，方便看 Bots Tab 的服务器栏效果）。</summary>
    public List<BotInfo> Bots { get; } = new()
    {
        new BotInfo
        {
            DxbotsIc = "db_k7d2qx4mvz6p3hna", Username = "aoc_helper", DisplayName = "AoC 小助手",
            Bio = "回答《文明时代》新手问题，每天整理一次热门攻略。", AvatarUrl = "aoc_icon.png", Hrosto = 312, CreatedAt = "3 天前",
            BannerUrl = "aoc_banner.jpg", CustomTitle = "攻略组",
            Signature = "有问题直接私信我：开局、外交、科技路线都可以问。\n每天 20:00 发一次热门攻略汇总。",
            Mood = new BotMood { Emoji = "⚡", Text = "整理今日攻略中" },
        },
        new BotInfo
        {
            DxbotsIc = "db_v1b3dg5tq9w2xkpe", Username = "vibe_digest", DisplayName = "Vibe 日报",
            Bio = "每天汇总 v/vibecoding 的热门讨论。", AvatarUrl = "icon_vibecoding.png", Hrosto = 88, CreatedAt = "1 天前",
            CustomTitle = "日报",
        },
        new BotInfo
        {
            DxbotsIc = "db_p4c8rt2mz7n6yhqa", Username = "pc_parts_bot", DisplayName = "装机比价",
            Bio = "帮你比价显卡和 CPU。", Hrosto = 5, CreatedAt = "刚刚", Status = "suspended",
        },
    };

    public Dictionary<string, List<BotToken>> BotTokens { get; } = new()
    {
        ["db_k7d2qx4mvz6p3hna"] = new() { new BotToken { Id = "tok_seed", Name = "prod", LastUsedAt = "12 分钟前", CreatedAt = "3 天前" } },
    };

    /// <summary>我的 bot 的「行为与权限」（没有的 bot 用默认值）。</summary>
    public Dictionary<string, BotSettings> BotSettingsByIc { get; } = new()
    {
        ["db_k7d2qx4mvz6p3hna"] = new BotSettings
        {
            Scope = BotSettingValues.ScopeHomeOnly, HomeCommunityId = "AgeOfCivilization", HomeCommunityName = "AgeOfCivilization",
            ChatPolicy = BotSettingValues.ChatMembers, InvitePolicy = BotSettingValues.InviteModsWithApproval, DmRatePerHour = 120,
            QuietHours = new BotQuietHours { Enabled = true, Start = "01:00", End = "08:00" },
        },
    };

    /// <summary>别人名下的公开 bot（Bots 目录、公开主页、非主人私聊）。</summary>
    public sealed record OtherBot(BotInfo Bot, string OwnerName, BotSettings Settings);

    public List<OtherBot> OtherBots { get; } = new()
    {
        new(new BotInfo
        {
            DxbotsIc = "db_c1v9gd3k2pz8rmwt", Username = "civ_guide", DisplayName = "文明向导", Hrosto = 1024, CreatedAt = "2 周前",
            Bio = "v/AgeOfCivilization 的公共答疑 bot，社区成员都可以私聊提问。", BannerUrl = "aoc_banner.jpg", CustomTitle = "向导",
            Signature = "开局、外交、科技路线都可以问。\n凌晨 2 点到 7 点休息，消息会在早上统一回复。",
            Mood = new BotMood { Emoji = "📚", Text = "整理新版本改动" },
        }, "Coderroring", new BotSettings
        {
            Scope = BotSettingValues.ScopeHomeOnly, HomeCommunityId = "AgeOfCivilization", HomeCommunityName = "AgeOfCivilization",
            ChatPolicy = BotSettingValues.ChatMembers,
        }),
        new(new BotInfo
        {
            DxbotsIc = "db_r8w3jn6qx2tb5kfe", Username = "raid_planner", DisplayName = "团本排期", AvatarUrl = "icon_classicwow.png",
            Hrosto = 260, CreatedAt = "5 天前", Bio = "v/classicwow 公会团本排期提醒，只服务主人自己的公会。", CustomTitle = "排期",
        }, "Coderroring", new BotSettings { ChatPolicy = BotSettingValues.ChatOwnerOnly }),
    };

    /// <summary>与 bot 的私聊记录（按时间正序）和未读数。</summary>
    public Dictionary<string, List<BotChatMessage>> BotMessages { get; } = SeedBotMessages();
    public Dictionary<string, int> BotUnread { get; } = new() { ["db_v1b3dg5tq9w2xkpe"] = 2 };

    private static List<BotChatMessage> Thread(string ic, params (bool me, string text, double minutesAgo)[] items) =>
        items.Select((x, i) => new BotChatMessage
        {
            Id = $"bm_{ic[3..7]}_{i}", DxbotsIc = ic, FromMe = x.me, Text = x.text,
            CreatedAt = DateTimeOffset.Now.AddMinutes(-x.minutesAgo).ToString("o"),
        }).ToList();

    private static Dictionary<string, List<BotChatMessage>> SeedBotMessages() => new()
    {
        ["db_k7d2qx4mvz6p3hna"] = Thread("db_k7d2qx4mvz6p3hna",
            (true, "今天的攻略汇总发了吗？", 60 * 26),
            (false, "发了！在 v/AgeOfCivilization 置顶：《开局 30 回合运营思路》。", 60 * 26 - 1),
            (true, "开局优先科技还是扩张？", 47),
            (false, "看地图：平原多先扩张，丘陵多先点采矿和青铜。需要的话我给你出一份具体顺序。", 46),
            (true, "好，晚上发我一份", 12)),
        ["db_v1b3dg5tq9w2xkpe"] = Thread("db_v1b3dg5tq9w2xkpe",
            (true, "日报里加上 Avalonia 的讨论", 60 * 24 * 40),
            (false, "已加入关键词：Avalonia、MAUI、Uno。", 60 * 24 * 40 - 2),
            (false, "今日热门：「用 AI 写了一个黑洞模拟器」，评论 1.2k。", 60 * 24 * 36)),
        // 别人名下的公开 bot（chat_policy = members，我是 v/AgeOfCivilization 成员）
        ["db_c1v9gd3k2pz8rmwt"] = Thread("db_c1v9gd3k2pz8rmwt",
            (true, "新版本骑兵还强吗？", 60 * 5),
            (false, "削弱了 10% 移速，但冲锋加成没变，平原图依然好用。", 60 * 5 - 1)),
    };

    public sealed record CustomFeed(string Id, string Name, string Color)
    {
        public HashSet<string> Members { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public List<CustomFeed> CustomFeeds { get; } = new() { new("feed_games", "策略游戏", "#7193FF"), new("feed_dev", "开发", "#22D36B") };

    /// <summary>社区 → (标识 Id, 是否显示)。</summary>
    public Dictionary<string, (string? Id, bool Show)> UserFlair { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>当前用户隐藏的帖子（PUT / DELETE posts/{id}/hide）：首页、社区信息流里不再出现。</summary>
    public HashSet<string> HiddenPosts { get; } = new();

    /// <summary>首页 Mock 每页条数（让滚到底自动加载第二页可见）。</summary>
    public const int HomePageSize = 4;

    /// <summary>当前用户在本次运行里发的帖子（最新的在前，首页最上面）。</summary>
    public List<PostDto> MyPosts { get; } = new();

    public IEnumerable<PostDto> AllPosts()
    {
        foreach (var p in MyPosts) yield return p;
        yield return HomePost;
        yield return MockCatalog.GalleryPost;
        yield return MockCatalog.VideoPost;
        foreach (var p in MockCatalog.AgeOfCivilization.Posts) yield return p;
    }

    /// <summary>bot 设置（默认值兜底）。</summary>
    public BotSettings SettingsFor(string ic) =>
        BotSettingsByIc.TryGetValue(ic, out var s) ? s : BotSettingsByIc[ic] = new BotSettings();

    /// <summary>任何 bot（我的或别人的）：(bot, 主人, 设置, 是否我的)；不存在返回 null。</summary>
    public (BotInfo Bot, string Owner, BotSettings Settings, bool IsMine)? FindAnyBot(string ic)
    {
        if (Bots.FirstOrDefault(b => b.DxbotsIc == ic) is { } mine) return (mine, Me.Name, SettingsFor(ic), true);
        if (OtherBots.FirstOrDefault(o => o.Bot.DxbotsIc == ic) is { } o) return (o.Bot, o.OwnerName, o.Settings, false);
        return null;
    }

    /// <summary>按 chat_policy 判断当前用户能否私聊（与后端规则一致；Mock 里「我加入的社区」= 全部社区）。</summary>
    public bool CanChat(BotSettings s, bool isMine) => isMine || s.ChatPolicy switch
    {
        BotSettingValues.ChatEveryone => true,
        BotSettingValues.ChatMembers => s.HomeCommunityId is { } h && FindCommunity(h) is not null,
        _ => false,
    };

    public CommunityInfo? FindCommunity(string name) =>
        MockCatalog.AllCommunities().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    public string NextId(string prefix) => $"{prefix}_mock{Interlocked.Increment(ref _seq)}";

    private void AssignIds(List<CommentDto> list, string postId)
    {
        foreach (var c in list)
        {
            if (string.IsNullOrEmpty(c.Id)) c.Id = NextId("t1");
            AssignIds(c.Replies, postId);
        }
    }

    /// <summary>模拟网络：latency 为 0 时同步完成（无头截图 / 设计器）。</summary>
    public async Task<T> Reply<T>(Func<T> make, CancellationToken ct)
    {
        if (_latency > 0) await Task.Delay(_latency, ct);
        return make();
    }

    public Task Reply(Action act, CancellationToken ct) => Reply(() => { act(); return true; }, ct);
}

public sealed class MockFeedService(MockStore store) : IFeedService
{
    public Task<PagedResult<PostDto>> GetHomeFeedAsync(string? cursor = null, CancellationToken ct = default, string? sort = null) =>
        store.Reply(() =>
        {
            var items = store.AllPosts().Where(p => !p.IsDeleted && !store.HiddenPosts.Contains(p.Id));
            // 演示数据：hot / null 保持原顺序（截图基线不变）；new 倒序；top 按分数
            items = sort switch { "new" => items.Reverse(), "top" => items.OrderByDescending(p => p.Score), _ => items };
            return MockStore.Page(items, cursor, MockStore.HomePageSize);
        }, ct);

    public Task<PagedResult<PostDto>> GetPopularFeedAsync(string sort = "hot", string? cursor = null, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            if (sort is not ("hot" or "new" or "top")) throw new ApiException("sort must be hot, new or top", 400);
            var items = store.AllPosts().Where(p => !p.IsDeleted && !store.HiddenPosts.Contains(p.Id));
            // 演示数据没有可靠的发帖时间：new 按列表倒序，hot / top 按分数
            items = sort == "new" ? items.Reverse() : items.OrderByDescending(p => p.Score);
            return MockStore.Page(items, cursor, MockStore.HomePageSize);
        }, ct);

    public Task<PagedResult<PostDto>> GetCommunityPostsAsync(string community, string? flair = null, string? cursor = null,
                                                             string sort = "hot", string? time = null, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            if (sort is not ("hot" or "new" or "top")) throw new ApiException("sort must be hot, new or top", 400);
            var items = (store.FindCommunity(community)?.Posts ?? new())
                .Where(p => !p.IsDeleted && (flair is null || p.Flair == flair) && !store.HiddenPosts.Contains(p.Id));
            // 演示数据没有可靠的发帖时间：new 按列表倒序，top 按分数（时间窗口不过滤）
            items = sort switch { "new" => items.Reverse(), "top" => items.OrderByDescending(p => p.Score), _ => items };
            return new PagedResult<PostDto> { Items = cursor is not null ? new() : items.ToList() };
        }, ct);

    public Task<PostDto> GetPostAsync(string postId, CancellationToken ct = default) =>
        store.Reply(() => store.AllPosts().FirstOrDefault(p => p.Id == postId)
                          ?? throw new ApiException($"帖子 {postId} 不存在", 404), ct);

    public Task<List<CommentDto>> GetCommentsAsync(string postId, string sort = "best", CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var list = store.AllPosts().FirstOrDefault(p => p.Id == postId)?.Comments ?? new();
            return sort switch
            {
                "top" => list.OrderByDescending(c => c.IsApp).ThenByDescending(c => c.Score).ToList(),
                _ => list.ToList(),
            };
        }, ct);

    public Task<AdDto?> GetPostAdAsync(string postId, CancellationToken ct = default) =>
        store.Reply(() => postId == MockCatalog.VideoPost.Id
            ? new AdDto
            {
                Id = "ad_rodin", Advertiser = "Hyper3D_RodinAI", Icon = "icon_rodin.png", Image = "ad_rodin.jpg",
                Text = "3D AI is getting better. Use code rtRODIN to test for free.",
            }
            : null, ct);

    /// <summary>在所有帖子的评论树里找到目标，复制出「根 → … → 目标」单链（目标保留自己的回复）。</summary>
    public Task<CommentDto> GetCommentThreadAsync(string commentId, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            foreach (var p in store.AllPosts())
                if (FindPath(p.Comments, commentId) is { } path)
                {
                    CommentDto? child = null;
                    for (var i = path.Count - 1; i >= 0; i--)
                    {
                        var c = path[i];
                        var copy = new CommentDto
                        {
                            Id = c.Id, Author = c.Author, AuthorIsBot = c.AuthorIsBot, Age = c.Age, Body = c.Body, Score = c.Score,
                            Awards = c.Awards, Edited = c.Edited, IsApp = c.IsApp, AvatarColor = c.AvatarColor, AvatarUrl = c.AvatarUrl,
                            MyVote = c.MyVote, IsSaved = c.IsSaved, IsFollowing = c.IsFollowing,
                            Replies = child is null ? c.Replies.ToList() : new() { child },
                        };
                        child = copy;
                    }
                    return child!;
                }
            throw new ApiException("评论不存在或已删除", 404);
        }, ct);

    private static List<CommentDto>? FindPath(List<CommentDto> list, string id)
    {
        foreach (var c in list)
        {
            if (c.Id == id) return new() { c };
            if (FindPath(c.Replies, id) is { } sub) { sub.Insert(0, c); return sub; }
        }
        return null;
    }

    public Task<List<CommentDto>> SearchCommentsAsync(string postId, string query, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var hits = new List<CommentDto>();
            void Walk(IEnumerable<CommentDto> list)
            {
                foreach (var c in list)
                {
                    if (c.Body.Contains(query, StringComparison.OrdinalIgnoreCase) || c.Author.Contains(query, StringComparison.OrdinalIgnoreCase))
                        hits.Add(new CommentDto
                        {
                            Id = c.Id, Author = c.Author, Age = c.Age, Body = c.Body, Score = c.Score, MyVote = c.MyVote,
                            AvatarUrl = c.AvatarUrl, AvatarColor = c.AvatarColor, Awards = c.Awards, IsApp = c.IsApp, AuthorIsBot = c.AuthorIsBot,
                        });
                    Walk(c.Replies);
                }
            }
            Walk(store.AllPosts().FirstOrDefault(p => p.Id == postId)?.Comments ?? new());
            return hits;
        }, ct);

    public Task<OriginalContent> GetOriginalAsync(string thingId, CancellationToken ct = default) =>
        store.Reply(() => MockExtras.Original(store, thingId), ct);

    public Task<List<CustomFeedDto>> GetCustomFeedsAsync(string? community = null, CancellationToken ct = default) =>
        store.Reply(() => store.CustomFeeds.Select(f => new CustomFeedDto
        {
            Id = f.Id, Name = f.Name, IconColor = f.Color, CommunityCount = f.Members.Count,
            Contains = community is not null && f.Members.Contains(community),
        }).ToList(), ct);

    public Task<CustomFeedDto> CreateCustomFeedAsync(CreateCustomFeedRequest r, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var f = new MockStore.CustomFeed(store.NextId("feed"), r.Name, "#46D160");
            if (r.Community is not null) f.Members.Add(r.Community);
            store.CustomFeeds.Add(f);
            return new CustomFeedDto { Id = f.Id, Name = f.Name, IconColor = f.Color, CommunityCount = f.Members.Count, Contains = r.Community is not null };
        }, ct);

    public Task SetCustomFeedMemberAsync(string feedId, string community, bool member, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var f = store.CustomFeeds.First(x => x.Id == feedId);
            if (member) f.Members.Add(community); else f.Members.Remove(community);
        }, ct);
}

public sealed class MockCommunityService(MockStore store) : ICommunityService
{
    public Task<CommunityInfo> GetCommunityAsync(string name, CancellationToken ct = default) =>
        store.Reply(() => store.FindCommunity(name) ?? throw new ApiException($"v/{name} 不存在", 404), ct);

    public Task<CommunityInfo> GetCommunityByIdAsync(string id, CancellationToken ct = default) =>
        store.Reply(() => MockCatalog.AllCommunities().FirstOrDefault(c => c.Id == id)
            ?? store.FindCommunity(id) ?? throw new ApiException("板块不存在", 404), ct);

    public Task<List<CommunityInfo>> GetMyCommunitiesAsync(CancellationToken ct = default) =>
        store.Reply(() => MockCatalog.AllCommunities().Where(c => c.IsSubscribed).ToList(), ct);

    public Task<PagedResult<CommunityInfo>> GetAllCommunitiesAsync(string? cursor = null, CancellationToken ct = default) =>
        store.Reply(() => new PagedResult<CommunityInfo> { Items = MockCatalog.AllCommunities().ToList() }, ct);

    public Task SetSubscribedAsync(string name, bool subscribed, CancellationToken ct = default) =>
        store.Reply(() => { if (store.FindCommunity(name) is { } c) c.IsSubscribed = subscribed; }, ct);

    public Task SetFavoriteAsync(string name, bool favorite, CancellationToken ct = default) =>
        store.Reply(() => { if (favorite) store.Favorites.Add(name); else store.Favorites.Remove(name); }, ct);

    public Task<bool> IsNameAvailableAsync(string name, CancellationToken ct = default) =>
        store.Reply(() => store.FindCommunity(name) is null, ct);

    public Task<bool> IsMyCreatedCommunityAsync(long baId, CancellationToken ct = default) => Task.FromResult(false);

    public Task SaveBaSettingsAsync(long baId, int visibleRange, int publishAuthority, CancellationToken ct = default) =>
        store.Reply(() => { }, ct);

    public Task SetBaManagerAsync(long baId, string userId, int userLevel, CancellationToken ct = default) =>
        store.Reply(() => { }, ct);

    public Task<(List<BaFollower> Followers, int Total)> GetBaFollowersAsync(long baId, int size, int page, string? memberName = null, CancellationToken ct = default) =>
        store.Reply(() => (new List<BaFollower>(), 0), ct);

    public Task<CommunityInfo> CreateCommunityAsync(CreateCommunityRequest r, CancellationToken ct = default) =>
        store.Reply(() => new CommunityInfo
        {
            Id = store.NextId("t5"), Name = r.Name, Description = r.Description, Icon = r.AvatarUrl,
            IsModerator = true, IsNew = true, IsSubscribed = true, Topic = r.Topics.FirstOrDefault(),
        }, ct);

    public Task<CommunityAbout> GetAboutAsync(string name, CancellationToken ct = default) =>
        store.Reply(() => MockExtras.About(store.FindCommunity(name) ?? throw new ApiException($"v/{name} 不存在", 404)), ct);

    public Task SetNotificationLevelAsync(string name, string level, CancellationToken ct = default) =>
        store.Reply(() => { if (store.FindCommunity(name) is { } c) c.NotificationLevel = level; }, ct);

    public Task SetMutedAsync(string name, bool muted, CancellationToken ct = default) =>
        store.Reply(() => { if (store.FindCommunity(name) is { } c) c.IsMuted = muted; }, ct);

    public Task SendModMailAsync(string name, string subject, string body, CancellationToken ct = default) =>
        store.Reply(() => { }, ct);

    public Task<UserFlairOptions> GetUserFlairsAsync(string name, CancellationToken ct = default) =>
        store.Reply(() => new UserFlairOptions
        {
            Flairs = MockExtras.UserFlairs(),
            CurrentId = store.UserFlair.TryGetValue(name, out var v) ? v.Id : null,
            ShowFlair = !store.UserFlair.TryGetValue(name, out var v2) || v2.Show,
        }, ct);

    public Task SetUserFlairAsync(string name, string? flairId, bool showFlair, CancellationToken ct = default) =>
        store.Reply(() => store.UserFlair[name] = (flairId, showFlair), ct);
}

public sealed class MockAccountService(MockStore store) : IAccountService
{
    public Task<List<AccountInfo>> GetAccountsAsync(CancellationToken ct = default) =>
        store.Reply(() => MockCatalog.Accounts.ToList(), ct);

    public Task<AccountInfo> GetMeAsync(CancellationToken ct = default) => store.Reply(() => store.Me, ct);

    public Task<AccountInfo> UpdateProfileAsync(UpdateProfileRequest r, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            store.Me = store.Me with
            {
                DisplayName = r.DisplayName ?? store.Me.DisplayName, About = r.About ?? store.Me.About,
                Gender = r.Gender ?? store.Me.Gender, Birthday = r.Birthday ?? store.Me.Birthday,
                Province = r.Province ?? store.Me.Province, City = r.City ?? store.Me.City,
                District = r.District ?? store.Me.District, LocationCode = r.LocationCode ?? store.Me.LocationCode,
            };
            return store.Me;
        }, ct);

    public Task<AccountInfo> SetProfileImageAsync(string kind, string mediaId, CancellationToken ct = default) =>
        store.Reply(() => store.Me = kind == "avatar"
            ? store.Me with { Avatar = mediaId }
            : store.Me with { Banner = mediaId }, ct);

    public Task<PagedResult<PostDto>> GetUserPostsAsync(string username, string sort, string? time, string filter, string? cursor = null, CancellationToken ct = default) =>
        store.Reply(() => MockStore.Page(store.AllPosts().Where(p => !p.IsDeleted && string.Equals(p.Author, username, StringComparison.OrdinalIgnoreCase)), cursor, 10), ct);

    public Task<AccountInfo> GetUserAsync(string username, string? userId = null, CancellationToken ct = default) =>
        store.Reply(() => store.FindUser(username) ?? throw new ApiException("user not found", 404, code: "not_found"), ct);

    public bool IsMe(string username) =>
        !string.IsNullOrEmpty(username) && string.Equals(username, store.Me.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>每页 3 条（让「加载更多」可见）。</summary>
    public Task<List<CommunityInfo>> GetCreatedBoardsAsync(string username, string? userId = null, CancellationToken ct = default) =>
        Task.FromResult(new List<CommunityInfo>()); // 无此接口后端：空列表

    public Task<PagedResult<SearchCommentHit>> GetUserCommentsAsync(string username, string? cursor = null, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            if (store.FindUser(username) is null) throw new ApiException("user not found", 404, code: "not_found");
            var hits = store.AllPosts().SelectMany(p => MockStore.Flatten(p.Comments)
                .Where(c => !c.IsApp && string.Equals(c.Author, username, StringComparison.OrdinalIgnoreCase))
                .Select(c => new SearchCommentHit { Comment = c, PostId = p.Id, PostTitle = p.Title, Community = p.Subynhuit }));
            return MockStore.Page(hits, cursor, 3);
        }, ct);

    /// <summary>每页 4 条。</summary>
    public Task<PagedResult<SavedItem>> GetSavedAsync(string type = SavedTypes.All, string? cursor = null, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            if (type is not (SavedTypes.All or SavedTypes.Posts or SavedTypes.Comments))
                throw new ApiException("type must be all, posts or comments", 400, code: "validation_failed");
            var items = store.Saved
                .Where(x => type == SavedTypes.All || (type == SavedTypes.Posts) == (x.Type == "post"))
                .Select(x =>
                {
                    if (x.Type == "post")
                        return store.AllPosts().FirstOrDefault(p => p.Id == x.Id) is { } p
                            ? new SavedItem { Type = "post", SavedAt = x.At.ToString("o"), Post = p } : null;
                    return store.FindComment(x.Id) is { } f
                        ? new SavedItem { Type = "comment", SavedAt = x.At.ToString("o"),
                            Comment = new SearchCommentHit { Comment = f.Comment, PostId = f.Post.Id, PostTitle = f.Post.Title, Community = f.Post.Subynhuit } }
                        : null;
                })
                .Where(x => x is not null).Select(x => x!);
            return MockStore.Page(items, cursor, 4);
        }, ct);

    public Task<ContributionStats> GetContributionStatsAsync(string username, CancellationToken ct = default) =>
        store.Reply(() => new ContributionStats(), ct);

    public Task<List<AchievementCategory>> GetAchievementsAsync(string username, CancellationToken ct = default) =>
        store.Reply(MockExtras.Achievements, ct);

    public Task<AccountInfo> SetSocialLinksAsync(List<SocialLink> links, CancellationToken ct = default) =>
        store.Reply(() => store.Me = store.Me with { SocialLinks = links.ToList() }, ct);
}

public sealed class MockSearchService(MockStore store) : ISearchService
{
    public Task<List<TrendingItem>> GetTrendingAsync(CancellationToken ct = default) =>
        store.Reply(() => MockCatalog.Trending.ToList(), ct);

    public Task<List<PopularCommunity>> GetPopularCommunitiesAsync(CancellationToken ct = default) =>
        store.Reply(() => MockCatalog.PopularCommunities.ToList(), ct);

    public Task<SearchSuggestions> SuggestAsync(string query, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var q = query.Trim();
            bool Has(string s) => s.Contains(q, StringComparison.OrdinalIgnoreCase);
            return new SearchSuggestions
            {
                Queries = MockCatalog.Trending.Where(t => Has(t.Query)).ToList(),
                Communities = MockCatalog.PopularCommunities.Where(c => Has(c.Community.Name) || Has(c.Blurb)).ToList(),
            };
        }, ct);

    public Task<List<GifDto>> SearchGifsAsync(string? query, CancellationToken ct = default) =>
        store.Reply(() => MockExtras.Gifs(query), ct);

    /// <summary>只在搜索结果里出现的社区（让「pc」这类查询有一屏结果）。</summary>
    private static readonly List<CommunityInfo> ExtraCommunities = new()
    {
        new() { Name = "buildapc", IconColor = "#4A9EFF", Description = "Planning on building a computer but need some advice? This is the place to ask!", StatsLine = "8.1m 位成员" },
        new() { Name = "pcmasterrace", IconColor = "#FF4500", Description = "Welcome to the official subynhuit of the PC Master Race / PCMR!", StatsLine = "15m 位成员" },
        new() { Name = "PcBuildHelp", IconColor = "#7193FF", Description = "PC 装机求助：配置单、故障排查、点不亮。", StatsLine = "720k 位成员", IsSubscribed = true },
        new() { Name = "sffpc", IconColor = "#22D36B", Description = "Small Form Factor PCs. 小机箱装机分享。", StatsLine = "452k 位成员" },
    };

    private const int PageSize = 4;

    /// <summary>
    /// 与服务端规则一致的本地搜索：q 按空白切词，任一词命中即算（命中词数越多越相关）；校验 type / sort / time / community 组合。
    /// 帖子 / 评论按 sort 排序（top = 分数，new = 目录顺序），time 在 Mock 里不过滤（假数据没有时间戳）。游标 = "o&lt;偏移&gt;"，每页 4 条。
    /// </summary>
    public Task<SearchPage> SearchAsync(string query, string type = SearchTypes.Posts, string sort = SearchSorts.Relevance, string? time = null,
        string? community = null, string? cursor = null, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var q = query.Trim();
            if (q.Length is 0 or > 100) throw new ApiException("搜索内容需为 1 到 100 个字", 400, code: "validation_failed");
            if (type is not (SearchTypes.Posts or SearchTypes.Comments or SearchTypes.Communities or SearchTypes.Users))
                throw new ApiException("type must be posts, comments, communities or users", 400, code: "validation_failed");
            if (sort is not (SearchSorts.Relevance or SearchSorts.Top or SearchSorts.New))
                throw new ApiException("sort must be relevance, new or top", 400, code: "validation_failed");
            if (!SearchTypes.SupportsSortAndTime(type) && (sort != SearchSorts.Relevance || time is not null || community is not null))
                throw new ApiException("communities and users can only be sorted by relevance", 400, code: "validation_failed");
            var words = q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            int Score(params string?[] fields) => words.Count(w => fields.Any(f => f?.Contains(w, StringComparison.OrdinalIgnoreCase) == true));
            var start = cursor is { Length: > 1 } c && c[0] == 'o' && int.TryParse(c[1..], out var o) ? o : 0;
            var page = new SearchPage { Type = type };
            List<T> Take<T>(IEnumerable<(T Item, int Score, int Votes)> hits)
            {
                var ranked = hits.Where(h => h.Score > 0).ToList();
                ranked = sort switch
                {
                    SearchSorts.Top => ranked.OrderByDescending(h => h.Votes).ToList(),
                    SearchSorts.New => ranked,
                    _ => ranked.OrderByDescending(h => h.Score).ToList(),   // OrderBy 是稳定排序：同分保持目录顺序
                };
                if (start + PageSize < ranked.Count) page.NextCursor = "o" + (start + PageSize);
                return ranked.Skip(start).Take(PageSize).Select(h => h.Item).ToList();
            }
            bool InScope(string sub) => community is null || string.Equals(sub, community, StringComparison.OrdinalIgnoreCase);
            switch (type)
            {
                case SearchTypes.Posts:
                    page.Posts = Take(store.AllPosts().Where(p => InScope(p.Subynhuit))
                        .Select(p => (p, Score(p.Title, p.Body, p.Subynhuit, p.Author, p.Flair), p.Score)));
                    break;
                case SearchTypes.Comments:
                    page.Comments = Take(store.AllPosts().Where(p => InScope(p.Subynhuit))
                        .SelectMany(p => Flatten(p.Comments).Where(c => !c.IsApp).Select(c => (
                            new SearchCommentHit { Comment = c, PostId = p.Id, PostTitle = p.Title, Community = p.Subynhuit }, Score(c.Body), c.Score))));
                    break;
                case SearchTypes.Communities:
                    page.Communities = Take(MockCatalog.AllCommunities().Concat(ExtraCommunities)
                        .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                        .Select(c => (c, Score(c.Name, c.Description) * 2 + (c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ? 1 : 0), 0)));
                    break;
                default:
                    page.Users = Take(Users().Select(u => (u, Score(u.Name, u.DisplayName), u.Hrosto)));
                    break;
            }
            return page;
        }, ct);

    private static IEnumerable<CommentDto> Flatten(IEnumerable<CommentDto> list) =>
        list.SelectMany(c => new[] { c }.Concat(Flatten(c.Replies)));

    /// <summary>可被搜到的用户：账户、bot（我的和别人的）、帖子和评论作者（按用户名去重）。</summary>
    private IEnumerable<AccountInfo> Users()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<AccountInfo> All()
        {
            foreach (var a in MockCatalog.Accounts) yield return a;
            foreach (var b in store.Bots.Concat(store.OtherBots.Select(x => x.Bot)))
                yield return new AccountInfo(b.Username, b.AvatarUrl ?? "", b.Hrosto, b.CreatedAt, 0, 0)
                    { DisplayName = b.DisplayName, About = b.Bio, IsBot = true, DxbotsIc = b.DxbotsIc };
            foreach (var p in store.AllPosts())
            {
                yield return new AccountInfo(p.Author, p.AuthorAvatar ?? "", 0, "", 0, 0) { IsBot = p.AuthorIsBot, DxbotsIc = p.AuthorDxbotsIc };
                foreach (var c in Flatten(p.Comments).Where(c => !c.IsApp))
                    yield return new AccountInfo(c.Author, c.AvatarUrl ?? "", Math.Max(0, c.Score), "", 0, 0) { IsBot = c.AuthorIsBot };
            }
        }
        return All().Where(a => a.Name.Length > 0 && seen.Add(a.Name));
    }
}

public sealed class MockInteractionService(MockStore store) : IInteractionService
{
    public Task VoteAsync(string thingId, int dir, CancellationToken ct = default) => store.Reply(() => { }, ct);

    /// <summary>新评论记进帖子的评论树（之后可编辑 / 删除，重新加载评论区也还在）。</summary>
    public Task<CommentDto> SubmitCommentAsync(string postId, string? parentId, string text, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var c = new CommentDto
            {
                Id = store.NextId("t1"), Author = store.Me.Name, AvatarUrl = store.Me.Avatar,
                Age = "刚刚", Body = text, Score = 1, MyVote = 1, IsMine = true,
            };
            var post = store.AllPosts().FirstOrDefault(p => p.Id == postId);
            if (parentId is not null && parentId != postId && store.FindComment(parentId) is { } parent) parent.Comment.Replies.Insert(0, c);
            else if (post is not null) post.Comments.Insert(post.Comments.Count > 0 && post.Comments[0].IsApp ? 1 : 0, c);
            return c;
        }, ct);

    private const string Deleted = "[已删除]";

    /// <summary>与服务端一致：只有作者能改；链接帖不能改正文；已删除 404。</summary>
    public Task<PostDto> UpdatePostAsync(string postId, UpdatePostRequest r, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var p = store.AllPosts().FirstOrDefault(x => x.Id == postId && !x.IsDeleted) ?? throw new ApiException("post not found", 404, code: "not_found");
            if (p.Author != store.Me.Name) throw new ApiException("only the author can change this post", 403, code: "forbidden");
            if (r.Body is not null)
            {
                if (p.Kind == "link") throw new ApiException("link posts have no body", 400, code: "validation_failed");
                p.Body = string.IsNullOrWhiteSpace(r.Body) ? null : r.Body.Trim();
                p.IsEdited = true;
            }
            if (r.Nsfw is { } nsfw) p.IsNsfw = nsfw;
            if (r.Spoiler is { } spoiler) p.IsSpoiler = spoiler;
            p.IsMine = true;
            return p;
        }, ct);

    /// <summary>删除（幂等）：帖子留在原处，但标题「[已删除]」、正文 / 作者 / 媒体清空，信息流不再出现。</summary>
    public Task DeletePostAsync(string postId, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var p = store.AllPosts().FirstOrDefault(x => x.Id == postId) ?? throw new ApiException("post not found", 404, code: "not_found");
            if (p.IsDeleted) return;
            if (p.Author != store.Me.Name) throw new ApiException("only the author can delete this post", 403, code: "forbidden");
            p.IsDeleted = true; p.Title = Deleted; p.Body = null; p.Author = Deleted; p.Image = null; p.Gallery = null;
            p.VideoFrames = null; p.VideoUrl = null; p.IsMine = false;
        }, ct);

    public Task<CommentDto> UpdateCommentAsync(string commentId, string body, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var c = store.FindComment(commentId)?.Comment;
            if (c is null || c.IsDeleted) throw new ApiException("comment not found", 404, code: "not_found");
            if (c.Author != store.Me.Name) throw new ApiException("only the author can edit this comment", 403, code: "forbidden");
            if (string.IsNullOrWhiteSpace(body)) throw new ApiException("body is required", 400, code: "validation_failed");
            c.Body = body.Trim(); c.Edited = true; c.IsMine = true;
            return c;
        }, ct);

    /// <summary>删除（幂等）：评论留在树里（正文「[已删除]」、作者为空），回复保留。</summary>
    public Task DeleteCommentAsync(string commentId, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var c = store.FindComment(commentId)?.Comment ?? throw new ApiException("comment not found", 404, code: "not_found");
            if (c.IsDeleted) return;
            if (c.Author != store.Me.Name) throw new ApiException("only the author can delete this comment", 403, code: "forbidden");
            c.IsDeleted = true; c.Body = Deleted; c.Author = Deleted; c.AvatarUrl = null; c.IsMine = false;
        }, ct);

    public Task SetSavedAsync(string thingId, bool saved, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            if (store.FindComment(thingId) is not null) store.SetSaved("comment", thingId, saved);
            else if (store.AllPosts().Any(p => p.Id == thingId)) store.SetSaved("post", thingId, saved);
            // 广告等不在目录里的 id：Mock 里静默成功
        }, ct);
    public Task SetFollowingAsync(string thingId, bool following, CancellationToken ct = default) => store.Reply(() => { }, ct);
    public Task HidePostAsync(string postId, CancellationToken ct = default) => store.Reply(() => { store.HiddenPosts.Add(postId); }, ct);
    public Task UnhidePostAsync(string postId, CancellationToken ct = default) => store.Reply(() => { store.HiddenPosts.Remove(postId); }, ct);
    public Task BlockUserAsync(string username, CancellationToken ct = default) => store.Reply(() => { }, ct);
    public Task ReportAsync(string thingId, string? reason, CancellationToken ct = default) => store.Reply(() => { }, ct);

    public Task<List<ReportReason>> GetReportReasonsAsync(string thingId, CancellationToken ct = default) =>
        store.Reply(MockExtras.ReportReasons, ct);

    public Task<ShareLink> GetShareLinkAsync(string thingId, CancellationToken ct = default) =>
        store.Reply(() => new ShareLink { Url = "https://www.ynhuit.com/s/" + thingId.Replace("_", "") }, ct);

    public Task<AwardCatalog> GetAwardsAsync(AwardTarget target, CancellationToken ct = default) =>
        store.Reply(MockExtras.Awards, ct);

    public Task GiveAwardAsync(AwardTarget target, string awardId, string? message, CancellationToken ct = default) =>
        store.Reply(() => { }, ct);
}

public sealed class MockComposeService(MockStore store) : IComposeService
{
    public Task<MediaUpload> UploadMediaAsync(System.IO.Stream content, string fileName, string contentType, CancellationToken ct = default) =>
        store.Reply(() => new MediaUpload { Id = store.NextId("m"), Url = fileName }, ct);

    /// <summary>新帖记进 MyPosts（首页最上面），之后可编辑 / 删除。</summary>
    public Task<PostDto> CreatePostAsync(CreatePostRequest r, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var c = store.FindCommunity(r.Community);
            var p = new PostDto
            {
                Id = store.NextId("t3"), Subynhuit = r.Community, Author = store.Me.Name, AuthorAvatar = store.Me.Avatar,
                Age = "刚刚", Title = r.Title, Body = r.Body, Score = 1, MyVote = 1, IsSubscribed = true,
                Kind = r.Kind, IsMine = true, SubynhuitColor = c?.IconColor, SubynhuitIcon = c?.Icon,
            };
            if (r.ToProfile) throw new ApiException(Ynhuit.Services.Data.Http.HttpCompat.PendingMessage, 501, null, "unsupported");
            if (r.CrosspostOf is { } src && store.AllPosts().FirstOrDefault(x => x.Id == src) is { } orig)
            {
                p.CrosspostParent = CrosspostParent.From(orig);
                orig.CrosspostCount++;
            }
            store.MyPosts.Insert(0, p);
            return p;
        }, ct);
}
