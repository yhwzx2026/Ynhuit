using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 社交媒体链接存放在个性签名/个人简介（云湖 introduction）末尾：新格式每条
/// &amp;[文字说明](链接) 独占一行（用户 2026-12-15 定，胶囊文字用说明不丢解释），
/// 旧格式裸 URL 一行兼容解析。连续排在所有文字最后；主页展示解析末尾连续链接行
/// 渲染成媒体链接胶囊，正文不再重复显示。只认尾部，正文中间的同格式不动。
/// </summary>
public static class BioSocialLinks
{
    /// <summary>拆简介：正文 + 末尾连续裸链接行（顺序与原文一致）。</summary>
    public static (string Body, List<SocialLink> Links) Parse(string? about)
    {
        if (string.IsNullOrWhiteSpace(about)) return ("", new List<SocialLink>());
        var lines = about.Replace("\r\n", "\n").Split('\n');
        var links = new List<SocialLink>();
        var end = lines.Length;
        while (end > 0)
        {
            var line = lines[end - 1].Trim();
            if (line.Length == 0) { end--; continue; } // 末尾空行不挡解析
            if (!TryParseLinkLine(line, out var link)) break;
            links.Add(link);
            end--;
        }
        links.Reverse();
        var body = string.Join("\n", lines.Take(end)).TrimEnd();
        return (body, links);
    }

    /// <summary>正文 + 链接行拼回完整简介（保存 introduction 用）。</summary>
    public static string Compose(string? body, IEnumerable<SocialLink> links)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(body)) parts.Add(body.TrimEnd());
        parts.AddRange(links.Where(l => l.Url.Trim().Length > 0)
            .Select(l => $"&[{EscapeLabel(string.IsNullOrWhiteSpace(l.Label) ? FromUrl(l.Url.Trim()).Label : l.Label.Trim())}]({l.Url.Trim()})"));
        return string.Join("\n", parts);
    }

    /// <summary>把链接追加到简介所有文字最后（一行一条）；已存在则原样返回。</summary>
    public static string Append(string? about, string url)
    {
        var (body, links) = Parse(about);
        if (links.Any(l => string.Equals(l.Url, url, StringComparison.OrdinalIgnoreCase)))
            return Compose(body, links);
        links.Add(FromUrl(url));
        return Compose(body, links);
    }

    /// <summary>从简介末尾摘掉指定链接行。</summary>
    public static string Remove(string? about, string url)
    {
        var (body, links) = Parse(about);
        links.RemoveAll(l => string.Equals(l.Url, url, StringComparison.OrdinalIgnoreCase));
        return Compose(body, links);
    }

    private static readonly Regex MarkedLink = new(@"^&\[((?:\\.|[^\]\\])+)\]\((https?://[^)\s]+)\)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static string EscapeLabel(string label) => label.Replace("\\", "\\\\").Replace("]", "\\]").Replace("[", "\\[");
    private static string UnescapeLabel(string label) => Regex.Replace(label, @"\\(.)", "$1");

    /// <summary>尾部链接行：新格式 &amp;[说明](链接) 或旧裸 URL。</summary>
    public static bool TryParseLinkLine(string line, out SocialLink link)
    {
        var m = MarkedLink.Match(line);
        if (m.Success && IsBareUrl(m.Groups[2].Value))
        {
            link = FromUrl(m.Groups[2].Value);
            var label = UnescapeLabel(m.Groups[1].Value).Trim();
            if (label.Length > 0) link.Label = label;
            return true;
        }
        if (IsBareUrl(line)) { link = FromUrl(line); return true; }
        link = new SocialLink();
        return false;
    }

    public static bool IsBareUrl(string line) =>
        !line.Any(char.IsWhiteSpace) &&
        Uri.TryCreate(line, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        uri.Host.Contains('.');

    /// <summary>裸 URL → SocialLink：按域名认平台，Label 取路径里的用户名，没有就用域名。</summary>
    public static SocialLink FromUrl(string url)
    {
        var platform = "custom";
        var label = url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var host = uri.Host.ToLowerInvariant();
            platform = host switch
            {
                "instagram.com" or "www.instagram.com" => "instagram",
                "x.com" or "www.x.com" or "twitter.com" or "www.twitter.com" => "x",
                "youtube.com" or "www.youtube.com" or "youtu.be" => "youtube",
                "tiktok.com" or "www.tiktok.com" => "tiktok",
                "discord.gg" or "discord.com" or "www.discord.com" => "discord",
                "twitch.tv" or "www.twitch.tv" => "twitch",
                "facebook.com" or "www.facebook.com" => "facebook",
                "github.com" or "www.github.com" => "github",
                _ => "custom",
            };
            var segment = uri.AbsolutePath.Trim('/').Split('/').FirstOrDefault(s => s.Length > 0);
            label = platform != "custom" && segment is { Length: > 0 }
                ? Uri.UnescapeDataString(segment.TrimStart('@'))
                : host.StartsWith("www.") ? host[4..] : host;
        }
        return new SocialLink { Platform = platform, Label = label, Url = url };
    }
}
