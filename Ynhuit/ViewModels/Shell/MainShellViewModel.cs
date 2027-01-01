using System.ComponentModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;
using Ynhuit.ViewModels.Community;
using Ynhuit.ViewModels.Inbox;
using Ynhuit.ViewModels.Feed;
using Ynhuit.ViewModels.Profile;

namespace Ynhuit.ViewModels.Shell;

/// <summary>
/// 根页面：底部 Tab + 左侧抽屉。各 Tab 页面常驻，切换时保留滚动位置等状态。
/// 返回键：先关抽屉，再回到「主页」Tab，最后交给系统（退出）。
/// </summary>
public partial class MainShellViewModel : ViewModelBase, IBackHandler, IFullBleedPage
{
    public MainShellViewModel(AppServices app)
    {
        App = app;
        Home = new HomeFeedViewModel(app, OpenDrawer);
        Bots = new Ynhuit.ViewModels.Bots.BotsHubViewModel(app);
        Inbox = new InboxViewModel(app);
        Profile = new ProfileViewModel(app);
        Drawer = new DrawerViewModel(app, () => IsDrawerOpen = false);
        app.Tabs.PropertyChanged += OnTabsChanged;
        // dock 点按刷新：真正去刷对应 Tab 的内容（2026-12-08：下拉刷新阉割后唯一的刷新入口）
        app.Tabs.RefreshTabHandler = RefreshTabAsync;
        // 设置 → 我的 Bots、其他页面「管理 bot」：切到 Bots Tab 并打开对应 bot 的面板（null = 第一个）
        app.OpenBotPanel = ic =>
        {
            app.Nav.PopToRoot();
            app.Tabs.Selected = AppTab.Bots;
            _ = Bots.OpenBotAsync(ic);
        };
        CurrentPage = Home;
    }

    public MainShellViewModel() : this(new AppServices()) { }

    public AppServices App { get; }
    public TabBarViewModel Tabs => App.Tabs;
    public HomeFeedViewModel Home { get; }
    /// <summary>Bots Tab（Discord 式服务器栏）。</summary>
    public Ynhuit.ViewModels.Bots.BotsHubViewModel Bots { get; }
    public InboxViewModel Inbox { get; }
    public ProfileViewModel Profile { get; }
    public DrawerViewModel Drawer { get; }
    /// <summary>「社区推荐」Tab（只对注册 1 个月内的成员显示），首次切到时创建。</summary>
    public CommunitiesTabViewModel Discover => _discover ??= new CommunitiesTabViewModel(App, discover: true);
    private CommunitiesTabViewModel? _discover;

    [ObservableProperty]
    public partial ViewModelBase CurrentPage { get; private set; }

    /// <summary>只有「你」Tab（个人主页）的头图延伸到状态栏下。</summary>
    public bool IsFullBleed => CurrentPage == Profile;

    partial void OnCurrentPageChanged(ViewModelBase value) => OnPropertyChanged(nameof(IsFullBleed));

    [ObservableProperty]
    public partial bool IsDrawerOpen { get; set; }

    private void OpenDrawer() => IsDrawerOpen = true;

    [RelayCommand]
    private void CloseDrawer() => IsDrawerOpen = false;

    /// <summary>dock 点按刷新对应 Tab 的内容（2026-12-08：下拉刷新阉割后唯一的刷新入口）。
    /// 失败不静默：主页 / 收件箱刷新失败时把 Load 的错误文案再 toast 一次（已有内容时错误页不显示）；
    /// 我的页面列表失败时自己 toast（ProfileList._onMoreError）或显示错误页，这里不再补。</summary>
    private async Task RefreshTabAsync(AppTab tab)
    {
        switch (tab)
        {
            case AppTab.Home:
                if (Home.Load.IsLoading) return;   // 首载 / 正在刷，别叠加
                await Home.RefreshCommand.ExecuteAsync(null);
                if (Home.Load.HasError) App.Toast(Home.Load.Error ?? "加载失败，请稍后重试");
                break;
            case AppTab.Inbox:
                if (Inbox.Load.IsLoading || Inbox.MessagesLoad.IsLoading) return;
                await Inbox.RefreshAllAsync();
                if (Inbox.Load.HasError) App.Toast(Inbox.Load.Error ?? "加载失败，请稍后重试");
                else if (Inbox.MessagesLoad.HasError) App.Toast(Inbox.MessagesLoad.Error ?? "加载失败，请稍后重试");
                break;
            case AppTab.Profile:
                await Profile.RefreshCurrentCommand.ExecuteAsync(null);
                break;
        }
    }

    private void OnTabsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TabBarViewModel.Selected)) return;
        CurrentPage = Tabs.Selected switch
        {
            AppTab.Bots => Bots,
            AppTab.Inbox => Inbox,
            AppTab.Profile => Profile,
            AppTab.Discover => Discover,
            _ => Home,
        };
    }

    public bool HandleBack()
    {
        if (IsDrawerOpen) { IsDrawerOpen = false; return true; }
        if (Tabs.Selected != AppTab.Home) { Tabs.Selected = AppTab.Home; return true; }
        return false;
    }
}
