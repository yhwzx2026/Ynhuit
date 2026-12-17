using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Ynhuit.Services;

/// <summary>
/// 正文里的云湖帖子链接解析器（转载/引用帖子卡片，2026-12-12）。
/// 云湖没有转载功能：转载 = 把被转载帖子的裸链接放进正文第一行；本端把裸帖子链接
/// 自动渲染成引用微卡（信息流卡片 + 帖子详情），官方客户端里它就是一条帖子链接。
/// 链接格式（已证实，不编）：
/// - yunhu://post-detail?id=&lt;帖子id&gt;（Yhchat_MD3 PostDetailActivity.kt:1761 deepLink；
///   UnifiedLinkHandler.kt:45 YUNHU_POST_DETAIL_PATTERN；Murexide UrlSchemeHandler 同格式）。
///   兼容本端既有的 ?i= 写法（PostDetailViewModel.TryGetYunhuPostId）。
/// - https://www.yhchat.com/c/p/&lt;帖子id&gt;（UnifiedLinkHandler.kt:49 WEB_ARTICLE_PATTERN，
///   extractPostIdFromLink 同样认它；分享对话框的 webLink 是无 scheme 的 www.yhchat.com/c/p/&lt;id&gt;，
///   PostDetailActivity.kt:1760，所以无 scheme / http 也认）。
/// - Markdown 形式 [文字](上面的链接) 整段认。
/// 只认第一处非自引用链接：自引用（链接 id == 本帖 id）不渲染、不剥离；
/// 截断的半链接（?id= 后面没数字等）正则不命中，正文原样保留、不丢字。
/// </summary>
public static class PostLinkParser
{
    /// <summary>单个帖子链接 URL（不含 Markdown 外壳）：命中返回帖子 id，否则 null。</summary>
    private static readonly Regex PostUrlRegex = new(
        @"^(?:yunhu://post-detail\?(?:id|i)=(\d+)(?:&[^\s]*)?|(?:https?://)?(?:www\.)?yhchat\.com/c/p/(\d+)(?:[?#][^\s]*)?)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Markdown 链接 [文字](url)：整段跨度都要从展示正文里去掉（与视频链接同款）。</summary>
    private static readonly Regex MarkdownLinkRegex = new(
        @"!?\[([^\]]*)\]\(([^\s)]+)\)", RegexOptions.Compiled);

    /// <summary>裸帖子链接（正文里直接写链接）。id 后面跟的 &amp;参数一并算进跨度，避免剥离后留残片。</summary>
    private static readonly Regex BarePostLinkRegex = new(
        @"(?:yunhu://post-detail\?(?:id|i)=\d+(?:&[A-Za-z0-9_=&%+.-]*)?|(?:https?://)?(?:www\.)?yhchat\.com/c/p/\d+(?:[?#][A-Za-z0-9_=&%+./-]*)?)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>帖子的分享/转载链接（2026-12-17 统一网页格式）：分享复制、转载正文第一行都用它。
    /// 识别侧两种格式都认（yunhu:// 深链 + yhchat.com/c/p/），旧转载帖引用卡不回退。</summary>
    public static string LinkFor(string postId) => "https://www.yhchat.com/c/p/" + postId;

    /// <summary>单个 URL 是不是云湖帖子链接；是则返回帖子 id（纯数字串），不是返回 null。</summary>
    public static string? TryParsePostUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var m = PostUrlRegex.Match(url.Trim());
        if (!m.Success) return null;
        var id = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        return id.Length > 0 && id != "0" ? id : null;
    }

    /// <summary>
    /// 一次解析出展示正文 + 被引用帖子 id（供缓存层用）。
    /// 展示正文：已解析的那一处链接抽掉（Markdown 整段、裸链接整条），多余空行压掉，
    /// 正文只剩链接时展示正文为空（不留空白段）。复制正文走原文，不受影响。
    /// 没有可渲染的引用（无链接 / 只有自引用 / 半链接）时展示正文原样返回、id 为 null。
    /// </summary>
    public static (string? DisplayBody, string? QuotedPostId) Split(string? body, string? selfPostId)
    {
        if (string.IsNullOrEmpty(body)) return (body, null);

        // 收集全部候选（Markdown 先记跨度，裸链接落在 Markdown 跨度里的不重复认），按出现顺序排。
        var candidates = new List<(int Start, int Length, string Id)>();
        var markdownSpans = new List<(int Start, int Length)>();
        foreach (Match m in MarkdownLinkRegex.Matches(body))
        {
            if (TryParsePostUrl(m.Groups[2].Value) is not { } id) continue;
            markdownSpans.Add((m.Index, m.Length));
            candidates.Add((m.Index, m.Length, id));
        }
        foreach (Match m in BarePostLinkRegex.Matches(body))
        {
            if (markdownSpans.Exists(s => m.Index >= s.Start && m.Index < s.Start + s.Length)) continue;
            if (TryParsePostUrl(m.Value) is not { } id) continue;
            candidates.Add((m.Index, m.Length, id));
        }
        candidates.Sort((a, b) => a.Start.CompareTo(b.Start));

        // 只认第一处非自引用；自引用原样留在正文里（点它就是跳自己，没必要渲染卡片）。
        foreach (var c in candidates)
        {
            if (selfPostId is not null && c.Id == selfPostId) continue;
            var display = body.Remove(c.Start, Math.Min(c.Length, body.Length - c.Start));
            display = Regex.Replace(display, @"(\r?\n){3,}", "\n\n").Trim();
            return (display.Length == 0 ? "" : display, c.Id);
        }
        return (body, null);
    }
}

/// <summary>
/// 正文解析结果的一次缓存（PostDto / 帖子 VM 各持一份，按 Body + 本帖 id 做 key）：
/// 同一正文反复读 DisplayBody / QuotedPostId 时不重复跑正则。与 VideoBodyCache 同款，
/// 展示正文的完整链路是：原文 → 先抽引用帖子链接（这里）→ 再抽视频链接（VideoBodyCache）。
/// </summary>
public sealed class PostLinkBodyCache
{
    private string? _keyBody;
    private string? _keySelfId;
    private string? _display;
    private string? _quotedId;

    public string? DisplayBody(string? body, string? selfPostId) => Get(body, selfPostId).Display;
    public string? QuotedPostId(string? body, string? selfPostId) => Get(body, selfPostId).QuotedId;

    private (string? Display, string? QuotedId) Get(string? body, string? selfPostId)
    {
        if (_keyBody == body && _keySelfId == selfPostId && _display is not null) return (_display, _quotedId);
        // body 为 null 时 Split 返回 (null, null)，_display 保持 null 会让上面缓存判断失效——
        // 单独记一个已解析标记，避免 null 正文反复解析（其实很便宜，只是保持语义干净）。
        _keyBody = body;
        _keySelfId = selfPostId;
        (_display, _quotedId) = PostLinkParser.Split(body, selfPostId);
        _display ??= "";
        return (_display.Length == 0 && body is null ? null : _display, _quotedId);
    }
}
