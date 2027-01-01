// 云湖账户登录（Ynhuit 里唯一登录方式，叫“云湖账户登录”）。
// 流程：
//   手机号：StartPhoneAsync 取图片验证码 → SendPhoneCodeAsync（解法 + captcha id → 发短信）
//           → VerifyPhoneAsync（短信码 → token；未注册手机号的注册接口未公开，暂未开放）
//   邮箱：只有邮箱 + 密码登录（email-login），没有邮箱注册、没有邮箱验证码登录。
// token 说明：云湖没有 refresh 接口，token 过期时间未知；会话的 RefreshToken / ExpiresIn 始终为 null，
// 所以 AuthServiceBase 的刷新逻辑自然不触发——token 失效时接口返回 -101（按 401 走），
// GetMeAsync 校验失败后清会话回登录页。token 只存在内存和 session.json，不写进任何其他文件。
using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;
using Ynhuit.Services.Data;
using Ynhuit.Services.Data.Http;

namespace Ynhuit.Services.Auth;

public sealed class YunhuAuthService : AuthServiceBase
{
    private readonly YunhuApiClient _client;
    private string _phone = "";
    private string _captchaId = "";

    public YunhuAuthService(YunhuApiClient client, ISessionStore store) : base(store)
    {
        _client = client;
        // 启动时从已存会话恢复 token 与身份；之后会话每次变化（登录 / 退出 / 隐身 / 换账户）都同步。
        // 身份必须一起恢复：以前只恢复 token，CurrentUserId 冷启动为 null，
        // 首页磁盘缓存按账号校验时对不上被整份丢弃，接口一抖就只剩“加载失败”。
        SyncClientIdentity();
        SessionChanged += (_, _) => SyncClientIdentity();
    }

    private void SyncClientIdentity()
    {
        _client.SetToken(Session?.AccessToken);
        var account = Session?.Account;
        _client.CurrentUserId = account is not null && long.TryParse(account.Id, out var uid) && uid > 0 ? uid : null;
        _client.CurrentUserName = string.IsNullOrWhiteSpace(account?.Name) ? null : account.Name;
        _client.CurrentUserAvatar = string.IsNullOrWhiteSpace(account?.Avatar) ? null : account.Avatar;
    }

    private static ApiException Unsupported() => new(HttpCompat.PendingMessage, 501, null, "unsupported");

    public override Task<AuthResponse> SignInWithGoogleAsync(string idToken, bool optIn, CancellationToken ct = default) =>
        Task.FromException<AuthResponse>(Unsupported());

    // ---- 手机号验证码登录 ----
    public override async Task<VerificationChallenge> StartPhoneAsync(string phone, CancellationToken ct = default)
    {
        _phone = NormalizePhone(phone);
        var resp = await _client.GetCaptchaAsync(ct).ConfigureAwait(false);
        var data = resp["data"] as JsonObject ?? throw new ApiException("获取验证码失败", 0, null, "yunhu_captcha");
        var id = YunhuJson.GetStr(data, "id");
        var b64 = YunhuJson.GetStr(data, "b64s");
        if (id.Length == 0 || b64.Length == 0) throw new ApiException("获取验证码失败", 0, null, "yunhu_captcha");
        _captchaId = id;
        return new VerificationChallenge
        {
            ChallengeId = id,
            MaskedTarget = MaskPhone(_phone),
            CodeLength = 6,
            CaptchaPng = CaptchaImage.Decode(b64),
            CaptchaId = id,
        };
    }

    public override async Task<VerificationChallenge> SendPhoneCodeAsync(string challengeId, string captcha, CancellationToken ct = default)
    {
        await _client.GetVerificationCodeAsync(_phone, captcha, challengeId, ct).ConfigureAwait(false);
        return new VerificationChallenge { ChallengeId = challengeId, MaskedTarget = MaskPhone(_phone), CodeLength = 6 };
    }

    public override async Task<AuthResponse> VerifyPhoneAsync(string challengeId, string code, bool marketingOptIn, CancellationToken ct = default)
    {
        JsonObject resp;
        try
        {
            resp = await _client.VerificationLoginAsync(_phone, code, ct).ConfigureAwait(false);
        }
        catch (ApiException e) when (e.Message.Contains("注册", StringComparison.Ordinal))
        {
            // 注册接口未公开：未注册手机号暂未开放注册，明示而不是假装登录成功。
            throw new ApiException("该手机号尚未注册，注册暂未开放。", 501, null, "unsupported");
        }
        var token = TokenOf(resp);
        var account = await BuildAccountAsync(token, _phone, ct).ConfigureAwait(false);
        return Accept(new AuthResponse { AccessToken = token, RefreshToken = null, ExpiresIn = null, Account = account, IsNewUser = false });
    }

    // ---- 邮箱密码登录（云湖没有邮箱注册、没有邮箱验证码登录）----
    public override Task<VerificationChallenge> StartEmailAsync(string email, bool optIn, CancellationToken ct = default) =>
        Task.FromException<VerificationChallenge>(new ApiException("云湖没有邮箱验证码登录，请用邮箱密码登录。", 501, null, "unsupported"));

    public override Task<AuthResponse> VerifyEmailAsync(string id, string code, bool optIn, CancellationToken ct = default) =>
        Task.FromException<AuthResponse>(new ApiException("云湖没有邮箱验证码登录，请用邮箱密码登录。", 501, null, "unsupported"));

    public override async Task<AuthResponse> SignInWithPasswordAsync(string usernameOrEmail, string password, CancellationToken ct = default)
    {
        var login = usernameOrEmail.Trim();
        if (!login.Contains('@'))
            throw new ApiException("云湖登录请用邮箱（或用手机号验证码登录）。", 400, null, "invalid_login");
        var resp = await _client.EmailLoginAsync(login, password, ct).ConfigureAwait(false);
        var token = TokenOf(resp);
        var account = await BuildAccountAsync(token, login, ct).ConfigureAwait(false);
        return Accept(new AuthResponse { AccessToken = token, RefreshToken = null, ExpiresIn = null, Account = account, IsNewUser = false });
    }

    /// <summary>邮箱注册：云湖没有这个接口。注册入口是手机号验证码登录（首次验证自动注册）。</summary>
    public override Task<AuthResponse> RegisterAsync(string username, string email, string password, CancellationToken ct = default) =>
        Task.FromException<AuthResponse>(new ApiException("请用手机号验证码登录，首次登录会自动注册。", 501, null, "unsupported"));

    protected override Task<AuthResponse> RefreshCoreAsync(string refreshToken, CancellationToken ct) =>
        Task.FromException<AuthResponse>(Unsupported());   // 云湖没有 refresh 接口；RefreshToken 恒为 null，本来也不会调到这里

    protected override Task SignOutCoreAsync(AuthSession session, CancellationToken ct) =>
        Task.CompletedTask;   // 只清本地会话（云湖 logout 接口只在第三方文档里，未验证）

    // ---- 内部 ----
    private static string TokenOf(JsonObject resp)
    {
        var token = resp["data"] is JsonObject d ? YunhuJson.GetStr(d, "token") : "";
        if (token.Length == 0) throw new ApiException("登录失败：服务器没有返回 token", 0, null, "yunhu_no_token");
        return token;
    }

    /// <summary>
    /// 登录成功后立刻拉一次 /v1/user/info 拿真实昵称和 id 作会话账户。
    /// info 解析失败（proto）就用邮箱/手机号作名，资料在 GetMeAsync 里再试——
    /// 启动刷新（RefreshMeAsync）不再按名字比对丢弃，所以旧会话的名字回落也能在下次刷新时恢复。
    /// </summary>
    private async Task<AccountInfo> BuildAccountAsync(string token, string fallbackName, CancellationToken ct)
    {
        _client.SetToken(token);
        try
        {
            // token 已拿到即登录成功：资料拉取限时 10 秒，失败/超时用 fallback 账户进主页，
            // 真实资料由启动刷新后台重试，不挡登录、不误报网络失败。
            using var infoCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            infoCts.CancelAfter(TimeSpan.FromSeconds(10));
            var info = await _client.GetUserInfoAsync(infoCts.Token).ConfigureAwait(false);
            if (info is not null)
            {
                var name = YunhuJson.GetStr(info, "name");
                if (name.Length > 0)
                {
                    var uid = YunhuJson.GetLong(info, "id");
                    if (uid > 0) _client.CurrentUserId = uid;
                    _client.CurrentUserName = name;
                    var avatar = YunhuMappers.FirstNonEmpty(YunhuJson.GetStr(info, "avatar"), YunhuJson.GetStr(info, "avatarUrl"), YunhuJson.GetStr(info, "avatar_url"));
                    if (avatar.Length > 0) _client.CurrentUserAvatar = avatar;
                    return YunhuMappers.ToAccount(info);
                }
            }
        }
        catch { /* 用 fallback 账户登录 */ }
        return new AccountInfo(fallbackName, "avatar_me.png", 0, "", 0, 0);
    }

    private static string NormalizePhone(string phone)
    {
        var p = phone.Trim().Replace(" ", "").Replace("-", "");
        if (p.StartsWith("+86", StringComparison.Ordinal)) p = p[3..];
        else if (p.StartsWith("86", StringComparison.Ordinal) && p.Length == 13) p = p[2..];
        return p;
    }

    private static string MaskPhone(string phone) =>
        phone.Length == 11 ? $"{phone[..3]}****{phone[7..]}" : phone;
}
