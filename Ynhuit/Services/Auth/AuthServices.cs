using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;
using Ynhuit.Services.Data;
using Ynhuit.Services.Data.Http;

namespace Ynhuit.Services.Auth;

/// <summary>公共部分：会话保存、事件、作为 Http 的 Token 来源（过期自动刷新）。</summary>
public abstract class AuthServiceBase : IAuthService, IAuthTokenProvider
{
    private readonly ISessionStore _store;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    protected AuthServiceBase(ISessionStore store)
    {
        _store = store;
        Session = store.Load();
        _others = store.LoadOthers().Where(o => o is { AccessToken.Length: > 0 } && Key(o) != Key(Session)).ToList();
    }

    private List<AuthSession> _others;
    private bool _addingAccount;

    /// <summary>账户唯一键：账户 id，没有时用用户名（不区分大小写）。</summary>
    protected static string Key(AuthSession? s) =>
        s?.Account is { } a ? (string.IsNullOrEmpty(a.Id) ? a.Name.ToLowerInvariant() : a.Id) : "";

    public IReadOnlyList<AuthSession> OtherSessions => _others;

    public void BeginAddAccount() => _addingAccount = IsSignedIn;

    public void SwitchAccount(string accountName)
    {
        if (IsIncognito) ExitIncognito(notify: false);
        var target = _others.FirstOrDefault(o => string.Equals(o.Account?.Name, accountName, StringComparison.OrdinalIgnoreCase));
        if (target is null) return;
        _addingAccount = false;
        _others.Remove(target);
        if (Session is { AccessToken.Length: > 0 } cur) _others.Insert(0, cur);
        _store.SaveOthers(_others);
        SetSession(target);
    }

    // ---- 隐身模式：会话只在内存里换掉，不写 ISessionStore ----
    private AuthSession? _beforeIncognito;
    private bool _refreshedInIncognito;
    public AuthSession? SessionBeforeIncognito => IsIncognito ? _beforeIncognito : null;
    public bool IsIncognito { get; private set; }

    public void EnterIncognito()
    {
        if (IsIncognito) return;
        _beforeIncognito = Session;
        _addingAccount = false;
        IsIncognito = true;
        SetSession(null, persist: false);
    }

    public void ExitIncognito() => ExitIncognito(notify: true);

    private void ExitIncognito(bool notify)
    {
        if (!IsIncognito) return;
        IsIncognito = false;
        var s = _beforeIncognito;
        _beforeIncognito = null;
        if (_refreshedInIncognito) { _refreshedInIncognito = false; _store.Save(s); }
        if (notify) SetSession(s, persist: false);
        else Session = s;
    }

    public AuthSession? Session { get; private set; }
    public bool IsSignedIn => Session is { AccessToken.Length: > 0 };
    public event EventHandler? SessionChanged;

    protected AuthResponse Accept(AuthResponse r) => Accept(r, isSignIn: true);

    /// <param name="isSignIn">登录 / 注册（false = 刷新令牌）。「添加账户」时把旧会话留在 OtherSessions。</param>
    protected AuthResponse Accept(AuthResponse r, bool isSignIn)
    {
        if (IsIncognito && !isSignIn)
        {
            // 进入隐身前发出的刷新请求现在才回来：只更新暂存的会话，退出隐身时再写回存储
            _beforeIncognito = new AuthSession
            {
                AccessToken = r.AccessToken, RefreshToken = r.RefreshToken,
                ExpiresAt = r.ExpiresIn is { } s0 ? DateTimeOffset.UtcNow.AddSeconds(s0) : null, Account = r.Account,
            };
            _refreshedInIncognito = true;
            return r;
        }
        if (IsIncognito) ExitIncognito(notify: false);   // 隐身中登录：先恢复原会话，再按正常登录处理
        var next = new AuthSession
        {
            AccessToken = r.AccessToken,
            RefreshToken = r.RefreshToken,
            ExpiresAt = r.ExpiresIn is { } sec ? DateTimeOffset.UtcNow.AddSeconds(sec) : null,
            Account = r.Account,
        };
        if (isSignIn)
        {
            var changed = false;
            if (_addingAccount && Session is { AccessToken.Length: > 0 } cur && Key(cur) != Key(next)) { _others.Insert(0, cur); changed = true; }
            changed |= _others.RemoveAll(o => Key(o) == Key(next)) > 0;   // 重新登录已保存的账户：用新会话
            _addingAccount = false;
            if (changed) _store.SaveOthers(_others);
        }
        SetSession(next);
        return r;
    }

    protected void SetSession(AuthSession? s) => SetSession(s, persist: true);

    private void SetSession(AuthSession? s, bool persist)
    {
        Session = s;
        if (persist) _store.Save(s);
        if (s?.Account is { } a) OnActiveAccount(a);
        // 登录请求在后台线程完成（ConfigureAwait(false)），SessionChanged 的订阅者
        // 要切根页面等 UI 操作：必须回 UI 线程派发，否则跨线程抛错会被登录页
        // 误报成「网络连接失败」（token 其实已落盘，清后台重进是已登录状态）。
        // 单个订阅者抛错也不能把已成功的登录判失败，逐个隔离。
        var handlers = SessionChanged?.GetInvocationList();
        if (handlers is null) return;
        void Fire()
        {
            foreach (var h in handlers)
            {
                try { ((EventHandler)h)(this, EventArgs.Empty); }
                catch { /* 订阅者失败不回滚会话 */ }
            }
        }
        var ui = Avalonia.Threading.Dispatcher.UIThread;
        if (ui.CheckAccess()) Fire();
        else ui.Post(Fire);
    }

    /// <summary>当前账户变化（Mock 用来同步 MockStore.Me）。</summary>
    protected virtual void OnActiveAccount(AccountInfo account) { }

    public abstract Task<AuthResponse> SignInWithGoogleAsync(string idToken, bool marketingOptIn, CancellationToken ct = default);
    public abstract Task<VerificationChallenge> StartPhoneAsync(string phone, CancellationToken ct = default);
    public abstract Task<VerificationChallenge> SendPhoneCodeAsync(string challengeId, string captcha, CancellationToken ct = default);
    public abstract Task<AuthResponse> VerifyPhoneAsync(string challengeId, string code, bool marketingOptIn, CancellationToken ct = default);
    public abstract Task<VerificationChallenge> StartEmailAsync(string email, bool marketingOptIn, CancellationToken ct = default);
    public abstract Task<AuthResponse> VerifyEmailAsync(string challengeId, string code, bool marketingOptIn, CancellationToken ct = default);
    public abstract Task<AuthResponse> SignInWithPasswordAsync(string usernameOrEmail, string password, CancellationToken ct = default);
    public abstract Task<AuthResponse> RegisterAsync(string username, string email, string password, CancellationToken ct = default);
    protected abstract Task<AuthResponse> RefreshCoreAsync(string refreshToken, CancellationToken ct);
    protected abstract Task SignOutCoreAsync(AuthSession session, CancellationToken ct);

    public async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        if (Session?.RefreshToken is not { Length: > 0 } rt) return false;
        await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Session?.RefreshToken != rt) return IsSignedIn; // 其他请求已经刷新过
            try { Accept(await RefreshCoreAsync(rt, ct).ConfigureAwait(false), isSignIn: false); return true; }
            catch (ApiException e) when (e.StatusCode is 400 or 401 or 403) { SetSession(null); return false; }
        }
        finally { _refreshGate.Release(); }
    }

    public async Task SignOutAsync(CancellationToken ct = default)
    {
        if (IsIncognito) { ExitIncognito(); return; }   // 隐身中「退出」= 退出隐身，不动已保存账户
        var s = Session;
        _addingAccount = false;
        // 还有其他已保存账户：切到下一个（保持登录）；否则回到开始界面
        AuthSession? next = null;
        if (_others.Count > 0) { next = _others[0]; _others.RemoveAt(0); _store.SaveOthers(_others); }
        SetSession(next);
        if (s is null) return;
        try { await SignOutCoreAsync(s, ct).ConfigureAwait(false); } catch { /* 本地已退出，服务器失败忽略 */ }
    }

    // ---- IAuthTokenProvider ----
    public async ValueTask<string?> GetAccessTokenAsync(CancellationToken ct = default)
    {
        if (Session is { } s && s.IsExpired(TimeSpan.FromSeconds(30))) await RefreshAsync(ct).ConfigureAwait(false);
        return Session?.AccessToken;
    }

    public async ValueTask<bool> OnUnauthorizedAsync(CancellationToken ct = default) => await RefreshAsync(ct).ConfigureAwait(false);
}

/// <summary>
/// 调用服务器 auth/* 接口（见 docs/API.md「登录」）：POST /auth/register {username,email,password}（201）、
/// /auth/login {login,password}、/auth/refresh {refresh_token}，都返回 SessionDTO
/// {user, token_type, access_token, expires_in, access_expires_at, refresh_token, refresh_expires_at}；
/// POST /auth/logout 无请求体，靠 Bearer 识别会话（204）。
/// Google / 短信 / 邮件验证码登录服务端还没有：界面保留，调用直接抛「该功能暂未开放」。
/// </summary>
public sealed class HttpAuthService : AuthServiceBase
{
    private readonly ApiClient _api;
    private static ApiJsonContext J => ApiJsonContext.Default;

    /// <param name="api">不带 Token 的 ApiClient（登录接口本身不需要鉴权）。</param>
    public HttpAuthService(ApiClient api, ISessionStore store) : base(store) => _api = api;

    private static ApiException Unsupported() => new(HttpCompat.PendingMessage, 501, null, "unsupported");

    public override Task<AuthResponse> SignInWithGoogleAsync(string idToken, bool optIn, CancellationToken ct = default) =>
        Task.FromException<AuthResponse>(Unsupported());

    public override Task<VerificationChallenge> StartPhoneAsync(string phone, CancellationToken ct = default) =>
        Task.FromException<VerificationChallenge>(Unsupported());

    public override Task<VerificationChallenge> SendPhoneCodeAsync(string challengeId, string captcha, CancellationToken ct = default) =>
        Task.FromException<VerificationChallenge>(Unsupported());   // Ynhuit 服务端发短信不需要图片验证

    public override Task<AuthResponse> VerifyPhoneAsync(string id, string code, bool optIn, CancellationToken ct = default) =>
        Task.FromException<AuthResponse>(Unsupported());

    public override Task<VerificationChallenge> StartEmailAsync(string email, bool optIn, CancellationToken ct = default) =>
        Task.FromException<VerificationChallenge>(Unsupported());

    public override Task<AuthResponse> VerifyEmailAsync(string id, string code, bool optIn, CancellationToken ct = default) =>
        Task.FromException<AuthResponse>(Unsupported());

    public override async Task<AuthResponse> SignInWithPasswordAsync(string user, string password, CancellationToken ct = default) =>
        Accept(ServerMappers.ToAuth(await _api.PostAsync("auth/login", new ServerLoginRequest { Login = user.Trim(), Password = password },
            J.ServerLoginRequest, J.ServerSession, ct).ConfigureAwait(false), isNewUser: false));

    public override async Task<AuthResponse> RegisterAsync(string username, string email, string password, CancellationToken ct = default) =>
        Accept(ServerMappers.ToAuth(await _api.PostAsync("auth/register", new ServerRegisterRequest { Username = username.Trim(), Email = email.Trim(), Password = password },
            J.ServerRegisterRequest, J.ServerSession, ct).ConfigureAwait(false), isNewUser: true));

    protected override async Task<AuthResponse> RefreshCoreAsync(string refreshToken, CancellationToken ct) =>
        ServerMappers.ToAuth(await _api.PostAsync("auth/refresh", new ServerRefreshRequest { RefreshToken = refreshToken },
            J.ServerRefreshRequest, J.ServerSession, ct).ConfigureAwait(false), isNewUser: false);

    protected override Task SignOutCoreAsync(AuthSession s, CancellationToken ct) =>
        string.IsNullOrEmpty(s.AccessToken) ? Task.CompletedTask : _api.SendWithTokenAsync(HttpMethod.Post, "auth/logout", s.AccessToken, ct);
}

/// <summary>Mock：任意输入都能登录（验证码需 4~8 位数字，密码非空），返回 Mock 账户。</summary>
public sealed class MockAuthService : AuthServiceBase
{
    private readonly Func<AccountInfo> _me;
    private readonly int _latency;
    private readonly Action<AccountInfo>? _setMe;

    /// <param name="setMe">切换 / 登录其他账户时同步 MockStore.Me（让「我的」资料和信息流跟着换）。</param>
    public MockAuthService(ISessionStore store, Func<AccountInfo> me, int latencyMs, Action<AccountInfo>? setMe = null) : base(store)
    {
        _me = me;
        _latency = latencyMs;
        _setMe = setMe;
    }

    protected override void OnActiveAccount(AccountInfo account) => _setMe?.Invoke(account);

    /// <summary>按用户名找 Mock 账户；没有就现造一个新账户（注册 / 登录未知用户名）。</summary>
    private AccountInfo AccountFor(string? login)
    {
        if (string.IsNullOrWhiteSpace(login)) return _me();
        login = login.Trim();
        var name = login.Contains('@') ? login[..login.IndexOf('@')] : login;
        return MockCatalog.Accounts.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? (string.Equals(_me().Name, name, StringComparison.OrdinalIgnoreCase) ? _me()
                : new AccountInfo(name, "avatar_me.png", 1, "0 天", 0, 0) { JoinedAt = DateTimeOffset.Now });
    }

    private async Task<AuthResponse> Ok(bool isNew, CancellationToken ct, AccountInfo? account = null)
    {
        if (_latency > 0) await Task.Delay(_latency, ct);
        return Accept(new AuthResponse
        {
            AccessToken = "mock-access-" + Guid.NewGuid().ToString("N"), RefreshToken = "mock-refresh",
            ExpiresIn = 3600, Account = account ?? _me(), IsNewUser = isNew,
        });
    }

    private async Task<VerificationChallenge> Challenge(string target, CancellationToken ct)
    {
        if (_latency > 0) await Task.Delay(_latency, ct);
        return new VerificationChallenge { ChallengeId = "mock-" + Guid.NewGuid().ToString("N")[..8], MaskedTarget = target };
    }

    private static void CheckCode(string code)
    {
        if (code.Length is < 4 or > 8 || !ulong.TryParse(code, out _)) throw new ApiException("验证码不正确", 400);
    }

    public override Task<AuthResponse> SignInWithGoogleAsync(string idToken, bool optIn, CancellationToken ct = default) => Ok(false, ct);
    public override Task<VerificationChallenge> StartPhoneAsync(string phone, CancellationToken ct = default) => Challenge(phone, ct);
    public override Task<VerificationChallenge> SendPhoneCodeAsync(string challengeId, string captcha, CancellationToken ct = default) =>
        Task.FromResult(new VerificationChallenge { ChallengeId = challengeId });   // Mock 不需要图片验证，这一步不会走到
    public override Task<AuthResponse> VerifyPhoneAsync(string id, string code, bool optIn, CancellationToken ct = default) { CheckCode(code); return Ok(true, ct); }
    public override Task<VerificationChallenge> StartEmailAsync(string email, bool optIn, CancellationToken ct = default) => Challenge(email, ct);
    public override Task<AuthResponse> VerifyEmailAsync(string id, string code, bool optIn, CancellationToken ct = default) { CheckCode(code); return Ok(true, ct); }

    public override Task<AuthResponse> SignInWithPasswordAsync(string user, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(password)) throw new ApiException("请输入用户名和密码", 400);
        if (password == "wrong") throw new ApiException("invalid credentials", 401, code: "unauthenticated");   // 演示错误提示
        return Ok(false, ct, AccountFor(user));
    }

    public override Task<AuthResponse> RegisterAsync(string username, string email, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password)) throw new ApiException("请填写用户名、邮箱和密码", 400);
        if (MockCatalog.Accounts.Any(a => string.Equals(a.Name, username.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new ApiException("username is already taken", 409, code: "conflict");
        return Ok(true, ct, AccountFor(username));
    }

    protected override async Task<AuthResponse> RefreshCoreAsync(string refreshToken, CancellationToken ct)
    {
        if (_latency > 0) await Task.Delay(_latency, ct);
        return new AuthResponse { AccessToken = "mock-access-" + Guid.NewGuid().ToString("N"), RefreshToken = refreshToken, ExpiresIn = 3600, Account = Session?.Account ?? _me() };
    }
    protected override Task SignOutCoreAsync(AuthSession session, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Mock 的 Google 登录：直接返回假 ID Token。正式版在 Android 项目里实现 IGoogleSignInProvider。</summary>
public sealed class MockGoogleSignInProvider : IGoogleSignInProvider
{
    public Task<string?> GetIdTokenAsync(CancellationToken ct = default) => Task.FromResult<string?>("mock-google-id-token");
}

public sealed class MemorySessionStore(AuthSession? initial = null) : ISessionStore
{
    private AuthSession? _s = initial;
    private List<AuthSession> _others = new();
    public AuthSession? Load() => _s;
    public void Save(AuthSession? session) => _s = session;
    public List<AuthSession> LoadOthers() => _others.ToList();
    public void SaveOthers(List<AuthSession> sessions) => _others = sessions.ToList();
}

/// <summary>
/// 当前会话存到 LocalApplicationData/Ynhuit/session.json（格式不变，旧版可直接读）；
/// 「添加账户」保存的其他会话存在同目录 accounts.json（JSON 数组，旧版没有这个文件 = 只有一个账户）。
/// </summary>
public sealed class FileSessionStore : ISessionStore
{
    private readonly string _path;

    private readonly string _othersPath;

    public FileSessionStore(string? path = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "session.json");
        _othersPath = Path.Combine(Path.GetDirectoryName(_path)!, "accounts.json");
    }

    public List<AuthSession> LoadOthers()
    {
        try
        {
            return File.Exists(_othersPath)
                ? JsonSerializer.Deserialize(File.ReadAllText(_othersPath), ApiJsonContext.Default.ListAuthSession) ?? new()
                : new();
        }
        catch { return new(); }
    }

    public void SaveOthers(List<AuthSession> sessions)
    {
        try
        {
            if (sessions.Count == 0) { if (File.Exists(_othersPath)) File.Delete(_othersPath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(_othersPath)!);
            File.WriteAllText(_othersPath, JsonSerializer.Serialize(sessions, ApiJsonContext.Default.ListAuthSession));
        }
        catch { }
    }

    public AuthSession? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var text = File.ReadAllText(_path);
            AuthSession? s = null;
            try { s = JsonSerializer.Deserialize(text, ApiJsonContext.Default.AuthSession); } catch (JsonException) { }
            if (s is { AccessToken.Length: > 0 }) return s;
            // 兼容旧版 camelCase 存档（accessToken / refreshToken …）：键名转 snake_case 再读一次。
            if (JsonNode.Parse(text) is JsonObject legacy)
            {
                var old = ToSnake(legacy).Deserialize(ApiJsonContext.Default.AuthSession);
                if (old is { AccessToken.Length: > 0 }) { Save(old); return old; }
            }
            return s;
        }
        catch { return null; }
    }

    private static JsonNode? ToSnake(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Select(kv => KeyValuePair.Create(
            JsonNamingPolicy.SnakeCaseLower.ConvertName(kv.Key), ToSnake(kv.Value)))),
        JsonArray a => new JsonArray(a.Select(ToSnake).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };

    public void Save(AuthSession? session)
    {
        try
        {
            if (session is null) { if (File.Exists(_path)) File.Delete(_path); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(session, ApiJsonContext.Default.AuthSession));
        }
        catch { /* 存储失败只影响下次启动是否需要重新登录 */ }
    }
}
