using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Duxiva.Models;

namespace Duxiva.Services.Data.Mock;

/// <summary>「我的 Bots」假数据：规则与后端一致（用户名唯一、每人最多 5 个、每个 bot 最多 5 个有效 token）。</summary>
public sealed class MockOwnedBotService(MockStore store) : IBotService
{
    private const string Base32 = "abcdefghijklmnopqrstuvwxyz234567";

    private static string NewIc()
    {
        var r = Random.Shared;
        return "db_" + new string(Enumerable.Range(0, 16).Select(_ => Base32[r.Next(32)]).ToArray());
    }

    private static BotInfo Copy(BotInfo b) => new()
    {
        DxbotsIc = b.DxbotsIc, Username = b.Username, DisplayName = b.DisplayName, Bio = b.Bio, AvatarUrl = b.AvatarUrl,
        Hrosto = b.Hrosto, Status = b.Status, CreatedAt = b.CreatedAt,
        BannerUrl = b.BannerUrl, Signature = b.Signature, CustomTitle = b.CustomTitle,
        Mood = b.Mood is null ? null : new BotMood { Emoji = b.Mood.Emoji, Text = b.Mood.Text, ExpiresAt = b.Mood.ExpiresAt },
        Limits = new BotLimits { RequestsPerMinute = b.Limits.RequestsPerMinute, MaxInflight = b.Limits.MaxInflight },
    };

    private BotInfo Find(string ic) =>
        store.Bots.FirstOrDefault(b => b.DxbotsIc == ic) ?? throw new ApiException("bot 不存在", 404);

    public Task<List<BotInfo>> GetMyBotsAsync(CancellationToken ct = default) =>
        store.Reply(() => store.Bots.Select(Copy).ToList(), ct);

    public Task<BotInfo> CreateBotAsync(CreateBotRequest r, CancellationToken ct = default) => store.Reply(() =>
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(r.Username, "^[A-Za-z0-9_-]{3,20}$"))
            throw new ApiException("用户名需为 3–20 位字母、数字、_ 或 -", 400);
        if (store.Bots.Count >= BotRules.MaxPerOwner) throw new ApiException($"每个账号最多 {BotRules.MaxPerOwner} 个 bot", 403);
        if (store.Bots.Any(b => string.Equals(b.Username, r.Username, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(store.Me.Name, r.Username, StringComparison.OrdinalIgnoreCase))
            throw new ApiException("用户名已被占用", 409);
        var b = new BotInfo
        {
            DxbotsIc = NewIc(), Username = r.Username, DisplayName = r.DisplayName, CreatedAt = "刚刚",
        };
        store.Bots.Add(b);
        return Copy(b);
    }, ct);

    public Task<BotInfo> GetBotAsync(string dxbotsIc, CancellationToken ct = default) =>
        store.Reply(() => Copy(Find(dxbotsIc)), ct);

    public Task<BotInfo> UpdateBotAsync(string dxbotsIc, UpdateBotRequest r, CancellationToken ct = default) => store.Reply(() =>
    {
        var b = Find(dxbotsIc);
        if (r.DisplayName is not null) b.DisplayName = r.DisplayName;
        if (r.Bio is not null) b.Bio = r.Bio;
        if (r.AvatarUrl is not null) b.AvatarUrl = r.AvatarUrl;
        return Copy(b);
    }, ct);

    public Task<BotInfo> SetBotStatusAsync(string dxbotsIc, string status, CancellationToken ct = default) => store.Reply(() =>
    {
        var b = Find(dxbotsIc);
        b.Status = status;
        return Copy(b);
    }, ct);

    public Task DeleteBotAsync(string dxbotsIc, CancellationToken ct = default) => store.Reply(() =>
    {
        store.Bots.Remove(Find(dxbotsIc));
        store.BotTokens.Remove(dxbotsIc);
        store.BotMessages.Remove(dxbotsIc);
        store.BotUnread.Remove(dxbotsIc);
    }, ct);

    private List<BotToken> Tokens(string ic)
    {
        Find(ic);
        if (!store.BotTokens.TryGetValue(ic, out var list)) store.BotTokens[ic] = list = new();
        return list;
    }

    public Task<List<BotToken>> GetTokensAsync(string dxbotsIc, CancellationToken ct = default) =>
        store.Reply(() => Tokens(dxbotsIc).Select(t => new BotToken
            { Id = t.Id, Name = t.Name, LastUsedAt = t.LastUsedAt, Revoked = t.Revoked, CreatedAt = t.CreatedAt }).ToList(), ct);

    public Task<NewBotToken> IssueTokenAsync(string dxbotsIc, string? name, CancellationToken ct = default) => store.Reply(() =>
    {
        var list = Tokens(dxbotsIc);
        if (list.Count(t => !t.Revoked) >= BotRules.MaxTokens) throw new ApiException($"最多 {BotRules.MaxTokens} 个有效 token，请先吊销一个", 403);
        var id = store.NextId("tok");
        list.Insert(0, new BotToken { Id = id, Name = name ?? "", CreatedAt = "刚刚" });
        var secret = Convert.ToBase64String(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray())
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new NewBotToken { Id = id, Name = name ?? "", Token = BotRules.TokenPrefix + secret, DxbotsIc = dxbotsIc, CreatedAt = "刚刚" };
    }, ct);

    public Task RevokeTokenAsync(string dxbotsIc, string tokenId, CancellationToken ct = default) => store.Reply(() =>
    {
        var t = Tokens(dxbotsIc).FirstOrDefault(x => x.Id == tokenId) ?? throw new ApiException("token 不存在", 404);
        t.Revoked = true;
    }, ct);

    public Task<BotInfo> UpdateBotProfileAsync(string dxbotsIc, UpdateBotProfileRequest r, CancellationToken ct = default) => store.Reply(() =>
    {
        var b = Find(dxbotsIc);
        if (r.Signature is { Length: > BotProfileRules.MaxSignature }) throw new ApiException($"签名最多 {BotProfileRules.MaxSignature} 字", 400);
        if (r.CustomTitle is { Length: > BotProfileRules.MaxCustomTitle }) throw new ApiException($"头衔最多 {BotProfileRules.MaxCustomTitle} 字", 400);
        if (r.Mood?.Text is { Length: > BotProfileRules.MaxMoodText }) throw new ApiException($"心情最多 {BotProfileRules.MaxMoodText} 字", 400);
        static string? Blank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        if (r.AvatarUrl is not null) b.AvatarUrl = Blank(r.AvatarUrl);
        if (r.BannerUrl is not null) b.BannerUrl = Blank(r.BannerUrl);
        if (r.Signature is not null) b.Signature = Blank(r.Signature);
        if (r.CustomTitle is not null) b.CustomTitle = Blank(r.CustomTitle);
        if (r.ClearMood == true || r.Mood is { IsEmpty: true }) b.Mood = null;
        else if (r.Mood is { } m) b.Mood = new BotMood { Emoji = Blank(m.Emoji), Text = Blank(m.Text), ExpiresAt = m.ExpiresAt };
        return Copy(b);
    }, ct);

    // ---- 行为与权限 ----
    public Task<BotSettings> GetBotSettingsAsync(string dxbotsIc, CancellationToken ct = default) => store.Reply(() =>
    {
        Find(dxbotsIc);
        return store.SettingsFor(dxbotsIc).Clone();
    }, ct);

    public Task<BotSettings> UpdateBotSettingsAsync(string dxbotsIc, UpdateBotSettingsRequest r, CancellationToken ct = default) => store.Reply(() =>
    {
        Find(dxbotsIc);
        var next = store.SettingsFor(dxbotsIc).Clone();
        if (r.Scope is { } scope)
            next.Scope = scope is BotSettingValues.ScopeAnywhere or BotSettingValues.ScopeHomeOnly ? scope : throw new ApiException("scope 取值不正确", 400);
        if (r.ChatPolicy is { } cp)
            next.ChatPolicy = cp is BotSettingValues.ChatOwnerOnly or BotSettingValues.ChatMembers or BotSettingValues.ChatEveryone
                ? cp : throw new ApiException("chat_policy 取值不正确", 400);
        if (r.InvitePolicy is { } ip)
            next.InvitePolicy = ip is BotSettingValues.InviteOwnerOnly or BotSettingValues.InviteModsWithApproval or BotSettingValues.InviteAnyoneMod
                ? ip : throw new ApiException("invite_policy 取值不正确", 400);
        if (r.HomeCommunityId is { } home)
        {
            var c = store.FindCommunity(home) ?? throw new ApiException("主板块必须是你加入的社区", 400);
            next.HomeCommunityId = home;
            next.HomeCommunityName = c.Name;
        }
        if (r.Listed is { } listed) next.Listed = listed;
        if (r.AllowMentions is { } am) next.AllowMentions = am;
        if (r.DmRatePerHour is { } rate)
            next.DmRatePerHour = rate is >= BotSettingValues.MinDmRate and <= BotSettingValues.MaxDmRate
                ? rate : throw new ApiException($"私聊频率需在 {BotSettingValues.MinDmRate}–{BotSettingValues.MaxDmRate} 之间", 400);
        if (r.QuietHours is { } q)
        {
            if (!BotSettingValues.IsValidTime(q.Start) || !BotSettingValues.IsValidTime(q.End)) throw new ApiException("免打扰时间格式应为 HH:mm", 400);
            next.QuietHours = new BotQuietHours { Enabled = q.Enabled, Start = q.Start, End = q.End, Tz = string.IsNullOrWhiteSpace(q.Tz) ? BotSettingValues.DefaultTz : q.Tz };
        }
        if ((next.Scope == BotSettingValues.ScopeHomeOnly || next.ChatPolicy == BotSettingValues.ChatMembers) && string.IsNullOrEmpty(next.HomeCommunityId))
            throw new ApiException("请先选择主板块", 400);
        store.BotSettingsByIc[dxbotsIc] = next;
        return next.Clone();
    }, ct);

    // ---- 公开主页 / 目录 ----
    private PublicBotProfile ToPublic(BotInfo b, string owner, BotSettings s, bool mine) => new()
    {
        DxbotsIc = b.DxbotsIc, Username = b.Username, DisplayName = b.DisplayName, Bio = b.Bio, AvatarUrl = b.AvatarUrl,
        BannerUrl = b.BannerUrl, Signature = b.Signature, CustomTitle = b.CustomTitle,
        Mood = b.Mood is null ? null : new BotMood { Emoji = b.Mood.Emoji, Text = b.Mood.Text, ExpiresAt = b.Mood.ExpiresAt },
        Hrosto = b.Hrosto, OwnerName = owner, IsMine = mine, ChatPolicy = s.ChatPolicy, CanChat = store.CanChat(s, mine),
        HomeCommunityName = s.HomeCommunityName, Status = b.Status, CreatedAt = b.CreatedAt,
    };

    public Task<PublicBotProfile> GetPublicBotAsync(string dxbotsIc, CancellationToken ct = default) => store.Reply(() =>
    {
        var f = store.FindAnyBot(dxbotsIc) ?? throw new ApiException("bot 不存在", 404);
        return ToPublic(f.Bot, f.Owner, f.Settings, f.IsMine);
    }, ct);

    public Task<PagedResult<PublicBotProfile>> ListPublicBotsAsync(string? cursor = null, CancellationToken ct = default) => store.Reply(() =>
        new PagedResult<PublicBotProfile>
        {
            Items = cursor is not null ? new() :
                store.OtherBots.Where(o => o.Settings.Listed).Select(o => ToPublic(o.Bot, o.OwnerName, o.Settings, false))
                    .Concat(store.Bots.Where(b => store.SettingsFor(b.DxbotsIc).Listed && !b.IsSuspended)
                        .Select(b => ToPublic(b, store.Me.Name, store.SettingsFor(b.DxbotsIc), true)))
                    .ToList(),
        }, ct);
}
