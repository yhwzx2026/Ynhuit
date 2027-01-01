using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;

namespace Ynhuit.Services.Data.Mock;

/// <summary>
/// 「消息」Tab（用户私信会话）假数据：一个单聊（未读 2 条）、一个群聊（有人 @ 我）、一个安静的单聊。
/// 对方名字取 Mock 评论里真实出现过的用户；头像用 Assets 里的本地头像文件（与评论头像同一套）。
/// 聊天页：内存消息（文字 / Markdown / 图片 / 撤回 / 编辑各一条），发消息后 600ms 对方回一句（MessageReceived，后台线程）。
/// 群聊点开不在这里处理（聊天页只做 1v1，群聊由 InboxViewModel 拦下提示暂未开放）。
/// </summary>
public sealed class MockUserChatService(MockStore store) : IUserChatService
{
    private const int PageSize = 20;
    private readonly object _lock = new();
    private readonly Dictionary<string, List<ChatMessage>> _messages = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);
    private int _seq;

    /// <summary>只给截图场景用：藏起社区助手会话，模拟没用过社区功能的新号（通知 Tab 空态）。正式代码不用。</summary>
    public static bool HideAssistantConversation { get; set; }

    public event EventHandler<ChatMessage>? MessageReceived;
    public event EventHandler<bool>? ConnectionChanged;

    public Task<List<UserConversation>> ListConversationsAsync(CancellationToken ct = default) => store.Reply(() =>
    {
        var now = DateTimeOffset.UtcNow;
        string Ago(double minutes) => now.AddMinutes(-minutes).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var list = new List<UserConversation>
        {
            new()
            {
                ChatId = "u_pixel_pizza", ChatType = UserChatTypes.Private, Name = "pixel_pizza",
                AvatarUrl = "avatar_coderroring.png", Preview = "那个番茄钟的源码能发我看看吗？", CreatedAt = Ago(12), UnreadCount = _dismissed.Contains("u_pixel_pizza") ? 0 : 2,
            },
            new()
            {
                ChatId = "g_vibecoding", ChatType = UserChatTypes.Group, Name = "Vibe Coding 交流群",
                AvatarUrl = "icon_vibecoding.png", Preview = "NordicRoads: @我 明天一起联调那个插件？", CreatedAt = Ago(47), UnreadCount = _dismissed.Contains("g_vibecoding") ? 0 : 5, HasMention = !_dismissed.Contains("g_vibecoding"),
            },
            new()
            {
                ChatId = "u_nordicroads", ChatType = UserChatTypes.Private, Name = "NordicRoads",
                AvatarUrl = "avatar_timcorin.png", Preview = "冰岛那篇游记写得真好，已收藏。", CreatedAt = Ago(60 * 26), UnreadCount = 0,
            },
            // 旧 1v1 会话（2026-12-07 私信故障的回归用：几周/几个月前的会话也要列出来，按时间排在下面）。
            new()
            {
                ChatId = "u_old30", ChatType = UserChatTypes.Private, Name = "阿乙",
                AvatarUrl = "avatar_coderroring.png", Preview = "那个插件联调完了吗？", CreatedAt = Ago(60 * 24 * 30), UnreadCount = 1,
            },
            new()
            {
                ChatId = "u_old90", ChatType = UserChatTypes.Private, Name = "老友甲",
                AvatarUrl = "avatar_timcorin.png", Preview = "好久不见，最近怎么样", CreatedAt = Ago(60 * 24 * 90), UnreadCount = 0,
            },
            new()
            {
                ChatId = "u_old120", ChatType = UserChatTypes.Private, Name = "戊",
                AvatarUrl = "avatar_coderroring.png", Preview = "上次说的那本书看完了", CreatedAt = Ago(60 * 24 * 120), UnreadCount = 0,
            },
            // 其余旧会话（让消息列表够长、能往下滚：顶栏不透明的截图核对要滚一段看标题/分页行透不透内容）。
            new() { ChatId = "u_extra1", ChatType = UserChatTypes.Private, Name = "大刘", AvatarUrl = "avatar_timcorin.png", Preview = "那个文档我发你邮箱了", CreatedAt = Ago(60 * 24 * 2), UnreadCount = 0 },
            new() { ChatId = "u_extra2", ChatType = UserChatTypes.Private, Name = "小北", AvatarUrl = "avatar_coderroring.png", Preview = "周末去爬山吗", CreatedAt = Ago(60 * 24 * 3), UnreadCount = 0 },
            new() { ChatId = "u_extra3", ChatType = UserChatTypes.Private, Name = "阿南", AvatarUrl = "avatar_timcorin.png", Preview = "链接打不开，你再发一次", CreatedAt = Ago(60 * 24 * 4), UnreadCount = 0 },
            new() { ChatId = "u_extra4", ChatType = UserChatTypes.Private, Name = "老周", AvatarUrl = "avatar_coderroring.png", Preview = "会议改到下午三点", CreatedAt = Ago(60 * 24 * 5), UnreadCount = 0 },
            new() { ChatId = "u_extra5", ChatType = UserChatTypes.Private, Name = "小林", AvatarUrl = "avatar_timcorin.png", Preview = "照片修好了，看看", CreatedAt = Ago(60 * 24 * 6), UnreadCount = 0 },
            new() { ChatId = "u_extra6", ChatType = UserChatTypes.Private, Name = "阿杰", AvatarUrl = "avatar_coderroring.png", Preview = "游戏今晚开黑吗", CreatedAt = Ago(60 * 24 * 7), UnreadCount = 0 },
            new() { ChatId = "u_extra7", ChatType = UserChatTypes.Private, Name = "老吴", AvatarUrl = "avatar_timcorin.png", Preview = "车票帮你买好了", CreatedAt = Ago(60 * 24 * 8), UnreadCount = 0 },
            new() { ChatId = "u_extra8", ChatType = UserChatTypes.Private, Name = "小陈", AvatarUrl = "avatar_coderroring.png", Preview = "方案第二版发群里了", CreatedAt = Ago(60 * 24 * 9), UnreadCount = 0 },
        };
        // 社区助手通知会话（机器人 ID 61504323，chat_type=3）：通知 Tab 只列这一条；未读 2 条。
        if (!HideAssistantConversation)
            list.Add(new UserConversation
            {
                ChatId = UserChatTypes.CommunityAssistantId, ChatType = UserChatTypes.Bot, Name = "社区助手",
                AvatarUrl = null, Preview = "NordicRoads 评论了你的帖子「冰岛环岛自驾 7 天」：这组照片绝了，下次带我一个",
                CreatedAt = Ago(8), UnreadCount = _dismissed.Contains(UserChatTypes.CommunityAssistantId) ? 0 : 2,
            });
        return list.OrderByDescending(c => c.CreatedAt, StringComparer.Ordinal).ToList();
    }, ct);

    public Task<PagedResult<ChatMessage>> GetMessagesAsync(string chatId, int chatType, string? beforeMsgId = null, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            var all = Messages(chatId);
            lock (_lock) _dismissed.Add(chatId);
            var end = beforeMsgId is null ? all.Count : Math.Clamp(all.FindIndex(m => m.Id == beforeMsgId), 0, all.Count);
            var start = Math.Max(0, end - PageSize);
            return new PagedResult<ChatMessage>
            {
                Items = all.Skip(start).Take(end - start).Select(Copy).ToList(),
                NextCursor = start > 0 ? all[start].Id : null,
            };
        }, ct);

    public Task<ChatMessage> SendTextAsync(string chatId, int chatType, string text, int contentType = ChatContentType.Text,
        string? quoteMsgId = null, string? quoteText = null, CancellationToken ct = default) => store.Reply(() =>
    {
        text = text.Trim();
        if (text.Length == 0) throw new ApiException("消息不能为空", 400);
        var m = Add(chatId, chatType, fromMe: true, contentType, text, quoteMsgId, quoteText);
        _ = ReplyLaterAsync(chatId, chatType, text);
        return Copy(m);
    }, ct);

    public Task<ChatMessage> SendImageAsync(string chatId, int chatType, Stream content, string fileName, string contentType,
        string? quoteMsgId = null, string? quoteText = null, string? quoteImageUrl = null, CancellationToken ct = default) => store.Reply(() =>
    {
        // Mock 不真上传：图片消息直接用一张本地图当回显。
        var m = Add(chatId, chatType, fromMe: true, ChatContentType.Image, "");
        m.ImageUrl = "aoc_post.jpg";
        m.ImageWidth = 1200;
        m.ImageHeight = 800;
        m.QuoteMsgId = quoteMsgId ?? "";
        m.QuoteText = quoteText;
        m.QuoteImageUrl = quoteImageUrl;
        _ = ReplyLaterAsync(chatId, chatType, "[图片]");
        return Copy(m);
    }, ct);

    public Task RecallAsync(string msgId, string chatId, int chatType, CancellationToken ct = default) => store.Reply(() =>
    {
        var m = Find(chatId, msgId) ?? throw new ApiException("消息不存在", 404);
        m.IsRecalled = true;
        m.UpdateTimeMs = NowMs();
        MessageReceived?.Invoke(this, Copy(m));
    }, ct);

    public Task RecallBatchAsync(IReadOnlyList<string> msgIds, string chatId, int chatType, CancellationToken ct = default) => store.Reply(() =>
    {
        foreach (var id in msgIds)
        {
            var m = Find(chatId, id);
            if (m is null) continue;
            m.IsRecalled = true;
            m.UpdateTimeMs = NowMs();
            MessageReceived?.Invoke(this, Copy(m));
        }
    }, ct);

    public Task EditAsync(string msgId, string chatId, int chatType, string text, int contentType = ChatContentType.Text, CancellationToken ct = default) => store.Reply(() =>
    {
        text = text.Trim();
        if (text.Length == 0) throw new ApiException("消息不能为空", 400);
        var m = Find(chatId, msgId) ?? throw new ApiException("消息不存在", 404);
        m.Text = text;
        m.ContentType = contentType;
        m.IsEdited = true;
        m.EditTimeMs = NowMs();
        m.UpdateTimeMs = NowMs();
        MessageReceived?.Invoke(this, Copy(m));
    }, ct);

    public Task DeleteAsync(string msgId, string chatId, int chatType, CancellationToken ct = default) => store.Reply(() =>
    {
        lock (_lock)
        {
            var all = Messages(chatId);
            all.RemoveAll(m => m.Id == msgId);
        }
    }, ct);

    public Task ForwardAsync(string msgId, int sourceChatType, IReadOnlyList<(string ChatId, int ChatType)> recipients, CancellationToken ct = default) => store.Reply(() =>
    {
        ChatMessage? src = null;
        lock (_lock)
        {
            foreach (var list in _messages.Values)
            {
                src = list.FirstOrDefault(m => m.Id == msgId);
                if (src is not null) break;
            }
        }
        if (src is null) throw new ApiException("消息不存在", 404);
        foreach (var (chatId, chatType) in recipients)
        {
            var copy = Copy(src);
            copy.Id = $"cm_mock{Interlocked.Increment(ref _seq)}";
            copy.ChatId = chatId;
            copy.ChatType = chatType;
            copy.FromMe = true;
            copy.SendTimeMs = NowMs();
            copy.UpdateTimeMs = NowMs();
            lock (_lock) Messages(chatId).Add(copy);
            MessageReceived?.Invoke(this, Copy(copy));
        }
    }, ct);

    public Task DismissAsync(string chatId, long readUpToMs = 0, CancellationToken ct = default) => store.Reply(() =>
    {
        lock (_lock) _dismissed.Add(chatId);
    }, ct);

    public Task<GroupInfo> GetGroupInfoAsync(string groupId, CancellationToken ct = default) => store.Reply(() => new GroupInfo
    {
        GroupId = groupId,
        Name = groupId == "g_vibecoding" ? "Vibe Coding 交流群" : "群聊 " + groupId,
        AvatarUrl = "icon_vibecoding.png",
        Introduction = "一起聊聊 Vibe Coding 与 AI 编程工具。",
        CategoryName = "技术-IT/互联网",
        DirectJoin = true,
    }, ct);

    private readonly HashSet<string> _joinedGroups = new(StringComparer.Ordinal);

    public Task JoinGroupAsync(string groupId, CancellationToken ct = default) => store.Reply(() =>
    {
        lock (_lock) _joinedGroups.Add(groupId);
    }, ct);

    public Task<ShareTargetInfo> ResolveShareAsync(string key, string ts, CancellationToken ct = default) => store.Reply(() => new ShareTargetInfo
    {
        ChatId = "g_vibecoding", ChatType = UserChatTypes.Group, ChatName = "Vibe Coding 交流群",
        ImageUrl = "icon_vibecoding.png", InviterId = "u_pixel_pizza",
    }, ct);

    public Task<string> CreateShareLinkAsync(string chatId, int chatType, string chatName, CancellationToken ct = default) =>
        store.Reply(() => $"https://yhfx.jwznb.com/share?key=mock-{chatId}&ts=1797598840", ct);

    public Task<List<ChatMessage>> GetUpdatesAsync(string chatId, int chatType, long sinceMs, CancellationToken ct = default) =>
        store.Reply(() => Messages(chatId).Where(m => m.UpdateTimeMs > sinceMs).Select(Copy).ToList(), ct);

    public void EnsureConnected() { }

    public void Disconnect() { }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static ChatMessage Copy(ChatMessage m) => new()
    {
        Id = m.Id, ChatId = m.ChatId, ChatType = m.ChatType, SenderId = m.SenderId, SenderName = m.SenderName,
        SenderAvatar = m.SenderAvatar, FromMe = m.FromMe, ContentType = m.ContentType, Text = m.Text,
        ImageUrl = m.ImageUrl, ImageWidth = m.ImageWidth, ImageHeight = m.ImageHeight,
        StickerUrl = m.StickerUrl, AudioUrl = m.AudioUrl, AudioSeconds = m.AudioSeconds,
        VideoUrl = m.VideoUrl, VideoSeconds = m.VideoSeconds, FileName = m.FileName, FileUrl = m.FileUrl, FileSize = m.FileSize,
        QuoteMsgId = m.QuoteMsgId, QuoteText = m.QuoteText, QuoteImageUrl = m.QuoteImageUrl,
        PostId = m.PostId, PostTitle = m.PostTitle, PostContent = m.PostContent,
        ButtonsJson = m.ButtonsJson, FormJson = m.FormJson, TipText = m.TipText, CallText = m.CallText, CallStatusText = m.CallStatusText,
        SendTimeMs = m.SendTimeMs, MsgSeq = m.MsgSeq, UpdateTimeMs = m.UpdateTimeMs,
        IsRecalled = m.IsRecalled, RecalledByName = m.RecalledByName, IsEdited = m.IsEdited, EditTimeMs = m.EditTimeMs,
    };

    private ChatMessage? Find(string chatId, string msgId)
    {
        lock (_lock) return Messages(chatId).FirstOrDefault(m => m.Id == msgId);
    }

    private ChatMessage Add(string chatId, int chatType, bool fromMe, int contentType, string text, string? quoteMsgId = null, string? quoteText = null)
    {
        var now = NowMs();
        var m = new ChatMessage
        {
            Id = $"cm_mock{Interlocked.Increment(ref _seq)}",
            ChatId = chatId,
            ChatType = chatType,
            SenderId = fromMe ? "me" : chatId,
            SenderName = fromMe ? "我" : PeerName(chatId),
            SenderAvatar = fromMe ? "avatar_me.png" : PeerAvatar(chatId),
            FromMe = fromMe,
            ContentType = contentType,
            Text = text,
            SendTimeMs = now,
            MsgSeq = now,
            UpdateTimeMs = now,
            QuoteMsgId = quoteMsgId ?? "",
            QuoteText = quoteText,
        };
        lock (_lock) Messages(chatId).Add(m);
        return m;
    }

    private async Task ReplyLaterAsync(string chatId, int chatType, string text)
    {
        await Task.Delay(600).ConfigureAwait(false);
        var reply = text.Contains('?') || text.Contains('？')
            ? "好问题，我想想再回你。"
            : $"收到：「{(text.Length > 40 ? text[..40] + "…" : text)}」";
        var m = Add(chatId, chatType, fromMe: false, ChatContentType.Text, reply);
        MessageReceived?.Invoke(this, Copy(m));
    }

    private static string PeerName(string chatId) => chatId switch
    {
        "u_pixel_pizza" => "pixel_pizza",
        "u_nordicroads" => "NordicRoads",
        "u_old30" => "阿乙",
        "u_old90" => "老友甲",
        "u_old120" => "戊",
        UserChatTypes.CommunityAssistantId => "社区助手",
        _ => chatId,
    };

    private static string PeerAvatar(string chatId) => chatId switch
    {
        "u_pixel_pizza" => "avatar_coderroring.png",
        "u_nordicroads" => "avatar_timcorin.png",
        _ => "",
    };

    /// <summary>种子消息（只在第一次打开该会话时生成；pixel_pizza 覆盖文字 / Markdown / 图片 / 撤回 / 编辑）。</summary>
    private List<ChatMessage> Messages(string chatId)
    {
        lock (_lock)
        {
            if (_messages.TryGetValue(chatId, out var list)) return list;
            list = Seed(chatId);
            _messages[chatId] = list;
            return list;
        }
    }

    private List<ChatMessage> Seed(string chatId)
    {
        var now = DateTimeOffset.UtcNow;
        long Ms(double minutes) => now.AddMinutes(-minutes).ToUnixTimeMilliseconds();
        ChatMessage M(string id, bool fromMe, int type, string text, double minutesAgo) => new()
        {
            Id = id, ChatId = chatId, ChatType = UserChatTypes.Private,
            SenderId = fromMe ? "me" : chatId,
            SenderName = fromMe ? "我" : PeerName(chatId),
            SenderAvatar = fromMe ? "avatar_me.png" : PeerAvatar(chatId),
            FromMe = fromMe, ContentType = type, Text = text,
            SendTimeMs = Ms(minutesAgo), MsgSeq = Ms(minutesAgo), UpdateTimeMs = Ms(minutesAgo),
        };
        return chatId switch
        {
            "u_pixel_pizza" => SeedPixelPizza(M, Ms),
            "u_nordicroads" => new List<ChatMessage>
            {
                M("cm_seed_n1", fromMe: false, ChatContentType.Text, "冰岛那篇游记写得真好，已收藏。", -(60 * 26)),
                M("cm_seed_n2", fromMe: true, ChatContentType.Text, "谢谢！下一篇写极光，正在整理照片", -(60 * 25)),
            },
            // 旧会话的历史（烟测截图：点进 90 天前的会话，历史正常显示）。
            "u_old90" => new List<ChatMessage>
            {
                M("cm_seed_o1", fromMe: false, ChatContentType.Text, "好久不见，最近怎么样", 60 * 24 * 90),
                M("cm_seed_o2", fromMe: true, ChatContentType.Text, "挺好的，你呢？上次说的项目后来怎么样了", 60 * 24 * 89),
                M("cm_seed_o3", fromMe: false, ChatContentType.Text, "项目上线了，改天细聊", 60 * 24 * 89),
            },
            "u_old30" => new List<ChatMessage>
            {
                M("cm_seed_t1", fromMe: false, ChatContentType.Text, "那个插件联调完了吗？", 60 * 24 * 30),
            },
            "u_old120" => new List<ChatMessage>
            {
                M("cm_seed_w1", fromMe: false, ChatContentType.Text, "上次说的那本书看完了", 60 * 24 * 120),
            },
            UserChatTypes.CommunityAssistantId => SeedAssistant(M, Ms),
            "g_vibecoding" => SeedGroup(Ms),
            _ => new List<ChatMessage>(),
        };
    }

    /// <summary>群聊种子：多个人发消息，验证群聊里每条按发消息的人显示名字/头像、换人新起一组。</summary>
    private List<ChatMessage> SeedGroup(Func<double, long> ms)
    {
        ChatMessage G(string id, string senderId, string senderName, string? avatar, string text, double minutesAgo) => new()
        {
            Id = id, ChatId = "g_vibecoding", ChatType = UserChatTypes.Group,
            SenderId = senderId, SenderName = senderName, SenderAvatar = avatar,
            FromMe = false, ContentType = ChatContentType.Text, Text = text,
            SendTimeMs = ms(minutesAgo), MsgSeq = ms(minutesAgo), UpdateTimeMs = ms(minutesAgo),
        };
        ChatMessage Me(string id, string text, double minutesAgo) => new()
        {
            Id = id, ChatId = "g_vibecoding", ChatType = UserChatTypes.Group,
            SenderId = "me", SenderName = "我", SenderAvatar = "avatar_me.png",
            FromMe = true, ContentType = ChatContentType.Text, Text = text,
            SendTimeMs = ms(minutesAgo), MsgSeq = ms(minutesAgo), UpdateTimeMs = ms(minutesAgo),
        };
        return new List<ChatMessage>
        {
            G("cm_seed_g1", "u_aqiang", "阿强", null, "有人试过新出的那个番茄钟插件吗？", 60 * 5),
            G("cm_seed_g2", "u_aqiang", "阿强", null, "我这边跑起来有点卡", 60 * 5 - 2),
            G("cm_seed_g3", "u_xiaomei", "小美", null, "我试了，挺稳的，你把缓存清一下", 60 * 5 - 4),
            Me("cm_seed_g4", "收到，我晚点也试试", 60 * 5 - 6),
        };
    }

    /// <summary>社区助手通知种子：一条点赞（纯文本）、一条带帖子的通知（文章消息，PostId 能跳帖子详情）、一条评论（纯文本）。</summary>
    private List<ChatMessage> SeedAssistant(Func<string, bool, int, string, double, ChatMessage> m, Func<double, long> ms)
    {
        var list = new List<ChatMessage>
        {
            m("cm_seed_a1", false, ChatContentType.Text, "pixel_pizza 点赞了你的帖子「增强现实透视黑洞」", -32),
            m("cm_seed_a2", false, ChatContentType.Article, "", -12),
            m("cm_seed_a3", false, ChatContentType.Text, "NordicRoads 评论了你的帖子「冰岛环岛自驾 7 天」：这组照片绝了，下次带我一个", -8),
        };
        foreach (var x in list) x.ChatType = UserChatTypes.Bot;
        list[1].PostId = "t3_vibecoding_blackhole";
        list[1].PostTitle = "我制作了一个由比萨表情符号构成的增强现实透视黑洞，你可以把它放在客厅里。";
        list[1].PostContent = "由比萨表情符号构成的增强现实透视黑洞，放在客厅里。";
        return list;
    }

    private List<ChatMessage> SeedPixelPizza(Func<string, bool, int, string, double, ChatMessage> m, Func<double, long> ms)
    {
        var list = new List<ChatMessage>
        {
            m("cm_seed1", false, ChatContentType.Text, "嗨，看到你那篇番茄钟的帖子了，写得真不错", -(60 * 26 + 30)),
            m("cm_seed2", true, ChatContentType.Text, "谢谢！其实还有个 v2 的想法没写进去", -(60 * 26 + 29)),
            m("cm_seed3", false, ChatContentType.Markdown, "我把想法整理了一下：\n- 计时 25 分钟\n- 休息 5 分钟\n\n**重点是别被打断**", -(60 * 26 + 25)),
            m("cm_seed4", false, ChatContentType.Image, "", -(60 * 26 + 20)),
            m("cm_seed5", false, ChatContentType.Text, "这张图就是我想说的流程", -(60 * 26 + 20)),
            m("cm_seed6", true, ChatContentType.Text, "这个思路可以，我周末试试", -(60 * 26 + 18)),
            m("cm_seed7", false, ChatContentType.Text, "", -40),
            m("cm_seed8", false, ChatContentType.Text, "那个番茄钟的源码能发我看看吗？", -12),
        };
        list[3].ImageUrl = "aoc_post.jpg";
        list[3].ImageWidth = 1200;
        list[3].ImageHeight = 800;
        list[5].IsEdited = true;
        list[5].EditTimeMs = ms(-(60 * 26 + 10));
        list[6].IsRecalled = true;
        return list;
    }
}
