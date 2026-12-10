using System;

namespace Duxiva.Models;

/// <summary>登录会话：服务器签发的令牌 + 当前账户。持久化在 ISessionStore。</summary>
public sealed class AuthSession
{
    public string AccessToken { get; set; } = "";
    public string? RefreshToken { get; set; }
    /// <summary>AccessToken 过期时间（UTC）；null 表示不过期 / 未知。</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
    public AccountInfo? Account { get; set; }

    public bool IsExpired(TimeSpan skew) => ExpiresAt is { } e && DateTimeOffset.UtcNow + skew >= e;
}

/// <summary>登录 / 注册接口的统一响应。</summary>
public sealed class AuthResponse
{
    public string AccessToken { get; set; } = "";
    public string? RefreshToken { get; set; }
    /// <summary>有效期（秒）。</summary>
    public int? ExpiresIn { get; set; }
    public AccountInfo? Account { get; set; }
    /// <summary>新注册用户：可在这里接「选择兴趣 / 设置用户名」等引导页。</summary>
    public bool IsNewUser { get; set; }
}

/// <summary>验证码挑战（短信 / 邮件）。</summary>
public sealed class VerificationChallenge
{
    public string ChallengeId { get; set; } = "";
    /// <summary>脱敏后的目标，如 +86 138****0000 / j***@gmail.com</summary>
    public string? MaskedTarget { get; set; }
    public int CodeLength { get; set; } = 6;
    /// <summary>多少秒后可以重发。</summary>
    public int ResendAfterSeconds { get; set; } = 60;

    /// <summary>图片验证码的 PNG 字节（云湖：发短信前要先过图片验证；为 null 表示这一步不需要图片验证）。</summary>
    public byte[]? CaptchaPng { get; set; }
    /// <summary>图片验证码的 id（发短信时和用户填的验证码一起提交）。</summary>
    public string? CaptchaId { get; set; }
}

// ---- 请求体 ----
public sealed record GoogleSignInRequest(string IdToken, bool MarketingOptIn);
public sealed record PhoneStartRequest(string Phone);
public sealed record VerifyCodeRequest(string ChallengeId, string Code, bool MarketingOptIn);
public sealed record PasswordSignInRequest(string UsernameOrEmail, string Password);
public sealed record EmailStartRequest(string Email, bool MarketingOptIn);
public sealed record RefreshRequest(string RefreshToken);
