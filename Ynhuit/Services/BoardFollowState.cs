using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Ynhuit.Models;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.Services;

/// <summary>
/// 板块关注态的单一可信缓存（2026-12-31 修「已订阅仍显白色订阅」）。
///
/// 根因：帖子响应里没有板块关注字段，<c>PostDto.IsSubscribed</c> 从不被列表填充，
/// 默认 false 被当成「未订阅」直接显示；详情页靠进页拉 ba/info 的 isFollowed 纠正，
/// 但信息流卡片没有这条回填，广播也没有卡片在听。
///
/// 来源（只认真实接口，不拿列表里的 isFollowed 猜——ba 列表该字段口径未实测）：
/// 1) 关注列表 GetMyCommunitiesAsync（云湖 typ=1 following-ba-list）：在列=已关注；
///    列表不满 100 条时不在列=未关注，满 100 条时不在列只能算未知（可能被截断）；
/// 2) ba/info 的 isFollowed（GetCommunity/GetCommunityById、QueueBaResolve 补拉）；
/// 3) CommunityFollowChangedMessage 广播（详情/社区页/卡片乐观切换 + 失败回滚）。
/// 未知时卡片触发一次共享的关注列表拉取回填（全信息流只发一请求），
/// 仍未知（关注超 100）再按板块 ba/info 去重补拉。
/// </summary>
public static class BoardFollowState
{
    private static readonly object Gate = new();
    private static readonly Dictionary<long, bool> ById = new();
    private static readonly Dictionary<string, bool> ByName = new(StringComparer.OrdinalIgnoreCase);
    private static bool _followingComplete;          // 关注列表已完整拉到（<100 条）
    private static Task? _followingTask;
    private static DateTimeOffset _followingFailedAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _followingLoadedAt = DateTimeOffset.MinValue;
    private static readonly Dictionary<string, Task<bool?>> PerBoardTasks = new();
    private static readonly object MessengerToken = new();
    private static bool _messengerHooked;

    private static void HookMessenger()
    {
        lock (Gate)
        {
            if (_messengerHooked) return;
            _messengerHooked = true;
        }
        WeakReferenceMessenger.Default.Register<CommunityFollowChangedMessage>(
            MessengerToken, (_, m) => Note(null, m.Community, m.Subscribed));
    }

    /// <summary>已知关注态；null = 还不知道（不能当未订阅显示结论，调用方应 ResolveAsync 回填）。</summary>
    public static bool? TryGet(long? baId, string? name)
    {
        HookMessenger();
        lock (Gate)
        {
            if (baId is > 0 && ById.TryGetValue(baId.Value, out var byId)) return byId;
            if (!string.IsNullOrEmpty(name) && ByName.TryGetValue(name, out var byName)) return byName;
            if (_followingComplete) return false;   // 完整关注列表里没有 = 未关注
            return null;
        }
    }

    /// <returns>状态新学到或发生变化时 true（调用方据此广播给已显示的卡片/详情）。</returns>
    public static bool Note(long? baId, string? name, bool subscribed)
    {
        HookMessenger();
        lock (Gate)
        {
            var changed = false;
            if (baId is > 0 && (!ById.TryGetValue(baId.Value, out var oldId) || oldId != subscribed))
            { ById[baId.Value] = subscribed; changed = true; }
            if (!string.IsNullOrEmpty(name) && (!ByName.TryGetValue(name, out var oldName) || oldName != subscribed))
            { ByName[name] = subscribed; changed = true; }
            return changed;
        }
    }

    /// <summary>关注列表回填：在列的记已关注并广播（已显示的卡片立刻纠正白色「订阅」）；
    /// 不满 100 条视为完整列表，之后 TryGet 对不在列的板块直接回未关注。</summary>
    public static void NoteFollowingList(IReadOnlyList<CommunityInfo> list)
    {
        var newly = new List<string>();
        foreach (var c in list)
        {
            long? id = long.TryParse(c.Id, out var parsed) && parsed > 0 ? parsed : null;
            if (Note(id, c.Name, true) && c.Name.Length > 0) newly.Add(c.Name);
        }
        lock (Gate) { if (list.Count < 100) _followingComplete = true; }
        foreach (var name in newly) Broadcast(name, true);
    }

    /// <summary>广播关注态变化：回填常发生在 ConfigureAwait(false) 的后台续体上，
    /// 监听方（卡片/详情）改绑定属性必须回 UI 线程。</summary>
    public static void Broadcast(string name, bool subscribed)
    {
        var msg = new CommunityFollowChangedMessage(name, subscribed);
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            WeakReferenceMessenger.Default.Send(msg);
        else
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => WeakReferenceMessenger.Default.Send(msg));
    }

    /// <summary>换账户/登出：旧账户的关注态不能带到新账户。</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            ById.Clear();
            ByName.Clear();
            _followingComplete = false;
            _followingTask = null;
            _followingFailedAt = DateTimeOffset.MinValue;
            _followingLoadedAt = DateTimeOffset.MinValue;
            PerBoardTasks.Clear();
        }
    }

    /// <summary>
    /// 解析一个板块的真实关注态：缓存 → 共享关注列表（一请求全信息流共用）→
    /// 仍未知时 ba/info 单查（同板块去重）。失败回 null（保留未知，不误报未订阅），
    /// 关注列表失败负缓存 1 分钟，避免每张卡重试。
    /// </summary>
    public static async Task<bool?> ResolveAsync(AppServices app, long? baId, string? name)
    {
        if (TryGet(baId, name) is { } known) return known;
        await EnsureFollowingListAsync(app).ConfigureAwait(false);
        if (TryGet(baId, name) is { } afterList) return afterList;
        if (baId is not > 0 && string.IsNullOrEmpty(name)) return null;

        var key = baId is > 0 ? "id:" + baId.Value : "name:" + name;
        Task<bool?> task;
        lock (Gate)
        {
            if (!PerBoardTasks.TryGetValue(key, out task!))
            {
                task = ResolveOneAsync(app, baId, name);
                PerBoardTasks[key] = task;
            }
        }
        try { return await task.ConfigureAwait(false); }
        finally
        {
            lock (Gate)
            {
                if (PerBoardTasks.TryGetValue(key, out var cur) && ReferenceEquals(cur, task))
                    PerBoardTasks.Remove(key);
            }
        }
    }

    private static async Task<bool?> ResolveOneAsync(AppServices app, long? baId, string? name)
    {
        try
        {
            var info = baId is > 0
                ? await app.Data.Communities.GetCommunityByIdAsync(baId.Value.ToString()).ConfigureAwait(false)
                : await app.Data.Communities.GetCommunityAsync(name!).ConfigureAwait(false);
            long? id = long.TryParse(info.Id, out var parsed) && parsed > 0 ? parsed : baId;
            if (Note(id, info.Name, info.IsSubscribed))
                Broadcast(info.Name, info.IsSubscribed);
            return info.IsSubscribed;
        }
        catch { return null; }
    }

    private static async Task EnsureFollowingListAsync(AppServices app)
    {
        Task task;
        lock (Gate)
        {
            if (_followingComplete) return;
            // 列表满 100 条（不完整）也别每张卡重拉：5 分钟内只拉一次，未知板块走 ba/info 单查
            if (DateTimeOffset.UtcNow - _followingLoadedAt < TimeSpan.FromMinutes(5)) return;
            if (_followingTask is { IsCompleted: false }) task = _followingTask;
            else if (DateTimeOffset.UtcNow - _followingFailedAt < TimeSpan.FromMinutes(1)) return;
            else
            {
                task = LoadFollowingListAsync(app);
                _followingTask = task;
            }
        }
        try { await task.ConfigureAwait(false); } catch { /* Load 内部已吞 */ }
    }

    private static async Task LoadFollowingListAsync(AppServices app)
    {
        try
        {
            var list = await app.Data.Communities.GetMyCommunitiesAsync().ConfigureAwait(false);
            lock (Gate) _followingLoadedAt = DateTimeOffset.UtcNow;
            NoteFollowingList(list);
        }
        catch
        {
            lock (Gate) _followingFailedAt = DateTimeOffset.UtcNow;
        }
    }
}
