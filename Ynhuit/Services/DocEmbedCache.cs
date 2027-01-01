using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Ynhuit.Services;

/// <summary>文档抓取失败原因（卡面降级文案按这个分，不装成功）。</summary>
public enum DocFetchError { None, NotPublic, Closed, Network, BadLink, Unsupported }

public sealed record DocFetchResult(DocDocument? Document, DocFetchError Error)
{
    public bool Ok => Document is not null;
    public static DocFetchResult Fail(DocFetchError e) => new(null, e);
}

/// <summary>
/// 文档嵌入抓取 + 缓存（2026-12-16，规格 SPEC-embed-card.md）。双通道：
/// Notion POST loadPageChunk（仅公开页，私密页空 recordMap → 未公开）；
/// FlowUs GET flowus.cn/api/docs/{uuid} 零鉴权（code 1403 → 分享已关闭）。
/// 块映射自己写（未引用 react-notion-x/feedgrab 代码）。FlowUs 图片只有相对 ossName，
/// 零鉴权签名探过不通（cdn2 未签名 403、签名接口 401），图片块占位降级明示。
/// 缓存按链接、失败负缓存 5 分钟、在飞去重；单卡失败不阻塞正文其余渲染。
/// </summary>
public sealed class DocEmbedCache
{
    private static readonly TimeSpan NegativeTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(20);

    private readonly object _lock = new();
    private readonly Dictionary<string, DocDocument> _hits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DocFetchError Error, DateTimeOffset At)> _misses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<DocFetchResult>> _inFlight = new(StringComparer.Ordinal);
    private readonly HttpClient _http;

    public DocEmbedCache(HttpMessageHandler? handler = null)
    {
        _http = handler is null
            ? new HttpClient(new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseProxy = true,
            })
            : new HttpClient(handler);
        _http.Timeout = FetchTimeout;
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Ynhuit/0.1");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
    }

    /// <summary>已缓存的文档（不触发请求）；没有返回 null。</summary>
    public DocDocument? Peek(DocEmbed embed)
    {
        lock (_lock) return _hits.TryGetValue(embed.Key, out var hit) ? hit : null;
    }

    /// <summary>探针/截图用：预置一篇文档（模拟已拉到）。</summary>
    public void Seed(DocEmbed embed, DocDocument doc)
    {
        lock (_lock) { _hits[embed.Key] = doc; _misses.Remove(embed.Key); }
    }

    /// <summary>解析文档：并发同链接共享在飞任务；force=手动刷新（清缓存重拉）。
    /// fetch 可注入（探针用假拉取/构造响应）；不传走双通道真抓取。</summary>
    public Task<DocFetchResult> ResolveAsync(DocEmbed embed, bool force = false,
        Func<DocEmbed, CancellationToken, Task<DocFetchResult>>? fetch = null,
        CancellationToken ct = default)
    {
        if (embed.Platform == DocPlatform.Unknown)
            return Task.FromResult(DocFetchResult.Fail(DocFetchError.Unsupported));
        lock (_lock)
        {
            if (force) { _hits.Remove(embed.Key); _misses.Remove(embed.Key); }
            else
            {
                if (_hits.TryGetValue(embed.Key, out var hit))
                    return Task.FromResult(new DocFetchResult(hit, DocFetchError.None));
                if (_misses.TryGetValue(embed.Key, out var miss) && DateTimeOffset.UtcNow - miss.At < NegativeTtl)
                    return Task.FromResult(DocFetchResult.Fail(miss.Error));
            }
            if (_inFlight.TryGetValue(embed.Key, out var running)) return running;
            var task = ResolveCoreAsync(embed, fetch ?? FetchAsync, ct);
            if (!task.IsCompleted) _inFlight[embed.Key] = task;
            return task;
        }
    }

    private async Task<DocFetchResult> ResolveCoreAsync(DocEmbed embed,
        Func<DocEmbed, CancellationToken, Task<DocFetchResult>> fetch, CancellationToken ct)
    {
        try
        {
            var result = await fetch(embed, ct).ConfigureAwait(false);
            lock (_lock)
            {
                _inFlight.Remove(embed.Key);
                if (result.Document is { } doc) { _hits[embed.Key] = doc; _misses.Remove(embed.Key); }
                else _misses[embed.Key] = (result.Error, DateTimeOffset.UtcNow);
            }
            return result;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[DocEmbed] {embed.Platform} fetch failed: {ex.GetType().Name}: {ex.Message}");
            lock (_lock)
            {
                _inFlight.Remove(embed.Key);
                _misses[embed.Key] = (DocFetchError.Network, DateTimeOffset.UtcNow);
            }
            return DocFetchResult.Fail(DocFetchError.Network);
        }
    }

    private Task<DocFetchResult> FetchAsync(DocEmbed embed, CancellationToken ct) => embed.Platform switch
    {
        DocPlatform.Notion => FetchNotionAsync(embed, ct),
        DocPlatform.FlowUs => FetchFlowUsAsync(embed, ct),
        DocPlatform.Yuque => FetchYuqueAsync(embed, ct),
        DocPlatform.TencentDocs => FetchTencentAsync(embed, ct),
        DocPlatform.KingsoftDocs => FetchKingsoftAsync(embed, ct),
        DocPlatform.Feishu or DocPlatform.Blog
            => FetchOgPlatformAsync(embed, ct),
        _ => Task.FromResult(DocFetchResult.Fail(DocFetchError.Unsupported)),
    };

    // ---------------- Notion ----------------

    private async Task<DocFetchResult> FetchNotionAsync(DocEmbed embed, CancellationToken ct)
    {
        var pageId = DocEmbedParser.NotionPageId(embed.Url);
        if (pageId is null) return DocFetchResult.Fail(DocFetchError.BadLink);
        var budget = new FetchBudget();
        var doc = await FetchNotionPageAsync(pageId, depth: 0, budget, ct).ConfigureAwait(false);
        return doc is null ? DocFetchResult.Fail(DocFetchError.NotPublic)
            : new DocFetchResult(doc, DocFetchError.None);
    }

    /// <summary>子页面递归预算：深度 ≤2、子页抓取 ≤8，防一棵大树把卡拖死。</summary>
    internal sealed class FetchBudget { public int ChildFetches; }

    private async Task<DocDocument?> FetchNotionPageAsync(string pageId, int depth, FetchBudget budget, CancellationToken ct)
    {
        var blocks = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var cursor = "[]";
        for (var chunk = 0; chunk < 5; chunk++)
        {
            var payload = "{\"pageId\":\"" + pageId + "\",\"limit\":100,\"cursor\":{\"stack\":" + cursor
                        + "},\"chunkNumber\":" + chunk + ",\"verticalColumns\":false}";
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.notion.so/api/v3/loadPageChunk")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var parsed = JsonDocument.Parse(json);
            var root = parsed.RootElement;
            if (!root.TryGetProperty("recordMap", out var recordMap)
                || !recordMap.TryGetProperty("block", out var blockMap)
                || blockMap.ValueKind != JsonValueKind.Object)
                return null;
            foreach (var entry in blockMap.EnumerateObject())
            {
                var value = UnwrapNotionValue(entry.Value);
                if (value is { } v) blocks[entry.Name] = v.Clone();
            }
            // cursor.stack 非空 = 还有下一块
            if (root.TryGetProperty("cursor", out var cur)
                && cur.TryGetProperty("stack", out var stack)
                && stack.ValueKind == JsonValueKind.Array && stack.GetArrayLength() > 0)
                cursor = stack.GetRawText();
            else break;
        }
        if (!blocks.TryGetValue(pageId, out var page) || Str(page, "type") != "page") return null;
        var title = PlainSegments(NotionSegments(page));
        var format = Obj(page, "format");
        var icon = format is { } f ? Str(f, "page_icon") : null;
        var cover = format is { } f2 ? Str(f2, "page_cover") : null;
        var children = await NotionChildrenAsync(page, blocks, depth, budget, ct).ConfigureAwait(false);
        return new DocDocument
        {
            Title = title.Length > 0 ? title : "Notion",
            IconText = icon is { Length: > 0 } && !icon.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? icon : null,
            IconUrl = icon is { Length: > 0 } && icon.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? icon : null,
            CoverUrl = UsableCover(cover) ? cover : null,
            Summary = FirstSummary(children),
            Blocks = children,
        };
    }

    /// <summary>recordMap 条目有 {value:{value:{...}}} 双层和 {value:{...}} 单层两种，统一剥到块本体。</summary>
    private static JsonElement? UnwrapNotionValue(JsonElement entry)
    {
        var cur = entry;
        for (var i = 0; i < 3; i++)
        {
            if (cur.ValueKind == JsonValueKind.Object && cur.TryGetProperty("type", out _)) return cur;
            if (cur.ValueKind == JsonValueKind.Object && cur.TryGetProperty("value", out var next)) { cur = next; continue; }
            return null;
        }
        return cur.ValueKind == JsonValueKind.Object && cur.TryGetProperty("type", out _) ? cur : null;
    }

    private async Task<List<DocBlock>> NotionChildrenAsync(JsonElement parent,
        Dictionary<string, JsonElement> blocks, int depth, FetchBudget budget, CancellationToken ct)
    {
        var result = new List<DocBlock>();
        if (!parent.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var idEl in content.EnumerateArray())
        {
            if (idEl.ValueKind != JsonValueKind.String) continue;
            if (!blocks.TryGetValue(idEl.GetString()!, out var raw)) continue;
            var block = await NotionBlockAsync(raw, blocks, depth, budget, ct).ConfigureAwait(false);
            if (block is not null) result.Add(block);
        }
        return result;
    }

    private async Task<DocBlock?> NotionBlockAsync(JsonElement raw,
        Dictionary<string, JsonElement> blocks, int depth, FetchBudget budget, CancellationToken ct)
    {
        var type = Str(raw, "type") ?? "";
        var segments = NotionSegments(raw);
        DocBlock Make(DocBlockKind kind, int level = 1, string? image = null, string? link = null,
            bool isChecked = false, string? lang = null, string? note = null) => new()
            {
                Kind = kind, Level = level, Segments = segments, ImageUrl = image,
                LinkUrl = link, Checked = isChecked, Language = lang, PlaceholderNote = note,
            };
        DocBlock? block = type switch
        {
            "text" => Make(DocBlockKind.Text),
            "header" => Make(DocBlockKind.Heading, 1),
            "sub_header" => Make(DocBlockKind.Heading, 2),
            "sub_sub_header" => Make(DocBlockKind.Heading, 3),
            "bulleted_list" => Make(DocBlockKind.Bulleted),
            "numbered_list" => Make(DocBlockKind.Numbered),
            "to_do" => Make(DocBlockKind.Todo, isChecked: NotionChecked(raw)),
            "toggle" => Make(DocBlockKind.Toggle),
            "quote" => Make(DocBlockKind.Quote),
            "callout" => Make(DocBlockKind.Callout),
            "code" => Make(DocBlockKind.Code, lang: NotionCodeLanguage(raw)),
            "divider" => Make(DocBlockKind.Divider),
            "image" => Make(DocBlockKind.Image, image: NotionSourceUrl(raw),
                note: NotionSourceUrl(raw) is null ? "图片需在原页面查看" : null),
            "video" or "file" or "pdf" or "audio" => Make(DocBlockKind.FileLink, link: NotionSourceUrl(raw)),
            "bookmark" or "embed" or "link_preview" => Make(DocBlockKind.FileLink, link: NotionLinkUrl(raw)),
            "equation" => Make(DocBlockKind.Code),
            "table" => Make(DocBlockKind.Table),
            "table_row" => Make(DocBlockKind.TableRow),
            "column_list" or "column" or "transclusion_container" => Make(DocBlockKind.Text),
            "child_page" => await NotionChildPageAsync(raw, depth, budget, ct).ConfigureAwait(false),
            "breadcrumb" or "table_of_contents" or "unsupported" => null,
            _ => segments.Count > 0 ? Make(DocBlockKind.Unsupported) : null,
        };
        if (block is null) return null;
        if (type == "table_row")
        {
            // 单元格在 properties 里按列名排，顺序取 format.table_block_column_order，没有就按属性序
            foreach (var cell in NotionTableCells(raw))
                block.Children.Add(new DocBlock { Kind = DocBlockKind.Text, Segments = cell });
            return block;
        }
        if (type != "child_page")
            block.Children.AddRange(await NotionChildrenAsync(raw, blocks, depth, budget, ct).ConfigureAwait(false));
        return block;
    }

    private async Task<DocBlock> NotionChildPageAsync(JsonElement raw, int depth, FetchBudget budget, CancellationToken ct)
    {
        var title = PlainSegments(NotionSegments(raw));
        var block = new DocBlock
        {
            Kind = DocBlockKind.ChildPage,
            Segments = new List<DocSegment> { new(title.Length > 0 ? title : "子页面") },
        };
        var childId = Str(raw, "id");
        if (childId is not null && depth < 2 && budget.ChildFetches < 8)
        {
            budget.ChildFetches++;
            try
            {
                var child = await FetchNotionPageAsync(childId, depth + 1, budget, ct).ConfigureAwait(false);
                if (child is not null) block.Children.AddRange(child.Blocks);
            }
            catch (Exception) { /* 子页拉不到只留标题，不拖垮整卡 */ }
        }
        return block;
    }

    /// <summary>Notion 文本段：properties.title = [[文本, 装饰数组?], ...]，装饰 [b]/[i]/[s]/[c]/[a,url]。</summary>
    internal static List<DocSegment> NotionSegments(JsonElement block)
    {
        var result = new List<DocSegment>();
        if (!block.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
            return result;
        if (!props.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var seg in title.EnumerateArray())
        {
            if (seg.ValueKind != JsonValueKind.Array || seg.GetArrayLength() == 0) continue;
            var text = seg[0].ValueKind == JsonValueKind.String ? seg[0].GetString() ?? "" : "";
            bool bold = false, italic = false, strike = false, code = false;
            string? link = null;
            if (seg.GetArrayLength() > 1 && seg[1].ValueKind == JsonValueKind.Array)
                foreach (var deco in seg[1].EnumerateArray())
                {
                    if (deco.ValueKind != JsonValueKind.Array || deco.GetArrayLength() == 0) continue;
                    switch (deco[0].GetString())
                    {
                        case "b": bold = true; break;
                        case "i": italic = true; break;
                        case "s": strike = true; break;
                        case "c": code = true; break;
                        case "a" when deco.GetArrayLength() > 1: link = deco[1].GetString(); break;
                    }
                }
            if (text.Length > 0) result.Add(new DocSegment(text, bold, italic, strike, code, link));
        }
        return result;
    }

    private static bool NotionChecked(JsonElement raw)
        => raw.TryGetProperty("properties", out var p) && p.TryGetProperty("checked", out var c)
           && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() > 0
           && c[0].ValueKind == JsonValueKind.Array && c[0].GetArrayLength() > 0
           && c[0][0].GetString() == "Yes";

    private static string? NotionCodeLanguage(JsonElement raw)
        => raw.TryGetProperty("properties", out var p) && p.TryGetProperty("language", out var l)
           && l.ValueKind == JsonValueKind.Array && l.GetArrayLength() > 0
           && l[0].ValueKind == JsonValueKind.Array && l[0].GetArrayLength() > 0
            ? l[0][0].GetString()?.ToLowerInvariant() : null;

    private static string? NotionSourceUrl(JsonElement raw)
    {
        if (raw.TryGetProperty("properties", out var p) && p.TryGetProperty("source", out var s)
            && s.ValueKind == JsonValueKind.Array && s.GetArrayLength() > 0
            && s[0].ValueKind == JsonValueKind.Array && s[0].GetArrayLength() > 0)
        {
            var url = s[0][0].GetString();
            if (url is { Length: > 0 } && url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return url;
        }
        var format = Obj(raw, "format");
        var display = format is { } f ? Str(f, "display_source") : null;
        return display is { Length: > 0 } && display.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? display : null;
    }

    private static string? NotionLinkUrl(JsonElement raw)
    {
        if (raw.TryGetProperty("properties", out var p) && p.TryGetProperty("link", out var l)
            && l.ValueKind == JsonValueKind.Array && l.GetArrayLength() > 0
            && l[0].ValueKind == JsonValueKind.Array && l[0].GetArrayLength() > 0)
            return l[0][0].GetString();
        return NotionSourceUrl(raw);
    }

    private static List<List<DocSegment>> NotionTableCells(JsonElement raw)
    {
        var cells = new List<List<DocSegment>>();
        if (!raw.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
            return cells;
        var order = new List<string>();
        var format = Obj(raw, "format");
        if (format is { } f && f.TryGetProperty("table_block_column_order", out var ord)
            && ord.ValueKind == JsonValueKind.Array)
            order.AddRange(ord.EnumerateArray().Select(e => e.GetString() ?? ""));
        if (order.Count == 0) order.AddRange(props.EnumerateObject().Select(p => p.Name));
        foreach (var key in order)
        {
            if (!props.TryGetProperty(key, out var cell) || cell.ValueKind != JsonValueKind.Array)
            { cells.Add(new List<DocSegment>()); continue; }
            // 借 title 形状解析：临时包一层
            using var wrap = JsonDocument.Parse("{\"properties\":{\"title\":" + cell.GetRawText() + "}}");
            cells.Add(NotionSegments(wrap.RootElement));
        }
        return cells;
    }

    // ---------------- FlowUs ----------------

    private async Task<DocFetchResult> FetchFlowUsAsync(DocEmbed embed, CancellationToken ct)
    {
        var docId = DocEmbedParser.FlowUsDocId(embed.Url);
        if (docId is null) return DocFetchResult.Fail(DocFetchError.BadLink);
        var budget = new FetchBudget();
        var (doc, error) = await FetchFlowUsDocAsync(docId, CodeParam(embed.Url), depth: 0, budget, ct)
            .ConfigureAwait(false);
        return doc is null ? DocFetchResult.Fail(error) : new DocFetchResult(doc, DocFetchError.None);
    }

    private static string? CodeParam(string url)
    {
        var q = url.IndexOf('?');
        if (q < 0) return null;
        foreach (var pair in url[(q + 1)..].Split('&'))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "code" && kv[1].Length > 0) return kv[1];
        }
        return null;
    }

    private async Task<(DocDocument? Doc, DocFetchError Error)> FetchFlowUsDocAsync(
        string docId, string? code, int depth, FetchBudget budget, CancellationToken ct)
    {
        var url = "https://flowus.cn/api/docs/" + docId + (code is null ? "" : "?code=" + Uri.EscapeDataString(code));
        using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return (null, DocFetchError.Network);
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return await ParseFlowUsAsync(json, docId, depth, budget, ct).ConfigureAwait(false);
    }

    /// <summary>探针入口：喂构造的 FlowUs 响应 JSON 解析（不走网络）。</summary>
    public async Task<DocFetchResult> ParseFlowUsJsonAsync(string json, string docId)
    {
        var (doc, error) = await ParseFlowUsAsync(json, docId, 0, new FetchBudget(), default)
            .ConfigureAwait(false);
        return doc is null ? DocFetchResult.Fail(error) : new DocFetchResult(doc, DocFetchError.None);
    }

    /// <summary>FlowUs 响应解析：code 1403=分享关闭，200+blocks 扁平字典。</summary>
    private async Task<(DocDocument? Doc, DocFetchError Error)> ParseFlowUsAsync(
        string json, string docId, int depth, FetchBudget budget, CancellationToken ct)
    {
        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;
        var code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number
            ? c.GetInt32() : 0;
        if (code == 1403) return (null, DocFetchError.Closed);
        if (code != 200 || !root.TryGetProperty("data", out var data)
            || !data.TryGetProperty("blocks", out var blockMap) || blockMap.ValueKind != JsonValueKind.Object)
            return (null, DocFetchError.NotPublic);
        var blocks = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in blockMap.EnumerateObject()) blocks[entry.Name] = entry.Value.Clone();
        if (!blocks.TryGetValue(docId, out var page)) return (null, DocFetchError.NotPublic);
        var title = Str(page, "title") ?? PlainSegments(FlowUsSegments(page));
        var pageData = Obj(page, "data");
        string? iconText = null;
        if (pageData is { } pd && pd.TryGetProperty("icon", out var icon) && icon.ValueKind == JsonValueKind.Object)
        {
            var value = Str(icon, "value");
            // icon.value 是 emoji 字符或 oss 上传路径；oss 无签名拿不到，只认 emoji
            if (value is { Length: > 0 and <= 8 } && !value.Contains('/')) iconText = value;
        }
        var children = await FlowUsChildrenAsync(page, blocks, depth, budget, ct).ConfigureAwait(false);
        return (new DocDocument
        {
            Title = title.Length > 0 ? title : "FlowUs",
            IconText = iconText,
            Summary = FirstSummary(children),
            Blocks = children,
        }, DocFetchError.None);
    }

    private async Task<List<DocBlock>> FlowUsChildrenAsync(JsonElement parent,
        Dictionary<string, JsonElement> blocks, int depth, FetchBudget budget, CancellationToken ct)
    {
        var result = new List<DocBlock>();
        if (!parent.TryGetProperty("subNodes", out var subs) || subs.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var idEl in subs.EnumerateArray())
        {
            if (idEl.ValueKind != JsonValueKind.String) continue;
            if (!blocks.TryGetValue(idEl.GetString()!, out var raw)) continue;
            var block = await FlowUsBlockAsync(raw, blocks, depth, budget, ct).ConfigureAwait(false);
            if (block is not null) result.Add(block);
        }
        return result;
    }

    /// <summary>FlowUs 数字 type（2026-12-16 公开样本实测）：0 页面/子页面、1 文本、4 无序列表、
    /// 6 折叠、7 标题（data.level 2/3/4 = H1/H2/H3）、9 分隔线、10 分栏组、11 分栏、
    /// 13 标注、14 文件/图片（data.display）、16 引用/视频、19 多维表。未知类型有文本按文本、子块照走。</summary>
    private async Task<DocBlock?> FlowUsBlockAsync(JsonElement raw,
        Dictionary<string, JsonElement> blocks, int depth, FetchBudget budget, CancellationToken ct)
    {
        var type = raw.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : -1;
        var data = Obj(raw, "data");
        var segments = FlowUsSegments(raw);
        if (type == 0) // 子页面：展开时递归拉 api/docs
        {
            var title = Str(raw, "title") ?? PlainSegments(segments);
            var child = new DocBlock
            {
                Kind = DocBlockKind.ChildPage,
                Segments = new List<DocSegment> { new(title.Length > 0 ? title : "子页面") },
            };
            var childId = Str(raw, "uuid");
            if (childId is not null && depth < 2 && budget.ChildFetches < 8)
            {
                budget.ChildFetches++;
                try
                {
                    var (sub, _) = await FetchFlowUsDocAsync(childId, null, depth + 1, budget, ct)
                        .ConfigureAwait(false);
                    if (sub is not null) child.Children.AddRange(sub.Blocks);
                }
                catch (Exception) { /* 子页拉不到只留标题 */ }
            }
            return child;
        }
        DocBlock? block = type switch
        {
            1 => new DocBlock { Kind = DocBlockKind.Text, Segments = segments },
            4 => new DocBlock { Kind = DocBlockKind.Bulleted, Segments = segments },
            5 => new DocBlock { Kind = DocBlockKind.Numbered, Segments = segments },
            6 => new DocBlock { Kind = DocBlockKind.Toggle, Segments = segments },
            7 => new DocBlock
            {
                Kind = DocBlockKind.Heading, Segments = segments,
                Level = Math.Clamp((data is { } d && d.TryGetProperty("level", out var lv)
                    && lv.ValueKind == JsonValueKind.Number ? lv.GetInt32() : 2) - 1, 1, 6),
            },
            8 => new DocBlock { Kind = DocBlockKind.Todo, Segments = segments, Checked = FlowUsChecked(data) },
            9 => new DocBlock { Kind = DocBlockKind.Divider },
            10 or 11 => new DocBlock { Kind = DocBlockKind.Text },
            12 => new DocBlock { Kind = DocBlockKind.Quote, Segments = segments },
            13 => new DocBlock { Kind = DocBlockKind.Callout, Segments = segments },
            14 => FlowUsFileBlock(raw, data, segments),
            15 => new DocBlock { Kind = DocBlockKind.Code, Segments = segments },
            16 or 19 => new DocBlock
            {
                Kind = DocBlockKind.FileLink,
                Segments = segments.Count > 0 ? segments
                    : new List<DocSegment> { new(Str(raw, "title") ?? (type == 19 ? "多维表" : "引用内容")) },
            },
            _ => segments.Count > 0
                ? new DocBlock { Kind = DocBlockKind.Unsupported, Segments = segments }
                : new DocBlock { Kind = DocBlockKind.Text },
        };
        block.Children.AddRange(await FlowUsChildrenAsync(raw, blocks, depth, budget, ct).ConfigureAwait(false));
        if (block.Kind == DocBlockKind.Text && block.Segments.Count == 0 && block.Children.Count == 0)
            return null;
        return block;
    }

    private static DocBlock FlowUsFileBlock(JsonElement raw, JsonElement? data, List<DocSegment> segments)
    {
        var display = data is { } d ? Str(d, "display") : null;
        var title = Str(raw, "title") ?? PlainSegments(segments);
        var label = segments.Count > 0 ? segments : new List<DocSegment> { new(title) };
        if (display == "image")
            // ossName 相对路径零鉴权签不出直链（实测 cdn2 403/签名接口 401），占位明示
            return new DocBlock
            {
                Kind = DocBlockKind.Image, Segments = label,
                PlaceholderNote = "FlowUs 图片需在原页面查看",
            };
        return new DocBlock { Kind = DocBlockKind.FileLink, Segments = label };
    }

    private static bool FlowUsChecked(JsonElement? data)
        => data is { } d && d.TryGetProperty("checked", out var c)
           && (c.ValueKind == JsonValueKind.True
               || c.ValueKind == JsonValueKind.Number && c.GetInt32() != 0);

    /// <summary>FlowUs 文本段：data.segments [{text,type,enhancer{bold/italic/code/lineThrough},url?}]；
    /// type 3 = 链接段（url 字段），其余非 0 段（提及/引用）只留文本。</summary>
    internal static List<DocSegment> FlowUsSegments(JsonElement block)
    {
        var result = new List<DocSegment>();
        var data = Obj(block, "data");
        if (data is not { } d || !d.TryGetProperty("segments", out var segs)
            || segs.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var seg in segs.EnumerateArray())
        {
            var text = Str(seg, "text") ?? "";
            if (text.Length == 0) continue;
            bool bold = false, italic = false, strike = false, code = false;
            if (seg.TryGetProperty("enhancer", out var enh) && enh.ValueKind == JsonValueKind.Object)
            {
                bold = Truthy(enh, "bold");
                italic = Truthy(enh, "italic");
                strike = Truthy(enh, "lineThrough");
                code = Truthy(enh, "code");
            }
            string? link = null;
            if (seg.TryGetProperty("type", out var st) && st.ValueKind == JsonValueKind.Number
                && st.GetInt32() == 3)
            {
                var url = Str(seg, "url")?.Split('\n')[0].Trim();
                if (url is { Length: > 0 } && url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    link = url;
            }
            result.Add(new DocSegment(text, bold, italic, strike, code, link));
        }
        return result;
    }

    // ---------------- 语雀（2026-12-16 大陆通道，FlowUs 公开分享收费） ----------------
    // 两步未登录抓取实测：文档页 window.appData 取 doc.id/book_id/title/cover/public，
    // 再 GET api/docs/{id}?book_id= 带 Referer，data.content 为 Lake HTML 走现有 HTML 管线。

    private async Task<DocFetchResult> FetchYuqueAsync(DocEmbed embed, CancellationToken ct)
    {
        using var pageReq = new HttpRequestMessage(HttpMethod.Get, embed.Url);
        pageReq.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/120 Mobile Safari/537.36");
        using var pageResp = await _http.SendAsync(pageReq, ct).ConfigureAwait(false);
        if (!pageResp.IsSuccessStatusCode) return DocFetchResult.Fail(DocFetchError.NotPublic);
        var html = await pageResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var meta = ParseYuqueAppData(html);
        if (meta is null) return DocFetchResult.Fail(DocFetchError.BadLink);
        if (!meta.Value.Public) return DocFetchResult.Fail(DocFetchError.NotPublic);
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"https://www.yuque.com/api/docs/{meta.Value.DocId}?book_id={meta.Value.BookId}");
        req.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/120 Mobile Safari/537.36");
        req.Headers.TryAddWithoutValidation("Referer", embed.Url);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return DocFetchResult.Fail(DocFetchError.NotPublic);
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = ParseYuqueDocJson(json, meta.Value.Title, meta.Value.Cover);
        return doc is null ? DocFetchResult.Fail(DocFetchError.NotPublic)
            : new DocFetchResult(doc, DocFetchError.None);
    }

    internal readonly record struct YuqueMeta(long DocId, long BookId, string? Title, string? Cover, bool Public);

    /// <summary>window.appData = JSON.parse(decodeURIComponent("...")) 剥壳取 doc 元信息。</summary>
    internal static YuqueMeta? ParseYuqueAppData(string html)
    {
        var m = System.Text.RegularExpressions.Regex.Match(html,
            "window\\.appData = JSON\\.parse\\(decodeURIComponent\\(\"([^\"]+)\"\\)\\)");
        if (!m.Success) return null;
        try
        {
            // Uri.UnescapeDataString 有长度上限，appData 编码串超限抛错，手动百分号解码
            var json = PercentDecode(m.Groups[1].Value);
            using var parsed = JsonDocument.Parse(json);
            if (Obj(parsed.RootElement, "doc") is not { } doc) return null;
            if (!doc.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number) return null;
            if (!doc.TryGetProperty("book_id", out var book) || book.ValueKind != JsonValueKind.Number) return null;
            var pub = doc.TryGetProperty("public", out var p)
                      && (p.ValueKind == JsonValueKind.True
                          || (p.ValueKind == JsonValueKind.Number && p.GetInt64() != 0));
            return new YuqueMeta(id.GetInt64(), book.GetInt64(), Str(doc, "title"), Str(doc, "cover"), pub);
        }
        catch (Exception) { return null; }
    }

    private static string PercentDecode(string encoded)
    {
        var bytes = new List<byte>(encoded.Length);
        for (var i = 0; i < encoded.Length; i++)
        {
            if (encoded[i] == '%' && i + 2 < encoded.Length
                && int.TryParse(encoded.AsSpan(i + 1, 2),
                    System.Globalization.NumberStyles.HexNumber, null, out var b))
            { bytes.Add((byte)b); i += 2; }
            else bytes.AddRange(Encoding.UTF8.GetBytes(encoded[i].ToString()));
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    internal static DocDocument? ParseYuqueDocJson(string json, string? fallbackTitle, string? fallbackCover)
    {
        try
        {
            using var parsed = JsonDocument.Parse(json);
            if (Obj(parsed.RootElement, "data") is not { } data) return null;
            var content = Str(data, "content");
            if (string.IsNullOrWhiteSpace(content)) return null;
            var title = Str(data, "title") ?? fallbackTitle;
            var cover = Str(data, "cover") ?? fallbackCover;
            var summary = System.Text.RegularExpressions.Regex.Replace(content, "<[^>]+>", " ");
            summary = System.Net.WebUtility.HtmlDecode(
                System.Text.RegularExpressions.Regex.Replace(summary, @"\s+", " ")).Trim();
            if (summary.Length > 120) summary = summary[..120];
            return new DocDocument
            {
                Title = string.IsNullOrWhiteSpace(title) ? "语雀" : title,
                CoverUrl = UsableCover(cover) ? cover : null,
                Summary = summary,
                MarkdownOverride = content,
            };
        }
        catch (Exception) { return null; }
    }


    // ---------------- 金山文档元数据层（2026-12-16 改） ----------------
    // 分享页未登录 302 登录、OG 抓不到；元数据接口未登录可通（样本 cj1zyJTCIKP7 实测）：
    // GET drive.kdocs.cn/api/v5/links/{sid}?review=true（Referer 分享页）返回
    // fileinfo.fname/fsize、creator 昵称头像、linkinfo 权限。正文/下载未登录 403，
    // 不试登录墙接口：卡面文件名+作者+大小，展开注明需原页面查看，打开原链接已有。

    private async Task<DocFetchResult> FetchKingsoftAsync(DocEmbed embed, CancellationToken ct)
    {
        var sid = DocEmbedParser.KingsoftShareId(embed.Url);
        if (sid is null) return DocFetchResult.Fail(DocFetchError.BadLink);
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"https://drive.kdocs.cn/api/v5/links/{Uri.EscapeDataString(sid)}?review=true");
        req.Headers.TryAddWithoutValidation("Referer", embed.Url);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return DocFetchResult.Fail(DocFetchError.NotPublic);
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var (doc, error) = ParseKingsoftJson(json);
        return doc is null ? DocFetchResult.Fail(error) : new DocFetchResult(doc, DocFetchError.None);
    }

    /// <summary>金山元数据解析：fname 去扩展名（通用名如「文字文稿」非标题，显「金山文档」），
    /// 摘要行作者 · 大小，作者头像作卡图标；正文降级注明需原页面查看。</summary>
    internal static (DocDocument? Doc, DocFetchError Error) ParseKingsoftJson(string json)
    {
        try
        {
            using var parsed = JsonDocument.Parse(json);
            var root = parsed.RootElement;
            if (Obj(root, "fileinfo") is not { } file)
                return (null, DocFetchError.NotPublic);
            if (Obj(root, "linkinfo") is { } link && Str(link, "status") is { } status
                && status != "open")
                return (null, DocFetchError.Closed);
            var title = KingsoftTitle(Str(file, "fname"));
            string? author = null, avatar = null;
            if (Obj(file, "creator") is { } creator)
            {
                author = Str(creator, "name");
                avatar = Str(creator, "avatar");
            }
            var size = file.TryGetProperty("fsize", out var fs) && fs.ValueKind == JsonValueKind.Number
                ? FormatFileSize(fs.GetInt64()) : null;
            var meta = string.Join(" · ", new[] { author, size }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            return (new DocDocument
            {
                Title = title,
                IconUrl = avatar is { Length: > 0 }
                    && avatar.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? avatar : null,
                Summary = meta,
                MarkdownOverride = "> 金山文档正文需在原页面查看。",
                BodyAvailable = false,
            }, DocFetchError.None);
        }
        catch (Exception) { return (null, DocFetchError.NotPublic); }
    }

    private static readonly HashSet<string> KingsoftGenericNames = new(StringComparer.Ordinal)
    {
        "文字文稿", "演示文稿", "电子表格", "表格", "文档", "未命名", "未命名文档",
        "新建文档", "新建文字文稿", "新建演示文稿", "新建表格", "无标题",
    };

    public static string KingsoftTitle(string? fname)
    {
        var name = (fname ?? "").Trim();
        var dot = name.LastIndexOf('.');
        if (dot > 0 && name.Length - dot - 1 is >= 2 and <= 5
            && name[(dot + 1)..].All(char.IsLetterOrDigit))
            name = name[..dot].Trim();
        return name.Length == 0 || KingsoftGenericNames.Contains(name) ? "金山文档" : name;
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        var units = new[] { "KB", "MB", "GB" };
        double value = bytes;
        var i = -1;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return value.ToString(value >= 100 ? "0" : "0.#",
            System.Globalization.CultureInfo.InvariantCulture) + " " + units[i];
    }

    // ---------------- 御四家 + 博客（2026-12-16 用户决定） ----------------
    // 实测（2026-12-16 未登录）：飞书公开页微信 UA 可拿 SSR window.DATA 块树正文
    // （普通 UA 被重定向登录页）；腾讯文档正文 canvas 渲染、HTML 只有 OG 标题；
    // 金山文档走上方元数据层；博客/GitHub Pages OG 标题/摘要/封面。
    // 能拿正文展开正文，拿不到 OG 卡，再拿不到降级链接卡注明未公开，不硬编接口。

    private const string WeChatUa =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 MicroMessenger/8.0.40";

    private async Task<DocFetchResult> FetchOgPlatformAsync(DocEmbed embed, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, embed.Url);
        req.Headers.TryAddWithoutValidation("User-Agent", WeChatUa);
        req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return DocFetchResult.Fail(DocFetchError.Network);
        var finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? embed.Url;
        if (IsLoginWall(finalUrl)) return DocFetchResult.Fail(DocFetchError.NotPublic);
        var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = embed.Platform == DocPlatform.Feishu
            ? ParseFeishuHtml(html) ?? ParseOgCard(html, embed)
            : ParseOgCard(html, embed);
        return doc is null ? DocFetchResult.Fail(DocFetchError.NotPublic)
            : new DocFetchResult(doc, DocFetchError.None);
    }

    internal static bool IsLoginWall(string url)
        => url.Contains("accounts.feishu.cn", StringComparison.OrdinalIgnoreCase)
           || url.Contains("account.kdocs.cn", StringComparison.OrdinalIgnoreCase)
           || url.Contains("passport", StringComparison.OrdinalIgnoreCase)
           || url.Contains("/login", StringComparison.OrdinalIgnoreCase);

    /// <summary>OG 卡：og:title/description/image（缺 og 用 title/meta description）。
    /// 展开显示摘要 + 原页面提示（正文拿不到不装全文）。无标题返回 null 降级。</summary>
    public static DocDocument? ParseOgCard(string html, DocEmbed embed)
    {
        string? Meta(string key)
        {
            var m = System.Text.RegularExpressions.Regex.Match(html,
                "<meta[^>]+(?:property|name)=[\"']" + System.Text.RegularExpressions.Regex.Escape(key)
                + "[\"'][^>]*content=[\"']([^\"']*)[\"']",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success)
                m = System.Text.RegularExpressions.Regex.Match(html,
                    "<meta[^>]+content=[\"']([^\"']*)[\"'][^>]*(?:property|name)=[\"']"
                    + System.Text.RegularExpressions.Regex.Escape(key) + "[\"']",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
        }
        var title = Meta("og:title");
        if (string.IsNullOrWhiteSpace(title))
        {
            var t = System.Text.RegularExpressions.Regex.Match(html, "<title[^>]*>([^<]*)</title>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            title = t.Success ? System.Net.WebUtility.HtmlDecode(t.Groups[1].Value).Trim() : null;
        }
        if (string.IsNullOrWhiteSpace(title)) return null;
        var summary = Meta("og:description") ?? Meta("description") ?? "";
        // 平台通用宣传语不是摘要，摘掉不冒充正文
        if (summary.Contains("多人实时在线编辑") || summary == "腾讯文档-在线文档") summary = "";
        var image = Meta("og:image");
        if (image is { Length: > 0 } && !image.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(new Uri(embed.Url), image, out var abs)) image = abs.ToString();
        int? Dim(string key) => int.TryParse(Meta(key), out var v) ? v : null;
        if (!UsableCover(image, Dim("og:image:width"), Dim("og:image:height"))) image = null;
        var note = embed.Platform switch
        {
            DocPlatform.TencentDocs => "腾讯文档正文需在原页面查看。",
            DocPlatform.KingsoftDocs => "金山文档正文需在原页面查看。",
            DocPlatform.Feishu => "飞书文档正文需在原页面查看。",
            _ => "全文需在原页面查看。",
        };
        return new DocDocument
        {
            Title = title,
            CoverUrl = image,
            Summary = summary,
            MarkdownOverride = (summary.Length > 0 ? summary + "\n\n" : "") + "> " + note,
            BodyAvailable = false,
        };
    }

    /// <summary>封面可用判定（2026-12-16 真机：腾讯 OG 图是蓝色应用图标，被拉成整幅大图）。
    /// 平台图标/logo/小图不当封面：已知尺寸宽&lt;400 或高&lt;200 拒；URL 含图标特征
    /// （favicon/icon/logo/avatar、腾讯 docs-design-resources 的 file_*_64 等）拒；
    /// 无真封面卡面只显标题+摘要+平台标。所有通道（OG/语雀/Notion）同规则。</summary>
    public static bool UsableCover(string? url, int? width = null, int? height = null)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return false;
        if (width is < 400 || height is < 200) return false;
        var lower = url.ToLowerInvariant();
        var path = lower.Split('?', '#')[0];
        if (path.Contains("docs-design-resources")) return false;
        var file = path[(path.LastIndexOf('/') + 1)..];
        if (System.Text.RegularExpressions.Regex.IsMatch(file,
                @"(^|[-_.])(favicon|icon|logo|avatar|appicon)([-_.@]|$)|^file_[a-z]+_\d+"))
            return false;
        var dim = System.Text.RegularExpressions.Regex.Match(file, @"(\d{2,3})x(\d{2,3})");
        if (dim.Success && int.Parse(dim.Groups[1].Value) < 400) return false;
        return true;
    }

    // ---------------- 腾讯文档正文（2026-12-16 真机只有降级提示） ----------------
    // 未登录 dop-api/opendoc 实测 doc 类型公开文档返回正文：
    // clientVars.collab_client_vars.initialAttributedText.text[].commands[].mutations[]
    // 中 ty=is 的 s 拼全文（\r 分段）；标题 clientVars.title。拿不到回落 OG 卡如实降级。
    // 官方 Open API 要 OAuth 不能用。

    private async Task<DocFetchResult> FetchTencentAsync(DocEmbed embed, CancellationToken ct)
    {
        var docId = TencentDocId(embed.Url);
        if (docId is not null)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get,
                    $"https://docs.qq.com/dop-api/opendoc?id={Uri.EscapeDataString(docId)}&outformat=1&normal=1");
                req.Headers.TryAddWithoutValidation("User-Agent", WeChatUa);
                req.Headers.TryAddWithoutValidation("Referer", embed.Url);
                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (ParseTencentOpendoc(json) is { } doc)
                        return new DocFetchResult(doc, DocFetchError.None);
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { /* 回落 OG 卡 */ }
        }
        return await FetchOgPlatformAsync(embed, ct).ConfigureAwait(false);
    }

    /// <summary>腾讯文档 id：链接路径末段（/doc/{id}、/docx/{id} 等），去查询串。</summary>
    internal static string? TencentDocId(string url)
    {
        var path = url.Split('?', '#')[0].TrimEnd('/');
        var id = path[(path.LastIndexOf('/') + 1)..];
        return id.Length >= 8 && id.All(c => char.IsLetterOrDigit(c) || c is '_' or '-') ? id : null;
    }

    internal static DocDocument? ParseTencentOpendoc(string json)
    {
        try
        {
            using var parsed = JsonDocument.Parse(json);
            if (Obj(parsed.RootElement, "clientVars") is not { } cv) return null;
            if (Obj(cv, "collab_client_vars") is not { } ccv) return null;
            if (Obj(ccv, "initialAttributedText") is not { } iat) return null;
            var sb = new StringBuilder();
            if (iat.TryGetProperty("text", out var textEl))
            {
                if (textEl.ValueKind == JsonValueKind.String) sb.Append(textEl.GetString());
                else if (textEl.ValueKind == JsonValueKind.Array)
                    foreach (var seg in textEl.EnumerateArray())
                    {
                        if (!seg.TryGetProperty("commands", out var cmds)
                            || cmds.ValueKind != JsonValueKind.Array) continue;
                        foreach (var cmd in cmds.EnumerateArray())
                        {
                            if (!cmd.TryGetProperty("mutations", out var muts)
                                || muts.ValueKind != JsonValueKind.Array) continue;
                            foreach (var m in muts.EnumerateArray())
                                if (Str(m, "ty") == "is" && Str(m, "s") is { } s) sb.Append(s);
                        }
                    }
            }
            var body = sb.ToString().Replace("\r\n", "\n").Replace('\r', '\n');
            // 尾部控制字符清洗（样本正文尾带控制符）
            body = new string(body.Where(c => c is '\n' or '\t' || !char.IsControl(c)).ToArray());
            var lines = body.Split('\n').Select(l => l.TrimEnd()).ToList();
            while (lines.Count > 0 && lines[0].Trim().Length == 0) lines.RemoveAt(0);
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            body = System.Text.RegularExpressions.Regex.Replace(
                string.Join("\n", lines), @"\n{3,}", "\n\n").Trim();
            if (body.Length == 0) return null;
            // 纯文本正文：行首 #/> 转义，免得歌词/笔记被当标题引用渲染
            var markdown = string.Join("\n", body.Split('\n').Select(l =>
                l.StartsWith("#") || l.StartsWith(">") ? "\\" + l : l));
            string? title = null;
            if (Obj(parsed.RootElement, "bodyData") is { } bd)
                title = Str(bd, "initialTitle") ?? Str(bd, "description");
            if (string.IsNullOrWhiteSpace(title))
                title = Str(cv, "title") ?? Str(cv, "initialTitle");
            // 首段与标题重复时去重（样本首段即标题）
            if (!string.IsNullOrWhiteSpace(title))
            {
                var bodyLines = body.Split('\n').ToList();
                if (bodyLines.Count > 1 && bodyLines[0].Replace(" ", "").Trim() == title.Replace(" ", "").Trim())
                {
                    bodyLines.RemoveAt(0);
                    body = string.Join("\n", bodyLines).TrimStart('\n');
                }
            }
            var summary = System.Text.RegularExpressions.Regex.Replace(body, @"\s+", " ").Trim();
            if (summary.Length > 120) summary = summary[..120];
            return new DocDocument
            {
                Title = string.IsNullOrWhiteSpace(title) ? "腾讯文档" : title.Trim(),
                Summary = summary,
                MarkdownOverride = markdown,
            };
        }
        catch (Exception) { return null; }
    }

    /// <summary>飞书 SSR：window.DATA.clientVars.data.block_map + block_sequence 块树。
    /// 文本在 data.text.initialAttributedTexts.text 值拼接；图片只有 token 占位明示。</summary>
    internal static DocDocument? ParseFeishuHtml(string html)
    {
        try
        {
            var marker = "clientVars: Object(";
            var start = html.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0) return null;
            start += marker.Length;
            var json = ExtractBalancedJson(html, start);
            if (json is null) return null;
            using var parsed = JsonDocument.Parse(json);
            if (Obj(parsed.RootElement, "data") is not { } data) return null;
            if (!data.TryGetProperty("block_map", out var map) || map.ValueKind != JsonValueKind.Object)
                return null;
            var blocks = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var e in map.EnumerateObject()) blocks[e.Name] = e.Value.Clone();
            var seq = new List<string>();
            if (data.TryGetProperty("block_sequence", out var seqEl) && seqEl.ValueKind == JsonValueKind.Array)
                seq.AddRange(seqEl.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!));
            if (seq.Count == 0) seq.AddRange(blocks.Keys);
            var result = new List<DocBlock>();
            string? title = null;
            foreach (var id in seq)
            {
                if (!blocks.TryGetValue(id, out var raw)) continue;
                if (Obj(raw, "data") is not { } d) continue;
                var type = Str(d, "type") ?? "";
                var text = FeishuText(d);
                if (type == "page") { if (text.Length > 0) title = text; continue; }
                var block = type switch
                {
                    "heading1" => new DocBlock { Kind = DocBlockKind.Heading, Level = 1, Segments = Seg(text) },
                    "heading2" => new DocBlock { Kind = DocBlockKind.Heading, Level = 2, Segments = Seg(text) },
                    "heading3" => new DocBlock { Kind = DocBlockKind.Heading, Level = 3, Segments = Seg(text) },
                    "heading4" or "heading5" or "heading6" =>
                        new DocBlock { Kind = DocBlockKind.Heading, Level = 4, Segments = Seg(text) },
                    "bullet" => new DocBlock { Kind = DocBlockKind.Bulleted, Segments = Seg(text) },
                    "ordered" => new DocBlock { Kind = DocBlockKind.Numbered, Segments = Seg(text) },
                    "todo" => new DocBlock { Kind = DocBlockKind.Todo, Segments = Seg(text) },
                    "quote" => new DocBlock { Kind = DocBlockKind.Quote, Segments = Seg(text) },
                    "callout" => new DocBlock { Kind = DocBlockKind.Callout, Segments = Seg(text) },
                    "code" => new DocBlock { Kind = DocBlockKind.Code, Segments = Seg(text) },
                    "divider" => new DocBlock { Kind = DocBlockKind.Divider },
                    "image" => new DocBlock
                    {
                        Kind = DocBlockKind.Image, Segments = Seg(text),
                        PlaceholderNote = "飞书图片需在原页面查看",
                    },
                    "grid" or "grid_column" or "synced_source" or "synced_block" => null,
                    _ => text.Length > 0
                        ? new DocBlock { Kind = DocBlockKind.Text, Segments = Seg(text) } : null,
                };
                if (block is not null && (block.Kind == DocBlockKind.Divider
                    || block.Kind == DocBlockKind.Image || text.Length > 0))
                    result.Add(block);
            }
            if (result.Count == 0) return null;
            title ??= OgTitle(html) ?? "飞书文档";
            return new DocDocument
            {
                Title = title,
                Summary = FirstSummary(result),
                Blocks = result,
            };
        }
        catch (Exception) { return null; }

        static List<DocSegment> Seg(string text)
            => text.Length > 0 ? new List<DocSegment> { new(text) } : new List<DocSegment>();
    }

    private static string? OgTitle(string html)
    {
        var m = System.Text.RegularExpressions.Regex.Match(html,
            "og:title[\"'][^>]*content=[\"']([^\"']*)[\"']");
        return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
    }

    private static string FeishuText(JsonElement data)
    {
        if (Obj(data, "text") is not { } text) return "";
        if (Obj(text, "initialAttributedTexts") is not { } iat) return "";
        if (!iat.TryGetProperty("text", out var map) || map.ValueKind != JsonValueKind.Object) return "";
        var sb = new StringBuilder();
        foreach (var e in map.EnumerateObject().OrderBy(e => e.Name))
            if (e.Value.ValueKind == JsonValueKind.String) sb.Append(e.Value.GetString());
        return sb.ToString().Trim();
    }

    /// <summary>从 start 处的 { 起按括号平衡（跳字符串）截完整 JSON 对象。</summary>
    private static string? ExtractBalancedJson(string s, int start)
    {
        var depth = 0; var inStr = false; var esc = false;
        for (var i = start; i < s.Length; i++)
        {
            var c = s[i];
            if (inStr)
            {
                if (esc) esc = false;
                else if (c == '\\') esc = true;
                else if (c == '"') inStr = false;
                continue;
            }
            if (c == '"') inStr = true;
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return s[start..(i + 1)];
        }
        return null;
    }

    // ---------------- 通用小工具 ----------------

    internal static string PlainSegments(IReadOnlyList<DocSegment> segments)
        => string.Concat(segments.Select(s => s.Text)).Trim();

    private static string FirstSummary(IReadOnlyList<DocBlock> blocks)
    {
        foreach (var b in blocks)
        {
            if (b.Kind is DocBlockKind.Text or DocBlockKind.Callout or DocBlockKind.Quote
                && b.PlainText.Trim().Length > 0)
                return b.PlainText.Trim();
            var nested = FirstSummary(b.Children);
            if (nested.Length > 0) return nested;
        }
        return "";
    }

    private static string? Str(JsonElement el, string name)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v)
           && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonElement? Obj(JsonElement el, string name)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v)
           && v.ValueKind == JsonValueKind.Object ? v : null;

    private static bool Truthy(JsonElement el, string name)
        => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
