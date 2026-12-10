using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using Duxiva.Models;

namespace Duxiva.Services.Data.Http;

/// <summary>提供登录令牌（OAuth / 自建登录）。接入登录后实现它，返回当前 Access Token。</summary>
public interface IAuthTokenProvider
{
    ValueTask<string?> GetAccessTokenAsync(CancellationToken ct = default);

    /// <summary>服务器返回 401 时调用：刷新令牌成功返回 true，请求会自动重试一次。</summary>
    ValueTask<bool> OnUnauthorizedAsync(CancellationToken ct = default) => ValueTask.FromResult(false);
}

public sealed class StaticTokenProvider(string? token) : IAuthTokenProvider
{
    public ValueTask<string?> GetAccessTokenAsync(CancellationToken ct = default) => ValueTask.FromResult(token);
}

/// <summary>
/// 轻量 REST 客户端：JSON（snake_case，与 Go 服务端一致，源生成，兼容 Android 裁剪/AOT）、Bearer 鉴权、统一错误。
/// 服务器响应约定见 docs/API.md。
/// </summary>
public sealed class ApiClient
{
    private readonly HttpClient _http;
    private readonly IAuthTokenProvider _auth;

    public ApiClient(string baseUrl, IAuthTokenProvider auth, HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _auth = auth;
    }

    public Task<T> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, path, null, type, ct);

    public Task<TRes> PostAsync<TReq, TRes>(string path, TReq body, JsonTypeInfo<TReq> reqType, JsonTypeInfo<TRes> resType, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, path, JsonContent.Create(body, reqType), resType, ct);

    /// <summary>PUT / PATCH 等带请求体且有返回值的调用。</summary>
    public Task<TRes> SendAsync<TReq, TRes>(HttpMethod method, string path, TReq body, JsonTypeInfo<TReq> reqType, JsonTypeInfo<TRes> resType, CancellationToken ct = default) =>
        SendAsync(method, path, JsonContent.Create(body, reqType), resType, ct);

    public async Task SendAsync<TReq>(HttpMethod method, string path, TReq body, JsonTypeInfo<TReq> reqType, CancellationToken ct = default)
    {
        using var res = await RawAsync(method, path, JsonContent.Create(body, reqType), ct).ConfigureAwait(false);
    }

    /// <summary>multipart/form-data 上传单个文件（字段名 file）。</summary>
    public async Task<T> UploadAsync<T>(string path, System.IO.Stream content, string fileName, string contentType,
        JsonTypeInfo<T> type, CancellationToken ct = default)
    {
        var file = new StreamContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var form = new MultipartFormDataContent { { file, "file", fileName } };
        using var res = await RawAsync(HttpMethod.Post, path, form, ct).ConfigureAwait(false);
        return await ReadAsync(res, path, type, ct).ConfigureAwait(false);
    }

    public async Task SendAsync(HttpMethod method, string path, CancellationToken ct = default)
    {
        using var res = await RawAsync(method, path, null, ct).ConfigureAwait(false);
    }

    /// <summary>用指定的 Access Token 发无请求体的调用（POST /auth/logout：本地会话已清空，仍要带旧令牌通知服务端）。</summary>
    public async Task SendWithTokenAsync(HttpMethod method, string path, string accessToken, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(method, path.TrimStart('/'));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { throw new ApiException(Loc.T("api.network"), 0, e); }
        using (res)
            if (!res.IsSuccessStatusCode) throw new ApiException(Loc.T("api.requestFailed", (int)res.StatusCode), (int)res.StatusCode);
    }

    /// <summary>无请求体、有返回值的调用（如 POST /media/{id}/complete、POST /communities/{name}/join）。</summary>
    public Task<T> SendAsync<T>(HttpMethod method, string path, JsonTypeInfo<T> type, CancellationToken ct = default) =>
        SendAsync(method, path, null, type, ct);

    /// <summary>把文件字节直接 PUT 到上传地址（POST /media 返回的预签名 URL，绝对地址）。不带 Bearer：预签名请求再带鉴权头会被对象存储拒绝。</summary>
    public async Task PutUploadAsync(string url, HttpContent content, System.Collections.Generic.IReadOnlyDictionary<string, string>? headers, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, new Uri(_http.BaseAddress!, url)) { Content = content };
        if (headers is not null)
            foreach (var (k, v) in headers)
                if (!req.Headers.TryAddWithoutValidation(k, v)) { content.Headers.Remove(k); content.Headers.TryAddWithoutValidation(k, v); }
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { throw new ApiException(Loc.T("api.network"), 0, e); }
        using (res)
            if (!res.IsSuccessStatusCode) throw new ApiException(Loc.T("api.uploadFailed", (int)res.StatusCode), (int)res.StatusCode);
    }

    // ---- 帖子 / 评论区分：服务端 id 是裸 UUID，投票 / 举报要按类型走 /posts/{id} 或 /comments/{id} ----
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _commentIds = new();

    /// <summary>记下评论 id（含嵌套回复）。评论列表 / 搜索 / 发评论的结果都会经过这里。</summary>
    public void RememberComments(System.Collections.Generic.IEnumerable<CommentDto>? comments)
    {
        if (comments is null) return;
        foreach (var c in comments)
        {
            if (!string.IsNullOrEmpty(c.Id)) _commentIds[c.Id] = 0;
            RememberComments(c.Replies);
        }
    }

    /// <summary>"posts/{id}" 或 "comments/{id}"：t1_ 前缀或见过的评论 id 视为评论，其余视为帖子。</summary>
    public string ThingPath(string thingId) =>
        (thingId.StartsWith("t1_", StringComparison.Ordinal) || _commentIds.ContainsKey(thingId) ? "comments/" : "posts/") + Q(thingId);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, HttpContent? content, JsonTypeInfo<T> type, CancellationToken ct)
    {
        using var res = await RawAsync(method, path, content, ct).ConfigureAwait(false);
        return await ReadAsync(res, path, type, ct).ConfigureAwait(false);
    }

    /// <summary>读成功响应：有顶层 data 时拆信封（也兼容未包裹的旧响应），列表信封的 next_cursor 填进 PagedResult。</summary>
    private static async Task<T> ReadAsync<T>(HttpResponseMessage res, string path, JsonTypeInfo<T> type, CancellationToken ct)
    {
        try
        {
            await using var s = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(s, default, ct).ConfigureAwait(false);
            var value = Unwrap(doc.RootElement, type);
            return value ?? throw new ApiException(Loc.T("api.emptyResponse", path), (int)res.StatusCode);
        }
        catch (JsonException e)
        {
            throw new ApiException(Loc.T("api.badFormat", path), (int)res.StatusCode, e);
        }
    }

    internal static T? Unwrap<T>(JsonElement root, JsonTypeInfo<T> type)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data))
            return root.Deserialize(type);                       // 未包裹的响应
        // 列表信封 {"data":[…],"next_cursor":…} 而目标是对象（PagedResult<T>）：转成 {"items":[…],"next_cursor":…}
        if (data.ValueKind == JsonValueKind.Array && type.Kind == JsonTypeInfoKind.Object)
        {
            var buf = new System.IO.MemoryStream();
            using (var w = new Utf8JsonWriter(buf))
            {
                w.WriteStartObject();
                w.WritePropertyName("items"); data.WriteTo(w);
                if (root.TryGetProperty("next_cursor", out var nc) && nc.ValueKind == JsonValueKind.String)
                    w.WriteString("next_cursor", nc.GetString());
                w.WriteEndObject();
            }
            return JsonSerializer.Deserialize(buf.ToArray(), type);
        }
        return data.Deserialize(type);
    }

    private async Task<HttpResponseMessage> RawAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        var res = await SendOnceAsync(method, path, content, ct).ConfigureAwait(false);
        if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized && await _auth.OnUnauthorizedAsync(ct).ConfigureAwait(false))
        {
            res.Dispose();
            res = await SendOnceAsync(method, path, content, ct).ConfigureAwait(false); // 刷新令牌后重试一次
        }

        if (res.IsSuccessStatusCode) return res;

        // 错误信封：{"error":{"code","message","details"}}；兼容旧格式 {"message":"…"}
        string message = Loc.T("api.requestFailed", (int)res.StatusCode);
        string? errCode = null;
        JsonElement? details = null;
        try
        {
            var raw = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (raw.Length > 0)
            {
                using var doc = JsonDocument.Parse(raw);
                var e = doc.RootElement;
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("error", out var env) && env.ValueKind == JsonValueKind.Object) e = env;
                if (e.ValueKind == JsonValueKind.Object)
                {
                    if (e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(m.GetString())) message = m.GetString()!;
                    if (e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) errCode = c.GetString();
                    if (e.TryGetProperty("details", out var d) && d.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) details = d.Clone();
                }
            }
        }
        catch { }
        var status = (int)res.StatusCode;
        res.Dispose();
        throw new ApiException(message, status, null, errCode, details);
    }

    private async Task<HttpResponseMessage> SendOnceAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        var req = new HttpRequestMessage(method, path.TrimStart('/')) { Content = content };
        var token = await _auth.GetAccessTokenAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try { return await _http.SendAsync(req, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { throw new ApiException(Loc.T("api.network"), 0, e); }
    }

    public static string Q(string s) => Uri.EscapeDataString(s);
}

public sealed class ApiError
{
    public string? Message { get; set; }
}

public sealed class VoteRequest
{
    public int Dir { get; set; }
}

public sealed class SubscribeRequest
{
    public bool Subscribed { get; set; }
}

public sealed class FavoriteRequest
{
    public bool Favorite { get; set; }
}

/// <summary>POST /posts/{id}/comments（comment.createRequest：parent_id / body）。</summary>
public sealed class CommentRequest
{
    public string? ParentId { get; set; }
    public string Body { get; set; } = "";
}

public sealed class NameAvailability
{
    public bool Available { get; set; }
}

/// <summary>所有接口用到的类型都在这里注册（源生成，无反射）。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PostDto))]
[JsonSerializable(typeof(PagedResult<PostDto>))]
[JsonSerializable(typeof(System.Collections.Generic.List<CommentDto>))]
[JsonSerializable(typeof(CommentDto))]
[JsonSerializable(typeof(AdDto))]
[JsonSerializable(typeof(CommunityInfo))]
[JsonSerializable(typeof(System.Collections.Generic.List<CommunityInfo>))]
[JsonSerializable(typeof(AccountInfo))]
[JsonSerializable(typeof(System.Collections.Generic.List<AccountInfo>))]
[JsonSerializable(typeof(System.Collections.Generic.List<TrendingItem>))]
[JsonSerializable(typeof(System.Collections.Generic.List<PopularCommunity>))]
[JsonSerializable(typeof(SearchSuggestions))]
[JsonSerializable(typeof(CreateCommunityRequest))]
[JsonSerializable(typeof(UpdateProfileRequest))]
[JsonSerializable(typeof(VoteRequest))]
[JsonSerializable(typeof(SubscribeRequest))]
[JsonSerializable(typeof(FavoriteRequest))]
[JsonSerializable(typeof(CommentRequest))]
[JsonSerializable(typeof(NameAvailability))]
[JsonSerializable(typeof(ApiError))]
[JsonSerializable(typeof(ShareLink))]
[JsonSerializable(typeof(ToggleRequest))]
[JsonSerializable(typeof(ReportRequest))]
[JsonSerializable(typeof(CreatePostRequest))]
[JsonSerializable(typeof(CrosspostParent))]
[JsonSerializable(typeof(MediaUpload))]
[JsonSerializable(typeof(AwardCatalog))]
[JsonSerializable(typeof(GiveAwardRequest))]
[JsonSerializable(typeof(CommunityAbout))]
[JsonSerializable(typeof(NotificationLevelRequest))]
[JsonSerializable(typeof(System.Collections.Generic.List<AchievementCategory>))]
[JsonSerializable(typeof(ContributionStats))]
[JsonSerializable(typeof(ProfileImageRequest))]
[JsonSerializable(typeof(ModMailRequest))]
[JsonSerializable(typeof(System.Collections.Generic.List<ReportReason>))]
[JsonSerializable(typeof(System.Collections.Generic.List<GifDto>))]
[JsonSerializable(typeof(System.Collections.Generic.List<CustomFeedDto>))]
[JsonSerializable(typeof(CustomFeedDto))]
[JsonSerializable(typeof(CreateCustomFeedRequest))]
[JsonSerializable(typeof(UserFlairOptions))]
[JsonSerializable(typeof(SetUserFlairRequest))]
[JsonSerializable(typeof(SocialLinksRequest))]
[JsonSerializable(typeof(OriginalContent))]
[JsonSerializable(typeof(AuthSession))]
[JsonSerializable(typeof(System.Collections.Generic.List<AuthSession>))]
[JsonSerializable(typeof(AuthResponse))]
[JsonSerializable(typeof(VerificationChallenge))]
[JsonSerializable(typeof(GoogleSignInRequest))]
[JsonSerializable(typeof(PhoneStartRequest))]
[JsonSerializable(typeof(VerifyCodeRequest))]
[JsonSerializable(typeof(PasswordSignInRequest))]
[JsonSerializable(typeof(EmailStartRequest))]
[JsonSerializable(typeof(RefreshRequest))]
[JsonSerializable(typeof(BotInfo))]
[JsonSerializable(typeof(System.Collections.Generic.List<BotInfo>))]
[JsonSerializable(typeof(System.Collections.Generic.List<BotToken>))]
[JsonSerializable(typeof(NewBotToken))]
[JsonSerializable(typeof(CreateBotRequest))]
[JsonSerializable(typeof(UpdateBotRequest))]
[JsonSerializable(typeof(BotStatusRequest))]
[JsonSerializable(typeof(IssueTokenRequest))]
[JsonSerializable(typeof(UpdateBotProfileRequest))]
[JsonSerializable(typeof(System.Collections.Generic.List<BotConversation>))]
[JsonSerializable(typeof(PagedResult<BotChatMessage>))]
[JsonSerializable(typeof(BotChatMessage))]
[JsonSerializable(typeof(SendBotMessageRequest))]
[JsonSerializable(typeof(BotSettings))]
[JsonSerializable(typeof(UpdateBotSettingsRequest))]
[JsonSerializable(typeof(PublicBotProfile))]
[JsonSerializable(typeof(PagedResult<PublicBotProfile>))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(ServerCreatePostRequest))]
[JsonSerializable(typeof(ServerProfileRequest))]
[JsonSerializable(typeof(ServerUpdatePostRequest))]
[JsonSerializable(typeof(ServerUpdateCommentRequest))]
[JsonSerializable(typeof(ServerReportRequest))]
[JsonSerializable(typeof(ServerMediaUploadRequest))]
[JsonSerializable(typeof(ServerCreateCommunityRequest))]
[JsonSerializable(typeof(ServerPost))]
[JsonSerializable(typeof(PagedResult<ServerPost>))]
[JsonSerializable(typeof(ServerComment))]
[JsonSerializable(typeof(System.Collections.Generic.List<ServerComment>))]
[JsonSerializable(typeof(PagedResult<ServerComment>))]
[JsonSerializable(typeof(ServerCommunity))]
[JsonSerializable(typeof(System.Collections.Generic.List<ServerCommunity>))]
[JsonSerializable(typeof(System.Collections.Generic.List<ServerMember>))]
[JsonSerializable(typeof(System.Collections.Generic.List<ServerRule>))]
[JsonSerializable(typeof(System.Collections.Generic.List<ServerPopularCommunity>))]
[JsonSerializable(typeof(ServerSuggestions))]
[JsonSerializable(typeof(ServerUser))]
[JsonSerializable(typeof(PagedResult<ServerUser>))]
[JsonSerializable(typeof(PagedResult<ServerCommunity>))]
[JsonSerializable(typeof(ServerSession))]
[JsonSerializable(typeof(ServerRegisterRequest))]
[JsonSerializable(typeof(ServerLoginRequest))]
[JsonSerializable(typeof(ServerRefreshRequest))]
[JsonSerializable(typeof(ServerNotification))]
[JsonSerializable(typeof(PagedResult<ServerNotification>))]
[JsonSerializable(typeof(ServerUnreadCount))]
[JsonSerializable(typeof(ServerReadAllRequest))]
[JsonSerializable(typeof(ServerReadAllResponse))]
[JsonSerializable(typeof(ServerNotificationSettings))]
[JsonSerializable(typeof(ServerSavedItem))]
[JsonSerializable(typeof(PagedResult<ServerSavedItem>))]
[JsonSerializable(typeof(ServerRulesRequest))]
[JsonSerializable(typeof(ServerQueueItem))]
[JsonSerializable(typeof(PagedResult<ServerQueueItem>))]
[JsonSerializable(typeof(ServerModActionRequest))]
[JsonSerializable(typeof(ServerBan))]
[JsonSerializable(typeof(PagedResult<ServerBan>))]
[JsonSerializable(typeof(ServerBanRequest))]
[JsonSerializable(typeof(ServerModLog))]
[JsonSerializable(typeof(PagedResult<ServerModLog>))]
public partial class ApiJsonContext : JsonSerializerContext;
