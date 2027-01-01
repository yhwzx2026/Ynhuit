using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.Community;
using Ynhuit.ViewModels.CreateCommunity;
using Ynhuit.ViewModels.Home;

namespace Ynhuit.ViewModels.Shell;

/// <summary>左侧抽屉：流行/最新、创建社区、可折叠分组（你的社区 / 关于）。</summary>
public partial class DrawerViewModel : ObservableObject
{
    private readonly AppServices _app;
    private readonly System.Action _close;

    public DrawerViewModel(AppServices app, System.Action close)
    {
        _app = app;
        _close = close;
        app.CurrentAccountChanged += (_, _) => { OnPropertyChanged(nameof(AvatarUrl)); OnPropertyChanged(nameof(AccountTitle)); };
        app.Tabs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TabBarViewModel.ShowDiscover)) OnPropertyChanged(nameof(ShowDiscover));
        };
        app.CommunitiesChanged += (_, _) => { _ = LoadCommunitiesAsync(); };
        // 开发者入口与设置开发者选项同门控：Release 未解锁隐藏，连点版本号解锁后即时出现
        UserSettings.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UserSettings.DeveloperOptionsUnlocked))
                OnPropertyChanged(nameof(ShowDevHome));
        };
        _ = LoadCommunitiesAsync();
    }

    /// <summary>「你的社区」：ICommunityService.GetMyCommunitiesAsync 里已加入的社区。</summary>
    public System.Collections.ObjectModel.ObservableCollection<DrawerCommunity> Communities { get; } = new();

    private async System.Threading.Tasks.Task LoadCommunitiesAsync()
    {
        try
        {
            var list = await _app.Data.Communities.GetMyCommunitiesAsync();
            Communities.Clear();
            foreach (var c in list)
                if (c.IsSubscribed) Communities.Add(new DrawerCommunity(_app, c));
        }
        catch (System.Exception e) { _app.ReportError(e); }
    }

    // ---- 账户头像菜单（隐身模式入口） ----
    public bool IsIncognito => _app.IsIncognito;
    public string AvatarUrl => _app.CurrentAccount.Avatar;
    public string AccountTitle => _app.IsIncognito ? Loc.T("drawer.incognito") : _app.CurrentAccount.Name;

    [RelayCommand]
    private void OpenAccounts()
    {
        _close();
        _app.Sheets.Show(new Profile.AccountSheetViewModel(_app, null));
    }

    [RelayCommand]
    private void ToggleIncognito()
    {
        _close();
        if (_app.IsIncognito) _app.ExitIncognito(); else _app.EnterIncognito();
    }

    [ObservableProperty]
    public partial bool CommunitiesExpanded { get; set; } = true;

    [ObservableProperty]
    public partial bool AboutExpanded { get; set; } = true;

    [ObservableProperty]
    public partial bool CustomFeedFavorite { get; set; }

    [RelayCommand] private void ToggleCommunities() => CommunitiesExpanded = !CommunitiesExpanded;
    [RelayCommand] private void ToggleAbout() => AboutExpanded = !AboutExpanded;
    [RelayCommand] private void ToggleCustomFavorite() => CustomFeedFavorite = !CustomFeedFavorite;

    [RelayCommand]
    private void CreateCommunity() { _close(); _app.Nav.Push(new CreateCommunityViewModel(_app)); }

    [RelayCommand]
    private void OpenCommunity(DrawerCommunity c) { _close(); CommunityViewModel.Open(_app, c.Info.Name, c.Info); }

    /// <summary>「全部社区」：原「社区」Tab 的列表（底部第二个 Tab 已换成 Bots）。</summary>
    [RelayCommand]
    private void OpenAllCommunities() { _close(); _app.Nav.Push(new CommunitiesTabViewModel(_app) { IsPage = true }); }

    /// <summary>「发现社区」（社区推荐页）：只对注册 1 个月内的新成员显示（与旧 dock 的 Discover Tab 同一条规则，
    /// 见 TabBarViewModel.ShowDiscover；Mock 数据下始终显示）。入口在抽屉里，dock 里不再放 Discover。</summary>
    public bool ShowDiscover => _app.Tabs.ShowDiscover;

    [RelayCommand]
    private void OpenDiscover() { _close(); _app.Tabs.Selected = AppTab.Discover; }

    public bool ShowDevHome => DevOptionsGate.IsVisible;

    [RelayCommand]
    private void OpenDevHome() { _close(); _app.Nav.Push(new DevHomeViewModel(_app)); }

    /// <summary>抽屉里的其余条目：流行 / 最新 → 全站信息流页（feed/popular）；定制信息流 → 列表页；
    /// 资源 → 设置「帮助与关于」；规则 / 隐私 / 协议 / 致谢 → 静态说明页；游戏 / Pro 服务端暂无 → Toast。</summary>
    [RelayCommand]
    private void Open(string key)
    {
        _close();
        ViewModelBase? page = key switch
        {
            "popular" => Feed.FeedPageViewModel.Popular(_app),
            "latest" => Feed.FeedPageViewModel.Latest(_app),
            "custom-feed" => new CustomFeedsViewModel(_app),
            "resources" => Settings.SettingsPages.Help(_app),
            _ => InfoPageViewModel.For(_app, key),
        };
        if (page is not null) _app.Nav.Push(page);
        else _app.Toast(Services.Data.Http.HttpCompat.PendingMessage);
    }
}

/// <summary>侧边栏里的一个社区（图标 + 名称 + 收藏星标）。</summary>
public partial class DrawerCommunity : ObservableObject
{
    private readonly AppServices _app;

    public DrawerCommunity(AppServices app, CommunityInfo info)
    {
        _app = app;
        Info = info;
    }

    public CommunityInfo Info { get; }
    public string Title => "v/" + Info.Name;
    public string? IconUrl => Info.Icon;
    public bool HasIcon => !string.IsNullOrEmpty(Info.Icon);

    [ObservableProperty] public partial bool IsFavorite { get; set; }

    [RelayCommand]
    private async System.Threading.Tasks.Task ToggleFavorite()
    {
        IsFavorite = !IsFavorite;
        try { await _app.Data.Communities.SetFavoriteAsync(Info.Name, IsFavorite); }
        catch (System.Exception e) { IsFavorite = !IsFavorite; _app.ReportError(e); }
    }
}
