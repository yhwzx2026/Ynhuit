using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;
using static Ynhuit.Services.Data.Http.ApiClient;
using static Ynhuit.Services.Data.Http.HttpCompat;

namespace Ynhuit.Services.Data.Http;

// 每个方法对应 docs/API.md 里的一个接口。服务器路径不同时只改这里。
// 标了 Pending(...) 的调用服务端（ynhuit-server）还没有对应路由：保留调用，404/405/501 时统一抛「暂未开放」，界面照常 Toast。

internal static class HttpCompat
{
    public static string PendingMessage => Loc.T("common.pending");
    private static bool IsMissingRoute(ApiException e) => e.StatusCode is 404 or 405 or 501;

    public static async Task<T> Pending<T>(Task<T> call)
    {
        try { return await call.ConfigureAwait(false); }
        catch (ApiException e) when (IsMissingRoute(e)) { throw new ApiException(PendingMessage, e.StatusCode, e, "unsupported"); }
    }

    public static async Task Pending(Task call)
    {
        try { await call.ConfigureAwait(false); }
        catch (ApiException e) when (IsMissingRoute(e)) { throw new ApiException(PendingMessage, e.StatusCode, e, "unsupported"); }
    }

    public static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    /// <summary>服务端 MeDTO / PublicDTO（username / bio / avatar_url）→ AccountInfo（ServerMappers）；旧格式（name / avatar）直接反序列化。</summary>
    public static AccountInfo ToAccount(JsonElement e) =>
        Str(e, "username") is null
            ? e.Deserialize(ApiJsonContext.Default.AccountInfo)!
            : ServerMappers.ToAccount(e.Deserialize(ApiJsonContext.Default.ServerUser)!);
}

public sealed class HttpFeedService(ApiClient api) : IFeedService
{
    private static ApiJsonContext J => ApiJsonContext.Default;

    /// <summary>GET /feed/home → post.DTO 列表（{"data":[…],"next_cursor"}）→ PostDto。</summary>
    public async Task<PagedResult<PostDto>> GetHomeFeedAsync(string? cursor = null, CancellationToken ct = default, string? sort = null)
    {
        var q = new System.Collections.Generic.List<string>();
        if (sort is { Length: > 0 }) q.Add("sort=" + Q(sort));
        if (cursor is not null) q.Add("cursor=" + Q(cursor));
        return ServerMappers.ToPostPage(await api.GetAsync("feed/home" + (q.Count == 0 ? "" : "?" + string.Join("&", q)), J.PagedResultServerPost, ct).ConfigureAwait(false));
    }

    public async Task<PagedResult<PostDto>> GetPopularFeedAsync(string sort = "hot", string? cursor = null, CancellationToken ct = default) =>
        ServerMappers.ToPostPage(await api.GetAsync($"feed/popular?sort={Q(sort)}{(cursor is null ? "" : "&cursor=" + Q(cursor))}", J.PagedResultServerPost, ct).ConfigureAwait(false));

    /// <summary>GET /communities/{name}/posts?sort=hot|new|top&amp;t=（t 只随 top 发送，其它排序带 t 服务端 400）。
    /// 服务端没有 flair 过滤：flair 参数仍带上（服务端忽略），等后端支持。</summary>
    public async Task<PagedResult<PostDto>> GetCommunityPostsAsync(string community, string? flair = null, string? cursor = null,
                                                                   string sort = "hot", string? time = null, CancellationToken ct = default)
    {
        var qs = new List<string> { "sort=" + Q(sort) };
        if (sort == "top" && time is not null) qs.Add("t=" + Q(time));
        if (flair is not null) qs.Add("flair=" + Q(flair));
        if (cursor is not null) qs.Add("cursor=" + Q(cursor));
        var tail = qs.Count == 0 ? "" : "?" + string.Join("&", qs);
        return ServerMappers.ToPostPage(await api.GetAsync($"communities/{Q(community)}/posts{tail}", J.PagedResultServerPost, ct).ConfigureAwait(false));
    }

    public async Task<PostDto> GetPostAsync(string postId, CancellationToken ct = default) =>
        ServerMappers.ToPost(await api.GetAsync($"posts/{Q(postId)}", J.ServerPost, ct).ConfigureAwait(false));

    // 评论树：服务端一次最多返回 depth=10 层、每个父评论 child_limit=20 条；更多的顶层评论走 next_cursor，
    // 某条评论下没返回完的回复带 more_cursor → GET /comments/{id}/replies?cursor=…。这里在预算内自动续取，再拼成树。
    private const string TreeQuery = "&limit=50&depth=10&child_limit=20";
    private const int MaxTopPages = 4, MaxMoreFetches = 12;

    public async Task<List<CommentDto>> GetCommentsAsync(string postId, string sort = "best", CancellationToken ct = default)
    {
        var s = ServerMappers.CommentSort(sort);
        var flat = new List<ServerComment>();
        string? cursor = null;
        for (var i = 0; i < MaxTopPages; i++)
        {
            var page = await api.GetAsync($"posts/{Q(postId)}/comments?sort={s}{TreeQuery}{(cursor is null ? "" : "&cursor=" + Q(cursor))}",
                J.PagedResultServerComment, ct).ConfigureAwait(false);
            flat.AddRange(page.Items);
            cursor = page.NextCursor;
            if (string.IsNullOrEmpty(cursor)) break;
        }
        var pending = new Queue<(string Id, string Cursor)>(flat.Where(c => !string.IsNullOrEmpty(c.MoreCursor)).Select(c => (c.Id, c.MoreCursor!)));
        for (var budget = MaxMoreFetches; pending.Count > 0 && budget > 0; budget--)
        {
            var (id, more) = pending.Dequeue();
            var page = await api.GetAsync($"comments/{Q(id)}/replies?sort={s}{TreeQuery}&cursor={Q(more)}", J.PagedResultServerComment, ct).ConfigureAwait(false);
            flat.AddRange(page.Items);   // 父评论已在前面：BuildTree 按 parent_id 挂上，排在已有回复之后
            if (!string.IsNullOrEmpty(page.NextCursor)) pending.Enqueue((id, page.NextCursor));
            foreach (var c in page.Items)
                if (!string.IsNullOrEmpty(c.MoreCursor)) pending.Enqueue((c.Id, c.MoreCursor));
        }
        var tree = ServerMappers.BuildTree(flat);
        api.RememberComments(tree);
        return tree;
    }

    public async Task<AdDto?> GetPostAdAsync(string postId, CancellationToken ct = default)
    {
        try { return await api.GetAsync($"posts/{Q(postId)}/ad", J.AdDto, ct); }
        catch (ApiException e) when (e.StatusCode == 404 || e.StatusCode == 204) { return null; }
    }

    public async Task<List<CommentDto>> SearchCommentsAsync(string postId, string query, CancellationToken ct = default)
    {
        // 搜索命中是互相独立的评论（comment.DTO 列表），不拼树
        var hits = await api.GetAsync($"posts/{Q(postId)}/comments/search?q={Q(query)}", J.ListServerComment, ct).ConfigureAwait(false);
        var list = hits.Select(ServerMappers.ToComment).ToList();
        api.RememberComments(list);
        return list;
    }

    /// <summary>GET comments/{id}/context（祖先链，不含目标）+ GET comments/{id} → 根 → … → 目标的单链。</summary>
    public async Task<CommentDto> GetCommentThreadAsync(string commentId, CancellationToken ct = default)
    {
        var ancestors = await api.GetAsync($"comments/{Q(commentId)}/context", J.PagedResultServerComment, ct).ConfigureAwait(false);
        var target = await api.GetAsync($"comments/{Q(commentId)}", J.ServerComment, ct).ConfigureAwait(false);
        var root = ServerMappers.ToThread(ancestors.Items, target);
        api.RememberComments([root]);
        return root;
    }

    public Task<OriginalContent> GetOriginalAsync(string thingId, CancellationToken ct = default) =>
        Pending(api.GetAsync($"things/{Q(thingId)}/original", J.OriginalContent, ct));

    public Task<List<CustomFeedDto>> GetCustomFeedsAsync(string? community = null, CancellationToken ct = default) =>
        Pending(api.GetAsync("me/custom-feeds" + (community is null ? "" : "?community=" + Q(community)), J.ListCustomFeedDto, ct));

    public Task<CustomFeedDto> CreateCustomFeedAsync(CreateCustomFeedRequest request, CancellationToken ct = default) =>
        Pending(api.PostAsync("me/custom-feeds", request, J.CreateCustomFeedRequest, J.CustomFeedDto, ct));

    public Task SetCustomFeedMemberAsync(string feedId, string community, bool member, CancellationToken ct = default) =>
        Pending(api.SendAsync(member ? HttpMethod.Put : HttpMethod.Delete, $"me/custom-feeds/{Q(feedId)}/communities/{Q(community)}", ct));
}

public sealed class HttpCommunityService(ApiClient api) : ICommunityService
{
    private static ApiJsonContext J => ApiJsonContext.Default;

    /// <summary>GET /communities/{name} → CommunityDTO → CommunityInfo（置顶帖 / flair / 话题服务端暂无）。</summary>
    public async Task<CommunityInfo> GetCommunityAsync(string name, CancellationToken ct = default) =>
        ServerMappers.ToCommunity(await api.GetAsync($"communities/{Q(name)}", J.ServerCommunity, ct).ConfigureAwait(false));

    public Task<CommunityInfo> GetCommunityByIdAsync(string id, CancellationToken ct = default) =>
        GetCommunityAsync(id, ct);

    /// <summary>GET /me/communities（分页信封，取第一页）。</summary>
    public async Task<List<CommunityInfo>> GetMyCommunitiesAsync(CancellationToken ct = default) =>
        (await api.GetAsync("me/communities?limit=100", J.ListServerCommunity, ct).ConfigureAwait(false)).Select(ServerMappers.ToCommunity).ToList();

    public async Task<PagedResult<CommunityInfo>> GetAllCommunitiesAsync(string? cursor = null, CancellationToken ct = default) =>
        new() { Items = await GetMyCommunitiesAsync(ct).ConfigureAwait(false) };

    /// <summary>加入：POST /communities/{name}/join（返回社区）；退出：DELETE 同路径（204）。均无请求体。</summary>
    public Task SetSubscribedAsync(string name, bool subscribed, CancellationToken ct = default) =>
        api.SendAsync(subscribed ? HttpMethod.Post : HttpMethod.Delete, $"communities/{Q(name)}/join", ct);

    public Task SetFavoriteAsync(string name, bool favorite, CancellationToken ct = default) =>
        Pending(api.SendAsync(HttpMethod.Put, $"communities/{Q(name)}/favorite", new FavoriteRequest { Favorite = favorite }, J.FavoriteRequest, ct));

    /// <summary>服务端没有查重接口：GET /communities/{name}，404 = 可用，200 = 已被占用。</summary>
    public async Task<bool> IsNameAvailableAsync(string name, CancellationToken ct = default)
    {
        try { await api.GetAsync($"communities/{Q(name)}", J.JsonElement, ct).ConfigureAwait(false); return false; }
        catch (ApiException e) when (e.StatusCode == 404) { return true; }
    }

    /// <summary>POST /communities：name / title / description / visibility / nsfw（标题暂用名称，话题服务端不收）。</summary>
    public async Task<CommunityInfo> CreateCommunityAsync(CreateCommunityRequest request, CancellationToken ct = default) =>
        ServerMappers.ToCommunity(await api.PostAsync("communities", new ServerCreateCommunityRequest
        {
            Name = request.Name, Title = request.Name, Description = request.Description,
            Visibility = request.Type is "restricted" or "private" ? request.Type : "public", Nsfw = request.IsNsfw,
        }, J.ServerCreateCommunityRequest, J.ServerCommunity, ct).ConfigureAwait(false));

    // 云湖分区管理接口（ba/manage、ba/manage-setting、ba/follower-list、ba/list-by-create）：原生后端没有对应接口。
    public Task<bool> IsMyCreatedCommunityAsync(long baId, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task SaveBaSettingsAsync(long baId, int visibleRange, int publishAuthority, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task SetBaManagerAsync(long baId, string userId, int userLevel, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<(List<BaFollower> Followers, int Total)> GetBaFollowersAsync(long baId, int size, int page, string? memberName = null, CancellationToken ct = default) => throw YunhuPending.Throw();

    /// <summary>
    /// 「关于」页由三个接口拼成：GET /communities/{name}（简介）、/rules（规则）、/members?role=owner|moderator（版主）。
    /// 规则 / 版主取不到（私密社区 403 等）时留空，不影响简介显示。
    /// </summary>
    public async Task<CommunityAbout> GetAboutAsync(string name, CancellationToken ct = default)
    {
        var n = Q(name);
        var info = api.GetAsync($"communities/{n}", J.ServerCommunity, ct);
        var rules = Optional(api.GetAsync($"communities/{n}/rules", J.ListServerRule, ct));
        var owners = Optional(api.GetAsync($"communities/{n}/members?role=owner", J.ListServerMember, ct));
        var mods = Optional(api.GetAsync($"communities/{n}/members?role=moderator", J.ListServerMember, ct));
        var c = await info.ConfigureAwait(false);
        var members = (await owners.ConfigureAwait(false) ?? new()).Concat(await mods.ConfigureAwait(false) ?? new());
        return ServerMappers.ToAbout(c, await rules.ConfigureAwait(false), members);
    }

    private static async Task<T?> Optional<T>(Task<T> call) where T : class
    {
        try { return await call.ConfigureAwait(false); }
        catch (ApiException) { return null; }
    }

    /// <summary>社区铃铛：PUT /communities/{name}/bell {"level": all|popular|off}。</summary>
    public Task SetNotificationLevelAsync(string name, string level, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Put, $"communities/{Q(name)}/bell", new NotificationLevelRequest { Level = level }, J.NotificationLevelRequest, ct);

    public Task SetMutedAsync(string name, bool muted, CancellationToken ct = default) =>
        Pending(api.SendAsync(HttpMethod.Put, $"communities/{Q(name)}/mute", new ToggleRequest { Value = muted }, J.ToggleRequest, ct));

    public Task SendModMailAsync(string name, string subject, string body, CancellationToken ct = default) =>
        Pending(api.SendAsync(HttpMethod.Post, $"communities/{Q(name)}/modmail", new ModMailRequest { Subject = subject, Body = body }, J.ModMailRequest, ct));

    public Task<UserFlairOptions> GetUserFlairsAsync(string name, CancellationToken ct = default) =>
        Pending(api.GetAsync($"communities/{Q(name)}/user-flair", J.UserFlairOptions, ct));

    public Task SetUserFlairAsync(string name, string? flairId, bool showFlair, CancellationToken ct = default) =>
        Pending(api.SendAsync(HttpMethod.Put, $"communities/{Q(name)}/user-flair", new SetUserFlairRequest { FlairId = flairId, ShowFlair = showFlair }, J.SetUserFlairRequest, ct));
}

public sealed class HttpAccountService(ApiClient api) : IAccountService
{
    private static ApiJsonContext J => ApiJsonContext.Default;

    public Task<List<AccountInfo>> GetAccountsAsync(CancellationToken ct = default) =>
        Pending(api.GetAsync("me/accounts", J.ListAccountInfo, ct));

    /// <summary>GET /me → MeDTO → AccountInfo。</summary>
    public async Task<AccountInfo> GetMeAsync(CancellationToken ct = default) =>
        ToAccount(await api.GetAsync("me", J.JsonElement, ct).ConfigureAwait(false));

    /// <summary>GET /users/{username} → PublicDTO → AccountInfo（他人主页 / 「关于」）。userId 只有云湖按 id 查用户时用，原生后端忽略。</summary>
    public async Task<AccountInfo> GetUserAsync(string username, string? userId = null, CancellationToken ct = default) =>
        ServerMappers.ToAccount(await api.GetAsync($"users/{Q(username)}", J.ServerUser, ct).ConfigureAwait(false));

    /// <summary>原生后端休眠中（Ynhuit 只走云湖）：名字比对由调用方的 CurrentAccount.Name 兜底，这里恒 false。</summary>
    public bool IsMe(string username) => false;

    /// <summary>GET /users/{username}/comments?cursor= → comment.DTO 列表（带 post_title / community）。</summary>
    public Task<List<CommunityInfo>> GetCreatedBoardsAsync(string username, string? userId = null, CancellationToken ct = default) =>
        Task.FromResult(new List<CommunityInfo>()); // 无此接口后端：空列表

    public async Task<PagedResult<SearchCommentHit>> GetUserCommentsAsync(string username, string? cursor = null, CancellationToken ct = default)
    {
        var page = await api.GetAsync($"users/{Q(username)}/comments{(cursor is null ? "" : "?cursor=" + Q(cursor))}",
            J.PagedResultServerComment, ct).ConfigureAwait(false);
        var hits = page.Items.Select(ServerMappers.ToSearchCommentHit).ToList();
        api.RememberComments(hits.Select(h => h.Comment));   // 之后 保存 / 投票 走 comments/{id}
        return new PagedResult<SearchCommentHit> { Items = hits, NextCursor = page.NextCursor };
    }

    /// <summary>GET /me/saved?type=all|posts|comments&amp;cursor= → saved.ItemDTO 列表（{type, saved_at, post | comment}）。type=all 不发送。</summary>
    public async Task<PagedResult<SavedItem>> GetSavedAsync(string type = SavedTypes.All, string? cursor = null, CancellationToken ct = default)
    {
        var qs = new List<string>();
        if (type != SavedTypes.All) qs.Add("type=" + Q(type));
        if (cursor is not null) qs.Add("cursor=" + Q(cursor));
        var page = await api.GetAsync("me/saved" + (qs.Count == 0 ? "" : "?" + string.Join("&", qs)), J.PagedResultServerSavedItem, ct).ConfigureAwait(false);
        var items = page.Items.Select(ServerMappers.ToSavedItem).Where(x => x is not null).Select(x => x!).ToList();
        api.RememberComments(items.Where(x => x.Comment is not null).Select(x => x.Comment!.Comment));
        return new PagedResult<SavedItem> { Items = items, NextCursor = page.NextCursor };
    }

    /// <summary>PATCH /me {display_name, bio}（NSFW / 内容可见性服务端暂不收）。</summary>
    public async Task<AccountInfo> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken ct = default) =>
        ToAccount(await api.SendAsync(HttpMethod.Patch, "me", new ServerProfileRequest { DisplayName = request.DisplayName, Bio = request.About },
            J.ServerProfileRequest, J.JsonElement, ct).ConfigureAwait(false));

    /// <summary>头像：GET /media/{id} 取地址 → PATCH /me {avatar_url}。横幅服务端暂无字段，仍走旧路径（Pending）。</summary>
    public async Task<AccountInfo> SetProfileImageAsync(string kind, string mediaId, CancellationToken ct = default)
    {
        if (kind != "avatar")
            return await Pending(api.PostAsync($"me/profile/{Q(kind)}", new ProfileImageRequest { MediaId = mediaId }, J.ProfileImageRequest, J.AccountInfo, ct)).ConfigureAwait(false);
        var media = await api.GetAsync($"media/{Q(mediaId)}", J.JsonElement, ct).ConfigureAwait(false);
        var url = Str(media, "url");
        if (string.IsNullOrEmpty(url)) throw new ApiException(Loc.T("api.imageProcessing"), 409);
        return ToAccount(await api.SendAsync(HttpMethod.Patch, "me", new ServerProfileRequest { AvatarUrl = url },
            J.ServerProfileRequest, J.JsonElement, ct).ConfigureAwait(false));
    }

    /// <summary>GET /users/{u}/posts（服务端按时间倒序，sort / t / filter 暂忽略）。</summary>
    public async Task<PagedResult<PostDto>> GetUserPostsAsync(string username, string sort, string? time, string filter, string? cursor = null, CancellationToken ct = default)
    {
        var qs = $"sort={Q(sort)}&filter={Q(filter)}";
        if (time is not null) qs += "&t=" + Q(time);
        if (cursor is not null) qs += "&cursor=" + Q(cursor);
        return ServerMappers.ToPostPage(await api.GetAsync($"users/{Q(username)}/posts?{qs}", J.PagedResultServerPost, ct).ConfigureAwait(false));
    }

    public Task<ContributionStats> GetContributionStatsAsync(string username, CancellationToken ct = default) =>
        Pending(api.GetAsync($"users/{Q(username)}/stats", J.ContributionStats, ct));

    public Task<List<AchievementCategory>> GetAchievementsAsync(string username, CancellationToken ct = default) =>
        Pending(api.GetAsync($"users/{Q(username)}/achievements", J.ListAchievementCategory, ct));

    public Task<AccountInfo> SetSocialLinksAsync(List<SocialLink> links, CancellationToken ct = default) =>
        Pending(api.PostAsync("me/social-links", new SocialLinksRequest { Links = links }, J.SocialLinksRequest, J.AccountInfo, ct));
}

public sealed class HttpSearchService(ApiClient api) : ISearchService
{
    private static ApiJsonContext J => ApiJsonContext.Default;

    public Task<List<TrendingItem>> GetTrendingAsync(CancellationToken ct = default) =>
        api.GetAsync("search/trending", J.ListTrendingItem, ct);

    public async Task<List<PopularCommunity>> GetPopularCommunitiesAsync(CancellationToken ct = default) =>
        (await api.GetAsync("search/popular-communities", J.ListServerPopularCommunity, ct).ConfigureAwait(false)).Select(ServerMappers.ToPopular).ToList();

    public async Task<SearchSuggestions> SuggestAsync(string query, CancellationToken ct = default) =>
        ServerMappers.ToSuggestions(await api.GetAsync($"search/suggest?q={Q(query)}", J.ServerSuggestions, ct).ConfigureAwait(false));

    /// <summary>GET search?q&amp;type&amp;sort&amp;time&amp;community&amp;cursor → 按 type 是 post.DTO / comment.DTO / community.CommunityDTO / user.PublicDTO 列表。
    /// 默认值（type=posts、sort=relevance、time=all）不发送；communities / users 不带 sort / time / community（服务端会 400）。</summary>
    public async Task<SearchPage> SearchAsync(string query, string type = SearchTypes.Posts, string sort = SearchSorts.Relevance, string? time = null,
        string? community = null, string? cursor = null, CancellationToken ct = default)
    {
        var qs = new List<string> { "q=" + Q(query.Trim()) };
        if (type != SearchTypes.Posts) qs.Add("type=" + Q(type));
        if (SearchTypes.SupportsSortAndTime(type))
        {
            if (sort != SearchSorts.Relevance) qs.Add("sort=" + Q(sort));
            if (time is not null && time != "all") qs.Add("time=" + Q(time));
            if (!string.IsNullOrEmpty(community)) qs.Add("community=" + Q(community));
        }
        if (cursor is not null) qs.Add("cursor=" + Q(cursor));
        var url = "search?" + string.Join("&", qs);
        var page = new SearchPage { Type = type };
        switch (type)
        {
            case SearchTypes.Comments:
                var cs = await api.GetAsync(url, J.PagedResultServerComment, ct).ConfigureAwait(false);
                page.Comments = cs.Items.Select(ServerMappers.ToSearchCommentHit).ToList();
                api.RememberComments(page.Comments.Select(h => h.Comment).ToList());
                page.NextCursor = cs.NextCursor;
                break;
            case SearchTypes.Communities:
                var cm = await api.GetAsync(url, J.PagedResultServerCommunity, ct).ConfigureAwait(false);
                page.Communities = cm.Items.Select(ServerMappers.ToCommunity).ToList();
                page.NextCursor = cm.NextCursor;
                break;
            case SearchTypes.Users:
                var us = await api.GetAsync(url, J.PagedResultServerUser, ct).ConfigureAwait(false);
                page.Users = us.Items.Select(ServerMappers.ToAccount).ToList();
                page.NextCursor = us.NextCursor;
                break;
            default:
                var ps = ServerMappers.ToPostPage(await api.GetAsync(url, J.PagedResultServerPost, ct).ConfigureAwait(false));
                page.Posts = ps.Items;
                page.NextCursor = ps.NextCursor;
                break;
        }
        return page;
    }

    public Task<List<GifDto>> SearchGifsAsync(string? query, CancellationToken ct = default) =>
        Pending(api.GetAsync("gifs/search" + (string.IsNullOrWhiteSpace(query) ? "" : "?q=" + Q(query)), J.ListGifDto, ct));
}

public sealed class HttpInteractionService(ApiClient api) : IInteractionService
{
    private static ApiJsonContext J => ApiJsonContext.Default;

    /// <summary>POST /posts/{id}/vote 或 /comments/{id}/vote，body {"dir": 1|0|-1}。</summary>
    public Task VoteAsync(string thingId, int dir, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Post, $"{api.ThingPath(thingId)}/vote", new VoteRequest { Dir = dir }, J.VoteRequest, ct);

    /// <summary>POST /posts/{id}/comments，body {parent_id, body}。</summary>
    public async Task<CommentDto> SubmitCommentAsync(string postId, string? parentId, string text, CancellationToken ct = default)
    {
        var c = ServerMappers.ToComment(await api.PostAsync($"posts/{Q(postId)}/comments", new CommentRequest { ParentId = parentId, Body = text },
            J.CommentRequest, J.ServerComment, ct).ConfigureAwait(false));
        api.RememberComments([c]);
        return c;
    }

    /// <summary>PUT（保存）/ DELETE（取消保存）/posts|comments/{id}/save，无请求体，幂等 204（saved/handler.go）。</summary>
    public Task SetSavedAsync(string thingId, bool saved, CancellationToken ct = default) =>
        api.SendAsync(saved ? HttpMethod.Put : HttpMethod.Delete, $"{api.ThingPath(thingId)}/save", ct);

    public Task SetFollowingAsync(string thingId, bool following, CancellationToken ct = default) =>
        Pending(api.SendAsync(HttpMethod.Post, $"things/{Q(thingId)}/follow", new ToggleRequest { Value = following }, J.ToggleRequest, ct));

    /// <summary>PUT（隐藏）/ DELETE（取消隐藏）/posts/{id}/hide，无请求体，幂等 204（saved/handler.go）。
    /// 之后服务端信息流里该帖带 hidden=true，ServerMappers.ToPostPage 跳过。</summary>
    public Task HidePostAsync(string postId, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Put, $"posts/{Q(postId)}/hide", ct);

    public Task UnhidePostAsync(string postId, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Delete, $"posts/{Q(postId)}/hide", ct);

    /// <summary>PATCH /posts/{id}，body {body?, nsfw?, spoiler?}（null 字段不发）→ post.DTO。</summary>
    public async Task<PostDto> UpdatePostAsync(string postId, UpdatePostRequest request, CancellationToken ct = default) =>
        ServerMappers.ToPost(await api.SendAsync(HttpMethod.Patch, $"posts/{Q(postId)}",
            new ServerUpdatePostRequest { Body = request.Body, Nsfw = request.Nsfw, Spoiler = request.Spoiler },
            J.ServerUpdatePostRequest, J.ServerPost, ct).ConfigureAwait(false));

    /// <summary>DELETE /posts/{id}（幂等 204）。</summary>
    public Task DeletePostAsync(string postId, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Delete, $"posts/{Q(postId)}", ct);

    /// <summary>PATCH /comments/{id}，body {"body"} → comment.DTO。</summary>
    public async Task<CommentDto> UpdateCommentAsync(string commentId, string body, CancellationToken ct = default)
    {
        var c = ServerMappers.ToComment(await api.SendAsync(HttpMethod.Patch, $"comments/{Q(commentId)}",
            new ServerUpdateCommentRequest { Body = body }, J.ServerUpdateCommentRequest, J.ServerComment, ct).ConfigureAwait(false));
        api.RememberComments([c]);
        return c;
    }

    /// <summary>DELETE /comments/{id}（幂等 204）。</summary>
    public Task DeleteCommentAsync(string commentId, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Delete, $"comments/{Q(commentId)}", ct);

    public Task BlockUserAsync(string username, CancellationToken ct = default) =>
        Pending(api.SendAsync(HttpMethod.Post, $"users/{Q(username)}/block", ct));

    /// <summary>POST /posts|comments/{id}/report：站规原因 {"reason"}；社区规则（原因 id 为 "rule:{规则id}"）{"reason":"community_rule","rule_id"}。</summary>
    public Task ReportAsync(string thingId, string? reason, CancellationToken ct = default)
    {
        var body = reason is not null && reason.StartsWith(RulePrefix, System.StringComparison.Ordinal)
            ? new ServerReportRequest { Reason = "community_rule", RuleId = reason[RulePrefix.Length..] }
            : new ServerReportRequest { Reason = reason };
        return api.SendAsync(HttpMethod.Post, $"{api.ThingPath(thingId)}/report", body, J.ServerReportRequest, ct);
    }

    private const string RulePrefix = "rule:";

    /// <summary>GET /posts|comments/{id}/report-reasons → {"site":[{reason,title}],"rules":[{id,title,description}]}，摊平成一个列表。</summary>
    public async Task<List<ReportReason>> GetReportReasonsAsync(string thingId, CancellationToken ct = default)
    {
        var e = await api.GetAsync($"{api.ThingPath(thingId)}/report-reasons", J.JsonElement, ct).ConfigureAwait(false);
        if (e.ValueKind == JsonValueKind.Array) return e.Deserialize(J.ListReportReason) ?? new();   // 旧格式
        var list = new List<ReportReason>();
        if (e.TryGetProperty("site", out var site) && site.ValueKind == JsonValueKind.Array)
            foreach (var s in site.EnumerateArray())
                list.Add(new ReportReason { Id = Str(s, "reason") ?? "", Title = Str(s, "title") ?? "" });
        if (e.TryGetProperty("rules", out var rules) && rules.ValueKind == JsonValueKind.Array)
            foreach (var r in rules.EnumerateArray())
                list.Add(new ReportReason { Id = RulePrefix + Str(r, "id"), Title = Str(r, "title") ?? "", Detail = Str(r, "description") });
        return list;
    }

    public Task<ShareLink> GetShareLinkAsync(string thingId, CancellationToken ct = default) =>
        Pending(api.GetAsync($"things/{Q(thingId)}/share-link", J.ShareLink, ct));

    public Task<AwardCatalog> GetAwardsAsync(AwardTarget target, CancellationToken ct = default) =>
        Pending(api.GetAsync($"things/{Q(target.PostId)}/awards", J.AwardCatalog, ct));

    public Task GiveAwardAsync(AwardTarget target, string awardId, string? message, CancellationToken ct = default) =>
        Pending(api.SendAsync(HttpMethod.Post, $"things/{Q(target.PostId)}/awards", new GiveAwardRequest { AwardId = awardId, Message = message }, J.GiveAwardRequest, ct));
}

public sealed class HttpComposeService(ApiClient api) : IComposeService
{
    private static ApiJsonContext J => ApiJsonContext.Default;

    /// <summary>
    /// 三步上传：POST /media {content_type,size} → {media, upload:{method:PUT,url,headers}}；
    /// 把字节 PUT 到 upload.url；POST /media/{id}/complete。还在 processing 时再 GET /media/{id} 等地址（最多约 5 秒）。
    /// </summary>
    public async Task<MediaUpload> UploadMediaAsync(System.IO.Stream content, string fileName, string contentType, CancellationToken ct = default)
    {
        byte[] bytes;
        using (var buf = new System.IO.MemoryStream())
        {
            await content.CopyToAsync(buf, ct).ConfigureAwait(false);
            bytes = buf.ToArray();
        }
        var created = await api.PostAsync("media", new ServerMediaUploadRequest { ContentType = contentType, Size = bytes.Length },
            J.ServerMediaUploadRequest, J.JsonElement, ct).ConfigureAwait(false);
        var media = created.TryGetProperty("media", out var m) ? m : default;
        var id = Str(media, "id") ?? throw new ApiException(Loc.T("api.mediaMissingId"), 0);
        var upload = created.TryGetProperty("upload", out var u) ? u : default;
        var url = Str(upload, "url") ?? throw new ApiException(Loc.T("api.mediaMissingUrl"), 0);
        var headers = new Dictionary<string, string>();
        if (upload.ValueKind == JsonValueKind.Object && upload.TryGetProperty("headers", out var hs) && hs.ValueKind == JsonValueKind.Object)
            foreach (var h in hs.EnumerateObject())
                if (h.Value.ValueKind == JsonValueKind.String) headers[h.Name] = h.Value.GetString()!;
        var body = new ByteArrayContent(bytes);
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        await api.PutUploadAsync(url, body, headers, ct).ConfigureAwait(false);

        var done = await api.SendAsync(HttpMethod.Post, $"media/{Q(id)}/complete", J.JsonElement, ct).ConfigureAwait(false);
        for (var i = 0; i < 5 && string.IsNullOrEmpty(Str(done, "url")) && Str(done, "status") is "processing" or "pending"; i++)
        {
            await Task.Delay(1000, ct).ConfigureAwait(false);
            done = await api.GetAsync($"media/{Q(id)}", J.JsonElement, ct).ConfigureAwait(false);
        }
        if (Str(done, "status") == "failed") throw new ApiException(Str(done, "failure_reason") is { Length: > 0 } r ? r : Loc.T("api.mediaFailed"), 422);
        return new MediaUpload { Id = id, Url = Str(done, "url") ?? "" };
    }

    /// <summary>
    /// POST /communities/{name}/posts {kind,title,body,url,media_ids}。
    /// 服务端暂不支持：poll 类型、AMA、引用评论（这些字段不发送；poll 会被服务端 400 拒绝）。
    /// 转帖（crosspost_parent）和发到个人主页（m/自己）服务端都没有：不发请求（否则会变成一条普通帖子），直接抛「该功能暂未开放」。
    /// </summary>
    public async Task<PostDto> CreatePostAsync(CreatePostRequest request, CancellationToken ct = default)
    {
        if (request.ToProfile || !string.IsNullOrEmpty(request.CrosspostOf))
            throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");
        var s = await api.PostAsync($"communities/{Q(request.Community)}/posts", new ServerCreatePostRequest
        {
            Kind = request.Kind, Title = request.Title,
            Body = string.IsNullOrEmpty(request.Body) ? null : request.Body,
            Url = string.IsNullOrEmpty(request.Url) ? null : request.Url,
            MediaIds = request.MediaIds is { Count: > 0 } ids ? ids : null,
        }, J.ServerCreatePostRequest, J.ServerPost, ct).ConfigureAwait(false);
        var post = ServerMappers.ToPost(s);
        if (string.IsNullOrEmpty(post.Subynhuit)) post.Subynhuit = request.Community;
        return post;
    }
}

public sealed class HttpBotService(ApiClient api) : IBotService
{
    private static ApiJsonContext J => ApiJsonContext.Default;

    public Task<List<BotInfo>> GetMyBotsAsync(CancellationToken ct = default) =>
        api.GetAsync("me/bots", J.ListBotInfo, ct);

    public Task<BotInfo> CreateBotAsync(CreateBotRequest request, CancellationToken ct = default) =>
        api.PostAsync("me/bots", request, J.CreateBotRequest, J.BotInfo, ct);

    public Task<BotInfo> GetBotAsync(string dxbotsIc, CancellationToken ct = default) =>
        api.GetAsync($"me/bots/{Q(dxbotsIc)}", J.BotInfo, ct);

    public Task<BotInfo> UpdateBotAsync(string dxbotsIc, UpdateBotRequest request, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Patch, $"me/bots/{Q(dxbotsIc)}", request, J.UpdateBotRequest, J.BotInfo, ct);

    public Task<BotInfo> SetBotStatusAsync(string dxbotsIc, string status, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Put, $"me/bots/{Q(dxbotsIc)}/status", new BotStatusRequest(status), J.BotStatusRequest, J.BotInfo, ct);

    public Task DeleteBotAsync(string dxbotsIc, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Delete, $"me/bots/{Q(dxbotsIc)}", ct);

    public Task<List<BotToken>> GetTokensAsync(string dxbotsIc, CancellationToken ct = default) =>
        api.GetAsync($"me/bots/{Q(dxbotsIc)}/tokens", J.ListBotToken, ct);

    public Task<NewBotToken> IssueTokenAsync(string dxbotsIc, string? name, CancellationToken ct = default) =>
        api.PostAsync($"me/bots/{Q(dxbotsIc)}/tokens", new IssueTokenRequest(name), J.IssueTokenRequest, J.NewBotToken, ct);

    public Task RevokeTokenAsync(string dxbotsIc, string tokenId, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Delete, $"me/bots/{Q(dxbotsIc)}/tokens/{Q(tokenId)}", ct);

    public Task<BotInfo> UpdateBotProfileAsync(string dxbotsIc, UpdateBotProfileRequest request, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Patch, $"me/bots/{Q(dxbotsIc)}/profile", request, J.UpdateBotProfileRequest, J.BotInfo, ct);

    public Task<BotSettings> GetBotSettingsAsync(string dxbotsIc, CancellationToken ct = default) =>
        api.GetAsync($"me/bots/{Q(dxbotsIc)}/settings", J.BotSettings, ct);

    public Task<BotSettings> UpdateBotSettingsAsync(string dxbotsIc, UpdateBotSettingsRequest request, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Patch, $"me/bots/{Q(dxbotsIc)}/settings", request, J.UpdateBotSettingsRequest, J.BotSettings, ct);

    public Task<PublicBotProfile> GetPublicBotAsync(string dxbotsIc, CancellationToken ct = default) =>
        api.GetAsync($"bots/{Q(dxbotsIc)}", J.PublicBotProfile, ct);

    public Task<PagedResult<PublicBotProfile>> ListPublicBotsAsync(string? cursor = null, CancellationToken ct = default) =>
        api.GetAsync("bots" + (cursor is null ? "" : "?cursor=" + Q(cursor)), J.PagedResultPublicBotProfile, ct);
}

/// <summary>
/// 「与机器人私聊」（/me/bot-chats，后端待实现）。服务器还没有推送时：发送后在 1.5s / 4s / 9s / 20s 各拉一次最新消息，
/// 把新的 bot 消息通过 MessageReceived 送出。后端接上 WebSocket（bot_chat.message 事件）后把轮询换成推送即可，接口不变。
/// </summary>
public sealed class HttpBotChatService(ApiClient api) : IBotChatService
{
    private static ApiJsonContext J => ApiJsonContext.Default;
    private static readonly int[] PollDelaysMs = [1500, 4000, 9000, 20000];
    private readonly HashSet<string> _seen = new();

    public event System.EventHandler<BotChatMessage>? MessageReceived;

    public Task<List<BotConversation>> ListConversationsAsync(CancellationToken ct = default) =>
        api.GetAsync("me/bot-chats", J.ListBotConversation, ct);

    public async Task<PagedResult<BotChatMessage>> GetMessagesAsync(string dxbotsIc, string? cursor = null, CancellationToken ct = default)
    {
        var page = await api.GetAsync($"me/bot-chats/{Q(dxbotsIc)}/messages{(cursor is null ? "" : "?cursor=" + Q(cursor))}",
            J.PagedResultBotChatMessage, ct).ConfigureAwait(false);
        lock (_seen) foreach (var m in page.Items) _seen.Add(m.Id);
        return page;
    }

    public async Task<BotChatMessage> SendMessageAsync(string dxbotsIc, string text, CancellationToken ct = default)
    {
        var sent = await api.PostAsync($"me/bot-chats/{Q(dxbotsIc)}/messages", new SendBotMessageRequest(text),
            J.SendBotMessageRequest, J.BotChatMessage, ct).ConfigureAwait(false);
        lock (_seen) _seen.Add(sent.Id);
        _ = PollRepliesAsync(dxbotsIc);
        return sent;
    }

    private async Task PollRepliesAsync(string dxbotsIc)
    {
        var waited = 0;
        foreach (var d in PollDelaysMs)
        {
            await Task.Delay(d - waited).ConfigureAwait(false);
            waited = d;
            try
            {
                var page = await api.GetAsync($"me/bot-chats/{Q(dxbotsIc)}/messages", J.PagedResultBotChatMessage).ConfigureAwait(false);
                var fresh = new List<BotChatMessage>();
                lock (_seen)
                    foreach (var m in page.Items)
                        if (!m.FromMe && _seen.Add(m.Id)) fresh.Add(m);
                foreach (var m in fresh) MessageReceived?.Invoke(this, m);
                if (fresh.Count > 0) return;
            }
            catch (ApiException) { return; }
        }
    }
}

/// <summary>用户私信会话列表（Ynhuit 自有后端）：服务端没有对应的用户私信接口（只有 bot 私聊），直接抛「暂未开放」。</summary>
public sealed class HttpPendingUserChatService : IUserChatService
{
    public Task<List<UserConversation>> ListConversationsAsync(CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task<PagedResult<ChatMessage>> GetMessagesAsync(string chatId, int chatType, string? beforeMsgId = null, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task<ChatMessage> SendTextAsync(string chatId, int chatType, string text, int contentType = ChatContentType.Text,
        string? quoteMsgId = null, string? quoteText = null, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task<ChatMessage> SendImageAsync(string chatId, int chatType, System.IO.Stream content, string fileName, string contentType,
        string? quoteMsgId = null, string? quoteText = null, string? quoteImageUrl = null, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task RecallAsync(string msgId, string chatId, int chatType, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task RecallBatchAsync(IReadOnlyList<string> msgIds, string chatId, int chatType, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task EditAsync(string msgId, string chatId, int chatType, string text, int contentType = ChatContentType.Text, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task DeleteAsync(string msgId, string chatId, int chatType, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task ForwardAsync(string msgId, int sourceChatType, IReadOnlyList<(string ChatId, int ChatType)> recipients, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task DismissAsync(string chatId, long readUpToMs = 0, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task<GroupInfo> GetGroupInfoAsync(string groupId, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task JoinGroupAsync(string groupId, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task<ShareTargetInfo> ResolveShareAsync(string key, string ts, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task<string> CreateShareLinkAsync(string chatId, int chatType, string chatName, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public Task<List<ChatMessage>> GetUpdatesAsync(string chatId, int chatType, long sinceMs, CancellationToken ct = default) =>
        throw new ApiException(HttpCompat.PendingMessage, 501, null, "unsupported");

    public void EnsureConnected() { }

    public void Disconnect() { }

    public event System.EventHandler<ChatMessage>? MessageReceived;
    public event System.EventHandler<bool>? ConnectionChanged;
}

/// <summary>收件箱（notify 模块，已实现）：列表、未读数、单条已读、全部已读。</summary>
public sealed class HttpNotificationService(ApiClient api) : INotificationService
{
    private static ApiJsonContext J => ApiJsonContext.Default;

    /// <summary>GET /notifications?cursor= → notify.DTO 列表（{"data":[…],"next_cursor"}）。</summary>
    public async Task<PagedResult<NotificationDto>> ListAsync(string? cursor = null, CancellationToken ct = default) =>
        ServerMappers.ToNotificationPage(await api.GetAsync("notifications" + (cursor is null ? "" : "?cursor=" + Q(cursor)),
            J.PagedResultServerNotification, ct).ConfigureAwait(false));

    /// <summary>GET /notifications/unread-count → {"count","capped"}。</summary>
    public async Task<UnreadCount> GetUnreadCountAsync(CancellationToken ct = default)
    {
        var r = await api.GetAsync("notifications/unread-count", J.ServerUnreadCount, ct).ConfigureAwait(false);
        return new UnreadCount { Count = r.Count, Capped = r.Capped };
    }

    /// <summary>POST /notifications/{id}/read（无请求体，204）。</summary>
    public Task MarkReadAsync(string id, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Post, $"notifications/{Q(id)}/read", ct);

    /// <summary>POST /notifications/read-all，body {"up_to"?} → {"marked"}。</summary>
    public async Task<int> MarkAllReadAsync(string? upToId = null, CancellationToken ct = default)
    {
        var r = await api.PostAsync("notifications/read-all", new ServerReadAllRequest { UpTo = upToId },
            J.ServerReadAllRequest, J.ServerReadAllResponse, ct).ConfigureAwait(false);
        return r.Marked;
    }

    private static NotificationSettings ToSettings(ServerNotificationSettings s) => new()
        { PostReply = s.PostReply ?? true, CommentReply = s.CommentReply ?? true, Mention = s.Mention ?? true, Community = s.Community ?? true, Push = s.Push ?? true };

    /// <summary>GET /me/notification-settings → {"post_reply":bool,…}（五个键）。</summary>
    public async Task<NotificationSettings> GetSettingsAsync(CancellationToken ct = default) =>
        ToSettings(await api.GetAsync("me/notification-settings", J.ServerNotificationSettings, ct).ConfigureAwait(false));

    /// <summary>PUT /me/notification-settings，body 只含要改的键 → 改后的全部五个键。</summary>
    public async Task<NotificationSettings> UpdateSettingsAsync(NotificationSettings patch, CancellationToken ct = default)
    {
        var body = new ServerNotificationSettings
            { PostReply = patch.PostReply, CommentReply = patch.CommentReply, Mention = patch.Mention, Community = patch.Community, Push = patch.Push };
        return ToSettings(await api.SendAsync(HttpMethod.Put, "me/notification-settings", body,
            J.ServerNotificationSettings, J.ServerNotificationSettings, ct).ConfigureAwait(false));
    }
}

/// <summary>版主后台（moderation 模块第 11 步，已实现）：规则、队列、操作、封禁、日志。只给 owner / 版主（否则 403 not_moderator）。</summary>
public sealed class HttpModerationService(ApiClient api) : IModerationService
{
    private static ApiJsonContext J => ApiJsonContext.Default;

    private static string Query(params (string Key, string? Value)[] qs)
    {
        var parts = qs.Where(q => !string.IsNullOrEmpty(q.Value)).Select(q => q.Key + "=" + Q(q.Value!)).ToList();
        return parts.Count == 0 ? "" : "?" + string.Join("&", parts);
    }

    /// <summary>GET /communities/{name}/rules → [RuleDTO]（按 position）。</summary>
    public async Task<List<ModRule>> GetRulesAsync(string community, CancellationToken ct = default) =>
        (await api.GetAsync($"communities/{Q(community)}/rules", J.ListServerRule, ct).ConfigureAwait(false)).Select(ServerMappers.ToModRule).ToList();

    /// <summary>PUT /communities/{name}/rules {"rules":[{id?,title,description,applies_to}]} → 保存后的 [RuleDTO]。</summary>
    public async Task<List<ModRule>> SetRulesAsync(string community, IReadOnlyList<ModRule> rules, CancellationToken ct = default)
    {
        var body = new ServerRulesRequest { Rules = rules.Select(ServerMappers.ToRuleInput).ToList() };
        var res = await api.SendAsync(HttpMethod.Put, $"communities/{Q(community)}/rules", body, J.ServerRulesRequest, J.ListServerRule, ct).ConfigureAwait(false);
        return res.Select(ServerMappers.ToModRule).ToList();
    }

    /// <summary>GET /communities/{name}/modqueue?status=&amp;kind=&amp;cursor= → {"data":[QueueItemDTO…],"next_cursor"}。</summary>
    public async Task<PagedResult<ModQueueItem>> GetModQueueAsync(string community, string status = ModQueueStatus.Open, string? kind = null,
        string? cursor = null, CancellationToken ct = default)
    {
        var page = await api.GetAsync($"communities/{Q(community)}/modqueue" + Query(("status", status), ("kind", kind), ("cursor", cursor)),
            J.PagedResultServerQueueItem, ct).ConfigureAwait(false);
        return new PagedResult<ModQueueItem> { Items = page.Items.Select(ServerMappers.ToQueueItem).ToList(), NextCursor = page.NextCursor };
    }

    private static ServerModActionRequest Body(ModActionRequest r) =>
        new() { Action = r.Action, Reason = r.Reason ?? "", NotifyAuthor = r.NotifyAuthor };

    /// <summary>POST /posts/{id}/mod → post.DTO。</summary>
    public async Task<ModActionResult> ModeratePostAsync(string postId, ModActionRequest request, CancellationToken ct = default) =>
        ServerMappers.ToModResult(await api.PostAsync($"posts/{Q(postId)}/mod", Body(request), J.ServerModActionRequest, J.ServerPost, ct).ConfigureAwait(false));

    /// <summary>POST /comments/{id}/mod → comment.DTO。</summary>
    public async Task<ModActionResult> ModerateCommentAsync(string commentId, ModActionRequest request, CancellationToken ct = default) =>
        ServerMappers.ToModResult(await api.PostAsync($"comments/{Q(commentId)}/mod", Body(request), J.ServerModActionRequest, J.ServerComment, ct).ConfigureAwait(false));

    /// <summary>GET /communities/{name}/bans?cursor= → {"data":[BanDTO…],"next_cursor"}。</summary>
    public async Task<PagedResult<CommunityBan>> GetBansAsync(string community, string? cursor = null, CancellationToken ct = default)
    {
        var page = await api.GetAsync($"communities/{Q(community)}/bans" + Query(("cursor", cursor)), J.PagedResultServerBan, ct).ConfigureAwait(false);
        return new PagedResult<CommunityBan> { Items = page.Items.Select(ServerMappers.ToBan).ToList(), NextCursor = page.NextCursor };
    }

    /// <summary>PUT /communities/{name}/bans/{username} {duration_days?, reason, mod_note} → BanDTO。</summary>
    public async Task<CommunityBan> BanUserAsync(string community, string username, BanRequest request, CancellationToken ct = default)
    {
        var body = new ServerBanRequest { DurationDays = request.DurationDays, Reason = request.Reason ?? "", ModNote = request.ModNote ?? "" };
        return ServerMappers.ToBan(await api.SendAsync(HttpMethod.Put, $"communities/{Q(community)}/bans/{Q(username)}", body,
            J.ServerBanRequest, J.ServerBan, ct).ConfigureAwait(false));
    }

    /// <summary>DELETE /communities/{name}/bans/{username}（204）。</summary>
    public Task UnbanUserAsync(string community, string username, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Delete, $"communities/{Q(community)}/bans/{Q(username)}", ct);

    /// <summary>GET /communities/{name}/modlog?action=&amp;cursor= → {"data":[LogDTO…],"next_cursor"}。</summary>
    public async Task<PagedResult<ModLogEntry>> GetModLogAsync(string community, string? action = null, string? cursor = null, CancellationToken ct = default)
    {
        var page = await api.GetAsync($"communities/{Q(community)}/modlog" + Query(("action", action), ("cursor", cursor)),
            J.PagedResultServerModLog, ct).ConfigureAwait(false);
        return new PagedResult<ModLogEntry> { Items = page.Items.Select(ServerMappers.ToModLog).ToList(), NextCursor = page.NextCursor };
    }
}
