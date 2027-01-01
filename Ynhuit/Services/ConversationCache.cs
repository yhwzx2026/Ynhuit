// 会话列表本地缓存：收件箱「消息」Tab 的旧 1v1 会话不能只靠服务端一次返回。
// 背景：POST /v1/conversation/list 没有分页参数，服务端只给当前窗口的行（total 比
// 实际行数多就是截断了）；以前没有本地缓存，服务端某次没给全，旧会话就从列表里无声
// 消失——这就是 2026-12-07 用户报的“之前的私聊会话不显示”。Murexide 同样是本地
// 缓存（Room）+ 服务端同步，断网失败时直接显示缓存。
// 做法：服务端每次成功返回后按 chat_id 合并进缓存（服务端行覆盖旧值，服务端没给的
// 旧行保留下来）；服务端调用失败时读缓存顶上，不抛错；换账号时缓存文件里的 account
// 对不上就丢弃，不串号。文件损坏直接丢弃用空值。上限 200 条，按最后消息时间淘汰最旧的。
// 手写 JSON，裁剪安全；截图工具把 UserSettings.PersistEnabled 关掉时只记内存、不读写磁盘。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Ynhuit.Models;

namespace Ynhuit.Services;

public static class ConversationCache
{
    private const int MaxEntries = 200;

    private static readonly Dictionary<string, UserConversation> _memory = new(StringComparer.Ordinal);

    // 本地已读水位：chat_id → 已读到的最后一条消息时间（Unix ms）。进会话清未读时记下，
    // 服务端 dismiss-notification 之后 conversation/list 若仍回旧 unread_message（最终一致/
    // 缓存旧行），只要会话最后消息时间不晚于水位就压成 0，不让红点刷回来；水位之后真有
    // 新消息（最后消息时间变新）则未读照常显示。随会话缓存一起落盘，重启不回弹。
    private static readonly Dictionary<string, long> _readMarks = new(StringComparer.Ordinal);
    private static string? _account;
    private static bool _loaded;

    // 收件箱 Activate() 会让通知 Tab 和消息 Tab 同时调 ListConversationsAsync，两边同时 Merge 同一个
    // 静态 Dictionary——Dictionary 并发读写会抛错甚至损坏内部结构。所有入口都走这把锁。
    private static readonly object _gate = new();

    /// <summary>读缓存（这个账号的）；没缓存或换了账号返回空列表。</summary>
    public static List<UserConversation> Load(string? userId)
    {
        lock (_gate)
        {
            EnsureLoaded(userId);
            foreach (var c in _memory.Values) ApplyReadMark(c);
            return _memory.Values.ToList();
        }
    }

    /// <summary>
    /// 服务端行合并进缓存：按 chat_id 覆盖（服务端最新值赢），服务端这次没给的旧行保留
    /// （就是被截断漏掉的旧会话），写盘后返回合并后的全量。失败时不调这里（调用方读缓存顶上）。
    /// </summary>
    public static List<UserConversation> Merge(string? userId, List<UserConversation> serverRows)
    {
        lock (_gate)
        {
            EnsureLoaded(userId);
            var serverIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in serverRows)
            {
                if (c.ChatId.Length == 0) continue;
                serverIds.Add(c.ChatId);
                _memory[c.ChatId] = c;
            }
            // 服务端没给的旧行保留（就是被截断漏掉的旧会话）。删会话没有对应入口
            // （/v1/conversation/remove 参数未探，Ynhuit 里没有删会话 UI），
            // 僵尸行的代价比丢旧会话小，所以这里不因为服务端没给就删。
            while (_memory.Count > MaxEntries)
            {
                var victim = _memory.Values.OrderBy(c => c.CreatedAt, StringComparer.Ordinal).FirstOrDefault();
                if (victim is null) break;
                _memory.Remove(victim.ChatId);
            }
            foreach (var c in _memory.Values) ApplyReadMark(c);
            SaveDisk();
            return _memory.Values.ToList();
        }
    }

    /// <summary>记已读水位（进会话/实时收到并已读时调）：乐观清掉缓存行未读并落盘。
    /// readUpToMs 为已读到的最后一条消息时间；&lt;=0 时用缓存行最后消息时间，再没有用现在。</summary>
    public static void MarkRead(string? userId, string chatId, long readUpToMs)
    {
        if (chatId.Length == 0) return;
        lock (_gate)
        {
            EnsureLoaded(userId);
            var mark = readUpToMs;
            if (mark <= 0 && _memory.TryGetValue(chatId, out var row)) mark = CreatedMs(row);
            if (mark <= 0) mark = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (!_readMarks.TryGetValue(chatId, out var old) || mark > old) _readMarks[chatId] = mark;
            if (_memory.TryGetValue(chatId, out var c)) ApplyReadMark(c);
            SaveDisk();
        }
    }

    private static long CreatedMs(UserConversation c) =>
        DateTimeOffset.TryParse(c.CreatedAt, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
            ? t.ToUnixTimeMilliseconds() : 0;

    private static void ApplyReadMark(UserConversation c)
    {
        if (!_readMarks.TryGetValue(c.ChatId, out var mark) || mark <= 0) return;
        var last = CreatedMs(c);
        // 最后消息不晚于水位 = 已读范围内没有新消息：服务端/缓存的旧未读一律压掉。
        if (last > 0 && last <= mark) { c.UnreadCount = 0; c.HasMention = false; }
    }

    /// <summary>只给测试/截图场景用：往内存里塞几条旧会话（不写盘）。</summary>
    public static void SeedForTest(IEnumerable<UserConversation> rows)
    {
        lock (_gate)
        {
            foreach (var c in rows)
                if (c.ChatId.Length > 0) _memory[c.ChatId] = c;
        }
    }

    private static string? DefaultPath()
    {
        try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "conversations.json"); }
        catch { return null; }
    }

    private static void EnsureLoaded(string? userId)
    {
        if (_loaded && string.Equals(_account, userId, StringComparison.Ordinal)) return;
        _loaded = true;
        _account = userId;
        _memory.Clear();
        _readMarks.Clear();
        if (!UserSettings.PersistEnabled) return;
        var path = DefaultPath();
        if (path is null || !File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            // 文件是上一个账号的：丢弃，不串号。
            if (root.TryGetProperty("account", out var acc) && acc.ValueKind == JsonValueKind.String
                && !string.Equals(acc.GetString(), userId, StringComparison.Ordinal)) return;
            if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return;
            foreach (var el in items.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                string S(string k) => el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                long L(string k) => el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
                var id = S("chatId");
                if (id.Length == 0) continue;
                var av = S("avatarUrl");
                _memory[id] = new UserConversation
                {
                    ChatId = id,
                    ChatType = (int)L("chatType"),
                    Name = S("name"),
                    AvatarUrl = av.Length > 0 ? av : null,
                    Preview = S("preview"),
                    CreatedAt = S("createdAt"),
                    UnreadCount = (int)L("unread"),
                    HasMention = L("mention") != 0,
                    DoNotDisturb = L("dnd") != 0,
                };
            }
            if (root.TryGetProperty("readMarks", out var marks) && marks.ValueKind == JsonValueKind.Object)
                foreach (var prop in marks.EnumerateObject())
                    if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.GetInt64() > 0)
                        _readMarks[prop.Name] = prop.Value.GetInt64();
        }
        catch { _memory.Clear(); _readMarks.Clear(); /* 文件损坏：用空值 */ }
    }

    private static void SaveDisk()
    {
        if (!UserSettings.PersistEnabled) return;
        var path = DefaultPath();
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var fs = File.Create(path);
            using var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });
            w.WriteStartObject();
            w.WriteString("account", _account ?? "");
            w.WriteStartArray("items");
            foreach (var c in _memory.Values.OrderByDescending(c => c.CreatedAt, StringComparer.Ordinal))
            {
                w.WriteStartObject();
                w.WriteString("chatId", c.ChatId);
                w.WriteNumber("chatType", c.ChatType);
                w.WriteString("name", c.Name);
                w.WriteString("avatarUrl", c.AvatarUrl ?? "");
                w.WriteString("preview", c.Preview);
                w.WriteString("createdAt", c.CreatedAt);
                w.WriteNumber("unread", c.UnreadCount);
                w.WriteNumber("mention", c.HasMention ? 1 : 0);
                w.WriteNumber("dnd", c.DoNotDisturb ? 1 : 0);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartObject("readMarks");
            foreach (var (id, mark) in _readMarks) w.WriteNumber(id, mark);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        catch { /* 写盘失败不影响列表显示 */ }
    }
}
