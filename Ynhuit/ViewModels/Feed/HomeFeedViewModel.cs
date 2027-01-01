using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;
using Ynhuit.Services.Images;
using Ynhuit.ViewModels.Post;
using Ynhuit.ViewModels.Search;

namespace Ynhuit.ViewModels.Feed;

/// <summary>「主页」Tab：顶栏（抽屉 / 胶囊搜索框）+ 帖子信息流（IFeedService.GetHomeFeedAsync，按游标分页）。</summary>
public partial class HomeFeedViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly Action _openDrawer;

    // ---- 预载（2026-12-21 卡死修复 + 开屏门控）----
    // 根因：上一版把后台拉到的 80 条直接连追加进 Posts（Dispatcher.Yield 默认 Normal
    // 优先级反复排在输入/渲染前），同时 100 张首图原图下载 + 480 宽解码进 LRU 40
    // （卡片实际按 1080 解，缓存键不同等于重复解码，还把可见图淘汰掉重解），
    // 冷启动瞬间 UI/CPU/网络一起饱和，低配机整页卡死。
    // 现在：开屏骨架屏拉长——首屏 + 后台缓冲约 100 条数据 + 首屏图暖盘全部做完
    // （或到时限）才揭开进主页，不快进后卡；缓冲只存 PostDto 不进列表，
    // 滚动到尾才分片物化 20 条；图片只暖磁盘不解码不占 LRU，并发 2。
    private const int PreloadPagesAfterFirst = 4;   // 首屏后再缓冲 4 页 ≈ 共 100 条
    private const int RefillPages = 5;              // 尾部每批再缓冲 5 页 ≈ 100 条
    private const int MaterializeCount = 20;        // 到尾一次物化一页
    private static readonly TimeSpan FirstPageTimeout = TimeSpan.FromSeconds(6); // 首屏单次限时（2026-12-24 再缩：12s→6s）

    private int _generation;                        // 每次刷新递增，旧缓冲批次作废
    private readonly object _bufferGate = new();
    private readonly Queue<Models.PostDto> _buffer = new();
    private readonly HashSet<string> _bufferIds = new(StringComparer.Ordinal);
    private string? _nextFetchCursor;               // 下一页待拉游标（缓冲来源）
    private bool _serverHasMore;
    private int _fillGen = -1;                      // 正在填充的代次，-1 = 没在填
    private bool _wantMore;                         // 用户已到尾但缓冲还没到，填完自动物化
    private readonly SemaphoreSlim _warmGate = new(2);
    private readonly HashSet<string> _warmedImages = new(StringComparer.Ordinal);

    public HomeFeedViewModel(AppServices app, Action openDrawer)
    {
        _app = app;
        _openDrawer = openDrawer;
        Posts.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(ShowEnd)); OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(ShowError)); };
        Load.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(IsRefreshing)); OnPropertyChanged(nameof(ShowError)); };
        _ = LoadInitialAsync();
    }

    /// <summary>缓存的帖子超过 1 小时：顶部标“旧内容”，刷新完恢复新鲜即清掉。</summary>
    [ObservableProperty] public partial bool IsCacheStale { get; private set; }

    /// <summary>
    /// 开屏门控：骨架屏一直盖着，直到首屏数据（新鲜优先、失败用磁盘缓存）+
    /// 后台缓冲约 100 条 + 首屏首图暖盘做完才揭开进主页（上限 InitialGateBudget，
    /// 超时先进入、缓冲继续后台补，不无限等）。缓存读取/映射在后台线程，
    /// 不堵 UI；揭开后滚动只物化已缓冲数据，不再边滚边拉边卡。
    /// </summary>
    private Task LoadInitialAsync() => Load.RunAsync(async () =>
    {
        var gen = ++_generation;
        ClearBuffer();
        // 缓存与网络并发启动（2026-12-24 再缩短）：以前先等缓存读完才发网络请求，
        // 再等网络（最长 12s）+ 门控预载（最长 10s）才揭开骨架。
        // 现在：有缓存立刻先显进主页，网络刷新在后台替换；无缓存才等网络，
        // 单次限时 6s、最多 2 次；预载/暖盘全部后台，不再门控揭开。
        var cacheTask = Task.Run(async () =>
        {
            var cachedPage = await _app.Data.Feed.TryGetCachedHomeFeedAsync().ConfigureAwait(false);
            if (cachedPage is { } cp) Services.Perf.PostCardPrebuild.BuildAll(cp.Page.Items);
            return cachedPage;
        });
        var networkTask = FetchFirstPageAsync();
        var cached = await cacheTask.ConfigureAwait(true);
        if (gen != _generation) return;
        if (cached is { } cc && cc.Page.Items.Count > 0)
        {
            await ShowPageAsync(cc.Page, gen,
                DateTimeOffset.UtcNow - cc.SavedAt > TimeSpan.FromHours(1));
            Load.MarkLoaded();
            _ = RefreshInBackgroundAsync(gen, networkTask);
            return;
        }
        var (page, loadError) = await networkTask.ConfigureAwait(true);
        if (page is null)
        {
            // 无缓存第一次失败再试一次（退避 600ms），第二次仍失败抛原话
            if (loadError is Services.Data.ApiException { StatusCode: 401 })
                throw loadError;
            await Task.Delay(600).ConfigureAwait(true);
            (page, loadError) = await FetchFirstPageAsync().ConfigureAwait(true);
        }
        if (page is null) throw loadError ?? new InvalidOperationException("feed load failed");
        if (gen != _generation) return;
        await ShowPageAsync(page, gen, stale: false);
        StartPreload(gen, page);
    });

    /// <summary>首屏网络拉取（单次限时 6s）：失败返回错误不抛，供缓存先显时后台消费。</summary>
    private async Task<(Models.PagedResult<Models.PostDto>? Page, Exception? Error)> FetchFirstPageAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(FirstPageTimeout);
            var page = await _app.Data.Feed.GetHomeFeedAsync(ct: cts.Token, sort: ContentPrefs.HomeSortKey).ConfigureAwait(false);
            Services.Perf.PostCardPrebuild.BuildAll(page.Items);   // 后台预建快照，上屏只读
            return (page, null);
        }
        catch (Exception e) { return (null, e); }
    }

    private async Task ShowPageAsync(Models.PagedResult<Models.PostDto> page, int gen, bool stale)
    {
        if (gen != _generation) return;
        Posts.Clear();
        await UiChunking.AddRangeAsync(Posts, page.Items.Where(ContentPrefs.Visible).Select(Card));
        IsCacheStale = stale;
        lock (_bufferGate) { _nextFetchCursor = page.NextCursor; _serverHasMore = page.HasMore; }
        SyncHasMore();
        OnPropertyChanged(nameof(ShowEnd));
    }

    /// <summary>缓存已先显：后台等网络结果，成功替换为新鲜首屏并启动预载；
    /// 失败保留缓存（401 除外记日志，不拿缓存冒充登录态——但已显内容不闪退，
    /// 下次刷新/重启走登录校验）。</summary>
    private async Task RefreshInBackgroundAsync(int gen,
        Task<(Models.PagedResult<Models.PostDto>? Page, Exception? Error)> networkTask)
    {
        var (page, error) = await networkTask.ConfigureAwait(true);
        if (gen != _generation) return;
        if (page is null)
        {
            if (error is not null) App.LogError("home-feed-background-refresh", error);
            return;
        }
        ClearBuffer();
        await ShowPageAsync(page, gen, stale: false);
        StartPreload(gen, page);
    }

    /// <summary>预载后续页 + 首图暖盘：全后台，不门控揭开（缓冲补齐后空闲物化）。</summary>
    private void StartPreload(int gen, Models.PagedResult<Models.PostDto> page)
    {
        if (UserSettings.Current.LowDataMode || !page.HasMore) return;
        _ = FillBufferAsync(gen, PreloadPagesAfterFirst);
        _ = WarmImagesAsync(page.Items, gen);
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
        using var _probe = Services.Perf.StallProbe.Enter("vm.create");
        var card = new PostCardViewModel(_app, p, true);
        card.Hide = () => _ = PostActions.HideFromListAsync(_app, Posts, card, p.Id);
        card.RemoveFromList = () => Posts.Remove(card);
        return card;
    }

    /// <summary>刷新 / 错误重试：还没进过主页（开屏失败）走开屏门控重来；
    /// 已在主页则拉第一页替换，缓冲在后台延迟补，不堵当前浏览。</summary>
    [RelayCommand]
    private Task RefreshAsync()
    {
        if (!Load.HasLoaded) return LoadInitialAsync();
        return Load.RunAsync(async () =>
        {
            var gen = ++_generation;
            ClearBuffer();
            if (Posts.Count > 0) ScrollPositionStore.Clear(ScrollKey);
            var page = await Task.Run(async () =>
            {
                var fetched = await _app.Data.Feed.GetHomeFeedAsync(sort: ContentPrefs.HomeSortKey).ConfigureAwait(false);
                Services.Perf.PostCardPrebuild.BuildAll(fetched.Items);
                return fetched;
            }).ConfigureAwait(true);
            if (gen != _generation) return;
            Posts.Clear();
            await UiChunking.AddRangeAsync(Posts, page.Items.Where(ContentPrefs.Visible).Select(Card));
            IsCacheStale = false;
            lock (_bufferGate) { _nextFetchCursor = page.NextCursor; _serverHasMore = page.HasMore; }
            SyncHasMore();
            OnPropertyChanged(nameof(ShowEnd));
            if (!UserSettings.Current.LowDataMode && page.HasMore)
                _ = Task.Run(async () =>
                {
                    await Task.Delay(600).ConfigureAwait(false);   // 先让首屏渲染/滚动稳住
                    await FillBufferAsync(gen, PreloadPagesAfterFirst).ConfigureAwait(false);
                });
        });
    }

    private void ClearBuffer()
    {
        lock (_bufferGate)
        {
            _buffer.Clear();
            _bufferIds.Clear();
            _nextFetchCursor = null;
            _serverHasMore = false;
            _wantMore = false;
        }
    }

    private void SyncHasMore()
    {
        bool more;
        lock (_bufferGate) more = _buffer.Count > 0 || _serverHasMore;
        if (Dispatcher.UIThread.CheckAccess()) HasMore = more;
        else Dispatcher.UIThread.Post(() => HasMore = more, DispatcherPriority.Background);
    }

    /// <summary>
    /// 后台填充缓冲：并发拉页（云湖游标 page:N 可推导；不透明游标串行），
    /// 全部续体在后台线程，结果只进缓冲队列、绝不直接碰 Posts/UI。
    /// 单页失败重试一次，再失败停批（游标留在最后成功页，尾部再触发续填）。
    /// </summary>
    private async Task FillBufferAsync(int gen, int pageCount)
    {
        string? startCursor;
        lock (_bufferGate)
        {
            if (_fillGen == gen || !_serverHasMore || _nextFetchCursor is null) return;
            _fillGen = gen;
            startCursor = _nextFetchCursor;
        }
        var sort = ContentPrefs.HomeSortKey;
        try
        {
            List<Task<Models.PagedResult<Models.PostDto>?>>? concurrent = null;
            if (TryParsePageCursor(startCursor, out var firstPage))
            {
                // 预载并发封顶 2 并错峰：以前 4 页齐发、失败立刻重试，容易把云湖接口
                // 打到限流，连首屏/下次冷启动一起失败。缓冲是后台活，慢一点没关系。
                var gate = new SemaphoreSlim(2);
                concurrent = Enumerable.Range(0, pageCount).Select(async i =>
                {
                    if (i > 0) await Task.Delay(i * 250).ConfigureAwait(false);
                    await gate.WaitAsync().ConfigureAwait(false);
                    try { return await FetchPageWithRetryAsync($"page:{firstPage + i}", sort).ConfigureAwait(false); }
                    finally { gate.Release(); }
                }).ToList();
            }
            var cursor = startCursor;
            for (var i = 0; i < pageCount; i++)
            {
                var page = concurrent is not null
                    ? await concurrent[i].ConfigureAwait(false)
                    : await FetchPageWithRetryAsync(cursor, sort).ConfigureAwait(false);
                if (gen != _generation) return;
                if (page is null) break;
                List<Models.PostDto> fresh;
                lock (_bufferGate)
                {
                    fresh = page.Items.Where(ContentPrefs.Visible)
                        .Where(p => _bufferIds.Add(p.Id)).ToList();
                    foreach (var p in fresh) _buffer.Enqueue(p);
                }
                Services.Perf.PostCardPrebuild.BuildAll(fresh);   // 缓冲填充在后台线程，顺手预建快照
                lock (_bufferGate)
                {
                    _nextFetchCursor = page.NextCursor;
                    _serverHasMore = page.HasMore;
                }
                _ = WarmImagesAsync(fresh, gen);   // 暖盘并发 2，不解码
                SyncHasMore();
                if (!page.HasMore || page.Items.Count == 0) break;
                cursor = page.NextCursor;
            }
        }
        catch { /* 缓冲失败不打扰：已显内容照常，尾部再触发 */ }
        finally
        {
            bool want;
            lock (_bufferGate)
            {
                if (_fillGen == gen) _fillGen = -1;
                want = _wantMore && gen == _generation;
                if (want) _wantMore = false;
            }
            SyncHasMore();
            if (want) Dispatcher.UIThread.Post(() => _ = LoadMoreAsync(), DispatcherPriority.Background);
            else if (gen == _generation)
                // 缓冲补齐后空闲期提前物化，不等用户滚到尾部才在滚动帧里追加
                Dispatcher.UIThread.Post(() =>
                    ScrollGate.PostWhenIdle("materialize", () => _ = MaterializeBufferedAsync(int.MaxValue)),
                    DispatcherPriority.Background);
        }
    }

    /// <summary>拉一页，失败静默重试一次；两次都失败返回 null。续体全在后台线程。</summary>
    private async Task<Models.PagedResult<Models.PostDto>?> FetchPageWithRetryAsync(string? cursor, string? sort)
    {
        try { return await _app.Data.Feed.GetHomeFeedAsync(cursor, sort: sort).ConfigureAwait(false); }
        catch
        {
            await Task.Delay(1500).ConfigureAwait(false);   // 退避再重试，别在限流时立刻补一刀
            try { return await _app.Data.Feed.GetHomeFeedAsync(cursor, sort: sort).ConfigureAwait(false); }
            catch { return null; }
        }
    }

    /// <summary>云湖游标 page:N 才可推导后续页游标并发拉；其余游标不猜，走串行。</summary>
    private static bool TryParsePageCursor(string? cursor, out int page)
    {
        page = 0;
        return cursor is not null
            && cursor.StartsWith("page:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(cursor[5..], out page) && page >= 1;
    }

    /// <summary>每帖只暖首图磁盘缓存（不解码、不进内存 LRU）：滚到时卡片从磁盘解一次。
    /// 并发 2 慢慢暖，不和可见卡片抢网络/CPU；低数据模式不暖。</summary>
    private async Task WarmImagesAsync(IEnumerable<Models.PostDto> items, int gen)
    {
        if (UserSettings.Current.LowDataMode) return;
        var urls = new List<string>();
        lock (_warmedImages)
        {
            if (_warmedImages.Count > 2000) _warmedImages.Clear();
            foreach (var post in items)
            {
                var url = post.Gallery is { Count: > 0 } g ? g[0] : post.Image;
                if (string.IsNullOrWhiteSpace(url) || !ImageLoader.IsRemote(url)) continue;
                if (_warmedImages.Add(url)) urls.Add(url);
            }
        }
        await Task.WhenAll(urls.Select(async url =>
        {
            await _warmGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (gen == _generation)
                    await ImageLoader.Current.WarmDiskAsync(url).ConfigureAwait(false);
            }
            catch { /* 暖盘失败无所谓，滚到时正常加载 */ }
            finally { _warmGate.Release(); }
        })).ConfigureAwait(false);
    }

    /// <summary>滚动到尾触发：优先物化已缓冲的 20 条（分片 Background 追加，不堵 UI），
    /// 缓冲见底后台再填；缓冲还没到就记下需求，填完自动物化。低数据模式走原单页。</summary>
    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (!HasMore || IsLoadingMore || Load.IsLoading) return;
        if (UserSettings.Current.LowDataMode)
        {
            IsLoadingMore = true;
            string? cursor;
            lock (_bufferGate) cursor = _nextFetchCursor;
            try
            {
                var page = await Task.Run(async () =>
                {
                    var fetched = await _app.Data.Feed.GetHomeFeedAsync(cursor, sort: ContentPrefs.HomeSortKey).ConfigureAwait(false);
                    Services.Perf.PostCardPrebuild.BuildAll(fetched.Items);
                    return fetched;
                }).ConfigureAwait(true);
                var seen = new HashSet<string>(Posts.Select(x => x.Id));
                await UiChunking.AddRangeAsync(Posts, page.Items.Where(ContentPrefs.Visible).Where(p => seen.Add(p.Id)).Select(Card));
                lock (_bufferGate) { _nextFetchCursor = page.NextCursor; _serverHasMore = page.HasMore; }
                SyncHasMore();
                OnPropertyChanged(nameof(ShowEnd));
            }
            catch (Exception e) { _app.ReportError(e); }
            finally { IsLoadingMore = false; }
            return;
        }
        var added = await MaterializeBufferedAsync(MaterializeCount);
        bool needFill;
        lock (_bufferGate)
        {
            needFill = _buffer.Count < MaterializeCount && _serverHasMore;
            if (added == 0) _wantMore = true;
        }
        if (needFill) _ = Task.Run(() => FillBufferAsync(_generation, RefillPages));
    }

    /// <summary>把缓冲里的帖子分片物化进 Posts（每 2 条 Background 让一次）。
    /// 调用时机：开屏门控内（骨架盖着）、缓冲补齐后的空闲期、或滚到尾部兜底——
    /// 尽量不在滚动帧里追加。返回实际追加条数。</summary>
    private async Task<int> MaterializeBufferedAsync(int max)
    {
        var batch = new List<Models.PostDto>();
        lock (_bufferGate)
        {
            var seen = new HashSet<string>(Posts.Select(x => x.Id));
            while (batch.Count < max && _buffer.Count > 0)
            {
                var p = _buffer.Dequeue();
                _bufferIds.Remove(p.Id);
                if (seen.Add(p.Id)) batch.Add(p);
            }
        }
        if (batch.Count == 0) return 0;
        IsLoadingMore = true;
        try { await UiChunking.AddRangeAsync(Posts, batch.Select(Card), chunk: 2); }
        finally { IsLoadingMore = false; }
        SyncHasMore();
        OnPropertyChanged(nameof(ShowEnd));
        return batch.Count;
    }

    [RelayCommand] private void OpenDrawer() => _openDrawer();
    /// <summary>点搜索胶囊进搜索页：导航失败时弹 Toast 报原因，不再静默点不动（2026-12-03 搜索胶囊兜底）。</summary>
    [RelayCommand]
    private void OpenSearch()
    {
        try
        {
            var vm = new SearchViewModel(_app) { MorphEntry = true };
            _app.Nav.Push(vm, null);
        }
        catch (Exception e) { _app.ReportError(e); }
    }
    [RelayCommand] private void OpenProfile() => _app.Tabs.Selected = Shell.AppTab.Profile;
}
