using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System;
using Avalonia.Media;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.Services.Data.Http;

namespace Duxiva.ViewModels.Post;

/// <summary>帖子详情：帖子正文 + 扁平化评论树 + 底部「加入对话」编辑器。</summary>
public partial class PostDetailViewModel : ViewModelBase, IOriginalToggle
{
    private readonly AppServices _app;
    private readonly PostDto _post;
    private List<CommentViewModel> _roots;

    public PostDetailViewModel(AppServices app, PostDto post, string? targetCommentId = null)
    {
        _app = app;
        _post = post;
        TargetCommentId = targetCommentId;
        Subduxiva = "v/" + post.Subduxiva;
        SubduxivaBrush = SolidColorBrush.Parse(post.SubduxivaColor ?? "#8BA2AD");
        Author = post.Author;
        Title = Loc.D(post.Title);
        Flair = post.Flair;
        ImageUrl = post.Image;
        ImageAspect = post.ImageAspect;
        Body = post.Body;
        IsMarkdown = post.IsMarkdown;
        _orig = new OriginalTextState(app, post.Id, post.Title, post.Body, (t, b) => { Title = t ?? ""; Body = b; OnPropertyChanged(nameof(IsShowingOriginal)); OnPropertyChanged(nameof(TranslateBannerText)); });
        Vote = new VoteViewModel(post.Score, VoteViewModel.FromDir(post.MyVote), d => app.Vote(post.Id, d));
        IsSubscribed = post.IsSubscribed;
        _ = RefreshSubscribedAsync();   // 列表带来的关注态不可信（ToPost 从不填），进详情拉一次真实值
        CommentCount = post.CommentCount;
        CrosspostText = Format.Count(post.CrosspostCount);
        _roots = post.Comments.Select(c => new CommentViewModel(this, c, 0, null)).ToList();
        RebuildVisible();
        _ = LoadCommentsAsync();
        _ = ModeratorRoles.EnsureAsync(app, post.Subduxiva);   // 版主工具（⋯ 菜单）
        var bus = CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default;
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostDetailViewModel, PostEditedMessage>(bus, this, (r, m) => r.OnPostEdited(m.Post));
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostDetailViewModel, PostDeletedMessage>(bus, this, (r, m) => r.OnPostDeleted(m.PostId));
        _app.CurrentAccountChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(MeAvatar));
            OnPropertyChanged(nameof(HasMeAvatar));
            OnPropertyChanged(nameof(MeInitial));
            OnPropertyChanged(nameof(MeAvatarBrush));
        };
    }

    // ---- 作者编辑 / 删除（PostActions 菜单 → 发帖页编辑模式 / 确认删除，结果经消息回到这里） ----

    /// <summary>帖子已被作者删除：标题「[已删除]」，正文 / 作者 / 图片隐藏，评论保留。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImages), nameof(Images), nameof(IsEdited), nameof(HasBody))]
    public partial bool IsDeleted { get; private set; }

    private void OnPostEdited(PostDto edited)
    {
        if (edited.Id != _post.Id) return;
        PostActions.ApplyEdit(_post, edited);
        Body = _post.Body;
        IsMarkdown = _post.IsMarkdown;
        OnPropertyChanged(nameof(SubduxivaIcon));
        OnPropertyChanged(nameof(HasSubduxivaIcon));
        OnPropertyChanged(nameof(SubduxivaInitial));
        OnPropertyChanged(nameof(AuthorAvatar));
        OnPropertyChanged(nameof(HasAuthorAvatar));
        OnPropertyChanged(nameof(AuthorAvatarBrush));
        OnPropertyChanged(nameof(IsEdited));
    }

    private void OnPostDeleted(string id)
    {
        if (id != _post.Id) return;
        if (!_post.IsDeleted) PostActions.MarkDeleted(_post);
        Title = Loc.D(_post.Title);
        Body = null;
        Author = _post.Author;
        IsDeleted = true;
    }

    public PostDetailViewModel(AppServices app) : this(app, MockDataService.LoadPost()) { }

    public AppServices App => _app;
    public LoadState Load { get; } = new();

    /// <summary>评论排序：best / top / new …（IFeedService.GetCommentsAsync 的 sort 参数）</summary>
    public string CommentSort { get; private set; } = ContentPrefs.CommentSortKey;   // 设置 › 默认评论排序

    /// <summary>从后端拉最新评论树（列表里带来的 PostDto 可能没有评论或已过期）。</summary>
    public Task LoadCommentsAsync(string? sort = null) => Load.RunAsync(async () =>
    {
        if (string.IsNullOrEmpty(_post.Id)) return;
        if (sort is not null) CommentSort = sort;
        // 换排序回顶部：清掉已存评论位置；构造时第一次加载不清（重进恢复要留着）
        if (sort is not null && VisibleComments.Count > 0) ScrollPositionStore.Clear(ScrollKey);
        var list = await _app.Data.Feed.GetCommentsAsync(_post.Id, CommentSort);
        _roots = list.Select(c => new CommentViewModel(this, c, 0, null)).ToList();
        if (TargetCommentId is not null) await RevealTargetAsync(TargetCommentId);
        RebuildVisible();
        if (Highlighted is { } h) ScrollToCommentRequested?.Invoke(this, h);
    });

    // ---- 从通知跳到某条评论 ----

    /// <summary>要高亮并滚动到的评论（收件箱通知带来）；null = 普通打开。</summary>
    public string? TargetCommentId { get; }

    /// <summary>当前高亮的评论。</summary>
    public CommentViewModel? Highlighted { get; private set; }

    /// <summary>评论树重建后请求视图把这条评论滚到可见处。</summary>
    public event EventHandler<CommentViewModel>? ScrollToCommentRequested;

    private static CommentViewModel? Find(IEnumerable<CommentViewModel> nodes, string id)
    {
        foreach (var n in nodes)
        {
            if (n.Id == id) return n;
            if (Find(n.Children, id) is { } hit) return hit;
        }
        return null;
    }

    /// <summary>
    /// 在已加载的树里找目标；树里没有（层级太深 / 分页截断）时取「根 → 目标」单链（IFeedService.GetCommentThreadAsync）并按 id 合并进树。
    /// 然后展开所有祖先并高亮。取不到（已删除）时只提示，不影响页面。
    /// </summary>
    private async Task RevealTargetAsync(string id)
    {
        var target = Find(_roots, id);
        if (target is null)
        {
            try
            {
                var thread = await _app.Data.Feed.GetCommentThreadAsync(id);
                var level = _roots;
                CommentViewModel? parent = null;
                for (CommentDto? node = thread; node is not null; node = node.Replies.Count == 1 && node.Id != id ? node.Replies[0] : null)
                {
                    var existing = level.FirstOrDefault(c => c.Id == node.Id);
                    if (existing is null)
                    {
                        var vm = new CommentViewModel(this, node, parent?.Depth + 1 ?? 0, parent);
                        var at = parent is null && level.Count > 0 && level[0].IsApp ? 1 : 0;
                        level.Insert(at, vm);
                        break;
                    }
                    parent = existing;
                    level = existing.Children;
                }
                target = Find(_roots, id);
            }
            catch (Exception) { _app.Toast(Loc.T("post.commentGone")); }
        }
        if (Highlighted is { } old) old.IsHighlighted = false;
        Highlighted = target;
        if (target is null) return;
        target.IsHighlighted = true;
        for (var c = target; c is not null; c = c.Parent) c.IsCollapsed = false;
    }
    public PostDetailViewModel() : this(new AppServices()) { }

    public string Subduxiva { get; }
    public IBrush SubduxivaBrush { get; }
    /// <summary>社区头像：详情页头部的社区图标。没有时显示社区名首字母色块。</summary>
    public string? SubduxivaIcon => _post.SubduxivaIcon;
    public bool HasSubduxivaIcon => !string.IsNullOrEmpty(SubduxivaIcon);
    public string SubduxivaInitial => _post.Subduxiva.Length == 0 ? "?" : _post.Subduxiva[..1].ToUpperInvariant();
    /// <summary>发帖人头像：详情页作者名旁的小头像。没有时显示作者首字母色块占位（不是空白）。</summary>
    public string? AuthorAvatar => _post.AuthorAvatar;
    public bool HasAuthorAvatar => !string.IsNullOrEmpty(AuthorAvatar);
    public string AuthorInitial => Author.Length == 0 ? "?" : Author[..1].ToUpperInvariant();
    public IBrush AuthorAvatarBrush => SolidColorBrush.Parse(ServerMappers.AvatarColor(Author));
    /// <summary>顶栏右端：当前登录用户的头像。没图时显示本人首字母色块。原版这里是写死的 "J"，从没接过真头像——只显示字母的原因就是它。</summary>
    public string? MeAvatar => _app.CurrentAccount.Avatar;
    public bool HasMeAvatar => !string.IsNullOrEmpty(MeAvatar);
    public string MeInitial => string.IsNullOrEmpty(_app.CurrentAccount.Name) ? "?" : _app.CurrentAccount.Name[..1].ToUpperInvariant();
    public IBrush MeAvatarBrush => SolidColorBrush.Parse(ServerMappers.AvatarColor(_app.CurrentAccount.Name));
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AuthorText), nameof(AuthorInitial))]
    public partial string Author { get; private set; }
    public string AuthorText => Author == Loc.DeletedMarker ? Loc.T("common.deleted") : $"m/{Author}";
    public bool AuthorIsBot => _post.AuthorIsBot;
    public string Age => Loc.Age(_post.Age);
    /// <summary>作者改过正文（服务端 edited_at）：正文下方显示「已编辑」（头部右侧有订阅按钮，放不下）。</summary>
    public bool IsEdited => _post.IsEdited && !IsDeleted;
    [ObservableProperty] public partial string Title { get; private set; }

    // ---- 显示原内容 ----
    private readonly OriginalTextState _orig;
    public string ThingId => _post.Id;

    /// <summary>评论滚动位置键（ScrollMemory / ScrollPositionStore 共用）。</summary>
    public string ScrollKey => "post:" + ThingId;
    public bool IsShowingOriginal => _orig.IsShowingOriginal;
    public Task ToggleOriginalAsync() => _orig.ToggleAsync();
    [RelayCommand] private Task ToggleOriginal() => _orig.ToggleAsync();
    public string TranslateBannerText => IsShowingOriginal ? Loc.T("post.translate.showingOriginal") : Loc.T("post.translate.available");
    public string TranslateBannerAction => Loc.T("post.translate.action");
    public string? Flair { get; }
    public bool HasFlair => !string.IsNullOrEmpty(Flair);
    public string? ImageUrl { get; }
    public bool HasImage => !string.IsNullOrEmpty(ImageUrl);
    public double ImageAspect { get; }
    /// <summary>帖子图片（多图帖 = Gallery），详情页用 MediaPager 左右滑动。</summary>
    public System.Collections.Generic.IList<string> Images => Media.MediaViewerViewModel.ImagesOf(_post);
    /// <summary>顶部轮播：Markdown 帖的图片已在正文里按原位置内联显示，不再在顶部重复一遍。</summary>
    public bool HasImages => !IsDeleted && Images.Count > 0 && Controls.MarkdownView.ExtractImageUrls(Body).Count == 0;

    /// <summary>点正文内联图片：按地址找到它在图集里的位置，打开全屏查看器（左右滑看其余图片）。</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void OpenInlineImage(string? url)
    {
        var i = url is null ? -1 : Images.IndexOf(url);
        if (i >= 0) OpenMedia(i);
    }
    public double MediaAspect => System.Math.Clamp(ImageAspect > 0 ? ImageAspect : 1, 0.8, 2.0);
    [ObservableProperty] public partial int MediaIndex { get; set; }

    /// <summary>点图片：全屏查看器（关闭 / 点评论回到本页）。</summary>
    [RelayCommand]
    private void OpenMedia(int index) =>
        _app.Nav.Push(new Media.MediaViewerViewModel(_app, _post, index, Vote, fromDetail: true));
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBody), nameof(HasImages), nameof(Images))]
    public partial string? Body { get; private set; }
    public bool HasBody => !string.IsNullOrEmpty(Body);
    /// <summary>云湖 contentType==2：正文按 Markdown 渲染（MarkdownView）；false 时原样显示纯文本。</summary>
    [ObservableProperty]
    public partial bool IsMarkdown { get; private set; }
    public VoteViewModel Vote { get; }
    public string CrosspostText { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommentCountText))]
    public partial int CommentCount { get; private set; }

    public string CommentCountText => Format.Count(CommentCount);

    public ObservableCollection<CommentViewModel> VisibleComments { get; } = new();

    // ---- 顶栏 / 横幅 ----
    [ObservableProperty]
    public partial bool ShowTitleInBar { get; set; }

    [ObservableProperty]
    public partial bool ShowTranslateBanner { get; set; } = true;

    [RelayCommand]
    private void DismissTranslate() => ShowTranslateBanner = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubscribeText))]
    public partial bool IsSubscribed { get; set; }

    public string SubscribeText => IsSubscribed ? Loc.T("common.subscribed") : Loc.T("common.subscribe");

    [RelayCommand]
    private async Task ToggleSubscribe()
    {
        var target = !IsSubscribed;
        _subscribeVersion++;
        IsSubscribed = target;
        _post.IsSubscribed = target;   // 同一个 PostDto 被信息流卡片共用，保持一致
        try
        {
            await _app.Data.Communities.SetSubscribedAsync(_post.Subduxiva, target);
            // 已打开的社区页同步按钮态（和 PostEditedMessage 同一套广播）
            WeakReferenceMessenger.Default.Send(new CommunityFollowChangedMessage(_post.Subduxiva, target));
        }
        catch (Exception e) { IsSubscribed = !target; _post.IsSubscribed = !target; _app.ReportError(e); }
    }

    /// <summary>订阅切换的代次：进详情时拉关注态的请求若在用户点按之后才回来，以点按为准，不覆盖。</summary>
    private int _subscribeVersion;

    /// <summary>进详情拉一次板块真实关注态（ba/info 的 isFollowed）：帖子对象里没有关注字段，
    /// ToPost 从不填 IsSubscribed，列表带来的 false 不能信；拉不到就保留原值，不报错。</summary>
    private async Task RefreshSubscribedAsync()
    {
        var version = _subscribeVersion;
        try
        {
            var info = await _app.Data.Communities.GetCommunityAsync(_post.Subduxiva);
            if (version != _subscribeVersion) return;
            IsSubscribed = info.IsSubscribed;
            _post.IsSubscribed = info.IsSubscribed;
        }
        catch { /* 保留列表带来的值 */ }
    }

    [RelayCommand]
    private void Close() => _app.Nav.GoBack();

    /// <summary>头部社区图标 / 名称 → 社区页。</summary>
    [RelayCommand] private void OpenCommunity() => Community.CommunityViewModel.Open(_app, _post.Subduxiva);

    /// <summary>头部作者 → 用户主页（按帖子里的 senderId 查，不走昵称模糊搜）。</summary>
    [RelayCommand]
    private void OpenAuthor()
    {
        if (Author is "" or Loc.DeletedMarker) return;
        Profile.ProfileViewModel.Open(_app, Author, _post.AuthorId, _post.AuthorAvatar);
    }

    /// <summary>顶栏右端头像 → 自己的个人主页（本人 → 切到「你」Tab）。</summary>
    [RelayCommand]
    private void OpenMyProfile() => Profile.ProfileViewModel.Open(_app, _app.CurrentAccount.Name);

    // ---- 搜索评论（顶栏放大镜） ----
    [ObservableProperty] public partial bool IsSearching { get; set; }

    [ObservableProperty] public partial string? SearchQuery { get; set; }

    [ObservableProperty] public partial bool NoSearchResults { get; private set; }

    private System.Threading.CancellationTokenSource? _searchCts;

    [RelayCommand]
    private void StartSearch() => IsSearching = true;

    [RelayCommand]
    private void CancelSearch()
    {
        _searchCts?.Cancel();
        IsSearching = false;
        SearchQuery = null;
        NoSearchResults = false;
        RebuildVisible();
    }

    [RelayCommand] private void ClearSearch() => SearchQuery = null;

    /// <summary>输入停顿 300ms 后调用 IFeedService.SearchCommentsAsync，结果以扁平列表替换评论区。</summary>
    partial void OnSearchQueryChanged(string? value)
    {
        _searchCts?.Cancel();
        if (string.IsNullOrWhiteSpace(value)) { NoSearchResults = false; if (IsSearching) RebuildVisible(); return; }
        var cts = _searchCts = new System.Threading.CancellationTokenSource();
        _ = SearchAsync(value.Trim(), cts.Token);
    }

    private async Task SearchAsync(string q, System.Threading.CancellationToken ct)
    {
        try
        {
            if (AppConfigDelay > 0) await Task.Delay(AppConfigDelay, ct);
            var hits = await _app.Data.Feed.SearchCommentsAsync(_post.Id, q, ct);
            if (ct.IsCancellationRequested) return;
            VisibleComments.Clear();
            foreach (var c in hits) VisibleComments.Add(new CommentViewModel(this, c, 0, null));
            NoSearchResults = hits.Count == 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _app.ReportError(e); }
    }

    /// <summary>搜索防抖（无头截图时为 0）。</summary>
    public static int AppConfigDelay { get; set; } = 300;

    public PostDto Post => _post;

    // ---- 顶栏菜单 / 分享 / 排序 ----
    [RelayCommand]
    private void OpenMenu() => PostActions.OpenMenu(_app, _post, onHidden: () => _app.Nav.GoBack(), orig: this);

    [RelayCommand]
    private void Share() => PostActions.OpenShare(_app, _post);

    [RelayCommand]
    private void Crosspost() => PostActions.Crosspost(_app, _post);

    [RelayCommand]
    private void OpenSort() =>
        _app.Sheets.Show(new CommentSortSheetViewModel(_app.Sheets, CommentSort, key => _ = LoadCommentsAsync(key)));

    /// <summary>评论「⋮」菜单（图四）：上方显示该评论的预览卡片。</summary>
    public void OpenCommentMenu(CommentViewModel c)
    {
        var s = _app.Sheets;
        var ix = _app.Data.Interactions;
        List<MenuItemViewModel> items =
        [
            new(s, "share", "Ph.ShareFat", Loc.T("common.share"), () => _app.Sheets.Show(new ShareSheetViewModel(_app, c.Id, Title, null,
                () => c.IsSaved, () => _ = ToggleCommentSave(c), () => ShareCommentAsPost(c)))),
            new(s, "share-as-post", "Ph.ArrowsClockwise", Loc.T("comment.menu.shareAsPost"), () => ShareCommentAsPost(c)),
            new(s, "save", c.IsSaved ? "Ph.BookmarkSimpleFill" : "Ph.BookmarkSimple", c.IsSaved ? Loc.T("common.unsave") : Loc.T("common.save"), () => _ = ToggleCommentSave(c)),
            new(s, "show-original", "Ph.Translate", c.IsShowingOriginal ? Loc.T("common.showTranslation") : Loc.T("common.showOriginal"), () => _ = c.ToggleOriginalAsync()),
            new(s, "translation", "Ph.GearSix", Loc.T("settings.language"), () => _app.Nav.Push(Settings.SettingsPages.Language(_app))),
            new(s, "follow", c.IsFollowing ? "Ph.BellRinging" : "Ph.Bell", c.IsFollowing ? Loc.T("comment.menu.unfollow") : Loc.T("comment.menu.follow"),
                () => _ = PostActions.ToggleAsync(_app, () => c.IsFollowing, v => c.IsFollowing = v,
                    v => ix.SetFollowingAsync(c.Id, v), Loc.T("comment.menu.followed"), Loc.T("comment.menu.unfollowed"))),
            new(s, "copy-text", "Ph.Copy", Loc.T("common.copyText"), () => _ = _app.CopyAsync(c.Body, Loc.T("common.textCopied"))),
            new(s, "copy-link", "Ph.Link", Loc.T("common.copyLink"), () => _ = PostActions.CopyLinkAsync(_app, c.Id,
                string.IsNullOrEmpty(_post.Permalink) ? null : _post.Permalink.TrimEnd('/') + "/_/" + c.Id)),   // 同服务端 comment permalink
            new(s, "collapse-thread", "Ph.ArrowsIn", Loc.T("comment.menu.collapseThread"), () => { c.Root.IsCollapsed = true; RebuildVisible(); }),
            new(s, "block", "Ph.Prohibit", Loc.T("common.blockAccount"),
                () => _ = PostActions.RunAsync(_app, () => ix.BlockUserAsync(c.Author), Loc.T("common.blocked", c.Author))),
            new(s, "report", "Ph.Flag", Loc.T("common.report"), () => _app.Sheets.Show(new ReportSheetViewModel(_app, c.Id, _post.Subduxiva))),
        ];
        if (c.IsDeleted) items.RemoveAll(i => i.Id is "share" or "share-as-post" or "copy-text" or "show-original" or "block" or "report");
        else if (IsMyComment(c))
        {
            // 作者本人：「编辑」「删除」，不需要屏蔽 / 举报自己
            items.RemoveAll(i => i.Id is "block" or "report");
            items.Insert(0, new(s, "edit", "Ph.PencilSimple", Loc.T("common.edit"), () => OpenCommentEditor(c)));
            items.Add(new(s, "delete", "Ph.Trash", Loc.T("common.delete"), () => ConfirmDeleteComment(c)));
        }
        else if (IsMyPost)
        {
            // 自己的帖子下，别人的评论：也给删除入口，走同一条 comment/delete；帖主有没有这个权限由服务端判，
            // 云湖文档与 Murexide 里都没写明（Murexide 里根本没有删评论的调用），被拒时显示服务端原话。
            items.Add(new(s, "delete", "Ph.Trash", Loc.T("common.delete"), () => ConfirmDeleteComment(c)));
        }
        if (!c.IsDeleted && !c.IsApp && ModeratorRoles.IsMod(_post.Subduxiva))
        {
            // 版主：POST /comments/{id}/mod（评论只支持 approve / remove / dismiss_reports）
            items.Add(new(s, "mod-approve", "Ph.ShieldCheck", Loc.T("common.approve"), () => _ = ModCommentAsync(c, ModActions.Approve, Loc.T("comment.mod.approved"))));
            items.Add(new(s, "mod-remove", "Ph.XCircle", Loc.T("common.remove"),
                () => _app.Sheets.Show(new ConfirmSheetViewModel(_app, Loc.T("comment.mod.removeTitle"), Loc.T("comment.mod.removeDesc"), Loc.T("common.remove"),
                    () => _ = ModCommentAsync(c, ModActions.Remove, Loc.T("comment.mod.removed"), notify: true)))));
        }
        _app.Sheets.Show(new ActionMenuSheetViewModel(items, c));
    }

    /// <summary>当前用户是不是评论作者：服务端 viewer_is_author，或作者名等于当前账户。
    /// 名字要比两处——会话账户名与 GetMeAsync 解析到的真实昵称（旧会话存的可能是邮箱/手机号回落名，
    /// 只比 CurrentAccount.Name 会把本人误判成别人，菜单里就不见「删除」）。</summary>
    public bool IsMyComment(CommentViewModel c) =>
        !c.IsDeleted && !c.IsApp && (c.IsMine || IsOwnName(c.Author));

    private bool IsOwnName(string name) =>
        !string.IsNullOrEmpty(name) &&
        (string.Equals(name, _app.CurrentAccount.Name, StringComparison.OrdinalIgnoreCase) ||
         _app.Data.Accounts.IsMe(name));

    /// <summary>这篇帖子是不是本人发的（同 IsMyComment 的双名比对）：自己的帖子下，别人的评论也给删除入口，服务端再判权限。</summary>
    public bool IsMyPost => _post.IsMine || IsOwnName(_post.Author);

    /// <summary>「编辑」：评论编辑器预填原文，提交 PATCH /comments/{id}，原位更新正文并显示「• 已编辑」。</summary>
    public void OpenCommentEditor(CommentViewModel c) =>
        _app.Sheets.Show(new CommentComposerViewModel(Loc.T("comment.editing"), Title, text => _ = SaveCommentEditAsync(c, text)) { App = _app, Text = c.Body });

    private async Task SaveCommentEditAsync(CommentViewModel c, string text)
    {
        CommentDto dto;
        try { dto = await _app.Data.Interactions.UpdateCommentAsync(c.Id, text); }
        catch (Exception e) { _app.ReportError(e); return; }
        c.ApplyEdit(dto.Body);
        _app.Sheets.Close();
        _app.Toast(Loc.T("comment.updated"));
    }

    /// <summary>「删除」：确认 → DELETE /comments/{id} → 评论留在原位显示「[已删除]」，回复保留（同 Reddit）。</summary>
    private async Task ModCommentAsync(CommentViewModel c, string action, string done, bool notify = false)
    {
        try { await _app.Data.Moderation.ModerateCommentAsync(c.Id, new ModActionRequest(action, NotifyAuthor: notify)); _app.Toast(done); }
        catch (Exception e) { _app.ReportError(e); }
    }

    public void ConfirmDeleteComment(CommentViewModel c) =>
        _app.Sheets.Show(new ConfirmSheetViewModel(_app, Loc.T("comment.deleteTitle"), Loc.T("comment.deleteDesc"), Loc.T("common.delete"), () => _ = DeleteCommentAsync(c)));

    private async Task DeleteCommentAsync(CommentViewModel c)
    {
        // 本地刚拼的评论还没有服务端 id（Id "0"）：别拿 0 去调接口，先重拉一次拿到真 id 再删
        if (!long.TryParse(c.Id, out var n) || n <= 0) { _ = LoadCommentsAsync(); return; }
        try { await _app.Data.Interactions.DeleteCommentAsync(c.Id); }
        catch (Exception e) { _app.ReportError(e); return; }
        c.MarkDeleted();
        _app.Toast(Loc.T("comment.deleted"));
    }

    private Task ToggleCommentSave(CommentViewModel c) =>
        PostActions.ToggleAsync(_app, () => c.IsSaved, v => c.IsSaved = v,
            v => _app.Data.Interactions.SetSavedAsync(c.Id, v), Loc.T("common.saved"), Loc.T("common.unsaved"));

    /// <summary>「分享为帖子」：引用这条评论，跳到发帖页。</summary>
    public void ShareCommentAsPost(CommentViewModel c) =>
        _app.Nav.Push(new Compose.CreatePostViewModel(_app, attachment: Compose.ComposeAttachment.FromComment(c, _post)));

    // ---- 评论 ----
    public void RebuildVisible()
    {
        VisibleComments.Clear();
        void Walk(IEnumerable<CommentViewModel> nodes)
        {
            foreach (var n in nodes)
            {
                VisibleComments.Add(n);
                if (!n.IsCollapsed) Walk(n.Children);
            }
        }
        Walk(_roots);
    }

    [RelayCommand]
    private void JoinConversation() => OpenComposer(null);

    public void OpenComposer(CommentViewModel? replyTo)
    {
        if (_app.BlockedByIncognito()) return;
        var composer = replyTo is null
            ? new CommentComposerViewModel(Loc.T("comment.commenting"), Title, text => _ = SubmitAsync(text, null)) { App = _app }
            : new CommentComposerViewModel(Loc.T("comment.replying"), replyTo.Author, text => _ = SubmitAsync(text, replyTo)) { App = _app };
        _app.Sheets.Show(composer);
    }

    /// <summary>提交到 IInteractionService.SubmitCommentAsync，用服务器返回的评论插入列表。</summary>
    private async Task SubmitAsync(string text, CommentViewModel? parent)
    {
        CommentDto dto;
        try { dto = await _app.Data.Interactions.SubmitCommentAsync(_post.Id, parent?.Id, text); }
        catch (Exception e) { _app.ReportError(e); return; }

        if (parent is null)
        {
            // 新的一级评论放在置顶的 AutoModerator 后面
            var c = new CommentViewModel(this, dto, 0, null);
            var at = _roots.Count > 0 && _roots[0].IsApp ? 1 : 0;
            _roots.Insert(at, c);
        }
        else
        {
            parent.IsCollapsed = false;
            parent.Children.Insert(0, new CommentViewModel(this, dto, parent.Depth + 1, parent));
        }
        CommentCount++;
        RebuildVisible();
        _app.Sheets.Close();
        // 服务端没回新评论对象时本地拼的那条没有服务端 id（Id "0"）：重拉一次拿到真 id，不然它永远删不掉、改不了
        if (dto.Id == "0") _ = LoadCommentsAsync();
    }
}
