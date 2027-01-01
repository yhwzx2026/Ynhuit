using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.Services.Data;
using Ynhuit.ViewModels.Bots;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.ViewModels.Inbox;

/// <summary>
/// 1v1 私聊里的一条消息（气泡式：自己的右对齐绿底、对方的左对齐灰底；同一发送者 5 分钟内的连续消息叠放，
/// 只有组首条显示头像 + 名字 + 时间；跨天时上方插入日期分隔线；另含发送中 / 失败 / 上传中状态）。
/// </summary>
public partial class ChatMessageRow : ObservableObject
{
    /// <summary>通知 Tab（社区助手只读实例）才解析帖子/板块链接出微卡；普通聊天保持原样。</summary>
    private readonly bool _isNotification;
    private NotificationLinkParser.Result? _notif;

    public ChatMessageRow(ChatMessage m, ChatAuthor author, AppServices? app = null, bool isNotification = false)
    {
        Message = m;
        Author = author;
        _isNotification = isNotification;
        if (isNotification && app is not null)
        {
            Quoted = new QuotedPostViewModel(app);
            RefreshNotificationCard();
        }
    }

    /// <summary>通知帖子微卡（复用转载引用卡 VM + QuotedPosts 缓存）；非通知行为 null。</summary>
    public QuotedPostViewModel? Quoted { get; }

    private NotificationLinkParser.Result Notif => _notif ??= NotificationLinkParser.Parse(Message.Text);

    /// <summary>展示文字：通知抽掉帖子/板块链接后剩的引导语；无链接/非通知原样。</summary>
    public string DisplayText => _isNotification ? Notif.DisplayText : Text;
    public bool HasDisplayText => DisplayText.Length > 0;
    public bool HasNotifPostCard => _isNotification && Notif.PostId is not null;
    public bool HasNotifBoardCard => _isNotification && Notif.BoardId is not null;
    public string? NotifBoardId => Notif.BoardId;
    public string NotifBoardTitle => Notif.BoardName is { Length: > 0 } n ? "v/" + n : "板块";

    private void RefreshNotificationCard()
    {
        _notif = null;
        if (Quoted is null) return;
        Quoted.Update(null, Message.Text, null);
        if (Notif.PostId is not null && Quoted.QuotedPostId is null)
        {
            // HTML 锚点形态 PostLinkParser.Split 认不出：直接按 id 喂给引用卡
            Quoted.Update(null, PostLinkParser.LinkFor(Notif.PostId), null);
        }
        if (HasNotifPostCard) Quoted.EnsureLoaded();
        OnPropertyChanged(nameof(DisplayText));
        OnPropertyChanged(nameof(HasDisplayText));
        OnPropertyChanged(nameof(HasNotifPostCard));
        OnPropertyChanged(nameof(HasNotifBoardCard));
        OnPropertyChanged(nameof(NotifBoardTitle));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(FromMe), nameof(TimeText), nameof(FullTime), nameof(IsRecalled), nameof(IsEdited),
        nameof(IsText), nameof(IsMarkdown), nameof(IsImage), nameof(IsSticker), nameof(IsAudio), nameof(IsVideo),
        nameof(IsFile), nameof(IsArticle), nameof(HasPost), nameof(IsUnsupported), nameof(HasQuote), nameof(RecalledText),
        nameof(IsHtml), nameof(HasBoardCard), nameof(BoardCardName), nameof(BoardCardSubtitle), nameof(ShowText), nameof(ShowMarkdown),
        nameof(FallbackText), nameof(HasFallbackText), nameof(UnsupportedText), nameof(ArticleSummary),
        nameof(ShowPeerAvatar), nameof(ShowPeerName), nameof(ShowMyTime), nameof(ShowTheirBubble), nameof(ShowMyBubble),
        nameof(DisplayText), nameof(HasDisplayText), nameof(HasNotifPostCard), nameof(HasNotifBoardCard), nameof(NotifBoardTitle))]
    public partial ChatMessage Message { get; set; }

    partial void OnMessageChanged(ChatMessage value) => RefreshNotificationCard();

    public ChatAuthor Author { get; }
    public string Text => Message.Text;
    public bool FromMe => Message.FromMe;
    public bool IsRecalled => Message.IsRecalled;
    public bool IsEdited => Message.IsEdited;

    /// <summary>组首条头部的时间（HH:mm）。</summary>
    public string TimeText => BotTime.Parse(Message.TimeIso) is { } t ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : "";

    public string FullTime => BotTime.Stamp(Message.TimeIso);

    /// <summary>组首条：显示头像、名字、时间。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStacked), nameof(ShowPeerAvatar), nameof(ShowPeerName), nameof(ShowMyTime))]
    public partial bool IsGroupStart { get; set; } = true;

    public bool IsStacked => !IsGroupStart;

    /// <summary>对方组首条：左上角头像。</summary>
    public bool ShowPeerAvatar => !FromMe && IsGroupStart;

    /// <summary>对方组首条：名字 + 时间。</summary>
    public bool ShowPeerName => !FromMe && IsGroupStart;

    /// <summary>自己组首条：气泡下方的小时间。</summary>
    public bool ShowMyTime => FromMe && IsGroupStart;

    /// <summary>已撤回的消息只显示居中灰字，不显示气泡。</summary>
    public bool ShowTheirBubble => !FromMe && !IsRecalled;

    /// <summary>已撤回的消息只显示居中灰字，不显示气泡。</summary>
    public bool ShowMyBubble => FromMe && !IsRecalled;

    /// <summary>日期分隔线文字（今天 / 昨天 / 10月27日）；null = 不显示。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDay))]
    public partial string? DayLabel { get; set; }

    public bool HasDay => !string.IsNullOrEmpty(DayLabel);

    [ObservableProperty] public partial bool IsPending { get; set; }

    [ObservableProperty] public partial bool IsFailed { get; set; }

    /// <summary>发送失败时服务端的原话（ApiException.Message，如“请求参数错误，msgId字段值非法”），失败行下面直接显示，不只显示“发送失败”。</summary>
    [ObservableProperty] public partial string? ErrorText { get; set; }

    /// <summary>图片上传中（发图时先上传七牛再发消息）。</summary>
    [ObservableProperty] public partial bool IsUploading { get; set; }

    public bool IsText => Message.ContentType is ChatContentType.Text;
    public bool IsMarkdown => Message.ContentType is ChatContentType.Markdown;
    public bool IsImage => Message.ContentType is ChatContentType.Image;
    public bool IsSticker => Message.ContentType is ChatContentType.Sticker;
    public bool IsAudio => Message.ContentType is ChatContentType.Audio;
    public bool IsVideo => Message.ContentType is ChatContentType.Video;
    public bool IsFile => Message.ContentType is ChatContentType.File;
    public bool IsArticle => Message.ContentType is ChatContentType.Article;
    public bool IsHtml => Message.ContentType is ChatContentType.Html && !HasBoardCard && !HasGroupCard;

    /// <summary>板块邀请卡：alley-detail 深链藏在 text/buttons/form/html 任一载荷（ChatCardParser 抽）。
    /// 通知行已有板块小卡，不重复出。</summary>
    public ChatCardParser.BoardInvite? BoardInvite => _isNotification ? null : ChatCardParser.TryBoardInvite(Message);
    public bool HasBoardCard => BoardInvite is not null;
    public string BoardCardName => BoardInvite?.Name ?? "板块";
    public string BoardCardSubtitle => BoardInvite?.Subtitle ?? "邀请加入该板块";

    /// <summary>群聊邀请卡：消息载荷带云湖群链接（group/homepage 或 yhfx share）→ 出卡，点开进群分享页。</summary>
    public Services.GroupLinkParser.GroupLink? GroupInvite =>
        _isNotification ? null : ChatCardParser.TryGroupInvite(Message);
    public bool HasGroupCard => GroupInvite is not null && !HasBoardCard;
    public string GroupCardName => "群聊邀请";
    public string GroupCardSubtitle => "邀请加入群聊";

    /// <summary>整条就是邀请/分享文案时只出卡不露原文；普通消息顺带提板块链接则原文照显、卡在下方。</summary>
    private bool IsBoardCardOnly => (HasBoardCard || HasGroupCard) &&
        (Message.ContentType is not (ChatContentType.Text or ChatContentType.Markdown) ||
         Message.Text.Contains("邀请加入", StringComparison.Ordinal) ||
         Message.Text.Trim().Split('\n').Length <= 4);
    public bool ShowText => IsText && !IsBoardCardOnly;
    public bool ShowMarkdown => IsMarkdown && !IsBoardCardOnly;

    /// <summary>文章摘要纯文本（去 Markdown 标记，化学式同款只露摘要）。</summary>
    public string ArticleSummary => Controls.MarkdownView.ToPlainText(Message.PostContent);

    /// <summary>tip/call/form/A2UI 等类型的可读降级文本；有它就不算暂不支持。</summary>
    public string? FallbackText => HasBoardCard || HasGroupCard || IsHtml ? null : ChatCardParser.FallbackText(Message);
    public bool HasFallbackText => !string.IsNullOrEmpty(FallbackText) &&
        Message.ContentType is not (ChatContentType.Text or ChatContentType.Markdown or ChatContentType.Article);
    public string UnsupportedText => $"这条消息暂不支持显示（类型 {Message.ContentType}）";

    /// <summary>文章消息带 post_id：点它能跳帖子详情；没带时只展示，不编跳转。</summary>
    public bool HasPost => !string.IsNullOrEmpty(Message.PostId);

    /// <summary>真解析不出的类型才提示（带类型号方便报 bug）；html/tip/call/form/A2UI/板块卡都有渲染或降级。</summary>
    public bool IsUnsupported => !HasBoardCard && !IsHtml && !HasFallbackText &&
        !IsText && !IsMarkdown && !IsImage && !IsSticker && !IsAudio && !IsVideo && !IsFile && !IsArticle;

    public bool HasQuote => !string.IsNullOrEmpty(Message.QuoteMsgId) &&
                            (!string.IsNullOrEmpty(Message.QuoteText) || !string.IsNullOrEmpty(Message.QuoteImageUrl));

    public string RecalledText => FromMe ? Loc.T("chat.recalledByMe") : Loc.T("chat.recalledByPeer", Author.Name);

    /// <summary>ChatMessage 是普通类（不是 record），原地改字段不会触发通知；改完拷一份再赋回。</summary>
    public static ChatMessage Copy(ChatMessage m) => new()
    {
        Id = m.Id, ChatId = m.ChatId, ChatType = m.ChatType, SenderId = m.SenderId, SenderName = m.SenderName,
        SenderAvatar = m.SenderAvatar, FromMe = m.FromMe, ContentType = m.ContentType, Text = m.Text,
        ImageUrl = m.ImageUrl, ImageWidth = m.ImageWidth, ImageHeight = m.ImageHeight,
        StickerUrl = m.StickerUrl, AudioUrl = m.AudioUrl, AudioSeconds = m.AudioSeconds,
        VideoUrl = m.VideoUrl, VideoSeconds = m.VideoSeconds, FileName = m.FileName, FileUrl = m.FileUrl, FileSize = m.FileSize,
        QuoteMsgId = m.QuoteMsgId, QuoteText = m.QuoteText, QuoteImageUrl = m.QuoteImageUrl,
        PostId = m.PostId, PostTitle = m.PostTitle, PostContent = m.PostContent,
        ButtonsJson = m.ButtonsJson, FormJson = m.FormJson, TipText = m.TipText,
        CallText = m.CallText, CallStatusText = m.CallStatusText,
        SendTimeMs = m.SendTimeMs, MsgSeq = m.MsgSeq, UpdateTimeMs = m.UpdateTimeMs,
        IsRecalled = m.IsRecalled, RecalledByName = m.RecalledByName, IsEdited = m.IsEdited, EditTimeMs = m.EditTimeMs,
    };
}

/// <summary>
/// 1v1 私聊页：顶栏头像 + 名字；气泡式消息列表（自己的右对齐、对方的左对齐，同一发送者 5 分钟内叠放，
/// 跨天插日期分隔线）；底部输入框 + 发图 + 发送；长按消息出菜单（回复 / 复制 / 编辑 / 撤回 / 转发 / 删除）。
/// 历史走 list-message 翻页；实时走 WebSocket（MessageReceived），断线重连后补拉（云湖模式下暂未开放，调用方静默忽略）；
/// 进会话调 dismiss-notification 清未读。云湖没有单条已读回执，这里不显示“已读”小字。
/// </summary>
public partial class ChatViewModel : ViewModelBase, IBackHandler
{
    private readonly AppServices _app;
    private readonly ChatAuthor _me;
    private readonly ChatAuthor _peer;
    private string? _cursor;
    private long _lastUpdateMs;
    private bool _catchingUp;

    /// <summary>同一发送者相隔不超过这么久的消息叠在一起。</summary>
    public static readonly TimeSpan GroupWindow = TimeSpan.FromMinutes(5);

    /// <summary>从会话列表 / 他人主页打开 1v1 聊天：chatId 就是对方的 userId（chat_type=1），无需新接口。
    /// readOnly：通知 Tab 里内嵌的社区助手实例（只读，没有输入栏）；单独打开的聊天页（包括机器人）不是只读的。</summary>
    public ChatViewModel(AppServices app, string chatId, int chatType, string name, string? avatarUrl, bool readOnly = false)
    {
        _app = app;
        ChatId = chatId;
        ChatType = chatType;
        IsReadOnly = readOnly;
        var me = app.CurrentAccount;
        _me = new ChatAuthor(string.IsNullOrWhiteSpace(me.DisplayName) ? me.Name : me.DisplayName!, me.Avatar, false, null);
        _peer = new ChatAuthor(name, avatarUrl, false, null);
        app.Data.UserChats.MessageReceived += OnMessageReceived;
        app.Data.UserChats.ConnectionChanged += OnConnectionChanged;
        app.Data.UserChats.EnsureConnected();
        _ = LoadAsync();
    }

    public ChatViewModel(AppServices app, UserConversation c, bool readOnly = false)
        : this(app, c.ChatId, c.ChatType, c.Name, c.AvatarUrl, readOnly)
    {
    }

    public ChatViewModel() : this(new AppServices(), "u_pixel_pizza", UserChatTypes.Private, "pixel_pizza", "avatar_coderroring.png") { }

    public string ChatId { get; }
    public int ChatType { get; }
    public string Name => _peer.Name;
    public string? AvatarUrl => _peer.AvatarUrl;
    public bool HasAvatar => _peer.HasAvatar;
    public string Initial => _peer.Initial;

    /// <summary>机器人会话（chat_type=3）。通知 Tab 里内嵌的是同一类会话，但只读（见 IsReadOnly）。</summary>
    public bool IsBotSession => ChatType == UserChatTypes.Bot;
    public bool IsGroup => ChatType == UserChatTypes.Group;

    /// <summary>是不是通知 Tab 里内嵌的只读实例（社区助手通知）：没有输入栏、不能发消息、不能回复。单独打开的机器人聊天页不是只读的。</summary>
    public bool IsReadOnly { get; }

    /// <summary>顶栏名字下方：只读的通知实例显示“通知”；单独打开的机器人聊天显示“机器人”；群聊显示“群聊”；1v1 显示“私信”（云湖没有在线状态接口，不显示“在线”）。</summary>
    public string StatusLine => IsReadOnly ? Loc.T("chat.botStatus") : ChatType switch
    {
        UserChatTypes.Bot => Loc.T("chat.bot"),
        UserChatTypes.Group => Loc.T("chat.groupChat"),
        _ => Loc.T("chat.directMessage"),
    };

    public ObservableCollection<ChatMessageRow> Messages { get; } = new();
    public LoadState Load { get; } = new();

    [ObservableProperty] public partial bool HasMore { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    [NotifyPropertyChangedFor(nameof(CanSendNow))]
    public partial string? Draft { get; set; }

    public bool CanSendNow => CanSend();
    public bool IsEmpty => Load.HasLoaded && Messages.Count == 0;

    /// <summary>回复引用（输入框上方预览条）；进入编辑模式时清空。</summary>
    [ObservableProperty] public partial ChatMessageRow? QuoteRow { get; set; }

    /// <summary>正在编辑的消息（输入框上方显示“正在编辑”条，发送走 EditAsync）；开始回复时清空。</summary>
    [ObservableProperty] public partial ChatMessageRow? EditingRow { get; set; }

    /// <summary>新消息追加到底部时触发（View 滚到底）。</summary>
    public event EventHandler? ScrollToEndRequested;

    private async Task LoadAsync()
    {
        await Load.RunAsync(async () =>
        {
            var page = await _app.Data.UserChats.GetMessagesAsync(ChatId, ChatType);
            Messages.Clear();
            foreach (var m in page.Items) Append(m);
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
            _lastUpdateMs = Messages.Count > 0 ? Messages.Max(r => r.Message.UpdateTimeMs) : 0;
        });
        OnPropertyChanged(nameof(IsEmpty));
        _ = DismissAsync();
        ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>首次加载失败：点「重试」。</summary>
    [RelayCommand] private Task RetryLoad() => LoadAsync();

    /// <summary>通知 Tab 内嵌时用：刷新 / 切回通知 Tab 时重拉消息（重拉完照常清未读、滚到底）。</summary>
    public Task RefreshAsync() => LoadAsync();

    /// <summary>顶栏头像 / 名字：1v1 打开对方主页（chatId 就是对方 userId）；群聊打开群详情。</summary>
    [RelayCommand]
    private void OpenProfile()
    {
        if (ChatType == UserChatTypes.Private) Profile.ProfileViewModel.Open(_app, Name, ChatId, AvatarUrl);
        else if (IsGroup) OpenGroupDetail();
    }

    /// <summary>会话右上群详情入口（群聊才显）：群资料 + 分享（外部/内部两种形式）。</summary>
    [RelayCommand]
    private void OpenGroupDetail()
    {
        if (IsGroup) _app.Nav.Push(new GroupShareViewModel(_app, ChatId, Name, AvatarUrl));
    }

    /// <summary>点群聊邀请卡：进群分享页（不跳浏览器）。</summary>
    [RelayCommand]
    private void OpenGroupInvite(ChatMessageRow row)
    {
        if (row.GroupInvite is { } link) _app.Nav.Push(new GroupShareViewModel(_app, link));
    }

    [RelayCommand]
    private async Task LoadOlder()
    {
        if (_cursor is null) return;
        try
        {
            var page = await _app.Data.UserChats.GetMessagesAsync(ChatId, ChatType, _cursor);
            for (var i = page.Items.Count - 1; i >= 0; i--)
                Messages.Insert(0, Row(page.Items[i]));
            Regroup();
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    private ChatMessageRow Row(ChatMessage m)
    {
        if (m.FromMe) return new ChatMessageRow(m, _me, _app, IsReadOnly);
        // 群聊里每条消息的作者是发消息的人（名字/头像按 sender 字段），不是群本身；1v1/机器人会话仍用对方。
        if (ChatType == UserChatTypes.Group && !string.IsNullOrWhiteSpace(m.SenderName))
            return new ChatMessageRow(m, new ChatAuthor(m.SenderName, m.SenderAvatar, false, null), _app, IsReadOnly);
        return new ChatMessageRow(m, _peer, _app, IsReadOnly);
    }

    private ChatMessageRow Append(ChatMessage m)
    {
        var row = Row(m);
        Place(row, Messages.LastOrDefault());
        Messages.Add(row);
        OnPropertyChanged(nameof(IsEmpty));
        return row;
    }

    /// <summary>按上一条决定：是否新起一组（换人 / 超过 5 分钟 / 跨天 / 上一条发送失败）、是否插日期分隔线。</summary>
    private void Place(ChatMessageRow row, ChatMessageRow? prev)
    {
        var t = BotTime.Parse(row.Message.TimeIso);
        var p = BotTime.Parse(prev?.Message.TimeIso);
        var newDay = t is not null && (p is null || p.Value.Date != t.Value.Date);
        row.DayLabel = newDay ? BotTime.Day(row.Message.TimeIso) : null;
        row.IsGroupStart = prev is null || newDay || prev.FromMe != row.FromMe || prev.IsFailed ||
                           // 群聊里换人也要新起一组（不然不同人的消息会叠在同一个头像下面）。
                           (ChatType == UserChatTypes.Group && prev is not null && prev.Message.SenderId != row.Message.SenderId) ||
                           t is null || p is null || t.Value - p.Value > GroupWindow || t.Value < p.Value;
    }

    private void Regroup()
    {
        ChatMessageRow? prev = null;
        foreach (var r in Messages) { Place(r, prev); prev = r; }
    }

    private void UpdateLastUpdate(ChatMessage m)
    {
        if (m.UpdateTimeMs > _lastUpdateMs) _lastUpdateMs = m.UpdateTimeMs;
    }

    private bool CanSend() => !IsReadOnly && !string.IsNullOrWhiteSpace(Draft) && Draft.Trim().Length <= 2000;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task Send()
    {
        var text = Draft!.Trim();
        Draft = null;
        // 编辑模式：先乐观改本地，再调接口；失败回滚
        if (EditingRow is { } edit)
        {
            EditingRow = null;
            var old = ChatMessageRow.Copy(edit.Message);
            var edited = ChatMessageRow.Copy(edit.Message);
            edited.Text = text;
            edited.IsEdited = true;
            edited.EditTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            edited.UpdateTimeMs = edited.EditTimeMs;
            edit.Message = edited;
            try { await _app.Data.UserChats.EditAsync(edited.Id, ChatId, ChatType, text, edited.ContentType); }
            catch (Exception e) { edit.Message = old; _app.ReportError(e); }
            return;
        }
        var quote = QuoteRow;
        QuoteRow = null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var row = Append(new ChatMessage
        {
            Id = "local", ChatId = ChatId, ChatType = ChatType, FromMe = true, Text = text,
            ContentType = ChatContentType.Text, SendTimeMs = now, UpdateTimeMs = now,
            QuoteMsgId = quote?.Message.Id ?? "", QuoteText = quote?.Message.Text, QuoteImageUrl = quote?.Message.ImageUrl,
        });
        row.IsPending = true;
        ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
        try
        {
            row.Message = await _app.Data.UserChats.SendTextAsync(ChatId, ChatType, text, ChatContentType.Text,
                quote?.Message.Id, quote?.Message.Text);
            row.IsPending = false;
            row.ErrorText = null;
            UpdateLastUpdate(row.Message);
        }
        catch (Exception e)
        {
            row.IsPending = false;
            row.IsFailed = true;
            row.ErrorText = e is ApiException a ? a.Message : null;
            Regroup();
            _app.ReportError(e);
        }
    }

    /// <summary>取消回复引用 / 退出编辑模式。</summary>
    [RelayCommand]
    private void ClearQuote()
    {
        QuoteRow = null;
        EditingRow = null;
        Draft = null;
    }

    [RelayCommand]
    private async Task SendImage()
    {
        if (_app.MediaPicker is not { } picker) { _app.Toast(Loc.T("common.pickerUnsupported")); return; }
        var picked = await picker.PickAsync(Services.MediaKind.Image);
        if (picked is null) return;
        var quote = QuoteRow;
        QuoteRow = null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var row = Append(new ChatMessage
        {
            Id = "local-img", ChatId = ChatId, ChatType = ChatType, FromMe = true,
            ContentType = ChatContentType.Image, SendTimeMs = now, UpdateTimeMs = now,
            QuoteMsgId = quote?.Message.Id ?? "", QuoteText = quote?.Message.Text, QuoteImageUrl = quote?.Message.ImageUrl,
        });
        row.IsUploading = true;
        row.IsPending = true;
        ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
        try
        {
            using var stream = picked.Content;
            row.Message = await _app.Data.UserChats.SendImageAsync(ChatId, ChatType, stream, picked.FileName, picked.ContentType,
                quote?.Message.Id, quote?.Message.Text, quote?.Message.ImageUrl);
            row.IsPending = false;
            row.IsUploading = false;
            row.ErrorText = null;
            UpdateLastUpdate(row.Message);
        }
        catch (Exception e)
        {
            row.IsPending = false;
            row.IsUploading = false;
            row.IsFailed = true;
            row.ErrorText = e is ApiException a ? a.Message : null;
            Regroup();
            _app.ReportError(e);
        }
    }

    /// <summary>失败的消息点一下重发（图片失败无法重发：本地文件已释放，提示重新选图）。</summary>
    [RelayCommand]
    private async Task Retry(ChatMessageRow row)
    {
        if (!row.IsFailed) return;
        if (row.Message.ContentType == ChatContentType.Image)
        {
            _app.Toast(Loc.T("chat.imageSendFailedRetry"));
            return;
        }
        row.IsFailed = false;
        row.IsPending = true;
        row.ErrorText = null;
        Regroup();
        try
        {
            row.Message = await _app.Data.UserChats.SendTextAsync(ChatId, ChatType, row.Message.Text, row.Message.ContentType,
                row.Message.QuoteMsgId, row.Message.QuoteText);
            row.IsPending = false;
            UpdateLastUpdate(row.Message);
        }
        catch (Exception e) { row.IsPending = false; row.IsFailed = true; row.ErrorText = e is ApiException a ? a.Message : null; _app.ReportError(e); }
    }

    /// <summary>点文章消息（通知里带的帖子）：有 post_id 就跳帖子详情（视频帖进视频页）；没 post_id 的只展示，不编跳转。</summary>
    [RelayCommand]
    private async Task OpenArticle(ChatMessageRow row)
    {
        if (row.Message.PostId is not { } postId) return;
        PostDto post;
        try { post = await _app.Data.Feed.GetPostAsync(postId); }
        catch (Exception e) { _app.ReportError(e); return; }
        if (post.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, post));
        else _app.Nav.Push(new Post.PostDetailViewModel(_app, post, null));
    }

    /// <summary>点通知帖子微卡：按解析出的帖子 id 跳详情（拉不到报错 toast，不白屏）。</summary>
    [RelayCommand]
    private async Task OpenNotifPost(ChatMessageRow row)
    {
        if (row.Quoted?.QuotedPostId is not { } postId) return;
        PostDto post;
        try { post = await _app.Data.Feed.GetPostAsync(postId); }
        catch (Exception e) { _app.ReportError(e); return; }
        if (post.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, post));
        else _app.Nav.Push(new Post.PostDetailViewModel(_app, post, null));
    }

    /// <summary>点板块邀请卡：进板块主页。</summary>
    [RelayCommand]
    private void OpenBoardInvite(ChatMessageRow row)
    {
        if (row.BoardInvite is { } invite)
            Community.CommunityViewModel.OpenById(_app, invite.BoardId);
    }

    /// <summary>点通知板块小卡：按 alley-detail id 打开板块主页。</summary>
    [RelayCommand]
    private void OpenNotifBoard(ChatMessageRow row)
    {
        if (row.NotifBoardId is { } baId)
            Community.CommunityViewModel.OpenById(_app, baId);
    }

    /// <summary>长按消息的菜单：回复 / 复制 / 编辑（自己的文字）/ 撤回（自己的）/ 转发 / 删除。已撤回的消息没有菜单。只读实例（通知 Tab 内嵌）没有回复。</summary>
    public void OpenMessageMenu(ChatMessageRow row)
    {
        var s = _app.Sheets;
        var m = row.Message;
        if (m.IsRecalled) return;
        List<MenuItemViewModel> items = [];
        if (!IsReadOnly)
            items.Add(new(s, "reply", "Ph.ArrowBendUpLeft", Loc.T("chat.reply"), () => { QuoteRow = row; EditingRow = null; }));
        if (!string.IsNullOrEmpty(m.Text))
            items.Add(new(s, "copy-text", "Ph.Copy", Loc.T("common.copyText"), () => _ = _app.CopyAsync(m.Text, Loc.T("common.textCopied"))));
        if (m.FromMe && m.ContentType is ChatContentType.Text or ChatContentType.Markdown)
            items.Add(new(s, "edit", "Ph.PencilSimple", Loc.T("common.edit"), () => { EditingRow = row; QuoteRow = null; Draft = m.Text; }));
        if (m.FromMe)
            items.Add(new(s, "recall", "Ph.ArrowCounterClockwise", Loc.T("chat.recall"), () => _ = RecallAsync(row)));
        items.Add(new(s, "forward", "Ph.ShareFat", Loc.T("chat.forward"), () => _app.Sheets.Show(new ForwardSheetViewModel(_app, m, ChatType))));
        items.Add(new(s, "delete", "Ph.Trash", Loc.T("common.delete"), () => _ = DeleteAsync(row)));
        _app.Sheets.Show(new ActionMenuSheetViewModel(items));
    }

    private async Task RecallAsync(ChatMessageRow row)
    {
        try
        {
            await _app.Data.UserChats.RecallAsync(row.Message.Id, ChatId, ChatType);
            var recalled = ChatMessageRow.Copy(row.Message);
            recalled.IsRecalled = true;
            recalled.UpdateTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            row.Message = recalled;
            UpdateLastUpdate(recalled);
            Regroup();
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    private async Task DeleteAsync(ChatMessageRow row)
    {
        try
        {
            await _app.Data.UserChats.DeleteAsync(row.Message.Id, ChatId, ChatType);
            Messages.Remove(row);
            Regroup();
            OnPropertyChanged(nameof(IsEmpty));
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    /// <summary>实时到的消息：本会话的才处理；已有的 Id 是回显 / 编辑 / 撤回更新，直接替换那行，否则追加。</summary>
    private void OnMessageReceived(object? sender, ChatMessage m)
    {
        if (m.ChatId != ChatId || m.ChatType != ChatType) return;
        Dispatcher.UIThread.Post(() =>
        {
            var existing = Messages.FirstOrDefault(r => r.Message.Id == m.Id);
            if (existing is not null)
            {
                existing.Message = m;
                existing.IsPending = false;
                existing.IsUploading = false;
                Regroup();
            }
            else
            {
                Append(m);
                ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
            }
            UpdateLastUpdate(m);
            if (!m.FromMe) _ = DismissAsync();
        });
    }

    /// <summary>断线重连后按最后一条的 update_time 补拉（失败不弹错，下次打开再拉）。</summary>
    private void OnConnectionChanged(object? sender, bool connected)
    {
        if (!connected || _catchingUp) return;
        _ = CatchUpAsync();
    }

    private async Task CatchUpAsync()
    {
        if (_lastUpdateMs <= 0 || _catchingUp) return;
        _catchingUp = true;
        try
        {
            var updates = await _app.Data.UserChats.GetUpdatesAsync(ChatId, ChatType, _lastUpdateMs);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var m in updates)
                {
                    var existing = Messages.FirstOrDefault(r => r.Message.Id == m.Id);
                    if (existing is not null) existing.Message = m;
                    else Append(m);
                    UpdateLastUpdate(m);
                }
                if (updates.Count > 0) ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
            });
            // 补拉到的消息人在会话里已看到：照常清未读+记水位，别让 by-update 把红点刷回列表。
            if (updates.Any(m => !m.FromMe)) _ = DismissAsync();
        }
        catch { }
        finally { _catchingUp = false; }
    }

    private async Task DismissAsync()
    {
        // 已读水位 = 已看到的最后一条消息时间（本地乐观清零靠它压住服务端旧未读回弹）。
        var readUpToMs = Messages.Count > 0 ? Messages.Max(r => r.Message.SendTimeMs) : 0;
        try { await _app.Data.UserChats.DismissAsync(ChatId, readUpToMs); }
        catch { /* 服务端清未读失败也不回滚本地红点：水位已记，下次进会话再发 dismiss */ }
        // 本地乐观清零即通知收件箱清行红点/计数 + 重刷，dock 角标重刷。
        _app.NotifyConversationDismissed(ChatId);
        _ = _app.Tabs.RefreshInboxBadgeAsync();
    }

    private void Detach()
    {
        _app.Data.UserChats.MessageReceived -= OnMessageReceived;
        _app.Data.UserChats.ConnectionChanged -= OnConnectionChanged;
    }

    public bool HandleBack()
    {
        Detach();
        return false; // 继续交给导航返回
    }

    [RelayCommand]
    private void Back()
    {
        Detach();
        _app.Nav.GoBack();
    }
}
