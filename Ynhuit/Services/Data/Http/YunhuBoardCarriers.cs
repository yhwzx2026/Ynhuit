// 板块载体帖的发现 / 作者校验 / 隐藏过滤 / 保存（规格：workspace/ynhuit-editor-prototype/SPEC-board-carrier.md）。
// 规则/介绍载体在 Ynhuit 全隐藏、渲染进板块详情「描述」「社区规则」；置顶载体进板块主页置顶区。
// 防伪两层：标题尾零宽识别符（BoardCarrierCodec，防低门槛伪造）+ 作者校验
// （只认 ba/info 的 baCreater 创建者 / baMangers 管理员发的，成员带符帖当普通帖不隐藏不渲染）。
// 发现：本地缓存 postId 直拉 → 云湖搜索标题关键词 → 扫板块帖子列表前 3 页；都找不到显示空，不报错。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;

namespace Ynhuit.Services.Data.Http;

/// <summary>一个板块发现到的合格载体：规则/介绍/精华索引各取最新编辑的一篇；
/// Pinned 是按精华索引正文链接顺序拉到的原帖（上限 5，原帖已删跳过）。</summary>
public sealed record BoardCarrierSet(PostDto? Rules, PostDto? Intro, List<PostDto> Essence, PostDto? EssenceIndex = null)
{
    public static readonly BoardCarrierSet Empty = new(null, null, new List<PostDto>());
}

internal static class YunhuBoardCarriers
{
    // ---- 作者校验缓存：baId → 合格作者 id 集（创建者 + 管理员）。ba/info 拉到就记，会话内有效。 ----
    private static readonly ConcurrentDictionary<long, HashSet<string>> Authorized = new();
    private static readonly ConcurrentDictionary<long, Task<HashSet<string>>> AuthorizedInFlight = new();

    /// <summary>ba/info 解析出的板块资料顺手喂给作者校验缓存（GetCommunity 等路径调）。</summary>
    public static void NoteBoard(CommunityInfo info)
    {
        if (!long.TryParse(info.Id, out var baId) || baId <= 0) return;
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (info.CreatorId.Length > 0) set.Add(info.CreatorId);
        foreach (var id in info.ManagerIds) if (id.Length > 0) set.Add(id);
        if (set.Count > 0) Authorized[baId] = set;
    }

    /// <summary>合格作者集：缓存没有就拉一次 ba/info（同板块并发去重）。拉不到/解析不到回空集且不缓存，
    /// 下次再试——校验不过时载体候选按普通帖显示（宁可漏藏，不可把成员的帖子藏掉）。</summary>
    public static async Task<HashSet<string>> AuthorizedAuthorsAsync(YunhuApiClient client, long baId, CancellationToken ct = default)
    {
        if (Authorized.TryGetValue(baId, out var cached)) return cached;
        var task = AuthorizedInFlight.GetOrAdd(baId, _ => FetchAuthorizedAsync(client, baId, ct));
        try { return await task.ConfigureAwait(false); }
        finally { AuthorizedInFlight.TryRemove(baId, out _); }
    }

    private static async Task<HashSet<string>> FetchAuthorizedAsync(YunhuApiClient client, long baId, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var resp = await client.BaInfoAsync(baId, ct).ConfigureAwait(false);
            if (YunhuMappers.ToCommunityFromBaInfo(resp) is { } info)
            {
                if (info.CreatorId.Length > 0) set.Add(info.CreatorId);
                foreach (var id in info.ManagerIds) if (id.Length > 0) set.Add(id);
            }
        }
        catch { /* 拉不到不缓存，下次重试 */ }
        // baCreater 解析不到时的兜底：我创建的板块，我自己发的载体当然合格（ba/list-by-create 判断）。
        if (client.CurrentUserId is { } me && me > 0 && !set.Contains(me.ToString()))
        {
            try { if (await client.IsCreatedByMeAsync(baId, ct).ConfigureAwait(false)) set.Add(me.ToString()); }
            catch { /* 判断不了就算了 */ }
        }
        if (set.Count > 0) Authorized[baId] = set;
        return set;
    }

    /// <summary>这篇是不是合格载体（识别符对得上本板块 + 作者是创建者/管理员）。</summary>
    public static async Task<bool> IsAuthorizedCarrierAsync(YunhuApiClient client, PostDto post, CancellationToken ct = default)
    {
        if (post.Carrier is not { } carrier || post.AuthorId.Length == 0) return false;
        var authors = await AuthorizedAuthorsAsync(client, carrier.BaId, ct).ConfigureAwait(false);
        return authors.Contains(post.AuthorId);
    }

    /// <summary>
    /// 列表隐藏过滤：合格载体（规则/介绍/精华索引）不以普通帖出现（信息流/板块列表/搜索/个人主页/已保存）。
    /// 被置顶的原帖不带标记，各处照常可见；置顶区是板块主页顶部额外展示。
    /// 成员伪造的带符帖（作者不合格）原样保留。没有载体候选时零额外请求。
    /// </summary>
    public static async Task<List<PostDto>> FilterHiddenAsync(
        YunhuApiClient client, List<PostDto> posts, CancellationToken ct = default)
    {
        var candidates = posts.Where(p => p.Carrier is not null).ToList();
        if (candidates.Count == 0) return posts;
        var baIds = candidates.Select(p => p.Carrier!.BaId).Distinct().ToList();
        var authorSets = await Task.WhenAll(baIds.Select(async baId =>
            (baId, Authors: await AuthorizedAuthorsAsync(client, baId, ct).ConfigureAwait(false)))).ConfigureAwait(false);
        var byBa = authorSets.ToDictionary(x => x.baId, x => x.Authors);
        var hidden = new HashSet<PostDto>();
        foreach (var p in candidates)
        {
            if (p.AuthorId.Length == 0 || !byBa[p.Carrier!.BaId].Contains(p.AuthorId)) continue;
            hidden.Add(p);
        }
        return hidden.Count == 0 ? posts : posts.Where(p => !hidden.Contains(p)).ToList();
    }

    /// <summary>同步版隐藏过滤（首页磁盘缓存先显示时用）：只藏作者校验缓存已知的合格载体，
    /// 不发请求；缓存里没有的等后台刷新走 FilterHiddenAsync 再藏。</summary>
    public static List<PostDto> FilterKnownHidden(List<PostDto> posts) =>
        posts.Where(p => !(p.Carrier is { } c
            && p.AuthorId.Length > 0
            && Authorized.TryGetValue(c.BaId, out var authors) && authors.Contains(p.AuthorId))).ToList();

    // ---- 发现 ----
    private static readonly ConcurrentDictionary<long, (BoardCarrierSet Set, DateTimeOffset At)> Discovered = new();
    private static readonly TimeSpan DiscoverTtl = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 发现板块的合格载体。顺序：会话缓存（5 分钟）→ 本地缓存 postId 直拉详情校验 →
    /// 搜索「板块规则」/「板块介绍」+ 扫板块列表前 3 页（并行）→ 合并取最新。
    /// 任何一步失败都不抛：找不到就空，板块详情显示空区不报错。
    /// </summary>
    public static async Task<BoardCarrierSet> DiscoverAsync(
        YunhuApiClient client, long baId, bool force = false, CancellationToken ct = default)
    {
        if (baId <= 0) return BoardCarrierSet.Empty;
        if (!force && Discovered.TryGetValue(baId, out var hit) && DateTimeOffset.UtcNow - hit.At < DiscoverTtl)
            return hit.Set;
        try
        {
            var authors = await AuthorizedAuthorsAsync(client, baId, ct).ConfigureAwait(false);
            if (authors.Count == 0) return BoardCarrierSet.Empty;   // 校验不了作者就不认载体（防注入优先）

            var found = new Dictionary<string, PostDto>(StringComparer.Ordinal);
            void Consider(PostDto p)
            {
                if (p.Carrier is { } c && c.BaId == baId && p.AuthorId.Length > 0 && authors.Contains(p.AuthorId)
                    && p.Id.Length > 0 && p.Id != "0")
                    found[p.Id] = p;
            }

            // 1) 本地缓存 postId 直拉（详情带全文，规则/介绍不用再补拉）
            var cached = LoadCachedIds(baId);
            if (cached is not null)
            {
                var ids = new[] { cached.RulesId, cached.IntroId, cached.EssenceIndexId }
                    .Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).Distinct().ToList();
                var details = await Task.WhenAll(ids.Select(async id =>
                {
                    try { return await FetchDetailAsync(client, id, ct).ConfigureAwait(false); }
                    catch { return null; }
                })).ConfigureAwait(false);
                foreach (var d in details) if (d is not null) Consider(d);
                // 缓存三类都齐了就不用再搜再扫（TTL 过期后重发现）
                if (found.Values.Any(p => p.Carrier!.Type == BoardCarrierType.Rules)
                    && found.Values.Any(p => p.Carrier!.Type == BoardCarrierType.Intro)
                    && found.Values.Any(p => p.Carrier!.Type == BoardCarrierType.Essence))
                    return await FinishAsync(client, baId, found.Values, ct).ConfigureAwait(false);
            }

            // 2) 搜索标题关键词 + 扫板块列表前 3 页，并行
            var searches = new[] { BoardCarrierCodec.RulesTitle, BoardCarrierCodec.IntroTitle, BoardCarrierCodec.EssenceTitle, BoardCarrierCodec.PinnedTitle }.Select(async kw =>
            {
                try
                {
                    var resp = await client.SearchAsync(3, kw, YunhuMappers.PageSize, 1, ct).ConfigureAwait(false);
                    return YunhuMappers.ArrayFrom(resp, "posts").Select(o => YunhuMappers.ToPost(o, client)).ToList();
                }
                catch { return new List<PostDto>(); }
            });
            var scans = Enumerable.Range(1, 3).Select(async page =>
            {
                try
                {
                    var resp = await client.PostListAsync(baId, YunhuMappers.PageSize, page, typ: 1, ct).ConfigureAwait(false);
                    return YunhuMappers.ArrayFrom(resp, "posts").Select(o => YunhuMappers.ToPost(o, client)).ToList();
                }
                catch { return new List<PostDto>(); }
            });
            foreach (var batch in await Task.WhenAll(searches.Concat(scans)).ConfigureAwait(false))
                foreach (var p in batch) Consider(p);

            // 3) 规则/介绍/精华索引正文要全文：列表/搜索给的是预览，选中的补拉详情，再按索引拉原帖
            return await FinishAsync(client, baId, found.Values, ct).ConfigureAwait(false);
        }
        catch { return BoardCarrierSet.Empty; }
    }

    private static async Task<BoardCarrierSet> FinishAsync(
        YunhuApiClient client, long baId, IEnumerable<PostDto> found, CancellationToken ct)
    {
        var picked = PickLatest(found);
        var rules = await FullBodyAsync(client, picked.Rules, ct).ConfigureAwait(false);
        var intro = await FullBodyAsync(client, picked.Intro, ct).ConfigureAwait(false);
        var index = await FullBodyAsync(client, picked.EssenceIndex, ct).ConfigureAwait(false);
        var pinned = await FetchEssenceOriginalsAsync(client, index, ct).ConfigureAwait(false);
        var result = new BoardCarrierSet(rules, intro, pinned, index);
        Remember(baId, result);
        return result;
    }

    /// <summary>精华索引正文每行一个 yunhu://post-detail?id= 裸链接，顺序即精华顺序，上限 5；
    /// 按链接拉原帖，原帖已删/拉不到跳过该条。</summary>
    public const int MaxEssence = 5;

    public static List<string> ParseEssenceIndex(string? body)
    {
        var ids = new List<string>();
        if (string.IsNullOrEmpty(body)) return ids;
        foreach (var line in body.Split('\n'))
        {
            var id = PostLinkParser.TryParsePostUrl(line.Trim());
            if (id is not null && !ids.Contains(id)) ids.Add(id);
            if (ids.Count >= MaxEssence) break;
        }
        return ids;
    }

    private static async Task<List<PostDto>> FetchEssenceOriginalsAsync(
        YunhuApiClient client, PostDto? index, CancellationToken ct)
    {
        if (index is null) return new List<PostDto>();
        var ids = ParseEssenceIndex(index.BodyNoFlair);
        var posts = await Task.WhenAll(ids.Select(async id =>
        {
            try { return await FetchDetailAsync(client, id, ct).ConfigureAwait(false); }
            catch { return null; }
        })).ConfigureAwait(false);
        return posts.Where(p => p is not null && !p.IsDeleted).Select(p => p!).ToList();
    }

    private static BoardCarrierSet PickLatest(IEnumerable<PostDto> found)
    {
        var list = found.ToList();
        PostDto? Latest(BoardCarrierType t) => list
            .Where(p => p.Carrier!.Type == t)
            .OrderByDescending(p => p.UpdatedAt ?? p.CreatedAt ?? DateTimeOffset.MinValue)
            .ThenByDescending(p => long.TryParse(p.Id, out var n) ? n : 0)
            .FirstOrDefault();
        return new BoardCarrierSet(Latest(BoardCarrierType.Rules), Latest(BoardCarrierType.Intro),
            new List<PostDto>(), Latest(BoardCarrierType.Essence));
    }

    private static async Task<PostDto?> FullBodyAsync(YunhuApiClient client, PostDto? post, CancellationToken ct)
    {
        if (post is null) return null;
        try { return await FetchDetailAsync(client, post.Id, ct).ConfigureAwait(false) ?? post; }
        catch { return post; }
    }

    private static async Task<PostDto?> FetchDetailAsync(YunhuApiClient client, string postId, CancellationToken ct)
    {
        if (!long.TryParse(postId, out var id) || id <= 0) return null;
        var resp = await client.PostDetailAsync(id, ct).ConfigureAwait(false);
        var obj = YunhuMappers.PostObjectFrom(resp);
        return obj is null ? null : YunhuMappers.ToPost(obj, client);
    }

    private static void Remember(long baId, BoardCarrierSet set)
    {
        Discovered[baId] = (set, DateTimeOffset.UtcNow);
        SaveCachedIds(baId, new CachedIds(set.Rules?.Id, set.Intro?.Id, set.EssenceIndex?.Id));
    }

    public static void Invalidate(long baId) => Discovered.TryRemove(baId, out _);

    // ---- 保存（版主工具编辑规则/介绍、创建板块自动介绍） ----

    /// <summary>保存规则/介绍载体：已有合格载体就编辑原帖（标题识别符保留），没有就新建。
    /// 正文按 Markdown 发（contentType=2）。返回载体帖 id。</summary>
    public static async Task<string> SaveAsync(
        YunhuApiClient client, long baId, BoardCarrierType type, string markdownBody, CancellationToken ct = default)
    {
        var title = BoardCarrierCodec.AttachToTitle(BoardCarrierCodec.PlainTitle(type), type, baId);
        var existing = type == BoardCarrierType.Rules
            ? (await DiscoverAsync(client, baId, ct: ct).ConfigureAwait(false)).Rules
            : (await DiscoverAsync(client, baId, ct: ct).ConfigureAwait(false)).Intro;
        string id;
        if (existing is not null && long.TryParse(existing.Id, out var eid) && eid > 0)
        {
            await client.PostEditAsync(eid, title, markdownBody, contentType: 2, ct).ConfigureAwait(false);
            id = existing.Id;
        }
        else
        {
            var resp = await client.PostCreateAsync(baId, title, markdownBody, contentType: 2, ct).ConfigureAwait(false);
            id = YunhuMappers.NewPostIdFrom(resp);
            if (string.IsNullOrEmpty(id) || id == "0")
            {
                var obj = YunhuMappers.PostObjectFrom(resp);
                if (obj is not null && YunhuJson.GetLong(obj, "id") > 0) id = YunhuJson.GetLong(obj, "id").ToString();
            }
        }
        Invalidate(baId);
        // 本地缓存先记下新 id，下次发现直拉不用搜
        var cached = LoadCachedIds(baId) ?? new CachedIds(null, null, null);
        SaveCachedIds(baId, type == BoardCarrierType.Rules
            ? cached with { RulesId = id }
            : cached with { IntroId = id });
        return id;
    }

    /// <summary>版主加入/移出精华：编辑精华索引载体正文（每行一个原帖裸链接），无索引则新建。
    /// 原帖不带标记——版主改不了普通成员帖子的标题。返回操作后该帖是否在精华区。
    /// 已在索引里再加入幂等成功；索引满 5 篇再加抛错明示。索引只有作者本人能编辑，
    /// 非作者版主编辑创建者的索引服务端大概率拒绝，错误原样抛给界面。</summary>
    public static async Task<bool> SetEssenceAsync(YunhuApiClient client, PostDto post, bool pinned, CancellationToken ct = default)
    {
        if (post.BaId is not { } baId || baId <= 0) throw new ApiException("默认主板块没有板块主页，不能加精华", 400, null, "no_board");
        Invalidate(baId);
        var set = await DiscoverAsync(client, baId, ct: ct).ConfigureAwait(false);
        var ids = ParseEssenceIndex(set.EssenceIndex?.BodyNoFlair);
        if (pinned == ids.Contains(post.Id)) return pinned;
        if (pinned)
        {
            if (ids.Count >= MaxEssence)
                throw new ApiException($"精华区最多 {MaxEssence} 篇，先移出一篇再加入", 400, null, "pin_full");
            ids.Add(post.Id);
        }
        else ids.Remove(post.Id);
        var body = string.Join("\n", ids.Select(PostLinkParser.LinkFor));
        var title = BoardCarrierCodec.AttachToTitle(BoardCarrierCodec.EssenceTitle, BoardCarrierType.Essence, baId);
        string indexId;
        if (set.EssenceIndex is { } index && long.TryParse(index.Id, out var iid) && iid > 0)
        {
            await client.PostEditAsync(iid, title, body, contentType: 2, ct).ConfigureAwait(false);
            indexId = index.Id;
        }
        else
        {
            var resp = await client.PostCreateAsync(baId, title, body, contentType: 2, ct).ConfigureAwait(false);
            indexId = YunhuMappers.NewPostIdFrom(resp);
            if (string.IsNullOrEmpty(indexId) || indexId == "0")
                throw new ApiException("精华索引载体帖没发出去，请重试", 500, null, "pin_create_failed");
        }
        Invalidate(baId);
        var cached = LoadCachedIds(baId) ?? new CachedIds(null, null, null);
        SaveCachedIds(baId, cached with { EssenceIndexId = indexId });
        return pinned;
    }

    /// <summary>同步查某帖是否已知在精华索引里（菜单文案用）：只看已发现的会话缓存，
    /// 没发现过回 false——点了加入时 SetEssenceAsync 会重新发现并幂等处理。</summary>
    public static bool IsEssenceKnown(long baId, string postId)
    {
        return Discovered.TryGetValue(baId, out var e)
            && ParseEssenceIndex(e.Set.EssenceIndex?.BodyNoFlair).Contains(postId);
    }

    // ---- 本地缓存 postId（board-carriers.json；截图工具关持久化时只记内存） ----
    private sealed record CachedIds(string? RulesId, string? IntroId, string? EssenceIndexId);
    private static readonly ConcurrentDictionary<long, CachedIds> IdCache = new();
    private static bool _idCacheLoaded;
    private static readonly object IdCacheGate = new();

    private static CachedIds? LoadCachedIds(long baId)
    {
        EnsureIdCacheLoaded();
        return IdCache.TryGetValue(baId, out var c) ? c : null;
    }

    private static void SaveCachedIds(long baId, CachedIds ids)
    {
        EnsureIdCacheLoaded();
        IdCache[baId] = ids;
        if (!UserSettings.PersistEnabled) return;
        var path = CachePath();
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var fs = File.Create(path);
            using var w = new Utf8JsonWriter(fs);
            w.WriteStartObject();
            foreach (var (ba, c) in IdCache)
            {
                w.WritePropertyName(ba.ToString());
                w.WriteStartObject();
                if (c.RulesId is not null) w.WriteString("rules", c.RulesId);
                if (c.IntroId is not null) w.WriteString("intro", c.IntroId);
                if (c.EssenceIndexId is not null) w.WriteString("pinnedIndex", c.EssenceIndexId);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        catch { /* 写盘失败不影响功能，下次重新发现 */ }
    }

    private static void EnsureIdCacheLoaded()
    {
        lock (IdCacheGate)
        {
            if (_idCacheLoaded) return;
            _idCacheLoaded = true;
            if (!UserSettings.PersistEnabled) return;
            var path = CachePath();
            if (path is null || !File.Exists(path)) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (!long.TryParse(prop.Name, out var baId) || prop.Value.ValueKind != JsonValueKind.Object) continue;
                    string? Get(string k) => prop.Value.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String
                        ? v.GetString() : null;
                    IdCache[baId] = new CachedIds(Get("rules"), Get("intro"), Get("pinnedIndex"));
                }
            }
            catch { /* 文件损坏丢弃，重新发现 */ }
        }
    }

    private static string? CachePath()
    {
        try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "board-carriers.json"); }
        catch { return null; }
    }
}
