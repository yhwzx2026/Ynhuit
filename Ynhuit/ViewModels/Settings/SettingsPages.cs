using System.Linq;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Settings;

/// <summary>
/// 设置分类页的组装。原来平铺在一页的选项按分类搬到这里（只搬不删）：
/// 常用项放主列表，不常用 / 高级项放「更多选项」，依赖项用 VisibleWhen 跟随父开关。
/// </summary>
public static class SettingsPages
{
    private static UserSettings S => UserSettings.Current;
    private static string T(string key) => Loc.T(key);

    // 规范值：设置里以中文规范值存储（兼容旧 settings.json），显示时用 Loc.V 翻译。
    internal static readonly string[] LightThemes = { "默认", "薄荷", "海洋" };            // i18n:keep 规范值
    internal static readonly string[] FontSizes = { "小", "默认", "大", "特大" };           // i18n:keep 规范值
    internal static readonly string[] DefaultViews = { "卡片", "紧凑" };                   // i18n:keep 规范值
    internal static readonly string[] ThumbnailModes = { "社区默认值", "始终显示", "从不显示" };  // i18n:keep 规范值
    internal static readonly string[] AutoplayModes = { "始终", "仅 Wi-Fi", "从不" };        // i18n:keep 规范值
    internal static readonly string[] OpenLinkModes = { "在应用程序内打开", "在默认浏览器中打开" };  // i18n:keep 规范值
    internal static readonly string[] DigestModes = { "每天", "每周", "从不" };              // i18n:keep 规范值
    internal static readonly string[] Languages = { "跟随系统", "简体中文", "English" };      // i18n:keep 规范值
    internal static readonly string[] TranslateTargets = { "跟随应用语言", "简体中文", "English" };  // i18n:keep 规范值
    internal static readonly string[] TranslateEngines = { "未选择", "ML Kit 端侧" };  // i18n:keep 规范值
    internal const string MlKitEngine = OnDeviceTranslate.EngineMlKit;
    private const string FollowSystem = "跟随系统";   // i18n:keep 规范值

    internal static OptionItem[] DarkThemeOptions() => new[]
    {
        new OptionItem(Loc.V(ThemeService.NightTheme), value: ThemeService.NightTheme),
        new OptionItem(Loc.V(ThemeService.AmoledTheme), T("settings.appearance.amoledDesc"), ThemeService.AmoledTheme),
    };

    // ── 账户 ──
    public static SettingsPageViewModel Account(AppServices app)
    {
        var p = new SettingsPageViewModel(app, T("settings.account"));
        var acct = app.CurrentAccount;
        // 账号卡：昵称 / id / 手机号邮箱脱敏（服务端没给就不显示，不编）
        var masked = string.Join(" · ", new[]
        {
            string.IsNullOrEmpty(acct.Id) ? null : "ID " + acct.Id,
            MaskPhone(acct.Phone), MaskEmail(acct.Email),
        }.Where(x => !string.IsNullOrEmpty(x)));
        p.Rows.Add(new LinkRow(Loc.T("settings.account.settingsFor", acct.Name), "Rx.Avatar",
            () => app.Nav.Push(new Profile.ProfileViewModel(app)),
            subtitle: masked.Length > 0 ? masked : T("settings.account.settingsDesc")));
        p.Rows.Add(new LinkRow(T("settings.account.premium"), "Rx.Star", () => app.Toast("请到云湖官方客户端中订阅")));
        // 切换账号：多登录态列表（当前 + 已保存其他账户 + 添加账户）
        p.Rows.Add(new LinkRow("切换账号", "Rx.Person",
            () => app.Sheets.Show(new Profile.AccountSheetViewModel(app, null)),
            subtitle: app.Data.Auth.OtherSessions.Count > 0
                ? $"已保存 {app.Data.Auth.OtherSessions.Count + 1} 个账号" : "添加并切换其他账号"));
        // 提取 Token：复制当前会话 token 到剪贴板（只复制，不显示不记日志）
        p.Rows.Add(new LinkRow("提取 Token", "Rx.LockClosed", () =>
        {
            var token = app.Data.Auth.Session?.AccessToken;
            if (string.IsNullOrEmpty(token)) { app.Toast("当前未登录，没有 Token"); return; }
            _ = app.CopyAsync(token, "Token 已复制到剪贴板");
        }, subtitle: "复制当前登录 Token"));
        // 账号安全 · API 密钥（官方 Community API：生成备注/完整只显示一次/列表掩码/撤销）
        p.Rows.Add(new LinkRow("API 密钥", "Rx.LockClosed",
            () => app.Sheets.Show(new ApiKeySheetViewModel(app)),
            subtitle: "账号安全 · 生成、查看掩码与撤销"));
        // 退出登录：IAuthService.SignOutAsync → MainViewModel 收到 SessionChanged 后回到开始界面
        p.Rows.Add(new LinkRow(T("settings.account.signOut"), "Rx.Exit", () => _ = app.Data.Auth.SignOutAsync()) { ShowChevron = false });
        return p;
    }

    internal static string? MaskPhone(string? phone) =>
        string.IsNullOrWhiteSpace(phone) ? null
        : phone.Length >= 7 ? phone[..3] + "****" + phone[^4..] : phone[..1] + "***";

    internal static string? MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var at = email.IndexOf('@');
        if (at <= 0) return email[..1] + "***";
        var head = email[..System.Math.Min(2, at)];
        return head + "***" + email[at..];
    }

    // ── 外观与显示 ──
    public static SettingsPageViewModel Appearance(AppServices app)
    {
        var t = app.Theme;
        var p = new SettingsPageViewModel(app, T("settings.appearance"));
        p.Watch(GlassSettings.Current);
        p.Rows.Add(new LinkRow(T("settings.appearance.autoDark"), "Rx.Gear", () => p.ShowOptions(T("settings.appearance.autoDark"),
                new[] { new OptionItem(T("settings.appearance.followOs"), T("settings.appearance.followOsDesc"), "os"), new OptionItem(T("common.off"), value: "off") },
                t.AutoDarkMode ? "os" : "off", v => t.AutoDarkMode = v != "off"),
            () => AutoText(t)));
        // 依赖项：自动模式开启时由系统决定，手动开关隐藏
        p.Rows.Add(new ToggleRow(T("settings.appearance.dark"), "Rx.Moon", () => t.IsDark, v => { if (!t.AutoDarkMode) t.DarkMode = v; })
            { VisibleWhen = () => !t.AutoDarkMode, IsIndented = true });
        p.Rows.Add(new LinkRow(T("settings.appearance.lightTheme"), "Rx.Sun", () => p.ShowOptions(T("settings.appearance.lightTheme"), LightThemes,
            S.LightTheme, v => S.LightTheme = v), () => Loc.V(S.LightTheme)));
        p.Rows.Add(new LinkRow(T("settings.appearance.darkTheme"), "Rx.Half2", () => p.ShowOptions(T("settings.appearance.darkTheme"),
                DarkThemeOptions(), t.DarkTheme, v => t.DarkTheme = v),
            () => Loc.V(t.DarkTheme)));
        p.Rows.Add(new LinkRow(T("settings.appearance.fontSize"), "Rx.FontSize", () => p.ShowOptions(T("settings.appearance.fontSize"), FontSizes,
            S.FontSize, v => S.FontSize = v), () => Loc.V(S.FontSize)));
        // 液态玻璃已彻底去掉（2026-12-02 第三刀）：外观页不再提供玻璃入口，Glass() 也只剩 Off 一档，
        // 设置里改不回高档位；App 启动时仍强制 Off（见 App.axaml.cs）。
        p.Rows.Add(new ToggleRow(T("settings.appearance.newTopBar"), "Rx.Rows", () => S.NewTopBarLayout, v => S.NewTopBarLayout = v, T("settings.appearance.newTopBarDesc")));
        p.Rows.Add(new LinkRow(T("settings.appearance.dockOrder"), "Rx.DragHandleDots2", () => app.Nav.Push(new DockOrderViewModel(app))));

        p.MoreRows.Add(new LinkRow(T("settings.appearance.defaultView"), "Rx.Rows", () => p.ShowOptions(T("settings.appearance.defaultView"), DefaultViews,
            S.DefaultView, v => S.DefaultView = v), () => Loc.V(S.DefaultView)));
        p.MoreRows.Add(new LinkRow(T("settings.appearance.thumbnails"), "Rx.Image", () => p.ShowOptions(T("settings.appearance.thumbnails"), ThumbnailModes,
            S.Thumbnails, v => S.Thumbnails = v), () => Loc.V(S.Thumbnails)));
        p.MoreRows.Add(new LinkRow(T("settings.appearance.autoplay"), "Rx.Video", () => p.ShowOptions(T("settings.appearance.autoplay"), AutoplayModes,
            S.AutoplayMedia, v => S.AutoplayMedia = v), () => Loc.V(S.AutoplayMedia)));
        p.MoreRows.Add(new ToggleRow(T("settings.appearance.reduceMotion"), "Rx.Mix", () => S.ReduceMotion, v => S.ReduceMotion = v, T("settings.appearance.reduceMotionDesc")));
        p.MoreRows.Add(new ToggleRow(T("settings.appearance.lowData"), "Rx.ExclamationTriangle", () => S.LowDataMode, v => S.LowDataMode = v, T("settings.appearance.lowDataDesc")));
        p.MoreRows.Add(new LinkRow(T("settings.appearance.talkback"), "Rx.Accessibility", () => p.ComingSoon(T("settings.appearance.talkback"))));
        return p;
    }

    private static string AutoText(ThemeService t) => t.AutoDarkMode ? T("settings.appearance.followOs") : T("common.off");

    public static string GlassText(GlassQuality q) => q switch
    {
        GlassQuality.Off => T("common.off"),
        GlassQuality.Low => T("settings.glass.low"),
        GlassQuality.Medium => T("settings.glass.medium"),
        _ => T("settings.glass.high"),
    };

    // ── 外观 › 液态玻璃效果 ──
    // 第三刀（2026-12-02）：液态玻璃已彻底去掉，本页只剩 Off 一档且进入即强制 Off；
    // 即使经设置搜索等旧入口进来，也改不回 Low/Medium/High。
    public static SettingsPageViewModel Glass(AppServices app)
    {
        var g = GlassSettings.Current;
        g.Quality = GlassQuality.Off;
        var p = new SettingsPageViewModel(app, T("settings.appearance.glass"));
        p.Watch(g);
        p.Rows.Add(new NoteRow(T("settings.glass.note")));
        void Add(GlassQuality q, string desc) =>
            p.Rows.Add(new ChoiceRow(GlassText(q), () => g.Quality == q, () => g.Quality = q, desc));
        Add(GlassQuality.Off, T("settings.glass.offDesc"));
        p.MoreRows.Add(new ToggleRow(T("settings.glass.followSystem"), "Rx.Mobile", () => g.FollowSystemReduceTransparency,
            v => g.FollowSystemReduceTransparency = v, T("settings.glass.followSystemDesc")));
        return p;
    }

    // ── 通知 ──
    // 服务端 GET/PUT me/notification-settings 有五个键：push → 推送通知总开关，post_reply / comment_reply / mention → 同名子项，
    // community → 「关注社区的新帖」+「社区热门帖子」（服务端一个键管两种）。登录且非隐身时打开页面拉取、切换时 PUT（失败回滚 + toast）；
    // 其余子项（Bot、版务、声音、振动、免打扰、邮件摘要）服务端没有对应键，只存本地，行上注明「仅保存在本设备」。
    private static string LocalOnly => T("settings.notify.localOnly");
    // 云湖模式通知设置接口未通（YunhuPendingNotificationService 抛暂未开放）：只存本地不报错，
    // 系统推送亦未接（无通知渠道/后台服务），页面明示暂未开放，不装有效。原生后端才同步。
    private static bool CanSyncNotify(AppServices app) =>
        !Services.Data.AppConfig.Current.UseYunhu && app.Data.Auth.IsSignedIn && !app.IsIncognito;

    /// <summary>把服务端值写进本地设置（null 不动）。</summary>
    private static void ApplyNotify(Models.NotificationSettings r)
    {
        if (r.Push is { } push) S.NotificationsEnabled = push;
        if (r.PostReply is { } pr) S.NotifyPostReply = pr;
        if (r.CommentReply is { } cr) S.NotifyCommentReply = cr;
        if (r.Mention is { } m) S.NotifyMention = m;
        if (r.Community is { } c) { S.NotifyCommunityPost = c; S.NotifyCommunityPopular = c; }
    }

    private static async System.Threading.Tasks.Task LoadNotifyAsync(AppServices app)
    {
        if (!CanSyncNotify(app)) return;
        try { ApplyNotify(await app.Data.Notifications.GetSettingsAsync()); }
        catch (System.Exception) { /* 拉取失败保留本地值，不打扰 */ }
    }

    /// <summary>乐观更新：先改本地，再 PUT；失败把本地改回去并提示。</summary>
    private static async void PutNotify(AppServices app, Models.NotificationSettings patch, System.Action<bool> setLocal, bool value)
    {
        setLocal(value);
        if (!CanSyncNotify(app)) return;
        try { ApplyNotify(await app.Data.Notifications.UpdateSettingsAsync(patch)); }
        catch (System.Exception)
        {
            setLocal(!value);
            app.Toast(T("settings.notify.saveFailed"));
        }
    }

    public static SettingsPageViewModel Notifications(AppServices app)
    {
        var p = new SettingsPageViewModel(app, T("settings.notifications"));
        if (Services.Data.AppConfig.Current.UseYunhu)
            p.Rows.Add(new NoteRow(T("settings.notify.pushPending")));
        bool On() => S.NotificationsEnabled;
        p.Rows.Add(new ToggleRow(T("settings.notify.push"), "Rx.Bell", On,
            v => PutNotify(app, new() { Push = v }, x => S.NotificationsEnabled = x, v),
            subtitle: null) { SubtitleFunc = () => On() ? T("settings.notify.pushOn") : T("settings.notify.pushOff") });
        p.Rows.Add(new SectionRow(T("settings.notify.types")) { VisibleWhen = On });
        ToggleRow Sub(string title, string icon, System.Func<bool> get, System.Action<bool> set, string? sub = null) =>
            new(title, icon, get, set, sub) { VisibleWhen = On, IsIndented = true };
        void SetCommunity(bool x) { S.NotifyCommunityPost = x; S.NotifyCommunityPopular = x; }
        p.Rows.Add(Sub(T("settings.notify.postReply"), "Rx.ChatBubble", () => S.NotifyPostReply,
            v => PutNotify(app, new() { PostReply = v }, x => S.NotifyPostReply = x, v)));
        p.Rows.Add(Sub(T("settings.notify.commentReply"), "Rx.ChatBubble", () => S.NotifyCommentReply,
            v => PutNotify(app, new() { CommentReply = v }, x => S.NotifyCommentReply = x, v)));
        p.Rows.Add(Sub(T("settings.notify.mention"), "Rx.Person", () => S.NotifyMention,
            v => PutNotify(app, new() { Mention = v }, x => S.NotifyMention = x, v)));
        p.Rows.Add(Sub(T("settings.notify.communityPost"), "Rx.FileText", () => S.NotifyCommunityPost,
            v => PutNotify(app, new() { Community = v }, SetCommunity, v)));
        p.Rows.Add(Sub(T("settings.notify.botMessage"), "Rx.Face", () => S.NotifyBotMessage, v => S.NotifyBotMessage = v, LocalOnly));

        p.MoreVisibleWhen = On;
        p.MoreRows.Add(Sub(T("settings.notify.communityPopular"), "Rx.Star", () => S.NotifyCommunityPopular,
            v => PutNotify(app, new() { Community = v }, SetCommunity, v), T("settings.notify.communityPopularDesc")));
        p.MoreRows.Add(Sub(T("settings.notify.modRemoval"), "Rx.LockClosed", () => S.NotifyModRemoval, v => S.NotifyModRemoval = v,
            Loc.T("settings.notify.modRemovalDesc", LocalOnly)));
        p.MoreRows.Add(Sub(T("settings.notify.sound"), "Rx.SpeakerLoud", () => S.NotifySound, v => S.NotifySound = v, LocalOnly));
        p.MoreRows.Add(Sub(T("settings.notify.vibrate"), "Rx.Mobile", () => S.NotifyVibrate, v => S.NotifyVibrate = v, LocalOnly));
        p.MoreRows.Add(Sub(T("settings.notify.quietHours"), "Rx.Moon", () => S.QuietHours, v => S.QuietHours = v, LocalOnly));
        p.MoreRows.Add(new LinkRow(T("settings.notify.quietRange"), null, () => p.ShowOptions(T("settings.notify.quietHours"),
                new[] { "22:00 – 08:00", "23:00 – 07:00", "00:00 – 09:00" }, S.QuietHoursRange, v => S.QuietHoursRange = v),
            () => S.QuietHoursRange) { VisibleWhen = () => On() && S.QuietHours, IsIndented = true });
        p.MoreRows.Add(new LinkRow(T("settings.notify.emailDigest"), "Rx.EnvelopeClosed", () => p.ShowOptions(T("settings.notify.emailDigest"),
            DigestModes, S.EmailDigest, v => S.EmailDigest = v), () => Loc.V(S.EmailDigest), LocalOnly) { VisibleWhen = On });
        _ = LoadNotifyAsync(app);
        return p;
    }

    // ── 隐私与安全 ──
    public static SettingsPageViewModel Privacy(AppServices app)
    {
        var p = new SettingsPageViewModel(app, T("settings.privacy"));
        p.Rows.Add(new ToggleRow(T("settings.privacy.showNsfw"), "Rx.Avatar", () => S.ShowNsfw, v => S.ShowNsfw = v));
        p.Rows.Add(new ToggleRow(T("settings.privacy.blurNsfw"), "Rx.EyeClosed", () => S.BlurNsfw, v => S.BlurNsfw = v)
            { VisibleWhen = () => S.ShowNsfw, IsIndented = true });
        p.Rows.Add(new ToggleRow(T("settings.privacy.attribution"), "Rx.Image", () => S.SaveImageAttribution, v => S.SaveImageAttribution = v,
            T("settings.privacy.attributionDesc")));
        p.Rows.Add(new LinkRow(T("info.privacy.title"), "Rx.LockClosed", () => p.ComingSoon(T("info.privacy.title"))));
        p.Rows.Add(new SectionRow(T("settings.privacy.achievements")));
        p.Rows.Add(new ToggleRow(T("settings.privacy.showAchievements"), "Rx.Star", () => S.ShowAchievementsOnProfile, v => S.ShowAchievementsOnProfile = v,
            T("settings.privacy.showAchievementsDesc")));
        p.Rows.Add(new ToggleRow(T("settings.privacy.achievementNotify"), "Rx.Bell", () => S.NotifyAchievementUnlock, v => S.NotifyAchievementUnlock = v,
            T("settings.privacy.achievementNotifyDesc")));
        p.MoreRows.Add(new LinkRow(T("settings.privacy.ads"), "Rx.Mix", () => app.Sheets.Show(new Ads.AdPersonalizationSheetViewModel(app))));
        return p;
    }

    // ── 内容与语言 ──
    public static SettingsPageViewModel Content(AppServices app)
    {
        var p = new SettingsPageViewModel(app, T("settings.content"));
        p.Rows.Add(new LinkRow(T("settings.language"), "Rx.Globe", () => app.Nav.Push(Language(app)), () => Loc.V(S.AppLanguage)));
        p.Rows.Add(new LinkRow(T("settings.content.homeSort"), "Rx.Home", () => p.ShowOptions(T("settings.content.homeSort"),
            ContentPrefs.HomeSortLabels, S.HomeSort, v => S.HomeSort = v), () => Loc.V(S.HomeSort)));
        p.Rows.Add(new LinkRow(T("settings.content.commentSort"), "Rx.ChatBubble", () => p.ShowOptions(T("settings.content.commentSort"),
            ContentPrefs.CommentSortLabels, S.DefaultCommentSort, v => S.DefaultCommentSort = v),
            () => Loc.V(S.DefaultCommentSort)));
        p.Rows.Add(new LinkRow(T("settings.content.openLinks"), "Rx.ExternalLink", () => p.ShowOptions(T("settings.content.openLinks"),
            OpenLinkModes, S.OpenLinks, v => S.OpenLinks = v), () => Loc.V(S.OpenLinks)));
        p.Rows.Add(new ToggleRow(T("settings.content.highlight"), "Rx.MagnifyingGlass", () => S.HighlightKeywords, v => S.HighlightKeywords = v));
        p.Rows.Add(new ToggleRow(T("settings.content.jumpButton"), "Rx.ArrowDown", () => S.CommentJumpButton, v => S.CommentJumpButton = v));
        return p;
    }

    // ── 内容与语言 › 语言和翻译（帖子 / 评论菜单的「语言和翻译」直达这里） ──
    // 选择应用语言 → UserSettings.AppLanguage（持久化）→ Loc 切换词典 → MainViewModel 重建主界面并回到本页。
    public static SettingsPageViewModel Language(AppServices app)
    {
        var p = new SettingsPageViewModel(app, T("settings.language"));
        p.Rows.Add(new SectionRow(T("settings.language.app")));
        foreach (var lang in Languages)
            p.Rows.Add(new ChoiceRow(Loc.V(lang), () => S.AppLanguage == lang, () => S.AppLanguage = lang,
                lang == FollowSystem ? Loc.T("settings.language.systemDesc", Loc.V(Loc.SystemLanguage() == Loc.En ? "English" : "简体中文")) : null));  // i18n:keep 规范值
        p.Rows.Add(new SectionRow(T("settings.language.translation")));
        p.Rows.Add(new ToggleRow(T("settings.language.autoTranslate"), "Rx.Globe", () => S.AutoTranslate, v => S.AutoTranslate = v,
            T("settings.language.autoTranslateDesc")));
        p.Rows.Add(new LinkRow(T("settings.language.translateTo"), null, () => p.ShowOptions(T("settings.language.translateTo"),
                TranslateTargets, S.TranslateTarget, v => S.TranslateTarget = v),
            () => Loc.V(S.TranslateTarget)) { VisibleWhen = () => S.AutoTranslate, IsIndented = true });
        p.Rows.Add(new ToggleRow(T("settings.language.showTranslateBanner"), "Rx.Globe", () => S.ShowTranslateBanner, v => S.ShowTranslateBanner = v,
            T("settings.language.showTranslateBannerDesc")));
        // 翻译引擎：端侧是可选项，用户主动选了 ML Kit 才出现下载测试行；不选不下载不占空间。
        p.Rows.Add(new LinkRow(T("settings.language.engine"), "Rx.Globe", () => p.ShowOptions(T("settings.language.engine"),
                TranslateEngines, S.TranslateEngine, v => S.TranslateEngine = v),
            () => Loc.V(S.TranslateEngine), subtitle: T("settings.language.engineDesc")));
        p.Rows.Add(new LinkRow(T("settings.language.mlkitTest"), null, () => _ = RunMlKitTestAsync(p),
            subtitle: T("settings.language.mlkitTestDesc"))
        {
            VisibleWhen = () => S.TranslateEngine == MlKitEngine,
            IsIndented = true,
            SubtitleFunc = () => OnDeviceTranslate.LastTestStatus ?? T("settings.language.mlkitTestDesc"),
        });
        return p;
    }

    /// <summary>ML Kit 端侧验证：下载英文→中文模型（约 30MB）+ 翻一句示例，状态写回测试行副标题。</summary>
    private static async System.Threading.Tasks.Task RunMlKitTestAsync(SettingsPageViewModel p)
    {
        if (OnDeviceTranslate.TestRunning) return;
        if (OnDeviceTranslate.Current is not { } translator)
        {
            OnDeviceTranslate.LastTestStatus = T("settings.language.mlkitUnsupported");
            p.Refresh();
            return;
        }
        OnDeviceTranslate.TestRunning = true;
        OnDeviceTranslate.LastTestStatus = "下载模型中…（约 30MB）";  // i18n:keep 测试状态
        p.Refresh();
        try
        {
            var r = await translator.TestEnglishToChineseAsync();
            OnDeviceTranslate.LastTestStatus = r.Ok
                ? $"下载 {r.DownloadMs / 1000.0:0.0}s · 翻译 {r.TranslateMs}ms · {r.Output}"
                : $"失败（下载 {r.DownloadMs / 1000.0:0.0}s）：{r.Error}";
        }
        catch (System.Exception ex)
        {
            OnDeviceTranslate.LastTestStatus = "失败：" + ex.Message;
        }
        finally
        {
            OnDeviceTranslate.TestRunning = false;
            p.Refresh();
        }
    }

    // ── 开发者选项（Release 连点版本号 5 次解锁后才有入口，Debug 默认可见）──
    public static SettingsPageViewModel Developer(AppServices app)
    {
        var p = new SettingsPageViewModel(app, T("settings.dev.title"));
        p.Rows.Add(new NoteRow(T("settings.dev.note")));
        p.Rows.Add(new ToggleRow(T("settings.dev.title"), "Rx.Code",
            () => DevOptionsGate.IsVisible,
            v => { if (!v) { Ynhuit.Services.Perf.StallProbe.Current.SetEnabled(false); DevOptionsGate.Lock(); app.Mcp.Stop(); app.Toast("开发者选项已关闭"); } },
            "关闭后重新隐藏，连点版本号 5 次再解锁"));
        p.Rows.Add(new LinkRow(T("settings.group.version"), "Rx.InfoCircled", () => { },
            () => Branding.Brand.Version) { ShowChevron = false });
        p.Rows.Add(new LinkRow(T("settings.dev.build"), "Rx.Code", () => { },
#if DEBUG
            () => "Debug") { ShowChevron = false });
#else
            () => "Release") { ShowChevron = false });
#endif
        // 机器人设置移入开发者隐藏区，同门控（Release 未解锁不可见）
        p.Rows.Add(new LinkRow(T("settings.bots"), "Rx.Face", () => app.OpenBotPanel?.Invoke(null),
            subtitle: T("settings.home.botsDesc")));
        p.Rows.Add(new ToggleRow("卡顿探针", "Rx.Code",
            () => Ynhuit.Services.Perf.StallProbe.Current.IsEnabled,
            v => Ynhuit.Services.Perf.StallProbe.Current.SetEnabled(v),
            "帧口径掉帧浮层与 stall.log；默认关，关闭开发者选项同步停"));
        p.Rows.Add(new LinkRow(T("settings.help.exportVideoLog"), "Rx.InfoCircled", () => _ = app.ExportLogAsync(video: true)));
        p.Rows.Add(new LinkRow(T("settings.dev.exportAppLog"), "Rx.InfoCircled", () => _ = app.ExportLogAsync(video: false)));
        // 本地 MCP（开发者隐藏、仅本机回环配对；危险操作待确认在此批准）
        p.Rows.Add(new SectionRow("本地 MCP"));
        // 开启双重门控：开发者解锁 + 输入自己 ID；关闭直接关
        p.Rows.Add(new LinkRow("启用本地 MCP（127.0.0.1:8765）", "Rx.Code",
            () => app.Sheets.Show(new McpEnableSheetViewModel(app)),
            () => UserSettings.Current.McpEnabled && app.Mcp.IsRunning ? "已开启" : "未开启",
            subtitle: "开启需输入自己的云湖 ID"));
        p.Rows.Add(new LinkRow("关闭本地 MCP", "Rx.Code",
            () => { UserSettings.Current.McpEnabled = false; app.Mcp.Stop(); app.Toast("本地 MCP 已关闭"); }));
        p.Rows.Add(new LinkRow("生成配对码（读+写）", "Rx.Code",
            () => app.Toast("配对码 " + app.Mcp.GeneratePairingCode(allowWrite: true, allowDangerous: false) + "（5 分钟内 POST /pair）")));
        p.Rows.Add(new LinkRow("生成配对码（含危险操作）", "Rx.Code",
            () => app.Toast("配对码 " + app.Mcp.GeneratePairingCode(allowWrite: true, allowDangerous: true) + "（危险操作仍需逐次确认）")));
        p.Rows.Add(new LinkRow("撤销已配对 token", "Rx.Code",
            () => { app.Mcp.RevokeToken(); app.Toast("已撤销 MCP token"); }));
        foreach (var pending in app.Mcp.Pending)
        {
            var captured = pending;
            p.Rows.Add(new LinkRow("待确认：" + captured.Summary, "Rx.Code",
                () => { app.Mcp.ApproveConfirmation(captured.Id); app.Toast("已批准，agent 带 confirmation_id 再次调用即执行"); },
                subtitle: "点按批准 · 编号 " + captured.Id));
            p.Rows.Add(new LinkRow("拒绝：" + captured.Summary, "Rx.Code",
                () => { app.Mcp.RejectConfirmation(captured.Id); app.Toast("已拒绝"); }));
        }
        return p;
    }

    // ── 帮助与关于 ──
    public static SettingsPageViewModel Help(AppServices app)
    {
        var p = new SettingsPageViewModel(app, T("settings.help")) { Footer = Loc.T("common.version", Branding.Brand.Version) };
        p.Rows.Add(new LinkRow(T("settings.help.center"), "Rx.QuestionMarkCircled", () => p.ComingSoon(T("settings.help.center"))));
        p.Rows.Add(new LinkRow(T("settings.help.report"), "Rx.EnvelopeClosed", () => p.ComingSoon(T("settings.help.report"))));
        p.Rows.Add(new LinkRow(Loc.T("settings.help.visit", "v/bugs"), "Rx.Code",
            () => Community.CommunityViewModel.OpenById(app, "1112")));
        p.Rows.Add(new SectionRow(T("settings.help.about")));
        p.Rows.Add(new LinkRow(T("info.rules.title"), "Rx.FileText", () => app.Nav.Push(Shell.InfoPageViewModel.For(app, "rules")!)));
        p.Rows.Add(new LinkRow(T("info.privacy.title"), "Rx.LockClosed", () => app.Nav.Push(Shell.InfoPageViewModel.For(app, "privacy")!)));
        p.Rows.Add(new LinkRow(T("info.agreement.title"), "Rx.Person", () => app.Nav.Push(Shell.InfoPageViewModel.For(app, "agreement")!)));
        p.Rows.Add(new LinkRow(T("info.yunhu-agreement.title"), "Rx.Person", () => app.Nav.Push(Shell.InfoPageViewModel.For(app, "yunhu-agreement")!)));
        p.Rows.Add(new LinkRow(T("info.yunhu-privacy.title"), "Rx.LockClosed", () => app.Nav.Push(Shell.InfoPageViewModel.For(app, "yunhu-privacy")!)));
        p.MoreRows.Add(new LinkRow(T("info.credits.title"), "Rx.FileText", () => app.Nav.Push(Shell.InfoPageViewModel.For(app, "credits")!)));
        return p;
    }
}
