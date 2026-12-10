using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Duxiva.Services;

/// <summary>
/// 多语言字符串（简体中文 / English）。资源在 Assets/i18n/&lt;lang&gt;.json：扁平的 "key": "text"，
/// 用 JsonDocument 手动读取（不用反射序列化，Android 裁剪 / AOT 安全）。
/// <list type="bullet">
/// <item>XAML：<c>{loc:Tr drawer.popular}</c>（命名空间 <c>xmlns:loc="using:Duxiva.Localization"</c>），
///   底层是 DynamicResource "L.&lt;key&gt;"，切换语言时整本词典替换，已显示的文字立即更新。</item>
/// <item>C#：<c>Loc.T("key")</c>、<c>Loc.T("key", arg0, …)</c>（string.Format 占位符 {0}）、
///   <c>Loc.P("key", n)</c> 复数（key.one / key.other；中文只用 key.other）、
///   <c>Loc.V("默认")</c> 把以中文规范值存储的设置值翻译成显示文字（键 "val.&lt;规范值&gt;"）。</item>
/// </list>
/// 查找顺序：当前语言 → zh-CN → key 本身（缺失的键一眼能看出来）。
/// ViewModel 里生成的字符串在构造时取值，切换语言后由 MainViewModel 重建主界面刷新。
/// </summary>
public static class Loc
{
    public const string Zh = "zh-CN";
    public const string En = "en";
    /// <summary>XAML 动态资源键前缀。</summary>
    public const string ResourcePrefix = "L.";

    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new();
    private static ResourceDictionary? _resources;

    /// <summary>当前界面语言（zh-CN / en）。</summary>
    public static string Language { get; private set; } = Zh;
    public static bool IsEnglish => Language == En;

    /// <summary>语言切换后触发（UI 线程）。</summary>
    public static event EventHandler? Changed;

    /// <summary>启动时调用（App.Initialize，XAML 加载之后）：按 UserSettings.AppLanguage 应用语言并订阅其变化。</summary>
    public static void Init()
    {
        Apply(Resolve(UserSettings.Current.AppLanguage), force: true);
        UserSettings.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UserSettings.AppLanguage)) Apply(Resolve(UserSettings.Current.AppLanguage));
        };
    }

    /// <summary>设置值（规范值：跟随系统 / 简体中文 / English）→ 语言代码。</summary>
    public static string Resolve(string setting) => setting switch
    {
        "English" => En,
        "简体中文" => Zh,   // i18n:keep 规范值
        _ => SystemLanguage(),
    };

    public static string SystemLanguage()
    {
        var c = CultureInfo.CurrentUICulture;
        return c.TwoLetterISOLanguageName == "zh" || c.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? Zh : En;
    }

    /// <summary>切换语言（相同语言不触发事件）。</summary>
    public static void Apply(string lang, bool force = false)
    {
        lang = lang == En ? En : Zh;
        if (!force && lang == Language && _resources is not null) return;
        Language = lang;
        PublishResources();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static string T(string key) =>
        Table(Language).TryGetValue(key, out var s) ? s
        : Table(Zh).TryGetValue(key, out var z) ? z
        : key;

    public static string T(string key, params object?[] args)
    {
        try { return string.Format(CultureInfo.CurrentCulture, T(key), args); }
        catch (FormatException) { return T(key); }
    }

    /// <summary>复数：英文 n==1 用 key.one，否则 key.other；中文只有 key.other。参数 {0} = n。</summary>
    public static string P(string key, long n, params object?[] extra)
    {
        var form = IsEnglish && n == 1 ? ".one" : ".other";
        var k = Has(key + form) ? key + form : key + ".other";
        var args = new object?[extra.Length + 1];
        args[0] = n;
        Array.Copy(extra, 0, args, 1, extra.Length);
        return T(k, args);
    }

    /// <summary>以中文规范值存储的设置值的显示文字（"val.默认" → "Default"）；没有翻译就原样返回。</summary>
    public static string V(string canonical)
    {
        var key = "val." + canonical;
        return Table(Language).TryGetValue(key, out var s) ? s : canonical;
    }

    /// <summary>服务端 / Mock 的「已删除」哨兵（与服务端 ToDTO 一致，代码里用来比较），显示时用 <see cref="D"/>。</summary>
    public const string DeletedMarker = "[已删除]";   // i18n:keep 协议值

    /// <summary>显示用：已删除哨兵 → 「[已删除]」/「[deleted]」，其它原样。</summary>
    public static string D(string? s) => s == DeletedMarker ? T("common.deleted") : s ?? "";

    private static readonly System.Text.RegularExpressions.Regex AgeRe =
        new(@"^\s*(\d+)\s*(分钟|小时|天|个月|年)\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);   // i18n:keep 规范写法

    /// <summary>
    /// 卡片上的相对时间。服务端映射（ServerMappers.Age）和 Mock 数据都以中文规范写法存储「刚刚 / 5 分钟 / 3 小时 / 2 天 / 4 个月 / 1 年」，
    /// 显示时经这里按当前语言输出（en：now / 5m / 3h / 2d / 4mo / 1y，键 time.*，走复数）。不认识的写法原样返回。
    /// </summary>
    public static string Age(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        if (raw.Trim() == "刚刚") return T("time.now");   // i18n:keep 规范写法
        var m = AgeRe.Match(raw);
        if (!m.Success || !long.TryParse(m.Groups[1].Value, out var n)) return raw;
        var unit = m.Groups[2].Value switch
        {
            "分钟" => "minutes",   // i18n:keep
            "小时" => "hours",     // i18n:keep
            "天" => "days",        // i18n:keep
            "个月" => "months",    // i18n:keep
            _ => "years",
        };
        return P("time." + unit, n);
    }

    public static bool Has(string key) => Table(Language).ContainsKey(key) || Table(Zh).ContainsKey(key);

    private static Dictionary<string, string> Table(string lang)
    {
        if (Tables.TryGetValue(lang, out var t)) return t;
        t = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var stream = AssetLoader.Open(new Uri($"avares://Duxiva/Assets/i18n/{lang}.json"));
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) t[p.Name] = p.Value.GetString()!;
        }
        catch (Exception e) { Console.Error.WriteLine($"[i18n] load {lang} failed: {e.Message}"); }
        Tables[lang] = t;
        return t;
    }

    /// <summary>把当前语言（缺失键回落中文）发布为 Application 资源 "L.&lt;key&gt;"：替换整本合并词典，只触发一次资源变更。</summary>
    private static void PublishResources()
    {
        if (Application.Current is not { } app) return;
        var dict = new ResourceDictionary();
        foreach (var (k, v) in Table(Zh)) dict[ResourcePrefix + k] = v;
        if (Language != Zh) foreach (var (k, v) in Table(Language)) dict[ResourcePrefix + k] = v;
        var merged = app.Resources.MergedDictionaries;
        if (_resources is not null) merged.Remove(_resources);
        _resources = dict;
        merged.Add(dict);
    }
}
