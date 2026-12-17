using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;
using Ynhuit.ViewModels.Post;
using Ynhuit.ViewModels.Search;

namespace Ynhuit.ViewModels.Feed;

/// <summary>「主页」Tab：顶栏（抽屉 / 胶囊搜索框）+ 帖子信息流（IFeedService.GetHomeFeedAsync，按游标分页）。</summary>
public partial class HomeFeedViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly Action _openDrawer;
    private string? _cursor;

    public HomeFeedViewModel(AppServices app, Action openDrawer)
    {
        _app = app;
        _openDrawer = openDrawer;
        Posts.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(ShowEnd)); OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(ShowError)); };
        // 加载态变化也要推空态 / 刷新态：IsEmpty 只在“加载完、没报错、列表为空”时为真，加载中不闪空态
        Load.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(IsRefreshing)); OnPropertyChanged(nameof(ShowError)); };
        _ = LoadInitialAsync();
    }

    /// <summary>缓存的帖子超过 1 小时：顶部标“旧内容”，刷新完恢复新鲜即清掉。</summary>
    [ObservableProperty] public partial bool IsCacheStale { get; private set; }

    /// <summary>
    /// 冷启动（P0-3）：先读磁盘缓存立即显示，再后台刷新替换。没有缓存时直接走刷新，
    /// 行为与以前完全一致。缓存显示后 Load 已算加载过，刷新时只露顶部 2 行骨架，不再整页骨架。
    /// </summary>
    private async Task LoadInitialAsync()
    {
        var cached = await _app.Data.Feed.TryGetCachedHomeFeedAsync();
        if (cached is { } c && c.Page.Items.Count > 0)
        {
            await UiChunking.AddRangeAsync(Posts, c.Page.Items.Where(ContentPrefs.Visible).Select(Card));
            _cursor = c.Page.NextCursor;
            HasMore = c.Page.HasMore;
            IsCacheStale = DateTimeOffset.UtcNow - c.SavedAt > TimeSpan.FromHours(1);
            Load.MarkLoaded();
            OnPropertyChanged(nameof(ShowEnd));
        }
        await RefreshAsync();
    }

    public ObservableCollection<PostCardViewModel> Posts { get; } = new();

    /// <summary>滚动位置键（ScrollMemory / ScrollPositionStore 共用）。</summary>
    public const string ScrollKey = "home";

    /// <summary>隐身模式：顶栏显示隐身徽标（进入 / 退出隐身会重建主界面，这里不需要通知）。</summary>
    public bool IsIncognito => _app.IsIncognito;
    public bool NotIncognito => !_app.IsIncognito;

    [RelayCommand] private void ExitIncognito() => _app.ExitIncognito();

    public LoadState Load { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEnd))]
    public partial bool HasMore { get; private set; }

    /// <summary>正在加载下一页：列表底部显示加载圈。</summary>
    [ObservableProperty] public partial bool IsLoadingMore { get; private set; }

    /// <summary>没有更多了：列表底部「已经到底了」。</summary>
    public bool ShowEnd => !HasMore && Posts.Count > 0;

    /// <summary>加载完成、没报错、一条帖子都没有：显示空状态页（带重试），不要空白页。</summary>
    public bool IsEmpty => Load.HasLoaded && !Load.HasError && Posts.Count == 0;

    /// <summary>刷新中（已有内容）。</summary>
    public bool IsRefreshing => Load.IsLoading && Load.HasLoaded;

    /// <summary>首次加载就失败、一条帖子都没有：显示错误 + 重试，不要空白页。</summary>
    public bool ShowError => Load.HasError && Posts.Count == 0;

    private PostCardViewModel Card(Models.PostDto p)
    {
        var card = new PostCardViewModel(_app, p, true);
        card.Hide = () => _ = PostActions.HideFromListAsync(_app, Posts, card, p.Id);
        card.RemoveFromList = () => Posts.Remove(card);
        return card;
    }

    /// <summary>刷新 / 错误重试：重新拉第一页。</summary>
    [RelayCommand]
    private Task RefreshAsync() => Load.RunAsync(async () =>
    {
        // 主动刷新回顶部：清掉已存位置；构造时 Posts 为空不清（冷启动恢复要留着）
        if (Posts.Count > 0) ScrollPositionStore.Clear(ScrollKey);
        var page = await _app.Data.Feed.GetHomeFeedAsync(sort: ContentPrefs.HomeSortKey);   // 设置 › 首页默认排序
        Posts.Clear();
        await UiChunking.AddRangeAsync(Posts, page.Items.Where(ContentPrefs.Visible).Select(Card));   // 设置 › 显示成人内容
        _cursor = page.NextCursor;
        HasMore = page.HasMore;
        IsCacheStale = false;   // 刚刷新的内容一定是新鲜的
        OnPropertyChanged(nameof(ShowEnd));
    });

    /// <summary>滚动到离底部不远时触发加载下一页（加载中 / 刷新中 / 没有更多时忽略，防止重复加载）。</summary>
    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (!HasMore || IsLoadingMore || Load.IsLoading) return;
        IsLoadingMore = true;
        var cursor = _cursor;
        try
        {
            var page = await _app.Data.Feed.GetHomeFeedAsync(cursor, sort: ContentPrefs.HomeSortKey);
            if (cursor != _cursor) return;   // 期间被刷新过
            var seen = new System.Collections.Generic.HashSet<string>(Posts.Select(x => x.Id));
            await UiChunking.AddRangeAsync(Posts, page.Items.Where(ContentPrefs.Visible).Where(p => seen.Add(p.Id)).Select(Card));
            _cursor = page.NextCursor;
            HasMore = page.HasMore;
            OnPropertyChanged(nameof(ShowEnd));
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsLoadingMore = false; }
    }

    [RelayCommand] private void OpenDrawer() => _openDrawer();
    /// <summary>点搜索胶囊进搜索页：导航失败时弹 Toast 报原因，不再静默点不动（2026-12-03 搜索胶囊兜底）。</summary>
    [RelayCommand]
    private void OpenSearch()
    {
        try
        {
            // morph 进入：不带 CrossFade（SearchMorph 取代它），MorphEntry 让 SearchView 跳过 200ms 聚焦。
            var vm = new SearchViewModel(_app) { MorphEntry = true };
            _app.Nav.Push(vm, null);
        }
        catch (Exception e) { _app.ReportError(e); }
    }
    [RelayCommand] private void OpenProfile() => _app.Tabs.Selected = Shell.AppTab.Profile;
}
