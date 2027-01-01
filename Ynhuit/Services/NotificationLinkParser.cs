using System.Text.RegularExpressions;

namespace Ynhuit.Services;

/// <summary>
/// 社区助手通知消息里的帖子/板块链接解析（2026-12-14）：
/// 通知正文是 Markdown，文章标题是链接（截图里蓝色但点不了——聊天 MarkdownView 没绑 LinkTap）。
/// 一步到位：链接抽掉、正文文字保留，帖子渲染成转载引用微卡、板块渲染成板块小卡，点卡跳转。
/// 认三种写法：Markdown [标题](yunhu://post-detail?id=…)（含网页形式 www.yhchat.com/c/p/…，
/// 走 PostLinkParser）、板块 [名](yunhu://alley-detail?id=…) 与裸链接、HTML &lt;a href="…"&gt;标题&lt;/a&gt;。
/// 解析不到 id 原样返回，通知保持纯文字。
/// </summary>
public static class NotificationLinkParser
{
    private static readonly Regex HtmlAnchorRegex = new(
        @"<a\b[^>]*\bhref\s*=\s*[""']([^""']+)[""'][^>]*>(.*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);

    private static readonly Regex MarkdownAlleyRegex = new(
        @"!?\[([^\]]*)\]\((yunhu://alley-detail\?[^)\s]+)\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BareAlleyRegex = new(
        @"yunhu://alley-detail\?(?:id|i)=(\d+)(?:&[A-Za-z0-9_=&%+.-]*)?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public sealed record Result(string DisplayText, string? PostId, string? BoardId, string? BoardName);

    public static Result Parse(string? text)
    {
        var body = text ?? "";
        string? postId = null, boardId = null, boardName = null;

        // HTML 锚点先抽（href 是帖子/板块深链才抽，其他链接原样留给 MarkdownView 渲染）
        body = HtmlAnchorRegex.Replace(body, m =>
        {
            var href = m.Groups[1].Value;
            if (postId is null && PostLinkParser.TryParsePostUrl(href) is { } pid) { postId = pid; return ""; }
            if (boardId is null && TryParseAlleyUrl(href) is { } bid)
            {
                boardId = bid;
                boardName = StripTags(m.Groups[2].Value).Trim();
                return "";
            }
            return m.Value;
        });

        if (postId is null)
        {
            var (display, quotedId) = PostLinkParser.Split(body, null);
            if (quotedId is not null) { postId = quotedId; body = display ?? ""; }
        }

        if (boardId is null)
        {
            var md = MarkdownAlleyRegex.Match(body);
            if (md.Success && TryParseAlleyUrl(md.Groups[2].Value) is { } bid)
            {
                boardId = bid;
                boardName = md.Groups[1].Value.Trim();
                body = body.Remove(md.Index, md.Length);
            }
            else
            {
                var bare = BareAlleyRegex.Match(body);
                if (bare.Success)
                {
                    boardId = bare.Groups[1].Value;
                    body = body.Remove(bare.Index, bare.Length);
                }
            }
        }

        if (postId is null && boardId is null) return new Result(text ?? "", null, null, null);
        var cleaned = Regex.Replace(body, @"(\r?\n){3,}", "\n\n").Trim();
        // 抽掉链接后只剩冒号结尾的引导语是正常形态（“您的文章收到Troy的点赞：”+ 微卡）
        return new Result(cleaned, postId, boardId, string.IsNullOrWhiteSpace(boardName) ? null : boardName);
    }

    private static string? TryParseAlleyUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var m = BareAlleyRegex.Match(url.Trim());
        return m.Success && m.Groups[1].Value != "0" ? m.Groups[1].Value : null;
    }

    private static string StripTags(string s) => Regex.Replace(s, "<[^>]+>", "");
}
