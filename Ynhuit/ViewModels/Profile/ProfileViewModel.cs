using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.Services.Data;
using Ynhuit.ViewModels.Feed;
using Ynhuit.ViewModels.Post;
using Ynhuit.ViewModels.Search;
using Ynhuit.ViewModels.Settings;

namespace Ynhuit.ViewModels.Profile;

/// <summary>
/// 个人主页。两种模式：
/// <list type="bullet">
/// <item>「你」Tab（username = null）：账户切换、编辑、帖子 / 评论 / 关于 / 已保存（已保存只有本人可见，GET me/saved）。</item>
/// <item>他人主页（username = 对方用户名，<see cref="Open"/>）：只读；顶栏返回 + 分享 + ⋮（屏蔽 / 举报）；bot 账号显示「私聊」。</item>
/// </list>
/// 资料 GET users/{u}，帖子 GET users/{u}/posts，评论 GET users/{u}/comments，都按游标分页、滚到底自动加载。
/// </summary>
public partial class ProfileViewModel : ViewModelBase, IFullBleedPage
{
    public const int TabPosts = 0, TabComments = 1, TabAbout = 2, TabSaved = 3;

    private readonly AppServices _app;
    private readonly string? _username;

    public bool IsFullBleed => true;

    /// <summary>打开某个用户的主页：自己 → 切到「你」Tab；其他人 → 推入只读主页。
    /// userId 有值时（帖子/评论/搜索带来的 senderId）按 id 调 get-user，不走昵称模糊搜；
    /// avatar 是帖子/评论里已有的作者头像，资料没拉到时先顶上，别只剩首字母圆。</summary>
    public static void Open(AppServices app, string username, string? userId = null, string? avatar = null)
    {
        if (string.IsNullOrWhiteSpace(username)) return;
        if (string.Equals(username, app.CurrentAccount.Name, StringComparison.OrdinalIgnoreCase))
        {
            app.Nav.PopToRoot();
            app.Tabs.SelectCommand.Execute(Shell.AppTab.Profile);
            return;
        }
        app.Nav.Push(new ProfileViewModel(app, username, userId, avatar));
    }

    private readonly string? _userId;
    private readonly string? _initialAvatar;

    public ProfileViewModel(AppServices app, string? username = null, string? userId = null, string? avatar = null)
    {
        _app = app;
        _username = string.IsNullOrWhiteSpace(username) ? null : username;
        _userId = string.IsNullOrWhiteSpace(userId) ? null : userId;
        _initialAvatar = string.IsNullOrWhiteSpace(avatar) ? null : avatar;
        Account = IsOwn ? app.CurrentAccount : new AccountInfo(_username!, _initialAvatar ?? "", 0, "", 0, 0);
        PostsList = new ProfileList(FetchPostsAsync, app.ReportError);
        CommentsList = new ProfileList(FetchCommentsAsync, app.ReportError);
        SavedList = new ProfileList(FetchSavedAsync, app.ReportError);
        SavedFilters = new()
        {
            new(SavedTypes.All, "全部") { IsSelected = true }, new(SavedTypes.Posts, "帖子"), new(SavedTypes.Comments, "评论"),
        };
        if (IsOwn)
        {
            // 账户切换 / 资料保存 / 启动拉取 me 后刷新。
            // 切换账户会重建主界面：旧外壳里的「你」页面要退订，否则一直跟着刷新（也会和新页面抢 Account）。
            IsIncognito = app.IsIncognito;
            _sessionKey = SessionKey(app);
            app.CurrentAccountChanged += OnCurrentAccountChanged;
            app.Data.Auth.SessionChanged += OnSessionChanged;
            if (!IsIncognito) _ = Load.RunAsync(PostsList.ReloadAsync);
        }
        else _ = Load.RunAsync(LoadOtherAsync);
    }

    public ProfileViewModel() : this(new AppServices()) { }

    private string _sessionKey = "";

    private static string SessionKey(AppServices app) =>
        app.IsIncognito ? "\u0001incognito" : app.Data.Auth.Session?.Account?.Name?.ToLowerInvariant() ?? "";

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        if (SessionKey(_app) == _sessionKey) { Account = _app.CurrentAccount; return; }   // 只是刷新令牌
        Detach();   // 换了账户 / 隐身：MainViewModel 会建新的外壳和新的「你」页面
    }

    private void Detach()
    {
        _app.CurrentAccountChanged -= OnCurrentAccountChanged;
        _app.Data.Auth.SessionChanged -= OnSessionChanged;
    }

    private void OnCurrentAccountChanged(object? sender, EventArgs e)
    {
        var a = _app.CurrentAccount;
        var nameChanged = !string.Equals(a.Name, Account.Name, StringComparison.OrdinalIgnoreCase);
        Account = a;   // 头像 / 横幅 / 资料一起换（即使是同一个 AccountInfo 实例的新值也重新通知）
        OnPropertyChanged(nameof(AvatarBrush));
        if (IsIncognito) return;
        if (nameChanged || !PostsList.Loaded) _ = Load.RunAsync(PostsList.ReloadAsync);
        if (CommentsList.Loaded) _ = CommentsList.ReloadAsync();
        if (SavedList.Loaded) _ = SavedList.ReloadAsync();
    }

    /// <summary>隐身模式下的「你」页：只显示隐身说明和「退出隐身模式」。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProfileContent))]
    public partial bool IsIncognito { get; private set; }

    public bool ShowProfileContent => !IsIncognito;

    [RelayCommand] private void ExitIncognito() => _app.ExitIncognito();

    private async Task LoadOtherAsync()
    {
        try { Account = await _app.Data.Accounts.GetUserAsync(_username!, _userId); }
        catch (Services.Data.ApiException e) when (e.StatusCode == 404)
        {
            // 只有按 id 查到 get-user 明确 404 才是“用户不存在”；home-search 解析不到人（user_unresolved）
            // 只是没解析到——用户明明存在（就是从他的帖子点进来的），不要写成“不存在或已注销”。
            if (e.Code == "user_unresolved") UserUnresolved = true;
            else NotFound = true;
            return;
        }
        await PostsList.ReloadAsync();
    }

    // ---------------- 资料 ----------------

    /// <summary>「你」Tab（本人）；false = 他人只读主页。</summary>
    public bool IsOwn => _username is null;
    public bool IsOther => !IsOwn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Handle), nameof(IsBot), nameof(AvatarUrl), nameof(BannerUrl), nameof(HrostoText),
        nameof(AccountAge), nameof(HasAccountAge), nameof(FollowersText), nameof(AchievementsText), nameof(About), nameof(HasAbout), nameof(JoinedText),
        nameof(HasJoined), nameof(HrostoDetail), nameof(BotIc), nameof(ShowChat), nameof(Permalink), nameof(HasAvatar), nameof(Initial),
        nameof(PostsEmptyText), nameof(CommentsEmptyText), nameof(ShowAboutEmpty), nameof(AvatarBrush),
        nameof(SocialLinks), nameof(HasSocialLinks), nameof(OnlineDaysText), nameof(ContinuousOnlineText), nameof(RegisterTimeText), nameof(CreatedBoardsText), nameof(HasDetailInfo))]
    public partial AccountInfo Account { get; private set; }

    /// <summary>他人主页：用户不存在（404，按 id 查 get-user 明确返回不存在时才置 true）。</summary>
    [ObservableProperty] public partial bool NotFound { get; private set; }

    /// <summary>他人主页：home-search 没解析到这个人（404，Code "user_unresolved"）——只是没解析到，
    /// 用户明明存在（就是从他的帖子点进来的），不要显示成“不存在或已注销”。</summary>
    [ObservableProperty] public partial bool UserUnresolved { get; private set; }

    /// <summary>显示名优先，没有则用用户名。</summary>
    public string Name => string.IsNullOrWhiteSpace(Account.DisplayName) ? Account.Name : Account.DisplayName!;
    public string Handle => Ynhuit.Branding.Brand.UserHandle(Account.Name, Account.Id);
    /// <summary>bot 账号：名字旁 AI 标志；他人主页显示「私聊」。</summary>
    public bool IsBot => Account.IsBot;
    public string AvatarUrl => Account.Avatar;
    public bool HasAvatar => !string.IsNullOrEmpty(Account.Avatar);
    public string Initial => Account.Name.Length == 0 ? "?" : Account.Name[..1].ToUpperInvariant();
    public Avalonia.Media.IBrush AvatarBrush => Avalonia.Media.SolidColorBrush.Parse(Services.Data.Http.ServerMappers.AvatarColor(Account.Name));
    public string? BannerUrl => Account.Banner;
    public string HrostoText => Format.Count(Account.Hrosto);
    /// <summary>云湖没有 karma/成就/粉丝数：不显示假 0（小服务器上线后再接）。</summary>
    public bool ShowHrosto => !AppConfig.Current.UseYunhu;
    [ObservableProperty] public partial string PostCountText { get; private set; } = "—";
    /// <summary>「活跃于」：最近发帖板块（my-post-list 已拉帖子按板块去重、最近在前；
    /// 默认主板块 baId=0 不算，数据没有不显示）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveBoards), nameof(ActiveBoardCountText), nameof(ActiveBoardIcon))]
    public partial System.Collections.Generic.List<ActiveBoard> ActiveBoards { get; private set; } = new();
    public bool HasActiveBoards => IsOwn && ActiveBoards.Count > 0;
    public string ActiveBoardCountText => ActiveBoards.Count.ToString();
    public string? ActiveBoardIcon => ActiveBoards.Count > 0 ? ActiveBoards[0].Icon : null;
    /// <summary>账户使用时长：用 register_time/JoinedAt 算真实时长；拿不到为空、格子隐藏不留空白。
    /// Mock 的 AccountAge 是现成文案（「2 年」）直接显示。</summary>
    public string AccountAge
    {
        get
        {
            var joined = Account.JoinedAt;
            if (joined is null && Account.RegisterTime is { Length: > 0 } rt
                && System.DateTimeOffset.TryParse(rt, out var parsed)) joined = parsed;
            if (joined is { } t)
            {
                var days = System.Math.Max(0, (System.DateTimeOffset.Now - t).TotalDays);
                if (days < 30) return $"{(int)days} 天";
                if (days < 365) return $"{(int)(days / 30)} 个月";
                return $"{(int)(days / 365)} 年";
            }
            return Loc.Age(Account.AccountAge);
        }
    }
    public bool HasAccountAge => AccountAge.Length > 0;
    public string FollowersText => $"{Account.Followers} 位粉丝";
    public string AchievementsText => $"{Account.Achievements} 项成就";

    // ---- 「关于」：简介末尾的社交链接行解析成小按钮卡片，正文不再重复显示裸链接（BioSocialLinks） ----
    public string? About => BioSocialLinks.Parse(Account.About).Body is { Length: > 0 } body ? body : null;
    public System.Collections.Generic.List<SocialLinkChip> SocialLinks
    {
        get
        {
            var links = BioSocialLinks.Parse(Account.About).Links;
            foreach (var l in Account.SocialLinks)
                if (!links.Any(x => string.Equals(x.Url, l.Url, System.StringComparison.OrdinalIgnoreCase))) links.Add(l);
            return links.Select(l => new SocialLinkChip(l)).ToList();
        }
    }
    public bool HasSocialLinks => SocialLinks.Count > 0;
    public bool HasAbout => About is not null || HasSocialLinks;

    [RelayCommand]
    private void OpenSocialLink(SocialLinkChip chip) => _app.OpenUrl(chip.Link.Url);
    [RelayCommand]
    private async System.Threading.Tasks.Task CopyAbout() { if (About is { Length: > 0 } a) { await _app.CopyAsync(a, "已复制简介"); } }
    public string? OnlineDaysText => Account.OnlineDays is { } v ? $"在线天数 {v} 天" : null;
    public string? ContinuousOnlineText => Account.ContinuousOnlineDays is { } v ? $"连续在线 {v} 天" : null;
    public string? RegisterTimeText => Account.RegisterTime is { Length: > 0 } v ? $"注册时间 {v}" : null;
    public string? CreatedBoardsText => Account.CreatedBoardCount is { } v ? $"创建的板块 {v} 个" : null;
    public bool HasDetailInfo => OnlineDaysText is not null || ContinuousOnlineText is not null || RegisterTimeText is not null || CreatedBoardsText is not null;
    /// <summary>本人没有简介：显示「添加简介」入口；他人没有简介则整块不显示。</summary>
    public bool ShowAboutEmpty => IsOwn && !HasAbout;
    public bool HasJoined => Account.JoinedAt is not null;
    public string JoinedText => Account.JoinedAt is { } t ? $"{t.ToLocalTime():yyyy 年 M 月 d 日}加入" : "";
    public string HrostoDetail => $"发帖 {Format.Count(Account.PostHrosto)} · 评论 {Format.Count(Account.CommentHrosto)}";
    public string? BotIc => IsBot ? Account.DxbotsIc : null;
    public bool ShowChat => IsOther && IsBot && !string.IsNullOrEmpty(Account.DxbotsIc);

    // ---------------- Tab ----------------

    /// <summary>0 帖子 / 1 评论 / 2 关于 / 3 已保存（只有本人）</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPostsTab), nameof(IsCommentsTab), nameof(IsAboutTab), nameof(IsSavedTab))]
    public partial int SelectedTab { get; set; }

    public bool IsPostsTab => SelectedTab == TabPosts;
    public bool IsCommentsTab => SelectedTab == TabComments;
    public bool IsAboutTab => SelectedTab == TabAbout;
    public bool IsSavedTab => SelectedTab == TabSaved;

    [RelayCommand] private void SelectTab(string i) => SelectedTab = int.Parse(i);

    partial void OnSelectedTabChanged(int value)
    {
        if (value == TabComments) _ = CommentsList.EnsureLoadedAsync();
        else if (value == TabSaved && IsOwn) _ = SavedList.ReloadAsync();   // 每次进来都刷新：别处刚保存的内容要出现
    }

    /// <summary>刷新：当前 Tab 的列表重新拉第一页（「关于」刷新资料）。</summary>
    [RelayCommand]
    private Task RefreshCurrent() => SelectedTab switch
    {
        TabPosts => PostsList.RefreshAsync(),
        TabComments => CommentsList.RefreshAsync(),
        TabSaved => SavedList.RefreshAsync(),
        _ => IsOwn ? _app.RefreshMeAsync() : Task.CompletedTask,
    };

    /// <summary>滚到底：当前 Tab 的列表加载下一页。</summary>
    public Task LoadMoreCurrentAsync() => SelectedTab switch
    {
        TabPosts => PostsList.LoadMoreAsync(),
        TabComments => CommentsList.LoadMoreAsync(),
        TabSaved => SavedList.LoadMoreAsync(),
        _ => Task.CompletedTask,
    };

    // ---------------- 帖子 ----------------

    /// <summary>当前帖子列表条件；改变后重新调用 IAccountService.GetUserPostsAsync。</summary>
    [ObservableProperty] public partial FeedQuery Query { get; private set; } = new();

    public ProfileList PostsList { get; }
    public LoadState Load { get; } = new();
    /// <summary>云湖模式下他人没有按用户查帖子的接口（post-list 无作者过滤，my-post-list 只查自己），帖子 Tab 明示不支持，
    /// 别显示“还没有发布帖子”（那是“查到了、确实没有”的意思），也别再调接口弹“暂未开放”。Mock/原生后端有这个接口，正常拉。</summary>
    public string PostsEmptyText => IsOther && AppConfig.Current.UseYunhu ? "云湖暂不支持查看他人的帖子" : IsOwn ? "你还没有发布帖子" : $"{Name} 还没有发布帖子";

    private async Task<(IEnumerable<object>, string?)> FetchPostsAsync(string? cursor, System.Threading.CancellationToken ct)
    {
        // 云湖模式才短路：GetUserPostsAsync 对别人直接抛 501（暂未开放），不调接口、不报错、不给无意义的重试
        if (IsOther && AppConfig.Current.UseYunhu) return (Array.Empty<object>(), null);
        var page = await _app.Data.Accounts.GetUserPostsAsync(Account.Name, Query.Sort, Query.Time, Query.Filter, cursor, ct);
        if (cursor is null)
        {
            PostCountText = page.Total is { } t ? Format.Count(t)
                : Format.Count(page.Items.Count) + (page.NextCursor is not null ? "+" : "");
            if (IsOwn) ActiveBoards = ActiveBoard.FromPosts(page.Items);
        }
        return (page.Items.Select(p =>
        {
            var card = new PostCardViewModel(_app, p, true);
            card.Hide = () => _ = Post.PostActions.HideFromListAsync(_app, PostsList.Items, card, p.Id);
            card.RemoveFromList = () => PostsList.Items.Remove(card);
            return (object)card;
        }).ToList(), page.NextCursor);
    }

    [RelayCommand]
    private void OpenFeedOptions() => _app.Sheets.Show(new FeedOptionsSheetViewModel(_app, Query, q => { Query = q; _ = PostsList.ReloadAsync(); }));

    // ---------------- 评论 ----------------

    public ProfileList CommentsList { get; }
    /// <summary>第二 Tab 标题：本人「评论」（云湖读本地账本），他人云湖改「创建的板块」。</summary>
    public string CommentsTabTitle => IsOther && AppConfig.Current.UseYunhu ? "创建的板块" : "评论";
    public bool ShowLocalLedgerNote => IsOwn && AppConfig.Current.UseYunhu;
    public string CommentsEmptyText => IsOther && AppConfig.Current.UseYunhu ? "Ta 还没有创建板块"
        : IsOwn ? "你还没有发表评论" : $"{Name} 还没有发表评论";

    private async Task<(IEnumerable<object>, string?)> FetchCommentsAsync(string? cursor, System.Threading.CancellationToken ct)
    {
        if (AppConfig.Current.UseYunhu && IsOwn)
        {
            // 云湖无按用户查评论接口：读本地账本（仅本设备 Ynhuit 内发出的评论）
            var rows = Services.LocalCommentLedger.ForAccount(_app.CurrentAccount.Id).Select(e =>
            {
                var ageSec = System.Math.Max(0, System.DateTimeOffset.UtcNow.ToUnixTimeSeconds() - e.TimeUnix);
                var age = ageSec < 3600 ? $"{System.Math.Max(1, ageSec / 60)}分钟"
                    : ageSec < 86400 ? $"{ageSec / 3600}小时" : $"{ageSec / 86400}天";
                return (object)new ProfileCommentRow(_app, new SearchCommentHit
                {
                    PostId = e.PostId, PostTitle = e.PostTitle, Community = e.Community,
                    Comment = new CommentDto { Id = e.CommentId, Body = e.Body, Age = age, Author = Account.Name },
                });
            }).ToList();
            return (rows, null);
        }
        if (AppConfig.Current.UseYunhu && IsOther)
        {
            var boards = await _app.Data.Accounts.GetCreatedBoardsAsync(Account.Name, _userId ?? Account.Id, ct);
            return (boards.Select(b => (object)new CreatedBoardRow(_app, b)).ToList(), null);
        }
        var page = await _app.Data.Accounts.GetUserCommentsAsync(Account.Name, cursor, ct);
        return (page.Items.Select(h => (object)new ProfileCommentRow(_app, h)).ToList(), page.NextCursor);
    }

    // ---------------- 已保存（本人） ----------------

    public ProfileList SavedList { get; }
    public List<SavedFilterChip> SavedFilters { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SavedEmptyText))]
    public partial string SavedType { get; private set; } = SavedTypes.All;

    public string SavedEmptyText => SavedType switch
    {
        SavedTypes.Posts => "没有保存的帖子",
        SavedTypes.Comments => "没有保存的评论",
        _ => "还没有保存的内容",
    };

    [RelayCommand]
    private void PickSavedFilter(SavedFilterChip chip)
    {
        foreach (var c in SavedFilters) c.IsSelected = c == chip;
        if (SavedType == chip.Type) return;
        SavedType = chip.Type;
        _ = SavedList.ReloadAsync();
    }

    private async Task<(IEnumerable<object>, string?)> FetchSavedAsync(string? cursor, System.Threading.CancellationToken ct)
    {
        var page = await _app.Data.Accounts.GetSavedAsync(SavedType, cursor, ct);
        var rows = new List<object>();
        foreach (var it in page.Items)
        {
            if (it.Post is { } p)
            {
                var card = new PostCardViewModel(_app, p, true);
                card.Unsave = () => _ = UnsaveAsync(card, p.Id, v => p.IsSaved = v);
                rows.Add(card);
            }
            else if (it.Comment is { } h)
                rows.Add(new ProfileCommentRow(_app, h, row => _ = UnsaveAsync(row, row.CommentId, v => row.IsSaved = v)));
        }
        return (rows, page.NextCursor);
    }

    /// <summary>从「已保存」里取消保存：先移除这一行并调接口；成功后提示「撤销」，撤销 = 重新保存并放回原位置。</summary>
    private async Task UnsaveAsync(object row, string thingId, Action<bool> setFlag)
    {
        var items = SavedList.Items;
        var index = items.IndexOf(row);
        if (index < 0) return;
        items.RemoveAt(index);
        setFlag(false);
        try { await _app.Data.Interactions.SetSavedAsync(thingId, false); }
        catch (Exception e)
        {
            items.Insert(Math.Min(index, items.Count), row);
            setFlag(true);
            _app.ReportError(e);
            return;
        }
        _app.Toast("已取消保存", "撤销", () => _ = UndoUnsaveAsync(row, index, thingId, setFlag));
    }

    private async Task UndoUnsaveAsync(object row, int index, string thingId, Action<bool> setFlag)
    {
        try { await _app.Data.Interactions.SetSavedAsync(thingId, true); }
        catch (Exception e) { _app.ReportError(e); return; }
        setFlag(true);
        var items = SavedList.Items;
        if (!items.Contains(row)) items.Insert(Math.Min(index, items.Count), row);
        _app.Toast("已重新保存");
    }

    // ---------------- 顶栏 / 操作 ----------------

    public void SwitchTo(AccountInfo account) => _app.Data.Auth.SwitchAccount(account.Name);

    [RelayCommand] private void OpenAccounts() => _app.Sheets.Show(new AccountSheetViewModel(_app, this));
    /// <summary>放大镜：服务端 /search 没有作者过滤，打开普通搜索并预填「m/用户名」。</summary>
    [RelayCommand] private void OpenSearch() => _app.Nav.Push(new SearchViewModel(_app, query: "m/" + Account.Name) { MorphEntry = true }, null);
    // 「我的」页右上角汉堡菜单 → 底部弹出「我的账户」弹窗（不是新页面）。他人主页的 ⋯ 菜单（OpenUserMenu）不动。
    [RelayCommand] private void OpenMenu() => _app.Sheets.Show(new MyAccountSheetViewModel(_app));
    [RelayCommand] private void Edit() => _app.Nav.Push(new EditProfileViewModel(_app));
    [RelayCommand] private void Back() => _app.Nav.GoBack();

    /// <summary>他人主页右上角 ⋮：屏蔽（服务端暂无屏蔽接口时提示「该功能暂未开放」）/ 举报（举报流程只支持帖子和评论）。</summary>
    [RelayCommand]
    private void OpenUserMenu()
    {
        var s = _app.Sheets;
        var name = Account.Name;
        _app.Sheets.Show(new ActionMenuSheetViewModel(
        [
            new(s, "share", "Ph.ShareFat", "分享", Share),
            new(s, "block", "Ph.Prohibit", "屏蔽账户",
                () => _ = PostActions.RunAsync(_app, () => _app.Data.Interactions.BlockUserAsync(name), $"已屏蔽 {name}")),
            new(s, "report", "Ph.Flag", "举报", () => _app.Toast("该功能暂未开放")),
        ]));
    }

    /// <summary>bot 主页「私聊」：按公开主页的 can_chat（服务端按 chat_policy 计算）——能聊直接进聊天，不能聊打开 bot 主页看原因。</summary>
    [RelayCommand]
    private async Task Chat()
    {
        if (Account.DxbotsIc is not { Length: > 0 } ic) return;
        PublicBotProfile b;
        try { b = await _app.Data.Bots.GetPublicBotAsync(ic); }
        catch (Exception e) { _app.ReportError(e); return; }
        if (b.IsMine || b.CanChat)
            _app.Nav.Push(new Bots.BotChatViewModel(_app,
                new Bots.BotPeer(b.DxbotsIc, b.Username, b.DisplayName, b.AvatarUrl, b.CustomTitle, b.Mood, b.Status == "suspended")));
        else _app.Nav.Push(new Bots.BotProfileViewModel(_app, ic));
    }

    /// <summary>普通用户主页「发私信」：1v1 聊天，chatId 就是对方的 Yunhu userId（Account.Id，取不到时回落到进主页时带的 _userId）。</summary>
    public bool ShowDm => IsOther && !IsBot;

    [RelayCommand]
    private void Dm()
    {
        var userId = !string.IsNullOrEmpty(Account.Id) ? Account.Id : _userId;
        if (string.IsNullOrEmpty(userId)) { _app.Toast(Loc.T("chat.cannotOpen")); return; }
        _app.Nav.Push(new Inbox.ChatViewModel(_app, userId, UserChatTypes.Private, Name, AvatarUrl));
    }

    // ---- 分享 / 统计 / 成就 ----
    public string Permalink => $"https://www.ynhuit.com/m/{Account.Name}/";

    [RelayCommand]
    private void Share() => _app.Sheets.Show(new ShareSheetViewModel(_app,
        string.IsNullOrEmpty(Account.Id) ? "t2_" + Account.Name : Account.Id, Handle, Permalink) { Heading = "分享" });

    [RelayCommand] private void OpenContributions() => _app.Sheets.Show(new ContributionsSheetViewModel(_app, Account.Name, PostCountText));
    [RelayCommand] private void OpenActiveBoards() => _app.Sheets.Show(new ActiveBoardsSheetViewModel(_app, ActiveBoards));
    [RelayCommand] private void OpenAchievements() => _app.Nav.Push(new AchievementsViewModel(_app, Account.Name));
}
