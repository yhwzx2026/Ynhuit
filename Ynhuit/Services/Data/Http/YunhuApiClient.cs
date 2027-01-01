// 云湖社区 API 客户端（Ynhuit 用云湖做后端）。
// 规矩和 Ynhuit 自有后端完全不同：
//   - host 固定 https://chat-go.jwzhd.com；
//   - 鉴权是请求头 token: <原始 token>，没有 Bearer 前缀；
//   - 成功是业务码 code == 1（HTTP 200 里也可能带失败码），失败码 -101 = 未登录；
//   - 字段 camelCase，分页是数字 page/size，id 是 long。
// 逻辑与已调通的参考实现保持一致，
// 响应解析全部容错（字段缺失 / 数字变字符串都不崩），不要重新发明。
// 注意：/v1/user/info 的文档写的是 proto 格式，直接解析可能失败，调用方必须当作可空处理。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Ynhuit.Models;
using Ynhuit.Services.Data;

namespace Ynhuit.Services.Data.Http;

/// <summary>云湖响应容错读取：字段可能缺失，也可能数字写成字符串。</summary>
public static class YunhuJson
{
    public static int GetInt(JsonObject o, string name)
    {
        if (o[name] is JsonValue v)
        {
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<long>(out var l)) return (int)l;
            if (v.TryGetValue<string>(out var s) && int.TryParse(s, out var p)) return p;
        }
        return 0;
    }

    public static long GetLong(JsonObject o, string name)
    {
        if (o[name] is JsonValue v)
        {
            if (v.TryGetValue<long>(out var l)) return l;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<string>(out var s) && long.TryParse(s, out var p)) return p;
        }
        return 0;
    }

    public static string GetStr(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>id 字段：字符串或数字都可能出现，统一读成字符串。</summary>
    public static string GetIdStr(JsonObject o, string name)
    {
        if (o[name] is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)) return s;
            if (v.TryGetValue<long>(out var l)) return l.ToString();
            if (v.TryGetValue<int>(out var i)) return i.ToString();
        }
        return "";
    }

    public static string Msg(JsonObject o) => GetStr(o, "message") is { Length: > 0 } m ? m : GetStr(o, "msg");
}

/// <summary>云湖验证码图是 data URI（data:image/png;base64,...），直接解 base64 会报错，先剥前缀。</summary>
public static class CaptchaImage
{
    public static byte[] Decode(string b64s)
    {
        var raw = b64s;
        var comma = raw.IndexOf(',');
        if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma >= 0) raw = raw[(comma + 1)..];
        return Convert.FromBase64String(raw);
    }
}

// ---- 请求体（camelCase 由 YunhuJsonContext 的命名策略生成；可空字段不序列化）----
public sealed record YunhuVerificationCodeRequest(string Mobile, string Code, string Id, string Platform);
public sealed record YunhuVerificationLoginRequest(string Mobile, string Captcha, string DeviceId, string Platform);
public sealed record YunhuEmailLoginRequest(string Email, string Password, string DeviceId, string Platform);
public sealed record YunhuBaListRequest(int Typ, int Size, int Page);
public sealed record YunhuPostListRequest(int Typ, long BaId, int Size, int Page);
public sealed record YunhuPostListRecommendRequest(int Size, int Page);
public sealed record YunhuPostDetailRequest(long Id);
public sealed record YunhuCommentListRequest(long PostId, int Size, int Page);
/// <summary>楼中楼回复列表请求（Yhchat_MD3 ApiService.kt:1878 CommentReplyListRequest：commentId/size/page；
/// 响应与 comment-list 同形 CommentListResponse，data.comments 是该评论的直接回复）。</summary>
public sealed record YunhuCommentReplyListRequest(long CommentId, int Size, int Page);
public sealed record YunhuCommentRequest(long PostId, long CommentId, string Content);
public sealed record YunhuPostLikeRequest(long Id);
public sealed record YunhuPostCollectRequest(long Id);
/// <summary>打赏文章（社区文档）：postId/recvId(接受用户 ID，字符串)/amount(金币数)。</summary>
public sealed record YunhuPostRewardRequest(long PostId, string RecvId, double Amount);
/// <summary>打赏文章评论（社区文档）：postId/commentId/amount。</summary>
public sealed record YunhuCommentRewardRequest(long PostId, long CommentId, double Amount);
public sealed record YunhuBaInfoRequest(long Id);
public sealed record YunhuBaFollowRequest(long BaId, int FollowSource);
public sealed record YunhuBaUnfollowRequest(long BaId);
public sealed record YunhuBaCreateRequest(string Name, string? Avatar);
public sealed record YunhuBaManageRequest(long BaId, int VisibleRange, int PublishAuthority);
public sealed record YunhuBaManageSettingRequest(long BaId, string UserId, int UserLevel);
public sealed record YunhuBaListByCreateRequest(string UserId);
public sealed record YunhuPostCreateRequest(long BaId, string Title, string Content, int ContentType, long? GroupId = null, long? DraftId = null);
public sealed record YunhuPostEditRequest(long PostId, string Title, string Content, int ContentType);
public sealed record YunhuPostDeleteRequest(long PostId);
public sealed record YunhuMyPostListRequest(int Size, int Page);
public sealed record YunhuSearchRequest(int Typ, string Keyword, int Size, int Page);
public sealed record YunhuReportRequest(int Typ, long Id, string Content, string Url, string Reason);
public sealed record YunhuFollowerListRequest(long Id, int Size, int Page, string? MemberName = null);
public sealed record YunhuPostCollectListRequest(int Size, int Page);
public sealed record YunhuHomeSearchRequest(string Word);
public sealed record YunhuGetUserRequest(string Id);
public sealed record YunhuSetBlackListRequest(int IsAdd, string AuthorId);
public sealed record YunhuEditStickyRequest(long PostId);
public sealed record YunhuPostMoveRequest(long BaId, long Id);
public sealed record YunhuSaveUserDataRequest(string? Introduction, int? Gender, long? Birthday, string? Province, string? City, string? District, string? LocationCode);
public sealed record YunhuMsgForwardRecipient(string ChatId, int ChatType);
public sealed record YunhuMsgForwardRequest(string MsgId, int ChatType, List<YunhuMsgForwardRecipient> Receive);
public sealed record YunhuDismissNotificationRequest(string ChatId);
/// <summary>申请加好友/群聊/机器人（Yhchat_MD3 AddFriendRequest）：chatType 2=群聊。</summary>
public sealed record YunhuFriendApplyRequest(string ChatId, int ChatType, string Remark);
/// <summary>解析 yhfx 分享链接（Yhchat_MD3 ShareInfoRequest / Murexide ShareInfoRequest）。</summary>
public sealed record YunhuShareInfoRequest(string Key, string Ts);
/// <summary>生成分享链接（Yhchat_MD3 CreateShareRequest / Murexide ShareCreateRequest）。</summary>
public sealed record YunhuShareCreateRequest(string ChatId, int ChatType, string ChatName);

[JsonSerializable(typeof(YunhuVerificationCodeRequest))]
[JsonSerializable(typeof(YunhuVerificationLoginRequest))]
[JsonSerializable(typeof(YunhuEmailLoginRequest))]
[JsonSerializable(typeof(YunhuBaListRequest))]
[JsonSerializable(typeof(YunhuPostListRequest))]
[JsonSerializable(typeof(YunhuPostListRecommendRequest))]
[JsonSerializable(typeof(YunhuPostDetailRequest))]
[JsonSerializable(typeof(YunhuCommentListRequest))]
[JsonSerializable(typeof(YunhuCommentReplyListRequest))]
[JsonSerializable(typeof(YunhuCommentRequest))]
[JsonSerializable(typeof(YunhuPostLikeRequest))]
[JsonSerializable(typeof(YunhuPostCollectRequest))]
[JsonSerializable(typeof(YunhuPostRewardRequest))]
[JsonSerializable(typeof(YunhuCommentRewardRequest))]
[JsonSerializable(typeof(YunhuBaInfoRequest))]
[JsonSerializable(typeof(YunhuBaFollowRequest))]
[JsonSerializable(typeof(YunhuBaUnfollowRequest))]
[JsonSerializable(typeof(YunhuBaCreateRequest))]
[JsonSerializable(typeof(YunhuBaManageRequest))]
[JsonSerializable(typeof(YunhuBaManageSettingRequest))]
[JsonSerializable(typeof(YunhuBaListByCreateRequest))]
[JsonSerializable(typeof(YunhuPostCreateRequest))]
[JsonSerializable(typeof(YunhuPostEditRequest))]
[JsonSerializable(typeof(YunhuPostDeleteRequest))]
[JsonSerializable(typeof(YunhuMyPostListRequest))]
[JsonSerializable(typeof(YunhuSearchRequest))]
[JsonSerializable(typeof(YunhuReportRequest))]
[JsonSerializable(typeof(YunhuFollowerListRequest))]
[JsonSerializable(typeof(YunhuPostCollectListRequest))]
[JsonSerializable(typeof(YunhuHomeSearchRequest))]
[JsonSerializable(typeof(YunhuGetUserRequest))]
[JsonSerializable(typeof(YunhuSetBlackListRequest))]
[JsonSerializable(typeof(YunhuEditStickyRequest))]
[JsonSerializable(typeof(YunhuPostMoveRequest))]
[JsonSerializable(typeof(YunhuSaveUserDataRequest))]
[JsonSerializable(typeof(YunhuMsgForwardRecipient))]
[JsonSerializable(typeof(YunhuMsgForwardRequest))]
[JsonSerializable(typeof(YunhuDismissNotificationRequest))]
[JsonSerializable(typeof(YunhuFriendApplyRequest))]
[JsonSerializable(typeof(YunhuShareInfoRequest))]
[JsonSerializable(typeof(YunhuShareCreateRequest))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal sealed partial class YunhuJsonContext : JsonSerializerContext
{
}

/// <summary>
/// 云湖 HTTP 客户端：一个实例全应用共用（DataServices.Create 里建一次，传给 auth 和各 Yunhu*Service）。
/// token 由 YunhuAuthService 通过 SessionChanged 同步进来；deviceId 是持久化的随机 GUID（云湖不校验，客户端自己填）。
/// </summary>
public sealed class YunhuApiClient
{
    public const string DefaultBaseUrl = "https://chat-go.jwzhd.com";

    // gzip（P0-2）：服务端支持 gzip 但客户端从没要过，20 条全文帖子全是未压缩下载。
    // AutomaticDecompression 让 handler 自己发 Accept-Encoding 并解压；UseProxy 顺手接上
    // 设置里的开关（P2-2：以前只对 Ynhuit 自有客户端生效，没给 YunhuApiClient）。
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private string? _token;
    private readonly string _deviceId;
    private bool _baCacheWarmed;
    private bool _baFullFetchStarted;
    private readonly object _baLock = new();
    private readonly HashSet<long> _baResolveInFlight = new();
    private readonly Dictionary<long, DateTimeOffset> _baResolveNegative = new();
    private readonly SemaphoreSlim _baResolveGate = new(4);
    private readonly SemaphoreSlim _baSaveGate = new(1);
    private bool _baSaveDirty;
    /// <summary>板块缓存落盘开关：生产开；注入假 handler 的探针默认关（不污染真实缓存文件），测落盘时显式开。</summary>
    public bool PersistBaCache { get; set; }

    // 分区名 ⇄ baId 双向缓存（帖子列表里只有 baId，卡片上要显示分区名；名字查 id 给发帖/订阅用）
    private readonly Dictionary<string, long> _baIdsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, string> _baNamesById = new();
    // 分区头像缓存（帖子对象里只有 baId，没有分区头像；卡片上的分区图标靠它）
    private readonly Dictionary<long, string> _baAvatarsById = new();
    private readonly Dictionary<string, string> _baAvatarsByName = new(StringComparer.OrdinalIgnoreCase);

    // 我创建的分区 id（ba/list-by-create）：版主入口判断用；会话内只拉一次，创建成功后顺手记一个。
    private readonly HashSet<long> _myCreatedBaIds = new();
    private bool _myCreatedBaIdsLoaded;

    /// <summary>这个分区是不是我创建的（我是分区所有者 → 版主工具入口显示）。CurrentUserId 未知时返回 false（不显示）。</summary>
    public async Task<bool> IsCreatedByMeAsync(long baId, CancellationToken ct = default)
    {
        if (baId <= 0) return false;
        if (_myCreatedBaIds.Contains(baId)) return true;
        if (_myCreatedBaIdsLoaded) return false;
        if (CurrentUserId is not { } uid) return false;
        try
        {
            var r = await BaListByCreateAsync(uid.ToString(), ct).ConfigureAwait(false);
            if (r["data"] is JsonObject d && d["ba"] is JsonArray arr)
                foreach (var item in arr.OfType<JsonObject>())
                {
                    var id = YunhuJson.GetLong(item, "id");
                    if (id > 0) _myCreatedBaIds.Add(id);
                }
            _myCreatedBaIdsLoaded = true;
        }
        catch { /* 查不到就当不是：入口不显示，服务端调用时再报原话 */ }
        return _myCreatedBaIds.Contains(baId);
    }

    /// <summary>创建分区成功后记一笔：刚建好的分区立刻就是“我创建的”，不用等下次拉列表。</summary>
    public void NoteCreatedBa(long baId) { if (baId > 0) _myCreatedBaIds.Add(baId); }

    // 评论 id 集合（点赞/踩/举报要区分帖子还是评论；Ynhuit 的 ApiClient 也用同样的办法）
    private readonly HashSet<string> _commentIds = new(StringComparer.Ordinal);

    /// <summary>当前登录用户（/v1/user/info 读到后由 auth / 账户服务填；读不到就保持 null，IsMine 一律按 false）。</summary>
    public long? CurrentUserId { get; set; }
    public string? CurrentUserName { get; set; }
    public string? CurrentUserAvatar { get; set; }

    public YunhuApiClient(string? baseUrl = null, bool useSystemProxy = true, HttpMessageHandler? handler = null)
    {
        _baseUrl = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.TrimEnd('/');
        // handler 只给测试用（探针用 Unix socket 假服务端时注入）；生产调用不传，走下面这支。
        _http = handler is null
            ? new HttpClient(new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseProxy = useSystemProxy,
            })
            { Timeout = TimeSpan.FromSeconds(30) }
            : new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        _deviceId = LoadOrCreateDeviceId();
        PersistBaCache = handler is null;
        if (PersistBaCache) LoadBaCacheFromDisk();   // 上次落盘的板块名先命中，冷启动不再等 ba-list
    }

    public string DeviceId => _deviceId;

    /// <summary>当前登录 token（WebSocket 登录帧用；空 = 未登录，聊天只走 HTTP）。</summary>
    public string? Token => _token;

    public void SetToken(string? token) => _token = token;

    // ---- 登录 / 验证码 ----
    public Task<JsonObject> GetCaptchaAsync(CancellationToken ct = default) =>
        PostRawAsync("/v1/user/captcha", "{}", ct);

    public Task<JsonObject> GetVerificationCodeAsync(string mobile, string code, string id, CancellationToken ct = default) =>
        PostAsync("/v1/verification/get-verification-code",
            new YunhuVerificationCodeRequest(mobile, code, id, "android"), YunhuJsonContext.Default.YunhuVerificationCodeRequest, ct);

    public Task<JsonObject> VerificationLoginAsync(string mobile, string smsCode, CancellationToken ct = default) =>
        PostAsync("/v1/user/verification-login",
            new YunhuVerificationLoginRequest(mobile, smsCode, _deviceId, "android"), YunhuJsonContext.Default.YunhuVerificationLoginRequest, ct);

    public Task<JsonObject> EmailLoginAsync(string email, string password, CancellationToken ct = default) =>
        PostAsync("/v1/user/email-login",
            new YunhuEmailLoginRequest(email, password, _deviceId, "android"), YunhuJsonContext.Default.YunhuEmailLoginRequest, ct);

    /// <summary>轻量 token 校验：取 1 条已关注分区，code==1 说明 token 有效。401（-101）返回 false，其余异常原样抛出。</summary>
    public async Task<bool> ValidateTokenAsync(CancellationToken ct = default)
    {
        try { await BaListAsync(2, 1, 1, ct).ConfigureAwait(false); return true; }
        catch (ApiException e) when (e.StatusCode == 401) { return false; }
    }

    /// <summary>
    /// GET /v1/user/info。成功响应是 protobuf 二进制（Murexide 用 info.ADAPTER.decode，字段号见 user.proto），
    /// 不是 JSON——之前按 JSON 解析必然失败，昵称与头像只能回落到邮箱/手机号与默认占位图。
    /// 先按 JSON 试（万一服务端改回 JSON），再按 protobuf 解；都失败返回 null，调用方用已存账户兜底。
    /// </summary>
    public async Task<JsonObject?> GetUserInfoAsync(CancellationToken ct = default)
    {
        byte[] bytes;
        try { bytes = await GetRawBytesAsync("/v1/user/info", ct).ConfigureAwait(false); }
        catch { return null; }
        if (TryParseJson(bytes, out var obj))
        {
            if (obj["data"] is JsonObject d) return d;
            if (YunhuJson.GetLong(obj, "id") > 0) return obj;   // 裸用户对象（无 code 包装）
            return null;
        }
        return YunhuProto.DecodeUserInfo(bytes);
    }

    private async Task<byte[]> GetRawBytesAsync(string path, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, _baseUrl + path);
        if (_token is { Length: > 0 }) req.Headers.Add("token", _token);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    /// <summary>响应体是 JSON 对象时解析；首字节不是 '{'（protobuf 二进制、HTML 报错页等）返回 false。</summary>
    private static bool TryParseJson(byte[] bytes, out JsonObject obj)
    {
        obj = null!;
        var i = 0;
        while (i < bytes.Length && (bytes[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')) i++;
        if (i >= bytes.Length || bytes[i] != (byte)'{') return false;
        try { obj = JsonNode.Parse(bytes.AsSpan(i)) as JsonObject ?? throw new JsonException(); return true; }
        catch { return false; }
    }

    // ---- API 密钥（官方 Community API，2026-12-19 探活：GET/POST /v1/user/api-keys、
    // DELETE /v1/user/api-keys/{id}，未登录回 -101；字段名未公开，解析多名兼容）----
    public Task<JsonObject> ApiKeyListAsync(CancellationToken ct = default) =>
        GetJsonAsync("/v1/user/api-keys", ct);

    public Task<JsonObject> ApiKeyCreateAsync(string remark, CancellationToken ct = default)
    {
        var body = new JsonObject { ["name"] = remark, ["remark"] = remark, ["note"] = remark };
        return PostRawAsync("/v1/user/api-keys", body.ToJsonString(), ct);
    }

    public async Task<JsonObject> ApiKeyRevokeAsync(string id, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete,
            _baseUrl + "/v1/user/api-keys/" + Uri.EscapeDataString(id));
        if (_token is { Length: > 0 }) req.Headers.Add("token", _token);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (!TryParseJson(bytes, out var obj)) throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
        return CheckCode(obj);
    }

    // ---- 分区 ----
    public async Task<JsonObject> BaListAsync(int typ, int size, int page, CancellationToken ct = default)
    {
        // 注意：路径是 following-ba-list，第一刀写的 ba-list 并不存在（实测 404）。
        var r = await PostAsync("/v1/community/ba/following-ba-list",
            new YunhuBaListRequest(typ, size, page), YunhuJsonContext.Default.YunhuBaListRequest, ct).ConfigureAwait(false);
        RememberBas(r);
        return r;
    }

    public async Task<JsonObject> BaInfoAsync(long id, CancellationToken ct = default)
    {
        // 注意：路径是 ba/info，第一刀写的 ba-info 并不存在（实测 404）。
        var r = await PostAsync("/v1/community/ba/info",
            new YunhuBaInfoRequest(id), YunhuJsonContext.Default.YunhuBaInfoRequest, ct).ConfigureAwait(false);
        if (YunhuMappers.BaObjectFrom(r) is { } ba)
        {
            RememberBa(ba); _ = SaveBaCacheAsync();
            // ba/info 的 isFollowed 是关注态可信来源：记进缓存并广播，
            // 已显示的信息流卡片/详情立刻纠正（修已订阅仍显白色「订阅」）。
            // ba 列表（typ=1/4）的同名字段口径未实测，不在这里记，避免假 false 污染。
            if (ba["isFollowed"] is not null)
            {
                var baId = YunhuJson.GetLong(ba, "id");
                var name = YunhuJson.GetStr(ba, "name");
                var followed = YunhuJson.GetInt(ba, "isFollowed") == 1;
                if (name.Length > 0 && BoardFollowState.Note(baId > 0 ? baId : null, name, followed))
                    BoardFollowState.Broadcast(name, followed);
            }
        }
        return r;
    }

    public Task<JsonObject> BaFollowAsync(long baId, int followSource, CancellationToken ct = default) =>
        PostAsync("/v1/community/ba/user-follow-ba",
            new YunhuBaFollowRequest(baId, followSource), YunhuJsonContext.Default.YunhuBaFollowRequest, ct);

    public Task<JsonObject> BaUnfollowAsync(long baId, CancellationToken ct = default) =>
        PostAsync("/v1/community/ba/user-unfollow-ba",
            new YunhuBaUnfollowRequest(baId), YunhuJsonContext.Default.YunhuBaUnfollowRequest, ct);

    public Task<JsonObject> BaCreateAsync(string name, string? avatar, CancellationToken ct = default) =>
        // 注意：路径是 ba/create，第一刀写的 create-ba 并不存在（实测 404）。
        // avatar 为 null 时不发这个字段（WhenWritingNull）：空串可能被服务端当非法参数拒（yunhu_1100）。
        PostAsync("/v1/community/ba/create",
            new YunhuBaCreateRequest(name, avatar), YunhuJsonContext.Default.YunhuBaCreateRequest, ct);

    /// <summary>板块设置（ba/manage）：visibleRange 0=所有人可见、1=仅所有者可见；
    /// publishAuthority 0=都可发帖评论、1=仅所有者发帖任何人评论、2=仅所有者发帖评论。要求分区所有者。</summary>
    public Task<JsonObject> BaManageAsync(long baId, int visibleRange, int publishAuthority, CancellationToken ct = default) =>
        PostAsync("/v1/community/ba/manage",
            new YunhuBaManageRequest(baId, visibleRange, publishAuthority), YunhuJsonContext.Default.YunhuBaManageRequest, ct);

    /// <summary>设 / 取消板块管理员（ba/manage-setting）：userLevel 2=管理员、0=普通成员。要求分区创建者。</summary>
    public Task<JsonObject> BaManageSettingAsync(long baId, string userId, int userLevel, CancellationToken ct = default) =>
        PostAsync("/v1/community/ba/manage-setting",
            new YunhuBaManageSettingRequest(baId, userId, userLevel), YunhuJsonContext.Default.YunhuBaManageSettingRequest, ct);

    /// <summary>我创建的分区（ba/list-by-create）：data.ba[] 只有 id/name/avatar。</summary>
    public Task<JsonObject> BaListByCreateAsync(string userId, CancellationToken ct = default) =>
        PostAsync("/v1/community/ba/list-by-create",
            new YunhuBaListByCreateRequest(userId), YunhuJsonContext.Default.YunhuBaListByCreateRequest, ct);

    public Task<JsonObject> FollowerListAsync(long baId, int size, int page, string? memberName = null, CancellationToken ct = default) =>
        PostAsync("/v1/community/ba/follower-list",
            new YunhuFollowerListRequest(baId, size, page, memberName), YunhuJsonContext.Default.YunhuFollowerListRequest, ct);

    // ---- 帖子 / 评论 ----
    public Task<JsonObject> PostListAsync(long baId, int size, int page, int typ = 1, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/post-list",
            new YunhuPostListRequest(typ, baId, size, page), YunhuJsonContext.Default.YunhuPostListRequest, ct);

    public Task<JsonObject> PostListRecommendAsync(int size, int page, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/post-list-recommend",
            new YunhuPostListRecommendRequest(size, page), YunhuJsonContext.Default.YunhuPostListRecommendRequest, ct);

    public Task<JsonObject> PostDetailAsync(long id, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/post-detail",
            new YunhuPostDetailRequest(id), YunhuJsonContext.Default.YunhuPostDetailRequest, ct);

    public async Task<JsonObject> CommentListAsync(long postId, int size, int page, CancellationToken ct = default)
    {
        var r = await PostAsync("/v1/community/comment/comment-list",
            new YunhuCommentListRequest(postId, size, page), YunhuJsonContext.Default.YunhuCommentListRequest, ct).ConfigureAwait(false);
        RememberComments(r);
        return r;
    }

    /// <summary>POST /v1/community/comment/comment-reply-list（Yhchat_MD3 ApiService.kt:986 getCommentReplyList，
    /// CommunityRepository.kt:521：{commentId, size, page}；响应与 comment-list 同形，data.comments 是
    /// 该评论的直接回复，data.total 是回复总数）。补拉失败由调用方吞掉、不挡主列表。</summary>
    public async Task<JsonObject> CommentReplyListAsync(long commentId, int size, int page, CancellationToken ct = default)
    {
        var r = await PostAsync("/v1/community/comment/comment-reply-list",
            new YunhuCommentReplyListRequest(commentId, size, page), YunhuJsonContext.Default.YunhuCommentReplyListRequest, ct).ConfigureAwait(false);
        RememberComments(r);
        return r;
    }

    public Task<JsonObject> CommentAsync(long postId, long commentId, string content, CancellationToken ct = default) =>
        PostAsync("/v1/community/comment/comment",
            new YunhuCommentRequest(postId, commentId, content), YunhuJsonContext.Default.YunhuCommentRequest, ct);

    public Task<JsonObject> PostLikeAsync(long id, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/post-like",
            new YunhuPostLikeRequest(id), YunhuJsonContext.Default.YunhuPostLikeRequest, ct);

    public Task<JsonObject> PostCollectAsync(long id, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/post-collect",
            new YunhuPostCollectRequest(id), YunhuJsonContext.Default.YunhuPostCollectRequest, ct);

    public Task<JsonObject> PostRewardAsync(long postId, string recvId, double amount, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/post-reward",
            new YunhuPostRewardRequest(postId, recvId, amount), YunhuJsonContext.Default.YunhuPostRewardRequest, ct);

    public Task<JsonObject> CommentRewardAsync(long postId, long commentId, double amount, CancellationToken ct = default) =>
        PostAsync("/v1/community/comment/comment-reward",
            new YunhuCommentRewardRequest(postId, commentId, amount), YunhuJsonContext.Default.YunhuCommentRewardRequest, ct);

    public Task<JsonObject> PostCreateAsync(long baId, string title, string content, int contentType, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/create",
            new YunhuPostCreateRequest(baId, title, content, contentType), YunhuJsonContext.Default.YunhuPostCreateRequest, ct);

    public Task<JsonObject> PostEditAsync(long postId, string title, string content, int contentType, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/edit",
            new YunhuPostEditRequest(postId, title, content, contentType), YunhuJsonContext.Default.YunhuPostEditRequest, ct);

    public Task<JsonObject> PostDeleteAsync(long postId, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/delete",
            new YunhuPostDeleteRequest(postId), YunhuJsonContext.Default.YunhuPostDeleteRequest, ct);

    public Task<JsonObject> MyPostListAsync(int size, int page, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/my-post-list",
            new YunhuMyPostListRequest(size, page), YunhuJsonContext.Default.YunhuMyPostListRequest, ct);

    public Task<JsonObject> SearchAsync(int typ, string keyword, int size, int page, CancellationToken ct = default) =>
        PostAsync("/v1/community/search",
            new YunhuSearchRequest(typ, keyword, size, page), YunhuJsonContext.Default.YunhuSearchRequest, ct);

    /// <summary>按名字查分区是否存在：POST /v1/community/search typ=3（Murexide 同款），一次返回 data.posts 和 data.ba；
    /// 只返回 data.ba 里的分区名（搜索是模糊的，调用方按精确相等判重名）；结果同时进分区缓存。</summary>
    public async Task<List<string>> SearchBaNamesAsync(string keyword, CancellationToken ct = default)
    {
        var resp = await SearchAsync(3, keyword, 20, 1, ct).ConfigureAwait(false);
        RememberBas(resp);
        return YunhuMappers.ArrayFrom(resp, "ba").Select(o => YunhuJson.GetStr(o, "name")).Where(n => n.Length > 0).ToList();
    }

    public Task<JsonObject> ReportAsync(int typ, long id, string content, string url, string reason, CancellationToken ct = default) =>
        PostAsync("/v1/community/report",
            new YunhuReportRequest(typ, id, content, url, reason), YunhuJsonContext.Default.YunhuReportRequest, ct);

    /// <summary>已收藏的帖子列表。响应字段未确认：按社区接口通用形状先取 data.posts，取不到再试 data.list（见 IMPLEMENTATION.md）。</summary>
    public Task<JsonObject> PostCollectListAsync(int size, int page, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/post-collect-list",
            new YunhuPostCollectListRequest(size, page), YunhuJsonContext.Default.YunhuPostCollectListRequest, ct);

    /// <summary>首页搜索（用户 / 群组 / 机器人）：Murexide 同款，请求 {"word": …}。响应形状不稳定，解析见 YunhuMappers.ParseHomeSearchUsers。</summary>
    public Task<JsonObject> HomeSearchAsync(string word, CancellationToken ct = default) =>
        PostAsync("/v1/search/home-search",
            new YunhuHomeSearchRequest(word), YunhuJsonContext.Default.YunhuHomeSearchRequest, ct);

    /// <summary>按名字找用户 id：home-search 是模糊搜索，只认精确匹配；没有精确匹配、但结果恰好只有一个人时认那一个；
    /// 否则抛 404（Code "user_unresolved"：只是没解析到人，不等于“用户不存在”，调用方不要按不存在处理）。</summary>
    public async Task<YunhuUserHit> ResolveUserIdAsync(string username, CancellationToken ct = default)
    {
        var resp = await HomeSearchAsync(username, ct).ConfigureAwait(false);
        var users = YunhuMappers.ParseHomeSearchUsers(resp).Where(u => u.ChatType == 1).ToList();
        var hit = users.FirstOrDefault(u => string.Equals(u.Name, username, StringComparison.OrdinalIgnoreCase))
            ?? (users.Count == 1 ? users[0] : null);
        if (hit is null) throw new ApiException("未找到该用户", 404, null, "user_unresolved");
        return hit;
    }

    /// <summary>
    /// 查他人资料。响应可能是标准 {code,data,msg} JSON，也可能是 proto 式 {status:{code,msg},data} JSON，
    /// 还可能是 protobuf 二进制（user.proto 的 get_user，Murexide 同款）——三种都接：先按 JSON 试，
    /// 失败再按 protobuf 解；字段可能是 camelCase 也可能是 snake_case，映射时两边都试（见 ToAccountFromGetUser）。
    /// </summary>
    public async Task<JsonObject> GetUserByIdAsync(string userId, CancellationToken ct = default)
    {
        // get-user 请求体是 protobuf get_user_send{id=2}（Murexide/Yhchat_MD3 双证），
        // 不是 JSON：旧实现发 JSON {"id":...} 服务端不认，他人资料（含 profile_info.introduction 简介）拉不到，
        // 主页只剩种子昵称/头像。响应同为 proto，profile_info=19、introduction=2。
        var bytes = await PostProtoBytesAsync("/v1/user/get-user",
            YunhuProto.EncodeStringField(2, userId), ct).ConfigureAwait(false);
        JsonObject obj;
        if (TryParseJson(bytes, out var parsed)) obj = parsed;
        else if (YunhuProto.DecodeGetUser(bytes) is { } decoded) obj = decoded;
        else throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
        if (obj["code"] is JsonValue cv && cv.TryGetValue<int>(out var code))
        {
            if (code == -101) throw new ApiException("登录已过期，请重新登录", 401, null, "unauthorized");
            if (code != 1) throw new ApiException(YunhuJson.Msg(obj).Length > 0 ? YunhuJson.Msg(obj) : "请求失败", 0, null, "yunhu_" + code);
        }
        else if (obj["status"] is JsonObject st)
        {
            var scode = YunhuJson.GetInt(st, "code");
            if (scode == -101) throw new ApiException("登录已过期，请重新登录", 401, null, "unauthorized");
            if (scode == 4402) throw new ApiException("用户不存在", 404, null, "not_found");
            if (scode != 1) throw new ApiException(YunhuJson.Msg(st).Length > 0 ? YunhuJson.Msg(st) : "请求失败", 0, null, "yunhu_" + scode);
        }
        if (obj["data"] is JsonObject d) return d;
        if (YunhuJson.GetLong(obj, "id") > 0) return obj;
        throw new ApiException("用户不存在", 404, null, "not_found");
    }

    /// <summary>拉黑 / 取消拉黑：POST /v1/community/set-black-list，isAdd 1=屏蔽 0=取消，authorId 是字符串（文档已确认）。</summary>
    public Task<JsonObject> SetBlackListAsync(string authorId, int isAdd, CancellationToken ct = default) =>
        PostAsync("/v1/community/set-black-list",
            new YunhuSetBlackListRequest(isAdd, authorId), YunhuJsonContext.Default.YunhuSetBlackListRequest, ct);

    /// <summary>置顶切换：POST /v1/community/posts/edit-sticky，{postId}，已置顶再调一次即取消。
    /// Yhchat_MD3 ApiService.editPostSticky/PostStickyRequest{postId} + 官方路径表双证；作者本人或板块管理员可用（canManagePost）。</summary>
    public Task<JsonObject> EditStickyAsync(long postId, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/edit-sticky",
            new YunhuEditStickyRequest(postId), YunhuJsonContext.Default.YunhuEditStickyRequest, ct);

    /// <summary>移动文章：POST /v1/community/posts/post-move，{baId:目标板块, id:帖子}。
    /// Yhchat_MD3 ApiService.movePost/MovePostRequest{baId,id} + 官方路径表双证。</summary>
    public Task<JsonObject> PostMoveAsync(long baId, long postId, CancellationToken ct = default) =>
        PostAsync("/v1/community/posts/post-move",
            new YunhuPostMoveRequest(baId, postId), YunhuJsonContext.Default.YunhuPostMoveRequest, ct);

    /// <summary>改昵称：POST /v1/user/edit-nickname，protobuf edit_nickname_send{name=3}，
    /// application/octet-stream（Murexide AuthRepository.editNickname / Yhchat_MD3 同款；
    /// 旧实现发 JSON {"name":...} 与参考客户端不一致，2026-12-13 改 proto）。</summary>
    public Task EditNicknameAsync(string name, CancellationToken ct = default) =>
        PostProtoStatusAsync("/v1/user/edit-nickname", YunhuProto.EncodeStringField(3, name), ct);

    /// <summary>改头像：POST /v1/user/edit-avatar，protobuf edit_avatar_send{url=2}（完整图片 URL），
    /// application/octet-stream（Murexide AuthRepository.editAvatar / Yhchat_MD3 UserRepository.editAvatar 同款）。</summary>
    public Task EditAvatarAsync(string url, CancellationToken ct = default) =>
        PostProtoStatusAsync("/v1/user/edit-avatar", YunhuProto.EncodeStringField(2, url), ct);

    /// <summary>取自己的资料字段（简介/性别/生日/所在地）：POST /v1/user/get-user-data，响应是 data.data 双层包装。</summary>
    public async Task<JsonObject?> GetUserDataAsync(CancellationToken ct = default)
    {
        var resp = await PostRawAsync("/v1/user/get-user-data", "{}", ct).ConfigureAwait(false);
        if (resp["data"] is JsonObject d && d["data"] is JsonObject inner) return inner;
        if (resp["data"] is JsonObject d2 && YunhuJson.GetLong(d2, "id") > 0) return d2;
        return null;
    }

    /// <summary>
    /// 存个人资料：POST /v1/user/save-user-data（JSON，字段照 Murexide SaveUserDataRequest：
    /// introduction/gender(1男2女3其他)/birthday(Unix 秒)/province/city/district/locationCode）。
    /// 本次没改的字段（null）沿用 get-user-data 现有值一起发，免得被服务端清掉；
    /// current 读不到且本次也没给的字段不发（WhenWritingNull），让服务端保留。
    /// </summary>
    public Task<JsonObject> SaveUserDataAsync(string? introduction, JsonObject? current, CancellationToken ct = default,
        int? gender = null, long? birthday = null, string? province = null, string? city = null,
        string? district = null, string? locationCode = null)
    {
        int? CurGender() => current is null ? null : YunhuJson.GetInt(current, "gender") is var g and > 0 ? g : null;
        long? CurBirthday() => current is null ? null : YunhuJson.GetLong(current, "birthday") is var b and > 0 ? b : null;
        string? CurStr(string name) => current is null ? null : YunhuJson.GetStr(current, name) is { Length: > 0 } s ? s : null;
        return PostAsync("/v1/user/save-user-data",
            new YunhuSaveUserDataRequest(
                introduction ?? CurStr("introduction"),
                gender ?? CurGender(), birthday ?? CurBirthday(),
                province ?? CurStr("province"), city ?? CurStr("city"),
                district ?? CurStr("district"), locationCode ?? CurStr("locationCode")),
            YunhuJsonContext.Default.YunhuSaveUserDataRequest, ct);
    }

    // ---- 分区缓存 ----
    // 板块总数上千，旧逻辑只拉 typ=4 第一页 100 个，100 名外的小板块缓存未命中就回落假名“云湖”
    // （2026-12-31 主板块误识别调查）。现四级：响应自带 ba 对象直接读（ToPost）→ 未命中按需
    // ba/info 补拉回填（QueueBaResolve）→ typ=4 分页拉全后台做 → 落盘持久化下次启动直接命中。
    public bool TryGetBaId(string name, out long id) { lock (_baLock) return _baIdsByName.TryGetValue(name, out id); }
    public bool TryGetBaName(long id, out string name) { lock (_baLock) return _baNamesById.TryGetValue(id, out name!); }
    public bool TryGetBaAvatar(long id, out string avatar) { lock (_baLock) return _baAvatarsById.TryGetValue(id, out avatar!); }
    public bool TryGetBaAvatar(string name, out string avatar) { lock (_baLock) return _baAvatarsByName.TryGetValue(name, out avatar!); }

    /// <summary>首次拉信息流前把分区列表第一页拉一次（typ=4 全部），让帖子卡片能显示分区名；只做一次。
    /// 第一页回来后其余页后台分页拉全（不堵首屏），拉完落盘。</summary>
    public async Task EnsureBaCacheAsync(CancellationToken ct = default)
    {
        if (_baCacheWarmed) return;
        try
        {
            var r = await BaListAsync(4, 100, 1, ct).ConfigureAwait(false);
            _baCacheWarmed = true;
            var total = r["data"] is JsonObject d ? YunhuJson.GetInt(d, "total") : 0;
            var fetched = YunhuMappers.ArrayFrom(r, "ba").Count;
            if (!_baFullFetchStarted && (total > fetched || fetched >= 100))
            {
                _baFullFetchStarted = true;
                _ = FetchRemainingBaPagesAsync(total);
            }
        }
        catch { /* 缓存失败不影响信息流，名字留空走作者头部、补拉兜底；下次调用再试 */ }
    }

    /// <summary>typ=4 其余页后台顺序拉全（页间让 150ms，不和首屏抢带宽）；失败静默停，
    /// 已拉到的照常落盘，下次启动 Ensure 再补。</summary>
    private async Task FetchRemainingBaPagesAsync(int total)
    {
        try
        {
            var fetched = 100;
            for (var page = 2; page <= 60 && (total <= 0 || fetched < total); page++)
            {
                await Task.Delay(150).ConfigureAwait(false);
                var r = await BaListAsync(4, 100, page).ConfigureAwait(false);
                var n = YunhuMappers.ArrayFrom(r, "ba").Count;
                fetched += n;
                if (n < 100) break;
            }
        }
        catch { /* 后台补全失败不影响使用 */ }
        _ = SaveBaCacheAsync();
    }

    /// <summary>帖子对象自带的 ba{id,name,avatar}（文章页 SSR 已证 post 带 ba 对象）：
    /// 直接记进缓存；此前不知道这个板块时广播回填已显示的卡片/详情。</summary>
    public void NoteEmbeddedBa(JsonObject ba)
    {
        if (RememberBa(ba)) BroadcastBaResolved(ba);
    }

    /// <summary>baId&gt;0 但缓存没名字：后台 ba/info 补拉（同 id 去重、并发封顶 4、失败负缓存 10 分钟），
    /// 拿到真名广播 BoardResolvedMessage 回填卡片/详情。映射路径只入队不等结果，不堵信息流。</summary>
    public void QueueBaResolve(long baId)
    {
        if (baId <= 0 || TryGetBaName(baId, out _)) return;
        lock (_baLock)
        {
            if (!_baResolveInFlight.Add(baId)) return;
            if (_baResolveNegative.TryGetValue(baId, out var until) && until > DateTimeOffset.UtcNow)
            { _baResolveInFlight.Remove(baId); return; }
        }
        _ = ResolveBaAsync(baId);
    }

    private async Task ResolveBaAsync(long baId)
    {
        await _baResolveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!TryGetBaName(baId, out _))
            {
                var r = await BaInfoAsync(baId).ConfigureAwait(false);
                if (YunhuMappers.BaObjectFrom(r) is { } ba && YunhuJson.GetStr(ba, "name").Length > 0)
                    BroadcastBaResolved(ba);
                else
                    lock (_baLock) _baResolveNegative[baId] = DateTimeOffset.UtcNow.AddMinutes(10);
            }
        }
        catch { lock (_baLock) _baResolveNegative[baId] = DateTimeOffset.UtcNow.AddMinutes(10); }
        finally
        {
            _baResolveGate.Release();
            lock (_baLock) _baResolveInFlight.Remove(baId);
        }
    }

    private void BroadcastBaResolved(JsonObject ba)
    {
        var id = YunhuJson.GetLong(ba, "id");
        var name = YunhuJson.GetStr(ba, "name");
        if (id <= 0 || name.Length == 0) return;
        var avatar = YunhuJson.GetStr(ba, "avatar");
        WeakReferenceMessenger.Default.Send(
            new BoardResolvedMessage(id, name, avatar.Length > 0 ? avatar : null));
    }

    /// <summary>按分区名找 baId：缓存没有就拉一次列表（全量分页后台补）；还找不到就是真没有（不要编一个 id）。</summary>
    public async Task<long> ResolveBaIdAsync(string name, CancellationToken ct = default)
    {
        if (TryGetBaId(name, out var id)) return id;
        await EnsureBaCacheAsync(ct).ConfigureAwait(false);
        if (TryGetBaId(name, out id)) return id;
        throw new ApiException("分区不存在", 404, null, "not_found");
    }

    private void RememberBas(JsonObject resp)
    {
        if (resp["data"] is not JsonObject d || d["ba"] is not JsonArray arr) return;
        var changed = false;
        foreach (var item in arr.OfType<JsonObject>()) changed |= RememberBa(item);
        if (changed) _ = SaveBaCacheAsync();
    }

    /// <returns>此前不知道这个板块的名字（新记入）时 true。</returns>
    private bool RememberBa(JsonObject item)
    {
        var id = YunhuJson.GetLong(item, "id");
        var name = YunhuJson.GetStr(item, "name");
        var avatar = YunhuJson.GetStr(item, "avatar");
        lock (_baLock)
        {
            var isNew = id > 0 && name.Length > 0 && !_baNamesById.ContainsKey(id);
            if (id > 0 && name.Length > 0) { _baIdsByName[name] = id; _baNamesById[id] = name; }
            if (avatar.Length > 0)
            {
                if (id > 0) _baAvatarsById[id] = avatar;
                if (name.Length > 0) _baAvatarsByName[name] = avatar;
            }
            return isNew;
        }
    }

    // ---- 板块缓存落盘（LocalApplicationData/Ynhuit/ba-cache.json，[{id,name,avatar}]）----
    private static string BaCachePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "ba-cache.json");

    private void LoadBaCacheFromDisk()
    {
        try
        {
            var path = BaCachePath();
            if (!File.Exists(path)) return;
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonArray arr) return;
            foreach (var item in arr.OfType<JsonObject>()) RememberBa(item);
        }
        catch { /* 缓存文件坏了当没有，网络补 */ }
    }

    private async Task SaveBaCacheAsync()
    {
        if (!PersistBaCache) return;
        // 保存进行中又来新数据：标脏，当前这轮写完再写一轮，别把最后一页丢在门外
        if (!await _baSaveGate.WaitAsync(0).ConfigureAwait(false)) { lock (_baLock) _baSaveDirty = true; return; }
        try
        {
            do
            {
                lock (_baLock) _baSaveDirty = false;
                JsonArray arr;
                lock (_baLock)
                {
                    arr = new JsonArray();
                    foreach (var (id, name) in _baNamesById)
                        arr.Add(new JsonObject
                        {
                            ["id"] = id,
                            ["name"] = name,
                            ["avatar"] = _baAvatarsById.TryGetValue(id, out var a) ? a : "",
                        });
                }
                var path = BaCachePath();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = path + ".tmp";
                await File.WriteAllTextAsync(tmp, arr.ToJsonString()).ConfigureAwait(false);
                File.Move(tmp, path, overwrite: true);
            } while (TakeBaSaveDirty());
        }
        catch { /* 落盘失败不影响使用 */ }
        finally { _baSaveGate.Release(); }
    }

    private bool TakeBaSaveDirty() { lock (_baLock) { var d = _baSaveDirty; _baSaveDirty = false; return d; } }

    public bool IsComment(string id) => _commentIds.Contains(id);

    private void RememberComments(JsonObject resp)
    {
        if (resp["data"] is not JsonObject d || d["comments"] is not JsonArray arr) return;
        foreach (var item in arr.OfType<JsonObject>()) RememberCommentTree(item);
    }

    private void RememberCommentTree(JsonObject c)
    {
        var id = YunhuJson.GetLong(c, "id");
        if (id > 0) _commentIds.Add(id.ToString());
        if (c["replies"] is JsonArray replies)
            foreach (var r in replies.OfType<JsonObject>()) RememberCommentTree(r);
    }

    // ---- 底层 ----
    private async Task<JsonObject> PostAsync<T>(string path, T body, JsonTypeInfo<T> jsonType, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(body, jsonType);
        return await PostRawAsync(path, json, ct).ConfigureAwait(false);
    }

    private async Task<JsonObject> PostRawAsync(string path, string json, CancellationToken ct) =>
        CheckCode(await PostRawNoCheckAsync(path, json, ct).ConfigureAwait(false));

    /// <summary>发 POST、只解析 JSON、不验业务码；给响应信封不是标准 {code,data,msg} 的接口用（如 /v1/user/get-user 的 proto 式 status 信封）。</summary>
    private async Task<JsonObject> PostRawNoCheckAsync(string path, string json, CancellationToken ct)
    {
        var bytes = await PostRawBytesAsync(path, json, ct).ConfigureAwait(false);
        if (!TryParseJson(bytes, out var obj)) throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
        return obj;
    }

    /// <summary>发 POST、返回原始响应字节（不解析、不验业务码）；给可能是 protobuf 二进制的接口用（/v1/user/get-user）。</summary>
    private async Task<byte[]> PostRawBytesAsync(string path, string json, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _baseUrl + path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (_token is { Length: > 0 }) req.Headers.Add("token", _token);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        // 非 200 且不是 JSON 信封（限流/网关 HTML 页）：按状态码如实抛，别伪装成“无法解析”，
        // 否则主页只剩笼统的“加载失败”，限流了都看不出来。JSON 信封照常返回给 CheckCode 报原话。
        if (!resp.IsSuccessStatusCode && !TryParseJson(bytes, out _))
        {
            var status = (int)resp.StatusCode;
            throw new ApiException(
                status == 429 ? "请求太频繁，请稍后再试" : $"请求失败（HTTP {status}）",
                status, null, "http_" + status);
        }
        return bytes;
    }

    /// <summary>发 POST（protobuf 请求体，application/octet-stream）、返回原始响应字节；给 conversation/list 这类 proto 接口用（Murexide 同款）。
    /// 非 200（Cloudflare 拦截页、网关错误等）时不把 body 当 protobuf 解：状态码 + 响应前 100 字节记进 crash.log 再抛错，
    /// 别再把 404/403 伪装成“无法解析的响应”——收件箱两个 Tab 全空白时，排障就靠这行日志。</summary>
    public async Task<byte[]> PostProtoBytesAsync(string path, byte[] proto, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _baseUrl + path)
        {
            Content = new ByteArrayContent(proto) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream") } },
        };
        // YunHuGram 同款：服务端两种格式都回（JSON / protobuf），Accept 明说要这两种。
        req.Headers.TryAddWithoutValidation("Accept", "application/json, application/x-protobuf");
        if (_token is { Length: > 0 }) req.Headers.Add("token", _token);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if ((int)resp.StatusCode != 200)
        {
            var preview = bytes.Length > 0 ? Encoding.UTF8.GetString(bytes, 0, Math.Min(100, bytes.Length)) : "";
            App.LogError("proto-http", new InvalidOperationException($"POST {path} HTTP {(int)resp.StatusCode}: {preview}"));
            throw new ApiException($"请求失败（HTTP {(int)resp.StatusCode}）", (int)resp.StatusCode, null, "http_" + (int)resp.StatusCode);
        }
        return bytes;
    }

    /// <summary>会话列表的一次返回：服务端给的行 + 服务端说的总数（total &gt; 行数 = 服务端截断了，旧会话可能没给全）。</summary>
    public sealed record ConversationListResult(List<JsonObject> Items, long Total);

    /// <summary>
    /// 会话列表：POST /v1/conversation/list，请求体为空（Content-Length: 0）。
    /// 三份第三方客户端全是空 body：Murexide 用 Wire 编 ConversationListSend{md5=""}——proto3 里空字符串是默认值，
    /// Wire 编码时省略，实际发出去就是 0 字节；YunHuGram 显式发 new byte[0]（YhConversationService.listConversationsRaw）；
    /// Yhchat_MD3 用 Retrofit @POST 无 @Body（ApiService.listConversations）。我们之前发的是 EncodeStringField(2, "")
    /// 即 12 00 两字节，是唯一发非空 body 的一家——真机上两个 Tab 全空白，改成跟三家一致的空 body。
    /// 响应是 ConversationList（protobuf，status.code==1 成功）。无 token 时回 -101。
    /// 服务端出错时可能回 JSON 信封（之前只按 protobuf 解，JSON 会报成笼统的 503“无法解析”）；
    /// total 比实际行数多时记进 crash.log（服务端截断的唯一信号，本地缓存靠它才知道自己在补漏）。
    /// </summary>
    public async Task<ConversationListResult> ConversationListAsync(CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var bytes = await PostProtoBytesAsync("/v1/conversation/list", Array.Empty<byte>(), ct).ConfigureAwait(false);
        if (bytes.Length > 0 && bytes[0] == (byte)'{')
        {
            // 服务端偶尔回 JSON 信封而不是 protobuf：code != 1 时 CheckCode 按服务端 message 原样抛；
            // code == 1 时按 JSON 解析会话列表，不再无条件抛 503（以前 JSON 成功也被报成“无法解析”）。
            if (!TryParseJson(bytes, out var jsonObj)) throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
            CheckCode(jsonObj);
            var parsed = ParseConversationListJson(jsonObj);
            App.LogText("conv-list-ok", $"json {bytes.Length}B rows={parsed.Items.Count} total={parsed.Total} {sw.ElapsedMilliseconds}ms");
            return parsed;
        }
        var obj = YunhuProto.DecodeConversationList(bytes)
            ?? throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
        if (obj["status"] is JsonObject st)
        {
            var scode = YunhuJson.GetInt(st, "code");
            if (scode == -101) throw new ApiException("登录已过期，请重新登录", 401, null, "unauthorized");
            if (scode != 1) throw new ApiException(YunhuJson.Msg(st).Length > 0 ? YunhuJson.Msg(st) : "请求失败", 0, null, "yunhu_" + scode);
        }
        var items = obj["data"] is JsonArray arr ? arr.OfType<JsonObject>().ToList() : new List<JsonObject>();
        var total = YunhuJson.GetLong(obj, "total");
        if (total > items.Count)
            App.LogError("conv-list", new InvalidOperationException($"conversation/list truncated: total={total} returned={items.Count}"));
        App.LogText("conv-list-ok", $"proto {bytes.Length}B rows={items.Count} total={total} {sw.ElapsedMilliseconds}ms");
        return new ConversationListResult(items, total);
    }

    /// <summary>会话列表的 JSON 回落：{code:1, data:[...]} 或 data:{list/conversations/items:[...]}。
    /// total 在 data.total 或根 total；行内字段 camelCase/snake_case 都认，归一化后交给 Map()。</summary>
    private static ConversationListResult ParseConversationListJson(JsonObject resp)
    {
        JsonArray? arr = null;
        long total = 0;
        if (resp["data"] is JsonArray direct) arr = direct;
        else if (resp["data"] is JsonObject d)
        {
            total = YunhuJson.GetLong(d, "total");
            if (d["list"] is JsonArray l) arr = l;
            else if (d["conversations"] is JsonArray c) arr = c;
            else if (d["items"] is JsonArray it) arr = it;
        }
        if (total <= 0) total = YunhuJson.GetLong(resp, "total");
        var items = new List<JsonObject>();
        if (arr is not null)
            foreach (var raw in arr.OfType<JsonObject>())
                items.Add(NormalizeConversationJson(raw));
        if (total > items.Count)
            App.LogError("conv-list", new InvalidOperationException($"conversation/list truncated: total={total} returned={items.Count}"));
        return new ConversationListResult(items, total);
    }

    /// <summary>把 JSON 行内字段的 camelCase 写法归一化成 snake_case（Map() 只认 snake_case；proto 解码器出的就是 snake_case）。</summary>
    private static JsonObject NormalizeConversationJson(JsonObject o)
    {
        var n = new JsonObject();
        foreach (var kv in o) n[kv.Key] = kv.Value?.DeepClone();
        foreach (var (snake, camel) in new[] { ("chat_id", "chatId"), ("chat_type", "chatType"), ("avatar_url", "avatarUrl"),
                     ("chat_content", "chatContent"), ("timestamp_ms", "timestampMs"), ("send_timestamp", "sendTimestamp"),
                     ("unread_message", "unreadMessage"), ("do_not_disturb", "doNotDisturb") })
            if (n[snake] is null && n[camel] is not null) n[snake] = n[camel]?.DeepClone();
        return n;
    }

    // ---- 私聊消息（msg.proto / chat_ws_go.proto；字段号见 YunhuProto） ----
    /// <summary>拉历史：POST /v1/msg/list-message（protobuf）。msg_id 为空取最新一页；翻页传最老一条的 msg_id。返回的顺序服务端不保证，调用方按 msg_seq 排。</summary>
    public async Task<List<JsonObject>> ListChatMessagesAsync(string chatId, int chatType, string? beforeMsgId = null, int count = 20, CancellationToken ct = default)
    {
        var bytes = await PostProtoBytesAsync("/v1/msg/list-message", YunhuProto.EncodeListMessage(beforeMsgId, chatType, chatId, count), ct).ConfigureAwait(false);
        return DecodeMsgListOrThrow(bytes);
    }

    /// <summary>按序列拉：POST /v1/msg/list-message-by-seq（protobuf）。</summary>
    public async Task<List<JsonObject>> ListChatMessagesBySeqAsync(string chatId, int chatType, long msgSeq, CancellationToken ct = default)
    {
        var bytes = await PostProtoBytesAsync("/v1/msg/list-message-by-seq", YunhuProto.EncodeListMessageBySeq(msgSeq, chatType, chatId), ct).ConfigureAwait(false);
        return DecodeMsgListOrThrow(bytes);
    }

    private static List<JsonObject> DecodeMsgListOrThrow(byte[] bytes)
    {
        if (bytes.Length > 0 && bytes[0] == (byte)'{')
        {
            if (TryParseJson(bytes, out var obj)) CheckCode(obj);
            throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
        }
        var res = YunhuProto.DecodeMsgList(bytes)
            ?? throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
        if (res.Code == -101) throw new ApiException("登录已过期，请重新登录", 401, null, "unauthorized");
        if (res.Code != 1) throw new ApiException(res.Msg.Length > 0 ? res.Msg : "请求失败", 0, null, "yunhu_" + res.Code);
        return res.Messages;
    }

    /// <summary>发 protobuf 请求、验只含 status 的响应（send/recall/edit/delete）；服务端 JSON 错误信封同样抛 ApiException。</summary>
    private async Task PostProtoStatusAsync(string path, byte[] proto, CancellationToken ct)
    {
        var bytes = await PostProtoBytesAsync(path, proto, ct).ConfigureAwait(false);
        if (bytes.Length > 0 && bytes[0] == (byte)'{')
        {
            if (TryParseJson(bytes, out var obj)) CheckCode(obj);
            throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
        }
        var (code, msg) = YunhuProto.DecodeStatus(bytes);
        if (code == -101) throw new ApiException("登录已过期，请重新登录", 401, null, "unauthorized");
        if (code != 1) throw new ApiException(msg.Length > 0 ? msg : "请求失败", 0, null, "yunhu_" + code);
    }

    /// <summary>发消息：POST /v1/msg/send-message（protobuf；msg_id 由调用方生成，服务端原样回显，靠它去重）。</summary>
    public Task SendChatMessageAsync(YunhuProto.YunhuSendMessageParams p, CancellationToken ct = default) =>
        PostProtoStatusAsync("/v1/msg/send-message", YunhuProto.EncodeSendMessage(p), ct);

    /// <summary>撤回：POST /v1/msg/recall-msg（单条）/ recall-msg-batch（多条），protobuf；Murexide 同款。</summary>
    public Task RecallChatMessagesAsync(IReadOnlyList<string> msgIds, string chatId, int chatType, CancellationToken ct = default) =>
        PostProtoStatusAsync(msgIds.Count > 1 ? "/v1/msg/recall-msg-batch" : "/v1/msg/recall-msg",
            YunhuProto.EncodeRecallMessage(msgIds, chatId, chatType), ct);

    /// <summary>编辑：POST /v1/msg/edit-message（protobuf；Murexide 同款，只改文本/markdown/html）。</summary>
    public Task EditChatMessageAsync(string msgId, string chatId, int chatType, int contentType, string text, string? quoteMsgId = null, CancellationToken ct = default) =>
        PostProtoStatusAsync("/v1/msg/edit-message", YunhuProto.EncodeEditMessage(msgId, chatId, chatType, contentType, text, quoteMsgId), ct);

    /// <summary>转发：POST /v1/msg/msg-forward（JSON；Murexide 的 createForwardMessageJson 同款：{msgId, chatType: 源会话类型, receive: [{chatId, chatType}]}）。</summary>
    public async Task ForwardChatMessageAsync(string msgId, int sourceChatType, IReadOnlyList<(string ChatId, int ChatType)> recipients, CancellationToken ct = default)
    {
        var req = new YunhuMsgForwardRequest(msgId, sourceChatType,
            recipients.Select(r => new YunhuMsgForwardRecipient(r.ChatId, r.ChatType)).ToList());
        await PostAsync("/v1/msg/msg-forward", req, YunhuJsonContext.Default.YunhuMsgForwardRequest, ct).ConfigureAwait(false);
    }

    /// <summary>会话级已读：POST /v1/conversation/dismiss-notification（JSON {chatId}；Murexide 进聊天页时调它清未读）。
    /// 普通群聊/单聊/机器人同一条（Yhchat_MD3/YunHuGram 亦然），没有单独的 mark-read 接口。</summary>
    public Task DismissConversationAsync(string chatId, CancellationToken ct = default) =>
        PostAsync("/v1/conversation/dismiss-notification", new YunhuDismissNotificationRequest(chatId),
            YunhuJsonContext.Default.YunhuDismissNotificationRequest, ct);

    /// <summary>群聊资料：POST /v1/group/info（protobuf info_send{group_id=2}；
    /// YunHuGram YhGroupService.getGroupInfo 同款）。响应解码见 YunhuProto.DecodeGroupInfo。</summary>
    public async Task<JsonObject> GroupInfoAsync(string groupId, CancellationToken ct = default)
    {
        var bytes = await PostProtoBytesAsync("/v1/group/info", YunhuProto.EncodeStringField(2, groupId), ct).ConfigureAwait(false);
        if (bytes.Length > 0 && bytes[0] == (byte)'{')
        {
            if (!TryParseJson(bytes, out var jsonObj)) throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
            return CheckCode(jsonObj);
        }
        var obj = YunhuProto.DecodeGroupInfo(bytes)
            ?? throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
        if (obj["status"] is JsonObject st)
        {
            var scode = YunhuJson.GetInt(st, "code");
            if (scode == -101) throw new ApiException("登录已过期，请重新登录", 401, null, "unauthorized");
            if (scode != 1) throw new ApiException(YunhuJson.Msg(st).Length > 0 ? YunhuJson.Msg(st) : "群信息加载失败", 0, null, "yunhu_" + scode);
        }
        return obj;
    }

    /// <summary>申请加群：POST /v1/friend/apply（JSON {chatId,chatType:2,remark}；
    /// Yhchat_MD3 ApiService.addFriend「添加好友/加入群聊/机器人」+ FriendRepository.applyFriend 同款）。</summary>
    public Task<JsonObject> FriendApplyAsync(string chatId, int chatType, string remark, CancellationToken ct = default) =>
        PostAsync("/v1/friend/apply", new YunhuFriendApplyRequest(chatId, chatType, remark),
            YunhuJsonContext.Default.YunhuFriendApplyRequest, ct);

    /// <summary>解析 yhfx 分享链接：POST /v1/share/info（JSON {key,ts} → data.share{chat_id,chat_type,chat_name,imageUrl,user_id}；
    /// Yhchat_MD3 UserRepository.getShareInfo / Murexide ShareRepository.getShareInfo 同款）。</summary>
    public Task<JsonObject> ShareInfoAsync(string key, string ts, CancellationToken ct = default) =>
        PostAsync("/v1/share/info", new YunhuShareInfoRequest(key, ts),
            YunhuJsonContext.Default.YunhuShareInfoRequest, ct);

    /// <summary>生成内部分享链接：POST /v1/share/create（JSON {chatId,chatType,chatName} →
    /// data{key,ts,shareUrl}，完整链接 shareUrl?key=&amp;ts=；Murexide ConversationDetailViewModel 拼
    /// https://yhfx.jwznb.com/share?key=&amp;ts=，Yhchat_MD3 ShareData.getFullShareUrl 同款）。</summary>
    public Task<JsonObject> ShareCreateAsync(string chatId, int chatType, string chatName, CancellationToken ct = default) =>
        PostAsync("/v1/share/create", new YunhuShareCreateRequest(chatId, chatType, chatName),
            YunhuJsonContext.Default.YunhuShareCreateRequest, ct);

    // ---- 图片上传（云湖图床） ----
    /// <summary>
    /// 图片上传（Murexide 的 QiniuUploader 同款流程，uploadType=1）：
    /// 1) GET /v1/misc/qiniu-token（token 头）拿七牛上传 token；
    /// 2) key = 文件 MD5 + 扩展名（同一文件重复上传得同一 key）；
    /// 3) multipart POST 到 https://upload-z2.qiniup.com（token/key/file 三个字段）；
    /// 4) 返回公开地址 https://chat-img.jwznb.com/{key}。
    /// 发帖时把这个地址以标准 Markdown 格式 ![](url) 嵌进 Markdown 正文，contentType=2 发出。
    /// 无 token 时第 1 步回 code=-101（已实测）。只支持图片（jpg/jpeg/png/gif/webp/bmp）。
    /// 注意：Murexide 会先问 api.qiniu.com/v4/query 拿上传域名、失败回落默认域名；
    /// 这里直接用默认域名 upload-z2.qiniup.com（Murexide 的回落值），少一次请求。
    /// </summary>
    /// <summary>七牛上传图片的完整回执（key/hash/尺寸/后缀），发私信图片消息用；发帖只用 Url，走 UploadImageAsync。</summary>
    public sealed record YunhuUploadedImage(string Key, string Url, string Hash, long FileSize, string MimeType, long Width, long Height, string FileSuffix);

    public async Task<YunhuUploadedImage> UploadChatImageAsync(Stream content, string fileName, string contentType, CancellationToken ct = default)
    {
        if (_token is not { Length: > 0 }) throw new ApiException("请先登录", 401, null, "unauthorized");
        byte[] bytes;
        using (var buf = new MemoryStream()) { await content.CopyToAsync(buf, ct).ConfigureAwait(false); bytes = buf.ToArray(); }
        var ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        if (ext is not ("jpg" or "jpeg" or "png" or "gif" or "webp" or "bmp"))
            throw new ApiException("不支持的图片格式", 400, null, "invalid");
        // 1) 拿七牛 token
        var tokenResp = await GetJsonAsync("/v1/misc/qiniu-token", ct).ConfigureAwait(false);
        var uploadToken = tokenResp["data"] is JsonObject d ? YunhuJson.GetStr(d, "token") : "";
        if (uploadToken.Length == 0) throw new ApiException("拿不到上传凭证", 503, null, "unavailable");
        // 2) key = md5.扩展名
        var key = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(bytes)).ToLowerInvariant() + "." + ext;
        // 3) 直传七牛
        using var form = new MultipartFormDataContent
        {
            { new StringContent(uploadToken), "token" },
            { new StringContent(key), "key" },
            { new ByteArrayContent(bytes) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream") } }, "file", fileName },
        };
        using var resp = await _http.PostAsync("https://upload-z2.qiniup.com", form, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new ApiException("图片上传失败", (int)resp.StatusCode, null, "upload_failed");
        JsonObject uploaded;
        try { uploaded = JsonNode.Parse(body) as JsonObject ?? throw new JsonException(); }
        catch { throw new ApiException("图片上传返回无法解析", 503, null, "unavailable"); }
        var returnedKey = YunhuJson.GetStr(uploaded, "key");
        if (returnedKey.Length == 0) throw new ApiException("图片上传失败", 503, null, "upload_failed");
        var hash = YunhuJson.GetStr(uploaded, "hash");
        var fsize = YunhuJson.GetLong(uploaded, "fsize");
        ImageDimensions.TryRead(bytes, out var w, out var h);
        var mime = string.IsNullOrWhiteSpace(contentType) ? MimeForExt(ext) : contentType;
        // 4) 公开地址
        return new YunhuUploadedImage(returnedKey, "https://chat-img.jwznb.com/" + returnedKey, hash,
            fsize > 0 ? fsize : bytes.Length, mime, w, h, ext);
    }

    private static string MimeForExt(string ext) => ext switch
    {
        "jpg" or "jpeg" => "image/jpeg",
        "png" => "image/png",
        "gif" => "image/gif",
        "webp" => "image/webp",
        "bmp" => "image/bmp",
        _ => "image/jpeg",
    };

    public async Task<string> UploadImageAsync(Stream content, string fileName, CancellationToken ct = default) =>
        (await UploadChatImageAsync(content, fileName, "", ct).ConfigureAwait(false)).Url;

    private async Task<JsonObject> GetJsonAsync(string path, CancellationToken ct)
    {
        var bytes = await GetRawBytesAsync(path, ct).ConfigureAwait(false);
        if (!TryParseJson(bytes, out var obj)) throw new ApiException("服务返回了无法解析的响应", 503, null, "unavailable");
        return CheckCode(obj);
    }

    /// <summary>code==1 才算成功；-101 是 token 失效（按 401 走）；其余按服务端 message 原样抛。</summary>
    private static JsonObject CheckCode(JsonObject resp)
    {
        var code = YunhuJson.GetInt(resp, "code");
        if (code == 1) return resp;
        var msg = YunhuJson.Msg(resp);
        if (code == -101) throw new ApiException(string.IsNullOrEmpty(msg) ? "登录已过期，请重新登录" : msg, 401, null, "unauthorized");
        throw new ApiException(string.IsNullOrEmpty(msg) ? "请求失败" : msg, 0, null, "yunhu_" + code);
    }

    private static string LoadOrCreateDeviceId()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit");
        var path = Path.Combine(dir, "yunhu-device.json");
        try
        {
            if (File.Exists(path))
            {
                var saved = File.ReadAllText(path).Trim();
                if (Guid.TryParse(saved, out _)) return saved;
            }
            var id = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, id);
            return id;
        }
        catch { return Guid.NewGuid().ToString("N"); }
    }
}
