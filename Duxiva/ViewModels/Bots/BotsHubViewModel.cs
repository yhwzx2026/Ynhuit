using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;

namespace Duxiva.ViewModels.Bots;

/// <summary>左侧服务器栏里的一个 bot 头像。</summary>
public partial class BotRailItem : ObservableObject
{
    public BotRailItem(BotInfo bot) => Bot = bot;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(AvatarUrl), nameof(HasAvatar), nameof(Initial), nameof(IsSuspended))]
    public partial BotInfo Bot { get; set; }

    public string Ic => Bot.DxbotsIc;
    public string Name => string.IsNullOrWhiteSpace(Bot.DisplayName) ? Bot.Username : Bot.DisplayName!;
    public string? AvatarUrl => Bot.AvatarUrl;
    public bool HasAvatar => !string.IsNullOrEmpty(Bot.AvatarUrl);
    public string Initial => Bot.Username.Length == 0 ? "?" : Bot.Username[..1].ToUpperInvariant();
    public bool IsSuspended => Bot.IsSuspended;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread), nameof(UnreadText), nameof(ShowDot))]
    public partial int Unread { get; set; }

    public bool HasUnread => Unread > 0;
    public string UnreadText => Unread > 99 ? "99+" : Unread.ToString();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDot))]
    public partial bool IsSelected { get; set; }

    /// <summary>未选中但有未读：左侧小圆点（Discord 的 8dp 指示条）。</summary>
    public bool ShowDot => HasUnread && !IsSelected;
}

/// <summary>
/// 底部 Tab「Bots」：Discord 式服务器栏。
/// 左栏：顶部「私聊」按钮 → 分隔线 → 我名下的每个 bot（未读角标、选中指示条）→ 最后的 ➕（创建 bot 向导）。
/// 右侧圆角卡片：选中「私聊」= <see cref="BotDmListViewModel"/>；选中 bot = 它的管理面板 <see cref="BotPanelViewModel"/>。
/// </summary>
public partial class BotsHubViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly Dictionary<string, BotPanelViewModel> _panels = new();

    public BotsHubViewModel(AppServices app)
    {
        _app = app;
        Dm = new BotDmListViewModel(app, this);
        Pane = Dm;
        _ = ReloadAsync();
    }

    public BotsHubViewModel() : this(new AppServices()) { }

    public BotDmListViewModel Dm { get; }
    public ObservableCollection<BotRailItem> Bots { get; } = new();

    [ObservableProperty] public partial ViewModelBase Pane { get; private set; }

    [ObservableProperty] public partial bool IsDmSelected { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDmUnread))]
    public partial int DmUnread { get; private set; }

    public bool HasDmUnread => DmUnread > 0 && !IsDmSelected;
    partial void OnIsDmSelectedChanged(bool value) => OnPropertyChanged(nameof(HasDmUnread));
    /// <summary>同步到 Dock 的 Bots 小圆角标。</summary>
    partial void OnDmUnreadChanged(int value) => _app.Tabs.BotBadge = value;

    public bool CanCreate => Bots.Count < BotRules.MaxPerOwner;

    /// <summary>重新拉取 bot 列表和未读数（改名、换头像、注册、注销之后）。</summary>
    public async Task ReloadAsync()
    {
        try
        {
            var bots = await _app.Data.Bots.GetMyBotsAsync();
            var convs = await _app.Data.BotChats.ListConversationsAsync();
            var unread = convs.ToDictionary(c => c.DxbotsIc, c => c.UnreadCount);
            var selected = Bots.FirstOrDefault(b => b.IsSelected)?.Ic;
            Bots.Clear();
            foreach (var b in bots)
                Bots.Add(new BotRailItem(b) { Unread = unread.GetValueOrDefault(b.DxbotsIc), IsSelected = b.DxbotsIc == selected });
            DmUnread = convs.Sum(c => c.UnreadCount);
            _app.Tabs.IsBotOnline = bots.Any(b => !b.IsSuspended);
            foreach (var gone in _panels.Keys.Where(k => bots.All(b => b.DxbotsIc != k)).ToList()) _panels.Remove(gone);
            if (selected is not null && Bots.All(b => b.Ic != selected)) SelectDm();
        }
        catch (Exception e) { _app.ReportError(e); }
        OnPropertyChanged(nameof(CanCreate));
    }

    /// <summary>私聊列表更新后同步未读数（不重拉 bot）。</summary>
    internal void UpdateUnread(IReadOnlyList<BotConversation> convs)
    {
        foreach (var item in Bots) item.Unread = convs.FirstOrDefault(c => c.DxbotsIc == item.Ic)?.UnreadCount ?? 0;
        DmUnread = convs.Sum(c => c.UnreadCount);
    }

    [RelayCommand]
    public void SelectDm()
    {
        foreach (var b in Bots) b.IsSelected = false;
        IsDmSelected = true;
        Pane = Dm;
        _ = Dm.RefreshAsync();
    }

    [RelayCommand]
    private void SelectBot(BotRailItem item)
    {
        foreach (var b in Bots) b.IsSelected = b == item;
        IsDmSelected = false;
        if (!_panels.TryGetValue(item.Ic, out var panel))
            _panels[item.Ic] = panel = new BotPanelViewModel(_app, item.Bot, () => _ = ReloadAsync(), OnDeleted);
        Pane = panel;
    }

    /// <summary>打开指定 bot 的管理面板（设置 → 我的 Bots、创建向导完成后）。ic 为 null 时打开第一个 bot，没有 bot 则停在私聊。</summary>
    public async Task OpenBotAsync(string? ic, bool justCreated = false)
    {
        if (Bots.Count == 0 || (ic is not null && Bots.All(b => b.Ic != ic))) await ReloadAsync();
        var item = ic is null ? Bots.FirstOrDefault() : Bots.FirstOrDefault(b => b.Ic == ic);
        if (item is null) { SelectDm(); return; }
        if (justCreated) _panels.Remove(item.Ic);
        SelectBot(item);
        if (justCreated && Pane is BotPanelViewModel p) p.JustCreated = true;
    }

    private void OnDeleted(string ic)
    {
        _panels.Remove(ic);
        SelectDm();
        _ = ReloadAsync();
    }

    /// <summary>➕：创建 bot 向导。</summary>
    [RelayCommand]
    public void Create()
    {
        if (!CanCreate) { _app.Toast($"每个账号最多 {BotRules.MaxPerOwner} 个 bot"); return; }
        _app.Nav.Push(new BotCreateGuideViewModel(_app, b => _ = OpenBotAsync(b.DxbotsIc, justCreated: true)));
    }
}
