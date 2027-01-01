using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.Services.Data;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.ViewModels.Feed;

/// <summary>独立信息流页（侧边栏「流行」/「最新」）：返回 + 标题 + 帖子列表，按游标分页。</summary>
public partial class FeedPageViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly Func<string?, Task<PagedResult<PostDto>>> _fetch;
    private string? _cursor;

    public FeedPageViewModel(AppServices app, string title, Func<string?, Task<PagedResult<PostDto>>> fetch, string scrollKey = "feed")
    {
        _app = app;
        _fetch = fetch;
        Title = title;
        ScrollKey = scrollKey;
        Posts.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(ShowError)); };
        // 加载态变化也要推空态 / 刷新态：IsEmpty 只在“加载完、没报错、列表为空”时为真，加载中不闪空态
        Load.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(IsRefreshing)); OnPropertyChanged(nameof(ShowError)); };
        _ = RefreshAsync();
    }

    /// <summary>GET feed/popular?sort=hot</summary>
    public static FeedPageViewModel Popular(AppServices app) => new(app, Loc.T("drawer.popular"), c => app.Data.Feed.GetPopularFeedAsync("hot", c), "feed:popular");
    /// <summary>GET feed/popular?sort=new</summary>
    public static FeedPageViewModel Latest(AppServices app) => new(app, Loc.T("drawer.latest"), c => app.Data.Feed.GetPopularFeedAsync("new", c), "feed:latest");

    public string Title { get; }
    /// <summary>滚动位置键（ScrollMemory / ScrollPositionStore 共用）。</summary>
    public string ScrollKey { get; }
    public ObservableCollection<PostCardViewModel> Posts { get; } = new();
    public LoadState Load { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEnd))]
    public partial bool HasMore { get; private set; }

    [ObservableProperty] public partial bool IsLoadingMore { get; private set; }

    public bool ShowEnd => !HasMore && Posts.Count > 0 && !Load.HasError;

    /// <summary>加载完成、没报错、一条帖子都没有：显示空状态页（带重试），不要空白页。</summary>
    public bool IsEmpty => Load.HasLoaded && !Load.HasError && Posts.Count == 0;

    /// <summary>刷新中（已有内容）。</summary>
    public bool IsRefreshing => Load.IsLoading && Load.HasLoaded;

    /// <summary>首次加载就失败、一条帖子都没有：显示错误 + 重试，不要空白页。</summary>
    public bool ShowError => Load.HasError && Posts.Count == 0;

    private PostCardViewModel Card(PostDto p)
    {
        var card = new PostCardViewModel(_app, p, true);
        card.Hide = () => _ = PostActions.HideFromListAsync(_app, Posts, card, p.Id);
        card.RemoveFromList = () => Posts.Remove(card);
        return card;
    }

    [RelayCommand]
    private Task RefreshAsync() => Load.RunAsync(async () =>
    {
        // 主动刷新回顶部：清掉已存位置；构造时 Posts 为空不清（冷启动恢复要留着）
        if (Posts.Count > 0) ScrollPositionStore.Clear(ScrollKey);
        var page = await Task.Run(async () =>
        {
            var fetched = await _fetch(null).ConfigureAwait(false);
            Services.Perf.PostCardPrebuild.BuildAll(fetched.Items);   // 后台预建快照，上屏只读
            return fetched;
        }).ConfigureAwait(true);
        Posts.Clear();
        await UiChunking.AddRangeAsync(Posts, page.Items.Where(Services.ContentPrefs.Visible).Select(Card));
        _cursor = page.NextCursor;
        HasMore = page.HasMore;
        OnPropertyChanged(nameof(ShowEnd));
    });

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (!HasMore || IsLoadingMore || Load.IsLoading) return;
        IsLoadingMore = true;
        var cursor = _cursor;
        try
        {
            var page = await Task.Run(async () =>
            {
                var fetched = await _fetch(cursor).ConfigureAwait(false);
                Services.Perf.PostCardPrebuild.BuildAll(fetched.Items);
                return fetched;
            }).ConfigureAwait(true);
            if (cursor != _cursor) return;
            var seen = new System.Collections.Generic.HashSet<string>(Posts.Select(x => x.Id));
            await UiChunking.AddRangeAsync(Posts, page.Items.Where(Services.ContentPrefs.Visible).Where(p => seen.Add(p.Id)).Select(Card));
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
            OnPropertyChanged(nameof(ShowEnd));
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsLoadingMore = false; }
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();
}
