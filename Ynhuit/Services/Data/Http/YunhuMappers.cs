// 云湖 JSON → Ynhuit 模型的映射（只做形状转换，不调接口）。
// 已知取舍（映射报告第 10 节 / 本刀范围）：
//   - PostDto.Score 是云湖点赞数 likeNum，不是净票数（云湖没有踩，小服务器未建，暂用点赞数代替；
//     VoteAsync 只做提交，界面是乐观更新，不依赖返回值）；
//   - 帖子没有图片字段（列表/详情响应里没有 image 字段），Kind 一律 text，Markdown 原文原样显示；
//   - 分区名：帖子对象可能自带 ba{id,name,avatar}（文章页 SSR 已证），有就直接读并回填缓存；
//     没有靠 YunhuApiClient 分区缓存（落盘 + typ=4 分页拉全）。baId=0 是默认主板块（未分区），
//     Subynhuit 留空；baId>0 但名字还没查到也留空（界面走作者头部）并入队 ba/info 补拉回填——
//     永不回落假名“云湖”（2026-12-31 误识别调查：假名把用户带去不存在的板块）。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Ynhuit.Models;
using Ynhuit.Services.Data;

namespace Ynhuit.Services.Data.Http;

/// <summary>首页搜索（/v1/search/home-search）返回的一条用户 / 群组 / 机器人结果。ChatType：1-用户，2-群组，3-机器人。</summary>
public sealed record YunhuUserHit(string Id, string Name, string AvatarUrl, int ChatType);

public static class YunhuMappers
{
    public const int PageSize = 20;

    /// <summary>取第一个非空字符串（get-user 这类 proto 接口的字段可能是 camelCase 也可能是 snake_case，两边都试）。</summary>
    public static string FirstNonEmpty(params string[] values)
    {
        foreach (var v in values) if (!string.IsNullOrWhiteSpace(v)) return v;
        return "";
    }

    // ---- 分页：云湖数字 page/size 包成 Ynhuit 的 next_cursor（"page:N"）----
    public static int PageFromCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return 1;
        var c = cursor.Trim();
        if (c.StartsWith("page:", StringComparison.OrdinalIgnoreCase) && int.TryParse(c[5..], out var p) && p >= 1) return p;
        if (int.TryParse(c, out var n) && n >= 1) return n;
        return 1;
    }

    /// <summary>下一页 cursor：响应里有 total 就按 total 算，没有就按“这页拿满了”推测还有。</summary>
    public static string? NextCursor(int page, int size, JsonObject resp, int fetched)
    {
        var total = resp["data"] is JsonObject d ? YunhuJson.GetInt(d, "total") : 0;
        var hasMore = total > 0 ? page * size < total : fetched >= size;
        return hasMore ? "page:" + (page + 1) : null;
    }

    public static List<JsonObject> ArrayFrom(JsonObject resp, string name)
    {
        var list = new List<JsonObject>();
        if (resp["data"] is JsonObject d && d[name] is JsonArray arr)
            list.AddRange(arr.OfType<JsonObject>());
        return list;
    }

    // ---- 时间：优先用服务端已算好的 createTimeText，没有再用 createTime（Unix 秒）算 ----
    // createTime 偶尔是毫秒（13 位）：当秒读会让 FromUnixTimeSeconds 越界抛 ArgumentOutOfRangeException——
    // 发帖响应里一旦带了这种 post 对象，ToPost 在 CreatePostAsync 里抛错，帖子明明已建、客户端却报“出了点问题”。
    // 毫秒先归一化成秒；越界/非法一律回 ""，时间字段绝不能让一次发帖变报错。
    public static string AgeOf(JsonObject o)
    {
        var text = YunhuJson.GetStr(o, "createTimeText");
        if (!string.IsNullOrWhiteSpace(text)) return text;
        var unix = YunhuJson.GetLong(o, "createTime");
        if (unix <= 0) return "";
        if (unix > 253402300799L) unix /= 1000;   // 毫秒时间戳（13 位）先当秒归一化
        if (unix <= 0 || unix > 253402300799L) return "";
        try { return ServerMappers.Age(DateTimeOffset.FromUnixTimeSeconds(unix).ToString("o")); }
        catch { return ""; }
    }

    /// <summary>发帖时间的机器值（AgeOf 的字符串版之外）：createTime 偶尔是毫秒（13 位），先归一化成秒；
    /// 越界/非法回 null，绝不抛。主页 fresh 加载按它挑新帖。</summary>
    public static DateTimeOffset? CreatedAtOf(JsonObject o)
    {
        var unix = YunhuJson.GetLong(o, "createTime");
        if (unix <= 0) return null;
        if (unix > 253402300799L) unix /= 1000;   // 毫秒时间戳（13 位）先当秒归一化
        if (unix <= 0 || unix > 253402300799L) return null;
        try { return DateTimeOffset.FromUnixTimeSeconds(unix); }
        catch { return null; }
    }

    /// <summary>最后编辑时间：帖子对象字段名未确认，updateTime / editTime / lastEditTime 都试，
    /// 秒/毫秒归一化同 CreatedAtOf；都没有回 null（载体帖取最新时回落 CreatedAt）。</summary>
    public static DateTimeOffset? UpdatedAtOf(JsonObject o)
    {
        foreach (var key in new[] { "updateTime", "editTime", "lastEditTime" })
        {
            var unix = YunhuJson.GetLong(o, key);
            if (unix <= 0) continue;
            if (unix > 253402300799L) unix /= 1000;
            if (unix <= 0 || unix > 253402300799L) continue;
            try { return DateTimeOffset.FromUnixTimeSeconds(unix); }
            catch { /* 试下一个字段 */ }
        }
        return null;
    }

    // ---- 帖子 ----
    public static PostDto ToPost(JsonObject o, YunhuApiClient client)
    {
        var baId = YunhuJson.GetLong(o, "baId");
        // 响应自带 ba 对象优先（id 与 baId 对得上才认，防串板块）；记进缓存并广播回填已显示卡片。
        if (baId > 0 && o["ba"] is JsonObject embeddedBa
            && YunhuJson.GetLong(embeddedBa, "id") == baId
            && YunhuJson.GetStr(embeddedBa, "name").Length > 0)
            client.NoteEmbeddedBa(embeddedBa);
        // baId=0 真主板块、baId>0 名字未查到：都留空，不回落假名；未查到的入队补拉。
        var baName = baId <= 0 ? "" : client.TryGetBaName(baId, out var n) ? n : "";
        if (baId > 0 && baName.Length == 0) client.QueueBaResolve(baId);
        var senderId = YunhuJson.GetLong(o, "senderId");
        var content = YunhuJson.GetStr(o, "content");
        var isMarkdown = YunhuJson.GetInt(o, "contentType") == 2;
        // 云湖帖子没有单独的图片字段，图都嵌在正文里（![](url)）：抽出来给卡片 / 详情的轮播。
        // 不看 contentType：很多 contentType=1 的「纯文本」帖正文其实也写了 Markdown（用户反馈：星号原样露出），客户端一律按 Markdown 渲染。
        // IsMarkdown 仍如实记录服务端的 contentType，只用于编辑时原样回传，不改变帖子在服务端的类型。
        var images = Ynhuit.Controls.MarkdownView.ExtractImageUrls(content);
        return new PostDto
        {
            Id = YunhuJson.GetLong(o, "id").ToString(),
            BaId = baId,
            Subynhuit = baName,
            // 分区头像：之前一直是 null，信息流卡片只能显示字母圆圈；现在从分区缓存取（拉信息流前已热缓存）。
            SubynhuitIcon = client.TryGetBaAvatar(baId, out var baAvatar) ? baAvatar : null,
            SubynhuitColor = ServerMappers.AvatarColor(baName),
            Author = YunhuJson.GetStr(o, "senderNickname"),
            AuthorId = senderId > 0 ? senderId.ToString() : "",
            AuthorAvatar = YunhuJson.GetStr(o, "senderAvatar"),
            AuthorIsBot = false,
            Age = AgeOf(o),
            CreatedAt = CreatedAtOf(o),
            UpdatedAt = UpdatedAtOf(o),
            Title = YunhuJson.GetStr(o, "title"),
            Flair = null,
            Image = images.Count > 0 ? images[0] : null,
            Gallery = images.Count > 1 ? images : null,
            VideoUrl = null,
            Body = content,
            Score = YunhuJson.GetInt(o, "likeNum"),
            CommentCount = YunhuJson.GetInt(o, "commentNum"),
            MyVote = YunhuJson.GetInt(o, "isLiked") == 1 ? 1 : 0,
            IsSaved = YunhuJson.GetInt(o, "isCollected") == 1,
            // 帖子响应没有关注字段：从可信缓存（关注列表/ba/info/广播）填，未知留 false
            // 由卡片/详情 ResolveAsync 回填，不把未知当结论。
            IsSubscribed = BoardFollowState.TryGet(baId > 0 ? baId : null, baName) ?? false,
            IsFollowing = false,
            // 云湖 contentType：1 纯文本，2 Markdown。之前直接丢掉，一律按纯文本显示，Markdown 标记原样露出。
            IsMarkdown = isMarkdown,
            Kind = "text",
            IsMine = client.CurrentUserId is { } me && me != 0 && senderId == me,
            IsEdited = false,
            IsDeleted = false,
            IsNsfw = false,
            IsSpoiler = false,
            IsLocked = false,
            IsStickied = YunhuJson.GetLong(o, "isSticky") > 0,   // 文档一处写时间戳、一处写 0/1，>0 两种都覆盖
            Permalink = null,
            CrosspostParent = null,
        };
    }

    /// <summary>发帖成功响应 {code:1, data:{audioUrl: &lt;新帖 ID&gt;}}：audioUrl 里装的就是新帖 ID
    ///（文档与 Murexide 的 CreatePostData 双重证据，唯一字段就是 audioUrl）。为空/解析不到时返回 ""，调用方保留原回落。</summary>
    public static string NewPostIdFrom(JsonObject resp)
    {
        if (resp["data"] is JsonObject d) return YunhuJson.GetIdStr(d, "audioUrl");
        return "";
    }

    /// <summary>详情 / 发帖响应里的帖子对象：data.post，没有就看 data 本身是不是帖子。</summary>
    public static JsonObject? PostObjectFrom(JsonObject resp)
    {
        if (resp["data"] is JsonObject d)
        {
            if (d["post"] is JsonObject p) return p;
            if (YunhuJson.GetLong(d, "id") > 0) return d;
        }
        return null;
    }

    // ---- 评论（replies[] 嵌套递归，最多 10 层；没有 replies 就按平铺处理）----
    public static CommentDto ToComment(JsonObject o, YunhuApiClient client, int depth = 0)
    {
        var replies = new List<CommentDto>();
        if (depth < 10 && o["replies"] is JsonArray arr)
            foreach (var r in arr.OfType<JsonObject>())
                replies.Add(ToComment(r, client, depth + 1));
        var senderId = YunhuJson.GetLong(o, "senderId");
        var parentId = YunhuJson.GetLong(o, "parentId");
        return new CommentDto
        {
            Id = YunhuJson.GetLong(o, "id").ToString(),
            ParentId = parentId > 0 ? parentId.ToString() : "",
            // repliesNum：响应里没给就记 -1（不知道），别记 0——0 会让补拉逻辑误以为“没有回复”。
            RepliesNum = o["repliesNum"] is null ? -1 : YunhuJson.GetInt(o, "repliesNum"),
            CreatedAt = CreatedAtOf(o),
            Author = YunhuJson.GetStr(o, "senderNickname"),
            SenderId = senderId > 0 ? senderId.ToString() : "",
            Age = AgeOf(o),
            Body = YunhuJson.GetStr(o, "content"),
            Score = YunhuJson.GetInt(o, "likeNum"),
            Awards = 0,
            MyVote = YunhuJson.GetInt(o, "isLiked") == 1 ? 1 : 0,
            Replies = replies,
            IsSaved = false,
            IsFollowing = false,
            IsMine = client.CurrentUserId is { } me && me != 0 && senderId == me,
            IsDeleted = false,
            Edited = false,
            IsApp = false,
            Collapsed = false,
            AvatarUrl = YunhuJson.GetStr(o, "senderAvatar"),
            AvatarColor = ServerMappers.AvatarColor(YunhuJson.GetStr(o, "senderNickname")),
        };
    }

    // ---- 评论树重建（2026-12-09：服务端只给两级，深层回复以“回复 @[id:昵称]:”扁平文本存在）----
    // comment-list 的 replies 数组通常只嵌套一层：回复二级评论 B 的新评论 C，服务端存在 B 所在一级评论的
    // replies 里（parentId 可能指回 B，也可能被压平到一级评论），正文带“回复 @[id:昵称]:”前缀。
    // 这里不调新接口，只从已拉到的数据重建：先按 parentId 挂树，再按 @ 前缀认出被 @ 的那条挂过去。
    // 前缀的剥离不在这里做，在 CommentViewModel 构造时按“父评论就是被 @ 的那条”再剥（加载和本地刚发的回复共用一条路）。
    /// <summary>“回复 @[用户 id:昵称]:”前缀：服务端扁平化深层回复时写进正文的标记。</summary>
    public static readonly System.Text.RegularExpressions.Regex ReplyMentionPrefix =
        new(@"^(?:回复\s*)?@\[(\d+):([^\]]+)\][:：]\s*", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// 正文以“回复 @[id:昵称]:”开头、且父评论的作者就是被 @ 的那个人时，前缀只是重复信息，去掉它；
    /// 否则原样返回（挂不过去时前缀是唯一的指向信号）。
    /// </summary>
    public static string StripReplyMention(string body, string parentSenderId)
    {
        if (string.IsNullOrEmpty(body) || string.IsNullOrEmpty(parentSenderId)) return body;
        var m = ReplyMentionPrefix.Match(body);
        if (!m.Success || m.Groups[1].Value != parentSenderId) return body;
        var rest = body[m.Length..];
        return rest.Length > 0 ? rest : body;
    }

    /// <summary>
    /// 祖先链兜底（2026-12-09：回复自己 / 回复同串里更早的自己人时，直接父级可能是别人，但 @ 的那个人
    /// 就在祖先链里——前缀同样是重复信息，去掉它；@ 的目标不在祖先链里时原样保留，前缀仍是唯一指向信号）。
    /// 祖先链按从近到远传（直接父级在前）。
    /// </summary>
    public static string StripReplyMentionForAncestors(string body, IEnumerable<string> ancestorSenderIds)
    {
        if (string.IsNullOrEmpty(body)) return body;
        var m = ReplyMentionPrefix.Match(body);
        if (!m.Success) return body;
        var target = m.Groups[1].Value;
        foreach (var id in ancestorSenderIds)
        {
            if (!string.IsNullOrEmpty(id) && id == target)
            {
                var rest = body[m.Length..];
                return rest.Length > 0 ? rest : body;
            }
        }
        return body;
    }

    /// <summary>
    /// 从服务端两级嵌套重建真正的评论树（不调新接口）。
    /// 1) 把 replies 数组拍平：同 id 只留第一次出现（服务端偶尔会把同一条评论在顶层和嵌套里各放一份，
    ///    不去重就会重复显示），重复节点的 replies 仍挂到首次出现的节点下；
    /// 2) 父指针：parentId 优先，回落到服务端嵌套父级——但都要过时间校验：子评论不可能比父评论早
    ///    （2026-12-09 颠倒案：服务端嵌套本身就是 F→Y→X，X（12-07）被挂在 Y（12-09）下面，时间上不可能），
    ///    倒挂的链断开（先试嵌套父级，也倒挂就当一级评论）；
    /// 3) 正文带“回复 @[id:昵称]:”前缀的，按时间找被 @ 的那条挂过去：先在同串里找该发送者时间最晚
    ///    且不晚于本条的一条，没有再放宽到全帖找——不再按列表位置找（服务端列表顺序新旧不定，
    ///    “列表里之前最近”会找反）；@ 目标只能是比本条早的评论，后发的不能当先发的父级；
    /// 顺序保持服务端顺序（遍历顺序内稳定）。
    /// </summary>
    public static List<CommentDto> RebuildCommentTree(IEnumerable<CommentDto> serverRoots)
    {
        // 拍平：先序遍历，记下每条在服务端嵌套里的父级；同 id 只留第一次出现。
        var flat = new List<CommentDto>();
        var indexOf = new Dictionary<CommentDto, int>();
        var serverParent = new Dictionary<CommentDto, CommentDto?>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        void Walk(CommentDto node, CommentDto? parent)
        {
            CommentDto? canonical = node;
            if (node.Id.Length > 0 && !seenIds.Add(node.Id)) canonical = null;   // 重复出现：节点本身丢掉
            if (canonical is not null)
            {
                indexOf[canonical] = flat.Count;
                flat.Add(canonical);
                serverParent[canonical] = parent;
            }
            // 重复节点的 replies 仍要走：挂到首次出现的那个节点下，别丢了孩子。
            var walkParent = canonical ?? parent;
            foreach (var r in node.Replies) Walk(r, walkParent);
        }
        foreach (var root in serverRoots) Walk(root, null);

        var byId = new Dictionary<string, CommentDto>(StringComparer.Ordinal);
        foreach (var n in flat) if (n.Id.Length > 0 && !byId.ContainsKey(n.Id)) byId[n.Id] = n;

        // 时间校验：子评论比父评论早 5 秒以上，这条父链不可能成立（父评论发出来之前没法回复它）。
        // 时间有一方未知时不判（没法证伪就信服务端）。
        static bool TimeOk(CommentDto child, CommentDto parent) =>
            child.CreatedAt is not { } ct || parent.CreatedAt is not { } pt || ct >= pt - TimeSpan.FromSeconds(5);
        CommentDto? ValidParent(CommentDto n, CommentDto? candidate) =>
            candidate is null || candidate == n || !TimeOk(n, candidate) ? null : candidate;

        // 父指针：parentId 优先，回落到服务端嵌套父级；倒挂的先试嵌套父级，也倒挂就当一级评论。
        var parentOf = new Dictionary<CommentDto, CommentDto?>();
        foreach (var n in flat)
        {
            CommentDto? parent = null;
            if (n.ParentId.Length > 0 && byId.TryGetValue(n.ParentId, out var p)) parent = ValidParent(n, p);
            if (parent is null && serverParent[n] is { } sp) parent = ValidParent(n, sp);
            parentOf[n] = parent;
        }
        // 环则断开：沿父链上行遇到重复就把当前这条当一级评论。
        void BreakCycles()
        {
            foreach (var n in flat)
            {
                var seen = new HashSet<CommentDto>();
                for (var q = n; q is not null && parentOf.TryGetValue(q, out var p) && p is not null; q = p)
                {
                    if (!seen.Add(q)) { parentOf[n] = null; break; }
                }
            }
        }
        BreakCycles();

        CommentDto RootOf(CommentDto n)
        {
            var cur = n;
            var seen = new HashSet<CommentDto>();
            while (parentOf.TryGetValue(cur, out var p) && p is not null && seen.Add(cur)) cur = p;
            return cur;
        }
        bool IsAncestorOf(CommentDto maybeAncestor, CommentDto node)
        {
            for (var q = parentOf.TryGetValue(node, out var p) ? p : null; q is not null; q = parentOf.TryGetValue(q, out var pp) ? pp : null)
                if (q == maybeAncestor) return true;
            return false;
        }

        // @ 前缀：按时间找被 @ 的那条挂过去（@ 是官方客户端按“回复谁”生成的，比 parentId/嵌套更可信）。
        // 候选：同一个人发的、时间不晚于本条；先在同串里找时间最晚的，没有再放宽到全帖。
        foreach (var n in flat)
        {
            var m = ReplyMentionPrefix.Match(n.Body);
            if (!m.Success) continue;
            var targetSender = m.Groups[1].Value;
            var threadRoot = RootOf(n);
            CommentDto? Best(bool sameThread)
            {
                CommentDto? best = null;
                foreach (var c in flat)
                {
                    if (c == n || c.SenderId != targetSender) continue;
                    if (sameThread && RootOf(c) != threadRoot) continue;
                    if (!TimeOk(n, c)) continue;   // 候选不能比本条晚
                    if (best is null) { best = c; continue; }
                    var ct = c.CreatedAt ?? DateTimeOffset.MinValue;
                    var bt = best.CreatedAt ?? DateTimeOffset.MinValue;
                    if (ct > bt || (ct == bt && indexOf[c] > indexOf[best])) best = c;
                }
                return best;
            }
            var target = Best(sameThread: true) ?? Best(sameThread: false);
            if (target is null || target == n || IsAncestorOf(n, target)) continue;
            parentOf[n] = target;
        }
        BreakCycles();

        // 落树：按拍平顺序挂，保证同级内仍是服务端顺序。
        var roots = new List<CommentDto>();
        foreach (var n in flat) n.Replies.Clear();
        foreach (var n in flat)
        {
            if (parentOf[n] is { } parent) parent.Replies.Add(n);
            else roots.Add(n);
        }
        return roots;
    }

    /// <summary>
    /// 把本地待确认评论合并进刚拉回的服务端树（提交后消失 bug 的修复）。服务端列表当时可能还没收入
    /// 新评论（云湖写后读有延迟）：没在列表里找到服务端版的 pending 评论保留在树里（标 IsPending），
    /// 找到的（同父级 + 同作者 + 同正文，去 @ 前缀后比对）就当已确认、不再保留。超过 10 分钟还没
    /// 出现的 pending 不再保留。返回合并后的树与仍未确认的 pending（供下次刷新继续比对）。
    /// </summary>
    public static (List<CommentDto> Roots, List<CommentDto> Unconfirmed) MergePendingComments(
        List<CommentDto> serverRoots, IEnumerable<CommentDto> pending, DateTimeOffset now)
    {
        var flat = new List<CommentDto>();
        void Walk(CommentDto n) { flat.Add(n); foreach (var r in n.Replies) Walk(r); }
        foreach (var r in serverRoots) Walk(r);
        var byId = new Dictionary<string, CommentDto>(StringComparer.Ordinal);
        foreach (var n in flat) if (n.Id.Length > 0 && !byId.ContainsKey(n.Id)) byId[n.Id] = n;
        CommentDto RootOf(CommentDto n)
        {
            var cur = n;
            var seen = new HashSet<CommentDto>();
            while (cur.ParentId.Length > 0 && byId.TryGetValue(cur.ParentId, out var p) && seen.Add(cur)) cur = p;
            return cur;
        }
        var roots = serverRoots;
        var unconfirmed = new List<CommentDto>();
        var usedServer = new HashSet<CommentDto>();
        foreach (var p in pending)
        {
            if (p.SubmittedAt is { } at && now - at > TimeSpan.FromMinutes(10)) continue;   // 陈旧 pending 不再保留
            // 服务端版：同作者（senderId 优先，拿不到时比昵称）+ 正文相同（服务端版可能带 @ 前缀，先剥掉再比）+ 同串。
            CommentDto? parent = p.ParentId.Length > 0 && byId.TryGetValue(p.ParentId, out var pp) ? pp : null;
            var threadRoot = parent is null ? null : RootOf(parent);
            CommentDto? found = null;
            foreach (var s in flat)
            {
                if (usedServer.Contains(s)) continue;
                var sameAuthor = (p.SenderId.Length > 0 && s.SenderId.Length > 0 && s.SenderId == p.SenderId)
                    || (p.Author.Length > 0 && s.Author == p.Author);
                if (!sameAuthor) continue;
                var stripped = ReplyMentionPrefix.Match(s.Body) is { Success: true } m ? s.Body[m.Length..] : s.Body;
                if (stripped != p.Body && s.Body != p.Body) continue;
                if (threadRoot is not null && RootOf(s) != threadRoot) continue;
                found = s;
                break;
            }
            if (found is not null) { usedServer.Add(found); continue; }   // 服务端已收录：pending 功成身退
            p.IsPending = true;
            if (parent is not null) parent.Replies.Insert(0, p);
            else
            {
                var atTop = roots.Count > 0 && roots[0].IsApp ? 1 : 0;
                roots.Insert(atTop, p);
            }
            unconfirmed.Add(p);
        }
        return (roots, unconfirmed);
    }

    // ---- 分区 ----
    public static CommunityInfo ToCommunity(JsonObject o)
    {
        var name = YunhuJson.GetStr(o, "name");
        var memberNum = YunhuJson.GetInt(o, "memberNum");
        var postNum = YunhuJson.GetInt(o, "postNum");
        var lastActive = YunhuJson.GetStr(o, "lastActive");
        return new CommunityInfo
        {
            Id = YunhuJson.GetLong(o, "id").ToString(),
            Name = name,
            Icon = YunhuJson.GetStr(o, "avatar"),
            IconColor = ServerMappers.AvatarColor(name),
            Banner = null,
            Description = "",
            StatsLine = $"{ServerMappers.Count(memberNum)} 成员 · {ServerMappers.Count(postNum)} 帖",
            ActivityLine = string.IsNullOrWhiteSpace(lastActive) ? null : lastActive,
            Topic = null,
            IsModerator = false,
            IsSubscribed = YunhuJson.GetInt(o, "isFollowed") == 1,
            CreatorId = BaCreatorIdFrom(o),
            ManagerIds = BaManagerIdsFrom(o),
            NotificationLevel = "off",
            IsMuted = false,
            Flairs = new List<string>(),
            Essence = new List<PinnedPost>(),
            Posts = new List<PostDto>(),
        };
    }

    /// <summary>ba/info 的 baCreater（后端拼写）：创建者。形状未实测，防御式解析——
    /// 可能是对象 {user_id/id/userId}、数字或字符串 id；解析不到回 ""（载体作者校验会因此不认创建者，
    /// 只认管理员列表，宁可漏认不可错认）。</summary>
    public static string BaCreatorIdFrom(JsonObject o)
    {
        foreach (var key in new[] { "baCreater", "baCreator", "creater", "creator" })
        {
            if (o[key] is JsonObject c)
            {
                var id = FirstNonEmpty(
                    YunhuJson.GetIdStr(c, "user_id"), YunhuJson.GetIdStr(c, "userId"),
                    YunhuJson.GetIdStr(c, "id"), YunhuJson.GetIdStr(c, "senderId"));
                if (id.Length > 0) return id;
            }
            else
            {
                var id = YunhuJson.GetIdStr(o, key);
                if (id.Length > 0 && id != "0") return id;
            }
        }
        return "";
    }

    /// <summary>ba/info 的 baMangers（后端拼写）：管理员列表。元素可能是对象 {user_id/id/userId}
    /// 或裸 id；解析不到回空列表。level-2 管理员才算载体作者，列表里若带 userLevel 且不是 2 的剔掉。</summary>
    public static List<string> BaManagerIdsFrom(JsonObject o)
    {
        var ids = new List<string>();
        foreach (var key in new[] { "baMangers", "baManagers", "mangers", "managers" })
        {
            if (o[key] is not JsonArray arr) continue;
            foreach (var item in arr)
            {
                string id;
                if (item is JsonObject m)
                {
                    if (m["userLevel"] is not null && YunhuJson.GetInt(m, "userLevel") != 2) continue;
                    id = FirstNonEmpty(
                        YunhuJson.GetIdStr(m, "user_id"), YunhuJson.GetIdStr(m, "userId"),
                        YunhuJson.GetIdStr(m, "id"), YunhuJson.GetIdStr(m, "senderId"));
                }
                else
                {
                    id = item?.ToString().Trim('"') ?? "";
                    if (!long.TryParse(id, out var n) || n <= 0) id = "";
                }
                if (id.Length > 0 && id != "0" && !ids.Contains(id)) ids.Add(id);
            }
            if (ids.Count > 0) break;
        }
        return ids;
    }

    /// <summary>ba/info 响应 → CommunityInfo。真实形状（Yhchat_MD3 BoardInfoData）：
    /// data = { ba:{...}, baCreater:{user_id,...}, baMangers:[{user_id,...}] }，
    /// 创建者/管理员在 data 层与 ba 平级，不在 ba 对象里面——只解析 ba 对象会
    /// 永远解析不到，他人板块的载体作者校验因此全漏（自己板块靠 list-by-create
    /// 兜底才没暴露）。data 层优先，ba 对象内同名字段作兜底。</summary>
    public static CommunityInfo? ToCommunityFromBaInfo(JsonObject resp)
    {
        if (BaObjectFrom(resp) is not { } ba) return null;
        var info = ToCommunity(ba);
        if (resp["data"] is JsonObject d && !ReferenceEquals(d, ba))
        {
            var creator = BaCreatorIdFrom(d);
            if (creator.Length > 0) info.CreatorId = creator;
            var managers = BaManagerIdsFrom(d);
            if (managers.Count > 0) info.ManagerIds = managers;
        }
        return info;
    }

    /// <summary>分区详情响应：data.ba，没有就看 data 本身是不是分区。</summary>
    public static JsonObject? BaObjectFrom(JsonObject resp)
    {
        if (resp["data"] is JsonObject d)
        {
            if (d["ba"] is JsonObject b) return b;
            if (YunhuJson.GetLong(d, "id") > 0 && YunhuJson.GetStr(d, "name").Length > 0) return d;
        }
        return null;
    }

    /// <summary>ba/create 成功响应：data 里只有一个 id（没有 ba 对象、没有 name），见文档与 Murexide 的 CreateBaData。</summary>
    public static long BaCreateIdFrom(JsonObject resp)
    {
        if (resp["data"] is JsonObject d) return YunhuJson.GetLong(d, "id");
        return 0;
    }

    /// <summary>ba/follower-list：data.followers[] + total；userLevel 0=普通成员，2=分区管理员。</summary>
    public static (List<BaFollower> Followers, int Total) FollowerListFrom(JsonObject resp)
    {
        var list = new List<BaFollower>();
        var total = 0;
        if (resp["data"] is JsonObject d)
        {
            total = YunhuJson.GetInt(d, "total");
            if (d["followers"] is JsonArray arr)
                foreach (var f in arr.OfType<JsonObject>())
                    list.Add(new BaFollower(
                        YunhuJson.GetIdStr(f, "userId"),
                        YunhuJson.GetStr(f, "nickname"),
                        YunhuJson.GetStr(f, "avatarUrl"),
                        YunhuJson.GetInt(f, "userLevel")));
        }
        return (list, total);
    }

    // ---- 首页搜索（/v1/search/home-search）：响应形状不稳定，Murexide 的解析器要兼容 3 种以上写法，这里同样容错 ----
    public static List<YunhuUserHit> ParseHomeSearchUsers(JsonObject resp)
    {
        var hits = new List<YunhuUserHit>();
        var container = resp["data"] ?? resp["result"];
        if (container is JsonArray flat)
        {
            AppendHomeSearchList(flat, null, hits);
            return hits;
        }
        if (container is not JsonObject d) return hits;
        // 分类写法：data.list[] = {title: "用户"/"群组"/"机器人", list: [...]}
        if (d["list"] is JsonArray cats && cats.OfType<JsonObject>().Any(c => c["title"] is not null && c["list"] is not null))
        {
            foreach (var cat in cats.OfType<JsonObject>())
            {
                var t = YunhuJson.GetStr(cat, "title") switch
                {
                    "用户" => 1,
                    "群组" or "群聊" => 2,
                    "机器人" => 3,
                    _ => (int?)null,
                };
                AppendHomeSearchList(cat["list"] as JsonArray, t, hits);
            }
            return hits;
        }
        AppendHomeSearchList(d["users"] as JsonArray ?? d["user"] as JsonArray ?? d["userList"] as JsonArray, 1, hits);
        AppendHomeSearchList(d["groups"] as JsonArray ?? d["group"] as JsonArray ?? d["groupList"] as JsonArray, 2, hits);
        AppendHomeSearchList(d["bots"] as JsonArray ?? d["bot"] as JsonArray ?? d["botList"] as JsonArray, 3, hits);
        AppendHomeSearchList(d["list"] as JsonArray ?? d["data"] as JsonArray, null, hits);
        return hits;
    }

    private static void AppendHomeSearchList(JsonArray? arr, int? forcedType, List<YunhuUserHit> hits)
    {
        if (arr is null) return;
        foreach (var item in arr.OfType<JsonObject>())
        {
            var h = ParseHomeSearchItem(item, forcedType);
            if (h is not null) hits.Add(h);
        }
    }

    private static YunhuUserHit? ParseHomeSearchItem(JsonObject item, int? forcedType)
    {
        var type = forcedType;
        if (type is null)
        {
            var t = YunhuJson.GetInt(item, "chatType");
            if (t is < 1 or > 3) t = YunhuJson.GetInt(item, "chat_type");
            if (t is < 1 or > 3) t = YunhuJson.GetInt(item, "friendType");
            type = t is >= 1 and <= 3 ? t : null;
        }
        if (type is null) return null;   // 分不出用户/群组/机器人就不用（宁可漏掉，不可认错人）
        var id = FirstNonEmpty(
            YunhuJson.GetIdStr(item, "friendId"), YunhuJson.GetIdStr(item, "chatId"), YunhuJson.GetIdStr(item, "chat_id"),
            YunhuJson.GetIdStr(item, "id"), YunhuJson.GetIdStr(item, "userId"), YunhuJson.GetIdStr(item, "user_id"),
            YunhuJson.GetIdStr(item, "groupId"), YunhuJson.GetIdStr(item, "group_id"),
            YunhuJson.GetIdStr(item, "botId"), YunhuJson.GetIdStr(item, "bot_id"));
        if (id.Length == 0) return null;
        var name = FirstNonEmpty(
            YunhuJson.GetStr(item, "nickname"), YunhuJson.GetStr(item, "name"),
            YunhuJson.GetStr(item, "groupName"), YunhuJson.GetStr(item, "group_name"),
            YunhuJson.GetStr(item, "botName"), YunhuJson.GetStr(item, "bot_name"));
        var avatar = FirstNonEmpty(
            YunhuJson.GetStr(item, "avatarUrl"), YunhuJson.GetStr(item, "avatar_url"),
            YunhuJson.GetStr(item, "avatar"), YunhuJson.GetStr(item, "headUrl"));
        return new YunhuUserHit(id, name, avatar, type.Value);
    }

    // ---- 他人资料（POST /v1/user/get-user，GetUserResponse）：字段可能是 camelCase 也可能是 snake_case ----
    public static AccountInfo ToAccountFromGetUser(JsonObject d)
    {
        var name = YunhuJson.GetStr(d, "name");
        // 没头像就留空，让主页显示首字母色块；不要回落到 avatar_me.png（那是本人的占位图）。
        var avatar = FirstNonEmpty(YunhuJson.GetStr(d, "avatarUrl"), YunhuJson.GetStr(d, "avatar_url"), YunhuJson.GetStr(d, "avatar"));
        var register = FirstNonEmpty(YunhuJson.GetStr(d, "registerTime"), YunhuJson.GetStr(d, "register_time"));
        var intro = "";
        if (d["profileInfo"] is JsonObject p1) intro = YunhuJson.GetStr(p1, "introduction");
        if (intro.Length == 0 && d["profile_info"] is JsonObject p2) intro = YunhuJson.GetStr(p2, "introduction");
        System.DateTimeOffset? joined = null;
        if (register.Length > 0 && System.DateTimeOffset.TryParse(register, out var jt)) joined = jt;
        return new AccountInfo(
            Name: name,
            Avatar: avatar,
            Hrosto: 0,
            AccountAge: register,
            Followers: 0,
            Achievements: 0)
        {
            Id = YunhuJson.GetIdStr(d, "id"),
            DisplayName = name,
            About = intro.Length > 0 ? intro : null,
            JoinedAt = joined,
            OnlineDays = YunhuJson.GetInt(d, "online_day") is var od and > 0 ? od : null,
            ContinuousOnlineDays = YunhuJson.GetInt(d, "continuous_online_day") is var cd and > 0 ? cd : null,
            RegisterTime = register.Length > 0 ? register : null,
        };
    }

    // ---- 账户（/v1/user/info：id / name / avatar / phone / email / coin / is_vip；coin 不是 karma，不映射）----
    public static AccountInfo ToAccount(JsonObject info)
    {
        var name = YunhuJson.GetStr(info, "name");
        // 头像字段可能是 avatar（JSON 版）或 avatar_url（proto 版），两边都试。
        var avatar = FirstNonEmpty(YunhuJson.GetStr(info, "avatar"), YunhuJson.GetStr(info, "avatarUrl"), YunhuJson.GetStr(info, "avatar_url"));
        return new AccountInfo(
            Name: name,
            Avatar: string.IsNullOrWhiteSpace(avatar) ? "avatar_me.png" : avatar,
            Hrosto: 0,
            AccountAge: "",
            Followers: 0,
            Achievements: 0)
        {
            Id = YunhuJson.GetLong(info, "id").ToString(),
            DisplayName = name,
            Phone = NullIfEmpty(YunhuJson.GetStr(info, "phone")),
            Email = NullIfEmpty(YunhuJson.GetStr(info, "email")),
        };
    }

    /// <summary>get-user-data 的资料字段合并进 AccountInfo（简介/性别/生日/所在地）。</summary>
    public static AccountInfo WithUserData(AccountInfo account, JsonObject data) => account with
    {
        About = GetStrOrNull(data, "introduction") ?? account.About,
        Gender = YunhuJson.GetInt(data, "gender") is var g and >= 1 and <= 3 ? g : account.Gender,
        Birthday = YunhuJson.GetLong(data, "birthday") is var b and > 0 ? b : account.Birthday,
        Province = GetStrOrNull(data, "province") ?? account.Province,
        City = GetStrOrNull(data, "city") ?? account.City,
        District = GetStrOrNull(data, "district") ?? account.District,
        LocationCode = GetStrOrNull(data, "locationCode") ?? account.LocationCode,
    };

    private static string? GetStrOrNull(JsonObject o, string name) =>
        YunhuJson.GetStr(o, name) is { Length: > 0 } s ? s : null;

    private static string? NullIfEmpty(string s) => s.Length > 0 ? s : null;

    /// <summary>
    /// 私聊消息：Msg / WsMsg 的 JsonObject（YunhuProto 解出）→ ChatMessage。
    /// sender.chat_id 是发消息的人（1v1 里就是对方或自己的 userId）；chatId/chatType 是会话，由调用方传（WsMsg 里也有）。
    /// msg.proto 的 Msg 没有 update_time 字段，UpdateTimeMs 取 send/edit/delete 三者最大，供 by-update 补拉用。
    /// </summary>
    public static ChatMessage ChatMessageFrom(JsonObject o, string chatId, int chatType, string? myId)
    {
        var sender = o["sender"] as JsonObject;
        var senderId = sender is not null ? YunhuJson.GetStr(sender, "chatId") : "";
        var sendTime = YunhuJson.GetLong(o, "sendTime");
        var editTime = YunhuJson.GetLong(o, "editTime");
        var deleteTime = YunhuJson.GetLong(o, "msgDeleteTime");
        var m = new ChatMessage
        {
            Id = YunhuJson.GetStr(o, "msgId"),
            ChatId = chatId.Length > 0 ? chatId : YunhuJson.GetStr(o, "chatId"),
            ChatType = chatType,
            SenderId = senderId,
            SenderName = sender is not null ? YunhuJson.GetStr(sender, "name") : "",
            SenderAvatar = sender is not null ? YunhuJson.GetStr(sender, "avatarUrl") : null,
            // myId 未知时按 direction 回落（right = 自己发的）
            FromMe = myId is { Length: > 0 }
                ? string.Equals(senderId, myId, StringComparison.Ordinal)
                : string.Equals(YunhuJson.GetStr(o, "direction"), "right", StringComparison.OrdinalIgnoreCase),
            ContentType = (int)YunhuJson.GetLong(o, "contentType"),
            SendTimeMs = sendTime,
            MsgSeq = YunhuJson.GetLong(o, "msgSeq"),
            UpdateTimeMs = Math.Max(sendTime, Math.Max(editTime, deleteTime)),
            IsRecalled = deleteTime > 0,
            IsEdited = editTime > 0,
            EditTimeMs = editTime,
            QuoteMsgId = YunhuJson.GetStr(o, "quoteMsgId"),
        };
        if (o["content"] is JsonObject c)
        {
            m.Text = YunhuJson.GetStr(c, "text");
            var imageUrl = YunhuJson.GetStr(c, "imageUrl");
            // 图片消息：服务端一般直接给 image_url；没给时 text 里可能是七牛 key，按 key 拼公开地址
            if (imageUrl.Length == 0 && m.ContentType == ChatContentType.Image && m.Text.Length > 0 && !m.Text.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                imageUrl = "https://chat-img.jwznb.com/" + m.Text;
            m.ImageUrl = imageUrl.Length > 0 ? imageUrl : null;
            m.ImageWidth = (int)YunhuJson.GetLong(c, "width");
            m.ImageHeight = (int)YunhuJson.GetLong(c, "height");
            var sticker = YunhuJson.GetStr(c, "stickerUrl");
            m.StickerUrl = sticker.Length > 0 ? sticker : null;
            var audio = YunhuJson.GetStr(c, "audioUrl");
            m.AudioUrl = audio.Length > 0 ? audio : null;
            m.AudioSeconds = (int)YunhuJson.GetLong(c, "audioTime");
            var video = YunhuJson.GetStr(c, "videoUrl");
            m.VideoUrl = video.Length > 0 ? video : null;
            m.VideoSeconds = (int)YunhuJson.GetLong(c, "videoTime");
            var fileName = YunhuJson.GetStr(c, "fileName");
            m.FileName = fileName.Length > 0 ? fileName : null;
            var fileUrl = YunhuJson.GetStr(c, "fileUrl");
            m.FileUrl = fileUrl.Length > 0 ? fileUrl : null;
            m.FileSize = YunhuJson.GetLong(c, "fileSize");
            var quoteText = YunhuJson.GetStr(c, "quoteMsgText");
            m.QuoteText = quoteText.Length > 0 ? quoteText : null;
            var quoteImage = YunhuJson.GetStr(c, "quoteImageUrl");
            m.QuoteImageUrl = quoteImage.Length > 0 ? quoteImage : null;
            var postId = YunhuJson.GetStr(c, "postId");
            m.PostId = postId.Length > 0 ? postId : null;
            var postTitle = YunhuJson.GetStr(c, "postTitle");
            m.PostTitle = postTitle.Length > 0 ? postTitle : null;
            var postContent = YunhuJson.GetStr(c, "postContent");
            m.PostContent = postContent.Length > 0 ? postContent : null;
            // 卡片类消息的载荷不在 text：buttons/form/tip/call 一并保留，渲染层解析（不丢字段）
            m.ButtonsJson = NullIfEmpty(YunhuJson.GetStr(c, "buttons"));
            m.FormJson = NullIfEmpty(YunhuJson.GetStr(c, "form"));
            m.TipText = NullIfEmpty(YunhuJson.GetStr(c, "tip"));
            m.CallText = NullIfEmpty(YunhuJson.GetStr(c, "callText"));
            m.CallStatusText = NullIfEmpty(YunhuJson.GetStr(c, "callStatusText"));
        }
        return m;
    }
}
