using System;
using System.Linq;
using Avalonia.Controls;
using Ynhuit.Controls;

namespace Ynhuit.Branding;

/// <summary>看板娘 / 吉祥物在不同场景下的状态。默认奔跑小人只实现 Loading，其余回落到 Loading。</summary>
public enum MascotMood
{
    Loading,
    Empty,
    Error,
    Celebrate,
}

/// <summary>
/// 品牌配置的唯一入口：应用名、版本号、前缀、积分名、Logo / 图标资源、吉祥物工厂。
/// 换品牌形象时只改这里（或在启动时给这些属性重新赋值），界面代码不需要动。
/// </summary>
public static class Brand
{
    public const string AppName = "Ynhuit";
    public const string Version = "1.0.012";

    /// <summary>社区前缀（原 r/）。</summary>
    public const string CommunityPrefix = "v/";
    /// <summary>用户前缀（原 u/）。</summary>
    public const string UserPrefix = "m/";
    /// <summary>积分名（原 Karma）。</summary>
    public const string ScoreName = "Hrosto";

    /// <summary>开始页（注册 / 引导）标语。目前只有开始界面 WelcomeView 显示。</summary>
    public static string Tagline { get; set; } = "更自由的空间";

    /// <summary>
    /// 开始页全屏背景（为看板娘插画预留）。可以是 Assets/Images 下的文件名，也可以是 http(s) 地址（运营图由后端下发）。
    /// 建议竖图 1080x2340，人物放在中下部，上 1/3 留给 Logo 和标语。
    /// </summary>
    public static string WelcomeBackground { get; set; } = "welcome_bg.jpg";

    public const string WebHost = "https://www.ynhuit.com";
    public const string DeepLinkScheme = "ynhuit";

    /// <summary>应用内圆形品牌图标（c:BrandLogo，耳廓狐）：浅色模式用浅色版、深色（含暗黑）用深色版，
    /// BrandLogo 按 ActualThemeVariant 自动切换。由 tools/make_icons.py 从 tools/brand-source/ 源图生成。</summary>
    public static string LogoLightUri { get; set; } = "avares://Ynhuit/Assets/Brand/logo-light.png";
    public static string LogoDarkUri { get; set; } = "avares://Ynhuit/Assets/Brand/logo-dark.png";
    /// <summary>无主题上下文时的回落（深色版）。</summary>
    public static string LogoUri { get; set; } = "avares://Ynhuit/Assets/Brand/logo.png";

    /// <summary>桌面窗口图标。</summary>
    public static string WindowIconUri { get; set; } = "avares://Ynhuit/Assets/Brand/app.ico";

    /// <summary>
    /// 吉祥物工厂：c:MascotLoader 等位置用它创建控件。
    /// 默认是矢量奔跑小人 <see cref="RunnerMascot"/>；换看板娘时例如：
    /// <code>Brand.MascotFactory = mood => new SpriteMascot { Source = $"avares://Ynhuit/Assets/Brand/Mascot/{mood}.png", Columns = 6, FrameCount = 24, Fps = 24 };</code>
    /// </summary>
    public static Func<MascotMood, Control> MascotFactory { get; set; } = _ => new Controls.Spinner { Width = 36, Height = 36 };   // 加载吉祥物换简单转圈

    public static string Community(string name) => CommunityPrefix + name;
    public static string User(string name) => UserPrefix + name;
    /// <summary>用户标识 m/名称#ID数字（用户 2026-12-15 定，范围同日纠正：只用于个人主页头部标识处，
    /// 评论/卡片/详情作者行等日常处只显示名称）；ID 缺失/非数字回落 m/名称，不露空 #。</summary>
    public static string UserHandle(string name, string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Trim() != "0" && id.Trim().All(char.IsDigit)
            ? $"{UserPrefix}{name}#{id.Trim()}" : UserPrefix + name;
    public static string CommunityUrl(string name) => $"{WebHost}/v/{name}/";
    public static string UserUrl(string name) => $"{WebHost}/m/{name}/";
}
