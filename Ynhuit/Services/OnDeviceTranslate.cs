using System;
using System.Threading;
using System.Threading.Tasks;

namespace Ynhuit.Services;

/// <summary>端侧翻译测试结果（下载模型 + 翻一句示例）。Error 非空即失败，带服务端/系统原话。</summary>
public sealed record TranslateTestResult(bool Ok, long DownloadMs, long TranslateMs, string? Output, string? Error);

/// <summary>
/// 端侧翻译引擎（目前只有 Android 的 ML Kit 实现，见 Ynhuit.Android/MlKitTranslate.cs）。
/// 可选项不是默认：用户在设置里主动选了 ML Kit 才下载语言模型（约 30MB），不选不下载不占空间。
/// 本批只验证模型下载与端侧翻译通不通，不做完整翻译整合。
/// </summary>
public interface IOnDeviceTranslator
{
    /// <summary>下载英文→中文模型（已下载则直接过）并翻一句英文示例，回报耗时与结果/失败原因。</summary>
    Task<TranslateTestResult> TestEnglishToChineseAsync(CancellationToken ct = default);
}

public static class OnDeviceTranslate
{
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
