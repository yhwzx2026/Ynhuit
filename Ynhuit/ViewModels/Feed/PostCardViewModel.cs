using System;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.ViewModels.Feed;

/// <summary>信息流 / 社区页里的帖子卡片。点击进入帖子详情。所有文字、图片都来自 PostDto（后端数据）。</summary>
public partial class PostCardViewModel : ViewModelBase, IOriginalToggle
{
    private readonly AppServices _app;
    private readonly PostDto _post;
    /// <summary>调用方原本要不要显示社区（菜单上下文用它，默认主板块改作者头部不改变菜单）。</summary>
    private readonly bool _menuShowCommunity;

    public PostCardViewModel(AppServices app, PostDto post, bool showCommunity)
    {
        _app = app;
        _post = post;
        _menuShowCommunity = showCommunity;
        // 云湖默认主板块（baId=0）：没有真板块，卡片头部不显示板块头像/v/名字，
        // 改走作者头部（和社区页卡片同款：作者头像 + 作者名 + 时间）。
        ShowCommunity = showCommunity && !post.IsDefaultBoard;
        IsCompact = ContentPrefs.CompactByDefault;          // 设置 › 默认视图
        IsMediaBlurred = ContentPrefs.BlurMedia(post);     // 设置 › 虚化成人图像和媒体
        Header = ShowCommunity ? "v/" + post.Subynhuit : Loc.D(post.Author);
        IconBrush = SolidColorBrush.Parse(post.SubynhuitColor ?? "#8BA2AD");
        Vote = new VoteViewModel(post.Score, VoteViewModel.FromDir(post.MyVote), dir => app.Vote(post.Id, dir));
        Title = Loc.D(post.Title);
        Quoted = new QuotedPostViewModel(app);
        Quoted.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Crosspost)); OnPropertyChanged(nameof(HasCrosspost));
            OnPropertyChanged(nameof(CrosspostMeta)); OnPropertyChanged(nameof(CrosspostStats));
            OnPropertyChanged(nameof(HasCrosspostThumb)); OnPropertyChanged(nameof(CrosspostTitleText));
        };
        Body = post.BodyNoFlair;
        Quoted.Update(post.Id, Body, post.CrosspostParent);
        IsMarkdown = post.IsMarkdown;
        _orig = new OriginalTextState(app, post.Id, post.Title, post.BodyNoFlair, (t, b) => { Title = t ?? ""; Body = b; OnPropertyChanged(nameof(IsShowingOriginal)); });
        var bus = CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default;
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostCardViewModel, PostEditedMessage>(bus, this, (r, m) => r.OnEdited(m.Post));
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostCardViewModel, PostDeletedMessage>(bus, this, (r, m) => r.OnDeleted(m.PostId));
    }

    /// <summary>列表设置：帖子被删除时从列表移除这张卡片；没设置（如搜索结果）时卡片显示「[已删除]」。</summary>
    public Action? RemoveFromList { get; set; }

    private void OnEdited(PostDto edited)
    {
        if (edited.Id != _post.Id) return;
        PostActions.ApplyEdit(_post, edited);
        Body = _post.BodyNoFlair;
        Quoted.Update(_post.Id, Body, _post.CrosspostParent);
        Quoted.EnsureLoaded();
        IsMarkdown = _post.IsMarkdown;
        OnPropertyChanged(nameof(Age));
        OnPropertyChanged(nameof(Flair)); OnPropertyChanged(nameof(HasFlair));
        OnPropertyChanged(nameof(FlairBrush)); OnPropertyChanged(nameof(FlairForeground));
        OnPropertyChanged(nameof(ImageUrl)); OnPropertyChanged(nameof(HasImage)); OnPropertyChanged(nameof(ShowImagePager));
        OnPropertyChanged(nameof(Images)); OnPropertyChanged(nameof(ShowCompactThumb));
    }

    private void OnDeleted(string id)
    {
        if (id != _post.Id) return;
        if (RemoveFromList is not null) { RemoveFromList(); return; }
        if (!_post.IsDeleted) PostActions.MarkDeleted(_post);
        Title = Loc.D(_post.Title);
        Body = null;
        OnPropertyChanged(nameof(ImageUrl)); OnPropertyChanged(nameof(HasImage)); OnPropertyChanged(nameof(ShowImagePager));
        OnPropertyChanged(nameof(Images)); OnPropertyChanged(nameof(HasBody));
    }

    private readonly OriginalTextState _orig;
    public string ThingId => _post.Id;
    public bool IsShowingOriginal => _orig.IsShowingOriginal;
    public System.Threading.Tasks.Task ToggleOriginalAsync() => _orig.ToggleAsync();

    /// <summary>紧凑视图：一行标题 + 右侧缩略图（社区页版主栏的视图切换按钮）。</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial bool IsCompact { get; set; }

    /// <summary>紧凑视图右侧缩略图（设置 › 缩略图 = 从不显示 时隐藏）。</summary>
    public bool ShowCompactThumb => HasImage && ContentPrefs.ShowThumbnails;

    /// <summary>NSFW 媒体虚化：图片 / 视频封面模糊 + 「点击查看」遮罩；点一次后本卡片不再虚化。</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial bool IsMediaBlurred { get; private set; }

    [RelayCommand] private void RevealMedia() => IsMediaBlurred = false;

    public PostDto Post => _post;
    public string Id => _post.Id;
    public bool ShowCommunity { get; }
    public string Header { get; }
    /// <summary>作者是 bot：信息行末尾显示 AI 标志。</summary>
    public bool AuthorIsBot => _post.AuthorIsBot;
    public string Initial => Header.Length == 0 ? "?" : (ShowCommunity && Header.Length > 2 ? Header[2..] : Header)[..1].ToUpperInvariant();
    /// <summary>时间；作者改过正文时加「• 已编辑」（服务端 edited_at）。</summary>
    public string Age => _post.IsEdited ? Loc.Age(_post.Age) + Loc.T("common.editedSuffix") : Loc.Age(_post.Age);
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial string Title { get; private set; }
    /// <summary>标识胶囊：正文头零宽载体解码（长标识卡片最多两行截断，全文在详情）。</summary>
    public string? Flair => _post.EffectiveFlair?.Text;
    public bool HasFlair => _post.EffectiveFlair is not null;
    public IBrush FlairBrush => _post.EffectiveFlair is { } f
        ? new SolidColorBrush(Color.FromRgb(f.R, f.G, f.B)) : Brushes.Transparent;
    public IBrush FlairForeground => _post.EffectiveFlair is { } f && FlairCodec.PreferDarkText(f.R, f.G, f.B)
        ? Brushes.Black : Brushes.White;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(HasBody), nameof(DisplayBody), nameof(VideoEmbeds), nameof(HasVideoEmbeds), nameof(HasDisplayBody))]
    public partial string? Body { get; private set; }
    /// <summary>正文预览：有图时也显示（Markdown 帖的图在正文里，图交给轮播、文字照常预览）。</summary>
    public bool HasBody => !string.IsNullOrEmpty(Body) && !_post.IsVideo;
    /// <summary>展示用正文：引用帖子链接已抽掉（改走引用微卡）、视频链接已抽掉（改走视频卡片），
    /// 多余空行压掉；复制正文走 RawBody（原链保留）。</summary>
    public string? DisplayBody => DocEmbedParser.StripEmbeds(Controls.MarkdownView.StripTruncatedTail(
        _videoBody.DisplayBody(_postLinkBody.DisplayBody(Body, _post.Id))));

    // ---- 文档嵌入小卡 %[Notion/FlowUs](链接)：预览摘掉语法，小卡在正文预览下方（同视频卡位置） ----
    public System.Collections.ObjectModel.ObservableCollection<DocCardViewModel> DocCards { get; } = new();
    public bool HasDocCards => DocCards.Count > 0;

    partial void OnBodyChanged(string? value)
    {
        var embeds = DocEmbedParser.Extract(value);
        if (embeds.Count == DocCards.Count
            && System.Linq.Enumerable.Zip(embeds, DocCards, (e, c) => e.Key == c.Key)
                .All(same => same))
            return;
        DocCards.Clear();
        foreach (var embed in embeds) DocCards.Add(new DocCardViewModel(_app, embed, compact: true));
        OnPropertyChanged(nameof(HasDocCards));
    }
    private readonly PostLinkBodyCache _postLinkBody = new();
    /// <summary>正文里的视频嵌入（视频卡片的数据源）。</summary>
    public System.Collections.Generic.IReadOnlyList<VideoEmbed> VideoEmbeds => _videoBody.Embeds(Body);
    public bool HasVideoEmbeds => VideoEmbeds.Count > 0;
    public bool HasDisplayBody => !string.IsNullOrEmpty(DisplayBody);
    private readonly VideoBodyCache _videoBody = new();
    /// <summary>视频卡片“外部打开”（参数 = 原视频链接）：走 AppServices.OpenUrl（按“打开链接”设置）。</summary>
    [RelayCommand]
    private void OpenVideoExternal(string? url)
    {
        if (!string.IsNullOrEmpty(url)) _app.OpenUrlExternal(url); // 视频已定义链接：原处理外部打开
    }
    /// <summary>云湖 contentType==2：卡片预览按 Markdown 渲染。</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial bool IsMarkdown { get; private set; }

    /// <summary>封面图地址：视频帖取第一帧（或后端给的封面），图片帖取图片。</summary>
    public string? ImageUrl => _post.IsVideo ? _post.VideoFrames is { Count: > 0 } f ? f[0] : _post.Image : _post.Image;
    public bool HasImage => !string.IsNullOrEmpty(ImageUrl);
    public bool IsVideo => _post.IsVideo;

    /// <summary>图片帖的全部图片（多图帖 = Gallery，单图 = Image）。</summary>
    public System.Collections.Generic.IList<string> Images => Media.MediaViewerViewModel.ImagesOf(_post);
    /// <summary>非视频且有图：用 MediaPager 显示（单图 / 可左右滑动的多图）。</summary>
    public bool ShowImagePager => HasImage && !IsVideo;
    /// <summary>卡片里图集的宽高比：取首图比例，限制在 4:5 ~ 2:1 之间（太高的竖图裁切）。</summary>
    public double MediaAspect => Math.Clamp(_post.ImageAspect > 0 ? _post.ImageAspect : 4.0 / 3, 0.8, 2.0); // 无元数据按 4:3 估算占位，接近常见图比例，加载后框高锁定不跳
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial int MediaIndex { get; set; }
    public string DurationText => Format.Duration(TimeSpan.FromSeconds(_post.VideoSeconds));

    /// <summary>社区头像（showCommunity）或作者头像。</summary>
    public string? IconUrl => ShowCommunity ? _post.SubynhuitIcon : _post.AuthorAvatar;
    public bool HasIcon => !string.IsNullOrEmpty(IconUrl);
    public IBrush IconBrush { get; }
    public VoteViewModel Vote { get; }
    public string CommentText => Format.Count(_post.CommentCount);

    /// <summary>「已保存」列表设置：菜单里「取消保存」交给列表（移除卡片 + 撤销）。</summary>
    public Action? Unsave { get; set; }

    /// <summary>信息流列表设置：菜单里「隐藏」交给列表（移除卡片 + 撤销）。</summary>
    public Action? Hide { get; set; }

    [RelayCommand] private void OpenMenu() => PostActions.OpenMenu(_app, _post, where: _menuShowCommunity ? PostActions.MenuContext.Detail : PostActions.MenuContext.Feed,
        orig: this, unsave: Unsave, hide: Hide);

    /// <summary>卡片头部：首页信息流里是社区（→ 社区页），社区页里是作者（→ 用户主页）。</summary>
    [RelayCommand]
    private void OpenHeader()
    {
        if (ShowCommunity) Community.CommunityViewModel.Open(_app, _post.Subynhuit);
        else Profile.ProfileViewModel.Open(_app, _post.Author, _post.AuthorId, _post.AuthorAvatar);
    }
    [RelayCommand] private void Share() => PostActions.OpenShare(_app, _post);

    /// <summary>操作栏转载圆钮：直接进转帖发帖页，和分享面板「转载到社区」同一条路径
    /// （PostActions.Crosspost）。注意和 OpenCrosspostCommand 区分：那个是点嵌入卡打开原帖。</summary>
    [RelayCommand] private void CrosspostPost() => PostActions.Crosspost(_app, _post);

    /// <summary>点图片：直接打开全屏查看器（从被点的那张开始），不进帖子详情。</summary>
    [RelayCommand]
    private void OpenMedia(int index) =>
        _app.Nav.Push(new Media.MediaViewerViewModel(_app, _post, index, Vote));

    /// <summary>点视频封面：全屏查看器的视频模式（播放 / 暂停 + 进度条）。</summary>
    [RelayCommand]
    private void OpenVideo() => _app.Nav.Push(new Media.MediaViewerViewModel(_app, _post, 0, Vote));

    // ---- 转帖/引用：嵌入的原帖小卡片。正文裸帖子链接解析出被引用帖后按 id 拉摘要
    // （QuotedPostViewModel，缓存+去重+回收防串卡）；服务端/Mock 给了 CrosspostParent 直接用。 ----
    public QuotedPostViewModel Quoted { get; }
    public CrosspostParent? Crosspost => Quoted.Crosspost;
    public bool HasCrosspost => Quoted.HasCrosspost;
    public string CrosspostMeta => Quoted.CrosspostMeta;
    public string CrosspostStats => Quoted.CrosspostStats;
    public bool HasCrosspostThumb => Quoted.HasCrosspostThumb;
    public string CrosspostTitleText => Quoted.CrosspostTitleText;

    /// <summary>列表预览可能截断、需要补拉全文吗：尾巴是半截图片/链接标记必补；
    /// 有图且正文够长也补（预览可能整齐切在某张图之后，尾图不在预览里、表面看不出来）。</summary>
    public static bool NeedsFullPost(string? body, int imageCount) =>
        !string.IsNullOrEmpty(body) &&
        (Controls.MarkdownView.HasTruncatedTail(body) || (imageCount > 0 && body.Length >= 120)
         // 文档嵌入语法被预览截断（有 %[ 没闭合）也要补全文，不然小卡出不来
         || body.Contains("%[") && DocEmbedParser.Extract(body).Count == 0);

    private bool _fullLoaded;

    /// <summary>视图挂载时触发引用帖拉取 + 可疑卡片补拉全文补图（虚拟化只实例化视口附近卡片，
    /// 不为整页预拉；FullPostCache 去重/限并发/负缓存）。拉到全文后图片全进轮播、预览换全文。</summary>
    public void EnsureQuotedLoaded()
    {
        Quoted.EnsureLoaded();
        foreach (var card in DocCards) card.EnsureLoaded();
        if (_fullLoaded || _post.IsDeleted || _post.IsVideo || string.IsNullOrEmpty(_post.Id)) return;
        if (!NeedsFullPost(Body, Images.Count)) return;
        _fullLoaded = true;
        _ = LoadFullAsync();
    }

    private async System.Threading.Tasks.Task LoadFullAsync()
    {
        var full = await _app.FullPosts.ResolveAsync(_post.Id,
            (pid, ct) => _app.Data.Feed.GetPostAsync(pid, ct));
        if (full is null || _post.IsDeleted) return;
        if (string.IsNullOrWhiteSpace(full.Body) || full.BodyNoFlair == Body) return;
        PostActions.ApplyEdit(_post, full);
        Body = _post.BodyNoFlair;
        Quoted.Update(_post.Id, Body, _post.CrosspostParent);
        IsMarkdown = _post.IsMarkdown;
        OnPropertyChanged(nameof(ImageUrl)); OnPropertyChanged(nameof(HasImage));
        OnPropertyChanged(nameof(ShowImagePager)); OnPropertyChanged(nameof(Images));
        OnPropertyChanged(nameof(ShowCompactThumb)); OnPropertyChanged(nameof(Flair));
        OnPropertyChanged(nameof(HasFlair));
    }

    /// <summary>点嵌入卡片：打开原帖。</summary>
    [RelayCommand]
    private System.Threading.Tasks.Task OpenCrosspost() => Quoted.OpenCrosspostCommand.ExecuteAsync(null);

    [RelayCommand]
    private void Open()
    {
        if (_post.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, _post));
        else _app.Nav.Push(new PostDetailViewModel(_app, _post));
    }
}
