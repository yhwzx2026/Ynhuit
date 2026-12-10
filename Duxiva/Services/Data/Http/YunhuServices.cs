// 云湖版服务实现（Ynhuit 第一刀：登录 + 信息流；第二刀：扩大覆盖——搜索、已收藏、查用户、拉黑、删评论、改资料、置顶/删帖版务，
// 并修了第一刀的三个错误路径 ba-list / create-ba / ba-info）。
// 排序说明：云湖只有一个推荐信息流（post-list-recommend），没有 hot / new / top 之分，
// 排序说明：云湖只有一个推荐信息流（post-list-recommend），没有 hot / new / top 之分，
// 所以 GetHomeFeedAsync / GetPopularFeedAsync 不论传什么 sort 都走推荐接口；
// 社区内帖子也一样（post-list 没有 sort 参数）。等小服务器建好 Hot 排序再分流。
// “暂未开放”的统一做法：抛 ApiException(501, "unsupported", Loc "common.pending")，
// 界面直接显示“暂未开放”，和 HttpCompat.Pending 的处理一致。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Duxiva.Models;
using Duxiva.Services.Auth;
using Duxiva.Services.Data;

namespace Duxiva.Services.Data.Http;

internal static class YunhuPending
{
    public static ApiException Throw() => new(HttpCompat.PendingMessage, 501, null, "unsupported");

    public static long ParseId(string id)
    {
        if (long.TryParse(id, out var n) && n > 0) return n;
        throw new ApiException("内容不存在", 404, null, "not_found");
    }
}

public sealed class YunhuFeedService : IFeedService
{
    private readonly YunhuApiClient _client;
    public YunhuFeedService(YunhuApiClient client) => _client = client;

    public async Task<PagedResult<PostDto>> GetHomeFeedAsync(string? cursor = null, CancellationToken ct = default, string? sort = null)
    {
        var page = YunhuMappers.PageFromCursor(cursor);
        await _client.EnsureBaCacheAsync(ct).ConfigureAwait(false);
        var resp = await _client.PostListRecommendAsync(YunhuMappers.PageSize, page, ct).ConfigureAwait(false);
        var items = YunhuMappers.ArrayFrom(resp, "posts").Select(o => YunhuMappers.ToPost(o, _client)).ToList();
        return new PagedResult<PostDto> { Items = items, NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, items.Count) };
    }

    public async Task<PagedResult<PostDto>> GetPopularFeedAsync(string sort = "hot", string? cursor = null, CancellationToken ct = default) =>
        await GetHomeFeedAsync(cursor, ct, sort).ConfigureAwait(false);

    public async Task<PagedResult<PostDto>> GetCommunityPostsAsync(string community, string? flair = null, string? cursor = null,
        string sort = "hot", string? time = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(flair)) throw YunhuPending.Throw();   // 云湖没有 flair 过滤
        var page = YunhuMappers.PageFromCursor(cursor);
        var baId = await _client.ResolveBaIdAsync(community, ct).ConfigureAwait(false);
        var resp = await _client.PostListAsync(baId, YunhuMappers.PageSize, page, typ: 1, ct).ConfigureAwait(false);
        var items = YunhuMappers.ArrayFrom(resp, "posts").Select(o => YunhuMappers.ToPost(o, _client)).ToList();
        return new PagedResult<PostDto> { Items = items, NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, items.Count) };
    }

    public async Task<PostDto> GetPostAsync(string postId, CancellationToken ct = default)
    {
        var id = YunhuPending.ParseId(postId);
        var resp = await _client.PostDetailAsync(id, ct).ConfigureAwait(false);
        var obj = YunhuMappers.PostObjectFrom(resp) ?? throw new ApiException("帖子不存在", 404, null, "not_found");
        return YunhuMappers.ToPost(obj, _client);
    }

    public async Task<List<CommentDto>> GetCommentsAsync(string postId, string sort = "best", CancellationToken ct = default)
    {
        var id = YunhuPending.ParseId(postId);
        var resp = await _client.CommentListAsync(id, YunhuMappers.PageSize, 1, ct).ConfigureAwait(false);
        return YunhuMappers.ArrayFrom(resp, "comments").Select(o => YunhuMappers.ToComment(o, _client)).ToList();
    }

    public Task<AdDto?> GetPostAdAsync(string postId, CancellationToken ct = default) =>
        Task.FromResult<AdDto?>(null);   // 启动时不接广告

    /// <summary>帖子详情顶栏「搜索评论」：云湖没有评论搜索接口，这里对刚拉到的第一页评论做本地过滤。</summary>
    public async Task<List<CommentDto>> SearchCommentsAsync(string postId, string query, CancellationToken ct = default)
    {
        var all = await GetCommentsAsync(postId, ct: ct).ConfigureAwait(false);
        return all.Where(c => c.Body.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public Task<CommentDto> GetCommentThreadAsync(string commentId, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<OriginalContent> GetOriginalAsync(string thingId, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<List<CustomFeedDto>> GetCustomFeedsAsync(string? community = null, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<CustomFeedDto> CreateCustomFeedAsync(CreateCustomFeedRequest request, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task SetCustomFeedMemberAsync(string feedId, string community, bool member, CancellationToken ct = default) => throw YunhuPending.Throw();
}

public sealed class YunhuCommunityService : ICommunityService
{
    private readonly YunhuApiClient _client;
    public YunhuCommunityService(YunhuApiClient client) => _client = client;

    public async Task<CommunityInfo> GetCommunityAsync(string name, CancellationToken ct = default)
    {
        var baId = await _client.ResolveBaIdAsync(name, ct).ConfigureAwait(false);
        var resp = await _client.BaInfoAsync(baId, ct).ConfigureAwait(false);
        var obj = YunhuMappers.BaObjectFrom(resp) ?? throw new ApiException("分区不存在", 404, null, "not_found");
        return YunhuMappers.ToCommunity(obj);
    }

    public async Task<List<CommunityInfo>> GetMyCommunitiesAsync(CancellationToken ct = default)
    {
        var resp = await _client.BaListAsync(1, 100, 1, ct).ConfigureAwait(false);
        var list = YunhuMappers.ArrayFrom(resp, "ba").Select(YunhuMappers.ToCommunity).ToList();
        foreach (var c in list) c.IsSubscribed = true;   // typ=1 就是已关注列表
        return list;
    }

    public async Task SetSubscribedAsync(string name, bool subscribed, CancellationToken ct = default)
    {
        var baId = await _client.ResolveBaIdAsync(name, ct).ConfigureAwait(false);
        // followSource：第一刀传的是 1，文档示例和 Murexide 用的都是 2，已改成 2。
        if (subscribed) await _client.BaFollowAsync(baId, followSource: 2, ct).ConfigureAwait(false);
        else await _client.BaUnfollowAsync(baId, ct).ConfigureAwait(false);
    }

    public Task SetFavoriteAsync(string name, bool favorite, CancellationToken ct = default) => throw YunhuPending.Throw();

    /// <summary>建分区时的重名检查：分区缓存里有这个名字就是已被占用。</summary>
    public async Task<bool> IsNameAvailableAsync(string name, CancellationToken ct = default)
    {
        await _client.EnsureBaCacheAsync(ct).ConfigureAwait(false);
        return !_client.TryGetBaId(name, out _);
    }

    public async Task<CommunityInfo> CreateCommunityAsync(CreateCommunityRequest request, CancellationToken ct = default)
    {
        // ba/create 只要 name + avatar（简介、类型、话题没有地方放，直接丢弃，见 IMPLEMENTATION.md）
        var resp = await _client.BaCreateAsync(request.Name, "", ct).ConfigureAwait(false);
        var obj = YunhuMappers.BaObjectFrom(resp);
        if (obj is not null) return YunhuMappers.ToCommunity(obj);
        return new CommunityInfo
        {
            Id = "0",
            Name = request.Name,
            Icon = "",
            IconColor = ServerMappers.AvatarColor(request.Name),
            Description = request.Description,
            StatsLine = "0 成员 · 0 帖",
            IsSubscribed = false,
        };
    }

    public async Task<CommunityAbout> GetAboutAsync(string name, CancellationToken ct = default)
    {
        var baId = await _client.ResolveBaIdAsync(name, ct).ConfigureAwait(false);
        var resp = await _client.BaInfoAsync(baId, ct).ConfigureAwait(false);
        _ = YunhuMappers.BaObjectFrom(resp) ?? throw new ApiException("分区不存在", 404, null, "not_found");
        return new CommunityAbout { Description = "", Topic = null, Rules = new(), Widgets = new(), Moderators = new(), InstalledApps = new() };
    }

    public Task SetNotificationLevelAsync(string name, string level, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task SetMutedAsync(string name, bool muted, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task SendModMailAsync(string name, string subject, string body, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<UserFlairOptions> GetUserFlairsAsync(string name, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task SetUserFlairAsync(string name, string? flairId, bool showFlair, CancellationToken ct = default) => throw YunhuPending.Throw();
}

public sealed class YunhuAccountService : IAccountService
{
    private readonly YunhuApiClient _client;
    private readonly IAuthService _auth;
    public YunhuAccountService(YunhuApiClient client, IAuthService auth) { _client = client; _auth = auth; }

    public Task<List<AccountInfo>> GetAccountsAsync(CancellationToken ct = default)
    {
        var list = new List<AccountInfo>();
        if (_auth.Session?.Account is { } a) list.Add(a);
        foreach (var s in _auth.OtherSessions) if (s.Account is { } o) list.Add(o);
        return Task.FromResult(list);
    }

    public async Task<AccountInfo> GetMeAsync(CancellationToken ct = default)
    {
        // 云湖没有 refresh 接口：token 失效只能回登录页。先轻量校验，失效就清会话（MainViewModel 会切回开始界面）。
        if (!await _client.ValidateTokenAsync(ct).ConfigureAwait(false))
        {
            await _auth.SignOutAsync(ct).ConfigureAwait(false);
            throw new ApiException("登录已过期，请重新登录", 401, null, "unauthorized");
        }
        var info = await _client.GetUserInfoAsync(ct).ConfigureAwait(false);
        if (info is null) return StoredAccount();   // /v1/user/info 是 proto 格式，解析失败就用已存会话账户
        var id = YunhuJson.GetLong(info, "id");
        if (id > 0) _client.CurrentUserId = id;
        var name = YunhuJson.GetStr(info, "name");
        if (name.Length > 0) _client.CurrentUserName = name;
        // 头像字段：/v1/user/info 的 JSON 里可能是 avatar，也可能是 proto 式的 avatar_url，两边都试。
        var avatar = YunhuMappers.FirstNonEmpty(YunhuJson.GetStr(info, "avatar"), YunhuJson.GetStr(info, "avatarUrl"), YunhuJson.GetStr(info, "avatar_url"));
        if (avatar.Length > 0) _client.CurrentUserAvatar = avatar;
        if (name.Length == 0) return StoredAccount();
        return YunhuMappers.ToAccount(info);
    }

    private AccountInfo StoredAccount() =>
        _auth.Session?.Account ?? new AccountInfo("", "avatar_me.png", 0, "", 0, 0);

    /// <summary>
    /// 改资料：昵称走 /v1/user/edit-nickname（字段 name，proto 已确认）；简介走 /v1/user/save-user-data（字段 introduction，文档已确认，
    /// 其余字段沿用现有值）。IsNsfw / ContentVisible 云湖没有对应项，直接忽略。改完重拉一次自己的资料返回。
    /// </summary>
    public async Task<AccountInfo> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(request.DisplayName))
            await _client.EditNicknameAsync(request.DisplayName.Trim(), ct).ConfigureAwait(false);
        if (request.About is not null)
        {
            JsonObject? current = null;
            try { current = await _client.GetUserDataAsync(ct).ConfigureAwait(false); } catch { /* 读不到现有值就只发 introduction */ }
            await _client.SaveUserDataAsync(request.About, current, ct).ConfigureAwait(false);
        }
        return await GetMeAsync(ct).ConfigureAwait(false);
    }

    // 换头像：云湖 /v1/user/edit-avatar 要的是完整图片 URL（proto 已确认）；上传本身已接通（七牛图床），
    // 但界面传来的 mediaId 与 edit-avatar 的 proto 发送格式（edit_avatar_send，application/octet-stream）还没对齐，先继续 Pending。
    public Task<AccountInfo> SetProfileImageAsync(string kind, string mediaId, CancellationToken ct = default) => throw YunhuPending.Throw();

    /// <summary>
    /// “是不是本人”：会话里存的账户名和刚解析到的真实昵称都算本人。两者可能不一样——
    /// 旧会话是在 proto 解码修好之前存的，名字是登录时回落的邮箱/手机号，而 GetMeAsync 已把真实昵称
    /// 写进了 _client.CurrentUserName；只认会话名会把刷新后的本人误判成别人（帖子列表直接“暂未开放”）。
    /// （2026-12-03 修：双名比对，见 IMPLEMENTATION.md。）
    /// </summary>
    public bool IsMe(string username) =>
        !string.IsNullOrEmpty(username) &&
        (string.Equals(username, _auth.Session?.Account?.Name, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(username, _client.CurrentUserName, StringComparison.OrdinalIgnoreCase));

    public async Task<PagedResult<PostDto>> GetUserPostsAsync(string username, string sort, string? time, string filter, string? cursor = null, CancellationToken ct = default)
    {
        if (!IsMe(username)) throw YunhuPending.Throw();
        var page = YunhuMappers.PageFromCursor(cursor);
        var resp = await _client.MyPostListAsync(YunhuMappers.PageSize, page, ct).ConfigureAwait(false);
        var items = YunhuMappers.ArrayFrom(resp, "posts").Select(o => YunhuMappers.ToPost(o, _client)).ToList();
        return new PagedResult<PostDto> { Items = items, NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, items.Count) };
    }

    /// <summary>
    /// 按名字查用户：有 userId 时直接 POST /v1/user/get-user（帖子/评论里带来的 senderId），不走昵称模糊搜；
    /// 只有名字时先 /v1/search/home-search 模糊搜名字拿 id（优先精确匹配），再 POST /v1/user/get-user 拿资料。
    /// home-search 是模糊搜索：重名时可能认错人（见 IMPLEMENTATION.md）；查自己直接走 GetMeAsync。
    /// </summary>
    public async Task<AccountInfo> GetUserAsync(string username, string? userId = null, CancellationToken ct = default)
    {
        if (IsMe(username))
            return await GetMeAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(userId))
        {
            var data = await _client.GetUserByIdAsync(userId, ct).ConfigureAwait(false);
            return YunhuMappers.ToAccountFromGetUser(data);
        }
        var hit = await _client.ResolveUserIdAsync(username, ct).ConfigureAwait(false);
        var data2 = await _client.GetUserByIdAsync(hit.Id, ct).ConfigureAwait(false);
        return YunhuMappers.ToAccountFromGetUser(data2);
    }

    public Task<PagedResult<SearchCommentHit>> GetUserCommentsAsync(string username, string? cursor = null, CancellationToken ct = default) => throw YunhuPending.Throw();

    /// <summary>
    /// 已保存：云湖只有帖子收藏（POST /v1/community/posts/post-collect-list），没有评论收藏——type=comments 直接返回空页。
    /// 响应字段未确认：先取 data.posts，取不到再试 data.list。
    /// </summary>
    public async Task<PagedResult<SavedItem>> GetSavedAsync(string type = SavedTypes.All, string? cursor = null, CancellationToken ct = default)
    {
        if (type == SavedTypes.Comments) return new PagedResult<SavedItem> { Items = new(), NextCursor = null };
        var page = YunhuMappers.PageFromCursor(cursor);
        var resp = await _client.PostCollectListAsync(YunhuMappers.PageSize, page, ct).ConfigureAwait(false);
        var posts = YunhuMappers.ArrayFrom(resp, "posts");
        if (posts.Count == 0) posts = YunhuMappers.ArrayFrom(resp, "list");
        var items = posts.Select(o => new SavedItem { Type = "post", Post = YunhuMappers.ToPost(o, _client) }).ToList();
        return new PagedResult<SavedItem> { Items = items, NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, items.Count) };
    }
    public Task<ContributionStats> GetContributionStatsAsync(string username, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<List<AchievementCategory>> GetAchievementsAsync(string username, CancellationToken ct = default) =>
        Task.FromResult(new List<AchievementCategory>());   // 云湖没有成就体系
    public Task<AccountInfo> SetSocialLinksAsync(List<SocialLink> links, CancellationToken ct = default) => throw YunhuPending.Throw();
}

public sealed class YunhuSearchService : ISearchService
{
    private readonly YunhuApiClient _client;
    public YunhuSearchService(YunhuApiClient client) => _client = client;

    public Task<List<TrendingItem>> GetTrendingAsync(CancellationToken ct = default) => throw YunhuPending.Throw();

    public async Task<List<PopularCommunity>> GetPopularCommunitiesAsync(CancellationToken ct = default)
    {
        var resp = await _client.BaListAsync(2, 10, 1, ct).ConfigureAwait(false);
        return YunhuMappers.ArrayFrom(resp, "ba")
            .Select(o => YunhuMappers.ToCommunity(o))
            .Select(c => new PopularCommunity(c, c.StatsLine ?? ""))
            .ToList();
    }

    /// <summary>输入联想：云湖没有联想接口，这里对分区缓存做本地前缀匹配（只返回分区，不返回热搜词）。</summary>
    public async Task<SearchSuggestions> SuggestAsync(string query, CancellationToken ct = default)
    {
        await _client.EnsureBaCacheAsync(ct).ConfigureAwait(false);
        var resp = await _client.BaListAsync(4, 100, 1, ct).ConfigureAwait(false);
        var communities = YunhuMappers.ArrayFrom(resp, "ba")
            .Select(YunhuMappers.ToCommunity)
            .Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(8)
            .Select(c => new PopularCommunity(c, c.StatsLine ?? ""))
            .ToList();
        return new SearchSuggestions { Queries = new(), Communities = communities };
    }

    /// <summary>
    /// 搜索：POST /v1/community/search，typ=3（Murexide 同款 + 文档示例值；typ 1/2 的含义至今未确认，只用 3）。
    /// 一次调用同时返回 data.posts 和 data.ba：type=posts 只填帖子，type=communities 只填分区；
    /// 评论/用户搜索云湖没有，走“暂未开放”。sort / time 云湖搜索没有对应参数，直接忽略；
    /// community 范围服务端不支持，传了就在客户端按 baId 过滤帖子。
    /// </summary>
    public async Task<SearchPage> SearchAsync(string query, string type = SearchTypes.Posts, string sort = SearchSorts.Relevance, string? time = null,
        string? community = null, string? cursor = null, CancellationToken ct = default)
    {
        if (type is not (SearchTypes.Posts or SearchTypes.Communities)) throw YunhuPending.Throw();
        var page = YunhuMappers.PageFromCursor(cursor);
        await _client.EnsureBaCacheAsync(ct).ConfigureAwait(false);   // 帖子只带 baId，分区名要靠缓存；先热一次再映射
        var resp = await _client.SearchAsync(3, query, YunhuMappers.PageSize, page, ct).ConfigureAwait(false);
        var result = new SearchPage { Type = type };
        if (type == SearchTypes.Posts)
        {
            var posts = YunhuMappers.ArrayFrom(resp, "posts").Select(o => YunhuMappers.ToPost(o, _client)).ToList();
            if (!string.IsNullOrEmpty(community))
                posts = posts.Where(p => string.Equals(p.Subduxiva, community, StringComparison.OrdinalIgnoreCase)).ToList();
            result.Posts = posts;
            result.NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, posts.Count);
        }
        else
        {
            var bas = YunhuMappers.ArrayFrom(resp, "ba").Select(YunhuMappers.ToCommunity).ToList();
            if (!string.IsNullOrEmpty(community))
                bas = bas.Where(c => string.Equals(c.Name, community, StringComparison.OrdinalIgnoreCase)).ToList();
            result.Communities = bas;
            result.NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, bas.Count);
        }
        return result;
    }

    public Task<List<GifDto>> SearchGifsAsync(string? query, CancellationToken ct = default) => throw YunhuPending.Throw();
}

public sealed class YunhuInteractionService : IInteractionService
{
    private readonly YunhuApiClient _client;
    public YunhuInteractionService(YunhuApiClient client) => _client = client;

    /// <summary>
    /// 投票：界面是乐观更新（VoteViewModel），这里只做后台提交，失败时抛错由 AppServices.ReportError 提示。
    /// 云湖只有帖子点赞（post-like），没有踩；评论点赞未证实，公开版暂缓，dir==-1 与评论投票直接走“暂未开放”。
    /// 注意：post-like 是否“再次调用即取消”未经实测——这里按切换（toggle）理解：
    /// dir==1 点赞，dir==0 再调一次取消。实测后如发现不是切换，再改。
    /// </summary>
    public async Task VoteAsync(string thingId, int dir, CancellationToken ct = default)
    {
        if (dir == -1) throw YunhuPending.Throw();
        if (dir is not (0 or 1)) throw new ApiException("无效的投票", 400, null, "invalid_vote");
        var id = YunhuPending.ParseId(thingId);
        if (_client.IsComment(thingId))
        {
            // 评论点赞（comment-like）未证实，公开版暂缓。
            throw YunhuPending.Throw();
        }
        await _client.PostLikeAsync(id, ct).ConfigureAwait(false);
    }

    public async Task<CommentDto> SubmitCommentAsync(string postId, string? parentId, string text, CancellationToken ct = default)
    {
        var pid = YunhuPending.ParseId(postId);
        var parent = parentId is null ? 0 : YunhuPending.ParseId(parentId);
        var resp = await _client.CommentAsync(pid, parent, text, ct).ConfigureAwait(false);
        // comment 接口的响应里未确认是否带新建评论对象；有就用它，没有就本地拼一条（服务端 id 未知，列表下次打开时刷新）。
        if (resp["data"] is JsonObject d && YunhuJson.GetLong(d, "id") > 0) return YunhuMappers.ToComment(d, _client);
        return new CommentDto
        {
            Id = "0",
            Author = _client.CurrentUserName ?? "我",
            Age = "刚刚",
            Body = text,
            Score = 0,
            MyVote = 0,
            Replies = new(),
            AvatarUrl = _client.CurrentUserAvatar,
            IsMine = true,   // 刚自己发的：本地拼的这条一定是本人的，菜单里要有「编辑」「删除」
        };
    }

    /// <summary>收藏：云湖 post-collect 只支持帖子，评论收藏走“暂未开放”。同样按切换理解（见 VoteAsync）。</summary>
    public async Task SetSavedAsync(string thingId, bool saved, CancellationToken ct = default)
    {
        if (_client.IsComment(thingId)) throw YunhuPending.Throw();
        var id = YunhuPending.ParseId(thingId);
        await _client.PostCollectAsync(id, ct).ConfigureAwait(false);
    }

    public Task SetFollowingAsync(string thingId, bool following, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task HidePostAsync(string postId, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task UnhidePostAsync(string postId, CancellationToken ct = default) => throw YunhuPending.Throw();

    public async Task<PostDto> UpdatePostAsync(string postId, UpdatePostRequest request, CancellationToken ct = default)
    {
        var id = YunhuPending.ParseId(postId);
        // 云湖 edit 要 title + content + contentType，Duxiva 的编辑只给 body：先拉详情拿标题和正文。
        var current = await GetPostAsync(postId, ct).ConfigureAwait(false);
        var resp = await _client.PostEditAsync(id, current.Title, request.Body ?? current.Body ?? "", contentType: request.IsMarkdown ? 2 : 1, ct).ConfigureAwait(false);
        var obj = YunhuMappers.PostObjectFrom(resp);
        if (obj is not null) return YunhuMappers.ToPost(obj, _client);
        current.Body = request.Body ?? current.Body;
        current.IsMarkdown = request.IsMarkdown;
        return current;
    }

    private async Task<PostDto> GetPostAsync(string postId, CancellationToken ct)
    {
        var id = YunhuPending.ParseId(postId);
        var resp = await _client.PostDetailAsync(id, ct).ConfigureAwait(false);
        var obj = YunhuMappers.PostObjectFrom(resp) ?? throw new ApiException("帖子不存在", 404, null, "not_found");
        return YunhuMappers.ToPost(obj, _client);
    }

    public async Task DeletePostAsync(string postId, CancellationToken ct = default)
    {
        var id = YunhuPending.ParseId(postId);
        await _client.PostDeleteAsync(id, ct).ConfigureAwait(false);
    }

    // 改评论：云湖没有评论编辑接口，继续 Pending。
    public Task<CommentDto> UpdateCommentAsync(string commentId, string body, CancellationToken ct = default) => throw YunhuPending.Throw();


    /// <summary>删评论：comment/delete 未证实，公开版暂缓。</summary>
    public Task DeleteCommentAsync(string commentId, CancellationToken ct = default) => throw YunhuPending.Throw();

    /// <summary>拉黑：先按名字找用户 id（home-search），再 POST /v1/community/set-black-list（isAdd=1 屏蔽）。重名时可能拉黑错人，见 IMPLEMENTATION.md。</summary>
    public async Task BlockUserAsync(string username, CancellationToken ct = default)
    {
        var hit = await _client.ResolveUserIdAsync(username, ct).ConfigureAwait(false);
        await _client.SetBlackListAsync(hit.Id, 1, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 举报：typ 已由社区文档确认——1=文章，2=评论（第一刀时是推测，现已证实）。
    /// reason 提交的是用户在原因列表里选中的那一项的 Id；GetReportReasonsAsync 的 Id 直接用的云湖的 9 个分类原文。
    /// </summary>
    public async Task ReportAsync(string thingId, string? reason, CancellationToken ct = default)
    {
        var id = YunhuPending.ParseId(thingId);
        var typ = _client.IsComment(thingId) ? 2 : 1;
        var text = string.IsNullOrWhiteSpace(reason) ? "举报" : reason;
        await _client.ReportAsync(typ, id, text, "", text, ct).ConfigureAwait(false);
    }

    /// <summary>举报原因列表：云湖文档 report 接口里给的 9 个违规类别原文；Id 就是提交时的 reason 字段值。</summary>
    public Task<List<ReportReason>> GetReportReasonsAsync(string thingId, CancellationToken ct = default) =>
        Task.FromResult(new List<ReportReason>
        {
            new() { Id = "色情低俗", Title = "色情低俗" },
            new() { Id = "实证不良信息", Title = "实证不良信息" },
            new() { Id = "垃圾广告", Title = "垃圾广告" },
            new() { Id = "青少年不宜", Title = "青少年不宜" },
            new() { Id = "辱骂攻击", Title = "辱骂攻击" },
            new() { Id = "侵犯权益", Title = "侵犯权益" },
            new() { Id = "违法犯罪", Title = "违法犯罪" },
            new() { Id = "开盒网暴", Title = "开盒网暴" },
            new() { Id = "其他", Title = "其他" },
        });

    public Task<ShareLink> GetShareLinkAsync(string thingId, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<AwardCatalog> GetAwardsAsync(string thingId, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task GiveAwardAsync(string thingId, string awardId, string? message, CancellationToken ct = default) => throw YunhuPending.Throw();
}

public sealed class YunhuComposeService : IComposeService
{
    private readonly YunhuApiClient _client;
    public YunhuComposeService(YunhuApiClient client) => _client = client;

    /// <summary>
    /// 图片上传：走云湖图床（七牛，见 YunhuApiClient.UploadImageAsync），返回公开地址。
    /// 云湖没有媒体 id，Id 与 Url 都填这个地址；发帖时图片不走 MediaIds，而是以 ![](url) 嵌进 Markdown 正文。
    /// </summary>
    public async Task<MediaUpload> UploadMediaAsync(System.IO.Stream content, string fileName, string contentType, CancellationToken ct = default)
    {
        var url = await _client.UploadImageAsync(content, fileName, ct).ConfigureAwait(false);
        return new MediaUpload { Id = url, Url = url };
    }

    public async Task<PostDto> CreatePostAsync(CreatePostRequest request, CancellationToken ct = default)
    {
        if (request.ToProfile) throw YunhuPending.Throw();   // 云湖没有个人主页发帖（Duxiva Http 也一样）
        if (!string.IsNullOrEmpty(request.CrosspostOf) || !string.IsNullOrEmpty(request.QuotedCommentId)) throw YunhuPending.Throw();
        if (request.Poll is not null) throw YunhuPending.Throw();
        if (request.MediaIds is { Count: > 0 }) throw YunhuPending.Throw();   // 云湖 create-article 没有媒体 id 字段：图片要以 ![](url) 嵌进 Markdown 正文（contentType=2），不能走 MediaIds
        string content;
        switch (request.Kind)
        {
            case "text": content = request.Body ?? ""; break;
            case "link": content = request.Url ?? request.Body ?? ""; break;
            default: throw YunhuPending.Throw();   // image / video / poll
        }
        var baId = await _client.ResolveBaIdAsync(request.Community, ct).ConfigureAwait(false);
        var resp = await _client.PostCreateAsync(baId, request.Title, content, contentType: request.IsMarkdown ? 2 : 1, ct).ConfigureAwait(false);
        var obj = YunhuMappers.PostObjectFrom(resp);
        if (obj is not null) return YunhuMappers.ToPost(obj, _client);
        // 发帖成功响应是 {code:1, data:{audioUrl: <新帖 ID>}}：audioUrl 里装的就是新帖 ID。
        // 之前这里拼 Id="0" 的假帖子，进详情页永远加载不到真帖。
        // audioUrl 为空/解析不到时保留原回落，别崩。
        var newId = YunhuMappers.NewPostIdFrom(resp);
        return new PostDto
        {
            Id = string.IsNullOrEmpty(newId) ? "0" : newId,
            Subduxiva = request.Community,
            SubduxivaIcon = _client.TryGetBaAvatar(request.Community, out var baIcon) ? baIcon : null,
            Author = _client.CurrentUserName ?? "我",
            Age = "刚刚",
            Title = request.Title,
            Body = content,
            IsMarkdown = request.IsMarkdown,
            Score = 0,
            CommentCount = 0,
            MyVote = 0,
            Kind = "text",
            IsMine = true,
            AuthorAvatar = _client.CurrentUserAvatar,
        };
    }
}

// ---- 以下四个服务云湖没有对应能力，全部走“暂未开放” ----

public sealed class YunhuPendingBotService : IBotService
{
    public Task<List<BotInfo>> GetMyBotsAsync(CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<BotInfo> CreateBotAsync(CreateBotRequest request, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<BotInfo> GetBotAsync(string dxbotsIc, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<BotInfo> UpdateBotAsync(string dxbotsIc, UpdateBotRequest request, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<BotInfo> SetBotStatusAsync(string dxbotsIc, string status, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task DeleteBotAsync(string dxbotsIc, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<List<BotToken>> GetTokensAsync(string dxbotsIc, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<NewBotToken> IssueTokenAsync(string dxbotsIc, string? name, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task RevokeTokenAsync(string dxbotsIc, string tokenId, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<BotInfo> UpdateBotProfileAsync(string dxbotsIc, UpdateBotProfileRequest request, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<BotSettings> GetBotSettingsAsync(string dxbotsIc, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<BotSettings> UpdateBotSettingsAsync(string dxbotsIc, UpdateBotSettingsRequest request, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<PublicBotProfile> GetPublicBotAsync(string dxbotsIc, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<PagedResult<PublicBotProfile>> ListPublicBotsAsync(string? cursor = null, CancellationToken ct = default) => throw YunhuPending.Throw();
}

public sealed class YunhuPendingBotChatService : IBotChatService
{
    public Task<List<BotConversation>> ListConversationsAsync(CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<PagedResult<BotChatMessage>> GetMessagesAsync(string dxbotsIc, string? cursor = null, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<BotChatMessage> SendMessageAsync(string dxbotsIc, string text, CancellationToken ct = default) => throw YunhuPending.Throw();
    // 接口要求声明这个事件；云湖没有 bot 私聊，永远不会触发。
#pragma warning disable CS0067
    public event System.EventHandler<BotChatMessage>? MessageReceived;
#pragma warning restore CS0067
}

/// <summary>
/// 用户私信会话列表（收件箱「消息」Tab）：POST /v1/conversation/list（protobuf，Murexide 同款）。
/// 只接列表：消息记录（/v1/msg/list-message）与发送（/v1/msg/send-message）是私信聊天界面的下一步，本轮不做。
/// 云湖没有通知 feed（post_reply / comment_reply / mention 这类服务端通知列表不存在；
/// /v1/user/notification-status 与 notification-info 只是推送注册信息，不是通知列表），
/// 所以 INotificationService 仍是 YunhuPendingNotificationService（见下）。
/// </summary>
/// <summary>
/// 1v1 私聊（云湖正常私聊原样接；群聊、机器人对话、语音通话不在此）。
/// 历史/发送/撤回/编辑走 /v1/msg/*（protobuf，字段号见 YunhuProto）；删除与断线补拉未证实，公开版暂缓；
/// 转发走 /v1/msg/msg-forward（JSON，Murexide 同款）；已读走 /v1/conversation/dismiss-notification（JSON）；
/// 实时走 YunhuChatClient（WebSocket）。
/// </summary>
public sealed class YunhuUserChatService : IUserChatService
{
    private const int PageSize = 20;

    private readonly YunhuApiClient _client;
    private readonly YunhuChatClient _ws = new();

    public YunhuUserChatService(YunhuApiClient client)
    {
        _client = client;
        _ws.MessageReceived += (s, m) => MessageReceived?.Invoke(this, m);
        _ws.ConnectionChanged += (s, c) => ConnectionChanged?.Invoke(this, c);
    }

    public event EventHandler<ChatMessage>? MessageReceived;
    public event EventHandler<bool>? ConnectionChanged;

    public async Task<List<UserConversation>> ListConversationsAsync(CancellationToken ct = default)
    {
        var items = await _client.ConversationListAsync(ct).ConfigureAwait(false);
        var list = new List<UserConversation>();
        foreach (var o in items)
            if (Map(o) is { } c) list.Add(c);
        // 服务端已按时间倒序；再按时间排一次兜底（时间缺失的沉底）。
        list.Sort((a, b) => string.CompareOrdinal(b.CreatedAt, a.CreatedAt));
        return list;
    }

    public async Task<PagedResult<ChatMessage>> GetMessagesAsync(string chatId, int chatType, string? beforeMsgId = null, CancellationToken ct = default)
    {
        var items = await _client.ListChatMessagesAsync(chatId, chatType, beforeMsgId, PageSize, ct).ConfigureAwait(false);
        var messages = MapMessages(items, chatId, chatType);
        // 翻页游标 = 最老一条的 Id；不满一页就是到底了。
        return new PagedResult<ChatMessage>
        {
            Items = messages,
            NextCursor = messages.Count >= PageSize ? messages[0].Id : null,
        };
    }

    public async Task<ChatMessage> SendTextAsync(string chatId, int chatType, string text, int contentType = ChatContentType.Text,
        string? quoteMsgId = null, string? quoteText = null, CancellationToken ct = default)
    {
        var msgId = Guid.NewGuid().ToString();
        await _client.SendChatMessageAsync(new YunhuProto.YunhuSendMessageParams(
            msgId, chatId, chatType, contentType, text, QuoteMsgId: quoteMsgId, QuoteMsgText: quoteText), ct).ConfigureAwait(false);
        return LocalMessage(msgId, chatId, chatType, contentType, text);
    }

    public async Task<ChatMessage> SendImageAsync(string chatId, int chatType, Stream content, string fileName, string contentType,
        string? quoteMsgId = null, string? quoteText = null, string? quoteImageUrl = null, CancellationToken ct = default)
    {
        var uploaded = await _client.UploadChatImageAsync(content, fileName, contentType, ct).ConfigureAwait(false);
        var msgId = Guid.NewGuid().ToString();
        await _client.SendChatMessageAsync(new YunhuProto.YunhuSendMessageParams(
            msgId, chatId, chatType, ChatContentType.Image, "",
            ImageKey: uploaded.Key,
            QuoteMsgId: quoteMsgId, QuoteMsgText: quoteText,
            QuoteImageUrl: quoteImageUrl,
            QuoteImageName: quoteImageUrl is { Length: > 0 } q ? q[(q.LastIndexOf('/') + 1)..] : null,
            Media: new YunhuProto.YunhuSendMediaParams(uploaded.Key, uploaded.Hash, uploaded.MimeType,
                uploaded.Height, uploaded.Width, uploaded.FileSize, uploaded.FileSuffix)), ct).ConfigureAwait(false);
        var m = LocalMessage(msgId, chatId, chatType, ChatContentType.Image, "");
        m.ImageUrl = uploaded.Url;
        m.ImageWidth = (int)uploaded.Width;
        m.ImageHeight = (int)uploaded.Height;
        return m;
    }

    public Task RecallAsync(string msgId, string chatId, int chatType, CancellationToken ct = default) =>
        _client.RecallChatMessagesAsync(new[] { msgId }, chatId, chatType, ct);

    public Task RecallBatchAsync(IReadOnlyList<string> msgIds, string chatId, int chatType, CancellationToken ct = default) =>
        _client.RecallChatMessagesAsync(msgIds, chatId, chatType, ct);

    public Task EditAsync(string msgId, string chatId, int chatType, string text, int contentType = ChatContentType.Text, CancellationToken ct = default) =>
        _client.EditChatMessageAsync(msgId, chatId, chatType, contentType, text, null, ct);

    // 私信删除（msg/delete）未证实，公开版暂缓。
    public Task DeleteAsync(string msgId, string chatId, int chatType, CancellationToken ct = default) =>
        throw YunhuPending.Throw();

    public Task ForwardAsync(string msgId, int sourceChatType, IReadOnlyList<(string ChatId, int ChatType)> recipients, CancellationToken ct = default) =>
        _client.ForwardChatMessageAsync(msgId, sourceChatType, recipients, ct);

    public Task DismissAsync(string chatId, CancellationToken ct = default) =>
        _client.DismissConversationAsync(chatId, ct);


    // 断线补拉（list-message-by-update）未证实，公开版暂缓；调用方 CatchUpAsync 会静默忽略。
    public Task<List<ChatMessage>> GetUpdatesAsync(string chatId, int chatType, long sinceMs, CancellationToken ct = default) =>
        throw YunhuPending.Throw();

    public void EnsureConnected()
    {
        var userId = _client.CurrentUserId?.ToString();
        if (userId is null || _client.Token is null) return;
        _ws.EnsureConnected(userId, _client.Token, _client.DeviceId);
    }

    public void Disconnect() => _ws.Disconnect();

    /// <summary>发出去的本地回显：Id 是刚生成的 msg_id，服务端原样回显，聊天页靠它去重；时间取本地现在。</summary>
    private ChatMessage LocalMessage(string msgId, string chatId, int chatType, int contentType, string text)
    {
        var now = DateTimeOffset.UtcNow;
        return new ChatMessage
        {
            Id = msgId,
            ChatId = chatId,
            ChatType = chatType,
            SenderId = _client.CurrentUserId?.ToString() ?? "",
            SenderName = _client.CurrentUserName ?? "",
            SenderAvatar = _client.CurrentUserAvatar,
            FromMe = true,
            ContentType = contentType,
            Text = text,
            SendTimeMs = now.ToUnixTimeMilliseconds(),
            UpdateTimeMs = now.ToUnixTimeMilliseconds(),
        };
    }

    /// <summary>服务端不保证顺序：按 msg_seq 升序排（seq 为 0 的按时间），同 Id 去重。</summary>
    private List<ChatMessage> MapMessages(List<JsonObject> items, string chatId, int chatType)
    {
        var myId = _client.CurrentUserId?.ToString();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<ChatMessage>();
        foreach (var o in items)
        {
            var m = YunhuMappers.ChatMessageFrom(o, chatId, chatType, myId);
            if (m.Id.Length == 0 || !seen.Add(m.Id)) continue;
            list.Add(m);
        }
        list.Sort((a, b) =>
        {
            var c = a.MsgSeq.CompareTo(b.MsgSeq);
            return c != 0 ? c : a.SendTimeMs.CompareTo(b.SendTimeMs);
        });
        return list;
    }

    /// <summary>ConversationData（JsonObject，字段见 YunhuProto.DecodeConversationList）→ UserConversation。chat_id 为空的跳过（返回 null）。</summary>
    public static UserConversation? Map(JsonObject o)
    {
        var chatId = YunhuJson.GetStr(o, "chat_id");
        if (chatId.Length == 0) return null;
        var remark = YunhuJson.GetStr(o, "remark");
        var name = YunhuJson.GetStr(o, "name");
        var display = remark.Length > 0 ? remark : name.Length > 0 ? name : chatId;
        var ts = YunhuJson.GetLong(o, "timestamp_ms");
        if (ts <= 0) ts = YunhuJson.GetLong(o, "send_timestamp");
        var preview = YunhuJson.GetStr(o, "chat_content");
        return new UserConversation
        {
            ChatId = chatId,
            ChatType = YunhuJson.GetInt(o, "chat_type"),
            Name = display,
            AvatarUrl = YunhuJson.GetStr(o, "avatar_url") is { Length: > 0 } av ? av : null,
            Preview = preview.Length > 0 ? preview : "[消息]",
            CreatedAt = ts > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(ts).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)
                : "",
            UnreadCount = YunhuJson.GetInt(o, "unread_message"),
            HasMention = YunhuJson.GetLong(o, "at") > 0,
            DoNotDisturb = YunhuJson.GetLong(o, "do_not_disturb") != 0,
        };
    }
}

public sealed class YunhuPendingNotificationService : INotificationService
{
    public Task<PagedResult<NotificationDto>> ListAsync(string? cursor = null, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<UnreadCount> GetUnreadCountAsync(CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task MarkReadAsync(string id, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<int> MarkAllReadAsync(string? upToId = null, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<NotificationSettings> GetSettingsAsync(CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<NotificationSettings> UpdateSettingsAsync(NotificationSettings patch, CancellationToken ct = default) => throw YunhuPending.Throw();
}

/// <summary>
/// 版主操作（第二刀部分接通）：置顶/取消置顶走 edit-sticky（切换），删帖走 posts/delete；
/// 删评论（comment/delete）未证实，公开版暂缓；其余动作（审核通过、驳回举报、锁定、版规、队列、封禁、日志）云湖没有对应接口，继续“暂未开放”。
/// </summary>
public sealed class YunhuModerationService : IModerationService
{
    private readonly YunhuApiClient _client;
    public YunhuModerationService(YunhuApiClient client) => _client = client;

    public Task<List<ModRule>> GetRulesAsync(string community, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<List<ModRule>> SetRulesAsync(string community, IReadOnlyList<ModRule> rules, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<PagedResult<ModQueueItem>> GetModQueueAsync(string community, string status = ModQueueStatus.Open, string? kind = null,
        string? cursor = null, CancellationToken ct = default) => throw YunhuPending.Throw();

    public async Task<ModActionResult> ModeratePostAsync(string postId, ModActionRequest request, CancellationToken ct = default)
    {
        var id = YunhuPending.ParseId(postId);
        switch (request.Action)
        {
            case ModActions.Sticky:
            case ModActions.Unsticky:
                await _client.EditStickyAsync(id, ct).ConfigureAwait(false);   // edit-sticky 本身就是切换
                return new ModActionResult { TargetType = "post", TargetId = postId, Stickied = request.Action == ModActions.Sticky };
            case ModActions.Remove:
                await _client.PostDeleteAsync(id, ct).ConfigureAwait(false);
                return new ModActionResult { TargetType = "post", TargetId = postId, Removed = true, RemovalReason = request.Reason };
            default:
                throw YunhuPending.Throw();
        }
    }


    public Task<ModActionResult> ModerateCommentAsync(string commentId, ModActionRequest request, CancellationToken ct = default) =>
        // 删评论（comment/delete）未证实，公开版暂缓。
        throw YunhuPending.Throw();

    public Task<PagedResult<CommunityBan>> GetBansAsync(string community, string? cursor = null, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<CommunityBan> BanUserAsync(string community, string username, BanRequest request, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task UnbanUserAsync(string community, string username, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<PagedResult<ModLogEntry>> GetModLogAsync(string community, string? action = null, string? cursor = null, CancellationToken ct = default) => throw YunhuPending.Throw();
}
