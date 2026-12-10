using System;
using System.Threading;
using System.Threading.Tasks;
using Duxiva.Models;

namespace Duxiva.Services.Auth;

/// <summary>
/// 登录 / 注册。开始界面和登录弹窗只依赖这个接口：
/// <list type="bullet">
/// <item>Google：平台层（<see cref="IGoogleSignInProvider"/>）拿到 ID Token，交给服务器换会话；</item>
/// <item>电话：发短信验证码 → 校验；</item>
/// <item>电子邮件（注册）：发邮件验证码 → 校验；</item>
/// <item>电子邮件或用户名 + 密码（登录）。</item>
/// </list>
/// 成功后会话写入 <see cref="ISessionStore"/>，并作为 Http 接口的 Bearer Token。
/// </summary>
public interface IAuthService
{
    AuthSession? Session { get; }
    bool IsSignedIn { get; }

    /// <summary>登录、退出、刷新令牌后触发。</summary>
    event EventHandler? SessionChanged;

    Task<AuthResponse> SignInWithGoogleAsync(string idToken, bool marketingOptIn, CancellationToken ct = default);

    Task<VerificationChallenge> StartPhoneAsync(string phone, CancellationToken ct = default);

    /// <summary>
    /// 发短信验证码的第二步（云湖）：用户解完图片验证码后，把解法连同 challengeId 一起提交，服务端才发短信。
    /// 不需要图片验证的后端（Duxiva 自有 / Mock）不会走到这一步——StartPhoneAsync 直接发短信。
    /// </summary>
    Task<VerificationChallenge> SendPhoneCodeAsync(string challengeId, string captcha, CancellationToken ct = default);

    Task<AuthResponse> VerifyPhoneAsync(string challengeId, string code, bool marketingOptIn, CancellationToken ct = default);

    Task<VerificationChallenge> StartEmailAsync(string email, bool marketingOptIn, CancellationToken ct = default);
    Task<AuthResponse> VerifyEmailAsync(string challengeId, string code, bool marketingOptIn, CancellationToken ct = default);

    Task<AuthResponse> SignInWithPasswordAsync(string usernameOrEmail, string password, CancellationToken ct = default);

    /// <summary>用户名 + 邮箱 + 密码注册（服务端 POST /v1/auth/register；用户名 3-20 位字母数字_-，邮箱必填，密码 8-128 位且不同于用户名/邮箱）。</summary>
    Task<AuthResponse> RegisterAsync(string username, string email, string password, CancellationToken ct = default);

    /// <summary>用 RefreshToken 换新的 AccessToken；失败返回 false（需要重新登录）。</summary>
    Task<bool> RefreshAsync(CancellationToken ct = default);

    /// <summary>退出当前账户；还有其他已保存账户时自动切到第一个（仍是登录状态）。</summary>
    Task SignOutAsync(CancellationToken ct = default);

    // ---- 多账户（会话只存在本机，服务端无对应接口） ----

    /// <summary>本机保存的其他账户会话（不含当前）。</summary>
    System.Collections.Generic.IReadOnlyList<AuthSession> OtherSessions { get; }

    /// <summary>「添加账户」：下一次登录 / 注册成功时保留当前会话到 <see cref="OtherSessions"/>，而不是替换掉。</summary>
    void BeginAddAccount();

    /// <summary>切到某个已保存账户（按用户名）；当前账户移入 <see cref="OtherSessions"/>。</summary>
    void SwitchAccount(string accountName);

    // ---- 隐身模式（仅本机临时会话） ----

    /// <summary>隐身模式：临时的未登录浏览（请求不带 Token），<see cref="Session"/> 为 null；session.json / accounts.json 不改动。</summary>
    bool IsIncognito { get; }

    /// <summary>隐身中被暂存的原会话（账户列表里显示，点它 = 退出隐身）；不在隐身时为 null。</summary>
    AuthSession? SessionBeforeIncognito { get; }

    /// <summary>进入隐身：暂存当前会话（只在内存），触发 <see cref="SessionChanged"/>。</summary>
    void EnterIncognito();

    /// <summary>退出隐身：原样恢复进入前的会话。</summary>
    void ExitIncognito();
}

/// <summary>
/// 平台相关的 Google 登录（Android 用 Credential Manager / Google Identity Services，桌面用浏览器 OAuth）。
/// 返回 ID Token；用户取消返回 null。在平台项目里实现并赋给 <c>AppServices.Google</c>。
/// </summary>
public interface IGoogleSignInProvider
{
    Task<string?> GetIdTokenAsync(CancellationToken ct = default);
}

/// <summary>会话持久化。默认存到本地文件；正式版建议 Android Keystore / EncryptedSharedPreferences。</summary>
public interface ISessionStore
{
    AuthSession? Load();
    void Save(AuthSession? session);

    /// <summary>其他（非当前）账户会话；旧存储没有时返回空。</summary>
    System.Collections.Generic.List<AuthSession> LoadOthers() => new();
    void SaveOthers(System.Collections.Generic.List<AuthSession> sessions) { }
}
