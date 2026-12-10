using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.Services.Data;

namespace Duxiva.ViewModels.Bots;

/// <summary>消息作者（Discord 式消息行的头像 + 名字；bot 带 AI 标志和头衔）。</summary>
public sealed record ChatAuthor(string Name, string? AvatarUrl, bool IsBot, string? Title)
{
    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);
    public string Initial => Name.Length == 0 ? "?" : Name[..1].ToUpperInvariant();
    public bool HasTitle => IsBot && !string.IsNullOrWhiteSpace(Title);
}

/// <summary>
/// 聊天里的一条消息（Discord 式：全部左对齐）。同一发送者 5 分钟内的连续消息叠在组首条下面，
/// 只有组首条显示头像 + 名字 + 时间；跨天时上方插入日期分隔线。另含发送中 / 失败状态。
/// </summary>
public partial class BotMessageRow : ObservableObject
{
    public BotMessageRow(BotChatMessage m, ChatAuthor author)
    {
        Message = m;
        Author = author;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text), nameof(FromMe), nameof(FromBot), nameof(TimeText), nameof(FullTime))]
    public partial BotChatMessage Message { get; set; }

    public ChatAuthor Author { get; }
    public string Text => Message.Text;
    public bool FromMe => Message.FromMe;
    public bool FromBot => !Message.FromMe;

    /// <summary>组首条头部的时间（HH:mm）；叠放行悬停 / 长按时左侧显示同样的时间。</summary>
    public string TimeText => BotTime.Parse(Message.CreatedAt) is { } t ? t.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "";
    public string FullTime => BotTime.Stamp(Message.CreatedAt);

    /// <summary>组首条：显示头像、名字、时间。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStacked))]
    public partial bool IsGroupStart { get; set; } = true;

    public bool IsStacked => !IsGroupStart;

    /// <summary>日期分隔线文字（今天 / 昨天 / 10月27日）；null = 不显示。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDay))]
    public partial string? DayLabel { get; set; }

    public bool HasDay => !string.IsNullOrEmpty(DayLabel);

    /// <summary>触屏长按叠放行：临时显示左侧时间。</summary>
    [ObservableProperty] public partial bool IsPeek { get; set; }

    [ObservableProperty] public partial bool IsPending { get; set; }

    [ObservableProperty] public partial bool IsFailed { get; set; }
}

/// <summary>
/// 与 bot 私聊（新页面）：顶栏头像 + 名字 + 心情状态；Discord 式左对齐消息列表（头像 36dp + 名字 + 时间，
/// 同一发送者 5 分钟内的消息叠放，跨天插日期分隔线，自己的消息也左对齐）；底部输入框 + 发送。
/// 会话按 (用户, bot) 区分：主人和自己的 bot，或 chat_policy 允许时其他用户和公开 bot。
/// bot 的回复经 IBotChatService.MessageReceived 到达（Mock 延迟回一句）。
/// </summary>
public partial class BotChatViewModel : ViewModelBase, IBackHandler
{
    private readonly AppServices _app;
    private readonly Action? _changed;
    private string? _cursor;
    private DispatcherTimer? _typingTimeout;
    private readonly ChatAuthor _me;
    private readonly ChatAuthor _bot;

    /// <summary>同一发送者相隔不超过这么久的消息叠在一起。</summary>
    public static readonly TimeSpan GroupWindow = TimeSpan.FromMinutes(5);

    public BotChatViewModel(AppServices app, BotPeer peer, Action? changed = null)
    {
        _app = app;
        _changed = changed;
        Peer = peer;
        var me = app.CurrentAccount;
        _me = new ChatAuthor(string.IsNullOrWhiteSpace(me.DisplayName) ? me.Name : me.DisplayName!, me.Avatar, false, null);
        _bot = new ChatAuthor(peer.Name, peer.AvatarUrl, true, peer.CustomTitle);
        app.Data.BotChats.MessageReceived += OnMessageReceived;
        _ = LoadAsync();
    }

    public BotChatViewModel() : this(new AppServices(), new BotPeer("db_x", "aoc_helper", "AoC 小助手", null, null, null, false)) { }

    public BotPeer Peer { get; }
    public string Name => Peer.Name;
    public string Handle => "m/" + Peer.Username;
    public string? AvatarUrl => Peer.AvatarUrl;
    public bool HasAvatar => Peer.HasAvatar;
    public string Initial => Peer.Initial;
    public string? CustomTitle => Peer.CustomTitle;
    public bool HasTitle => !string.IsNullOrWhiteSpace(Peer.CustomTitle);

    /// <summary>顶栏名字下方：心情状态，没有时显示运行状态。</summary>
    public string StatusLine => BotMood.Display(Peer.Mood) ?? (Peer.IsSuspended ? "已暂停" : "运行中 · " + Handle);
    public bool IsSuspended => Peer.IsSuspended;

    public ObservableCollection<BotMessageRow> Messages { get; } = new();
    public LoadState Load { get; } = new();

    [ObservableProperty] public partial bool HasMore { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    [NotifyPropertyChangedFor(nameof(CanSendNow))]
    public partial string? Draft { get; set; }

    [ObservableProperty] public partial bool IsBotTyping { get; private set; }

    public string TypingText => Name + " 正在输入…";
    public bool CanSendNow => CanSend();
    public bool IsEmpty => Load.HasLoaded && Messages.Count == 0;

    /// <summary>新消息追加到底部时触发（View 滚到底）。</summary>
    public event EventHandler? ScrollToEndRequested;

    private async Task LoadAsync()
    {
        await Load.RunAsync(async () =>
        {
            var page = await _app.Data.BotChats.GetMessagesAsync(Peer.DxbotsIc);
            Messages.Clear();
            foreach (var m in page.Items) Append(m);
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
        });
        OnPropertyChanged(nameof(IsEmpty));
        ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>首次加载失败：点「重试」。</summary>
    [RelayCommand] private Task RetryLoad() => LoadAsync();

    /// <summary>顶栏头像 / 名字：打开 bot 的公开主页。</summary>
    [RelayCommand] private void OpenProfile() => _app.Nav.Push(new BotProfileViewModel(_app, Peer.DxbotsIc));

    [RelayCommand]
    private async Task LoadOlder()
    {
        if (_cursor is null) return;
        try
        {
            var page = await _app.Data.BotChats.GetMessagesAsync(Peer.DxbotsIc, _cursor);
            for (var i = page.Items.Count - 1; i >= 0; i--)
                Messages.Insert(0, Row(page.Items[i]));
            Regroup();
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    private BotMessageRow Row(BotChatMessage m) => new(m, m.FromMe ? _me : _bot);

    private BotMessageRow Append(BotChatMessage m)
    {
        var row = Row(m);
        Place(row, Messages.LastOrDefault());
        Messages.Add(row);
        OnPropertyChanged(nameof(IsEmpty));
        return row;
    }

    /// <summary>按上一条决定：是否新起一组（换人 / 超过 5 分钟 / 跨天 / 上一条发送失败）、是否插日期分隔线。</summary>
    private static void Place(BotMessageRow row, BotMessageRow? prev)
    {
        var t = BotTime.Parse(row.Message.CreatedAt);
        var p = BotTime.Parse(prev?.Message.CreatedAt);
        var newDay = t is not null && (p is null || p.Value.Date != t.Value.Date);
        row.DayLabel = newDay ? BotTime.Day(row.Message.CreatedAt) : null;
        row.IsGroupStart = prev is null || newDay || prev.FromMe != row.FromMe || prev.IsFailed ||
                           t is null || p is null || t.Value - p.Value > GroupWindow || t.Value < p.Value;
    }

    private void Regroup()
    {
        BotMessageRow? prev = null;
        foreach (var r in Messages) { Place(r, prev); prev = r; }
    }

    /// <summary>触屏长按叠放行：切换显示它的时间。</summary>
    public void TogglePeek(BotMessageRow row)
    {
        if (row.IsGroupStart) return;
        var on = !row.IsPeek;
        foreach (var r in Messages) r.IsPeek = false;
        row.IsPeek = on;
    }

    private bool CanSend() => !Peer.IsSuspended && !string.IsNullOrWhiteSpace(Draft) && Draft.Trim().Length <= BotProfileRules.MaxMessage;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task Send()
    {
        var text = Draft!.Trim();
        Draft = null;
        var row = Append(new BotChatMessage { Id = "local", DxbotsIc = Peer.DxbotsIc, FromMe = true, Text = text, CreatedAt = DateTimeOffset.Now.ToString("o") });
        row.IsPending = true;
        ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
        try
        {
            row.Message = await _app.Data.BotChats.SendMessageAsync(Peer.DxbotsIc, text);
            row.IsPending = false;
            StartTyping();
        }
        catch (Exception e)
        {
            row.IsPending = false;
            row.IsFailed = true;
            Regroup();
            if (e is ApiException { StatusCode: 409 or 400 } a) _app.Toast(a.Message); else _app.ReportError(e);
        }
    }

    /// <summary>失败的消息点一下重发。</summary>
    [RelayCommand]
    private async Task Retry(BotMessageRow row)
    {
        if (!row.IsFailed) return;
        row.IsFailed = false;
        row.IsPending = true;
        Regroup();
        try
        {
            row.Message = await _app.Data.BotChats.SendMessageAsync(Peer.DxbotsIc, row.Text);
            row.IsPending = false;
            StartTyping();
        }
        catch (Exception e) { row.IsPending = false; row.IsFailed = true; _app.ReportError(e); }
    }

    private void StartTyping()
    {
        IsBotTyping = true;
        ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
        _typingTimeout?.Stop();
        _typingTimeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(25) };
        _typingTimeout.Tick += (_, _) => { IsBotTyping = false; _typingTimeout?.Stop(); };
        _typingTimeout.Start();
    }

    private void OnMessageReceived(object? sender, BotChatMessage m)
    {
        if (m.DxbotsIc != Peer.DxbotsIc) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (Messages.Any(r => r.Message.Id == m.Id)) return;
            IsBotTyping = false;
            _typingTimeout?.Stop();
            Append(m);
            ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
        });
    }

    private void Detach()
    {
        _app.Data.BotChats.MessageReceived -= OnMessageReceived;
        _typingTimeout?.Stop();
        _changed?.Invoke();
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
