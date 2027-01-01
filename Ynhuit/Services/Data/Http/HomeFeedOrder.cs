// 主页推荐信息流的 fresh 加载重排：云湖推荐接口按分数排，分数变得慢，每次冷启动 / 刷新推来的顺序都一样，
// 刷新看起来像假的。服务端排序不动，我们这边在 fresh 加载时重排一次：
// 置顶帖（isSticky）保持最前面、原相对顺序；少量新帖（24 小时内、最多 3 条）按时间排在其次；
// 其余按随机洗牌。只在 fresh 加载（cursor 为空）时跑；同一轮往下翻、加载更多不重洗，顺序保持稳定。
// 打乱用 Random.Shared：每次调用种子都不同，两次 fresh 加载前面顺序必然不同；探针可传固定 Random 做确定性断言。
using System;
using System.Collections.Generic;
using System.Linq;
using Ynhuit.Models;

namespace Ynhuit.Services.Data.Http;

public static class HomeFeedOrder
{
    /// <summary>多新算“新帖”：发帖时间在过去 24 小时内（+5 分钟容差，防服务端 / 本地时钟偏差）。</summary>
    public static readonly TimeSpan FreshWindow = TimeSpan.FromHours(24);
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);
    /// <summary>一次 fresh 加载最多翻几条新帖到前面。</summary>
    public const int MaxFresh = 3;
    /// <summary>页内新帖少于这个数时，用 post-list typ=4（最新）补取一次。</summary>
    public const int MinFreshBeforeSupplement = 2;

    public static bool IsFresh(PostDto p, DateTimeOffset now) =>
        p.CreatedAt is { } t && t >= now - FreshWindow && t <= now + FutureTolerance;

    /// <summary>页内新帖条数（供补取判断用）。</summary>
    public static int CountFresh(IReadOnlyList<PostDto> items, DateTimeOffset now)
    {
        var n = 0;
        foreach (var p in items) if (IsFresh(p, now)) n++;
        return n;
    }

    /// <summary>
    /// fresh 加载重排：置顶（原顺序）+ 新帖（最多 3 条、按时间倒序）+ 其余洗牌。
    /// 不改输入列表，返回新列表；输入为空直接返回空列表。
    /// </summary>
    /// <summary>云湖全局置顶帖 id（首页首位）。</summary>
    public const string GlobalPinnedPostId = "1074";

    public static List<PostDto> Reorder(List<PostDto> items, DateTimeOffset now, Random? rng = null, bool pinGlobal = true)
    {
        if (items.Count == 0) return new List<PostDto>();
        rng ??= Random.Shared;
        // 关掉「首页显示云湖全局置顶帖」：1074 不固定占位，进普通池按新帖/随机逻辑任意位置或不出现
        bool Pinned(PostDto p) => p.IsStickied && (pinGlobal || p.Id != GlobalPinnedPostId);
        var stickied = items.Where(Pinned).ToList();
        var rest = items.Where(p => !Pinned(p)).ToList();
        var fresh = rest.Where(p => IsFresh(p, now)).OrderByDescending(p => p.CreatedAt).Take(MaxFresh).ToList();
        var freshIds = new HashSet<string>(fresh.Select(p => p.Id));
        var remaining = rest.Where(p => !freshIds.Contains(p.Id)).ToList();
        // Fisher–Yates 洗牌
        for (var i = remaining.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (remaining[i], remaining[j]) = (remaining[j], remaining[i]);
        }
        var result = new List<PostDto>(items.Count);
        result.AddRange(stickied);
        result.AddRange(fresh);
        result.AddRange(remaining);
        return result;
    }
}
