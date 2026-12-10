using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Duxiva.Platform;

/// <summary>
/// 字体：Noto Sans SC 子集与 Noto Color Emoji 子集（均为 OFL 1.1）。
/// 字体文件不随仓库提供：按 README“资源获取 · 字体”从上游仓库下载完整字体，
/// 再用 tools/make_font_subset.py 生成 NotoSansSC-Duxiva.otf，放到 Assets/Fonts/；
/// Emoji 直接用上游完整字体 NotoColorEmoji.ttf 放在同一目录。
/// 文件就位后，默认字体就是本地字体，中文与 Emoji 在任何 Android 版本上都不依赖系统字体按名字解析；
/// 文件缺失时 EmbeddedFontCollection 为空，缺字依次走 FontFallbacks → 系统按字符匹配
///（Android 上是 Noto Color Emoji / Noto Sans CJK）。
/// Desktop、Android、截图工具都调用 <see cref="UseDuxivaFonts"/>。
/// </summary>
public static class FontSetup
{
    public const string CollectionKey = "fonts:Duxiva";
    public const string DefaultFamily = CollectionKey + "#Noto Sans SC";

    public static AppBuilder UseDuxivaFonts(this AppBuilder builder) => builder
        .ConfigureFonts(fm => fm.AddFontCollection(
            new EmbeddedFontCollection(new Uri(CollectionKey), new Uri("avares://Duxiva/Assets/Fonts"))))
        .With(new FontManagerOptions
        {
            DefaultFamilyName = DefaultFamily,
            FontFallbacks =
            [
                new FontFallback { FontFamily = new FontFamily(DefaultFamily) },
                // Inter（WithInterFont 注册）补拉丁扩展 / 部分符号
                new FontFallback { FontFamily = new FontFamily("fonts:Inter#Inter") },
                // 本地 Emoji 字体（Assets/Fonts/NotoColorEmoji.ttf，按 README 从上游下载的完整字体，
                // 或自行裁剪的子集；仓库里不含该文件）：
                // 安卓系统字体按名字解析不可靠（用户真机上 "Noto Color Emoji" 解析不到，Emoji 变空白），
                // 所以 Emoji 字体放在系统 Emoji 字体之前；只含 Emoji 字形，缺字再往下走。
                new FontFallback { FontFamily = new FontFamily(CollectionKey + "#Noto Color Emoji") },
                // 系统 emoji / 符号字体：Android、Windows、macOS、Linux
                new FontFallback { FontFamily = new FontFamily("Noto Color Emoji") },
                new FontFallback { FontFamily = new FontFamily("Segoe UI Emoji") },
                new FontFallback { FontFamily = new FontFamily("Apple Color Emoji") },
                new FontFallback { FontFamily = new FontFamily("Segoe UI Symbol") },
                new FontFallback { FontFamily = new FontFamily("Noto Sans Symbols 2") },
                // 最后回到本地字体（.notdef 也比随机系统字体一致）
                new FontFallback { FontFamily = new FontFamily(DefaultFamily) },
            ],
        });
}

/// <summary>
/// 系统字体缩放（Android「字体大小」）。Avalonia 只按屏幕密度缩放，不读 fontScale，
/// 这里在 FontSize 由样式或本地值设置时乘上系数；继承来的值只乘“默认值 14”那一档
/// （没写 FontSize 的 TextBlock 靠继承拿 14，祖先显式设过的字号传下来已缩过、不是 14，不会重复乘）。
/// 系数限制在 0.85~1.3：超过 1.3 时固定高度的顶栏、按钮会挤压，只放大到可读范围。
/// </summary>
public static class FontScale
{
    public const double Min = 0.85, Max = 1.3;
    private static double _system = 1.0, _user = 1.0;
    /// <summary>实际系数 = 系统缩放 × 用户设置（设置 › 字体大小），限制在 Min~Max。</summary>
    public static double Scale { get; private set; } = 1.0;

    /// <summary>定高 chrome（顶栏、搜索框、评论打字框）按字号系数缩放：小字号变窄变矮，大字号变高。
    /// 命中目标（48 热区按钮）不走这里，别缩。</summary>
    public static double Chrome(double baseDp) => Math.Round(baseDp * Scale, 1);

    /// <summary>系数变化（设置 › 字体大小）：MainView 重建当前页面，让已创建的控件按新系数重新设置字号。</summary>
    public static event EventHandler? Changed;

    /// <summary>设置系统字体缩放（Android 在 CustomizeAppBuilder 里读 Configuration.FontScale）。只影响之后创建/重设字号的控件。</summary>
    public static void SetSystemScale(double scale) { _system = Sanitize(scale); Update(); }

    /// <summary>用户在设置里选的字号系数（UserSettings.FontSize 加载 / 修改时调用）。</summary>
    public static void SetUserScale(double scale) { _user = Sanitize(scale); Update(); }

    private static double Sanitize(double v) => double.IsFinite(v) && v > 0 ? v : 1;

    private static void Update()
    {
        var s = Math.Clamp(_system * _user, Min, Max);
        if (Math.Abs(s - Scale) < 0.0001) return;
        Scale = s;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static bool _installed;
    [ThreadStatic] private static bool _busy;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        TextBlock.FontSizeProperty.Changed.AddClassHandler<Control>((c, e) => OnChanged(c, e, TextBlock.FontSizeProperty));
        // 写死的行高也要一起放大，否则多行标题会重叠
        TextBlock.LineHeightProperty.Changed.AddClassHandler<TextBlock>((c, e) => OnChanged(c, e, TextBlock.LineHeightProperty));
    }

    private static void OnChanged(Control c, AvaloniaPropertyChangedEventArgs e, StyledProperty<double> property)
    {
        if (_busy || Math.Abs(Scale - 1) < 0.001) return;
        if (c is not (TextBlock or TemplatedControl)) return;
        if (e.NewValue is not double v || !double.IsFinite(v) || v <= 0) return;
        // 继承值：只缩“默认值 14”这一档——没写 FontSize 的 TextBlock 靠继承拿 14，全 App 几百处都是这个值，
        // 之前被跳过，所以“调到最小还是大”。祖先已显式设过的字号会被祖先那边的 handler 缩过，传下来就不是 14，
        // 不会重复缩（15→13.5 传下来是 13.5，这里直接跳过）。
        if (e.Priority is BindingPriority.Inherited)
        {
            if (property != TextBlock.FontSizeProperty || Math.Abs(v - 14) > 0.001) return;
        }
        else if (e.Priority is not (BindingPriority.LocalValue or BindingPriority.Style or BindingPriority.StyleTrigger)) return;
        _busy = true;
        try { c.SetCurrentValue(property, Math.Round(v * Scale, 1)); }
        finally { _busy = false; }
    }
}
