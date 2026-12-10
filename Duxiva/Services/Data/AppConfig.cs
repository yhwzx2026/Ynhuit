namespace Duxiva.Services.Data;

/// <summary>
/// 数据源配置。默认走 Mock；接后端时把 UseMock 设为 false 并填好 ApiBaseUrl
/// （可以在 Android/Desktop 入口按编译配置或环境变量设置）。
/// Ynhuit（云湖版）：UseYunhu = true 时走云湖社区 API，ApiBaseUrl 指向 https://chat-go.jwzhd.com，
/// Mock 和 Duxiva 自有 Http 两档原样保留。
/// </summary>
public sealed class AppConfig
{
    public static AppConfig Current { get; set; } = new();

    public bool UseMock { get; set; } = true;

    /// <summary>云湖模式：用云湖社区 API 做后端（Ynhuit）。和 UseMock 互斥，UseYunhu 优先于 Duxiva Http。</summary>
    public bool UseYunhu { get; set; }

    /// <summary>例如 https://api.example.com/v1/</summary>
    public string ApiBaseUrl { get; set; } = "https://api.example.com/v1/";

    /// <summary>是否走系统代理。本机联调 127.0.0.1 / 局域网服务器时可关掉。</summary>
    public bool UseSystemProxy { get; set; } = true;

    /// <summary>Mock 模式启动时是否已登录（false = 先显示开始界面）。</summary>
    public bool MockSignedIn { get; set; }

    /// <summary>开始界面底部「用户协议」「隐私政策」链接。</summary>
    public string TermsUrl { get; set; } = "https://www.duxiva.com/policies/user-agreement";
    public string PrivacyUrl { get; set; } = "https://www.duxiva.com/policies/privacy-policy";

    /// <summary>Mock 模拟网络延迟（毫秒），0 = 同步返回（无头截图用）。</summary>
    public int MockLatencyMs { get; set; }

    /// <summary>Mock bot 私聊：发送后多久收到 bot 的回复（毫秒）。</summary>
    public int MockBotReplyMs { get; set; } = 900;
}
