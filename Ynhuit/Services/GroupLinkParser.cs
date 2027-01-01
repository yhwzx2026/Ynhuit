using System;
using System.Text.RegularExpressions;

namespace Ynhuit.Services;

/// <summary>
/// 云湖群聊链接解析（2026-12-31 群分享页）：
/// - 外部形式 https://www.yhchat.com/group/homepage/{群id}：微信/浏览器可开、自带简介，
///   应用内点开渲染自有群分享页（链接本身不变，分享出去仍是这一条）。
/// - 内部形式 https://yhfx.jwznb.com/share?key=&amp;ts=：云湖客户端专用分享
///   （Yhchat_MD3 UnifiedLinkHandler.handleYhfxShareLink：取 key/ts 调 /v1/share/info 解析目标），
///   目标可能是群/用户/机器人，这里只认解析后 chat_type=2 的群，其余如实提示。
/// - yunhu://chat-add?id=&amp;type=group：深链同款（UnifiedLinkHandler.handleChatAddLink）。
/// </summary>
public static class GroupLinkParser
{
    public sealed record GroupLink(string? GroupId, string? ShareKey, string? ShareTs, string OriginalUrl)
    {
        public bool IsShareLink => ShareKey is not null;
    }

    private static readonly Regex HomepageRegex = new(
        @"^(?:https?://)?(?:www\.)?yhchat\.com/group/homepage/(\d+)(?:[?#][^\s]*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BareHomepageRegex = new(
        @"(?:https?://)?(?:www\.)?yhchat\.com/group/homepage/\d+(?:[?#][A-Za-z0-9_=&%+./-]*)?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BareShareRegex = new(
        @"(?:https?://)?yhfx\.jwznb\.com/share\?[A-Za-z0-9_=&%+./-]*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BareChatAddRegex = new(
        @"yunhu://chat-add\?[A-Za-z0-9_=&%+./-]*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>群的外部主页链接（分享弹窗「外部链接」复制这一条）。</summary>
    public static string HomepageLinkFor(string groupId) => "https://www.yhchat.com/group/homepage/" + groupId;

    /// <summary>单个 URL 是不是云湖群链接；是则返回解析结果（群 id 或 share key/ts），不是返回 null。</summary>
    public static GroupLink? TryParse(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.Trim();
        var home = HomepageRegex.Match(u);
        if (home.Success)
        {
            var id = home.Groups[1].Value;
            return id != "0" ? new GroupLink(id, null, null, u) : null;
        }
        if (Uri.TryCreate(u, UriKind.Absolute, out var uri))
        {
            if (string.Equals(uri.Host, "yhfx.jwznb.com", StringComparison.OrdinalIgnoreCase)
                && uri.AbsolutePath.StartsWith("/share", StringComparison.OrdinalIgnoreCase))
            {
                var key = QueryValue(uri.Query, "key");
                var ts = QueryValue(uri.Query, "ts");
                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(ts))
                    return new GroupLink(null, key, ts, u);
                return null;
            }
            if (string.Equals(uri.Scheme, "yunhu", StringComparison.OrdinalIgnoreCase)
                && string.Equals(uri.Host, "chat-add", StringComparison.OrdinalIgnoreCase)
                && string.Equals(QueryValue(uri.Query, "type"), "group", StringComparison.OrdinalIgnoreCase))
            {
                var id = QueryValue(uri.Query, "id");
                if (!string.IsNullOrEmpty(id) && id != "0") return new GroupLink(id, null, null, u);
            }
        }
        return null;
    }

    /// <summary>一段文本里找第一条群链接（聊天消息载荷用）；没有返回 null。</summary>
    public static GroupLink? TryFindInText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var t = text.Replace("\\/", "/").Replace("&amp;", "&");
        foreach (var regex in new[] { BareHomepageRegex, BareShareRegex, BareChatAddRegex })
        {
            var m = regex.Match(t);
            if (m.Success && TryParse(m.Value) is { } link) return link;
        }
        return null;
    }

    private static string? QueryValue(string query, string name)
    {
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (string.Equals(part[..eq], name, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return null;
    }
}
