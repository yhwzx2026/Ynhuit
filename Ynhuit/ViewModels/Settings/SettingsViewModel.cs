using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Settings;

/// <summary>
/// 设置首页：只列分类（渐进披露），每行进入一个子页面。具体选项见 <see cref="SettingsPages"/>。
/// <see cref="OpenCommand"/> 仍接受旧的选项键（"dark-theme"、"comment-sort"…），外部入口和截图脚本不用改。
/// </summary>
public partial class SettingsViewModel : SettingsPageViewModel
{
    /// <summary>设置首页：按设置页的分组平铺现有设置项（常规 / Ynhuit Premium / 语言设置 / 查看选项 /
    /// 数据使用情况 / 辅助功能 / 深色模式 / 高级 / 关于 / 支持 / 版本信息）。一项都没删：通知页（服务端同步复杂）
    /// 与账户页、Bots 仍以链接行进子页；其余简单行直接平铺，复用同一 UserSettings / ThemeService 后台；
    /// 各子页本身保留（Open(key) 与 SettingsPages.* 直达入口都不动）。「Ynhuit Premium」分组。</summary>
    public SettingsViewModel(AppServices app) : base(app, Loc.T("settings.title"))
    {
        var s = UserSettings.Current;
        var t = App.Theme;

        // 常规
        Rows.Add(new SectionRow(Loc.T("settings.group.general")));
        Rows.Add(new LinkRow(Loc.T("settings.account.settingsFor", app.CurrentAccount.Name), "Rx.Avatar",
            () => Open("account"), subtitle: Loc.T("settings.account.settingsDesc")));
        Rows.Add(new LinkRow(Loc.T("settings.account.signOut"), "Rx.Exit", () => _ = app.Data.Auth.SignOutAsync()) { ShowChevron = false });

        // Ynhuit Premium
        Rows.Add(new SectionRow(Loc.T("settings.group.premium")));
        Rows.Add(new LinkRow(Loc.T("settings.account.premium"), "Rx.Star", () => App.Toast("请到云湖官方客户端中订阅")));

        // 语言设置
        Rows.Add(new SectionRow(Loc.T("settings.group.language")));
        Rows.Add(new LinkRow(Loc.T("settings.language"), "Rx.Globe", () => Open("language"), () => Loc.V(s.AppLanguage)));

        // 查看选项
        Rows.Add(new SectionRow(Loc.T("settings.group.view")));
        Rows.Add(new LinkRow(Loc.T("settings.appearance.defaultView"), "Rx.Rows", () => ShowOptions(Loc.T("settings.appearance.defaultView"), SettingsPages.DefaultViews,
            s.DefaultView, v => s.DefaultView = v), () => Loc.V(s.DefaultView)));
        Rows.Add(new LinkRow(Loc.T("settings.appearance.thumbnails"), "Rx.Image", () => ShowOptions(Loc.T("settings.appearance.thumbnails"), SettingsPages.ThumbnailModes,
            s.Thumbnails, v => s.Thumbnails = v), () => Loc.V(s.Thumbnails)));
        Rows.Add(new ToggleRow(Loc.T("settings.privacy.showNsfw"), "Rx.Avatar", () => s.ShowNsfw, v => s.ShowNsfw = v));
        Rows.Add(new ToggleRow(Loc.T("settings.privacy.blurNsfw"), "Rx.EyeClosed", () => s.BlurNsfw, v => s.BlurNsfw = v)
            { VisibleWhen = () => s.ShowNsfw, IsIndented = true });
        Rows.Add(new ToggleRow(Loc.T("settings.privacy.showGlobalPinned"), "Rx.Star", () => s.ShowGlobalPinnedPost, v => s.ShowGlobalPinnedPost = v,
            Loc.T("settings.privacy.showGlobalPinnedDesc")));
        Rows.Add(new ToggleRow(Loc.T("settings.privacy.showAchievements"), "Rx.Star", () => s.ShowAchievementsOnProfile, v => s.ShowAchievementsOnProfile = v,
            Loc.T("settings.privacy.showAchievementsDesc")));
        Rows.Add(new ToggleRow(Loc.T("settings.appearance.newTopBar"), "Rx.Rows", () => s.NewTopBarLayout, v => s.NewTopBarLayout = v,
            Loc.T("settings.appearance.newTopBarDesc")));
        Rows.Add(new LinkRow(Loc.T("settings.appearance.dockOrder"), "Rx.DragHandleDots2", () => App.Nav.Push(new DockOrderViewModel(App))));

        // 数据使用情况
        Rows.Add(new SectionRow(Loc.T("settings.group.data")));
        Rows.Add(new ToggleRow(Loc.T("settings.appearance.lowData"), "Rx.ExclamationTriangle", () => s.LowDataMode, v => s.LowDataMode = v, Loc.T("settings.appearance.lowDataDesc")));

        // 辅助功能
        Rows.Add(new SectionRow(Loc.T("settings.group.accessibility")));
        Rows.Add(new LinkRow(Loc.T("settings.appearance.fontSize"), "Rx.FontSize", () => ShowOptions(Loc.T("settings.appearance.fontSize"), SettingsPages.FontSizes,
            s.FontSize, v => s.FontSize = v), () => Loc.V(s.FontSize)));
        Rows.Add(new LinkRow(Loc.T("settings.appearance.autoplay"), "Rx.Video", () => ShowOptions(Loc.T("settings.appearance.autoplay"), SettingsPages.AutoplayModes,
            s.AutoplayMedia, v => s.AutoplayMedia = v), () => Loc.V(s.AutoplayMedia)));
        Rows.Add(new ToggleRow(Loc.T("settings.appearance.reduceMotion"), "Rx.Mix", () => s.ReduceMotion, v => s.ReduceMotion = v, Loc.T("settings.appearance.reduceMotionDesc")));
        Rows.Add(new LinkRow(Loc.T("settings.appearance.talkback"), "Rx.Accessibility", () => ComingSoon(Loc.T("settings.appearance.talkback"))));

        // 深色模式
        Rows.Add(new SectionRow(Loc.T("settings.group.dark")));
        Rows.Add(new LinkRow(Loc.T("settings.appearance.autoDark"), "Rx.Gear", () => ShowOptions(Loc.T("settings.appearance.autoDark"),
                new[] { new OptionItem(Loc.T("settings.appearance.followOs"), Loc.T("settings.appearance.followOsDesc"), "os"), new OptionItem(Loc.T("common.off"), value: "off") },
                t.AutoDarkMode ? "os" : "off", v => t.AutoDarkMode = v != "off"),
            () => t.AutoDarkMode ? Loc.T("settings.appearance.followOs") : Loc.T("common.off")));
        Rows.Add(new ToggleRow(Loc.T("settings.appearance.dark"), "Rx.Moon", () => t.IsDark, v => { if (!t.AutoDarkMode) t.DarkMode = v; })
            { VisibleWhen = () => !t.AutoDarkMode, IsIndented = true });
        Rows.Add(new LinkRow(Loc.T("settings.appearance.lightTheme"), "Rx.Sun", () => ShowOptions(Loc.T("settings.appearance.lightTheme"), SettingsPages.LightThemes,
            s.LightTheme, v => s.LightTheme = v), () => Loc.V(s.LightTheme)));
        Rows.Add(new LinkRow(Loc.T("settings.appearance.darkTheme"), "Rx.Half2", () => ShowOptions(Loc.T("settings.appearance.darkTheme"),
            SettingsPages.DarkThemeOptions(), t.DarkTheme, v => t.DarkTheme = v), () => Loc.V(t.DarkTheme)));

        // 高级
        Rows.Add(new SectionRow(Loc.T("settings.group.advanced")));
        Rows.Add(new LinkRow(Loc.T("settings.content.homeSort"), "Rx.Home", () => ShowOptions(Loc.T("settings.content.homeSort"),
            ContentPrefs.HomeSortLabels, s.HomeSort, v => s.HomeSort = v), () => Loc.V(s.HomeSort)));
        Rows.Add(new LinkRow(Loc.T("settings.content.commentSort"), "Rx.ChatBubble", () => ShowOptions(Loc.T("settings.content.commentSort"),
            ContentPrefs.CommentSortLabels, s.DefaultCommentSort, v => s.DefaultCommentSort = v), () => Loc.V(s.DefaultCommentSort)));
        Rows.Add(new LinkRow(Loc.T("settings.content.openLinks"), "Rx.ExternalLink", () => ShowOptions(Loc.T("settings.content.openLinks"),
            SettingsPages.OpenLinkModes, s.OpenLinks, v => s.OpenLinks = v), () => Loc.V(s.OpenLinks)));
        Rows.Add(new ToggleRow(Loc.T("settings.content.highlight"), "Rx.MagnifyingGlass", () => s.HighlightKeywords, v => s.HighlightKeywords = v));
        Rows.Add(new ToggleRow(Loc.T("settings.content.jumpButton"), "Rx.ArrowDown", () => s.CommentJumpButton, v => s.CommentJumpButton = v));
        Rows.Add(new ToggleRow(Loc.T("settings.privacy.attribution"), "Rx.Image", () => s.SaveImageAttribution, v => s.SaveImageAttribution = v,
            Loc.T("settings.privacy.attributionDesc")));
        Rows.Add(new ToggleRow(Loc.T("settings.privacy.achievementNotify"), "Rx.Bell", () => s.NotifyAchievementUnlock, v => s.NotifyAchievementUnlock = v,
            Loc.T("settings.privacy.achievementNotifyDesc")));
        Rows.Add(new LinkRow(Loc.T("settings.privacy.ads"), "Rx.Mix", () => App.Sheets.Show(new Ynhuit.ViewModels.Ads.AdPersonalizationSheetViewModel(App))));
        Rows.Add(new LinkRow(Loc.T("settings.notifications"), "Rx.Bell", () => Open("notifications"), subtitle: Loc.T("settings.home.notificationsDesc")));

        // 关于（帮助页「关于」分区的行平铺到首页；帮助页本身保留，仍可经 Open("help") 到达）
        Rows.Add(new SectionRow(Loc.T("settings.group.about")));
        Rows.Add(new LinkRow(Loc.T("info.rules.title"), "Rx.FileText", () => App.Nav.Push(Ynhuit.ViewModels.Shell.InfoPageViewModel.For(App, "rules")!)));
        Rows.Add(new LinkRow(Loc.T("info.privacy.title"), "Rx.LockClosed", () => App.Nav.Push(Ynhuit.ViewModels.Shell.InfoPageViewModel.For(App, "privacy")!)));
        Rows.Add(new LinkRow(Loc.T("info.agreement.title"), "Rx.Person", () => App.Nav.Push(Ynhuit.ViewModels.Shell.InfoPageViewModel.For(App, "agreement")!)));
        Rows.Add(new LinkRow(Loc.T("info.yunhu-agreement.title"), "Rx.Person", () => App.Nav.Push(Ynhuit.ViewModels.Shell.InfoPageViewModel.For(App, "yunhu-agreement")!)));
        Rows.Add(new LinkRow(Loc.T("info.yunhu-privacy.title"), "Rx.LockClosed", () => App.Nav.Push(Ynhuit.ViewModels.Shell.InfoPageViewModel.For(App, "yunhu-privacy")!)));
        Rows.Add(new LinkRow(Loc.T("info.credits.title"), "Rx.FileText", () => App.Nav.Push(Ynhuit.ViewModels.Shell.InfoPageViewModel.For(App, "credits")!)));

        // 支持
        Rows.Add(new SectionRow(Loc.T("settings.group.support")));
        Rows.Add(new LinkRow(Loc.T("settings.help.center"), "Rx.QuestionMarkCircled", () => ComingSoon(Loc.T("settings.help.center"))));
        Rows.Add(new LinkRow(Loc.T("settings.help.report"), "Rx.EnvelopeClosed", () => ComingSoon(Loc.T("settings.help.report"))));
        // 支持访问 v/bugs：真板块 yunhu://alley-detail?id=1112，按 id 拉资料进板块
        Rows.Add(new LinkRow(Loc.T("settings.help.visit", "v/bugs"), "Rx.Code",
            () => Community.CommunityViewModel.OpenById(App, "1112")));

        // APP 更新（关于/版本上方）：自动开关 / 频率 / 手动检查；GitHub 通道就绪，Gitee 镜像未就绪如实标注
        Rows.Add(new SectionRow("APP 更新"));
        Rows.Add(new ToggleRow("自动检查更新", "Rx.InfoCircled", () => s.AutoCheckUpdate, v => s.AutoCheckUpdate = v));
        Rows.Add(new LinkRow("检查频率", "Rx.InfoCircled", () => ShowOptions("检查频率",
            new[] { new OptionItem("每天", value: "每天"), new OptionItem("每周", value: "每周"), new OptionItem("手动", value: "手动") },
            s.UpdateFrequency, v => s.UpdateFrequency = v), () => s.UpdateFrequency));
        Rows.Add(new LinkRow("检查更新", "Rx.InfoCircled", () => _ = CheckUpdateAsync(manual: true),
            subtitle: "GitHub 已就绪 · Gitee 镜像未就绪"));
        if (s.AutoCheckUpdate && s.UpdateFrequency != "手动") _ = CheckUpdateAsync(manual: false);

        // 版本信息（版本号行可点：Release 连点 5 次解锁开发者选项；Footer 保留）
        Rows.Add(new SectionRow(Loc.T("settings.group.version")));
        Rows.Add(new LinkRow("关于 Ynhuit", "Rx.InfoCircled",
            () => App.Nav.Push(new Shell.AboutViewModel(App)),
            () => Branding.Brand.Version));
        Rows.Add(new LinkRow(Loc.T("settings.group.version"), "Rx.InfoCircled", TapVersion,
            () => Branding.Brand.Version) { ShowChevron = false });
        Rows.Add(new LinkRow(Loc.T("settings.dev.title"), "Rx.Code",
            () => App.Nav.Push(SettingsPages.Developer(App)))
            { VisibleWhen = () => DevOptionsGate.IsVisible });
        Footer = Loc.T("common.version", Branding.Brand.Version);
    }

    /// <summary>设计器预览用。</summary>
    public SettingsViewModel() : this(new AppServices()) { }

    private async System.Threading.Tasks.Task CheckUpdateAsync(bool manual)
    {
        var s = UserSettings.Current;
        var now = System.DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!manual)
        {
            var interval = s.UpdateFrequency == "每周" ? 7 * 86400L : 86400L;
            if (now - s.LastUpdateCheckAt < interval) return;
        }
        s.LastUpdateCheckAt = now;
        if (manual) App.Toast("正在检查更新…");
        var (update, message) = await AppUpdate.CheckAsync();
        if (update is null) { if (manual) App.Toast(message); return; }
        App.Toast(message + "，正在下载…");
        var (path, dlMessage) = await AppUpdate.DownloadAndVerifyAsync(update);
        if (path is null) { App.Toast(dlMessage); return; }
        if (!Platform.ApkInstaller.Install(path)) App.Toast("已下载校验完成，但无法打开系统安装器");
    }

    private void TapVersion()
    {
        var left = DevOptionsGate.TapVersion();
        if (left == 0)
        {
            Refresh();
            App.Toast(Loc.T("settings.dev.unlocked"));
        }
        else if (left <= 2)
        {
            App.Toast(Loc.T("settings.dev.tapsLeft", left));
        }
    }

    /// <summary>退出登录：清除会话，MainViewModel 收到 SessionChanged 后回到开始界面。</summary>
    [RelayCommand] private Task SignOut() => App.Data.Auth.SignOutAsync();

    [RelayCommand]
    private void Open(string key)
    {
        var s = UserSettings.Current;
        var t = App.Theme;
        switch (key)
        {
            // 分类子页
            case "account": App.Nav.Push(SettingsPages.Account(App)); break;
            case "appearance": App.Nav.Push(SettingsPages.Appearance(App)); break;
            case "dock-order": App.Nav.Push(new DockOrderViewModel(App)); break;
            case "notifications": App.Nav.Push(SettingsPages.Notifications(App)); break;
            case "privacy": App.Nav.Push(SettingsPages.Privacy(App)); break;
            case "content": App.Nav.Push(SettingsPages.Content(App)); break;
            case "language": App.Nav.Push(SettingsPages.Language(App)); break;
            case "help": App.Nav.Push(SettingsPages.Help(App)); break;
            case "bots":
                // 「我的 Bots」已并入底部 Bots Tab：直接打开第一个 bot 的管理面板
                App.OpenBotPanel?.Invoke(null);
                break;
            // 旧的单选键（直接弹单选面板）
            case "default-view": ShowOptions(Loc.T("settings.appearance.defaultView"), SettingsPages.DefaultViews, s.DefaultView, v => s.DefaultView = v); break;
            case "thumbnails": ShowOptions(Loc.T("settings.appearance.thumbnails"), SettingsPages.ThumbnailModes, s.Thumbnails, v => s.Thumbnails = v); break;
            case "light-theme": ShowOptions(Loc.T("settings.appearance.lightTheme"), SettingsPages.LightThemes, s.LightTheme, v => s.LightTheme = v); break;
            case "dark-theme":
                ShowOptions(Loc.T("settings.appearance.darkTheme"), SettingsPages.DarkThemeOptions(), t.DarkTheme, v => t.DarkTheme = v);
                break;
            case "open-links": ShowOptions(Loc.T("settings.content.openLinks"), SettingsPages.OpenLinkModes, s.OpenLinks, v => s.OpenLinks = v); break;
            case "comment-sort":
                ShowOptions(Loc.T("settings.content.commentSort"), ContentPrefs.CommentSortLabels, s.DefaultCommentSort, v => s.DefaultCommentSort = v);
                break;
        }
    }
}
