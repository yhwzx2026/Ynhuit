using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Community;

public sealed record CommunityRow(CommunityInfo Info, string? Blurb = null)
{
    public string Title => "v/" + Info.Name;
    public string? IconUrl => Info.Icon;
    public bool HasIcon => !string.IsNullOrEmpty(Info.Icon);
    public string Subtitle => Blurb ?? ((Info.IsSubscribed ? "已关注 · " : "") + (Info.StatsLine ?? ""));
}

/// <summary>全部社区 = 官方全部板块（GetAllCommunitiesAsync 分页），与侧栏「你的社区」=关注列表严格区分。
/// 从左侧抽屉「全部社区」以普通页面打开（IsPage = 显示返回按钮）。</summary>
public partial class CommunitiesTabViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public CommunitiesTabViewModel(AppServices app) : this(app, false) { }

    /// <param name="discover">true = Dock 里的「社区推荐」Tab（新成员，ISearchService.GetPopularCommunitiesAsync）。</param>
    public CommunitiesTabViewModel(AppServices app, bool discover)
    {
        _app = app;
        IsDiscover = discover;
        var bus = CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default;
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<CommunitiesTabViewModel, Ynhuit.ViewModels.Post.CommunityFollowChangedMessage>(bus, this, (r, m) =>
        {
            for (var i = 0; i < r.Rows.Count; i++)
            {
                if (!string.Equals(m.Community, r.Rows[i].Info.Name, System.StringComparison.OrdinalIgnoreCase)) continue;
                r.Rows[i].Info.IsSubscribed = m.Subscribed;
                r.Rows[i] = r.Rows[i] with { };   // 行是 record，换新实例刷新「已关注」副标题
            }
        });
        _ = RefreshAsync();
    }

    public bool IsDiscover { get; }
    public string Heading => IsDiscover ? "社区推荐" : "全部社区";
    private string? _cursor;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial bool HasMore { get; private set; }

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
        var page = await _app.Data.Communities.GetAllCommunitiesAsync();
        _cursor = page.NextCursor;
        HasMore = page.HasMore;
        foreach (var c in page.Items) Rows.Add(new CommunityRow(c));
    });

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (!HasMore || _cursor is null) return;
        try
        {
            var page = await _app.Data.Communities.GetAllCommunitiesAsync(_cursor);
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
            var seen = new System.Collections.Generic.HashSet<string>();
            foreach (var r in Rows) seen.Add(r.Info.Id);
            foreach (var c in page.Items) if (seen.Add(c.Id)) Rows.Add(new CommunityRow(c));
        }
        catch (System.Exception e) { _app.ReportError(e); }
    }

    [RelayCommand]
    private void Open(CommunityRow row) => CommunityViewModel.Open(_app, row.Info.Name, row.Info);
}
