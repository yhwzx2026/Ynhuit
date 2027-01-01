using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.ViewModels.Profile;

/// <summary>
/// 个人主页里的一个分页列表（帖子 / 评论 / 已保存）：首次加载、滚到底加载更多、空状态、错误重试。
/// fetch(cursor) 返回这一页的行和下一页游标；Reload 会作废进行中的请求（切换筛选时不串页）。
/// </summary>
public partial class ProfileList : ObservableObject
{
    private readonly Func<string?, CancellationToken, Task<(IEnumerable<object> Rows, string? Next)>> _fetch;
    private readonly Action<Exception> _onMoreError;
    private CancellationTokenSource? _cts;
    private string? _cursor;
    private int _generation;

    public ProfileList(Func<string?, CancellationToken, Task<(IEnumerable<object> Rows, string? Next)>> fetch, Action<Exception> onMoreError)
    {
        _fetch = fetch;
        _onMoreError = onMoreError;
        Items.CollectionChanged += (_, _) => Notify();
    }

    public ObservableCollection<object> Items { get; } = new();

    /// <summary>至少成功加载过一次（之前不显示空状态）。</summary>
    [ObservableProperty] public partial bool Loaded { get; private set; }

    [ObservableProperty] public partial bool IsLoading { get; private set; }

    [ObservableProperty] public partial string? Error { get; private set; }

    [ObservableProperty] public partial bool HasMore { get; private set; }

    public bool HasItems => Items.Count > 0;
    public bool IsEmpty => Loaded && !IsLoading && Error is null && Items.Count == 0;
    public bool HasError => Error is not null && Items.Count == 0 && !IsLoading;
    public bool ShowLoading => IsLoading && Items.Count == 0;
    public bool ShowLoadingMore => IsLoading && Items.Count > 0;
    public bool ShowLoadMore => HasMore && !IsLoading;
    /// <summary>列表尾部「已经到底了」。</summary>
    public bool ShowEnd => Loaded && !HasMore && !IsLoading && Error is null && Items.Count > 0;

    private void Notify()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowLoadingMore));
        OnPropertyChanged(nameof(ShowLoadMore));
        OnPropertyChanged(nameof(ShowEnd));
    }

    partial void OnIsLoadingChanged(bool value) => Notify();
    partial void OnErrorChanged(string? value) => Notify();
    partial void OnHasMoreChanged(bool value) => Notify();
    partial void OnLoadedChanged(bool value) => Notify();

    /// <summary>清空并重新加载第一页。</summary>
    public Task ReloadAsync()
    {
        _cts?.Cancel();
        _cursor = null;
        HasMore = false;
        Items.Clear();
        return FetchAsync(append: false);
    }

    /// <summary>刷新：重新拉第一页，拿到后再替换（刷新期间旧内容保留，不闪空）。</summary>
    public Task RefreshAsync()
    {
        if (!Loaded) return IsLoading ? Task.CompletedTask : ReloadAsync();
        _cts?.Cancel();
        return FetchAsync(append: false, replace: true);
    }

    /// <summary>第一次切到这个 Tab 时加载。</summary>
    public Task EnsureLoadedAsync() => Loaded || IsLoading ? Task.CompletedTask : ReloadAsync();

    public Task LoadMoreAsync() => HasMore && !IsLoading ? FetchAsync(append: true) : Task.CompletedTask;

    private async Task FetchAsync(bool append, bool replace = false)
    {
        var gen = ++_generation;
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        Error = null;
        try
        {
            var (rows, next) = await _fetch(append ? _cursor : null, cts.Token);
            if (gen != _generation) return;
            if (replace) Items.Clear();
            foreach (var r in rows) Items.Add(r);
            _cursor = next;
            HasMore = !string.IsNullOrEmpty(next);
            Loaded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (gen != _generation) return;
            if (append || (replace && Items.Count > 0)) _onMoreError(e);
            else Error = e is Services.Data.ApiException a ? a.Message : "加载失败，请稍后重试";
        }
        finally
        {
            if (gen == _generation) IsLoading = false;
        }
    }

    [RelayCommand] private Task LoadMore() => LoadMoreAsync();
    [RelayCommand] private Task Retry() => ReloadAsync();
}

/// <summary>
/// 主页「评论」/「已保存」里的一条评论：所在帖子标题、v/社区、时间、赞数、正文片段 → 帖子详情并高亮这条评论
/// （PostDetailViewModel 的 targetCommentId）。⋮ 菜单：保存 / 取消保存、复制文本。
/// </summary>
public partial class ProfileCommentRow : ObservableObject
{
    private readonly AppServices _app;
    private readonly Action<ProfileCommentRow>? _unsave;

    /// <param name="unsave">「已保存」列表：已保存时「取消保存」交给列表（移除这一行 + 撤销）。</param>
    public ProfileCommentRow(AppServices app, SearchCommentHit hit, Action<ProfileCommentRow>? unsave = null)
    {
        _app = app;
        _unsave = unsave;
        Hit = hit;
    }

    public SearchCommentHit Hit { get; }
    public string CommentId => Hit.Comment.Id;
    public string PostTitle => Hit.PostTitle;
    public string CommunityText => "v/" + Hit.Community;
    public string Age => Loc.Age(Hit.Comment.Age);
    public string Snippet => Hit.Comment.Body;
    public string VotesText => Format.Count(Hit.Comment.Score) + " 赞";
    /// <summary>「已保存」里显示作者（别人的评论）；「评论」Tab 里作者就是主页本人，不显示。</summary>
    public bool ShowAuthor => _unsave is not null;
    public string AuthorText => Hit.Comment.Author;

    public bool IsSaved
    {
        get => Hit.Comment.IsSaved;
        set { Hit.Comment.IsSaved = value; OnPropertyChanged(); }
    }

    [RelayCommand]
    private async Task Open()
    {
        if (Hit.PostId.Length == 0) return;
        PostDto post;
        try { post = await _app.Data.Feed.GetPostAsync(Hit.PostId); }
        catch (Exception e) { _app.ReportError(e); return; }
        _app.Nav.Push(new PostDetailViewModel(_app, post, Hit.Comment.Id));
    }

    [RelayCommand]
    private void OpenMenu()
    {
        var s = _app.Sheets;
        _app.Sheets.Show(new ActionMenuSheetViewModel(
        [
            new(s, "save", IsSaved ? "Ph.BookmarkSimpleFill" : "Ph.BookmarkSimple", IsSaved ? "取消保存" : "保存", () =>
            {
                if (IsSaved && _unsave is not null) _unsave(this);
                else _ = PostActions.ToggleAsync(_app, () => IsSaved, v => IsSaved = v,
                    v => _app.Data.Interactions.SetSavedAsync(CommentId, v), "已保存", "已取消保存");
            }),
            new(s, "copy-text", "Ph.Copy", "复制文本", () => _ = _app.CopyAsync(Snippet, "已复制文本")),
            new(s, "open-post", "Ph.ArrowSquareOut", "查看帖子", () => _ = Open()),
        ]));
    }
}

/// <summary>「已保存」筛选胶囊：全部 / 帖子 / 评论。</summary>
public partial class SavedFilterChip(string type, string title) : ObservableObject
{
    public string Type { get; } = type;
    public string Title { get; } = title;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>他人主页「创建的板块」行：头像 + v/名称，点进板块主页。</summary>
public partial class CreatedBoardRow : ObservableObject
{
    private readonly AppServices _app;
    public CommunityInfo Info { get; }
    public CreatedBoardRow(AppServices app, CommunityInfo info) { _app = app; Info = info; }
    public string NameText => "v/" + Info.Name;
    public string? IconUrl => Info.Icon;
    [RelayCommand] private void Open() => Community.CommunityViewModel.Open(_app, Info.Name, Info);
}
