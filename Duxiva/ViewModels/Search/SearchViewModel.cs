using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.ViewModels.Community;

namespace Duxiva.ViewModels.Search;

public sealed record SearchCommunityRow(CommunityInfo Info, string Blurb)
{
    public string Title => "v/" + Info.Name;
    public string? IconUrl => Info.Icon;
}

/// <summary>
/// 搜索页：热门搜索 + 热门社区（ISearchService）；输入后防抖 250ms 调用 SuggestAsync 联想。
/// </summary>
public partial class SearchViewModel : ViewModelBase
{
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
    public partial string? Query { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTrending))]
    public partial List<string> Trending { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommunities))]
    public partial List<SearchCommunityRow> Communities { get; private set; }

    public bool HasTrending => Trending.Count > 0;
    public bool HasCommunities => Communities.Count > 0;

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
        if (q.Length == 0) { Trending = _trending; Communities = _popular; return; }
        var cts = _suggestCts = new CancellationTokenSource();
        try
        {
            if (Services.Data.AppConfig.Current.UseMock is false) await Task.Delay(250, cts.Token); // 防抖
            var r = await _app.Data.Search.SuggestAsync(q, cts.Token);
            if (cts.IsCancellationRequested) return;
            Trending = r.Queries.Select(t => t.Query).ToList();
            Communities = r.Communities.Select(p => new SearchCommunityRow(p.Community, p.Blurb)).ToList();
        }
        catch (System.OperationCanceledException) { }
        catch (System.Exception e) { _app.ReportError(e); }
    }

    private bool CanSubmit() => !string.IsNullOrWhiteSpace(Query);

    /// <summary>提交搜索（回车 / 搜索按钮）：打开结果页（带社区范围）。</summary>
    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private void Submit() => _app.Nav.Push(new SearchResultsViewModel(_app, Query!.Trim(), Community));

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
