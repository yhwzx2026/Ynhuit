using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Ynhuit.Services;

public sealed class HistoryEntry
{
    public string PostId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Board { get; set; } = "";
    public string Author { get; set; } = "";
    public string? ImageUrl { get; set; }
    public DateTimeOffset ViewedAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>本地浏览历史：进帖子详情记录，history.json 持久化，最近 200 条，去重置顶，支持批量删除。</summary>
public static class HistoryStore
{
    private static readonly object Gate = new();
    private const int Max = 200;
    private static string Path_()
    {
        try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "history.json"); }
        catch { return ""; }
    }

    public static List<HistoryEntry> LoadAll()
    {
        lock (Gate) return LoadLocked().OrderByDescending(e => e.ViewedAt).ToList();
    }

    public static void Record(HistoryEntry entry)
    {
        if (string.IsNullOrEmpty(entry.PostId)) return;
        lock (Gate)
        {
            var list = LoadLocked();
            list.RemoveAll(e => e.PostId == entry.PostId);
            entry.ViewedAt = DateTimeOffset.Now;
            list.Add(entry);
            SaveLocked(list.OrderByDescending(e => e.ViewedAt).Take(Max).ToList());
        }
    }

    public static void DeleteMany(IEnumerable<string> postIds)
    {
        var ids = new HashSet<string>(postIds);
        lock (Gate)
        {
            var list = LoadLocked();
            list.RemoveAll(e => ids.Contains(e.PostId));
            SaveLocked(list);
        }
    }

    private static List<HistoryEntry> LoadLocked()
    {
        try
        {
            var path = Path_();
            if (path.Length > 0 && File.Exists(path))
                return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(path)) ?? new();
        }
        catch { }
        return new();
    }

    private static void SaveLocked(List<HistoryEntry> list)
    {
        try
        {
            var path = Path_();
            if (path.Length == 0) return;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(list));
        }
        catch { }
    }
}
