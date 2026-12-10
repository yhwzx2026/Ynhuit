using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Settings;

/// <summary>
/// 设置首页：只列分类（渐进披露），每行进入一个子页面。具体选项见 <see cref="SettingsPages"/>。
/// <see cref="OpenCommand"/> 仍接受旧的选项键（"dark-theme"、"comment-sort"…），外部入口和截图脚本不用改。
/// </summary>
public partial class SettingsViewModel : SettingsPageViewModel
{
    public SettingsViewModel(AppServices app) : base(app, Loc.T("settings.title"))
    {
        Rows.Add(new LinkRow(Loc.T("settings.account"), "Rx.Avatar", () => Open("account"), subtitle: Loc.T("settings.home.accountDesc", app.CurrentAccount.Name)));
        Rows.Add(new LinkRow(Loc.T("settings.appearance"), "Rx.Half2", () => Open("appearance"), subtitle: Loc.T("settings.home.appearanceDesc")));
        Rows.Add(new LinkRow(Loc.T("settings.notifications"), "Rx.Bell", () => Open("notifications"), subtitle: Loc.T("settings.home.notificationsDesc")));
        Rows.Add(new LinkRow(Loc.T("settings.privacy"), "Rx.LockClosed", () => Open("privacy"), subtitle: Loc.T("settings.home.privacyDesc")));
        Rows.Add(new LinkRow(Loc.T("settings.content"), "Rx.Globe", () => Open("content"), subtitle: Loc.T("settings.home.contentDesc")));
        Rows.Add(new LinkRow("Bots", "Rx.Face", () => Open("bots"), subtitle: Loc.T("settings.home.botsDesc")));
        Rows.Add(new LinkRow(Loc.T("settings.help"), "Rx.QuestionMarkCircled", () => Open("help"), subtitle: Loc.T("settings.home.helpDesc")));
        Footer = Loc.T("common.version", Branding.Brand.Version);
    }

    /// <summary>设计器预览用。</summary>
    public SettingsViewModel() : this(new AppServices()) { }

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
            case "glass": App.Nav.Push(SettingsPages.Glass(App)); break;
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
