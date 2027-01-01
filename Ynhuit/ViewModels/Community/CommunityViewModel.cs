using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.Feed;
using Ynhuit.ViewModels.Search;
using Ynhuit.ViewModels.Shell;

namespace Ynhuit.ViewModels.Community;

public partial class FlairChip : ObservableObject
{
    public FlairChip(string text) => Text = text;
    public string Text { get; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public sealed record PinnedCard(string Title, string? ImageUrl, string? PostId)
{
    public bool HasImage => !string.IsNullOrEmpty(ImageUrl);
}

/// <summary>
/// 社区主页。两种形态：
/// 1) 自己刚创建的社区（版主）：版主工具、见解卡片、「建立社区」进度卡片、空帖子列表；
/// 2) 已订阅的社区：成员统计、flair 筛选、社区置顶帖、帖子卡片。
/// </summary>
public partial class CommunityViewModel : ViewModelBase, IFullBleedPage
{
    public bool IsFullBleed => true;

    private readonly AppServices _app;
    private CommunityInfo _info;
    private string? _postsRequestedFor;

    /// <summary>
    /// 打开社区：先用已知摘要（preview 或名字）即时进页（点击即时反馈+转场，
    /// 不再等 ba/info 拉完才动，2026-12-31），完整资料回来后原地刷新头部；
    /// 帖子列表按名字并行加载。拉取失败：有 preview 静默保留（同旧兜底），
    /// 没 preview 报错提示但留在页面（帖子仍可按名字加载）。
    /// </summary>
    public static async void Open(AppServices app, string name, CommunityInfo? preview = null)
    {
        if (app.Nav.Current is CommunityViewModel cur
            && string.Equals(cur.CommunityName, name, System.StringComparison.OrdinalIgnoreCase)) return;
        var vm = new CommunityViewModel(app, preview ?? new CommunityInfo
        {
            Name = name,
            IsSubscribed = BoardFollowState.TryGet(null, name) ?? false,
        });
        app.Nav.Push(vm);
        try { vm.ApplyInfo(await app.Data.Communities.GetCommunityAsync(name)); }
        catch (System.Exception e) { if (preview is null) app.ReportError(e); }
    }

    /// <summary>完整资料回来后原地刷新（预览进页的第二拍）：头部/订阅/标识/精华全换真值。</summary>
    private void ApplyInfo(CommunityInfo info)
    {
        _info = info;
        Ynhuit.ViewModels.Post.ModeratorRoles.Note(info);
        IconBrush = SolidColorBrush.Parse(info.IsNew ? "#FFFFFF" : info.IconColor);
        IsSubscribed = BoardFollowState.TryGet(
            long.TryParse(info.Id, out var id) && id > 0 ? id : null, info.Name) ?? info.IsSubscribed;
        _info.IsSubscribed = IsSubscribed;
        Flairs = info.Flairs.Select(f => new FlairChip(f)).ToList();
        if (Flairs.Count > 0) Flairs[0].IsSelected = true;
        Essence.Clear();
        foreach (var pin in info.Essence) Essence.Add(new PinnedCard(pin.Title, pin.Image, pin.PostId));
        foreach (var prop in new[]
        {
            nameof(Name), nameof(CommunityName), nameof(ScrollKey), nameof(Description),
            nameof(BannerUrl), nameof(IconUrl), nameof(HasIcon), nameof(IconBrush),
            nameof(StatsLine), nameof(ActivityLine), nameof(HasStats), nameof(Topic),
            nameof(HasTopic), nameof(IsModerator), nameof(IsMember), nameof(Flairs),
            nameof(HasFlairs), nameof(HasEssence), nameof(BellIcon),
        }) OnPropertyChanged(prop);
        // 预览时名字未知没拉帖子（或名字变了）：现在按真名拉
        if (!info.IsNew && info.Name.Length > 0 && _postsRequestedFor != info.Name)
            _ = LoadPostsAsync(null);
    }

    public CommunityViewModel(AppServices app, CommunityInfo info)
    {
        _app = app;
        _info = info;
        Ynhuit.ViewModels.Post.ModeratorRoles.Note(info);
        IconBrush = SolidColorBrush.Parse(info.IsNew ? "#FFFFFF" : info.IconColor);
        IsSubscribed = BoardFollowState.TryGet(
            long.TryParse(info.Id, out var baId) && baId > 0 ? baId : null, info.Name) ?? info.IsSubscribed;
        _info.IsSubscribed = IsSubscribed;
        Flairs = info.Flairs.Select(f => new FlairChip(f)).ToList();
        if (Flairs.Count > 0) Flairs[0].IsSelected = true;
        Essence = new(info.Essence.Select(p => new PinnedCard(p.Title, p.Image, p.PostId)));   // 精华索引载体（含旧置顶索引兼容）
        // 资料里自带的帖子先显示，随后用 IFeedService.GetCommunityPostsAsync 刷新
        foreach (var p in info.Posts.Where(ContentPrefs.Visible)) Posts.Add(Card(p));
        Posts.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(ShowEnd)); OnPropertyChanged(nameof(ShowError)); };
        // 加载态变化也要推空态 / 刷新态（IsEmpty 只在“加载完、没报错、列表为空”时为真，加载中不闪空态）
        Load.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(IsRefreshing)); OnPropertyChanged(nameof(ShowError)); };
        if (UserSettings.Current.GetCommunitySort(info.Name) is { } saved && SortOptions.Any(o => o.Key == saved.Sort))
            (_sort, _time) = (saved.Sort, saved.Sort == "top" ? saved.Time ?? "day" : null);
        if (!info.IsNew && info.Name.Length > 0) _ = LoadPostsAsync(null);
        // 详情页里点订阅 / 取消订阅：同步回已打开的社区页（和 PostEditedMessage 同一套广播）
        var bus = CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default;
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<CommunityViewModel, Ynhuit.ViewModels.Post.CommunityFollowChangedMessage>(bus, this,
            (r, m) =>
            {
                if (!string.Equals(m.Community, r._info.Name, System.StringComparison.OrdinalIgnoreCase)) return;
                r._info.IsSubscribed = m.Subscribed;
                r.SyncFromInfo();
            });
    }

    public CommunityViewModel() : this(new AppServices(), MockCatalog.AgeOfCivilization) { }

    public LoadState Load { get; } = new();

    private string? _flair, _cursor;

    private PostCardViewModel Card(PostDto p)
    {
        var card = new PostCardViewModel(_app, p, false) { IsCompact = IsCompact };
        card.Hide = () => _ = Post.PostActions.HideFromListAsync(_app, Posts, card, p.Id);
        card.RemoveFromList = () => Posts.Remove(card);
        return card;
    }

    /// <summary>第一页（切换 flair / 刷新）。</summary>
    private bool _postsLoadedOnce;
    private Task LoadPostsAsync(string? flair) => Load.RunAsync(async () =>
    {
        _postsRequestedFor = _info.Name;
        // 主动刷新 / 换 flair 回顶部：清掉已存位置；构造时第一次加载不清（冷启动恢复要留着）
        if (_postsLoadedOnce && Posts.Count > 0) ScrollPositionStore.Clear(ScrollKey);
        _postsLoadedOnce = true;
        var page = await _app.Data.Feed.GetCommunityPostsAsync(_info.Name, flair, null, _sort, _time);
        _flair = flair;
        // 原生置顶（isSticky 时间戳>0）进置顶区，与精华区 separate；原帖在列表照常出现
        foreach (var p in page.Items.Where(p => p.IsStickied).Reverse())
            if (!Pinned.Any(c => c.PostId == p.Id))
                Pinned.Insert(0, new PinnedCard(p.DisplayTitle, p.Image, p.Id));
        OnPropertyChanged(nameof(HasPinned));
        Posts.Clear();
        await UiChunking.AddRangeAsync(Posts, page.Items.Where(ContentPrefs.Visible).Select(Card));
        _cursor = page.NextCursor;
        HasMore = page.HasMore;
        OnPropertyChanged(nameof(ShowEnd));
    });

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEnd))]
    public partial bool HasMore { get; private set; }

    [ObservableProperty] public partial bool IsLoadingMore { get; private set; }

    /// <summary>列表尾部「已经到底了」。</summary>
    public bool ShowEnd => !HasMore && Posts.Count > 0;

    /// <summary>刷新：按当前 flair 重新拉第一页。</summary>
    [RelayCommand]
    private Task Refresh() => _info.IsNew ? Task.CompletedTask : LoadPostsAsync(_flair);

    /// <summary>滚到底：下一页（加载中 / 没有更多时忽略）。</summary>
    [RelayCommand]
    private async Task LoadMore()
    {
        if (!HasMore || IsLoadingMore || Load.IsLoading) return;
        IsLoadingMore = true;
        var cursor = _cursor;
        try
        {
            var page = await _app.Data.Feed.GetCommunityPostsAsync(_info.Name, _flair, cursor, _sort, _time);
            if (cursor != _cursor) return;
            var seen = new HashSet<string>(Posts.Select(x => x.Id));
            await UiChunking.AddRangeAsync(Posts, page.Items.Where(ContentPrefs.Visible).Where(p => seen.Add(p.Id)).Select(Card));
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
        }
        catch (System.Exception e) { _app.ReportError(e); }
        finally { IsLoadingMore = false; }
    }

    /// <summary>社区置顶帖卡片 → 帖子详情（视频帖进视频页）。</summary>
    [RelayCommand]
    private async Task OpenPinned(PinnedCard? card)
    {
        if (card?.PostId is not { Length: > 0 } id) return;
        try
        {
            var post = await _app.Data.Feed.GetPostAsync(id);
            if (post.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, post));
            else _app.Nav.Push(new Post.PostDetailViewModel(_app, post));
        }
        catch (System.Exception e) { _app.ReportError(e); }
    }

    public TabBarViewModel Tabs => _app.Tabs;

    public string Name => "v/" + _info.Name;

    /// <summary>板块裸名（发帖预选所在板块用）。</summary>
    public string CommunityName => _info.Name;

    /// <summary>滚动位置键（ScrollMemory / ScrollPositionStore 共用）。</summary>
    public string ScrollKey => "community:" + _info.Name;
    public string Description => _info.Description;
    public string BannerUrl => _info.Banner ?? "banner_default.png";
    public string? IconUrl => _info.Icon;
    public bool HasIcon => !string.IsNullOrEmpty(_info.Icon);
    public IBrush IconBrush { get; private set; }
    /// <summary>板块 ba id（预览进页防重复打开用；Mock/原生为空）。</summary>
    public string CommunityId => _info.Id;
    public string? StatsLine => _info.StatsLine;
    public string? ActivityLine => _info.ActivityLine;
    public bool HasStats => !string.IsNullOrEmpty(_info.StatsLine) && !IsModerator;
    public string? Topic => _info.Topic;
    public bool HasTopic => !string.IsNullOrEmpty(_info.Topic) && !IsModerator;

    public bool IsModerator => _info.IsModerator;
    public bool IsMember => !_info.IsModerator;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubscribeText))]
    public partial bool IsSubscribed { get; set; }

    public string SubscribeText => IsSubscribed ? "已订阅" : "加入";

    [RelayCommand]
    private Task ToggleSubscribe() => SetSubscribedAsync(_app, _info, !_info.IsSubscribed, SyncFromInfo);

    /// <summary>加入 / 退出（社区页、关于页、菜单「退出」共用）。乐观更新，失败回滚；
    /// 加入且尚未开启通知时弹出「获取最佳内容」提示。</summary>
    public static async Task SetSubscribedAsync(AppServices app, CommunityInfo info, bool target, System.Action changed)
    {
        info.IsSubscribed = target;
        changed();
        // 即时同步：乐观广播给已打开的详情/社区页/关于页/搜索行/全部社区列表
        CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(
            new Ynhuit.ViewModels.Post.CommunityFollowChangedMessage(info.Name, target));
        try
        {
            await app.Data.Communities.SetSubscribedAsync(info.Name, target);
            app.NotifyCommunitiesChanged();   // 抽屉「你的社区」即时刷新
            if (target && info.NotificationLevel == "off") app.Sheets.Show(new BestContentSheetViewModel(app, info, changed));
            else if (!target) app.Toast($"已退出 v/{info.Name}");
        }
        catch (System.Exception e)
        {
            info.IsSubscribed = !target;
            changed();
            CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(
                new Ynhuit.ViewModels.Post.CommunityFollowChangedMessage(info.Name, !target));
            app.ReportError(e);
        }
    }

    /// <summary>CommunityInfo 被其他页面 / 弹窗修改后刷新绑定。</summary>
    public void SyncFromInfo()
    {
        IsSubscribed = _info.IsSubscribed;
        OnPropertyChanged(nameof(BellIcon));
    }

    // ---- 铃铛 / 关于 / 分享 / 菜单 ----
    public string BellIcon => _info.IsMuted ? "Ph.SpeakerSlash" : CommunityNotifySheetViewModel.IconFor(_info.NotificationLevel);

    [RelayCommand]
    private void OpenNotify() => _app.Sheets.Show(new CommunityNotifySheetViewModel(_app, _info, SyncFromInfo));

    [RelayCommand]
    private void OpenAbout() => _app.Nav.Push(new CommunityAboutViewModel(_app, _info, this));

    [RelayCommand]
    private void Share() => OpenShare(_app, _info);

    /// <summary>板块分享链接：云湖模式 Id 就是 ba 数字 id（YunhuMappers.ToCommunity），
    /// 真链接 yunhu://alley-detail?id=&lt;id&gt;（2026-12-13 用户实测官方格式，粘到官方客户端能打开）；
    /// Id 为空/非数字/0（Mock 等）回落旧 ynhuit.com 形式，不给假 alley 链接。</summary>
    public static string Permalink(CommunityInfo info) =>
        long.TryParse(info.Id, out var baId) && baId > 0
            ? $"yunhu://alley-detail?id={baId}"
            : $"https://www.ynhuit.com/v/{info.Name}/";

    /// <summary>按 ba id 打开板块（alley-detail 深链/卡片频道名）：先用已知名字/头像
    /// 预览即时进页，ba/info 回来原地刷新；名字未知时先出骨架页，拉不到报错并退回。</summary>
    public static async void OpenById(AppServices app, string id,
        string? previewName = null, string? previewAvatar = null)
    {
        if (app.Nav.Current is CommunityViewModel cur && cur.CommunityId == id && id.Length > 0) return;
        var vm = new CommunityViewModel(app, new CommunityInfo
        {
            Id = id,
            Name = previewName ?? "",
            Icon = previewAvatar,
            IsSubscribed = BoardFollowState.TryGet(
                long.TryParse(id, out var baId) && baId > 0 ? baId : null, previewName) ?? false,
        });
        app.Nav.Push(vm);
        try { vm.ApplyInfo(await app.Data.Communities.GetCommunityByIdAsync(id)); }
        catch (System.Exception e)
        {
            app.ReportError(e);
            if (string.IsNullOrEmpty(previewName) && ReferenceEquals(app.Nav.Current, vm))
                app.Nav.GoBack();   // 名字都不知道的空页不留着
        }
    }

    /// <summary>板块分享文案：板块名 + 介绍 + alley-detail 深链（应用内粘贴识别进板块）；
    /// 有介绍载体帖再附 yhchat.com/c/p/{id} 作外部落地（浏览器/官方客户端能打开）。</summary>
    public static string ShareText(CommunityInfo info)
    {
        var lines = new List<string> { info.Name };
        var desc = Controls.MarkdownView.ToPlainText(info.Description).Trim();
        if (desc.Length > 0) lines.Add(desc.Length > 200 ? desc[..200] + "…" : desc);
        lines.Add("邀请加入该板块：" + Permalink(info));
        if (!string.IsNullOrEmpty(info.IntroPostId))
            lines.Add("板块介绍：https://www.yhchat.com/c/p/" + info.IntroPostId);
        return string.Join("\n", lines);
    }

    public static void OpenShare(AppServices app, CommunityInfo info) =>
        app.Sheets.Show(new Post.ShareSheetViewModel(app, string.IsNullOrEmpty(info.Id) ? "t5_" + info.Name : info.Id,
            "v/" + info.Name, Permalink(info), shareText: ShareText(info)) { Heading = "分享" });

    public static void MessageMods(AppServices app, CommunityInfo info) => app.Nav.Push(new ModMailViewModel(app, info.Name));

    /// <summary>社区「⋮」菜单（原版第 8 张截图）。</summary>
    [RelayCommand]
    private void OpenMenu()
    {
        var s = _app.Sheets;
        var n = _info.Name;
        _app.Sheets.Show(new Post.ActionMenuSheetViewModel(
        [
            new(s, "copy-link", "Ph.Link", "复制分享文案", () => _ = _app.CopyAsync(ShareText(_info), "已复制分享文案")),
            new(s, "share", "Ph.ShareFat", "分享", () => OpenShare(_app, _info)),
            new(s, "custom-feed", "Ph.Heart", "添加到定制信息流", () => _app.Sheets.Show(new Post.CustomFeedSheetViewModel(_app, n))),
            new(s, "flair", "Ph.Tag", "编辑标识", () => _app.Sheets.Show(new Post.UserFlairSheetViewModel(_app, n))),
            new(s, "about", "Ph.Info", "了解有关该社区的更多信息", OpenAbout),
            new(s, "modmail", "Ph.Bell", "向版主发送消息", () => MessageMods(_app, _info)),
            new(s, "mute", "Ph.SpeakerSlash", _info.IsMuted ? $"取消静音 v/{n}" : $"将 v/{n} 静音", () => _ = ToggleMuteAsync()),
            new(s, "shortcut", "Ph.Plus", "添加到主屏幕", () => _ = PinAsync()),
            new(s, "leave", "Ph.MinusCircle", _info.IsSubscribed ? $"退出 v/{n}" : $"加入 v/{n}",
                () => _ = SetSubscribedAsync(_app, _info, !_info.IsSubscribed, SyncFromInfo)),
        ]));
    }

    private async Task ToggleMuteAsync()
    {
        var target = !_info.IsMuted;
        _info.IsMuted = target;
        SyncFromInfo();
        try
        {
            await _app.Data.Communities.SetMutedAsync(_info.Name, target);
            _app.Toast(target ? $"已将 v/{_info.Name} 静音" : $"已取消静音 v/{_info.Name}");
        }
        catch (System.Exception e) { _info.IsMuted = !target; SyncFromInfo(); _app.ReportError(e); }
    }

    private async Task PinAsync()
    {
        try
        {
            if (await _app.Share.PinShortcutAsync("v_" + _info.Name, "v/" + _info.Name, _info.Icon, $"{Ynhuit.Branding.Brand.DeepLinkScheme}://v/{_info.Name}"))
                _app.Toast("已添加到主屏幕");
        }
        catch (System.Exception e) { _app.ReportError(e); }
    }

    // ---- 版主栏：视图切换 ----
    [ObservableProperty] public partial bool IsCompact { get; set; } = ContentPrefs.CompactByDefault;   // 设置 › 默认视图

    [RelayCommand]
    private void ToggleLayout()
    {
        IsCompact = !IsCompact;
        foreach (var p in Posts) p.IsCompact = IsCompact;
        _app.Toast(IsCompact ? "已切换为紧凑视图" : "已切换为卡片视图");
    }

    // ---- 版主：建立社区进度 ----
    [ObservableProperty]
    public partial bool SetupExpanded { get; set; } = true;

    public int SetupDone => 1;
    public int SetupTotal => 3;
    public double SetupProgress => (double)SetupDone / SetupTotal;
    public string SetupText => $"成就解锁进度：{SetupDone}/{SetupTotal}";

    [RelayCommand] private void ToggleSetup() => SetupExpanded = !SetupExpanded;

    /// <summary>「完成」：打开版主欢迎 / 设置引导。</summary>
    [RelayCommand] private void FinishSetup() => OpenModTools();

    private static readonly System.Collections.Generic.HashSet<string> s_modWelcomed = new(System.StringComparer.OrdinalIgnoreCase);

    /// <summary>版务工具：进入版务中心（队列 / 规则 / 封禁 / 日志）；新社区本次运行第一次进入时再弹欢迎引导。</summary>
    [RelayCommand]
    private void OpenModTools()
    {
        _app.Nav.Push(new Moderation.ModHubViewModel(_app, _info.Name));
        if (_info.IsNew && s_modWelcomed.Add(_info.Name))
            _app.Sheets.Show(new ModWelcomeSheetViewModel(_app, _info.Name));
    }

    // ---- 成员：筛选 / 置顶 / 帖子 ----
    public List<FlairChip> Flairs { get; private set; }
    public bool HasFlairs => Flairs.Count > 0;
    public System.Collections.ObjectModel.ObservableCollection<PinnedCard> Pinned { get; } = new();
    public bool HasPinned => Pinned.Count > 0;
    public System.Collections.ObjectModel.ObservableCollection<PinnedCard> Essence { get; }
    public bool HasEssence => Essence.Count > 0;
    [ObservableProperty] public partial bool EssenceExpanded { get; set; } = true;
    [RelayCommand] private void ToggleEssence() => EssenceExpanded = !EssenceExpanded;

    [ObservableProperty]
    public partial bool PinnedExpanded { get; set; } = true;

    [RelayCommand] private void TogglePinned() => PinnedExpanded = !PinnedExpanded;

    public System.Collections.ObjectModel.ObservableCollection<PostCardViewModel> Posts { get; } = new();

    /// <summary>加载完成、没报错、一条帖子都没有：显示空状态页（带重试），不要空白页。
    /// 以前是 Posts.Count == 0，加载中也会误判为空（原来那条 320 高空白占位就是这么来的）。</summary>
    public bool IsEmpty => Load.HasLoaded && !Load.HasError && Posts.Count == 0;

    /// <summary>刷新中（已有内容）。</summary>
    public bool IsRefreshing => Load.IsLoading && Load.HasLoaded;

    /// <summary>首次加载就失败、一条帖子都没有：显示错误 + 重试，不要空白页。</summary>
    public bool ShowError => Load.HasError && Posts.Count == 0;

    [RelayCommand]
    private void SelectFlair(FlairChip chip)
    {
        foreach (var f in Flairs) f.IsSelected = f == chip;
        _ = LoadPostsAsync(chip == Flairs[0] ? null : chip.Text);
    }

    // ── 帖子排序：GET communities/{name}/posts?sort=hot|new|top&t=（t 只随 top）；按社区记在 settings.json ──
    public static IReadOnlyList<(string Key, string Icon, string Text)> SortOptions { get; } =
    [
        ("hot", "Ph.Fire", "热门"),
        ("new", "Ph.ClockClockwise", "最新"),
        ("top", "Ph.Trophy", "最佳"),
        ("rising", "Ph.TrendUp", "上升"),   // 服务端暂无 rising
    ];
    public static IReadOnlyList<(string Key, string Text)> TimeOptions { get; } =
        [("hour", "此时"), ("day", "今天"), ("week", "本周"), ("month", "本月"), ("year", "今年"), ("all", "全部")];

    private string _sort = "hot";
    private string? _time;

    public string SortIcon => SortOptions.First(o => o.Key == _sort).Icon;
    public string SortLabel => SortOptions.First(o => o.Key == _sort).Text + "帖子"
        + (_sort == "top" ? " · " + TimeOptions.First(t => t.Key == (_time ?? "day")).Text : "");

    [RelayCommand]
    private void OpenSort() => _app.Sheets.Show(new Post.CommentSortSheetViewModel(_app.Sheets, "帖子排序依据", SortOptions,
        _sort, _time ?? "day", new HashSet<string> { "top" }, TimeOptions, ApplySort));

    private void ApplySort(string sort, string? time)
    {
        if (sort == "rising") { _app.Toast(Services.Data.Http.HttpCompat.PendingMessage); return; }
        if (sort == _sort && time == _time) return;
        (_sort, _time) = (sort, sort == "top" ? time ?? "day" : null);
        UserSettings.Current.SetCommunitySort(_info.Name, _sort, _time);
        OnPropertyChanged(nameof(SortIcon));
        OnPropertyChanged(nameof(SortLabel));
        if (!_info.IsNew) _ = LoadPostsAsync(_flair);
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();
    [RelayCommand] private void OpenSearch() => _app.Nav.Push(new SearchViewModel(_app, community: _info.Name) { MorphEntry = true }, null);
}
