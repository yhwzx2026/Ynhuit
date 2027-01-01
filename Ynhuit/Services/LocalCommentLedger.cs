using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ynhuit.Services;

/// <summary>
/// 本地评论账本（2026-12-17 用户拍板）：云湖没有按用户查评论的接口，自己主页「评论」Tab
/// 改读本机账本——在 Ynhuit 内成功发出的评论记一条（帖子/内容/时间），点进原帖。
/// 只存本设备（LocalApplicationData/Ynhuit/local-comments.json），换设备/清数据即没，
/// 页面文案明示。按账户 id 过滤，上限 500 条新→旧。手写 JSON，裁剪安全。
/// </summary>
public static class LocalCommentLedger
{
    public sealed record Entry(string AccountId, string PostId, string PostTitle,
        string Community, string Body, long TimeUnix, string CommentId);

    private static readonly object Gate = new();

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Ynhuit", "local-comments.json");

    public static void Record(Entry entry)
    {
        lock (Gate)
        {
            try
            {
                var all = LoadAll();
                all.Insert(0, entry);
                if (all.Count > 500) all.RemoveRange(500, all.Count - 500);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var arr = new JsonArray(all.Select(e => (JsonNode)new JsonObject
                {
                    ["a"] = e.AccountId, ["p"] = e.PostId, ["t"] = e.PostTitle,
                    ["c"] = e.Community, ["b"] = e.Body, ["ts"] = e.TimeUnix, ["id"] = e.CommentId,
                }).ToArray());
                File.WriteAllText(FilePath, arr.ToJsonString());
            }
            catch { /* 账本写失败不挡发评论 */ }
        }
    }

    public static List<Entry> ForAccount(string accountId)
    {
        lock (Gate)
        {
            try { return LoadAll().Where(e => e.AccountId == accountId).ToList(); }
            catch { return new(); }
        }
    }

    private static List<Entry> LoadAll()
    {
        if (!File.Exists(FilePath)) return new();
        var arr = JsonNode.Parse(File.ReadAllText(FilePath)) as JsonArray;
        if (arr is null) return new();
        return arr.OfType<JsonObject>().Select(o => new Entry(
            o["a"]?.GetValue<string>() ?? "", o["p"]?.GetValue<string>() ?? "",
            o["t"]?.GetValue<string>() ?? "", o["c"]?.GetValue<string>() ?? "",
            o["b"]?.GetValue<string>() ?? "", o["ts"]?.GetValue<long>() ?? 0,
            o["id"]?.GetValue<string>() ?? "")).ToList();
    }
}
