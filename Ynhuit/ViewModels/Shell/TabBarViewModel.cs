using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.CreateCommunity;

namespace Ynhuit.ViewModels.Shell;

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

    /// <summary>「收件箱」角标 = 社区助手通知会话的未读数（conversation/list 的 unread_message）。启动时、回到收件箱 Tab、标为已读后更新；0 时隐藏。
    /// 云湖没有通知列表接口，旧的 INotificationService.GetUnreadCountAsync 在云湖实现上是 501，角标永远刷不出来，所以直接从会话列表里筛助手会话。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInboxBadge), nameof(InboxBadgeText))]
    public partial int InboxBadge { get; set; }

    /// <summary>服务端只数到 1000（capped）。通知角标走会话未读数，不用 capped。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InboxBadgeText))]
    public partial bool InboxBadgeCapped { get; set; }

    public bool HasInboxBadge => InboxBadge > 0;
    public string InboxBadgeText => InboxBadge > 99 || InboxBadgeCapped ? "99+" : InboxBadge.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>从会话列表里筛社区助手会话，取它的未读数；失败时保留原值（角标不是关键信息，不打扰用户）。</summary>
    public async System.Threading.Tasks.Task RefreshInboxBadgeAsync()
    {
        if (!_app.Data.Auth.IsSignedIn) { InboxBadge = 0; return; }
        try
        {
            var list = await _app.Data.UserChats.ListConversationsAsync();
            var assistant = list.FirstOrDefault(c => UserConversation.IsAssistant(c));
            InboxBadgeCapped = false;
            InboxBadge = System.Math.Max(0, assistant?.UnreadCount ?? 0);
        }
        catch (System.Exception) { }
    }

    /// <summary>dock 点按刷新进行中：对应 tab 的图标换成加载圆（2026-12-08：下拉刷新阉割后唯一的刷新入口）。</summary>
    [ObservableProperty] public partial bool IsHomeRefreshing { get; set; }
    [ObservableProperty] public partial bool IsInboxRefreshing { get; set; }
    [ObservableProperty] public partial bool IsProfileRefreshing { get; set; }

    /// <summary>真正去刷对应 Tab 的内容，由 MainShellViewModel 接（它持有三个页面的 VM）。</summary>
    public Func<AppTab, Task>? RefreshTabHandler { get; set; }

    public bool IsTabRefreshing(AppTab tab) => tab switch
    {
        AppTab.Home => IsHomeRefreshing,
        AppTab.Inbox => IsInboxRefreshing,
        AppTab.Profile => IsProfileRefreshing,
        _ => false,
    };

    private void SetTabRefreshing(AppTab tab, bool value)
    {
        switch (tab)
        {
            case AppTab.Home: IsHomeRefreshing = value; break;
            case AppTab.Inbox: IsInboxRefreshing = value; break;
            case AppTab.Profile: IsProfileRefreshing = value; break;
        }
    }

    /// <summary>点 dock 按钮刷新：切过去再刷 / 在当前页直接刷；同一 tab 刷新中再点直接忽略，不叠加。
    /// 失败由刷新方法自己报（toast / 错误页），这里只保证图标复位。</summary>
    public async Task RequestRefreshAsync(AppTab tab)
    {
        if (tab is not (AppTab.Home or AppTab.Inbox or AppTab.Profile)) return;
        if (IsTabRefreshing(tab)) return;
        SetTabRefreshing(tab, true);
        try
        {
            if (RefreshTabHandler is { } refresh) await refresh(tab);
        }
        catch (Exception) { /* 刷新方法自己报失败；这里只保证图标复位 */ }
        finally { SetTabRefreshing(tab, false); }
    }

    [RelayCommand]
    private void Select(AppTab tab)
    {
        if (tab == AppTab.Create)
        {
            // 「创建」→ 发帖页（创建社区在左侧抽屉里）。
            // 在某板块页里点发帖：默认选所在板块发稿，不用自己再选（仍可点胶囊改选）；
            // 主页等其他入口不预选，保持现状。
            if (_app.BlockedByIncognito()) return;
            var preselect = _app.Nav.Current switch
            {
                Community.CommunityViewModel c => c.CommunityName,
                Community.CommunityAboutViewModel a => a.Info.Name,
                _ => null,
            };
            _app.Nav.Push(new Compose.CreatePostViewModel(_app, preselect, communityPreselected: preselect is not null));
            return;
        }
        _app.Nav.PopToRoot();
        Selected = tab;
        // 点哪个 tab 就刷哪个：在别的页点先切过去再刷，在当前页点直接刷
        // （2026-12-08：下拉刷新阉割，dock 点按是唯一的刷新入口）
        if (tab is AppTab.Home or AppTab.Inbox or AppTab.Profile) _ = RequestRefreshAsync(tab);
    }
}
