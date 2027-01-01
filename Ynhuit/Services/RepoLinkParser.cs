using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 帖子正文里的 GitHub / Gitee / GitLab 仓库裸链接解析器（2026-12-13）。
/// 只在帖子详情正文用：抽出来渲染成紧凑小卡（与引用帖子微卡一个量级），
/// 信息流卡片 / 搜索结果 / 评论区不抽、不渲染、不去链接。
/// 认法与视频链接同规矩：裸链接和 Markdown 链接 [文字](url) 都认；
/// www. 前缀、https://（或无 scheme）、尾随斜杠、.git 后缀、句末标点、查询串/锚点都容忍。
/// 只认仓库根链接 &lt;host&gt;/&lt;owner&gt;/&lt;repo&gt;：子路径（/issues、/blob/...、GitLab 子组三段等）
/// 不渲染成卡、原样留正文；平台保留路径（github.com/features/... 等）也不是仓库，不认。
/// 详情页原地渲染（2026-12-13 用户纠正：卡片必须出现在链接原本位置，不能堆到正文下方）：
/// 正文按仓库链接位置切段，文本段走 MarkdownView、链接处插入小卡；同一仓库多次出现每处都出卡
/// （元数据走缓存不重复拉）。复制正文走 RawBody，原链保留。
/// </summary>
public static class RepoLinkParser
{
    // URL 里不会有未转义的汉字/全角标点：裸链接紧贴中文时（…/Avalonia，很好）不能把后面汉字吞进链接。
    private const string UrlChars = @"[^\s<>\]\)""\u3000-\u303f\uff00-\uffef\u4e00-\u9fff]";

    /// <summary>Markdown 链接（含图片写法）：整段跨度都要从展示正文里去掉（与视频/帖子链接同款）。</summary>
    private static readonly Regex MarkdownLinkRegex = new(
        @"!?\[([^\]]*)\]\((https?://" + UrlChars + @"+|(?:www\.)?(?:github|gitee|gitlab)\.com/" + UrlChars + @"+)\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>裸链接：带 scheme 的任意 URL，或无 scheme 的三家域名开头；收尾标点不算进跨度。</summary>
    private static readonly Regex BareUrlRegex = new(
        @"(?:https?://" + UrlChars + @"+|(?:www\.)?(?:github|gitee|gitlab)\.com/" + UrlChars + @"+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>单个仓库根 URL：host 三选一 + 恰好 owner/repo 两段（尾随斜杠/.git/查询/锚点在解析前先剥）。</summary>
    private static readonly Regex RepoUrlRegex = new(
        @"^(?:https?://)?(?:www\.)?(github|gitee|gitlab)\.com/([^/\s?#]+)/([^/\s?#]+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>平台保留的一级路径（不是 owner）：github.com/features/actions 这类不渲染成仓库卡。</summary>
    private static readonly HashSet<string> ReservedOwners = new(StringComparer.OrdinalIgnoreCase)
    {
        // GitHub
        "about", "account", "apps", "collections", "contact", "customer-stories", "dashboard",
        "enterprise", "events", "explore", "features", "github", "issues", "join", "login",
        "logout", "marketplace", "new", "notifications", "orgs", "pricing", "pulls", "search",
        "security", "settings", "signup", "site", "sponsors", "topics", "trending", "users",
        // Gitee
        "admin", "api", "enterprises", "help", "oauth", "profile", "projects", "recommend",
        // GitLab
        "admin", "api", "dashboard", "explore", "groups", "help", "import", "oauth", "profile",
        "projects", "public", "search", "snippets", "users",
    };

    /// <summary>正文里解析出的全部仓库（按出现顺序，同一仓库去重）。</summary>
    public static IReadOnlyList<RepoEmbed> Extract(string? body) => Split(body).Embeds;

    /// <summary>展示用正文：已解析的仓库链接去掉，多余空行压掉。</summary>
    public static string? StripRepoLinks(string? body) => Split(body).DisplayBody;

    /// <summary>正文里全部仓库链接的出现位置（按出现顺序，每一处都记，含同一仓库的重复出现）。</summary>
    private static List<(int Start, int Length, RepoEmbed Embed)> CollectCandidates(string body)
    {
        // 候选先全收集（Markdown 先记跨度，裸链接落在 Markdown 跨度里的不重复认），再按出现位置排序。
        var candidates = new List<(int Start, int Length, RepoEmbed Embed)>();
        var markdownSpans = new List<(int Start, int Length)>();
        foreach (Match m in MarkdownLinkRegex.Matches(body))
        {
            if (TryParseRepoUrl(m.Groups[2].Value) is not { } e) continue;
            markdownSpans.Add((m.Index, m.Length));
            candidates.Add((m.Index, m.Length, e));
        }
        foreach (Match m in BareUrlRegex.Matches(body))
        {
            if (markdownSpans.Exists(s => m.Index >= s.Start && m.Index < s.Start + s.Length)) continue;
            var url = TrimTrailingPunctuation(m.Value);
            if (TryParseRepoUrl(url) is not { } e) continue;
            candidates.Add((m.Index, url.Length, e));
        }
        candidates.Sort((a, b) => a.Start.CompareTo(b.Start));
        return candidates;
    }

    /// <summary>
    /// 正文按仓库链接位置切段（原地渲染）：文本段与仓库卡段交替、顺序与正文一致，
    /// 列表项冒号后跟链接的，卡段紧跟该项文本下方。同一仓库多次出现每处都出卡段。
    /// 文本段压掉多余空行并去首尾空白；纯空白段不生成（不造空 MarkdownView）。
    /// 无仓库链接时返回单个文本段（正文为空则空列表）。
    /// </summary>
    public static IReadOnlyList<RepoBodySegment> SplitSegments(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return Array.Empty<RepoBodySegment>();
        var candidates = CollectCandidates(body);
        if (candidates.Count == 0)
            return new RepoBodySegment[] { new RepoTextSegment(NormalizeText(body)) };
        var segments = new List<RepoBodySegment>();
        var pos = 0;
        foreach (var c in candidates)
        {
            if (c.Start < pos) continue;   // 跨度重叠（不应发生）时跳过后者，保顺序不乱
            AddText(segments, body[pos..c.Start]);
            segments.Add(new RepoCardSegment(c.Embed));
            pos = c.Start + c.Length;
        }
        AddText(segments, body[pos..]);
        return segments;

        static void AddText(List<RepoBodySegment> list, string raw)
        {
            var text = NormalizeText(raw);
            if (text.Length > 0) list.Add(new RepoTextSegment(text));
        }
    }

    private static string NormalizeText(string raw) =>
        Regex.Replace(raw, @"(\r?\n){3,}", "\n\n").Trim();

    /// <summary>一次解析出展示正文 + 仓库小卡两件（供 <see cref="RepoBodyCache"/> 缓存）。
    /// Embeds 按仓库去重（留第一次出现）；原地渲染走 <see cref="SplitSegments"/>，每处都出卡。</summary>
    public static (string? DisplayBody, IReadOnlyList<RepoEmbed> Embeds) Split(string? body)
    {
        if (string.IsNullOrEmpty(body)) return (body, Array.Empty<RepoEmbed>());
        var candidates = CollectCandidates(body);
        var embeds = new List<RepoEmbed>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var remove = new List<(int Start, int Length)>();
        foreach (var c in candidates)
        {
            if (seen.Add(c.Embed.Key)) embeds.Add(c.Embed);
            remove.Add((c.Start, c.Length));
        }

        var display = body;
        remove.Sort((a, b) => b.Start.CompareTo(a.Start));
        foreach (var (start, len) in remove) display = display.Remove(start, Math.Min(len, display.Length - start));
        display = Regex.Replace(display, @"(\r?\n){3,}", "\n\n").Trim();
        return (display.Length == 0 ? "" : display, embeds);
    }

    /// <summary>单个 URL 是不是仓库根链接；是则返回 RepoEmbed（owner/repo 已剥 .git），不是返回 null。</summary>
    public static RepoEmbed? TryParseRepoUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = TrimTrailingPunctuation(url.Trim());
        // 查询串/锚点不改变“仓库根”身份（?tab=readme-ov-file、#readme），剥掉再判路径段数。
        var cut = u.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) u = u[..cut];
        u = u.TrimEnd('/');
        var m = RepoUrlRegex.Match(u);
        if (!m.Success) return null;
        var owner = Uri.UnescapeDataString(m.Groups[2].Value);
        var repo = Uri.UnescapeDataString(m.Groups[3].Value);
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo[..^4];
        if (!IsValidSegment(owner) || !IsValidSegment(repo)) return null;
        if (ReservedOwners.Contains(owner)) return null;
        var platform = m.Groups[1].Value.ToLowerInvariant() switch
        {
            "github" => RepoPlatform.GitHub,
            "gitee" => RepoPlatform.Gitee,
            _ => RepoPlatform.GitLab,
        };
        return new RepoEmbed(platform, owner, repo, url.Trim());
    }

    /// <summary>owner/repo 段合法性：字母数字开头，中间可带 - _ .（GitLab 路径可带点）；纯标点/.. 不认。</summary>
    private static bool IsValidSegment(string s) =>
        s.Length > 0 && s != "." && s != ".." &&
        Regex.IsMatch(s, @"^[A-Za-z0-9][A-Za-z0-9._-]*$");

    /// <summary>句末标点不是 URL 的一部分（与视频解析同规矩；中文标点裸链接正则本就不吞，这里兜底）。</summary>
    private static string TrimTrailingPunctuation(string url)
    {
        var i = url.Length;
        while (i > 0 && ".,;:!?，。；：！？、".Contains(url[i - 1])) i--;
        return url[..i];
    }
}

/// <summary>正文切段的一段：文本段走 MarkdownView，仓库卡段原地渲染小卡。</summary>
public abstract record RepoBodySegment;

/// <summary>文本段（已压多余空行、去首尾空白，非空）。</summary>
public sealed record RepoTextSegment(string Text) : RepoBodySegment;

/// <summary>仓库卡段：出现在链接原本位置；同一仓库多次出现则多段，元数据走缓存。</summary>
public sealed record RepoCardSegment(RepoEmbed Embed) : RepoBodySegment;

/// <summary>
/// 正文解析结果的一次缓存（帖子详情 VM 持一份，按 Body 字符串做 key，与 VideoBodyCache 同款）。
/// 只给详情页用：信息流卡片的 DisplayBody 链路不接它，卡片预览里仓库链接照旧显示。
/// 展示正文完整链路：原文 → 抽引用帖子链接 → 抽视频链接 → 抽仓库链接（这里）。
/// </summary>
public sealed class RepoBodyCache
{
    private string? _key;
    private string? _display;
    private IReadOnlyList<RepoEmbed>? _embeds;
    private string? _segKey;
    private IReadOnlyList<RepoBodySegment>? _segments;

    public string? DisplayBody(string? body) => Get(body).Display;
    public IReadOnlyList<RepoEmbed> Embeds(string? body) => Get(body).Embeds;

    /// <summary>原地渲染切段（输入应是引用→视频抽取后的正文，顺序链不变）。</summary>
    public IReadOnlyList<RepoBodySegment> Segments(string? body)
    {
        if (_segments is not null && _segKey == body) return _segments;
        _segKey = body;
        _segments = RepoLinkParser.SplitSegments(body);
        return _segments;
    }

    private (string? Display, IReadOnlyList<RepoEmbed> Embeds) Get(string? body)
    {
        if (_embeds is not null && _key == body) return (_display, _embeds);
        _key = body;
        (_display, _embeds) = RepoLinkParser.Split(body);
        return (_display, _embeds);
    }
}
