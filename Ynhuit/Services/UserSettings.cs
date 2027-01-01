using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Ynhuit.Services;

/// <summary>
/// 应用设置（单例 <see cref="Current"/>），持久化到 LocalApplicationData/Ynhuit/settings.json（与 glass.json 同目录；手写 JSON，裁剪安全）。
/// 值只有三种：bool / string / 字符串列表。每次修改立即写盘。
/// 液态玻璃档位不在这里，见 <see cref="GlassSettings"/>。
/// 通知偏好：NotificationsEnabled / NotifyPostReply / NotifyCommentReply / NotifyMention / NotifyCommunityPost+Popular 与服务端
/// GET/PUT /v1/me/notification-settings（push / post_reply / comment_reply / mention / community）同步（见 SettingsPages.Notifications），
/// 本地值作缓存；其余子类型（Bot、版务、声音…）服务端没有对应键，只存本地。
/// </summary>
public sealed class UserSettings : INotifyPropertyChanged
{
    private static UserSettings? _current;
    public static UserSettings Current => _current ??= Load(DefaultPath());

    /// <summary>截图工具等关闭写盘（必须在首次访问 Current 之前设置才能避免读到旧文件）。</summary>
    public static bool PersistEnabled { get; set; } = true;

    private readonly string? _path;
    private readonly Dictionary<string, object> _values = new();
    private bool _loading;

    private UserSettings(string? path) => _path = path;

    public event PropertyChangedEventHandler? PropertyChanged;

    // ── 外观与显示 ──
    public bool AutoDarkMode { get => B(true); set => Set(value); }
    public bool DarkMode { get => B(true); set => Set(value); }
    public string DarkTheme { get => S(ThemeService.NightTheme); set => Set(value); }
    public string LightTheme { get => S("默认"); set => Set(value); }   // i18n:keep 规范值
    /// <summary>字体大小：小 / 默认 / 大 / 特大。与系统字体缩放相乘后交给 <see cref="Platform.FontScale"/>（全局字号 + 行高），
    /// 修改后 MainView 重建当前页面立即生效。</summary>
    public string FontSize { get => S("默认"); set { Set(value); ApplyFontScale(); } }   // i18n:keep 规范值
    public string DefaultView { get => S("卡片"); set => Set(value); }   // i18n:keep 规范值
    public string Thumbnails { get => S("社区默认值"); set => Set(value); }   // i18n:keep 规范值
    public string AutoplayMedia { get => S("始终"); set => Set(value); }   // i18n:keep 规范值
    public bool ReduceMotion { get => B(false); set => Set(value); }
    /// <summary>新版顶栏布局（2026-12-15）：圆钮与 dock 同直径、右上按钮相融胶囊。默认开；
    /// 关闭回到上一版本顶栏（独立圆钮 / 裸图标 / 板块名裸文字），旧布局代码保留在各页 XAML。</summary>
    public bool NewTopBarLayout { get => B(true); set => Set(value); }
    public bool LowDataMode { get => B(false); set => Set(value); }
    /// <summary>开发者选项已解锁（连点版本号 5 次，2026-12-17）。Release 默认隐藏入口，Debug 默认可见。</summary>
    public bool DeveloperOptionsUnlocked { get => B(false); set => Set(value); }
    /// <summary>本地 MCP 开关（开发者隐藏区；仅回环 127.0.0.1，配对授权）。</summary>
    public bool McpEnabled { get => B(false); set => Set(value); }
    /// <summary>卡顿探针开关（开发者选项内，默认关；未解锁开发者选项时不启动、不露浮层）。</summary>
    public bool StallProbeEnabled { get => B(false); set => Set(value); }
    public string McpTokenHash { get => S(""); set => Set(value); }
    public string McpScopes { get => S(""); set => Set(value); }
    /// <summary>胶囊 Dock 图标顺序（home / inbox / profile）。CapsuleDock 读取并订阅变化；旧存量里的 create / discover 由读取方忽略。</summary>
    public IReadOnlyList<string> DockOrder
    {
        get => _values.TryGetValue(nameof(DockOrder), out var v) && v is List<string> l ? l : DefaultDockOrder;
        set => Set(value.ToList());
    }
    public static readonly IReadOnlyList<string> DefaultDockOrder = new[] { "home", "inbox", "profile" };

    // ── 隐私与安全 ──
    public bool ShowNsfw { get => B(false); set => Set(value); }
    public bool BlurNsfw { get => B(true); set => Set(value); }
    /// <summary>首页首位显示云湖全局置顶帖（id 1074）；关掉后不固定占位，按随机逻辑任意位置或不出现。默认开保持现状。</summary>
    public bool ShowGlobalPinnedPost { get => B(true); set => Set(value); }
    /// <summary>应用内更新：自动检查开关 / 频率（每天/每周/手动）/ 上次检查 Unix 秒。</summary>
    public bool AutoCheckUpdate { get => B(true); set => Set(value); }
    public string UpdateFrequency { get => S("每天"); set => Set(value); }   // i18n:keep 规范值
    public long LastUpdateCheckAt { get => _values.TryGetValue(nameof(LastUpdateCheckAt), out var v) && v is long l ? l : 0; set => Set(value); }
    public bool SaveImageAttribution { get => B(true); set => Set(value); }
    /// <summary>在个人主页显示成就入口与成就区块（关闭后个人主页隐藏）。后端暂无成就接口，只存本地。</summary>
    public bool ShowAchievementsOnProfile { get => B(true); set => Set(value); }
    /// <summary>新解锁成就时弹出提示（成就页加载时与 <see cref="SeenAchievements"/> 比对）。</summary>
    public bool NotifyAchievementUnlock { get => B(true); set => Set(value); }
    /// <summary>已提示过的成就 id（首次加载只记录不提示）。</summary>
    /// <summary>发帖草稿（单份自动保存：社区/标题/正文/MD 开关/标识语法，\u001F 分隔）。</summary>
    public string ComposeDraft { get => S(""); set => Set(value); }
    /// <summary>标识选色最近用色（hex 列表，最多 8 个，最新在前）。</summary>
    public List<string> FlairRecentColors { get => _values.TryGetValue(nameof(FlairRecentColors), out var v) && v is List<string> l ? new(l) : new(); set => Set(value); }
    public List<string> SeenAchievements { get => _values.TryGetValue(nameof(SeenAchievements), out var v) && v is List<string> l ? l : new(); set => Set(value); }

    // ── 内容与语言 ──
    /// <summary>应用语言（规范值）：跟随系统 / 简体中文 / English。<see cref="Loc"/> 订阅此项：启动时应用、修改后实时切换。</summary>
    public string AppLanguage { get => S("跟随系统"); set => Set(value); }   // i18n:keep 规范值
    public bool AutoTranslate { get => B(false); set => Set(value); }
    /// <summary>帖子详情顶部「可提供翻译」横幅是否显示（2026-12-15 用户要求单独开关，与自动翻译无关）。默认开保持现状。</summary>
    public bool ShowTranslateBanner { get => B(true); set => Set(value); }
    public string TranslateTarget { get => S("跟随应用语言"); set => Set(value); }   // i18n:keep 规范值
    /// <summary>翻译引擎（规范值）：未选择 / ML Kit 端侧。默认未选择——端侧是可选项，用户主动选了才下载模型。</summary>
    public string TranslateEngine { get => S("未选择"); set => Set(value); }   // i18n:keep 规范值
    public bool HighlightKeywords { get => B(true); set => Set(value); }
    public string OpenLinks { get => S("在应用程序内打开"); set => Set(value); }   // i18n:keep 规范值
    public bool CommentJumpButton { get => B(true); set => Set(value); }
    public string DefaultCommentSort { get => S("最佳"); set => Set(value); }   // i18n:keep 规范值
    /// <summary>首页信息流默认排序：热门 / 最新 / 最佳（GET feed/home?sort=hot|new|top）。</summary>
    public string HomeSort { get => S("热门"); set => Set(value); }   // i18n:keep 规范值

    // ── 通知（类型与服务端 notify kind 对应） ──
    public bool NotificationsEnabled { get => B(true); set => Set(value); }
    public bool NotifyPostReply { get => B(true); set => Set(value); }          // post_reply
    public bool NotifyCommentReply { get => B(true); set => Set(value); }       // comment_reply
    public bool NotifyMention { get => B(true); set => Set(value); }            // mention
    public bool NotifyCommunityPost { get => B(true); set => Set(value); }      // community_post
    public bool NotifyCommunityPopular { get => B(false); set => Set(value); }  // community_popular
    public bool NotifyBotMessage { get => B(true); set => Set(value); }         // Bot 私信
    public bool NotifyModRemoval { get => B(true); set => Set(value); }         // mod_removal
    public bool NotifySound { get => B(true); set => Set(value); }
    public bool NotifyVibrate { get => B(true); set => Set(value); }
    public bool QuietHours { get => B(false); set => Set(value); }
    public string QuietHoursRange { get => S("22:00 – 08:00"); set => Set(value); }
    public string EmailDigest { get => S("每周"); set => Set(value); }   // i18n:keep 规范值

    // ── 社区帖子排序（按社区记住）：条目 "<社区名小写>=<sort>[:<t>]"，如 "pcbuild=top:week" ──
    public List<string> CommunitySorts { get => _values.TryGetValue(nameof(CommunitySorts), out var v) && v is List<string> l ? l : new(); set => Set(value); }

    public (string Sort, string? Time)? GetCommunitySort(string community)
    {
        var prefix = community.ToLowerInvariant() + "=";
        var e = CommunitySorts.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal));
        if (e is null) return null;
        var parts = e[prefix.Length..].Split(':', 2);
        return (parts[0], parts.Length > 1 ? parts[1] : null);
    }

    public void SetCommunitySort(string community, string sort, string? time)
    {
        var prefix = community.ToLowerInvariant() + "=";
        var list = CommunitySorts.Where(x => !x.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        list.Add(prefix + sort + (time is null ? "" : ":" + time));
        CommunitySorts = list;
    }

    private void ApplyFontScale() => Platform.FontScale.SetUserScale(ContentPrefs.FontFactor(FontSize));

    // ── 存取 ──
    private bool B(bool def, [CallerMemberName] string key = "") => _values.TryGetValue(key, out var v) && v is bool b ? b : def;
    private string S(string def, [CallerMemberName] string key = "") => _values.TryGetValue(key, out var v) && v is string s ? s : def;

    private void Set(object value, [CallerMemberName] string key = "")
    {
        if (_values.TryGetValue(key, out var old) && Equal(old, value)) return;
        _values[key] = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(key));
        if (!_loading) Save();
    }

    private static bool Equal(object a, object b) =>
        a is List<string> la && b is List<string> lb ? la.SequenceEqual(lb) : a.Equals(b);

    private static string? DefaultPath()
    {
        try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "settings.json"); }
        catch { return null; }
    }

    private static UserSettings Load(string? path)
    {
        var s = new UserSettings(PersistEnabled ? path : null);
        if (s._path is null || !File.Exists(s._path)) return s;
        try
        {
            s._loading = true;
            using var doc = JsonDocument.Parse(File.ReadAllText(s._path));
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                switch (p.Value.ValueKind)
                {
                    case JsonValueKind.True: case JsonValueKind.False: s._values[p.Name] = p.Value.GetBoolean(); break;
                    case JsonValueKind.String: s._values[p.Name] = p.Value.GetString()!; break;
                    case JsonValueKind.Array:
                        s._values[p.Name] = p.Value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
                        break;
                }
            }
        }
        catch { /* 文件损坏：用默认值 */ }
        finally { s._loading = false; }
        s.ApplyFontScale();
        return s;
    }

    private void Save()
    {
        if (!PersistEnabled || _path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using var fs = File.Create(_path);
            using var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });
            w.WriteStartObject();
            foreach (var (k, v) in _values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                switch (v)
                {
                    case bool b: w.WriteBoolean(k, b); break;
                    case string str: w.WriteString(k, str); break;
                    case List<string> l:
                        w.WriteStartArray(k);
                        foreach (var x in l) w.WriteStringValue(x);
                        w.WriteEndArray();
                        break;
                }
            }
            w.WriteEndObject();
        }
        catch { /* 写盘失败只影响下次启动 */ }
    }
}
