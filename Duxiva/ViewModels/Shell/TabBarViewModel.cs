using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;
using Duxiva.ViewModels.CreateCommunity;

namespace Duxiva.ViewModels.Shell;

/// <summary>底部 Tab。2026-11-02：第二个 Tab 由「社区」换成「Bots」（社区列表移到左侧抽屉「全部社区」）。
/// 2026-11-05：液态玻璃 Dock —— 左侧胶囊 首页 / 创建帖子 / 收件箱 / 社区推荐（顺序见 UserSettings.DockOrder），
/// 右侧异形底座 Bots（小圆）+ 我的（大圆）。</summary>
public enum AppTab { Home = 0, Bots = 1, Create = 2, Inbox = 3, Profile = 4, Discover = 5 }

/// <summary>
/// 底部 Dock：首页 / 创建帖子 / 收件箱 / 社区推荐（左）+ Bots / 我的（右）。
/// 「创建」不切换 Tab，而是打开创建社区向导；在子页面（如社区主页）点 Tab 会先回到根页面。
/// </summary>
public partial class TabBarViewModel : ObservableObject
{
    private readonly AppServices _app;

    public TabBarViewModel(AppServices app)
    {
        _app = app;
        app.CurrentAccountChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(AvatarUrl));
            OnPropertyChanged(nameof(ShowDiscover));
            OnPropertyChanged(nameof(IsUserOnline));
            if (Selected == AppTab.Discover && !ShowDiscover) Selected = AppTab.Home;
        };
    }

    /// <summary>「社区推荐」只给注册 1 个月内的新成员看（当前账户 JoinedAt = 服务端 me.created_at）。Mock 数据下始终显示。</summary>
    public bool ShowDiscover =>
        Services.Data.AppConfig.Current.UseMock
        || (_app.CurrentAccount.JoinedAt is { } j && j.AddMonths(1) >= System.DateTimeOffset.Now);

    /// <summary>在线（蓝绿点，头像上）：已登录即在线。服务端暂无在线状态接口。</summary>
    public bool IsUserOnline => _app.Data.Auth.IsSignedIn;
    internal void NotifySessionChanged() => OnPropertyChanged(nameof(IsUserOnline));

    /// <summary>Bots 小圆上的红色角标 = 所有 bot 私聊未读合计（BotsHubViewModel.DmUnread 同步过来）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBotBadge), nameof(BotBadgeText))]
    public partial int BotBadge { get; set; }
    public bool HasBotBadge => BotBadge > 0;
    public string BotBadgeText => BotBadge > 99 ? "99+" : BotBadge.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Bots 小圆上的蓝绿在线点：名下至少有一个未被封禁（active）的 bot。</summary>
    [ObservableProperty] public partial bool IsBotOnline { get; set; }

    /// <summary>「你」Tab 上的当前账户头像。</summary>
    public string AvatarUrl => _app.CurrentAccount.Avatar;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHome), nameof(IsBots), nameof(IsInbox), nameof(IsProfile), nameof(IsDiscover))]
    public partial AppTab Selected { get; set; }

    public bool IsHome => Selected == AppTab.Home;
    public bool IsBots => Selected == AppTab.Bots;
    public bool IsInbox => Selected == AppTab.Inbox;
    public bool IsProfile => Selected == AppTab.Profile;
    public bool IsDiscover => Selected == AppTab.Discover;

    /// <summary>「收件箱」角标 = 通知未读数（INotificationService.GetUnreadCountAsync）。启动时、回到收件箱 Tab、标为已读后更新；0 时隐藏。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInboxBadge), nameof(InboxBadgeText))]
    public partial int InboxBadge { get; set; }

    /// <summary>服务端只数到 1000（capped）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InboxBadgeText))]
    public partial bool InboxBadgeCapped { get; set; }

    public bool HasInboxBadge => InboxBadge > 0;
    public string InboxBadgeText => InboxBadge > 99 || InboxBadgeCapped ? "99+" : InboxBadge.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>从服务器取未读数；失败时保留原值（角标不是关键信息，不打扰用户）。</summary>
    public async System.Threading.Tasks.Task RefreshInboxBadgeAsync()
    {
        if (!_app.Data.Auth.IsSignedIn) { InboxBadge = 0; return; }
        try
        {
            var u = await _app.Data.Notifications.GetUnreadCountAsync();
            InboxBadgeCapped = u.Capped;
            InboxBadge = System.Math.Max(0, u.Count);
        }
        catch (System.Exception) { }
    }

    /// <summary>乐观更新：标为已读一条后立即减一。</summary>
    public void DecrementInboxBadge()
    {
        InboxBadgeCapped = false;
        if (InboxBadge > 0) InboxBadge--;
    }

    [RelayCommand]
    private void Select(AppTab tab)
    {
        if (tab == AppTab.Create)
        {
            // 「创建」→ 发帖页（创建社区在左侧抽屉里）
            if (_app.BlockedByIncognito()) return;
            _app.Nav.Push(new Compose.CreatePostViewModel(_app));
            return;
        }
        _app.Nav.PopToRoot();
        Selected = tab;   // 收件箱：MainShellViewModel 切页时刷新列表和角标
    }
}
