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
using Ynhuit.Models;
using Ynhuit.Services.Auth;
using Ynhuit.Services.Data;

namespace Ynhuit.Services.Data.Http;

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

    public async Task<PagedResult<PostDto>> GetHomeFeedAsync(string? cursor = null, CancellationToken ct = default, string? sort = null) =>
        await GetRecommendPageAsync(cursor, ct, reorderFresh: true).ConfigureAwait(false);

    /// <summary>侧栏流行 / 最新：流行按点赞（Score）递减、最新走 post-list typ=4 并按发布时间新到旧；
    /// 都不走主页随机洗牌，同分/同时以发布时间、id 递减兜底，分页顺序稳定确定。</summary>
    public async Task<PagedResult<PostDto>> GetPopularFeedAsync(string sort = "hot", string? cursor = null, CancellationToken ct = default) =>
        await GetRecommendPageAsync(cursor, ct, reorderFresh: false, drawerSort: sort).ConfigureAwait(false);

    private async Task<PagedResult<PostDto>> GetRecommendPageAsync(string? cursor, CancellationToken ct, bool reorderFresh, string? drawerSort = null)
    {
        var page = YunhuMappers.PageFromCursor(cursor);
        // 并行化（P0-1）：分区列表与推荐帖子一起发——以前先等 ba-list 再发 recommend，串行等 2 个 TTFB。
        // 帖子先回来也不等分区缓存热完再映射：映射时分区名按当时已知的缓存解析，查不到留空走作者头部、补拉回填真名，
        // 但这里仍等 baTask 完成再映射——卡片在构造时就把分区名读进 Header，晚到的名字补不进去；
        // 并行本身已省掉一个完整 TTFB（取两者 max 而不是 sum）。EnsureBaCacheAsync 内部已吞异常，不会抛。
        var baTask = _client.EnsureBaCacheAsync(ct);
        var resp = drawerSort == "new"
            ? await _client.PostListAsync(0, YunhuMappers.PageSize, page, typ: 4, ct).ConfigureAwait(false)
            : await _client.PostListRecommendAsync(YunhuMappers.PageSize, page, ct).ConfigureAwait(false);
        // 分区名只是卡片头部文案：ba-list 慢/挂时不能把已回来的帖子堵在门外
        // （以前无上限等，ba 挂满 30s 超时首屏就跟着挂）。等 0.8s 没好就先映射（2026-12-24 再缩，分区名后台补），
        // 分区名留空，ba 缓存后台继续热、补拉回填，不显示假名。
        await Task.WhenAny(baTask, Task.Delay(800)).ConfigureAwait(false);
        var items = YunhuMappers.ArrayFrom(resp, "posts").Select(o => YunhuMappers.ToPost(o, _client)).ToList();
        // 磁盘缓存（P0-3）：只存第一页的原始响应；换页不存。映射在读缓存时重做，不存 PostDto。
        if (cursor is null && items.Count > 0) Services.FeedCache.Save(_client.CurrentUserId?.ToString(), resp);
        // 板块载体帖（规则/介绍/置顶索引）不以普通帖出现在信息流（作者校验后隐藏，成员伪造的不藏）
        var fetched = items.Count;
        items = await YunhuBoardCarriers.FilterHiddenAsync(_client, items, ct: ct).ConfigureAwait(false);
        // fresh 加载重排（只在 cursor 为空的第一页）：推荐接口按分数排、顺序总是一样，冷启动 / 点 dock 小房子
        // 刷新时在这边洗一次 + 翻少量新帖到前面；往下翻（带 cursor）不重洗，顺序稳定。
        if (cursor is null && reorderFresh) items = await ReorderFreshAsync(items, ct).ConfigureAwait(false);
        if (drawerSort == "new")
            items = items.OrderByDescending(p => p.CreatedAt ?? DateTimeOffset.MinValue)
                .ThenByDescending(p => long.TryParse(p.Id, out var id) ? id : 0).ToList();
        else if (drawerSort is not null)
            items = items.OrderByDescending(p => p.Score)
                .ThenByDescending(p => p.CreatedAt ?? DateTimeOffset.MinValue)
                .ThenByDescending(p => long.TryParse(p.Id, out var id) ? id : 0).ToList();
        var total = resp["data"] is System.Text.Json.Nodes.JsonObject d ? YunhuJson.GetInt(d, "total") : 0;
        return new PagedResult<PostDto> { Items = items, Total = total > 0 ? total : null, NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, fetched) };
    }

    /// <summary>
    /// fresh 加载重排 + 新帖补取：页内新帖（24 小时内）少于 2 条时，用 post-list typ=4（最新）补取一页（size 5），
    /// 取最新、页内没有的帖子并进池子一起重排。补取失败不挡信息流（静默放弃，只用推荐页）。只发这一次额外请求。
    /// </summary>
    private async Task<List<PostDto>> ReorderFreshAsync(List<PostDto> items, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (items.Count > 0 && HomeFeedOrder.CountFresh(items, now) < HomeFeedOrder.MinFreshBeforeSupplement)
        {
            try
            {
                using var supplementCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                supplementCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
                var latestResp = await _client.PostListAsync(0, 5, 1, typ: 4, supplementCts.Token).ConfigureAwait(false);
                var seen = new HashSet<string>(items.Select(p => p.Id));
                var extra = YunhuMappers.ArrayFrom(latestResp, "posts")
                    .Select(o => YunhuMappers.ToPost(o, _client))
                    .Where(p => p.Id.Length > 0 && seen.Add(p.Id))
                    .ToList();
                extra = await YunhuBoardCarriers.FilterHiddenAsync(_client, extra, ct: ct).ConfigureAwait(false);
                if (extra.Count > 0) items = items.Concat(extra).ToList();
            }
            catch { /* 补取失败不挡信息流 */ }
        }
        return HomeFeedOrder.Reorder(items, now, pinGlobal: Services.UserSettings.Current.ShowGlobalPinnedPost);
    }

    /// <summary>首页磁盘缓存：读 FeedCache 里的原始 recommend 响应，按当前分区缓存映射。没有缓存返回 null。</summary>
    public Task<(PagedResult<PostDto> Page, DateTimeOffset SavedAt)?> TryGetCachedHomeFeedAsync(CancellationToken ct = default)
    {
        if (!Services.FeedCache.TryLoad(_client.CurrentUserId?.ToString(), out var resp, out var savedAt))
            return Task.FromResult<(PagedResult<PostDto>, DateTimeOffset)?>(null);
        var items = YunhuMappers.ArrayFrom(resp, "posts").Select(o => YunhuMappers.ToPost(o, _client)).ToList();
        items = YunhuBoardCarriers.FilterKnownHidden(items);   // 缓存先显示也不露已知合格载体
        if (items.Count == 0) return Task.FromResult<(PagedResult<PostDto>, DateTimeOffset)?>(null);
        // 冷启动第一眼也不能是上次的顺序：缓存快照同样洗一次（只动显示顺序，不动存盘的原始响应）；
        // 紧接着的后台网络刷新会再洗一次换成新顺序，全程不出现老顺序。
        items = HomeFeedOrder.Reorder(items, DateTimeOffset.UtcNow, pinGlobal: Services.UserSettings.Current.ShowGlobalPinnedPost);
        var page = new PagedResult<PostDto> { Items = items, NextCursor = YunhuMappers.NextCursor(1, YunhuMappers.PageSize, resp, items.Count) };
        return Task.FromResult<(PagedResult<PostDto>, DateTimeOffset)?>((page, savedAt));
    }

    public async Task<PagedResult<PostDto>> GetCommunityPostsAsync(string community, string? flair = null, string? cursor = null,
        string sort = "hot", string? time = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(flair)) throw YunhuPending.Throw();   // 云湖没有 flair 过滤
        var page = YunhuMappers.PageFromCursor(cursor);
        var baId = await _client.ResolveBaIdAsync(community, ct).ConfigureAwait(false);
        var resp = await _client.PostListAsync(baId, YunhuMappers.PageSize, page, typ: 1, ct).ConfigureAwait(false);
        var items = YunhuMappers.ArrayFrom(resp, "posts").Select(o => YunhuMappers.ToPost(o, _client)).ToList();
        var total = items.Count;
        // 三类载体全隐藏；被置顶的原帖不带标记，板块列表照常出现（置顶区是额外展示）
        items = await YunhuBoardCarriers.FilterHiddenAsync(_client, items, ct).ConfigureAwait(false);
        return new PagedResult<PostDto> { Items = items, NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, total) };
    }

    public async Task<PostDto> GetPostAsync(string postId, CancellationToken ct = default)
    {
        var id = YunhuPending.ParseId(postId);
        var resp = await _client.PostDetailAsync(id, ct).ConfigureAwait(false);
        var obj = YunhuMappers.PostObjectFrom(resp) ?? throw new ApiException("帖子不存在", 404, null, "not_found");
        // 详情响应可能把 ba 对象放在 data 层与 post 平级（ba/info 同款形状）：有就先记进缓存再映射。
        if (resp["data"] is JsonObject d && d["ba"] is JsonObject siblingBa
            && YunhuJson.GetLong(siblingBa, "id") == YunhuJson.GetLong(obj, "baId")
            && YunhuJson.GetStr(siblingBa, "name").Length > 0)
            _client.NoteEmbeddedBa(siblingBa);
        return YunhuMappers.ToPost(obj, _client);
    }

    public async Task<List<CommentDto>> GetCommentsAsync(string postId, string sort = "best", CancellationToken ct = default)
    {
        var id = YunhuPending.ParseId(postId);
        var resp = await _client.CommentListAsync(id, YunhuMappers.PageSize, 1, ct).ConfigureAwait(false);
        var roots = YunhuMappers.ArrayFrom(resp, "comments").Select(o => YunhuMappers.ToComment(o, _client)).ToList();
        // 补拉（2026-12-09：官方截图证实 comment-list 的 replies[] 是不全的——Fkma 那条有 4 条回复，
        // 列表只嵌了 1 条，其余 3 条只在 comment-reply-list 里；不补拉，深层回复永远丢）。
        // 信号是每条评论的 repliesNum（Murexide CommentItem / Yhchat_MD3 CommunityComment 都有）：
        // Replies.Count < RepliesNum 说明嵌少了；响应里没给 repliesNum（-1）时只对一级评论补一次。
        // 补拉失败（单条）不挡主列表；轮数 / 总请求数封顶，别把列表拖死。
        await SupplementCommentRepliesAsync(roots, ct).ConfigureAwait(false);
        // 服务端只给两级嵌套：深层回复以“回复 @[id:昵称]:”扁平文本存在，客户端按 parentId/@ 前缀重建树（见 RebuildCommentTree）。
        return YunhuMappers.RebuildCommentTree(roots);
    }

    /// <summary>comment-list 补拉：对 replies 不全的节点调 comment-reply-list 拿完整直接回复，合并去重后再建树。</summary>
    private async Task SupplementCommentRepliesAsync(List<CommentDto> roots, CancellationToken ct)
    {
        const int maxRounds = 3;          // 新补到的回复自己也可能缺口：最多再追两轮（深层链）
        const int maxCalls = 12;          // 一次拉列表最多 12 个补拉请求
        const int maxNodesPerRound = 8;
        const int maxPagesPerNode = 3;    // 每节点最多 3 页（20 条/页，60 条回复封顶）
        var supplemented = new HashSet<string>(StringComparer.Ordinal);
        var calls = 0;

        List<CommentDto> Flatten()
        {
            var flat = new List<CommentDto>();
            void Walk(CommentDto n) { flat.Add(n); foreach (var r in n.Replies) Walk(r); }
            foreach (var r in roots) Walk(r);
            return flat;
        }

        for (var round = 0; round < maxRounds && calls < maxCalls; round++)
        {
            var flat = Flatten();
            var seen = new HashSet<string>(flat.Select(n => n.Id), StringComparer.Ordinal);
            // 缺口 = 服务端说的回复数 - 已嵌的回复数；没给 repliesNum 的一级评论算缺口 1（只补一次）。
            var candidates = flat
                .Select((n, i) => (Node: n, Index: i, Deficit: n.RepliesNum >= 0
                    ? n.RepliesNum - n.Replies.Count
                    : (roots.Contains(n) ? 1 : 0)))
                .Where(c => c.Deficit > 0 && c.Node.Id.Length > 0 && !supplemented.Contains(c.Node.Id)
                    && long.TryParse(c.Node.Id, out var cid) && cid > 0)
                .OrderByDescending(c => c.Deficit).ThenBy(c => c.Index)
                .Take(maxNodesPerRound)
                .ToList();
            if (candidates.Count == 0) break;
            foreach (var c in candidates) supplemented.Add(c.Node.Id);

            var fetches = candidates.Select(async c =>
            {
                try { return (c.Node, Replies: await FetchCommentRepliesAsync(long.Parse(c.Node.Id), maxPagesPerNode, ct).ConfigureAwait(false)); }
                catch (Exception) { return (c.Node, Replies: new List<CommentDto>()); }   // 单条补拉失败不挡主列表
            }).ToList();
            var results = await Task.WhenAll(fetches).ConfigureAwait(false);
            calls += candidates.Count;
            var attached = 0;
            foreach (var (node, replies) in results)
            {
                foreach (var r in replies)
                {
                    if (r.Id.Length == 0 || !seen.Add(r.Id)) continue;   // 同 id 只留一份
                    node.Replies.Add(r);
                    attached++;
                }
            }
            if (attached == 0) break;   // 这轮一个没补上，再追也不会有
        }
    }

    /// <summary>调 comment-reply-list 拿某条评论的直接回复（分页追到 total 或 3 页为止）。</summary>
    private async Task<List<CommentDto>> FetchCommentRepliesAsync(long commentId, int maxPages, CancellationToken ct)
    {
        var all = new List<CommentDto>();
        for (var page = 1; page <= maxPages; page++)
        {
            var resp = await _client.CommentReplyListAsync(commentId, YunhuMappers.PageSize, page, ct).ConfigureAwait(false);
            var items = YunhuMappers.ArrayFrom(resp, "comments").Select(o => YunhuMappers.ToComment(o, _client)).ToList();
            all.AddRange(items);
            var total = resp["data"] is JsonObject d ? YunhuJson.GetInt(d, "total") : 0;
            if (total <= 0 || all.Count >= total || items.Count == 0) break;
        }
        return all;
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
        var info = YunhuMappers.ToCommunityFromBaInfo(resp) ?? throw new ApiException("分区不存在", 404, null, "not_found");
        // 版主入口：只有我创建的分区才显示（ba/list-by-create，会话内只拉一次；CurrentUserId 未知时不显示）。
        info.IsModerator = await _client.IsCreatedByMeAsync(baId, ct).ConfigureAwait(false);
        await EnrichCarriersAsync(info, baId, ct).ConfigureAwait(false);
        return info;
    }

    public async Task<CommunityInfo> GetCommunityByIdAsync(string id, CancellationToken ct = default)
    {
        if (!long.TryParse(id, out var baId) || baId <= 0)
            throw new ApiException("板块不存在", 404, null, "not_found");
        var resp = await _client.BaInfoAsync(baId, ct).ConfigureAwait(false);
        var info = YunhuMappers.ToCommunityFromBaInfo(resp) ?? throw new ApiException("板块不存在", 404, null, "not_found");
        info.IsModerator = await _client.IsCreatedByMeAsync(baId, ct).ConfigureAwait(false);
        await EnrichCarriersAsync(info, baId, ct).ConfigureAwait(false);
        return info;
    }

    /// <summary>板块资料补载体：作者校验缓存喂入 + 发现载体，介绍进 Description、精华进 Essence。
    /// 发现失败不挡板块打开（载体区显示空）。</summary>
    private async Task EnrichCarriersAsync(CommunityInfo info, long baId, CancellationToken ct)
    {
        YunhuBoardCarriers.NoteBoard(info);
        try
        {
            var set = await YunhuBoardCarriers.DiscoverAsync(_client, baId, ct: ct).ConfigureAwait(false);
            if (set.Intro is not null) info.IntroPostId = set.Intro.Id;
            if (set.Intro is not null && string.IsNullOrEmpty(info.Description))
                // 板块主页头部是纯文本摘要（详情「描述」区走 GetAbout 渲染 Markdown 原文）
                info.Description = Controls.MarkdownView.ToPlainText(set.Intro.BodyNoFlair);
            foreach (var pin in set.Essence)
                info.Essence.Add(new PinnedPost(pin.DisplayTitle, pin.Image) { PostId = pin.Id });
        }
        catch { /* 载体发现失败：板块照常打开 */ }
    }

    public async Task<List<CommunityInfo>> GetMyCommunitiesAsync(CancellationToken ct = default)
    {
        var resp = await _client.BaListAsync(1, 100, 1, ct).ConfigureAwait(false);
        var list = YunhuMappers.ArrayFrom(resp, "ba").Select(YunhuMappers.ToCommunity).ToList();
        foreach (var c in list) c.IsSubscribed = true;   // typ=1 就是已关注列表
        BoardFollowState.NoteFollowingList(list);   // 回填卡片/详情订阅态（广播纠正白色「订阅」）
        return list;
    }

    public async Task<PagedResult<CommunityInfo>> GetAllCommunitiesAsync(string? cursor = null, CancellationToken ct = default)
    {
        var page = YunhuMappers.PageFromCursor(cursor);
        var resp = await _client.BaListAsync(4, YunhuMappers.PageSize, page, ct).ConfigureAwait(false);   // typ=4 全部板块
        var items = YunhuMappers.ArrayFrom(resp, "ba").Select(YunhuMappers.ToCommunity).ToList();
        var total = resp["data"] is System.Text.Json.Nodes.JsonObject d ? YunhuJson.GetInt(d, "total") : 0;
        return new PagedResult<CommunityInfo>
        {
            Items = items,
            Total = total > 0 ? total : null,
            NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, items.Count),
        };
    }

    public async Task SetSubscribedAsync(string name, bool subscribed, CancellationToken ct = default)
    {
        var baId = await _client.ResolveBaIdAsync(name, ct).ConfigureAwait(false);
        // followSource：第一刀传的是 1，文档示例和 Murexide 用的都是 2，已改成 2。
        if (subscribed) await _client.BaFollowAsync(baId, followSource: 2, ct).ConfigureAwait(false);
        else await _client.BaUnfollowAsync(baId, ct).ConfigureAwait(false);
        BoardFollowState.Note(baId, name, subscribed);
    }

    public Task SetFavoriteAsync(string name, bool favorite, CancellationToken ct = default) => throw YunhuPending.Throw();

    /// <summary>建分区时的重名检查：先查分区缓存（第一页只有 100 个，100 名开外的分区不在里面，缓存查不到不等于没占用），
    /// 缓存没有再调 community/search 按名字查，data.ba 里有精确同名的就是已被占用；
    /// 搜索失败时放行、交给服务端裁决（不要因查重失败挡住创建）。</summary>
    public async Task<bool> IsNameAvailableAsync(string name, CancellationToken ct = default)
    {
        await _client.EnsureBaCacheAsync(ct).ConfigureAwait(false);
        if (_client.TryGetBaId(name, out _)) return false;
        try
        {
            var found = await _client.SearchBaNamesAsync(name, ct).ConfigureAwait(false);
            return !found.Any(n => string.Equals(n, name, StringComparison.Ordinal));
        }
        catch { return true; }
    }

    public async Task<CommunityInfo> CreateCommunityAsync(CreateCommunityRequest request, CancellationToken ct = default)
    {
        // ba/create 只要 name + avatar（类型、话题云湖没有地方放；公开介绍创建成功后自动发介绍载体帖保存）。
        var name = (request.Name ?? "").Trim();
        if (name.Length == 0) throw new ApiException("分区名称不能为空", 400, null, "name_empty");
        // 文档：分区名称最多 10 个字；向导输入框同样限 10 字，这里再拦一道（超长名字服务端直接 yunhu_1100）。
        if (name.Length > 10) throw new ApiException("分区名称最多 10 个字", 400, null, "name_too_long");
        // 分区缓存 + 搜索里有精确同名就是已被占用（缓存里的都是真实存在的分区，不会误判）；都查不到的交给服务端裁决。
        if (!await IsNameAvailableAsync(name, ct).ConfigureAwait(false))
            throw new ApiException("该名称已被占用", 409, null, "name_taken");
        // 头像必须是真实 URL：官方客户端用同名 emoji 板块、带上传后的头像 URL 建成功，Ynhuit 不带头像（空串/缺省）
        // 被服务端以 yunhu_1100 拒掉；Murexide 的创建对话框也是先上传头像再提交。没选头像不提交（向导提交前也拦，这里再拦一道）。
        var avatar = (request.AvatarUrl ?? "").Trim();
        if (avatar.Length == 0) throw new ApiException("请先为板块选一张头像", 400, null, "avatar_required");
        JsonObject resp;
        try
        {
            resp = await _client.BaCreateAsync(name, avatar, ct).ConfigureAwait(false);
        }
        catch (ApiException e) when (e.Code == "yunhu_1100")
        {
            // 服务端对重名没有更细的区分，统一回 1100“请求参数错误”；名字（长度 1–10 字）与头像（真实 URL）都合规时，
            // 最可能的剩余原因就是重名，直接写进提示里。
            throw new ApiException("请求参数错误：名字可能已被占用，换个名字试试", 0, e, "yunhu_1100");
        }
        // 成功响应 data 里只有一个 id（没有 ba 对象、没有 name）：拿 id 再拉一次 ba/info 补全，不要返回假板块。
        var newId = YunhuMappers.BaCreateIdFrom(resp);
        if (newId <= 0) throw new ApiException("创建失败：服务端没有返回分区 ID", 0, null, "create_no_id");
        _client.NoteCreatedBa(newId);
        // 云湖离谱逻辑：创建板块默认不关注自己创建的板块，建完在已关注列表里找不到。
        // 客户端补上：创建成功立刻自动关注（followSource 与手动关注一致传 2）。
        // 关注失败不回滚创建：静默重试一次，还失败就标记 AutoFollowFailed，向导提示手动关注。
        var followed = false;
        for (var attempt = 0; attempt < 2 && !followed; attempt++)
        {
            try { await _client.BaFollowAsync(newId, followSource: 2, ct).ConfigureAwait(false); followed = true; }
            catch (OperationCanceledException) { throw; }
            catch { /* 重试一次；两次都失败走 AutoFollowFailed 提示 */ }
        }
        // 公开介绍存介绍载体帖（向导第 4 步描述的落点）：创建成功自动发，失败不挡创建，
        // 标记 IntroCarrierFailed 由向导提示去版主工具补。介绍为空不发。
        var introFailed = false;
        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            try { await YunhuBoardCarriers.SaveAsync(_client, newId, BoardCarrierType.Intro, request.Description.Trim(), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { introFailed = true; }
        }
        try
        {
            var infoResp = await _client.BaInfoAsync(newId, ct).ConfigureAwait(false);
            var info = YunhuMappers.ToCommunityFromBaInfo(infoResp);
            if (info is not null)
            {
                info.IsNew = true;
                info.IsModerator = true; // 创建者就是分区所有者，版主工具入口立刻显示
                info.IsSubscribed = followed || info.IsSubscribed;
                info.AutoFollowFailed = !followed;
                info.IntroCarrierFailed = introFailed;
                info.Description = request.Description; // 已存介绍载体帖；本地先显示，不等发现
                YunhuBoardCarriers.NoteBoard(info);
                return info;
            }
        }
        catch { /* ba/info 失败也别把创建说成失败：用真实 id 回落 */ }
        return new CommunityInfo
        {
            Id = newId.ToString(),
            Name = name,
            Icon = avatar,
            IconColor = ServerMappers.AvatarColor(name),
            Description = request.Description,
            StatsLine = "0 成员 · 0 帖",
            IsSubscribed = followed,
            AutoFollowFailed = !followed,
            IntroCarrierFailed = introFailed,
            IsNew = true,
            IsModerator = true,
        };
    }

    public Task<bool> IsMyCreatedCommunityAsync(long baId, CancellationToken ct = default) =>
        _client.IsCreatedByMeAsync(baId, ct);

    public async Task SaveBaSettingsAsync(long baId, int visibleRange, int publishAuthority, CancellationToken ct = default)
    {
        await _client.BaManageAsync(baId, visibleRange, publishAuthority, ct).ConfigureAwait(false);
    }

    public async Task SetBaManagerAsync(long baId, string userId, int userLevel, CancellationToken ct = default)
    {
        await _client.BaManageSettingAsync(baId, userId, userLevel, ct).ConfigureAwait(false);
    }

    public async Task<(List<BaFollower> Followers, int Total)> GetBaFollowersAsync(long baId, int size, int page, string? memberName = null, CancellationToken ct = default)
    {
        var resp = await _client.FollowerListAsync(baId, size, page, memberName, ct).ConfigureAwait(false);
        return YunhuMappers.FollowerListFrom(resp);
    }

    public async Task<CommunityAbout> GetAboutAsync(string name, CancellationToken ct = default)
    {
        var baId = await _client.ResolveBaIdAsync(name, ct).ConfigureAwait(false);
        var resp = await _client.BaInfoAsync(baId, ct).ConfigureAwait(false);
        var info = YunhuMappers.ToCommunityFromBaInfo(resp) ?? throw new ApiException("分区不存在", 404, null, "not_found");
        YunhuBoardCarriers.NoteBoard(info);
        // 描述/规则来自载体帖（云湖板块本身没有这两个字段）：介绍→描述区，规则→社区规则区，正文 Markdown。
        var set = await YunhuBoardCarriers.DiscoverAsync(_client, baId, ct: ct).ConfigureAwait(false);
        return new CommunityAbout
        {
            Description = set.Intro?.BodyNoFlair ?? "",
            RulesMarkdown = set.Rules?.BodyNoFlair,
            Topic = null, Rules = new(), Widgets = new(), Moderators = new(), InstalledApps = new(),
        };
    }

    public Task<bool> IsAuthorizedCarrierAsync(PostDto post, CancellationToken ct = default) =>
        YunhuBoardCarriers.IsAuthorizedCarrierAsync(_client, post, ct);

    public async Task<(string? PostId, string Body)> GetCarrierForEditAsync(
        string name, BoardCarrierType type, CancellationToken ct = default)
    {
        var baId = await _client.ResolveBaIdAsync(name, ct).ConfigureAwait(false);
        var set = await YunhuBoardCarriers.DiscoverAsync(_client, baId, force: true, ct).ConfigureAwait(false);
        var post = type == BoardCarrierType.Rules ? set.Rules : set.Intro;
        return (post?.Id, post?.BodyNoFlair ?? "");
    }

    public async Task<string> SaveCarrierAsync(
        string name, BoardCarrierType type, string markdownBody, CancellationToken ct = default)
    {
        var baId = await _client.ResolveBaIdAsync(name, ct).ConfigureAwait(false);
        return await YunhuBoardCarriers.SaveAsync(_client, baId, type, markdownBody, ct).ConfigureAwait(false);
    }

    public async Task MovePostAsync(string postId, string targetCommunity, CancellationToken ct = default)
    {
        var baId = await _client.ResolveBaIdAsync(targetCommunity, ct).ConfigureAwait(false);
        await _client.PostMoveAsync(baId, YunhuPending.ParseId(postId), ct).ConfigureAwait(false);
    }

    public Task<bool> SetPostEssenceAsync(PostDto post, bool essence, CancellationToken ct = default) =>
        YunhuBoardCarriers.SetEssenceAsync(_client, post, essence, ct);

    public bool IsPostEssence(PostDto post) =>
        post.BaId is { } baId && YunhuBoardCarriers.IsEssenceKnown(baId, post.Id);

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
        var account = YunhuMappers.ToAccount(info);
        // 简介/性别/生日/所在地不在 user/info 里，在 get-user-data 里：合并进来，
        // 编辑页预填和“我的”页签名都靠它（旧实现从不填，About 永远是空的）。读不到不挡主资料。
        try
        {
            var data = await _client.GetUserDataAsync(ct).ConfigureAwait(false);
            if (data is not null) account = YunhuMappers.WithUserData(account, data);
        }
        catch { /* 资料字段读不到：保留 user/info 的昵称/头像 */ }
        // 注册时间/在线天数不在 user/info 里，在 get-user 里（与他人主页同字段）：
        // 按自己 id 拉一次合并，账户使用时长靠它算；读不到不挡主资料。
        if (id > 0)
        {
            try
            {
                var detail = YunhuMappers.ToAccountFromGetUser(await _client.GetUserByIdAsync(id.ToString(), ct).ConfigureAwait(false));
                account = account with
                {
                    RegisterTime = detail.RegisterTime ?? account.RegisterTime,
                    JoinedAt = detail.JoinedAt ?? account.JoinedAt,
                    OnlineDays = detail.OnlineDays ?? account.OnlineDays,
                    ContinuousOnlineDays = detail.ContinuousOnlineDays ?? account.ContinuousOnlineDays,
                    About = account.About ?? detail.About,
                };
            }
            catch { /* 详情读不到：使用时长格隐藏，不留空白 */ }
        }
        return account;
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
        // 简介/性别/生日/所在地任一有值就走 save-user-data；没给的字段在客户端层沿用现有值，不清掉。
        if (request.About is not null || request.Gender is not null || request.Birthday is not null ||
            request.Province is not null || request.City is not null ||
            request.District is not null || request.LocationCode is not null)
        {
            JsonObject? current = null;
            try { current = await _client.GetUserDataAsync(ct).ConfigureAwait(false); } catch { /* 读不到现有值就只发本次字段 */ }
            await _client.SaveUserDataAsync(request.About, current, ct,
                request.Gender, request.Birthday, request.Province, request.City,
                request.District, request.LocationCode).ConfigureAwait(false);
        }
        return await GetMeAsync(ct).ConfigureAwait(false);
    }

    /// <summary>换头像：mediaId 实际是 UploadMediaAsync 返回的图床完整 URL（Id=Url），
    /// 直接走 edit-avatar proto（edit_avatar_send{url=2}）。横幅云湖没有对应字段，Pending 明示暂未开放。</summary>
    public async Task<AccountInfo> SetProfileImageAsync(string kind, string mediaId, CancellationToken ct = default)
    {
        if (kind != "avatar") throw YunhuPending.Throw();
        if (string.IsNullOrWhiteSpace(mediaId)) throw new ApiException("图片地址为空", 400, null, "validation_failed");
        await _client.EditAvatarAsync(mediaId.Trim(), ct).ConfigureAwait(false);
        _client.CurrentUserAvatar = mediaId.Trim();
        return await GetMeAsync(ct).ConfigureAwait(false);
    }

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
        var fetched = items.Count;
        items = await YunhuBoardCarriers.FilterHiddenAsync(_client, items, ct: ct).ConfigureAwait(false);   // 自己发的载体也不进个人主页列表
        var total = resp["data"] is System.Text.Json.Nodes.JsonObject d ? YunhuJson.GetInt(d, "total") : 0;
        return new PagedResult<PostDto> { Items = items, Total = total > 0 ? total : null, NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, fetched) };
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
        var id = !string.IsNullOrWhiteSpace(userId) ? userId : (await _client.ResolveUserIdAsync(username, ct).ConfigureAwait(false)).Id;
        var data = await _client.GetUserByIdAsync(id, ct).ConfigureAwait(false);
        var account = YunhuMappers.ToAccountFromGetUser(data);
        // 创建的板块个数：ba/list-by-create 传对方 userId（Murexide 他人详情同款）；失败不挡主页
        try
        {
            var boards = await _client.BaListByCreateAsync(id, ct).ConfigureAwait(false);
            account = account with { CreatedBoardCount = YunhuMappers.ArrayFrom(boards, "ba").Count };
        }
        catch { }
        return account;
    }

    public Task<PagedResult<SearchCommentHit>> GetUserCommentsAsync(string username, string? cursor = null, CancellationToken ct = default) => throw YunhuPending.Throw();

    public async Task<List<CommunityInfo>> GetCreatedBoardsAsync(string username, string? userId = null, CancellationToken ct = default)
    {
        var id = !string.IsNullOrWhiteSpace(userId) ? userId : (await _client.ResolveUserIdAsync(username, ct).ConfigureAwait(false)).Id;
        var resp = await _client.BaListByCreateAsync(id, ct).ConfigureAwait(false);
        return YunhuMappers.ArrayFrom(resp, "ba").Select(b => new CommunityInfo
        {
            Id = YunhuJson.GetIdStr(b, "id"),
            Name = YunhuJson.GetStr(b, "name"),
            Icon = YunhuJson.GetStr(b, "avatar") is { Length: > 0 } av ? av : null,
        }).Where(c => c.Name.Length > 0).ToList();
    }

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
        var fetched = posts.Count;
        var kept = await YunhuBoardCarriers.FilterHiddenAsync(_client,
            posts.Select(o => YunhuMappers.ToPost(o, _client)).ToList(), ct: ct).ConfigureAwait(false);
        var items = kept.Select(p => new SavedItem { Type = "post", Post = p }).ToList();
        return new PagedResult<SavedItem> { Items = items, NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, fetched) };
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
            var fetchedPosts = posts.Count;
            posts = await YunhuBoardCarriers.FilterHiddenAsync(_client, posts, ct: ct).ConfigureAwait(false);   // 载体帖不进搜索结果
            if (!string.IsNullOrEmpty(community))
                posts = posts.Where(p => string.Equals(p.Subynhuit, community, StringComparison.OrdinalIgnoreCase)).ToList();
            result.Posts = posts;
            result.NextCursor = YunhuMappers.NextCursor(page, YunhuMappers.PageSize, resp, fetchedPosts);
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
    /// 云湖只有帖子点赞（post-like），没有踩；dir==-1 直接走“暂未开放”。评论点赞接口未公开，同样暂未开放。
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
            // 评论点赞接口未公开，暂未开放。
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
        // 注意：响应只有 {code:1, msg:"success"} 时（Murexide 的 createComment 也只认 code==1），下面这条 Id="0" 的
        // 本地评论就是正常路径——调用方把它记成 pending，刷新时靠 MergePendingComments 保留/确认，绝不能一刷就抹掉。
        if (resp["data"] is JsonObject d && YunhuJson.GetLong(d, "id") > 0)
        {
            var dto = YunhuMappers.ToComment(d, _client);
            if (dto.ParentId.Length == 0) dto.ParentId = parentId ?? "";
            return dto;
        }
        var now = DateTimeOffset.UtcNow;
        return new CommentDto
        {
            Id = "0",
            ParentId = parentId ?? "",
            SenderId = _client.CurrentUserId?.ToString() ?? "",
            Author = _client.CurrentUserName ?? "我",
            Age = "刚刚",
            Body = text,
            Score = 0,
            MyVote = 0,
            Replies = new(),
            AvatarUrl = _client.CurrentUserAvatar,
            IsMine = true,   // 刚自己发的：本地拼的这条一定是本人的，菜单里要有「编辑」「删除」
            IsPending = true,
            SubmittedAt = now,
            CreatedAt = now,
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
        // 云湖 edit 要 title + content + contentType，Ynhuit 的编辑只给 body：先拉详情拿标题和正文。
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

    // 改评论：云湖没有公开的评论编辑接口，继续 Pending。
    public Task<CommentDto> UpdateCommentAsync(string commentId, string body, CancellationToken ct = default) => throw YunhuPending.Throw();

    /// <summary>删评论：接口未公开，暂未开放。</summary>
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

    /// <summary>分享链接就是帖子深链 yunhu://post-detail?id=&lt;帖子id&gt;（Yhchat_MD3
    /// PostDetailActivity.kt:1761 / UnifiedLinkHandler.kt:45 已证实）：复制链接、分享面板、
    /// 菜单复制链接全走它。id 非法（非纯数字/≤0）才报错，不再抛「暂未开放」。</summary>
    public Task<ShareLink> GetShareLinkAsync(string thingId, CancellationToken ct = default)
    {
        var id = YunhuPending.ParseId(thingId);
        return Task.FromResult(new ShareLink { Url = PostLinkParser.LinkFor(id.ToString()) });
    }
    /// <summary>云湖金币投币：余额取 /v1/user/info 的 coin（proto 字段 8，Murexide user.proto 同证）；
    /// 金额档位与 Yhchat_MD3 打赏对话框一致（0.1/0.5/1/2/5/10，可自定义）。</summary>
    public async Task<AwardCatalog> GetAwardsAsync(AwardTarget target, CancellationToken ct = default)
    {
        var info = await _client.GetUserInfoAsync(ct).ConfigureAwait(false);
        double balance = 0;
        if (info?["coin"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<double>(out var c)) balance = c;
        return new AwardCatalog
        {
            Balance = balance,
            IsCoin = true,
            Notice = Loc.T("award.coinNotice"),
            Awards = new[] { 0.1, 0.5, 1.0, 2.0, 5.0, 10.0 }.Select(a => new AwardDto
            {
                Id = a.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Name = a.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture),
                Cost = a,
            }).ToList(),
        };
    }

    /// <summary>投币：帖子 post-reward{postId,recvId,amount} / 评论 comment-reward{postId,commentId,amount}
    /// （社区文档字段；awardId 即金额）。云湖打赏无附言字段，message 忽略。失败抛服务端原话。</summary>
    public async Task GiveAwardAsync(AwardTarget target, string awardId, string? message, CancellationToken ct = default)
    {
        if (!double.TryParse(awardId, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            throw new ApiException(Loc.T("award.badAmount"), 400, null, "bad_amount");
        var postId = YunhuPending.ParseId(target.PostId);
        if (target.CommentId is { Length: > 0 } cid)
            await _client.CommentRewardAsync(postId, YunhuPending.ParseId(cid), amount, ct).ConfigureAwait(false);
        else if (target.AuthorId is { Length: > 0 } recv)
            await _client.PostRewardAsync(postId, recv, amount, ct).ConfigureAwait(false);
        else
            throw new ApiException(Loc.T("award.noAuthor"), 400, null, "no_author");
    }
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

    /// <summary>转载正文拼装（用户 2026-12-12 定）：云湖没有转载功能，被转载帖子的裸链接
    /// yunhu://post-detail?id=&lt;id&gt; 放正文第一行，后面空一行接用户正文；用户正文为空就只有链接一行。
    /// 就是裸链接、不包 Markdown——官方客户端里显示为帖子链接，本端解析渲染成引用微卡。</summary>
    public static string ComposeCrosspostContent(string crosspostOf, string? userBody)
    {
        var link = PostLinkParser.LinkFor(YunhuPending.ParseId(crosspostOf).ToString());
        // 标识载体必须在正文头：先从用户正文摘下，拼完转载链接再藏回最前面（新帖自己的标识，不继承原帖）
        var (flair, stripped) = FlairCodec.Detach(userBody);
        var body = stripped.Trim();
        var content = string.IsNullOrEmpty(body) ? link : link + "\n\n" + body;
        return flair is null ? content : FlairCodec.Attach(content, flair);
    }

    public async Task<PostDto> CreatePostAsync(CreatePostRequest request, CancellationToken ct = default)
    {
        if (request.ToProfile) throw YunhuPending.Throw();   // 云湖没有个人主页发帖（Ynhuit Http 也一样）
        if (!string.IsNullOrEmpty(request.QuotedCommentId)) throw YunhuPending.Throw();   // 引用评论不在本次范围
        if (request.Poll is not null) throw YunhuPending.Throw();
        if (request.MediaIds is { Count: > 0 }) throw YunhuPending.Throw();   // 云湖 create-article 没有媒体 id 字段：图片要以 ![](url) 嵌进 Markdown 正文（contentType=2），不能走 MediaIds
        string content;
        switch (request.Kind)
        {
            case "text": content = request.Body ?? ""; break;
            case "link": content = request.Url ?? request.Body ?? ""; break;
            default: throw YunhuPending.Throw();   // image / video / poll
        }
        // 转载：裸链接第一行 + 用户正文（标题留空沿用原帖标题由发帖页 VM 填，这里不改标题）。
        if (!string.IsNullOrEmpty(request.CrosspostOf))
            content = ComposeCrosspostContent(request.CrosspostOf, request.Body);
        var baId = await _client.ResolveBaIdAsync(request.Community, ct).ConfigureAwait(false);
        var resp = await _client.PostCreateAsync(baId, request.Title, content, contentType: request.IsMarkdown ? 2 : 1, ct).ConfigureAwait(false);
        // 排障：发帖响应原文记进 crash.log（截断 + 去敏感字段）；真机上详情空白时靠它定性是不是服务端又多给了字段。
        App.LogText("create-post-resp", ScrubResponse(resp));
        // 服务端 id：优先 audioUrl（文档写法），没有就看 data.post / data 自身的 id。
        var newId = YunhuMappers.NewPostIdFrom(resp);
        var obj = YunhuMappers.PostObjectFrom(resp);
        if (obj is not null)
        {
            if (string.IsNullOrEmpty(newId))
            {
                var oid = YunhuJson.GetLong(obj, "id");
                if (oid > 0) newId = oid.ToString();
            }
            // 不要无条件信任 PostObjectFrom：真实响应可能多带 data.post / data.id，
            // ToPost 映射出来却是没标题没正文没作者的空对象——只有标题非空才用服务端对象。
            // 映射本身失败（服务端对象形状异常）也绝不能让发帖成功变报错：跳过服务端对象，走重拉/本地回落。
            try
            {
                var mapped = YunhuMappers.ToPost(obj, _client);
                if (!string.IsNullOrWhiteSpace(mapped.Title))
                {
                    if ((string.IsNullOrEmpty(mapped.Id) || mapped.Id == "0") && !string.IsNullOrEmpty(newId)) mapped.Id = newId;
                    return await AttachCrosspostAsync(mapped, request, content, ct).ConfigureAwait(false);
                }
            }
            catch { /* 映射失败就走重拉/本地回落，别让发帖成功变报错 */ }
        }
        // 服务端对象标题为空：兜底重拉一次真帖子，拉不到才用本地回落。
        if (!string.IsNullOrEmpty(newId) && newId != "0" && long.TryParse(newId, out var nid))
        {
            try
            {
                var detailResp = await _client.PostDetailAsync(nid, ct).ConfigureAwait(false);
                var detailObj = YunhuMappers.PostObjectFrom(detailResp);
                if (detailObj is not null)
                {
                    var detailPost = YunhuMappers.ToPost(detailObj, _client);
                    if (!string.IsNullOrWhiteSpace(detailPost.Title))
                        return await AttachCrosspostAsync(detailPost, request, content, ct).ConfigureAwait(false);
                }
            }
            catch { /* 重拉失败就走本地回落，别让发帖成功变报错 */ }
        }
        // 发帖成功响应是 {code:1, data:{audioUrl: <新帖 ID>}}：audioUrl 里装的就是新帖 ID。
        // 之前这里拼 Id="0" 的假帖子，进详情页永远加载不到真帖。
        // audioUrl 为空/解析不到时保留原回落，别崩。
        return await AttachCrosspostAsync(new PostDto
        {
            Id = string.IsNullOrEmpty(newId) ? "0" : newId,
            BaId = baId,
            Subynhuit = request.Community,
            SubynhuitIcon = _client.TryGetBaAvatar(request.Community, out var baIcon) ? baIcon : null,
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
        }, request, content, ct).ConfigureAwait(false);
    }

    /// <summary>转载发完立刻能显示引用卡：返回帖子的正文保证带裸链接（服务端对象正文为空时用拼好的 content 补），
    /// 并顺手拉一次原帖摘要填 CrosspostParent。拉不到不报错——详情页会按正文链接再解析拉取。</summary>
    private async Task<PostDto> AttachCrosspostAsync(PostDto post, CreatePostRequest request, string content, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.CrosspostOf)) return post;
        if (string.IsNullOrWhiteSpace(post.Body)) post.Body = content;
        if (post.CrosspostParent is null)
        {
            try
            {
                var origResp = await _client.PostDetailAsync(YunhuPending.ParseId(request.CrosspostOf), ct).ConfigureAwait(false);
                var origObj = YunhuMappers.PostObjectFrom(origResp);
                if (origObj is not null)
                {
                    var orig = YunhuMappers.ToPost(origObj, _client);
                    if (!string.IsNullOrWhiteSpace(orig.Title)) post.CrosspostParent = CrosspostParent.From(orig);
                }
            }
            catch { /* 原帖摘要拉不到：靠正文裸链接在详情/卡片里解析，不让发帖成功变报错 */ }
        }
        return post;
    }

    /// <summary>发帖响应记日志前去敏感信息：截断到 2000 字符，token/password 字段的值抹掉。</summary>
    private static string ScrubResponse(JsonObject resp)
    {
        var s = resp.ToJsonString();
        if (s.Length > 2000) s = s[..2000] + "…(truncated)";
        foreach (var key in new[] { "token", "password" })
        {
            var i = 0;
            while (true)
            {
                var k = s.IndexOf($"\"{key}\"", i, StringComparison.OrdinalIgnoreCase);
                if (k < 0) break;
                var colon = s.IndexOf(':', k);
                if (colon < 0) break;
                var q1 = s.IndexOf('"', colon + 1);
                if (q1 < 0) break;
                var q2 = s.IndexOf('"', q1 + 1);
                if (q2 < 0) break;
                s = s[..(q1 + 1)] + "***" + s[q2..];
                i = q2 + 4;
            }
        }
        return s;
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
/// 历史/发送/撤回/编辑走 /v1/msg/*（protobuf，字段号见 YunhuProto）；删除接口未公开，暂未开放；
/// 转发走 /v1/msg/msg-forward（JSON，Murexide 同款）；已读走 /v1/conversation/dismiss-notification（JSON）；
/// 实时走 YunhuChatClient（WebSocket），断线补拉接口未公开，暂未开放。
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
        var userId = _client.CurrentUserId?.ToString();
        List<UserConversation> list;
        try
        {
            var res = await _client.ConversationListAsync(ct).ConfigureAwait(false);
            var server = new List<UserConversation>();
            foreach (var o in res.Items)
                if (Map(o) is { } c) server.Add(c);
            // 服务端行合并进本地缓存：服务端这次没给的旧行（被截断漏掉的旧会话）保留下来，
            // 不再无声消失；失败时读缓存顶上（Murexide 同款：断网显示缓存，不空白页）。
            list = Services.ConversationCache.Merge(userId, server);
        }
        catch (Exception)
        {
            var cached = Services.ConversationCache.Load(userId);
            if (cached.Count == 0) throw;
            list = cached;
        }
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
        var msgId = YunhuProto.NewMsgId();
        await _client.SendChatMessageAsync(new YunhuProto.YunhuSendMessageParams(
            msgId, chatId, chatType, contentType, text, QuoteMsgId: quoteMsgId, QuoteMsgText: quoteText), ct).ConfigureAwait(false);
        return LocalMessage(msgId, chatId, chatType, contentType, text);
    }

    public async Task<ChatMessage> SendImageAsync(string chatId, int chatType, Stream content, string fileName, string contentType,
        string? quoteMsgId = null, string? quoteText = null, string? quoteImageUrl = null, CancellationToken ct = default)
    {
        var uploaded = await _client.UploadChatImageAsync(content, fileName, contentType, ct).ConfigureAwait(false);
        var msgId = YunhuProto.NewMsgId();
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

    // 私信删除接口未公开，暂未开放。
    public Task DeleteAsync(string msgId, string chatId, int chatType, CancellationToken ct = default) =>
        throw YunhuPending.Throw();

    public Task ForwardAsync(string msgId, int sourceChatType, IReadOnlyList<(string ChatId, int ChatType)> recipients, CancellationToken ct = default) =>
        _client.ForwardChatMessageAsync(msgId, sourceChatType, recipients, ct);

    public async Task DismissAsync(string chatId, long readUpToMs = 0, CancellationToken ct = default)
    {
        // 本地乐观清零先行：记已读水位压住缓存/服务端旧未读回弹（红点不等人），
        // 再发服务端 dismiss-notification（普通群聊与通知会话同一条接口）。
        Services.ConversationCache.MarkRead(_client.CurrentUserId?.ToString(), chatId, readUpToMs);
        await _client.DismissConversationAsync(chatId, ct).ConfigureAwait(false);
    }

    public async Task<GroupInfo> GetGroupInfoAsync(string groupId, CancellationToken ct = default)
    {
        var resp = await _client.GroupInfoAsync(groupId, ct).ConfigureAwait(false);
        var d = resp["data"] is JsonObject o ? o : new JsonObject();
        // proto 解码键是 snake_case；服务端若回 JSON 可能是 camelCase，两边都认。
        string S(params string[] keys) { foreach (var k in keys) { var v = YunhuJson.GetStr(d, k); if (v.Length > 0) return v; } return ""; }
        long L(params string[] keys) { foreach (var k in keys) { var v = YunhuJson.GetLong(d, k); if (v != 0) return v; } return 0; }
        var avatar = S("avatar_url", "avatarUrl", "avatar");
        return new GroupInfo
        {
            GroupId = S("group_id", "groupId") is { Length: > 0 } gid ? gid : groupId,
            Name = S("name", "groupName"),
            AvatarUrl = avatar.Length > 0 ? avatar : null,
            Introduction = S("introduction", "intro"),
            CategoryName = S("category_name", "categoryName"),
            DirectJoin = L("direct_join", "directJoin") != 0,
            PermissionLevel = (int)L("permisson_level", "permission_level", "permissionLevel"),
        };
    }

    public async Task JoinGroupAsync(string groupId, CancellationToken ct = default) =>
        await _client.FriendApplyAsync(groupId, UserChatTypes.Group, "通过分享链接添加", ct).ConfigureAwait(false);

    public async Task<ShareTargetInfo> ResolveShareAsync(string key, string ts, CancellationToken ct = default)
    {
        var resp = await _client.ShareInfoAsync(key, ts, ct).ConfigureAwait(false);
        var share = (resp["data"] as JsonObject)?["share"] as JsonObject
            ?? throw new ApiException("分享链接已失效", 404, null, "share_invalid");
        var image = YunhuJson.GetStr(share, "imageUrl");
        if (image.Length > 0 && !image.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            image = "https://chat-img.jwznb.com/" + image.TrimStart('/');
        return new ShareTargetInfo
        {
            ChatId = YunhuJson.GetIdStr(share, "chat_id") is { Length: > 0 } cid ? cid : YunhuJson.GetIdStr(share, "chatId"),
            ChatType = YunhuJson.GetInt(share, "chat_type") is var t and > 0 ? t : YunhuJson.GetInt(share, "chatType"),
            ChatName = YunhuJson.GetStr(share, "chat_name") is { Length: > 0 } n ? n : YunhuJson.GetStr(share, "chatName"),
            ImageUrl = image.Length > 0 ? image : null,
            InviterId = YunhuJson.GetIdStr(share, "user_id") is { Length: > 0 } uid ? uid : YunhuJson.GetIdStr(share, "create_by"),
        };
    }

    public async Task<string> CreateShareLinkAsync(string chatId, int chatType, string chatName, CancellationToken ct = default)
    {
        var resp = await _client.ShareCreateAsync(chatId, chatType, chatName, ct).ConfigureAwait(false);
        var d = resp["data"] as JsonObject ?? throw new ApiException("生成分享链接失败", 503, null, "unavailable");
        var key = YunhuJson.GetStr(d, "key");
        var ts = YunhuJson.GetLong(d, "ts");
        var shareUrl = YunhuJson.GetStr(d, "shareUrl");
        if (key.Length == 0 || ts <= 0) throw new ApiException("生成分享链接失败", 503, null, "unavailable");
        var baseUrl = shareUrl.Length > 0 ? shareUrl : "https://yhfx.jwznb.com/share";
        return $"{baseUrl}?key={Uri.EscapeDataString(key)}&ts={ts}";
    }

    // 断线补拉接口未公开，暂未开放；调用方会静默忽略。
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
/// 版主操作：置顶/取消置顶走 edit-sticky（切换），删帖走 posts/delete；删评论接口未公开，暂未开放；
/// 其余动作（审核通过、驳回举报、锁定、版规、队列、封禁、日志）云湖没有对应接口，继续“暂未开放”。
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

    public async Task<ModActionResult> ModerateCommentAsync(string commentId, ModActionRequest request, CancellationToken ct = default)
    {
        // 删评论接口未公开，暂未开放。
        throw YunhuPending.Throw();
    }

    public Task<PagedResult<CommunityBan>> GetBansAsync(string community, string? cursor = null, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<CommunityBan> BanUserAsync(string community, string username, BanRequest request, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task UnbanUserAsync(string community, string username, CancellationToken ct = default) => throw YunhuPending.Throw();
    public Task<PagedResult<ModLogEntry>> GetModLogAsync(string community, string? action = null, string? cursor = null, CancellationToken ct = default) => throw YunhuPending.Throw();
}
