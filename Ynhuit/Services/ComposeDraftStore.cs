using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Ynhuit.Services;

/// <summary>一份发帖草稿（本地真保存：标题/正文/板块/Markdown 模式/标识/图片媒体）。</summary>
public sealed class ComposeDraft
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string? Community { get; set; }
    public string? Title { get; set; }
    public string? Body { get; set; }
    public bool IsMarkdown { get; set; }
    public string? FlairSyntax { get; set; }
    public List<DraftMedia> Media { get; set; } = new();
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public bool HasContent => !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Body) || Media.Count > 0;
}

public sealed class DraftMedia
{
    public string Name { get; set; } = "";
    public string? MediaId { get; set; }
}

/// <summary>草稿箱：LocalApplicationData/Ynhuit/drafts.json 多份草稿，自动保存 upsert、列表真计数、删除、发布清。
/// 旧单份 ComposeDraft 首次读取时迁移成一份，不丢。</summary>
public static class ComposeDraftStore
{
    private static readonly object Gate = new();
    private static string Path_()
    {
        try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "drafts.json"); }
        catch { return ""; }
    }

    public static List<ComposeDraft> LoadAll()
    {
        lock (Gate)
        {
            var list = new List<ComposeDraft>();
            try
            {
                var path = Path_();
                if (path.Length > 0 && File.Exists(path))
                    list = JsonSerializer.Deserialize<List<ComposeDraft>>(File.ReadAllText(path)) ?? new();
            }
            catch { list = new(); }
            // 旧单份草稿迁移
            var legacy = UserSettings.Current.ComposeDraft;
            if (!string.IsNullOrEmpty(legacy))
            {
                var parts = legacy.Split('\u001F');
                if (parts.Length >= 5)
                    list.Add(new ComposeDraft
                    {
                        Community = parts[0].Length > 0 ? parts[0] : null,
                        Title = parts[1].Length > 0 ? parts[1] : null,
                        Body = parts[2].Length > 0 ? parts[2] : null,
                        IsMarkdown = parts[3] == "1",
                        FlairSyntax = parts[4],
                    });
                UserSettings.Current.ComposeDraft = "";
                SaveAllLocked(list);
            }
            return list.Where(d => d.HasContent).OrderByDescending(d => d.UpdatedAt).ToList();
        }
    }

    public static int Count => LoadAll().Count;

    public static ComposeDraft? Get(string id) => LoadAll().FirstOrDefault(d => d.Id == id);

    public static void Upsert(ComposeDraft draft)
    {
        lock (Gate)
        {
            var list = LoadAllLocked();
            list.RemoveAll(d => d.Id == draft.Id);
            if (draft.HasContent) { draft.UpdatedAt = DateTimeOffset.Now; list.Add(draft); }
            SaveAllLocked(list);
        }
    }

    public static void Delete(string id)
    {
        lock (Gate)
        {
            var list = LoadAllLocked();
            list.RemoveAll(d => d.Id == id);
            SaveAllLocked(list);
        }
    }

    private static List<ComposeDraft> LoadAllLocked()
    {
        // 调用方已持 Gate；这里不能再调 LoadAll（会重复迁移检查但锁可重入，仍避免）
        try
        {
            var path = Path_();
            if (path.Length > 0 && File.Exists(path))
                return JsonSerializer.Deserialize<List<ComposeDraft>>(File.ReadAllText(path)) ?? new();
        }
        catch { }
        return new();
    }

    private static void SaveAllLocked(List<ComposeDraft> list)
    {
        try
        {
            var path = Path_();
            if (path.Length == 0) return;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(list));
        }
        catch { /* 草稿保存失败不抛，界面仍有内容 */ }
    }
}
