// 滚动位置仓库：信息流 / 评论列表离开时的位置，内存 + 落盘（LocalApplicationData/Duxiva/scroll.json，
// 与 settings.json 同目录；手写 JSON，裁剪安全）。
// 背景：View 每次导航都会重建（ViewLocator.Build 每次 new View），滚动偏移只活在视觉树的 ScrollViewer 里，
// 返回 / 切 Tab 必然归零。这里按 key（"home" / "feed:popular" / "community:v/xx" / "post:<id>"）记一份，
// 每个位置同时记数字偏移和首个可见条目的锚点（id + 相对视口位置），锚点恢复能顶住图片懒加载带来的高度漂移。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Duxiva.Services;

/// <summary>一个滚动位置：数字偏移 + 首个可见条目的锚点（找不到锚点时回落到数字偏移）。</summary>
public sealed record ScrollPosition(double Offset, string? AnchorId, double AnchorRel);

/// <summary>
/// 滚动位置仓库（静态，进程内共享）。写盘节流（两次写盘至少隔 1 秒），离开页面时由
/// <see cref="Controls.ScrollMemory"/> 调 <see cref="Flush"/> 立即落盘；文件损坏直接丢弃用空值。
/// 截图工具把 <see cref="UserSettings.PersistEnabled"/> 关掉时只记内存、不读写磁盘。
/// </summary>
public static class ScrollPositionStore
{
    private const int MaxEntries = 32;

    private static readonly Dictionary<string, ScrollPosition> _memory = new();
    private static bool _loaded;
    private static DateTime _lastDiskWrite = DateTime.MinValue;

    public static ScrollPosition? Get(string key)
    {
        EnsureLoaded();
        return _memory.TryGetValue(key, out var v) ? v : null;
    }

    public static void Save(string key, double offset, string? anchorId, double anchorRel)
    {
        EnsureLoaded();
        if (double.IsNaN(offset) || double.IsInfinity(offset)) return;
        _memory[key] = new ScrollPosition(Math.Max(0, offset), anchorId, anchorRel);
        while (_memory.Count > MaxEntries)
        {
            // 保留首页，其余按插入顺序淘汰最旧的
            var victim = _memory.Keys.FirstOrDefault(k => k != "home");
            if (victim is null) break;
            _memory.Remove(victim);
        }
        SaveDiskThrottled();
    }

    public static void Clear(string key)
    {
        EnsureLoaded();
        if (_memory.Remove(key)) SaveDiskThrottled();
    }

    /// <summary>立即写盘（离开页面时调；滚动中只走节流写盘）。</summary>
    public static void Flush() => SaveDisk();

    private static string? DefaultPath()
    {
        try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Duxiva", "scroll.json"); }
        catch { return null; }
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        if (!UserSettings.PersistEnabled) return;
        var path = DefaultPath();
        if (path is null || !File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object) continue;
                var o = p.Value;
                var offset = o.TryGetProperty("offset", out var off) && off.ValueKind == JsonValueKind.Number ? off.GetDouble() : 0;
                var anchorId = o.TryGetProperty("anchorId", out var aid) && aid.ValueKind == JsonValueKind.String ? aid.GetString() : null;
                var anchorRel = o.TryGetProperty("anchorRel", out var ar) && ar.ValueKind == JsonValueKind.Number ? ar.GetDouble() : 0;
                if (offset > 0) _memory[p.Name] = new ScrollPosition(offset, anchorId, anchorRel);
            }
        }
        catch { /* 文件损坏：用空值 */ }
    }

    private static void SaveDiskThrottled()
    {
        if ((DateTime.UtcNow - _lastDiskWrite).TotalSeconds < 1) return;
        SaveDisk();
    }

    private static void SaveDisk()
    {
        if (!UserSettings.PersistEnabled) return;
        var path = DefaultPath();
        if (path is null) return;
        try
        {
            _lastDiskWrite = DateTime.UtcNow;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var fs = File.Create(path);
            using var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });
            w.WriteStartObject();
            foreach (var (k, v) in _memory)
            {
                w.WriteStartObject(k);
                w.WriteNumber("offset", v.Offset);
                if (v.AnchorId is { Length: > 0 }) w.WriteString("anchorId", v.AnchorId);
                w.WriteNumber("anchorRel", v.AnchorRel);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        catch { /* 写盘失败只影响下次启动 */ }
    }
}
