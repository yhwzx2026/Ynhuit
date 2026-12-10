using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;

namespace Duxiva.ViewModels.Community;

public sealed record CommunityRow(CommunityInfo Info, string? Blurb = null)
{
    public string Title => "v/" + Info.Name;
    public string? IconUrl => Info.Icon;
    public bool HasIcon => !string.IsNullOrEmpty(Info.Icon);
    public string Subtitle => Blurb ?? Info.StatsLine ?? "";
}

/// <summary>已加入的社区列表（ICommunityService.GetMyCommunitiesAsync）。
/// 2026-11-02 起不再是底部 Tab：从左侧抽屉「全部社区」以普通页面打开（IsPage = 显示返回按钮）。</summary>
public partial class CommunitiesTabViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public CommunitiesTabViewModel(AppServices app) : this(app, false) { }

    /// <param name="discover">true = Dock 里的「社区推荐」Tab（新成员，ISearchService.GetPopularCommunitiesAsync）。</param>
    public CommunitiesTabViewModel(AppServices app, bool discover)
    {
        _app = app;
        IsDiscover = discover;
        _ = RefreshAsync();
    }

    public bool IsDiscover { get; }
    public string Heading => IsDiscover ? "社区推荐" : "社区";

    /// <summary>作为独立页面打开（顶栏有返回按钮）。</summary>
    public bool IsPage { get; init; }

    [RelayCommand] private void Back() => _app.Nav.GoBack();

    public ObservableCollection<CommunityRow> Rows { get; } = new();
    public LoadState Load { get; } = new();

    [RelayCommand]
    private Task RefreshAsync() => Load.RunAsync(async () =>
    {
        Rows.Clear();
        if (IsDiscover)
        {
            foreach (var p in await _app.Data.Search.GetPopularCommunitiesAsync()) Rows.Add(new CommunityRow(p.Community, p.Blurb));
            return;
        }
        var list = await _app.Data.Communities.GetMyCommunitiesAsync();
        foreach (var c in list) Rows.Add(new CommunityRow(c));
    });

    [RelayCommand]
    private void Open(CommunityRow row) => CommunityViewModel.Open(_app, row.Info.Name, row.Info);
}
