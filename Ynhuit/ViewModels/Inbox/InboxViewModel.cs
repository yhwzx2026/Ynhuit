using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.Bots;

namespace Ynhuit.ViewModels.Inbox;

/// <summary>收件箱「消息」Tab 的一行用户私信会话（不是 bot 会话）：头像、名字、最后一条消息摘要、相对时间、未读角标。
/// 未读数可原地清零并通知 UI（进会话乐观清红点，不等列表重拉）。</summary>
public sealed class UserConversationRow(UserConversation c) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    /// <summary>乐观清未读：原地清零 + 通知红点/计数绑定刷新。</summary>
    public void ClearUnread()
    {
        if (Conversation.UnreadCount == 0 && !Conversation.HasMention) return;
        Conversation.UnreadCount = 0;
        Conversation.HasMention = false;
        OnPropertyChanged(nameof(Unread));
        OnPropertyChanged(nameof(HasUnread));
        OnPropertyChanged(nameof(UnreadText));
    }

    public UserConversation Conversation { get; } = c;
    public string Id => Conversation.ChatId;
    public string Name => Conversation.Name;
    public string? AvatarUrl => Conversation.AvatarUrl;
    public bool HasAvatar => !string.IsNullOrEmpty(Conversation.AvatarUrl);
    public string Initial => Conversation.Name.Length == 0 ? "?" : Conversation.Name[..1].ToUpperInvariant();
    public IBrush AvatarBrush => SolidColorBrush.Parse(Services.Data.Http.ServerMappers.AvatarColor(Conversation.Name));
    public bool IsGroup => Conversation.IsGroup;
    public string Preview => Conversation.Preview;
    public string DateText => BotTime.Relative(Conversation.CreatedAt);
    public int Unread => Conversation.UnreadCount;
    public bool HasUnread => Unread > 0;
    public string UnreadText => Unread > 99 ? "99+" : Unread.ToString();
}

/// <summary>
/// 「收件箱」Tab：顶栏「收件箱」+「全部已读」，两个分页「通知」/「消息」。
/// 「通知」不是独立的通知列表接口——云湖没有那条接口；通知就是与社区助手（机器人 ID 61504323，chat_type=3）的对话本身：
/// 切到通知 Tab，直接就是这条会话的消息列表（点赞、评论等通知直接列在那儿），没有输入栏，没有“点一行再进聊天页”这一步；
/// 没用过社区功能的新号没有这条会话，显示空态，不报错、不编造通知。打开通知 Tab 就清未读（内嵌的聊天 VM 加载时调 dismiss-notification）。
/// 「消息」是用户私信会话（IUserChatService），助手会话不在里面列出。
/// 每次切到这个 Tab 刷新一次（下拉也能刷新）；实时来的新通知由内嵌的聊天 VM 直接追加进列表。
/// 注意：内嵌聊天 VM 的 DismissAsync 成功后会发 ConversationDismissed 事件，这里只重刷会话列表（不清聊天 VM），
/// 否则“刷列表 → 重拉聊天 → 又调 dismiss → 又发事件”会死循环。
/// </summary>
public partial class InboxViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public InboxViewModel(AppServices app)
    {
        _app = app;
        // 某会话清了未读（进聊天页本地乐观清零即发）→ 先原地清对应行红点/计数，
        // 再重刷消息列表+通知会话+角标（水位过滤保证服务端旧未读不刷回来）；不动内嵌聊天 VM 防死循环。
        _app.ConversationDismissed += (_, chatId) => OnConversationDismissed(chatId);
        // 消息加载态变化时刷新 IsMessagesLoading（只在消息 Tab 显示指示器）。
        MessagesLoad.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LoadState.IsLoading) or nameof(LoadState.HasLoaded))
                OnPropertyChanged(nameof(IsMessagesLoading));
        };
    }

    public InboxViewModel() : this(new AppServices()) { }

    /// <summary>通知 Tab 对应的社区助手会话；没有这条会话时为空，显示空态。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAssistantConversation))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    public partial UserConversation? AssistantConversation { get; private set; }

    public bool HasAssistantConversation => AssistantConversation is not null;

    /// <summary>
    /// 通知 Tab 里直接展示的社区助手消息列表（内嵌的聊天 VM，只读：没有输入栏、不发消息）。
    /// 只在通知 Tab 打开时创建/重拉；会话不存在时为空。
    /// </summary>
    [ObservableProperty]
    public partial ChatViewModel? AssistantChat { get; private set; }

    public ObservableCollection<UserConversationRow> Conversations { get; } = new();
    public LoadState Load { get; } = new();
    public LoadState MessagesLoad { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMessagesTab))]
    [NotifyPropertyChangedFor(nameof(IsMessagesLoading))]
    public partial bool IsNotificationsTab { get; private set; } = true;

    public bool IsMessagesTab => !IsNotificationsTab;

    /// <summary>消息 Tab 正在首次加载：只在消息 Tab 打开时显示指示器，不盖到通知 Tab 上（消息是进收件箱就后台加载）。</summary>
    public bool IsMessagesLoading => IsMessagesTab && MessagesLoad.IsInitialLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoaded { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMessagesEmpty))]
    public partial bool IsMessagesLoaded { get; private set; }

    public bool IsEmpty => IsLoaded && AssistantConversation is null;
    public bool IsMessagesEmpty => IsMessagesLoaded && Conversations.Count == 0;
    public bool HasUnread => (AssistantConversation?.UnreadCount ?? 0) > 0 || _app.Tabs.InboxBadge > 0;
    public int MessagesUnread => Conversations.Sum(c => c.Unread);
    public bool HasMessagesUnread => MessagesUnread > 0;

    /// <summary>dock 点按刷新：通知 + 消息都重拉（2026-12-08：下拉刷新阉割后唯一的刷新入口）。</summary>
    public async Task RefreshAllAsync()
    {
        await RefreshNotificationsAsync();
        await RefreshMessagesAsync();
    }

    /// <summary>切到收件箱 Tab 时调用（现由 dock 点按的 RefreshAllAsync 接管，留着兼容）。</summary>
    public void Activate() => _ = RefreshAllAsync();

    [RelayCommand]
    private void ShowNotifications()
    {
        IsNotificationsTab = true;
        _ = RefreshNotificationsAsync();
    }

    [RelayCommand]
    private void ShowMessages()
    {
        IsNotificationsTab = false;
        _ = RefreshMessagesAsync();
    }

    /// <summary>只刷会话列表（找社区助手会话 + 未读数），不动内嵌聊天 VM——ConversationDismissed 事件也走这里，不会死循环。</summary>
    private async Task RefreshConversationsAsync()
    {
        await Load.RunAsync(async () =>
        {
            var list = await _app.Data.UserChats.ListConversationsAsync();
            AssistantConversation = list.FirstOrDefault(c => UserConversation.IsAssistant(c));
            IsLoaded = true;
            OnPropertyChanged(nameof(HasAssistantConversation));
            OnListChanged();
        });
    }

    private void OnConversationDismissed(string chatId)
    {
        foreach (var row in Conversations)
            if (row.Id == chatId) row.ClearUnread();
        if (AssistantConversation is { } a && a.ChatId == chatId)
        {
            a.UnreadCount = 0;
            _app.Tabs.InboxBadge = 0;
        }
        OnPropertyChanged(nameof(MessagesUnread));
        OnPropertyChanged(nameof(HasMessagesUnread));
        OnPropertyChanged(nameof(HasUnread));
        _ = RefreshMessagesAsync();
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        await RefreshConversationsAsync();
        await _app.Tabs.RefreshInboxBadgeAsync();
        OnPropertyChanged(nameof(HasUnread));
    }

    /// <summary>通知 Tab 的完整刷新：先刷会话列表，再确保内嵌聊天 VM 已创建/重拉（只在通知 Tab 打开时）。
    /// 角标刷新是第二趟网络，放最后、不挡通知列表出现：以前它夹在列表加载和建聊天 VM 之间，
    /// 慢网下那 2 秒里外层加载器已消失、AssistantChat 还是 null、IsEmpty 又是 false——
    /// 通知 Tab 什么都不显示、全黑（2026-12-08 用户录屏）。</summary>
    public async Task RefreshNotificationsAsync()
    {
        await RefreshConversationsAsync();
        if (IsNotificationsTab) await EnsureAssistantChatAsync();
        await _app.Tabs.RefreshInboxBadgeAsync();
        OnPropertyChanged(nameof(HasUnread));
    }

    /// <summary>
    /// 确保内嵌的助手聊天 VM 存在且最新：没有就新建（构造时加载消息 + 调 dismiss-notification 清未读），
    /// 已有就重拉一次。会话不存在时把旧 VM 清掉。
    /// </summary>
    private async Task EnsureAssistantChatAsync()
    {
        var c = AssistantConversation;
        if (c is null) { AssistantChat = null; return; }
        if (AssistantChat is not null && AssistantChat.ChatId == c.ChatId) await AssistantChat.RefreshAsync();
        else AssistantChat = new ChatViewModel(_app, c, readOnly: true);
    }

    public Task RefreshMessagesAsync() => MessagesLoad.RunAsync(async () =>
    {
        var list = await _app.Data.UserChats.ListConversationsAsync();
        Conversations.Clear();
        // 助手会话只在「通知」Tab 里列出，不进「消息」Tab。
        foreach (var c in list)
            if (!UserConversation.IsAssistant(c)) Conversations.Add(new UserConversationRow(c));
        IsMessagesLoaded = true;
        OnPropertyChanged(nameof(IsMessagesEmpty));
        OnPropertyChanged(nameof(MessagesUnread));
        OnPropertyChanged(nameof(HasMessagesUnread));
    });

    /// <summary>「消息」Tab 加载失败时的重试按钮（以前失败是空白页，连错都不显示）。</summary>
    [RelayCommand]
    private Task RetryMessages() => RefreshMessagesAsync();

    private void OnListChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasUnread));
    }

    /// <summary>「全部已读」：调 dismiss-notification 清助手会话未读；乐观把角标先清零，失败时按服务端重刷回来。</summary>
    [RelayCommand]
    private async Task MarkAllRead()
    {
        var c = AssistantConversation;
        if (c is null) return;
        c.UnreadCount = 0;
        _app.Tabs.InboxBadge = 0;
        OnPropertyChanged(nameof(HasUnread));
        try { await _app.Data.UserChats.DismissAsync(c.ChatId); }
        catch (Exception e) { _app.ReportError(e); }
        await RefreshAsync();
    }

    /// <summary>
    /// 「消息」分页：点开会话进聊天页——1v1（chatId 就是对方 userId）、群聊、机器人都走同一个聊天页。
    /// 机器人会话（社区助手）平时从「通知」Tab 进（只读内嵌）；这里点开的是独立聊天页，可以回复。
    /// </summary>
    [RelayCommand]
    private void OpenChat(UserConversationRow row)
    {
        // 点开即乐观清红点/计数（聊天页随后调 dismiss-notification + 记已读水位），返回列表不再有红点。
        row.ClearUnread();
        OnPropertyChanged(nameof(MessagesUnread));
        OnPropertyChanged(nameof(HasMessagesUnread));
        _app.Nav.Push(new ChatViewModel(_app, row.Conversation));
    }
}
