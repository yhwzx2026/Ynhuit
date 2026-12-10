// 云湖 JSON → Duxiva 模型的映射（只做形状转换，不调接口）。
// 已知取舍（映射报告第 10 节 / 本刀范围）：
//   - PostDto.Score 是云湖点赞数 likeNum，不是净票数（云湖没有踩，小服务器未建，暂用点赞数代替；
//     VoteAsync 只做提交，界面是乐观更新，不依赖返回值）；
//   - 帖子没有图片字段（列表/详情响应里没有 image 字段），Kind 一律 text，Markdown 原文原样显示；
//   - 帖子对象里没有分区名，只有 baId，分区名靠 YunhuApiClient 的分区缓存，查不到回落到“云湖”。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Duxiva.Models;
using Duxiva.Services.Data;

namespace Duxiva.Services.Data.Http;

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

    // ---- 分页：云湖数字 page/size 包成 Duxiva 的 next_cursor（"page:N"）----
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
    public static string AgeOf(JsonObject o)
    {
        var text = YunhuJson.GetStr(o, "createTimeText");
        if (!string.IsNullOrWhiteSpace(text)) return text;
        var unix = YunhuJson.GetLong(o, "createTime");
        if (unix > 0) return ServerMappers.Age(DateTimeOffset.FromUnixTimeSeconds(unix).ToString("o"));
        return "";
    }

    // ---- 帖子 ----
    public static PostDto ToPost(JsonObject o, YunhuApiClient client)
    {
        var baId = YunhuJson.GetLong(o, "baId");
        var baName = client.TryGetBaName(baId, out var n) ? n : "云湖";
        var senderId = YunhuJson.GetLong(o, "senderId");
        var content = YunhuJson.GetStr(o, "content");
        var isMarkdown = YunhuJson.GetInt(o, "contentType") == 2;
        // 云湖帖子没有单独的图片字段，图都嵌在正文里（![](url)）：抽出来给卡片 / 详情的轮播。
        // 不看 contentType：很多 contentType=1 的「纯文本」帖正文其实也写了 Markdown（用户反馈：星号原样露出），客户端一律按 Markdown 渲染。
        // IsMarkdown 仍如实记录服务端的 contentType，只用于编辑时原样回传，不改变帖子在服务端的类型。
        var images = Duxiva.Controls.MarkdownView.ExtractImageUrls(content);
        return new PostDto
        {
            Id = YunhuJson.GetLong(o, "id").ToString(),
            Subduxiva = baName,
            // 分区头像：之前一直是 null，信息流卡片只能显示字母圆圈；现在从分区缓存取（拉信息流前已热缓存）。
            SubduxivaIcon = client.TryGetBaAvatar(baId, out var baAvatar) ? baAvatar : null,
            SubduxivaColor = ServerMappers.AvatarColor(baName),
            Author = YunhuJson.GetStr(o, "senderNickname"),
            AuthorId = senderId > 0 ? senderId.ToString() : "",
            AuthorAvatar = YunhuJson.GetStr(o, "senderAvatar"),
            AuthorIsBot = false,
            Age = AgeOf(o),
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
        return new CommentDto
        {
            Id = YunhuJson.GetLong(o, "id").ToString(),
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
            NotificationLevel = "off",
            IsMuted = false,
            Flairs = new List<string>(),
            Pinned = new List<PinnedPost>(),
            Posts = new List<PostDto>(),
        };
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
        };
    }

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
        }
        return m;
    }
}
