using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.ViewModels.Post;

namespace Duxiva.ViewModels.Bots;

/// <summary>私聊列表的一行：头像、名字 + 头衔标签、「你: …」预览、相对时间、未读。</summary>
public sealed class BotConversationRow(BotConversation c)
{
    public BotConversation Conversation { get; } = c;
    public BotPeer Peer { get; } = BotPeer.From(c);
    public string Name => Peer.Name;
    public string? AvatarUrl => Peer.AvatarUrl;
    public bool HasAvatar => Peer.HasAvatar;
    public string Initial => Peer.Initial;
    public string? CustomTitle => Conversation.CustomTitle;
    public bool HasTitle => !string.IsNullOrWhiteSpace(Conversation.CustomTitle);
    public string Preview => Conversation.LastMessage is { } m ? (m.FromMe ? "你: " : "") + m.Text.ReplaceLineEndings(" ") : "开始聊天吧";
    public string DateText => BotTime.Relative(Conversation.LastMessage?.CreatedAt);
    public int Unread => Conversation.UnreadCount;
    public bool HasUnread => Unread > 0;
    public string UnreadText => Unread > 99 ? "99+" : Unread.ToString();
    public bool Matches(string q) =>
        Name.Contains(q, StringComparison.OrdinalIgnoreCase) || Conversation.Username.Contains(q, StringComparison.OrdinalIgnoreCase) ||
        (Conversation.LastMessage?.Text.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
}

/// <summary>
/// Bots Tab 默认选中的「与机器人私聊」列表（IBotChatService.ListConversationsAsync）。
/// 顶部：标题 Bots、圆形搜索按钮、「添加机器人」胶囊；右下角悬浮「新建对话」。
/// </summary>
public partial class BotDmListViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly BotsHubViewModel _hub;
    private List<BotConversationRow> _all = new();

    public BotDmListViewModel(AppServices app, BotsHubViewModel hub)
    {
        _app = app;
        _hub = hub;
        _ = RefreshAsync();
    }

    public ObservableCollection<BotConversationRow> Rows { get; } = new();
    public LoadState Load { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoaded { get; private set; }

    public bool IsEmpty => IsLoaded && Rows.Count == 0;
    public string EmptyText => string.IsNullOrWhiteSpace(Query) ? "还没有和 bot 的对话。点右下角，和你的 bot 打个招呼。" : "没有匹配的对话";

    [ObservableProperty] public partial bool IsSearching { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    public partial string? Query { get; set; }

    partial void OnQueryChanged(string? value) => ApplyFilter();

    public Task RefreshAsync() => Load.RunAsync(async () =>
    {
        var list = await _app.Data.BotChats.ListConversationsAsync();
        _all = list.Select(c => new BotConversationRow(c)).ToList();
        ApplyFilter();
        IsLoaded = true;
        _hub.UpdateUnread(list);
    });

    private void ApplyFilter()
    {
        Rows.Clear();
        var q = Query?.Trim();
        foreach (var r in _all)
            if (string.IsNullOrEmpty(q) || r.Matches(q)) Rows.Add(r);
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void ToggleSearch()
    {
        IsSearching = !IsSearching;
        if (!IsSearching) Query = null;
    }

    /// <summary>「添加机器人」= 创建 bot 向导（和左栏 ➕ 同一入口）。</summary>
    [RelayCommand] private void AddBot() => _hub.Create();

    [RelayCommand]
    private void Open(BotConversationRow row) => OpenChat(row.Peer);

    private void OpenChat(BotPeer peer) =>
        _app.Nav.Push(new BotChatViewModel(_app, peer, () => { _ = RefreshAsync(); }));

    /// <summary>
    /// 右下角「新建对话」：从我名下的 bot 里选一个开始聊天；最后一项「浏览 Bots 目录」可以找别人公开的 bot
    /// （对方的 chat_policy 允许时，它的主页上才有「私聊」）。
    /// </summary>
    [RelayCommand]
    private void Compose()
    {
        var s = _app.Sheets;
        var items = _hub.Bots.Select(b =>
            new MenuItemViewModel(s, b.Ic, "Ph.Robot", b.Name, () => OpenChat(BotPeer.From(b.Bot)))
            {
                Subtitle = "m/" + b.Bot.Username + (b.IsSuspended ? " · 已暂停" : ""),
            }).ToList();
        items.Add(new MenuItemViewModel(s, "directory", "Ph.MagnifyingGlass", "浏览 Bots 目录", () => _ = BotProfileViewModel.OpenDirectoryAsync(_app))
        {
            Subtitle = "找别人公开的 bot；对方开放私聊时可以直接聊",
        });
        s.Show(new ActionMenuSheetViewModel(items));
    }
}
