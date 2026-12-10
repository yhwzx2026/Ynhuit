using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.ViewModels.Community;
using Duxiva.ViewModels.Feed;
using Duxiva.ViewModels.Post;
using Duxiva.ViewModels.Settings;

namespace Duxiva.ViewModels.Search;

/// <summary>结果页分页：帖子 / 社区 / 评论 / 用户（服务端 type）。</summary>
public partial class SearchTab(string type, string title) : ObservableObject
{
    public string Type { get; } = type;
    public string Title { get; } = title;
    [ObservableProperty] public partial bool IsSelected { get; set; }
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
    public string Handle => "m/" + User.Name;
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

/// <summary>
/// 搜索结果页（ISearchService.SearchAsync = GET /v1/search）。顶部可编辑搜索框（回车 / 搜索按钮重新提交）；
/// 在社区内搜索时显示「v/xxx ×」范围标签（只对帖子 / 评论有效，此时隐藏社区 / 用户分页）；
/// 排序（相关 / 热门 / 最新）和时间（全部 / 今天 / 本周 / 本月 / 今年）走通用单选底部弹窗，只对帖子 / 评论显示（服务端没有「评论最多」）。
/// 帖子结果复用 PostCardViewModel；滚到底自动加载下一页。
/// </summary>
public partial class SearchResultsViewModel : ViewModelBase
{
    private static readonly (string Text, string Value)[] Sorts =
        { ("相关", SearchSorts.Relevance), ("热门", SearchSorts.Top), ("最新", SearchSorts.New) };
    private static readonly (string Text, string? Value)[] Times =
        { ("全部", null), ("今天", "day"), ("本周", "week"), ("本月", "month"), ("今年", "year") };

    private readonly AppServices _app;
    private CancellationTokenSource? _cts;
    private string? _cursor;
    private int _generation;

    public SearchResultsViewModel(AppServices app, string query, string? community = null, string type = SearchTypes.Posts)
    {
        _app = app;
        Query = query;
        SubmittedQuery = query.Trim();
        Community = string.IsNullOrWhiteSpace(community) ? null : community;
        AllTabs = new()
        {
            new(SearchTypes.Posts, "帖子"), new(SearchTypes.Communities, "社区"),
            new(SearchTypes.Comments, "评论"), new(SearchTypes.Users, "用户"),
        };
        Type = Community is not null && !SearchTypes.SupportsScope(type) ? SearchTypes.Posts : type;
        SyncTabs();
        _ = SearchAsync();
    }

    public SearchResultsViewModel() : this(new AppServices(), "Civilization") { }

    // ---------------- 查询 ----------------

    /// <summary>输入框里的文字（可编辑，提交后才生效）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial string Query { get; set; }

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
    [NotifyPropertyChangedFor(nameof(ShowSortChips))]
    public partial string Type { get; private set; }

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

    /// <summary>当前可用的分页：带社区范围时只有帖子 / 评论（服务端对其他 type 带 community 返回 400）。</summary>
    [ObservableProperty] public partial List<SearchTab> Tabs { get; private set; } = new();

    private void SyncTabs()
    {
        Tabs = AllTabs.Where(t => Community is null || SearchTypes.SupportsScope(t.Type)).ToList();
        foreach (var t in AllTabs) t.IsSelected = t.Type == Type;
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
    /// <summary>新查询 / 切换分页时（列表已清空）显示整页加载动画。</summary>
    public bool ShowLoader => IsLoading && Results.Count == 0;
    public bool ShowLoadingMore => IsLoading && Results.Count > 0;
    public bool ShowLoadMore => HasMore && !IsLoading;
    public bool IsEmpty => !IsLoading && Error is null && Results.Count == 0;
    public string EmptyText => $"没有找到与 “{SubmittedQuery}” 相关的结果";

    private void NotifyResults()
    {
        OnPropertyChanged(nameof(ShowLoader));
        OnPropertyChanged(nameof(ShowLoadingMore));
        OnPropertyChanged(nameof(ShowLoadMore));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasError));
    }

    /// <summary>重新搜索（清空列表）。</summary>
    private Task SearchAsync()
    {
        _cts?.Cancel();
        _cursor = null;
        HasMore = false;
        Results.Clear();
        return FetchAsync(append: false);
    }

    /// <summary>滚到底 / 「加载更多」。</summary>
    public Task LoadMoreAsync() => HasMore && !IsLoading ? FetchAsync(append: true) : Task.CompletedTask;

    private async Task FetchAsync(bool append)
    {
        var gen = ++_generation;
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        Error = null;
        NotifyResults();
        try
        {
            var page = await _app.Data.Search.SearchAsync(SubmittedQuery, Type, Sort, Time,
                SearchTypes.SupportsScope(Type) ? Community : null, append ? _cursor : null, cts.Token);
            if (gen != _generation) return;
            foreach (var row in Rows(page)) Results.Add(row);
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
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
        SearchTypes.Users => page.Users.Select(u => (object)new SearchUserRow(_app, u)),
        _ => page.Posts.Select(p => (object)new PostCardViewModel(_app, p, showCommunity: true)),
    };

    // ---------------- 命令 ----------------

    private bool CanSubmit() => !string.IsNullOrWhiteSpace(Query);

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private void Submit()
    {
        SubmittedQuery = Query.Trim();
        _ = SearchAsync();
    }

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
        _ = SearchAsync();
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
