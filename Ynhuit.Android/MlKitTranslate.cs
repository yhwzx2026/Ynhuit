using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Android.Gms.Tasks;
using Ynhuit.Services;
using Xamarin.Google.MLKit.Common.Model;
using Xamarin.Google.MLKit.NL.Translate;

namespace Ynhuit.Android;

/// <summary>
/// ML Kit 端侧翻译（2026-12-15 验证下载/翻译通路，2026-12-31 接信息流卡片真翻译）：
/// 英↔中，模型未下载时先下载（约 30MB/方向）。
/// 只在用户在设置里主动选了 ML Kit 引擎后才下载；不选不下载。
/// 绑定 Xamarin.Google.MLKit.Translate 117.0.3.9（Microsoft 绑定 MIT；Java 库 com.google.mlkit:translate 17.0.3 按 ML Kit 条款；
/// 117.0.3.10 依赖 DataTransport 5.0 要求 minSdk 24，与本应用 minSdk 23 冲突，故用 .9）。
/// </summary>
public sealed class MlKitTranslator : IOnDeviceTranslator
{
    private const string Sample = "The quick brown fox jumps over the lazy dog.";

    public async Task<TranslateTestResult> TestEnglishToChineseAsync(System.Threading.CancellationToken ct = default)
    {
        var options = new TranslatorOptions.Builder()
            .SetSourceLanguage(TranslateLanguage.English)
            .SetTargetLanguage(TranslateLanguage.Chinese)
            .Build();
        using var translator = Translation.GetClient(options);
        var sw = Stopwatch.StartNew();
        try
        {
            // 不限 Wi-Fi：验证目的就是看大陆网络能不能把模型下下来，失败原因原样回报。
            var conditions = new DownloadConditions.Builder().Build();
            await AwaitTask(translator.DownloadModelIfNeeded(conditions), ct);
        }
        catch (Exception ex)
        {
            return new TranslateTestResult(false, sw.ElapsedMilliseconds, 0, null, Describe(ex));
        }
        var downloadMs = sw.ElapsedMilliseconds;
        sw.Restart();
        try
        {
            var output = await AwaitTask(translator.Translate(Sample), ct);
            return new TranslateTestResult(true, downloadMs, sw.ElapsedMilliseconds,
                output?.ToString(), null);
        }
        catch (Exception ex)
        {
            return new TranslateTestResult(false, downloadMs, sw.ElapsedMilliseconds, null, Describe(ex));
        }
    }

    /// <summary>真翻译（卡片标题/预览）：模型没下先下（用户已选引擎=已同意），失败抛系统原话。</summary>
    public async Task<string> TranslateAsync(string text, string sourceLang, string targetLang,
        System.Threading.CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        var options = new TranslatorOptions.Builder()
            .SetSourceLanguage(LangOf(sourceLang))
            .SetTargetLanguage(LangOf(targetLang))
            .Build();
        using var translator = Translation.GetClient(options);
        try
        {
            var conditions = new DownloadConditions.Builder().Build();
            await AwaitTask(translator.DownloadModelIfNeeded(conditions), ct);
            var output = await AwaitTask(translator.Translate(text), ct);
            var result = output?.ToString();
            if (string.IsNullOrEmpty(result))
                throw new InvalidOperationException("ML Kit 返回了空译文");
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not InvalidOperationException)
        {
            throw new InvalidOperationException(Describe(ex), ex);
        }
    }

    private static string LangOf(string lang) => lang switch
    {
        "en" => TranslateLanguage.English,
        "zh" => TranslateLanguage.Chinese,
        _ => throw new NotSupportedException($"ML Kit 端侧暂只支持英↔中，不支持 {lang}"),
    };

    private static string Describe(Exception ex) =>
        ex is Java.Lang.Exception java ? $"{java.Class?.SimpleName}: {java.Message}" : ex.Message;

    private static Task<Java.Lang.Object?> AwaitTask(global::Android.Gms.Tasks.Task task, System.Threading.CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<Java.Lang.Object?>();
        task.AddOnSuccessListener(new SuccessListener(tcs));
        task.AddOnFailureListener(new FailureListener(tcs));
        if (ct.CanBeCanceled)
            ct.Register(() => tcs.TrySetCanceled(ct));
        return tcs.Task;
    }

    private sealed class SuccessListener(TaskCompletionSource<Java.Lang.Object?> tcs)
        : Java.Lang.Object, IOnSuccessListener
    {
        public void OnSuccess(Java.Lang.Object? result) => tcs.TrySetResult(result);
    }

    private sealed class FailureListener(TaskCompletionSource<Java.Lang.Object?> tcs)
        : Java.Lang.Object, IOnFailureListener
    {
        public void OnFailure(Java.Lang.Exception e) => tcs.TrySetException(e);
    }
}
