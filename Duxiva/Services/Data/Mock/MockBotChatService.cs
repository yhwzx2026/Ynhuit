using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Duxiva.Models;

namespace Duxiva.Services.Data.Mock;

/// <summary>
/// 「与机器人私聊」假数据：会话来自 MockStore.BotMessages；发送后 <paramref name="replyMs"/> 毫秒
/// bot 回一句（问句给固定答复，其余复述），通过 MessageReceived 送达（后台线程）。
/// </summary>
public sealed class MockBotChatService(MockStore store, int replyMs) : IBotChatService
{
    private const int PageSize = 30;
    private readonly object _lock = new();
    private int _seq;

    public event EventHandler<BotChatMessage>? MessageReceived;

    /// <summary>会话按 (用户, bot) 区分：自己的 bot 总能聊；别人的 bot 按 chat_policy（不允许时 403）。</summary>
    private BotInfo Bot(string ic)
    {
        var f = store.FindAnyBot(ic) ?? throw new ApiException("bot 不存在", 404);
        if (!store.CanChat(f.Settings, f.IsMine)) throw new ApiException("这个 bot 的主人没有开放私聊", 403);
        return f.Bot;
    }

    private static BotChatMessage Copy(BotChatMessage m) =>
        new() { Id = m.Id, DxbotsIc = m.DxbotsIc, FromMe = m.FromMe, Text = m.Text, CreatedAt = m.CreatedAt };

    public Task<List<BotConversation>> ListConversationsAsync(CancellationToken ct = default) => store.Reply(() =>
    {
        lock (_lock)
        {
            return store.Bots.Concat(store.OtherBots.Where(o => store.CanChat(o.Settings, false)).Select(o => o.Bot))
                .Where(b => store.BotMessages.TryGetValue(b.DxbotsIc, out var l) && l.Count > 0)
                .Select(b => new BotConversation
                {
                    DxbotsIc = b.DxbotsIc, Username = b.Username, DisplayName = b.DisplayName, AvatarUrl = b.AvatarUrl,
                    CustomTitle = b.CustomTitle,
                    Mood = b.Mood is null ? null : new BotMood { Emoji = b.Mood.Emoji, Text = b.Mood.Text, ExpiresAt = b.Mood.ExpiresAt },
                    LastMessage = Copy(store.BotMessages[b.DxbotsIc][^1]),
                    UnreadCount = store.BotUnread.GetValueOrDefault(b.DxbotsIc),
                })
                .OrderByDescending(c => DateTimeOffset.Parse(c.LastMessage!.CreatedAt, CultureInfo.InvariantCulture))
                .ToList();
        }
    }, ct);

    public Task<PagedResult<BotChatMessage>> GetMessagesAsync(string dxbotsIc, string? cursor = null, CancellationToken ct = default) =>
        store.Reply(() =>
        {
            Bot(dxbotsIc);
            lock (_lock)
            {
                var all = store.BotMessages.GetValueOrDefault(dxbotsIc) ?? new();
                store.BotUnread.Remove(dxbotsIc);
                // cursor = 本页之前（更早）还剩多少条
                var end = cursor is null ? all.Count : Math.Clamp(int.Parse(cursor, CultureInfo.InvariantCulture), 0, all.Count);
                var start = Math.Max(0, end - PageSize);
                return new PagedResult<BotChatMessage>
                {
                    Items = all.Skip(start).Take(end - start).Select(Copy).ToList(),
                    NextCursor = start > 0 ? start.ToString(CultureInfo.InvariantCulture) : null,
                };
            }
        }, ct);

    public Task<BotChatMessage> SendMessageAsync(string dxbotsIc, string text, CancellationToken ct = default) => store.Reply(() =>
    {
        var bot = Bot(dxbotsIc);
        text = text.Trim();
        if (text.Length == 0) throw new ApiException("消息不能为空", 400);
        if (text.Length > BotProfileRules.MaxMessage) throw new ApiException($"消息最多 {BotProfileRules.MaxMessage} 字", 400);
        if (bot.IsSuspended) throw new ApiException("bot 已暂停，恢复运行后才能收到消息", 409);
        var m = Add(dxbotsIc, true, text);
        _ = ReplyLaterAsync(bot, text);
        return Copy(m);
    }, ct);

    private BotChatMessage Add(string ic, bool fromMe, string text)
    {
        lock (_lock)
        {
            if (!store.BotMessages.TryGetValue(ic, out var list)) store.BotMessages[ic] = list = new();
            var m = new BotChatMessage
            {
                Id = $"bm_mock{Interlocked.Increment(ref _seq)}", DxbotsIc = ic, FromMe = fromMe, Text = text,
                CreatedAt = DateTimeOffset.Now.ToString("o"),
            };
            list.Add(m);
            return m;
        }
    }

    private static readonly string[] Canned =
    [
        "好问题！我先记下来，整理好后在这里回复你。",
        "收到，我会在下一次汇总里处理。",
        "这个我还在学习中，接上后端后由你的程序来回答。",
    ];

    private async Task ReplyLaterAsync(BotInfo bot, string text)
    {
        await Task.Delay(Math.Max(0, replyMs)).ConfigureAwait(false);
        var reply = text.Contains('?') || text.Contains('？')
            ? Canned[Interlocked.Increment(ref _seq) % Canned.Length]
            : $"收到：「{(text.Length > 40 ? text[..40] + "…" : text)}」";
        var m = Add(bot.DxbotsIc, false, reply);
        MessageReceived?.Invoke(this, Copy(m));
    }
}
