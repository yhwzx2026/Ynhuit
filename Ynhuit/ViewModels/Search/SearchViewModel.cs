using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.Community;

namespace Ynhuit.ViewModels.Search;

public sealed record SearchCommunityRow(CommunityInfo Info, string Blurb)
{
    public string Title => "v/" + Info.Name;
    public string? IconUrl => Info.Icon;
}

/// <summary>联想下拉里的一条：搜索词或社区。AutoCompleteBox 的 ItemsSource 用它（FilterMode=None，服务端已过滤好）。</summary>
public sealed record SearchSuggestion(string Text, string? Blurb, string? IconUrl, SearchCommunityRow? Community, bool IsQuery)
{
    public bool HasBlurb => !string.IsNullOrEmpty(Blurb);
}

/// <summary>
/// 搜索页：热门搜索 + 热门社区（ISearchService）；输入后防抖 250ms 调用 SuggestAsync 联想。
/// </summary>
public partial class SearchViewModel : ViewModelBase
{
    /// <summary>打开搜索页的官方转场：CrossFade 150ms（微交互 0.12–0.2s 令牌），power2.out 缓动；
    /// 不用默认滑动转场硬套。进搜索页的各入口（首页胶囊、社区页、个人主页）共用这一个实例。
    /// 注意：MorphEntry=true 的入口不走这个转场，改走 SearchMorph（GSAP Flip 式变形），
    /// 这里留着作 morph 失败时的兜底说明。</summary>
    public static readonly Avalonia.Animation.IPageTransition OpenTransition = new Avalonia.Animation.CrossFade(
        System.TimeSpan.FromMilliseconds(150))
    {
        FadeInEasing = new Avalonia.Animation.Easings.QuadraticEaseOut(),
        FadeOutEasing = new Avalonia.Animation.Easings.QuadraticEaseOut(),
    };

    /// <summary>这次进入是否走 SearchMorph 变形过渡（入口胶囊/放大镜 → 搜索卡片）。
    /// true 时入口 Push 不带 CrossFade（morph 取代它），SearchView 不做 200ms 聚焦，
    /// 改由 morph 播完后聚焦。</summary>
    public bool MorphEntry { get; set; }

    private readonly AppServices _app;
    private List<string> _trending = new();
    private List<SearchCommunityRow> _popular = new();
    private CancellationTokenSource? _suggestCts;

    /// <param name="community">在社区内搜索（社区页 / 关于页的放大镜）：显示「v/xxx ×」范围标签，提交时带上 community。</param>
    /// <param name="query">预填的搜索词（个人主页放大镜预填「m/用户名」）。</param>
    public SearchViewModel(AppServices app, string? community = null, string? query = null)
    {
        _app = app;
        Trending = new();
        Communities = new();
        Community = string.IsNullOrWhiteSpace(community) ? null : community;
        _ = LoadDefaultsAsync();
        if (!string.IsNullOrEmpty(query)) Query = query;
    }

    /// <summary>社区范围（null = 全站）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScope), nameof(ScopeText), nameof(Placeholder))]
    public partial string? Community { get; private set; }

    public bool HasScope => Community is not null;
    public string ScopeText => "v/" + Community;
    public string Placeholder => HasScope ? $"在 v/{Community} 中搜索" : "搜索 Ynhuit";

    [RelayCommand] private void ClearScope() => Community = null;

    public SearchViewModel() : this(new AppServices()) { }

    public LoadState Load { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    [NotifyPropertyChangedFor(nameof(ShowTrending), nameof(ShowCommunities))]
    public partial string? Query { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTrending), nameof(ShowTrending))]
    public partial List<string> Trending { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommunities), nameof(ShowCommunities))]
    public partial List<SearchCommunityRow> Communities { get; private set; }

    public bool HasTrending => Trending.Count > 0;
    public bool HasCommunities => Communities.Count > 0;

    /// <summary>联想下拉（AutoCompleteBox 用，服务端联想结果；空查询时为空，下拉不打开）。</summary>
    public System.Collections.ObjectModel.ObservableCollection<SearchSuggestion> Suggestions { get; } = new();

    /// <summary>下拉里选中的一条：搜索词 → 填入并提交；社区 → 打开社区页。选完清掉，避免重复触发。</summary>
    [ObservableProperty]
    public partial SearchSuggestion? SelectedSuggestion { get; set; }

    partial void OnSelectedSuggestionChanged(SearchSuggestion? value)
    {
        if (value is null) return;
        SelectedSuggestion = null;
        if (value.IsQuery)
        {
            Query = value.Text;
            if (CanSubmit()) Submit();
        }
        else if (value.Community is { } row) OpenCommunity(row);
    }

    /// <summary>下方「热门 / 热门社区」只在空查询时显示；打字时联想走 AutoCompleteBox 下拉，不与之重复。</summary>
    public bool ShowTrending => HasTrending && string.IsNullOrWhiteSpace(Query);
    public bool ShowCommunities => HasCommunities && string.IsNullOrWhiteSpace(Query);

    private Task LoadDefaultsAsync() => Load.RunAsync(async () =>
    {
        var trending = await _app.Data.Search.GetTrendingAsync();
        var popular = await _app.Data.Search.GetPopularCommunitiesAsync();
        _trending = trending.Select(t => t.Query).ToList();
        _popular = popular.Select(p => new SearchCommunityRow(p.Community, p.Blurb)).ToList();
        if (string.IsNullOrWhiteSpace(Query)) { Trending = _trending; Communities = _popular; }
    });

    partial void OnQueryChanged(string? value) => _ = SuggestAsync(value?.Trim() ?? "");

    private async Task SuggestAsync(string q)
    {
        _suggestCts?.Cancel();
        if (q.Length == 0) { Trending = _trending; Communities = _popular; Suggestions.Clear(); return; }
        var cts = _suggestCts = new CancellationTokenSource();
        try
        {
            if (Services.Data.AppConfig.Current.UseMock is false) await Task.Delay(250, cts.Token); // 防抖
            var r = await _app.Data.Search.SuggestAsync(q, cts.Token);
            if (cts.IsCancellationRequested) return;
            Trending = r.Queries.Select(t => t.Query).ToList();
            Communities = r.Communities.Select(p => new SearchCommunityRow(p.Community, p.Blurb)).ToList();
            Suggestions.Clear();
            foreach (var t in r.Queries) Suggestions.Add(new SearchSuggestion(t.Query, null, null, null, true));
            foreach (var p in Communities) Suggestions.Add(new SearchSuggestion(p.Title, p.Blurb, p.IconUrl, p, false));
        }
        catch (System.OperationCanceledException) { }
        catch (System.Exception e) { _app.ReportError(e); }
    }

    private bool CanSubmit() => !string.IsNullOrWhiteSpace(Query);

    /// <summary>✨询问开关（深度搜索）：勾选时结果页额外调用第三方 CX 搜索 API（并进结果 + “询问” tab 里出 AI 总结）；
    /// 不勾选时只用云湖自己的搜索。开关态跟提交一起带到结果页。</summary>
    [ObservableProperty]
    public partial bool IsDeepSearch { get; set; }

    [RelayCommand]
    private void ToggleDeepSearch() => IsDeepSearch = !IsDeepSearch;

    /// <summary>提交搜索（回车 / 搜索按钮）：打开结果页（带社区范围与深度搜索开关态）。</summary>
    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private void Submit() => _app.Nav.Push(new SearchResultsViewModel(_app, Query!.Trim(), Community, deepSearch: IsDeepSearch));

    /// <summary>点热门搜索词 / 联想词：直接搜索。</summary>
    [RelayCommand]
    private void UseTrending(string q)
    {
        Query = q;
        if (CanSubmit()) Submit();
    }
    [RelayCommand] private void OpenCommunity(SearchCommunityRow row) => CommunityViewModel.Open(_app, row.Info.Name, row.Info);
    [RelayCommand] private void Back() => _app.Nav.GoBack();
}
