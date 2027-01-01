using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System;
using Avalonia.Media;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.Services.Data.Http;

namespace Ynhuit.ViewModels.Post;

/// <summary>帖子详情：帖子正文 + 扁平化评论树 + 底部「加入对话」编辑器。</summary>
public partial class PostDetailViewModel : ViewModelBase, IOriginalToggle
{
    private readonly AppServices _app;
    private readonly PostDto _post;
    private List<CommentViewModel> _roots;
    /// <summary>本地刚提交、还没在服务端列表里确认到的评论（dto.Id == "0" 的那条）存在
    /// <see cref="AppServices.PendingComments"/> 里（按 postId，跨帖子详情页存活）：退出帖子重进后
    /// 10 分钟内、服务端列表还没收录时仍显示“发送中”；超过 10 分钟未确认的由 MergePendingComments 丢弃。
    /// 2026-12-09 之前是本 VM 的实例字段，退出即丢——用户真机：刚发时能显示，退出重进马上没了。</summary>
    /// <summary>pending 延迟重试的代次：新提交会开新一轮重试，旧一轮直接停，避免多轮重试叠加。</summary>
    private int _pendingGeneration;

    public PostDetailViewModel(AppServices app, PostDto post, string? targetCommentId = null)
    {
        _app = app;
        _post = post;
        Services.HistoryStore.Record(new Services.HistoryEntry
        {
            PostId = post.Id, Title = post.Title,
            Board = post.HasKnownBoard ? "v/" + post.Subynhuit : "",
            Author = post.Author, ImageUrl = post.Image,
        });
        TargetCommentId = targetCommentId;
        Subynhuit = post.HasKnownBoard ? "v/" + post.Subynhuit : "";
        SubynhuitBrush = SolidColorBrush.Parse(post.SubynhuitColor ?? "#8BA2AD");
        Author = post.Author;
        Title = Loc.D(post.Title);
        ImageUrl = post.Image;
        ImageAspect = post.ImageAspect;
        Quoted = new QuotedPostViewModel(app);
        Quoted.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(QuotedParent)); OnPropertyChanged(nameof(HasCrosspost));
            OnPropertyChanged(nameof(CrosspostMeta)); OnPropertyChanged(nameof(CrosspostStats));
            OnPropertyChanged(nameof(HasCrosspostThumb)); OnPropertyChanged(nameof(CrosspostTitleText));
        };
        Body = post.BodyNoFlair;
        Quoted.Update(post.Id, Body, post.CrosspostParent);
        Quoted.EnsureLoaded();
        RefreshBodySegments();   // 正文切段：仓库小卡原地渲染（只详情页；信息流卡片不抽）
        IsMarkdown = post.IsMarkdown;
        _orig = new OriginalTextState(app, post.Id, post.Title, post.BodyNoFlair, (t, b) => { Title = t ?? ""; Body = b; OnPropertyChanged(nameof(IsShowingOriginal)); OnPropertyChanged(nameof(TranslateBannerText)); });
        Vote = new VoteViewModel(post.Score, VoteViewModel.FromDir(post.MyVote),
            d => { post.MyVote = d; post.Score = Vote.Score; app.Vote(post.Id, d); }, post.Id);
        // 先读可信缓存（关注列表/ba/info/广播），避免已订阅进详情先闪白色「订阅」；
        // 下面仍拉一次 ba/info 校准。
        IsSubscribed = BoardFollowState.TryGet(post.BaId, post.Subynhuit) ?? post.IsSubscribed;
        // 真主板块（baId=0）/名字未查到：不拉订阅态、不显示板块行；补拉到真名再拉（OnBoardResolved）
        if (ShowBoard) _ = RefreshSubscribedAsync();   // 列表带来的关注态不可信（ToPost 从不填），进详情拉一次真实值
        _ = RefreshFullPostAsync();     // 列表接口的 content 只是“部分预览”（文档原话），进详情拉一次全文
        CommentCount = post.CommentCount;
        CrosspostText = Format.Count(post.CrosspostCount);
        _roots = post.Comments.Select(c => new CommentViewModel(this, c, 0, null)).ToList();
        RebuildVisible();
        _ = LoadCommentsAsync();
        if (ShowBoard) _ = ModeratorRoles.EnsureAsync(app, post.Subynhuit);   // 版主工具（⋯ 菜单）；默认主板块无版主可查
        var bus = CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default;
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostDetailViewModel, PostEditedMessage>(bus, this, (r, m) => r.OnPostEdited(m.Post));
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostDetailViewModel, PostDeletedMessage>(bus, this, (r, m) => r.OnPostDeleted(m.PostId));
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostDetailViewModel, PostVoteChangedMessage>(bus, this, (r, m) =>
        {
            if (m.PostId != r._post.Id) return;
            r._post.MyVote = m.Dir;
            r._post.Score = m.Score;
            if (!ReferenceEquals(m.Source, r.Vote)) r.Vote.SyncFrom(m.Dir, m.Score);
        });
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostDetailViewModel, BoardResolvedMessage>(bus, this, (r, m) => r.OnBoardResolved(m));
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostDetailViewModel, CommunityFollowChangedMessage>(bus, this, (r, m) =>
        {
            if (!string.Equals(m.Community, r._post.Subynhuit, StringComparison.OrdinalIgnoreCase)) return;
            r._subscribeVersion++;   // 外部关注态为准，迟到的进详情拉取不覆盖
            r.IsSubscribed = m.Subscribed;
            r._post.IsSubscribed = m.Subscribed;
        });
        var weakSelf = new WeakReference<PostDetailViewModel>(this);
        UserSettings.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UserSettings.ShowTranslateBanner) && weakSelf.TryGetTarget(out var vm))
                vm.OnPropertyChanged(nameof(ShowTranslateBanner));
        };
        _app.CurrentAccountChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(MeAvatar));
            OnPropertyChanged(nameof(HasMeAvatar));
            OnPropertyChanged(nameof(MeInitial));
            OnPropertyChanged(nameof(MeAvatarBrush));
        };
        // 板块载体帖（规则/介绍/置顶索引）不进普通详情：深链/通知点到合格载体，
        // 规则/介绍改跳板块详情对应区，置顶索引跳板块主页（置顶区在那）。
        // 成员伪造的带符帖作者校验不过，照常当普通帖打开。
        if (post.Carrier is not null)
            _ = RedirectIfCarrierAsync();
    }

    private async Task RedirectIfCarrierAsync()
    {
        try
        {
            if (!await _app.Data.Communities.IsAuthorizedCarrierAsync(_post)) return;
            var info = _post.BaId is > 0
                ? await _app.Data.Communities.GetCommunityByIdAsync(_post.BaId.Value.ToString())
                : await _app.Data.Communities.GetCommunityAsync(_post.Subynhuit);
            // 等本页真正进栈再 Replace（构造时调用方还没 Push 的路径不少）
            for (var i = 0; i < 20 && !ReferenceEquals(_app.Nav.Current, this); i++)
                await Task.Delay(100);
            if (ReferenceEquals(_app.Nav.Current, this))
                _app.Nav.Replace(_post.Carrier is { Type: BoardCarrierType.Essence }
                    ? new Community.CommunityViewModel(_app, info)
                    : new Community.CommunityAboutViewModel(_app, info));
        }
        catch { /* 跳转失败就留在详情，不白屏 */ }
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
        Body = _post.BodyNoFlair;
        IsMarkdown = _post.IsMarkdown;
        OnPropertyChanged(nameof(SubynhuitIcon));
        OnPropertyChanged(nameof(HasSubynhuitIcon));
        OnPropertyChanged(nameof(SubynhuitInitial));
        OnPropertyChanged(nameof(AuthorAvatar));
        OnPropertyChanged(nameof(HasAuthorAvatar));
        OnPropertyChanged(nameof(AuthorAvatarBrush));
        OnPropertyChanged(nameof(IsEdited));
        NotifyFlair();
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
        // 提交后消失 bug：服务端列表当时可能还没收入刚发的评论——pending 的那条要合并回来留着，
        // 而不是被整页替换抹掉；已在列表里找到服务端版的就换真身（带真 id）。
        // pending 存在 AppServices 级存储里（按 postId）：退出重进新建 VM 也能取到，不会丢。
        var pending = _app.PendingComments.Take(_post.Id, DateTimeOffset.UtcNow);
        var merged = YunhuMappers.MergePendingComments(list, pending, DateTimeOffset.UtcNow);
        _app.PendingComments.Set(_post.Id, merged.Unconfirmed);
        _roots = merged.Roots.Select(c => new CommentViewModel(this, c, 0, null)).ToList();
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

    [ObservableProperty] public partial string Subynhuit { get; private set; } = "";
    /// <summary>是否显示板块头部（头像 + v/名字 + 订阅按钮）：真主板块（baId=0）与板块名
    /// 还没查到时都不显示，只留作者行；补拉到真名回填后出现。Mock/原生/CX 有名字照旧显示。</summary>
    public bool ShowBoard => _post.HasKnownBoard;
    [ObservableProperty] public partial IBrush SubynhuitBrush { get; private set; } = Brushes.Transparent;

    /// <summary>板块名补拉到真名：回填头部并补拉订阅态/版主判断。</summary>
    private void OnBoardResolved(BoardResolvedMessage m)
    {
        if (_post.BaId != m.BaId) return;
        var wasShowing = ShowBoard;
        _post.Subynhuit = m.Name;
        if (!string.IsNullOrEmpty(m.Avatar)) _post.SubynhuitIcon = m.Avatar;
        _post.SubynhuitColor = ServerMappers.AvatarColor(m.Name);
        SyncBoardHeader();
        if (!wasShowing && ShowBoard)
        {
            _ = RefreshSubscribedAsync();
            _ = ModeratorRoles.EnsureAsync(_app, _post.Subynhuit);
        }
    }

    private void SyncBoardHeader()
    {
        Subynhuit = _post.HasKnownBoard ? "v/" + _post.Subynhuit : "";
        SubynhuitBrush = SolidColorBrush.Parse(_post.SubynhuitColor ?? "#8BA2AD");
        OnPropertyChanged(nameof(ShowBoard));
        OnPropertyChanged(nameof(SubynhuitIcon));
        OnPropertyChanged(nameof(HasSubynhuitIcon));
        OnPropertyChanged(nameof(SubynhuitInitial));
    }
    /// <summary>社区头像：详情页头部的社区图标。没有时显示社区名首字母色块。</summary>
    public string? SubynhuitIcon => _post.SubynhuitIcon;
    public bool HasSubynhuitIcon => !string.IsNullOrEmpty(SubynhuitIcon);
    public string SubynhuitInitial => _post.Subynhuit.Length == 0 ? "?" : _post.Subynhuit[..1].ToUpperInvariant();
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
    public string AuthorText => Author == Loc.DeletedMarker ? Loc.T("common.deleted") : Author;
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
    /// <summary>标识胶囊（标题下，全文换行显示）：正文头零宽载体解码；全文重拉后可能才解得出，刷新时通知。</summary>
    public string? Flair => _post.EffectiveFlair?.Text;
    public bool HasFlair => _post.EffectiveFlair is not null;
    public Avalonia.Media.IBrush FlairBrush => _post.EffectiveFlair is { } f
        ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(f.R, f.G, f.B)) : Avalonia.Media.Brushes.Transparent;
    public Avalonia.Media.IBrush FlairForeground => _post.EffectiveFlair is { } f && Services.FlairCodec.PreferDarkText(f.R, f.G, f.B)
        ? Avalonia.Media.Brushes.Black : Avalonia.Media.Brushes.White;
    private void NotifyFlair()
    {
        OnPropertyChanged(nameof(Flair)); OnPropertyChanged(nameof(HasFlair));
        OnPropertyChanged(nameof(FlairBrush)); OnPropertyChanged(nameof(FlairForeground));
    }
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

    /// <summary>点正文/评论里的云湖内部深链：yunhu://post-detail?id=... 跳帖子详情（视频帖进视频页），
    /// yunhu://alley-detail?id=... 跳板块主页；其他 yunhu:// 链接暂时不处理。
    /// http(s) 链接不走这里，MarkdownView 自己走系统浏览器。</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private Task OpenBodyLink(string? url) => OpenBodyLinkAsync(url);

    internal async Task OpenBodyLinkAsync(string? url)
    {
        if (TryGetYunhuAlleyId(url) is { } baId)
        {
            Ynhuit.ViewModels.Community.CommunityViewModel.OpenById(_app, baId);
            return;
        }
        var id = TryGetYunhuPostId(url);
        if (id is null) return;
        PostDto post;
        try { post = await _app.Data.Feed.GetPostAsync(id); }
        catch (Exception e) { _app.ReportError(e); return; }
        if (post.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, post));
        else _app.Nav.Push(new Post.PostDetailViewModel(_app, post, null));
    }

    /// <summary>yunhu://post-detail?id=...（或 ?i=...）里的帖子 id；不是帖子深链返回 null。搜索结果页的 AI 总结链接也用它。</summary>
    public static string? TryGetYunhuPostId(string? url) => TryGetYunhuId(url, "yunhu://post-detail");

    /// <summary>yunhu://alley-detail?id=... 里的板块 id；不是板块深链返回 null。</summary>
    public static string? TryGetYunhuAlleyId(string? url) => TryGetYunhuId(url, "yunhu://alley-detail");

    private static string? TryGetYunhuId(string? url, string prefix)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var q = url.IndexOf('?');
        if (q < 0) return null;
        foreach (var part in url[(q + 1)..].Split('&'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            if (kv[0] is "id" or "i" && !string.IsNullOrWhiteSpace(kv[1]))
                return Uri.UnescapeDataString(kv[1]);
        }
        return null;
    }
    public double MediaAspect => System.Math.Clamp(ImageAspect > 0 ? ImageAspect : 4.0 / 3, 9.0 / 16, 2.4);
    [ObservableProperty] public partial int MediaIndex { get; set; }

    /// <summary>点图片：全屏查看器（关闭 / 点评论回到本页）。</summary>
    [RelayCommand]
    private void OpenMedia(int index) =>
        _app.Nav.Push(new Media.MediaViewerViewModel(_app, _post, index, Vote, fromDetail: true));
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBody), nameof(HasImages), nameof(Images), nameof(DisplayBody), nameof(VideoEmbeds), nameof(HasVideoEmbeds), nameof(MusicEmbeds), nameof(HasMusicEmbeds), nameof(HasDisplayBody), nameof(HasBodySegments))]
    public partial string? Body { get; private set; }
    /// <summary>正文变化（拉到全文/编辑/翻译切换）时重新解析引用链接与仓库链接、重建正文段落。</summary>
    partial void OnBodyChanged(string? value)
    {
        if (Quoted is null) return;   // 构造早期 Body 先于 Quoted 就绪时跳过（构造里会显式 Update）
        Quoted.Update(_post.Id, value, _post.CrosspostParent);
        Quoted.EnsureLoaded();
        RefreshBodySegments();
    }
    public bool HasBody => !string.IsNullOrEmpty(Body);
    /// <summary>展示用正文：引用帖子链接已抽掉（改走引用微卡）、视频链接已抽掉（改走视频卡片）、
    /// 仓库链接已抽掉（改走仓库小卡，只详情页），多余空行压掉；复制正文走 RawBody（原链保留）。</summary>
    public string? DisplayBody => DocEmbedParser.StripEmbeds(
        _repoBody.DisplayBody(_videoBody.DisplayBody(_musicBody.DisplayBody(_postLinkBody.DisplayBody(Body, _post.Id)))));
    private readonly PostLinkBodyCache _postLinkBody = new();
    private readonly RepoBodyCache _repoBody = new();

    // ---- 正文切段（仓库小卡原地渲染，2026-12-13 用户纠正：卡片出现在链接原本位置） ----
    /// <summary>正文段落：BodyTextSegmentViewModel（Markdown 文本段）与 RepoCardViewModel（仓库小卡）
    /// 按正文顺序交替。抽取顺序不变：先引用帖子链接、再视频链接、最后按仓库链接位置切段；
    /// 视频卡/引用微卡仍在正文下方原位。同一仓库多次出现每处都出卡，元数据走缓存不重复拉。</summary>
    public ObservableCollection<object> BodySegments { get; } = new();
    public bool HasBodySegments => BodySegments.Count > 0;

    /// <summary>按当前正文重建段落：已有同仓库的卡复用（元数据不重拉），文本段相同则不重建整表。</summary>
    private void RefreshBodySegments()
    {
        var stripped = _videoBody.DisplayBody(_musicBody.DisplayBody(_postLinkBody.DisplayBody(Body, _post.Id)));
        // 脚注预处理必须在仓库切段之前做全正文：引用和定义可能落在不同文本段，
        // 单段内收集定义会断。预处理后引用已编号成上标标记，脚注区作为独立段拼到正文末尾。
        var footnotes = MarkdownFootnotes.Process(stripped);
        // 文档嵌入 %[平台](链接) 先切（原地渲染），文本块再按仓库链接切段；两类卡都出现在作者写它的位置。
        var docSegments = DocEmbedParser.SplitSegments(footnotes.Body);
        // 旧卡按 key 排队复用：同一仓库/文档多处出现时每处一张卡，复用池逐张取。
        var pool = new Dictionary<string, Queue<RepoCardViewModel>>();
        foreach (var item in BodySegments.OfType<RepoCardViewModel>())
        {
            if (!pool.TryGetValue(item.Key, out var q)) pool[item.Key] = q = new Queue<RepoCardViewModel>();
            q.Enqueue(item);
        }
        var docPool = new Dictionary<string, Queue<DocCardViewModel>>();
        foreach (var item in BodySegments.OfType<DocCardViewModel>())
        {
            if (!docPool.TryGetValue(item.Key, out var q)) docPool[item.Key] = q = new Queue<DocCardViewModel>();
            q.Enqueue(item);
        }
        var keep = new List<object>();
        foreach (var docSeg in docSegments)
        {
            if (docSeg is DocCardSegment dc)
            {
                var docCard = docPool.TryGetValue(dc.Embed.Key, out var dq) && dq.Count > 0
                    ? dq.Dequeue()
                    : new DocCardViewModel(_app, dc.Embed);
                keep.Add(docCard);
                docCard.EnsureLoaded();
                continue;
            }
            foreach (var seg in _repoBody.Segments(((DocTextSegment)docSeg).Text))
            {
                switch (seg)
                {
                    case RepoTextSegment t:
                        keep.Add(new BodyTextSegmentViewModel(t.Text));
                        break;
                    case RepoCardSegment c:
                        var card = pool.TryGetValue(c.Embed.Key, out var q) && q.Count > 0
                            ? q.Dequeue()
                            : new RepoCardViewModel(_app, c.Embed);
                        keep.Add(card);
                        card.EnsureLoaded();
                        break;
                }
            }
        }
        if (footnotes.HasFootnotes)
            keep.Add(new BodyFootnoteSegmentViewModel(footnotes.Footnotes));
        if (keep.Count == BodySegments.Count && keep.Zip(BodySegments).All(p => SegmentEquals(p.First, p.Second))) return;
        BodySegments.Clear();
        foreach (var item in keep) BodySegments.Add(item);
        OnPropertyChanged(nameof(HasBodySegments));
        OnPropertyChanged(nameof(HasDisplayBody));

        static bool SegmentEquals(object a, object b) => (a, b) switch
        {
            (BodyTextSegmentViewModel x, BodyTextSegmentViewModel y) => x.Text == y.Text,
            (BodyFootnoteSegmentViewModel x, BodyFootnoteSegmentViewModel y) =>
                x.Footnotes.Count == y.Footnotes.Count &&
                x.Footnotes.Zip(y.Footnotes).All(p => p.First.Number == p.Second.Number && p.First.Content == p.Second.Content),
            _ => ReferenceEquals(a, b),
        };
    }

    // ---- 转载/引用微卡（与信息流卡片同款，正文下方、操作栏上方） ----
    public QuotedPostViewModel Quoted { get; }
    /// <summary>引用微卡摘要（不叫 Crosspost：详情页已有 Crosspost 转载命令）。</summary>
    public CrosspostParent? QuotedParent => Quoted.Crosspost;
    public bool HasCrosspost => Quoted.HasCrosspost;
    public string CrosspostMeta => Quoted.CrosspostMeta;
    public string CrosspostStats => Quoted.CrosspostStats;
    public bool HasCrosspostThumb => Quoted.HasCrosspostThumb;
    public string CrosspostTitleText => Quoted.CrosspostTitleText;

    /// <summary>点引用微卡：打开原帖（与正文深链 OpenBodyLink 同一跳转）。</summary>
    [RelayCommand]
    private Task OpenCrosspost() => Quoted.OpenCrosspostCommand.ExecuteAsync(null);
    /// <summary>正文里的视频嵌入（视频卡片的数据源）。</summary>
    public System.Collections.Generic.IReadOnlyList<VideoEmbed> VideoEmbeds => _videoBody.Embeds(_musicBody.DisplayBody(Body));
    public bool HasVideoEmbeds => VideoEmbeds.Count > 0;
    public System.Collections.Generic.IReadOnlyList<MusicEmbed> MusicEmbeds => _musicBody.Embeds(Body);
    public bool HasMusicEmbeds => MusicEmbeds.Count > 0;
    private readonly MusicBodyCache _musicBody = new();

    // ---- 胶囊播放栏（评论框上方）：点音乐卡播放进栏，下一首按正文顺序循环 ----
    [ObservableProperty] public partial MusicEmbed? NowPlayingMusic { get; private set; }
    public bool HasNowPlayingMusic => NowPlayingMusic is not null;
    partial void OnNowPlayingMusicChanged(MusicEmbed? value) => OnPropertyChanged(nameof(HasNowPlayingMusic));

    [RelayCommand]
    private void PlayMusic(MusicEmbed? embed)
    {
        if (embed is not null) NowPlayingMusic = embed;
    }

    [RelayCommand]
    private void NextMusic()
    {
        var list = MusicEmbeds;
        if (list.Count == 0) return;
        var i = NowPlayingMusic is null ? -1 : System.Linq.Enumerable.ToList(list).IndexOf(NowPlayingMusic);
        NowPlayingMusic = list[(i + 1) % list.Count];
    }

    [RelayCommand]
    private void CloseMusic() => NowPlayingMusic = null;
    /// <summary>正文区是否显示：有段落即显示（正文只有仓库链接时 DisplayBody 为空，但小卡段还在）。</summary>
    public bool HasDisplayBody => HasBodySegments || !string.IsNullOrEmpty(DisplayBody);
    private readonly VideoBodyCache _videoBody = new();
    /// <summary>视频卡片“外部打开”（参数 = 原视频链接）：走 AppServices.OpenUrl（按“打开链接”设置）。</summary>
    [RelayCommand]
    private void OpenVideoExternal(string? url)
    {
        if (!string.IsNullOrEmpty(url)) _app.OpenUrlExternal(url); // 视频已定义链接：原处理外部打开
    }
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

    /// <summary>本页手动关掉横幅（只管这一页；全局开关在设置 › 语言和翻译 › 显示翻译横幅）。</summary>
    private bool _translateBannerDismissed;

    /// <summary>「可提供翻译」横幅显隐：全局开关开且本页没手动关才显示。设置里切换即时生效（弱引用订阅，不拖住已关闭的详情页）。</summary>
    public bool ShowTranslateBanner => !_translateBannerDismissed && UserSettings.Current.ShowTranslateBanner;

    [RelayCommand]
    private void DismissTranslate()
    {
        _translateBannerDismissed = true;
        OnPropertyChanged(nameof(ShowTranslateBanner));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubscribeText))]
    public partial bool IsSubscribed { get; set; }

    public string SubscribeText => IsSubscribed ? Loc.T("common.subscribed") : Loc.T("common.subscribe");

    [RelayCommand]
    private async Task ToggleSubscribe()
    {
        if (!ShowBoard) return;   // 默认主板块无订阅（按钮已隐藏，这里防命令被别处触发）
        var target = !IsSubscribed;
        _subscribeVersion++;
        IsSubscribed = target;
        _post.IsSubscribed = target;   // 同一个 PostDto 被信息流卡片共用，保持一致
        // 即时同步：不等接口回来就广播，社区页/搜索行/全部社区列表立刻跟上
        WeakReferenceMessenger.Default.Send(new CommunityFollowChangedMessage(_post.Subynhuit, target));
        try
        {
            await _app.Data.Communities.SetSubscribedAsync(_post.Subynhuit, target);
            _app.NotifyCommunitiesChanged();   // 抽屉「你的社区」即时刷新
        }
        catch (Exception e)
        {
            IsSubscribed = !target;
            _post.IsSubscribed = !target;
            WeakReferenceMessenger.Default.Send(new CommunityFollowChangedMessage(_post.Subynhuit, !target));
            _app.ReportError(e);
        }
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
            var info = _post.BaId is > 0
                ? await _app.Data.Communities.GetCommunityByIdAsync(_post.BaId.Value.ToString())
                : await _app.Data.Communities.GetCommunityAsync(_post.Subynhuit);
            if (version != _subscribeVersion) return;
            IsSubscribed = info.IsSubscribed;
            _post.IsSubscribed = info.IsSubscribed;
            BoardFollowState.Note(_post.BaId, _post.Subynhuit, info.IsSubscribed);
            // 拉到的真实关注态也广播，已打开的社区页等立刻对齐
            WeakReferenceMessenger.Default.Send(new CommunityFollowChangedMessage(_post.Subynhuit, info.IsSubscribed));
        }
        catch { /* 保留列表带来的值 */ }
    }

    /// <summary>进详情拉一次全文：列表接口（post-list / post-list-recommend / search）的 content
    /// 只是“部分预览”（社区 API 文档原话），常在半个链接标记中间被截断——MarkdownView 只能把截断后
    /// 的半截标记原样显示，看着就是“正文被截断”。post-detail 给的是全文，列表版先显示，拉到全文后换上；
    /// 拉不到（删帖 / 断网）就静默保留列表版，不报错、不闪白。只换内容字段（标题/正文/图片），
    /// 不动投票与订阅态。</summary>
    private async Task RefreshFullPostAsync()
    {
        if (IsDeleted || string.IsNullOrEmpty(_post.Id)) return;
        PostDto full;
        try { full = await _app.Data.Feed.GetPostAsync(_post.Id); }
        catch { return; }   // 拉不到全文：保留列表版
        if (IsDeleted) return;
        if (string.IsNullOrWhiteSpace(full.Body) || full.BodyNoFlair == Body) { if (!string.IsNullOrWhiteSpace(full.Body)) { PostActions.ApplyEdit(_post, full); SyncBoardHeader(); NotifyFlair(); } return; }
        PostActions.ApplyEdit(_post, full);
        SyncBoardHeader();
        if (!string.IsNullOrWhiteSpace(full.Title)) Title = full.Title;
        Body = _post.BodyNoFlair;
        IsMarkdown = _post.IsMarkdown;
        NotifyFlair();
        _orig.Update(Title, Body);
        OnPropertyChanged(nameof(HasImages));
        OnPropertyChanged(nameof(Images));
    }

    [RelayCommand]
    private void Close() => _app.Nav.GoBack();

    /// <summary>头部社区图标 / 名称 → 社区页。</summary>
    [RelayCommand] private void OpenCommunity()
    {
        if (!ShowBoard) return;   // 真主板块/名字未查到没有板块主页可进
        if (_post.BaId is > 0)
            Community.CommunityViewModel.OpenById(_app, _post.BaId.Value.ToString(), _post.Subynhuit, _post.SubynhuitIcon);
        else
            Community.CommunityViewModel.Open(_app, _post.Subynhuit, new CommunityInfo
            {
                Name = _post.Subynhuit, Icon = _post.SubynhuitIcon,
                IconColor = _post.SubynhuitColor ?? "#8BA2AD", IsSubscribed = IsSubscribed,
            });
    }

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
            new(s, "share", "Ph.ShareFat", Loc.T("common.share"), () => _app.Sheets.Show(new ShareSheetViewModel(_app, Services.Data.AppConfig.Current.UseYunhu ? _post.Id : c.Id, Title, null,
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
                string.IsNullOrEmpty(_post.Permalink) ? Services.PostLinkParser.LinkFor(_post.Id) : _post.Permalink.TrimEnd('/') + "/_/" + c.Id)),   // 云湖评论无独立链接：复制原帖网页链接
            new(s, "collapse-thread", "Ph.ArrowsIn", Loc.T("comment.menu.collapseThread"), () => { c.Root.IsCollapsed = true; RebuildVisible(); }),
            new(s, "block", "Ph.Prohibit", Loc.T("common.blockAccount"),
                () => _ = PostActions.RunAsync(_app, () => ix.BlockUserAsync(c.Author), Loc.T("common.blocked", c.Author))),
            new(s, "report", "Ph.Flag", Loc.T("common.report"), () => _app.Sheets.Show(new ReportSheetViewModel(_app, c.Id, _post.Subynhuit))),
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
            // 自己的帖子下，别人的评论：也给删除入口（云湖模式下删评论暂未开放）；
            items.Add(new(s, "delete", "Ph.Trash", Loc.T("common.delete"), () => ConfirmDeleteComment(c)));
        }
        if (!c.IsDeleted && !c.IsApp && ModeratorRoles.IsMod(_post.Subynhuit))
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

    /// <summary>「删除」：确认 → DELETE /comments/{id} → 评论留在原位显示「[已删除]」，回复保留。</summary>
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
        // 本地评论账本：自己主页评论 Tab 读它（云湖无按用户查评论接口）
        Services.LocalCommentLedger.Record(new Services.LocalCommentLedger.Entry(
            _app.CurrentAccount.Id, _post.Id, _post.Title, _post.Subynhuit, text,
            System.DateTimeOffset.UtcNow.ToUnixTimeSeconds(), dto.Id));
        RebuildVisible();
        _app.Sheets.Close();
        // 服务端没回新评论对象时本地拼的那条没有服务端 id（Id "0"）：记成 pending——之后每次刷新都靠
        // MergePendingComments 把它留住；再约两次延迟重拉等服务端落库，拿到真 id 就换真身。pending 一直
        // 在树里，发完的评论不会闪一下就消失；刷新、切页回来也不会丢（存在 AppServices 级存储里，按 postId）。
        if (dto.Id == "0")
        {
            _app.PendingComments.Add(_post.Id, dto);
            _ = LoadCommentsAsync();
            _ = ReconcilePendingAsync();
        }
    }

    /// <summary>pending 延迟对账：服务端写后读有延迟，刚提交完的列表里可能还没有新评论；3 秒、8 秒后再各拉一次，
    /// 拿到真 id 就把 pending 换成服务端版。pending 为空或已有新提交开新一轮时停。</summary>
    private async Task ReconcilePendingAsync()
    {
        var gen = ++_pendingGeneration;
        await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        if (gen != _pendingGeneration || !_app.PendingComments.Has(_post.Id)) return;
        await LoadCommentsAsync().ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        if (gen != _pendingGeneration || !_app.PendingComments.Has(_post.Id)) return;
        await LoadCommentsAsync().ConfigureAwait(false);
    }
}
