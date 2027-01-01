using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 本地 MCP（2026-12-18 设计+最小可用）：开发者隐藏区开关，仅绑定 127.0.0.1 回环，
/// 本机 agent 先用应用内生成的 6 位配对码换 Bearer token（作用域 read/write/dangerous 分开授权）。
/// 工具：读帖/读评论/发帖（flair）/评论 + 危险操作（删帖/置顶/精华/创建板块/设管理员）。
/// 危险操作单独授权：需 dangerous 作用域，且每次调用先生成待确认项，用户在开发者页批准后
/// 带 confirmation_id 再次调用才执行。AI 发布强制尾注标识 + 默认 AI flair，限频防刷。
/// 协议：MCP JSON-RPC 2.0（initialize/tools/list/tools/call），POST /mcp；配对 POST /pair。
/// </summary>
public sealed class LocalMcpServer
{
public const int Port = 8765;
public const string AiFooter = "\n\n🤖 AI 标识：本内容由 AI 通过本地 MCP 发布。";

private readonly AppServices _app;
private HttpListener? _listener;
private CancellationTokenSource? _cts;
public bool IsRunning => _listener?.IsListening == true;

// 配对码（内存，5 分钟有效，一次性）
private string? _pairingCode;
private DateTimeOffset _pairingExpiry;
private string _pendingScopes = "read,write";

public sealed record PendingConfirmation(string Id, string Tool, string Summary, string ArgsJson,
DateTimeOffset ExpiresAt, bool Approved);
private readonly Dictionary<string, PendingConfirmation> _pending = new();
private readonly object _lock = new();
public IReadOnlyList<PendingConfirmation> Pending
{
get { lock (_lock) return _pending.Values.Where(p => p.ExpiresAt > DateTimeOffset.Now).ToList();}
}

// 限频：滑动窗口时间戳
private readonly Dictionary<string, Queue<DateTimeOffset>> _rate = new();

public LocalMcpServer(AppServices app) => _app = app;

/// <summary>生成配对码（开发者页调用）；scopes 决定换到的 token 权限，dangerous 需单独勾选。</summary>
public string GeneratePairingCode(bool allowWrite, bool allowDangerous)
{
_pairingCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
_pairingExpiry = DateTimeOffset.Now.AddMinutes(5);
_pendingScopes = "read" + (allowWrite? ",write": "") + (allowDangerous? ",dangerous": "");
return _pairingCode;
}

public bool Start()
{
if (IsRunning) return true;
if (!DevOptionsGate.IsVisible) return false; // 开发者隐藏：未解锁不启动
try
{
_listener = new HttpListener();
_listener.Prefixes.Add($"http://127.0.0.1:{Port}/"); // 仅本机回环，不对外
_listener.Start();
_cts = new CancellationTokenSource();
_ = LoopAsync(_cts.Token);
return true;
}
catch { _listener = null; return false;}
}

public void Stop()
{
try { _cts?.Cancel(); _listener?.Stop(); _listener?.Close();} catch {}
_listener = null;
}

public bool ApproveConfirmation(string id)
{
lock (_lock)
{
if (!_pending.TryGetValue(id, out var p) || p.ExpiresAt <= DateTimeOffset.Now) return false;
_pending[id] = p with { Approved = true};
return true;
}
}

public void RejectConfirmation(string id) { lock (_lock) _pending.Remove(id);}

/// <summary>撤销已配对 token。</summary>
public void RevokeToken()
{
UserSettings.Current.McpTokenHash = "";
UserSettings.Current.McpScopes = "";
}

private async Task LoopAsync(CancellationToken ct)
{
while (!ct.IsCancellationRequested && _listener is { IsListening: true})
{
HttpListenerContext ctx;
try { ctx = await _listener.GetContextAsync();}
catch { break;}
_ = HandleAsync(ctx);
}
}

public async Task<string> HandleForProbeAsync(string path, string body, string? bearerToken = null)
    {
        if (path == "/pair") return Pair(body);
        if (!CheckToken("Bearer " + (bearerToken ?? ""))) return Error(null, -32001, "unauthorized: pair first");
        return await DispatchAsync(body);
    }

    private async Task HandleAsync(HttpListenerContext ctx)
{
try
{
var path = ctx.Request.Url?.AbsolutePath?? "/";
using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
var body = await reader.ReadToEndAsync();
if (path == "/pair")
{
await WriteJsonAsync(ctx, Pair(body));
return;
}
if (path!= "/mcp") { ctx.Response.StatusCode = 404; ctx.Response.Close(); return;}
var auth = ctx.Request.Headers["Authorization"]?? "";
if (!CheckToken(auth)) { ctx.Response.StatusCode = 401; await WriteJsonAsync(ctx, Error(null, -32001, "unauthorized: pair first")); return;}
await WriteJsonAsync(ctx, await DispatchAsync(body));
}
catch (Exception ex)
{
try { await WriteJsonAsync(ctx, Error(null, -32603, ex.Message));} catch {}
}
}

private string Pair(string body)
{
try
{
using var doc = JsonDocument.Parse(body);
var code = doc.RootElement.TryGetProperty("code", out var c)? c.GetString(): null;
if (code is null || _pairingCode is null || code!= _pairingCode || DateTimeOffset.Now > _pairingExpiry)
return Error(null, -32001, "invalid or expired pairing code");
_pairingCode = null; // 一次性
var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
UserSettings.Current.McpTokenHash = Hash(token);
UserSettings.Current.McpScopes = _pendingScopes;
return JsonSerializer.Serialize(new { token, scopes = _pendingScopes.Split(','), endpoint = $"http://127.0.0.1:{Port}/mcp"});
}
catch (Exception ex) { return Error(null, -32700, ex.Message);}
}

private static string Hash(string token) =>
Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

private bool CheckToken(string auth)
{
var stored = UserSettings.Current.McpTokenHash;
return stored.Length > 0 && auth.StartsWith("Bearer ", StringComparison.Ordinal)
&& CryptographicOperations.FixedTimeEquals(
Encoding.UTF8.GetBytes(Hash(auth[7..].Trim())), Encoding.UTF8.GetBytes(stored));
}

private bool HasScope(string scope) =>
UserSettings.Current.McpScopes.Split(',').Contains(scope);

private bool RateOk(string category, int limitPerMinute)
{
lock (_lock)
{
if (!_rate.TryGetValue(category, out var q)) _rate[category] = q = new Queue<DateTimeOffset>();
var cutoff = DateTimeOffset.Now.AddMinutes(-1);
while (q.Count > 0 && q.Peek() < cutoff) q.Dequeue();
if (q.Count >= limitPerMinute) return false;
q.Enqueue(DateTimeOffset.Now);
return true;
}
}

private async Task<string> DispatchAsync(string body)
{
using var doc = JsonDocument.Parse(body);
var root = doc.RootElement;
var id = root.TryGetProperty("id", out var idEl)? idEl.Clone(): default;
var method = root.TryGetProperty("method", out var m)? m.GetString(): null;
switch (method)
{
case "initialize":
return Result(id, new
{
protocolVersion = "2024-11-05",
capabilities = new { tools = new {}},
serverInfo = new { name = "ynhuit-local-mcp", version = "0.1.0"},
});
case "ping":
return Result(id, new {});
case "tools/list":
return Result(id, new { tools = ToolSchemas()});
case "tools/call":
var p = root.GetProperty("params");
var name = p.GetProperty("name").GetString()?? "";
var args = p.TryGetProperty("arguments", out var a)? a.Clone(): default;
var text = await CallToolAsync(name, args);
return Result(id, new { content = new[] { new { type = "text", text}}});
default:
return Error(id, -32601, "method not found: " + method);
}
}

private static object[] ToolSchemas() => new object[]
{
Tool("read_post", "读帖子全文", new { post_id = Str("帖子 id")}, new[] { "post_id"}),
Tool("read_comments", "读帖子评论", new { post_id = Str("帖子 id")}, new[] { "post_id"}),
Tool("create_post", "发帖（强制 AI 标识尾注；flair 可选，默认 AI）",
new { community = Str("板块名"), title = Str("标题"), body = Str("正文 Markdown"), flair_text = Str("标识文字（可选）"), flair_color = Str("标识颜色 #RRGGBB（可选）")},
new[] { "community", "title", "body"}),
Tool("create_comment", "评论/回复（强制 AI 标识尾注）",
new { post_id = Str("帖子 id"), parent_id = Str("父评论 id（可选）"), body = Str("评论正文")},
new[] { "post_id", "body"}),
Tool("delete_post", "删帖，需应用内确认", DangerProps(new { post_id = Str("帖子 id")}), new[] { "post_id"}),
Tool("set_sticky", "置顶/取消置顶，需应用内确认",
DangerProps(new { post_id = Str("帖子 id"), sticky = Bool("true 置顶")}), new[] { "post_id", "sticky"}),
Tool("set_essence", "精华/取消精华，需应用内确认",
DangerProps(new { post_id = Str("帖子 id"), essence = Bool("true 精华")}), new[] { "post_id", "essence"}),
Tool("create_board", "创建板块，需应用内确认",
DangerProps(new { name = Str("板块名"), description = Str("简介"), avatar_url = Str("头像 URL（必填，云湖要求）")}),
new[] { "name", "description", "avatar_url"}),
Tool("set_board_admin", "设/取消板块管理员，需应用内确认",
DangerProps(new { ba_id = Num("板块 id"), user_id = Str("用户 id"), admin = Bool("true 设管理员")}),
new[] { "ba_id", "user_id", "admin"}),
};

private static object Str(string d) => new { type = "string", description = d};
private static object Bool(string d) => new { type = "boolean", description = d};
private static object Num(string d) => new { type = "number", description = d};
private static Dictionary<string, object> DangerProps(object props)
{
var d = JsonSerializer.Deserialize<Dictionary<string, object>>(JsonSerializer.Serialize(props))!;
d["confirmation_id"] = Str("应用内批准后回填的确认 id（首次调用不填）");
return d;
}
private static object Tool(string name, string desc, object props, string[] required) => new
{
name, description = desc,
inputSchema = new { type = "object", properties = props, required},
};

private static readonly HashSet<string> DangerousTools = new()
{ "delete_post", "set_sticky", "set_essence", "create_board", "set_board_admin"};

private async Task<string> CallToolAsync(string name, JsonElement args)
{
string Arg(string k) => args.ValueKind == JsonValueKind.Object
&& args.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String? v.GetString()?? "": "";
bool ArgBool(string k) => args.ValueKind == JsonValueKind.Object
&& args.TryGetProperty(k, out var v) && v.ValueKind is JsonValueKind.True;
try
{
if (DangerousTools.Contains(name))
{
if (!HasScope("dangerous")) return "error: dangerous scope not granted at pairing";
if (!RateOk("dangerous", 5)) return "error: rate limited (dangerous 5/min)";
var confirmationId = Arg("confirmation_id");
if (string.IsNullOrEmpty(confirmationId))
{
var pending = new PendingConfirmation(
Guid.NewGuid().ToString("N")[..8], name, Summarize(name, args),
args.GetRawText(), DateTimeOffset.Now.AddMinutes(10), false);
lock (_lock) _pending[pending.Id] = pending;
return JsonSerializer.Serialize(new
{
status = "confirmation_required", confirmation_id = pending.Id,
summary = pending.Summary,
hint = "请在 Ynhuit 开发者选项 › 本地 MCP 里批准后，带 confirmation_id 再次调用",
});
}
PendingConfirmation? approved;
lock (_lock)
{
_pending.TryGetValue(confirmationId, out approved);
if (approved is { Approved: true}) _pending.Remove(confirmationId);
}
if (approved is null ||!approved.Approved || approved.ExpiresAt <= DateTimeOffset.Now)
return "error: confirmation not approved or expired";
return await ExecuteDangerousAsync(name, args);
}

var isWrite = name is "create_post" or "create_comment";
if (isWrite &&!HasScope("write")) return "error: write scope not granted at pairing";
if (!RateOk(isWrite? "write": "read", isWrite? 10: 60))
return $"error: rate limited ({(isWrite? "write 10": "read 60")}/min)";

switch (name)
{
case "read_post":
{
var post = await _app.Data.Feed.GetPostAsync(Arg("post_id"));
return JsonSerializer.Serialize(new
{
post.Id, post.Title, body = post.BodyNoFlair, author = post.Author,
board = post.Subynhuit, score = post.Score, comments = post.CommentCount,
flair = post.EffectiveFlair?.Text,
});
}
case "read_comments":
{
var comments = await _app.Data.Feed.GetCommentsAsync(Arg("post_id"));
return JsonSerializer.Serialize(Flatten(comments).Select(c => new
{ c.Id, c.ParentId, author = c.Author, body = c.Body, score = c.Score}));
}
case "create_post":
{
var flairText = Arg("flair_text");
var (r, g, b) = FlairCodec.ParseHex(
string.IsNullOrEmpty(Arg("flair_color"))? "#006CE0": Arg("flair_color"));
var flair = new PostFlair(string.IsNullOrEmpty(flairText)? "AI": flairText, r, g, b);
if (!FlairCodec.IsValidText(flair.Text)) return "error: flair text too long (75 counted units)";
var body = FlairCodec.Attach(Arg("body") + AiFooter, flair);
var post = await _app.Data.Compose.CreatePostAsync(new CreatePostRequest
{
Community = Arg("community"), Title = Arg("title"), Body = body, IsMarkdown = true,
});
return JsonSerializer.Serialize(new { status = "created", post_id = post.Id, flair = flair.Text});
}
case "create_comment":
{
var parent = Arg("parent_id");
var comment = await _app.Data.Interactions.SubmitCommentAsync(
Arg("post_id"), string.IsNullOrEmpty(parent)? null: parent, Arg("body") + AiFooter);
return JsonSerializer.Serialize(new { status = "created", comment_id = comment.Id});
}
default:
return "error: unknown tool " + name;
}
}
catch (Exception ex) { return "error: " + ex.Message;}

static IEnumerable<CommentDto> Flatten(IEnumerable<CommentDto> list)
{
foreach (var c in list)
{
yield return c;
foreach (var r in Flatten(c.Replies)) yield return r;
}
}
}

private string Summarize(string tool, JsonElement args)
{
string Arg(string k) => args.TryGetProperty(k, out var v)? v.ToString(): "";
return tool switch
{
"delete_post" => $"删帖 {Arg("post_id")}",
"set_sticky" => $"{(Arg("sticky") == "True"? "置顶": "取消置顶")}帖子 {Arg("post_id")}",
"set_essence" => $"{(Arg("essence") == "True"? "设精华": "取消精华")}帖子 {Arg("post_id")}",
"create_board" => $"创建板块「{Arg("name")}」",
"set_board_admin" => $"{(Arg("admin") == "True"? "设": "取消")}板块 {Arg("ba_id")} 管理员 {Arg("user_id")}",
_ => tool,
};
}

private async Task<string> ExecuteDangerousAsync(string name, JsonElement args)
{
string Arg(string k) => args.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String? v.GetString()?? "": "";
bool ArgBool(string k) => args.TryGetProperty(k, out var v) && v.ValueKind is JsonValueKind.True;
switch (name)
{
case "delete_post":
await _app.Data.Interactions.DeletePostAsync(Arg("post_id"));
return JsonSerializer.Serialize(new { status = "deleted", post_id = Arg("post_id")});
case "set_sticky":
{
var post = await _app.Data.Feed.GetPostAsync(Arg("post_id"));
if (post.IsStickied!= ArgBool("sticky"))
await _app.Data.Moderation.ModeratePostAsync(Arg("post_id"),
new ModActionRequest(ArgBool("sticky")? ModActions.Sticky: ModActions.Unsticky, null, false));
return JsonSerializer.Serialize(new { status = "ok", sticky = ArgBool("sticky")});
}
case "set_essence":
{
var post = await _app.Data.Feed.GetPostAsync(Arg("post_id"));
var now = await _app.Data.Communities.SetPostEssenceAsync(post, ArgBool("essence"));
return JsonSerializer.Serialize(new { status = "ok", essence = now});
}
case "create_board":
{
var info = await _app.Data.Communities.CreateCommunityAsync(new CreateCommunityRequest(
Arg("name"), Arg("description"), "public", false, new List<string>(), Arg("avatar_url")));
return JsonSerializer.Serialize(new { status = "created", board = info.Name});
}
case "set_board_admin":
{
var baId = args.TryGetProperty("ba_id", out var b)? (long)b.GetDouble(): 0;
await _app.Data.Communities.SetBaManagerAsync(baId, Arg("user_id"), ArgBool("admin")? 2: 0);
return JsonSerializer.Serialize(new { status = "ok", ba_id = baId, admin = ArgBool("admin")});
}
default:
return "error: unknown dangerous tool " + name;
}
}

private static string Result(JsonElement id, object result) =>
JsonSerializer.Serialize(new { jsonrpc = "2.0", id = IdValue(id), result});

private static string Error(JsonElement? id, int code, string message) =>
JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id is {} i? IdValue(i): null, error = new { code, message}});

private static object? IdValue(JsonElement id) => id.ValueKind switch
{
JsonValueKind.Number => id.GetDouble(),
JsonValueKind.String => id.GetString(),
_ => null,
};

private static async Task WriteJsonAsync(HttpListenerContext ctx, string json)
{
var bytes = Encoding.UTF8.GetBytes(json);
ctx.Response.ContentType = "application/json; charset=utf-8";
ctx.Response.ContentLength64 = bytes.Length;
await ctx.Response.OutputStream.WriteAsync(bytes);
ctx.Response.Close();
}
}
