using System;
using System.Threading;
using System.Threading.Tasks;

namespace Ynhuit.Services;

/// <summary>端侧翻译测试结果（下载模型 + 翻一句示例）。Error 非空即失败，带服务端/系统原话。</summary>
public sealed record TranslateTestResult(bool Ok, long DownloadMs, long TranslateMs, string? Output, string? Error);

/// <summary>
/// 端侧翻译引擎（目前只有 Android 的 ML Kit 实现，见 Ynhuit.Android/MlKitTranslate.cs）。
/// 可选项不是默认：用户在设置里主动选了 ML Kit 才下载语言模型（约 30MB），不选不下载不占空间。
/// 信息流卡片翻译按钮走 <see cref="IOnDeviceTranslator.TranslateAsync"/> 真翻译标题/预览；
/// 没选引擎时卡片不假装能翻，而是提示并引导去设置开启（见 PostCardViewModel.TranslateCard）。
/// </summary>
public interface IOnDeviceTranslator
{
    /// <summary>下载英文→中文模型（已下载则直接过）并翻一句英文示例，回报耗时与结果/失败原因。</summary>
    Task<TranslateTestResult> TestEnglishToChineseAsync(CancellationToken ct = default);

    /// <summary>
    /// 真翻译一段文本。sourceLang/targetLang 为 "en" / "zh"（当前只支持英↔中，
    /// 其它语言组合抛 NotSupportedException，调用方如实提示）。
    /// 模型未下载时先下载（用户已在设置里选了该引擎，视为已同意下载约 30MB 模型）。
    /// 失败抛异常带系统原话，不返回原文冒充译文。
    /// </summary>
    Task<string> TranslateAsync(string text, string sourceLang, string targetLang, CancellationToken ct = default);
}

public static class OnDeviceTranslate
{
    /// <summary>设置里翻译引擎的规范值（与 settings.json 持久化一致，显示时 Loc.V 翻译）。</summary>
    public const string EngineMlKit = "ML Kit 端侧";  // i18n:keep 规范值

    /// <summary>用户是否已在设置里选了 ML Kit 引擎（没选 = 不下载模型、卡片翻译引导开启）。</summary>
    public static bool EngineSelected => UserSettings.Current.TranslateEngine == EngineMlKit;

    /// <summary>平台实现工厂：Android 在 CustomizeAppBuilder 里赋值；桌面/无头为 null，设置页显示不支持。</summary>
    public static Func<IOnDeviceTranslator?>? PlatformFactory { get; set; }

    private static IOnDeviceTranslator? _current;
    private static bool _resolved;

    public static IOnDeviceTranslator? Current
    {
        get
        {
            if (!_resolved) { _resolved = true; _current = PlatformFactory?.Invoke(); }
            return _current;
        }
    }

    /// <summary>最近一次测试状态文案（设置页测试行副标题；null = 还没测过）。</summary>
    public static string? LastTestStatus { get; set; }
    public static bool TestRunning { get; set; }
}
