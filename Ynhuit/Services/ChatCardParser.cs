using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 聊天卡片消息解析。字段形状对照 Murexide（msg.proto Content + MessageModels）：
/// 文章 type=6 走 post_id/post_title/post_content；buttons 是 [[{text,actionType,url,value}]]；
/// form type=5 是字段数组 JSON；tip type=9 在 content.tip；html type=8 在 text；A2UI type=14 载荷在 buttons/text。
/// 板块邀请卡没有独立 content_type：alley-detail 深链藏在 text/buttons/form/html 任一载荷里，
/// 这里统一抽 id + 板块名出卡，不编新字段。抽不到就回落可读文本，实在没有才「暂不支持」。
/// </summary>
public static class ChatCardParser
{
public sealed record BoardInvite(string BoardId, string Name, string Subtitle);

private static readonly Regex AlleyRegex = new(
@"yunhu://alley-detail\?(?:id|i)=(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex MarkdownAlleyRegex = new(
@"!?\[([^\]]+)\]\((yunhu://alley-detail\?[^)\s]+)\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
private static readonly Regex HtmlAnchorRegex = new(
@"<a\b[^>]*\bhref\s*=\s*[""']([^""']*yunhu://alley-detail[^""']*)[""'][^>]*>(.*?)</a>",
RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);
private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Compiled);

private static string Normalize(string? s) =>
(s?? "").Replace("\\/", "/").Replace("&amp;", "&");

private static IEnumerable<string> Sources(ChatMessage m)
{
yield return Normalize(m.Text);
yield return Normalize(m.ButtonsJson);
yield return Normalize(m.FormJson);
yield return Normalize(m.TipText);
}

/// <summary>任一载荷带云湖群链接（group/homepage 外部形式 / yhfx share 内部形式 / chat-add 深链）→ 群聊邀请卡。</summary>
public static GroupLinkParser.GroupLink? TryGroupInvite(ChatMessage m)
{
foreach (var src in Sources(m))
{
if (src.Length == 0) continue;
if (GroupLinkParser.TryFindInText(src) is { } link) return link;
}
return null;
}

/// <summary>任一载荷带 alley-detail 深链 → 板块邀请卡（粘贴分享文案进聊天同样识别）。</summary>
public static BoardInvite? TryBoardInvite(ChatMessage m)
{
string? id = null, name = null;
foreach (var src in Sources(m))
{
if (src.Length == 0) continue;
var md = MarkdownAlleyRegex.Match(src);
if (md.Success) { name??= Clean(md.Groups[1].Value); id??= AlleyRegex.Match(md.Groups[2].Value).Groups[1].Value;}
var anchor = HtmlAnchorRegex.Match(src);
if (anchor.Success)
{
id??= AlleyRegex.Match(anchor.Groups[1].Value).Groups[1].Value;
name??= Clean(TagRegex.Replace(anchor.Groups[2].Value, " "));
}
var bare = AlleyRegex.Match(src);
if (bare.Success) id??= bare.Groups[1].Value;
name??= JsonName(src);
if (id is not null && name is not null) break;
}
if (string.IsNullOrEmpty(id) || id == "0") return null;
name??= PlainName(m);
var subtitle = Sources(m).Any(s => s.Contains("邀请加入", StringComparison.Ordinal))
? "邀请加入该板块": "邀请加入该板块";
return new BoardInvite(id, string.IsNullOrWhiteSpace(name)? "板块": name!, subtitle);
}

private static string? Clean(string? s)
{
var t = Regex.Replace(s?? "", @"\s+", " ").Trim().Trim('[', ']', '\u3010', '\u3011');
if (t.Length == 0 || t.Contains("邀请加入", StringComparison.Ordinal) ||
t.StartsWith("yunhu://", StringComparison.OrdinalIgnoreCase)) return null;
return t.Length > 40? t[..40]: t;
}

/// <summary>JSON 载荷里找板块名：优先 ba/board/alley/community 命名的键，其次 title/name。</summary>
private static string? JsonName(string src)
{
var t = src.Trim();
if (!t.StartsWith("[") &&!t.StartsWith("{")) return null;
try
{
using var doc = JsonDocument.Parse(t);
string? fallback = null;
foreach (var (key, value) in Walk(doc.RootElement))
{
var k = key.ToLowerInvariant();
if (value is not { Length: > 0}) continue;
if (k is "baname" or "boardname" or "alleyname" or "communityname" or "ba_name" or "board_name")
return Clean(value);
if (fallback is null && k is "title" or "name") fallback = Clean(value);
}
return fallback;
}
catch { return null;}
}

private static IEnumerable<(string Key, string? Value)> Walk(JsonElement el)
{
switch (el.ValueKind)
{
case JsonValueKind.Object:
foreach (var prop in el.EnumerateObject())
{
if (prop.Value.ValueKind == JsonValueKind.String)
yield return (prop.Name, prop.Value.GetString());
foreach (var x in Walk(prop.Value)) yield return x;
}
break;
case JsonValueKind.Array:
foreach (var item in el.EnumerateArray())
foreach (var x in Walk(item)) yield return x;
break;
}
}

/// <summary>纯文本/HTML 载荷：邀请语上一行（或第一行非链接文字）当板块名。</summary>
private static string? PlainName(ChatMessage m)
{
foreach (var src in Sources(m))
{
var plain = TagRegex.Replace(src, "\n");
var raw = plain.Split('\n').Select(l => Regex.Replace(l, @"yunhu://\S+", "").Trim())
.Where(l => l.Length > 0).ToList();
var invite = raw.FindIndex(l => l.Contains("邀请加入", StringComparison.Ordinal));
if (invite > 0 && Clean(raw[0]) is { } first) return first;
var lines = raw.Select(Clean).Where(l => l is not null).Cast<string>().ToList();
// 分享文案形态：「板块名」/ 介绍 / alley 链接 —— 第一行就是板块名
if (lines.Count > 0 && AlleyRegex.IsMatch(src)) return lines[0];
}
return null;
}

/// <summary>
/// 非卡片类型的可读降级文本：tip/call 直接给原文；form 给字段标签；A2UI/未知 JSON 抽 text/title/description；
/// buttons 给按钮文字。都没有返回 null（真·暂不支持）。
/// </summary>
public static string? FallbackText(ChatMessage m)
{
if (!string.IsNullOrWhiteSpace(m.TipText)) return m.TipText!.Trim();
var call = string.Join(" · ", new[] { m.CallText, m.CallStatusText}
.Where(s =>!string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()));
if (call.Length > 0) return call;

var labels = new List<string>();
foreach (var src in new[] { Normalize(m.FormJson), Normalize(m.ButtonsJson), Normalize(m.Text)})
{
var t = src.Trim();
if (!t.StartsWith("[") &&!t.StartsWith("{")) continue;
try
{
using var doc = JsonDocument.Parse(t);
foreach (var (key, value) in Walk(doc.RootElement))
{
var k = key.ToLowerInvariant();
if (k is "label" or "title" or "text" or "description" or "placeholder" &&
value is { Length: > 0} &&!value.StartsWith("yunhu://", StringComparison.OrdinalIgnoreCase) &&
!labels.Contains(value))
labels.Add(value.Trim());
if (labels.Count >= 6) break;
}
}
catch { /* 不是 JSON 就跳过 */}
if (labels.Count > 0) break;
}
if (labels.Count > 0) return string.Join("\n", labels);
if (!string.IsNullOrWhiteSpace(m.Text) &&
!m.Text.TrimStart().StartsWith("[") &&!m.Text.TrimStart().StartsWith("{") &&
!m.Text.TrimStart().StartsWith("<"))
return m.Text.Trim();
return null;
}
}
