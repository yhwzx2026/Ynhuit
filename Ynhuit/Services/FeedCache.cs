// 首页信息流磁盘缓存：冷启动先显示上次存的 20 条，再后台刷新替换。
// 背景：云湖 TTFB 中位约 2.2s，首页串行要等 2 个 TTFB，冷启动一直是空列表 + 骨架屏等网络；
// 信息流没有任何磁盘缓存（图片有）。做法：首轮拉取成功后把原始 recommend 响应 JSON 存盘，
// 下次冷启动先按同一映射读出来显示，后台静默刷新替换。存的是原始响应不是 PostDto，
// 映射时分区名按当时的分区缓存解析（冷启动时分区缓存还没热，落盘板块缓存先命中，未命中的留空补拉回填，不显示假名）。
// 文件损坏直接丢弃用空值；换账号时文件里的 account 对不上就丢弃，不串号；
// 超过 1 小时的缓存由调用方标“旧内容”（这里只给 SavedAt，不自己判断）。
// 手写 JSON，裁剪安全；截图工具把 UserSettings.PersistEnabled 关掉时只记内存、不读写磁盘。
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ynhuit.Services;

public static class FeedCache
{
    private static JsonObject? _memory;
    private static DateTimeOffset _memorySavedAt;
    private static string? _account;
    private static bool _loaded;

    /// <summary>读缓存（这个账号的）；没缓存或换了账号返回 false。</summary>
    public static bool TryLoad(string? userId, out JsonObject response, out DateTimeOffset savedAt)
    {
        EnsureLoaded(userId);
        response = _memory!;
        savedAt = _memorySavedAt;
        return _memory is not null;
    }

    /// <summary>首轮拉取成功后存盘（只存第一页的原始响应）。失败不抛（写盘失败不影响列表显示）。</summary>
    public static void Save(string? userId, JsonObject response)
    {
        _loaded = true;
        // 身份还没恢复出来时别把已知账号覆盖成空/"0"，否则下次冷启动校验必对不上。
        if (!string.IsNullOrWhiteSpace(userId) && userId != "0") _account = userId;
        _memory = response;
        _memorySavedAt = DateTimeOffset.UtcNow;
        SaveDisk();
    }

    /// <summary>只给测试/截图场景用：往内存里塞一份缓存响应（不写盘）。savedAt 不传就是现在。</summary>
    public static void SeedForTest(string? userId, JsonObject response, DateTimeOffset? savedAt = null)
    {
        _loaded = true;
        _account = userId;
        _memory = response;
        _memorySavedAt = savedAt ?? DateTimeOffset.UtcNow;
    }

    private static string? DefaultPath()
    {
        try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "home-feed.json"); }
        catch { return null; }
    }

    private static void EnsureLoaded(string? userId)
    {
        if (_loaded && string.Equals(_account, userId, StringComparison.Ordinal)) return;
        _loaded = true;
        _account = userId;
        _memory = null;
        _memorySavedAt = DateTimeOffset.MinValue;
        if (!UserSettings.PersistEnabled) return;
        var path = DefaultPath();
        if (path is null || !File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            // 文件是上一个账号的：丢弃，不串号。当前身份未知（空/"0"）时不误杀——
            // 身份恢复已在 YunhuAuthService 同步，这里只是兜底，免得接口抖动时无缓存可用。
            if (!string.IsNullOrWhiteSpace(userId) && userId != "0"
                && root.TryGetProperty("account", out var acc) && acc.ValueKind == JsonValueKind.String
                && acc.GetString() is { Length: > 0 } savedAccount && savedAccount != "0"
                && !string.Equals(savedAccount, userId, StringComparison.Ordinal)) return;
            if (!root.TryGetProperty("response", out var resp) || resp.ValueKind != JsonValueKind.Object) return;
            var parsed = JsonNode.Parse(resp.GetRawText()) as JsonObject;
            if (parsed is null) return;
            _memory = parsed;
            _memorySavedAt = root.TryGetProperty("savedAt", out var ts) && ts.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(ts.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var at)
                ? at : DateTimeOffset.MinValue;   // 时间戳读不出来：按最旧算，调用方标“旧内容”
        }
        catch { _memory = null; _memorySavedAt = DateTimeOffset.MinValue; /* 文件损坏：用空值 */ }
    }

    private static void SaveDisk()
    {
        if (!UserSettings.PersistEnabled) return;
        var path = DefaultPath();
        if (path is null || _memory is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var fs = File.Create(path);
            using var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });
            w.WriteStartObject();
            w.WriteString("account", _account ?? "");
            w.WriteString("savedAt", _memorySavedAt.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
            w.WritePropertyName("response");
            _memory.WriteTo(w);
            w.WriteEndObject();
        }
        catch { /* 写盘失败不影响列表显示 */ }
    }
}
