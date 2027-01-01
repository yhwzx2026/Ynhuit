using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.Services.Data.Http;
using Ynhuit.ViewModels.Community;
using Ynhuit.ViewModels.Feed;
using Ynhuit.ViewModels.Post;
using Ynhuit.ViewModels.Settings;

namespace Ynhuit.ViewModels.Search;

/// <summary>结果页分页：询问 / 帖子 / 社区 / 媒体 / 评论（服务端 type；询问是 CX AI 总结，不走云湖搜索）。</summary>
public partial class SearchTab(string type, string title) : ObservableObject
{
    public string Type { get; } = type;
    public string Title { get; } = title;
    [ObservableProperty] public partial bool IsSelected { get; set; }

    /// <summary>是不是“询问”tab：标题前挂 ✨，生成中 ✨ 换成转圈（见 ShowAskIcon / ShowAskSpinner）。</summary>
    public bool IsAsk => Type == SearchTypes.Ask;

    /// <summary>“询问”tab 的 AI 总结正在生成（VM 在总结开始 / 结束时改它）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAskIcon), nameof(ShowAskSpinner))]
    public partial bool IsGenerating { get; set; }

    /// <summary>✨：只在“询问”tab、且总结没在生成时显示（生成停了才显示回 ✨）。</summary>
    public bool ShowAskIcon => IsAsk && !IsGenerating;
    /// <summary>转圈：只在“询问”tab、总结生成中时显示（代替 ✨）。</summary>
    public bool ShowAskSpinner => IsAsk && IsGenerating;
}

/// <summary>社区结果一行：图标、v/名称、成员数、简介、加入按钮（CommunityViewModel.SetSubscribedAsync）。</summary>
public partial class SearchCommunityResultRow : ObservableObject
{
    private readonly AppServices _app;

    public SearchCommunityResultRow(AppServices app, CommunityInfo info)
    {
        _app = app;
        Info = info;
        IconBrush = SolidColorBrush.Parse(info.IconColor);
        var bus = CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default;
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<SearchCommunityResultRow, Ynhuit.ViewModels.Post.CommunityFollowChangedMessage>(bus, this, (r, m) =>
        {
            if (!string.Equals(m.Community, r.Info.Name, System.StringComparison.OrdinalIgnoreCase)) return;
            r.Info.IsSubscribed = m.Subscribed;
            r.OnPropertyChanged(nameof(IsSubscribed));
            r.OnPropertyChanged(nameof(JoinText));
        });
    }

    public CommunityInfo Info { get; }
    public string Title => "v/" + Info.Name;
    public string? IconUrl => Info.Icon;
    public bool HasIcon => !string.IsNullOrEmpty(Info.Icon);
    public string Initial => Info.Name.Length == 0 ? "?" : Info.Name[..1].ToUpperInvariant();
    public IBrush IconBrush { get; }
    public string Members => Info.StatsLine ?? "";
    public string Description => Info.Description;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Info.Description);
    public bool IsSubscribed => Info.IsSubscribed;
    public string JoinText => Info.IsSubscribed ? "已加入" : "加入";

    [RelayCommand]
    private Task ToggleJoin() => CommunityViewModel.SetSubscribedAsync(_app, Info, !Info.IsSubscribed, () =>
    {
        OnPropertyChanged(nameof(IsSubscribed));
        OnPropertyChanged(nameof(JoinText));
    });

    [RelayCommand] private void Open() => CommunityViewModel.Open(_app, Info.Name, Info);
}

/// <summary>评论结果一行：所在帖子标题、v/社区、作者、片段、分数 → 帖子详情并滚到这条评论（PostDetailViewModel 的 target 支持）。</summary>
public partial class SearchCommentRow(AppServices app, SearchCommentHit hit) : ObservableObject
{
    public SearchCommentHit Hit { get; } = hit;
    public string PostTitle => Hit.PostTitle;
    public string CommunityText => "v/" + Hit.Community;
    public string Author => Hit.Comment.Author;
    public string AuthorHandle => Hit.Comment.Author;
    public bool AuthorIsBot => Hit.Comment.AuthorIsBot;
    public string Age => Loc.Age(Hit.Comment.Age);
    public string Snippet => Hit.Comment.Body;
    public string VotesText => Format.Count(Hit.Comment.Score) + " 赞";

    [RelayCommand]
    private async Task Open()
    {
        if (Hit.PostId.Length == 0) return;
        PostDto post;
        try { post = await app.Data.Feed.GetPostAsync(Hit.PostId); }
        catch (Exception e) { app.ReportError(e); return; }
        app.Nav.Push(new PostDetailViewModel(app, post, Hit.Comment.Id));
    }
}

/// <summary>用户结果一行：头像、m/用户名、显示名、Hrosto；bot 打开公开 bot 主页，其他人打开用户主页（自己切到「你」Tab）。</summary>
public partial class SearchUserRow(AppServices app, AccountInfo user) : ObservableObject
{
    public AccountInfo User { get; } = user;
    public string Handle => User.Name;
    public string? AvatarUrl => string.IsNullOrEmpty(User.Avatar) ? null : User.Avatar;
    public bool HasAvatar => AvatarUrl is not null;
    public string Initial => User.Name.Length == 0 ? "?" : User.Name[..1].ToUpperInvariant();
    public IBrush AvatarBrush { get; } = SolidColorBrush.Parse(Services.Data.Http.ServerMappers.AvatarColor(user.Name));
    public bool IsBot => User.IsBot;
    public string Subtitle => string.Join(" · ", new[] { User.DisplayName, $"{Format.Count(User.Hrosto)} Hrosto" }.Where(s => !string.IsNullOrEmpty(s)));

    [RelayCommand]
    private void Open()
    {
        if (User.IsBot && User.DxbotsIc is { Length: > 0 } ic) app.Nav.Push(new Bots.BotProfileViewModel(app, ic));
        else Profile.ProfileViewModel.Open(app, User.Name, User.Id, AvatarUrl);
    }
}

/// <summary>搜索结果里的帖子卡（搜索页样式的紧凑卡）：标题、分区名 + 时间、赞同数 · 评论数，
/// 右侧缩略图（有图才显示）；点进去是帖子详情（视频帖进视频页）。帖子 / 媒体两个 tab 共用。</summary>
public partial class SearchPostRow(AppServices app, PostDto post) : ObservableObject
{
    public PostDto Post { get; } = post;
    public string Title => Post.Title;
    public string CommunityText => !Post.HasKnownBoard ? Post.Author : "v/" + Post.Subynhuit;
    public string Age => Loc.Age(Post.Age);
    public string VotesText => Format.Count(Post.Score) + " 赞同";
    public string CommentsText => Format.Count(Post.CommentCount) + " 条评论";
    public string? ThumbUrl => Post.Image;
    public bool HasThumb => !string.IsNullOrEmpty(ThumbUrl);

    [RelayCommand]
    private void Open()
    {
        if (Post.IsVideo) app.Nav.Push(new Video.VideoPostViewModel(app, Post));
        else app.Nav.Push(new PostDetailViewModel(app, Post, null));
    }
}

/// <summary>
/// 搜索结果页（搜索页布局：返回 + 可编辑搜索框（带清除 X）→ 类型 tab（询问 / 帖子 / 社区 / 媒体 / 评论）
/// → 排序 / 时间筛选行 → 结果列表；帖子卡是右侧带缩略图的紧凑卡）。
/// 云湖搜索（ISearchService.SearchAsync = GET /v1/search）只管帖子 / 社区 / 评论；
/// 媒体 tab 是帖子搜索的客户端过滤（带图 / 视频才留）；询问 tab 是 CX 的 AI 总结，不走云湖搜索。
/// 在社区内搜索时显示「v/xxx ×」范围标签（只对帖子 / 评论 / 媒体有效，此时隐藏社区分页）。
/// 排序（相关 / 热门 / 最新）和时间（全部 / 今天 / 本周 / 本月 / 今年）走通用单选底部弹窗，只对帖子 / 评论 / 媒体显示。
/// 滚到底自动加载下一页。
public partial class SearchResultsViewModel : ViewModelBase
{
    private static readonly (string Text, string Value)[] Sorts =
        { ("相关", SearchSorts.Relevance), ("热门", SearchSorts.Top), ("最新", SearchSorts.New) };
    private static readonly (string Text, string? Value)[] Times =
        { ("全部", null), ("今天", "day"), ("本周", "week"), ("本月", "month"), ("今年", "year") };

    private readonly AppServices _app;
    private readonly CxSearchService _cx;
    private CancellationTokenSource? _cts;
    private string? _cursor;
    private int _generation;

    /// <summary>CX 结果（按查询归属：SubmittedQuery 变了就作废）；帖子 / 社区 / 媒体 tab 各并一次，去重。</summary>
    private CxSearchResult? _cxResult;
    private readonly HashSet<string> _cxMerged = new();

    /// <summary>本轮 CX 结果调用的完成信号：询问 tab 兜底总结要等结果到了才能本地拼，
    /// 不能和结果调用赛跑（总结先失败、结果还没到时拼不出东西）。每轮 SearchAsync 换一个新的。</summary>
    private TaskCompletionSource _cxDone = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>“询问”tab 对象（IsGenerating 由 VM 在总结开始 / 结束时改，驱动 tab 上的 ✨/转圈）。</summary>
    private readonly SearchTab _askTab;

    public SearchResultsViewModel(AppServices app, string query, string? community = null, string type = SearchTypes.Posts,
        bool deepSearch = false, CxSearchService? cxService = null)
    {
        _app = app;
        _cx = cxService ?? new CxSearchService();
        Query = query;
        SubmittedQuery = query.Trim();
        Community = string.IsNullOrWhiteSpace(community) ? null : community;
        IsDeepSearch = deepSearch;
        _askTab = new SearchTab(SearchTypes.Ask, "询问");
        AllTabs = new()
        {
            _askTab, new(SearchTypes.Posts, "帖子"), new(SearchTypes.Communities, "社区"),
            new(SearchTypes.Media, "媒体"), new(SearchTypes.Comments, "评论"),
        };
        // 默认先落帖子 tab（哪怕深度搜索开着）：用户自己切到“询问”tab 才看 AI 总结。
        Type = deepSearch ? SearchTypes.Posts
            : Community is not null && !SearchTypes.SupportsScope(type) ? SearchTypes.Posts : type;
        SyncTabs();
        _ = SearchAsync();
    }

    public SearchResultsViewModel() : this(new AppServices(), "Civilization") { }

    /// <summary>深度搜索（✨询问）开着：结果页额外并进 CX 搜索结果，出现“询问”tab。</summary>
    public bool IsDeepSearch { get; }

    // ---------------- 查询 ----------------

    /// <summary>输入框里的文字（可编辑，提交后才生效）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    [NotifyPropertyChangedFor(nameof(HasQuery))]
    public partial string Query { get; set; }

    /// <summary>输入框非空（顶栏搜索框的清除 X 显示条件）。</summary>
    public bool HasQuery => !string.IsNullOrWhiteSpace(Query);

    /// <summary>当前结果对应的查询（空状态文案用）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    public partial string SubmittedQuery { get; private set; }

    /// <summary>社区范围（null = 全站）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScope), nameof(ScopeText), nameof(Placeholder))]
    public partial string? Community { get; private set; }

    public bool HasScope => Community is not null;
    public string ScopeText => "v/" + Community;
    public string Placeholder => HasScope ? $"在 v/{Community} 中搜索" : "搜索 Ynhuit";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSortChips), nameof(IsAskTab), nameof(IsResultsTab),
        nameof(ShowLoader), nameof(IsEmpty), nameof(ShowAskSkeleton), nameof(ShowAskSummary), nameof(ShowAskFailed))]
    public partial string Type { get; private set; }

    /// <summary>当前在“询问”tab（内容是 CX 的 AI 总结，不是结果列表）。</summary>
    public bool IsAskTab => Type == SearchTypes.Ask;
    /// <summary>当前在结果列表 tab（帖子 / 社区 / 媒体 / 评论）。</summary>
    public bool IsResultsTab => Type != SearchTypes.Ask;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortText), nameof(SortActive))]
    public partial string Sort { get; private set; } = SearchSorts.Relevance;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeText), nameof(TimeActive))]
    public partial string? Time { get; private set; }

    public string SortText => Sorts.First(s => s.Value == Sort).Text;
    public string TimeText => Time is null ? "时间" : Times.First(t => t.Value == Time).Text;
    public bool SortActive => Sort != SearchSorts.Relevance;
    public bool TimeActive => Time is not null;
    public bool ShowSortChips => SearchTypes.SupportsSortAndTime(Type);

    private List<SearchTab> AllTabs { get; }

    /// <summary>当前可用的分页：带社区范围时只有帖子 / 评论 / 媒体（服务端对其他 type 带 community 返回 400）；
    /// “询问”只在深度搜索开着时出现（不受范围限制，它是全局 AI 总结）。</summary>
    [ObservableProperty] public partial List<SearchTab> Tabs { get; private set; } = new();

    private void SyncTabs()
    {
        Tabs = AllTabs.Where(t => t.Type == SearchTypes.Ask ? IsDeepSearch
            : Community is null || SearchTypes.SupportsScope(t.Type)).ToList();
        foreach (var t in AllTabs) t.IsSelected = t.Type == Type;
    }

    // ---------------- 询问 tab（CX AI 总结） ----------------

    /// <summary>AI 总结文本（CX ai_summary=true 返回的 summary 字段，Markdown；null = 还没出 / 生成失败）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAskSummary), nameof(ShowAskSummary), nameof(ShowAskFailed))]
    public partial string? AskSummary { get; private set; }

    /// <summary>AI 总结正在生成（“询问”tab 里显示骨架条；tab 上的 ✨ 换成转圈）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAskSkeleton), nameof(ShowAskFailed))]
    public partial bool IsAskLoading { get; private set; }

    /// <summary>AI 总结这次没生成出来（CX 失败 / 被限流 / summary 为空；“询问”tab 里显示重试）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAskFailed))]
    public partial bool AskFailed { get; private set; }

    public bool HasAskSummary => !string.IsNullOrWhiteSpace(AskSummary);
    public bool ShowAskSkeleton => IsAskTab && IsAskLoading;
    public bool ShowAskSummary => IsAskTab && HasAskSummary;
    public bool ShowAskFailed => IsAskTab && AskFailed && !IsAskLoading;

    /// <summary>底部“提出后续问题”输入框里的文字。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendFollowUpCommand))]
    public partial string FollowUpText { get; set; } = "";

    /// <summary>总结开始 / 结束时一起改 VM 标志和 tab 上的 ✨/转圈。</summary>
    private void SetAskLoading(bool loading)
    {
        IsAskLoading = loading;
        _askTab.IsGenerating = loading;
    }

    // ---------------- 结果 ----------------

    /// <summary>PostCardViewModel / SearchCommunityResultRow / SearchCommentRow / SearchUserRow。</summary>
    public ObservableCollection<object> Results { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoader), nameof(IsEmpty), nameof(ShowLoadingMore))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasError))]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoadMore))]
    public partial bool HasMore { get; private set; }

    public bool HasError => Error is not null && Results.Count == 0;
    /// <summary>新查询 / 切换分页时（列表已清空）显示整页加载动画；“询问”tab 不用它（有自己的骨架条）。</summary>
    public bool ShowLoader => IsLoading && Results.Count == 0 && !IsAskTab;
    public bool ShowLoadingMore => IsLoading && Results.Count > 0;
    public bool ShowLoadMore => HasMore && !IsLoading;
    public bool IsEmpty => !IsLoading && Error is null && Results.Count == 0 && !IsAskTab;
    public string EmptyText => $"没有找到与 “{SubmittedQuery}” 相关的结果";

    private void NotifyResults()
    {
        OnPropertyChanged(nameof(ShowLoader));
        OnPropertyChanged(nameof(ShowLoadingMore));
        OnPropertyChanged(nameof(ShowLoadMore));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasError));
    }

    /// <summary>重新搜索（清空列表）。深度搜索开着时同时在后台跑两路 CX 调用（结果 + AI 总结），
    /// 互不拖住：云湖结果先出，CX 到了再并进来，总结到了再填进“询问”tab。</summary>
    private Task SearchAsync()
    {
        _cts?.Cancel();
        _cursor = null;
        HasMore = false;
        Results.Clear();
        _cxResult = null;
        _cxMerged.Clear();
        AskSummary = null;
        AskFailed = false;
        SetAskLoading(IsDeepSearch);
        _cxDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (IsDeepSearch)
        {
            var q = SubmittedQuery;
            _ = FetchCxAsync(q, _cxDone);
            _ = FetchAskAsync(q, _cxDone);
        }
        return FetchAsync(append: false);
    }

    /// <summary>滚到底 / 「加载更多」。</summary>
    public Task LoadMoreAsync() => HasMore && !IsLoading ? FetchAsync(append: true) : Task.CompletedTask;

    private async Task FetchAsync(bool append)
    {
        if (Type == SearchTypes.Ask) return;   // “询问”tab 不走云湖搜索：内容是 CX 的 AI 总结，后台已在跑
        var gen = ++_generation;
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        Error = null;
        NotifyResults();
        try
        {
            // 新一轮取数（非加载更多）：清空列表的同时清空“已并 CX”记账——CX 可能比云湖先到，
            // 先并进来的行会被这次清空一起清掉，尾部合并要重新并一次，否则 CX 结果就丢了。
            if (!append) { Results.Clear(); _cxMerged.Clear(); }
            if (Type == SearchTypes.Media)
            {
                // 媒体 tab：云湖搜索没有 media 类型，拿帖子搜索的结果在客户端过滤出带图 / 视频的；
                // 一页里可能没有媒体帖，最多再往后翻 3 页找，找不到就空状态。
                var tries = 0;
                do
                {
                    var mediaPage = await _app.Data.Search.SearchAsync(SubmittedQuery, SearchTypes.Posts, Sort, Time,
                        Community, append || tries > 0 ? _cursor : null, cts.Token);
                    if (gen != _generation) return;
                    var media = mediaPage.Posts.Where(HasMedia).ToList();
                    foreach (var p in media) Results.Add(new SearchPostRow(_app, p));
                    _cursor = mediaPage.NextCursor;
                    HasMore = mediaPage.HasMore;
                    tries++;
                    if (media.Count > 0) break;
                } while (HasMore && tries < 4);
            }
            else
            {
                var page = await _app.Data.Search.SearchAsync(SubmittedQuery, Type, Sort, Time,
                    SearchTypes.SupportsScope(Type) ? Community : null, append ? _cursor : null, cts.Token);
                if (gen != _generation) return;
                foreach (var row in Rows(page)) Results.Add(row);
                _cursor = page.NextCursor;
                HasMore = page.HasMore;
            }
            MergeCxIntoResults();
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (gen != _generation) return;
            if (append) _app.ReportError(e);
            else Error = e is Services.Data.ApiException a ? a.Message : "搜索失败，请稍后重试";
        }
        finally
        {
            if (gen == _generation) IsLoading = false;
            NotifyResults();
        }
    }

    private IEnumerable<object> Rows(SearchPage page) => page.Type switch
    {
        SearchTypes.Communities => page.Communities.Select(c => (object)new SearchCommunityResultRow(_app, c)),
        SearchTypes.Comments => page.Comments.Select(c => (object)new SearchCommentRow(_app, c)),
        _ => page.Posts.Select(p => (object)new SearchPostRow(_app, p)),
    };

    /// <summary>帖子带图 / 视频（媒体 tab 的过滤条件）。</summary>
    private static bool HasMedia(PostDto p) => p.IsVideo || !string.IsNullOrEmpty(p.Image) || (p.Gallery?.Count ?? 0) > 0;

    /// <summary>把已到的 CX 结果并进当前 tab（帖子 / 媒体按帖子去重，社区按名去重；每 tab 每查询只并一次）；
    /// 带社区范围时只留该社区的。CX 到了才并，失败 / 被限流就当没有，不报错。</summary>
    private void MergeCxIntoResults()
    {
        if (_cxResult is null || !IsDeepSearch) return;
        if ((Type == SearchTypes.Posts || Type == SearchTypes.Media) && _cxMerged.Add(Type))
        {
            var seen = Results.OfType<SearchPostRow>().Select(r => r.Post.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var p in _cxResult.Posts)
            {
                if (Community is not null && p.Subynhuit != Community) continue;
                if (Type == SearchTypes.Media && !HasMedia(p)) continue;
                if (seen.Add(p.Id)) Results.Add(new SearchPostRow(_app, p));
            }
        }
        else if (Type == SearchTypes.Communities && _cxMerged.Add(Type))
        {
            var seen = Results.OfType<SearchCommunityResultRow>().Select(r => r.Info.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var c in _cxResult.Communities)
            {
                if (Community is not null && c.Name != Community) continue;
                if (seen.Add(c.Name)) Results.Add(new SearchCommunityResultRow(_app, c));
            }
        }
    }

    /// <summary>CX 结果调用（ai_summary=false）：到了就存下来并进当前 tab；失败 / 被限流返回 null，
    /// 当作没有 CX 结果，云湖搜索照常显示。按查询归属，旧查询的回包直接丢弃。</summary>
    private async Task FetchCxAsync(string query, TaskCompletionSource done)
    {
        CxSearchResult? result;
        try { result = await _cx.SearchAsync(query); }
        catch { result = null; }
        if (query == SubmittedQuery)
        {
            // CX 结果作者 id 已脱敏、没法做载体作者校验：三类载体按识别符直接屏蔽
            // （深搜里藏掉成员伪造载体的代价可接受，云湖原搜索仍按作者校验精确隐藏）
            result?.Posts.RemoveAll(p =>
                BoardCarrierCodec.TryDecodeTitle(p.Title) is not null);
            _cxResult = result;
            MergeCxIntoResults();
        }
        done.TrySetResult();
    }

    /// <summary>CX 总结调用（ai_summary=true）：AI 生成慢，单独后台跑；到了填进“询问”tab。
    /// 2026-12-12 抓包实测服务端目前不返回 summary（认参数但不生成，见 CxSearchService 文件头），
    /// 所以拿不到服务端总结时等 CX 结果到了、用它在本地拼兜底总结卡（措辞明说 AI 不可用）；
    /// 两样都没有才显示失败+重试。按查询归属，旧查询的回包直接丢弃。</summary>
    private async Task FetchAskAsync(string query, TaskCompletionSource cxDone, bool refetchCxIfMissing = false)
    {
        string? summary;
        try { summary = await _cx.SummaryAsync(query); }
        catch { summary = null; }
        if (string.IsNullOrWhiteSpace(summary))
        {
            // 本地兜底：等本轮 CX 结果（最多 40 秒，结果调用本身超时 30 秒）；重试时结果不在就补拉一次。
            if (_cxResult is null && refetchCxIfMissing && query == SubmittedQuery)
                await FetchCxAsync(query, cxDone);
            else if (_cxResult is null)
                await Task.WhenAny(cxDone.Task, Task.Delay(TimeSpan.FromSeconds(40)));
            if (query == SubmittedQuery)
                summary = CxSearchService.BuildLocalSummary(query, _cxResult);
        }
        if (query != SubmittedQuery) return;
        SetAskLoading(false);
        if (!string.IsNullOrWhiteSpace(summary))
        {
            AskSummary = summary;
            AskFailed = false;
        }
        else AskFailed = true;
    }

    // ---------------- 命令 ----------------

    private bool CanSubmit() => !string.IsNullOrWhiteSpace(Query);

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private void Submit()
    {
        SubmittedQuery = Query.Trim();
        _ = SearchAsync();
    }

    /// <summary>顶栏搜索框的清除 X：清空输入（不提交）。</summary>
    [RelayCommand]
    private void ClearQuery() => Query = "";

    [RelayCommand]
    private void ClearScope()
    {
        Community = null;
        SyncTabs();
        _ = SearchAsync();
    }

    [RelayCommand]
    private void SelectTab(SearchTab tab)
    {
        if (tab.Type == Type) return;
        Type = tab.Type;
        SyncTabs();
        if (Type == SearchTypes.Ask) return;   // “询问”tab 不走云湖搜索：总结在后台跑，切过去直接看
        // 切 tab 只换云湖结果，不重跑 CX（CX 是按查询的，切 tab 不浪费调用额度）。
        _cts?.Cancel();
        _ = FetchAsync(append: false);
    }

    /// <summary>“提出后续问题”发送：CX 没有会话状态，每次都是新查——用新问题当查询重新跑一次深度搜索
    /// （云湖结果 + CX 结果 + AI 总结全刷新），还留在“询问”tab 上等新总结。</summary>
    private bool CanSendFollowUp() => !string.IsNullOrWhiteSpace(FollowUpText);

    [RelayCommand(CanExecute = nameof(CanSendFollowUp))]
    private void SendFollowUp()
    {
        var q = FollowUpText.Trim();
        if (q.Length == 0) return;
        FollowUpText = "";
        Query = q;
        SubmittedQuery = q;
        _ = SearchAsync();
    }

    /// <summary>AI 总结没生成出来时的重试：先再试一次服务端总结，拿不到再出本地兜底
    /// （CX 结果不在手边时补拉一次结果）。</summary>
    [RelayCommand]
    private void RetrySummary()
    {
        if (!IsDeepSearch) return;
        AskFailed = false;
        SetAskLoading(true);
        _cxDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = FetchAskAsync(SubmittedQuery, _cxDone, refetchCxIfMissing: true);
    }

    /// <summary>点 AI 总结里的帖子深链（yunhu://post-detail?id=...）：跳帖子详情（视频帖进视频页）；
    /// 不是帖子深链不处理（http(s) 链接 MarkdownView 直接走系统浏览器）。</summary>
    [RelayCommand]
    private async Task OpenSummaryLink(string? url)
    {
        if (PostDetailViewModel.TryGetYunhuAlleyId(url) is { } baId)
        {
            Ynhuit.ViewModels.Community.CommunityViewModel.OpenById(_app, baId);
            return;
        }
        var id = PostDetailViewModel.TryGetYunhuPostId(url);
        if (id is null) return;
        PostDto post;
        try { post = await _app.Data.Feed.GetPostAsync(id); }
        catch (Exception e) { _app.ReportError(e); return; }
        if (post.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, post));
        else _app.Nav.Push(new PostDetailViewModel(_app, post, null));
    }

    [RelayCommand]
    private void OpenSort() =>
        _app.Sheets.Show(new OptionSheetViewModel(_app.Sheets, "排序方式", Sorts.Select(s => new OptionItem(s.Text)), SortText, text =>
        {
            var v = Sorts.First(s => s.Text == text).Value;
            if (v == Sort) return;
            Sort = v;
            _ = SearchAsync();
        }));

    [RelayCommand]
    private void OpenTime() =>
        _app.Sheets.Show(new OptionSheetViewModel(_app.Sheets, "时间范围", Times.Select(t => new OptionItem(t.Text)),
            Times.First(t => t.Value == Time).Text, text =>
            {
                var v = Times.First(t => t.Text == text).Value;
                if (v == Time) return;
                Time = v;
                _ = SearchAsync();
            }));

    [RelayCommand] private Task LoadMore() => LoadMoreAsync();
    [RelayCommand] private Task Retry() => SearchAsync();
    [RelayCommand] private void Back() => _app.Nav.GoBack();
}
