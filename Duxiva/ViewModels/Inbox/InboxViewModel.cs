using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.ViewModels.Bots;

namespace Duxiva.ViewModels.Inbox;

/// <summary>收件箱一行通知：按类型选头像 / 图标、标题、摘要、「v/社区 · 相对时间」；未读加粗 + 品牌色圆点。</summary>
public sealed partial class NotificationRow : ObservableObject
{
    public NotificationRow(NotificationDto n)
    {
        Dto = n;
        IsRead = n.Read;
    }

    public NotificationDto Dto { get; }
    public string Id => Dto.Id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnread), nameof(TitleWeight))]
    public partial bool IsRead { get; set; }

    public bool IsUnread => !IsRead;
    public FontWeight TitleWeight => IsRead ? FontWeight.Normal : FontWeight.Bold;

    /// <summary>「m/名字 」；触发人已注销时「有人」（中文不加空格）。</summary>
    private string ActorName => Dto.Actor is { } a ? "m/" + a + " " : "有人";
    private string CommunityName => Dto.Community is { } c ? "v/" + c : "社区";

    public string Title => Dto.Kind switch
    {
        NotificationKinds.PostReply => $"{ActorName}评论了你的帖子「{Dto.PostTitle}」",
        NotificationKinds.CommentReply => $"{ActorName}回复了你在 {CommunityName} 的评论",
        NotificationKinds.Mention => $"{ActorName}在 {CommunityName} 提到了你",
        NotificationKinds.CommunityPost => $"{CommunityName} 有新帖子",
        NotificationKinds.CommunityPopular => $"{CommunityName} 的这篇帖子正在变热门",
        NotificationKinds.ModRemoval => Dto.CommentId is null ? $"你在 {CommunityName} 的帖子已被版主移除" : $"你在 {CommunityName} 的评论已被版主移除",
        _ => "新通知",
    };

    /// <summary>第二行：评论摘要；社区类通知显示帖子标题；移除通知显示原因。</summary>
    public string? Snippet => Dto.Kind switch
    {
        NotificationKinds.CommunityPost or NotificationKinds.CommunityPopular => Dto.PostTitle,
        NotificationKinds.ModRemoval => string.IsNullOrEmpty(Dto.Message) ? Dto.PostTitle : "原因：" + Dto.Message,
        NotificationKinds.PostReply => Dto.CommentSnippet,
        _ => Dto.CommentSnippet ?? Dto.PostTitle,
    };

    public bool HasSnippet => !string.IsNullOrWhiteSpace(Snippet);

    public string Meta => (Dto.Community is { } c ? "v/" + c + " · " : "") + BotTime.Relative(Dto.CreatedAt);

    /// <summary>有触发人时显示首字母头像，否则显示类型图标。</summary>
    public bool HasActor => Dto.Actor is not null && Dto.Kind is not (NotificationKinds.CommunityPost or NotificationKinds.CommunityPopular);
    public string Initial => Dto.Actor is { Length: > 0 } a ? a[..1].ToUpperInvariant() : "?";
    public IBrush AvatarBrush => SolidColorBrush.Parse(Services.Data.Http.ServerMappers.AvatarColor(Dto.Actor ?? Dto.Community ?? "dx"));

    /// <summary>右下角类型小徽标（也是无头像时的大图标）。</summary>
    public string KindIcon => Dto.Kind switch
    {
        NotificationKinds.PostReply => "Ph.ChatCircle",
        NotificationKinds.CommentReply => "Ph.ArrowBendUpLeft",
        NotificationKinds.Mention => "Ph.At",
        NotificationKinds.CommunityPost => "Ph.Bell",
        NotificationKinds.CommunityPopular => "Ph.Fire",
        NotificationKinds.ModRemoval => "Ph.ShieldStar",
        _ => "Ph.Bell",
    };

    /// <summary>徽标底色：热门橙、移除红，其余品牌绿。</summary>
    public IBrush KindBrush => SolidColorBrush.Parse(Dto.Kind switch
    {
        NotificationKinds.CommunityPopular => "#FF6A1F",
        NotificationKinds.ModRemoval => "#E5484D",
        NotificationKinds.Mention => "#4A9EFF",
        _ => "#22D36B",
    });
}

/// <summary>收件箱「消息」Tab 的一行用户私信会话（不是 bot 会话）：头像、名字、最后一条消息摘要、相对时间、未读角标。</summary>
public sealed class UserConversationRow(UserConversation c)
{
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
/// 「收件箱」Tab：顶栏「收件箱」+「全部已读」，两个分页「通知」（INotificationService）/「消息」（用户私信会话，IUserChatService）。
/// 每次切到这个 Tab 刷新一次（下拉也能刷新），滚到底加载下一页；点通知 → 标为已读 → 跳帖子详情（评论通知高亮那条评论）。
/// 「消息」只接会话列表：点开会话的私信聊天界面本轮不做（点会话提示「暂未开放」）。
/// </summary>
public partial class InboxViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private string? _cursor;

    public InboxViewModel(AppServices app)
    {
        _app = app;
    }

    public InboxViewModel() : this(new AppServices()) { }

    public ObservableCollection<NotificationRow> Notifications { get; } = new();
    public ObservableCollection<UserConversationRow> Conversations { get; } = new();
    public LoadState Load { get; } = new();
    public LoadState MessagesLoad { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMessagesTab))]
    public partial bool IsNotificationsTab { get; private set; } = true;

    public bool IsMessagesTab => !IsNotificationsTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoaded { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMessagesEmpty))]
    public partial bool IsMessagesLoaded { get; private set; }

    [ObservableProperty] public partial bool HasMore { get; private set; }
    [ObservableProperty] public partial bool IsLoadingMore { get; private set; }

    public bool IsEmpty => IsLoaded && Notifications.Count == 0;
    public bool IsMessagesEmpty => IsMessagesLoaded && Conversations.Count == 0;
    public bool HasUnread => Notifications.Any(n => n.IsUnread) || _app.Tabs.InboxBadge > 0;
    public int MessagesUnread => Conversations.Sum(c => c.Unread);
    public bool HasMessagesUnread => MessagesUnread > 0;

    /// <summary>切到收件箱 Tab 时调用。</summary>
    public void Activate()
    {
        _ = RefreshAsync();
        _ = RefreshMessagesAsync();
    }

    [RelayCommand] private void ShowNotifications() => IsNotificationsTab = true;

    [RelayCommand]
    private void ShowMessages()
    {
        IsNotificationsTab = false;
        _ = RefreshMessagesAsync();
    }

    /// <summary>第一页通知 + 角标。</summary>
    public async Task RefreshAsync()
    {
        await Load.RunAsync(async () =>
        {
            var page = await _app.Data.Notifications.ListAsync();
            Notifications.Clear();
            foreach (var n in page.Items) Notifications.Add(new NotificationRow(n));
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
            IsLoaded = true;
            OnListChanged();
        });
        await _app.Tabs.RefreshInboxBadgeAsync();
        OnPropertyChanged(nameof(HasUnread));
    }

    /// <summary>滚到底：下一页。</summary>
    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (!HasMore || IsLoadingMore || Load.IsLoading) return;
        IsLoadingMore = true;
        try
        {
            var page = await _app.Data.Notifications.ListAsync(_cursor);
            foreach (var n in page.Items)
                if (Notifications.All(x => x.Id != n.Id)) Notifications.Add(new NotificationRow(n));
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
            OnListChanged();
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsLoadingMore = false; }
    }

    public Task RefreshMessagesAsync() => MessagesLoad.RunAsync(async () =>
    {
        var list = await _app.Data.UserChats.ListConversationsAsync();
        Conversations.Clear();
        foreach (var c in list) Conversations.Add(new UserConversationRow(c));
        IsMessagesLoaded = true;
        OnPropertyChanged(nameof(IsMessagesEmpty));
        OnPropertyChanged(nameof(MessagesUnread));
        OnPropertyChanged(nameof(HasMessagesUnread));
    });

    private void OnListChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasUnread));
    }

    /// <summary>「全部已读」：乐观更新，up_to = 列表最新一条（之后新到的保持未读）；失败回滚。</summary>
    [RelayCommand]
    private async Task MarkAllRead()
    {
        var changed = Notifications.Where(n => n.IsUnread).ToList();
        var badge = _app.Tabs.InboxBadge;
        foreach (var n in changed) n.IsRead = true;
        _app.Tabs.InboxBadge = 0;
        OnPropertyChanged(nameof(HasUnread));
        try { await _app.Data.Notifications.MarkAllReadAsync(Notifications.FirstOrDefault()?.Id); }
        catch (Exception e)
        {
            foreach (var n in changed) n.IsRead = false;
            _app.Tabs.InboxBadge = badge;
            OnPropertyChanged(nameof(HasUnread));
            _app.ReportError(e);
            return;
        }
        await _app.Tabs.RefreshInboxBadgeAsync();
    }

    /// <summary>点一条通知：标为已读（乐观）→ 打开帖子；评论类通知带上评论 id，详情页滚到并高亮它。</summary>
    [RelayCommand]
    private async Task Open(NotificationRow row)
    {
        if (row.IsUnread)
        {
            row.IsRead = true;
            _app.Tabs.DecrementInboxBadge();
            OnPropertyChanged(nameof(HasUnread));
            _ = MarkReadAsync(row);
        }
        if (row.Dto.PostId is not { } postId) return;
        PostDto post;
        try { post = await _app.Data.Feed.GetPostAsync(postId); }
        catch (Exception e) { _app.ReportError(e); return; }
        var target = row.Dto.Kind is NotificationKinds.CommunityPost or NotificationKinds.CommunityPopular ? null : row.Dto.CommentId;
        if (post.IsVideo && target is null) _app.Nav.Push(new Video.VideoPostViewModel(_app, post));
        else _app.Nav.Push(new Post.PostDetailViewModel(_app, post, target));
    }

    private async Task MarkReadAsync(NotificationRow row)
    {
        try { await _app.Data.Notifications.MarkReadAsync(row.Id); }
        catch (Exception) { /* 已读失败不打扰；下次刷新以服务端为准 */ }
        await _app.Tabs.RefreshInboxBadgeAsync();
    }

    /// <summary>
    /// 「消息」分页：点开用户私信会话——1v1 进聊天页（chatId 就是对方 userId）；群聊与机器人会话本轮不做，提示暂未开放。
    /// 通知会话（社区助手，chat_type=3）也不从这里进——通知页以后单独做。
    /// </summary>
    [RelayCommand]
    private void OpenChat(UserConversationRow row)
    {
        var c = row.Conversation;
        if (c.ChatType == UserChatTypes.Group) { _app.Toast(Loc.T("chat.groupNotOpen")); return; }
        if (c.ChatType == UserChatTypes.Bot) { _app.Toast(Loc.T("chat.botNotOpen")); return; }
        _app.Nav.Push(new ChatViewModel(_app, c));
    }
}
