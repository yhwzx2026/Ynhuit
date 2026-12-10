using System;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.ViewModels.Post;

namespace Duxiva.ViewModels.Feed;

/// <summary>信息流 / 社区页里的帖子卡片。点击进入帖子详情。所有文字、图片都来自 PostDto（后端数据）。</summary>
public partial class PostCardViewModel : ViewModelBase, IOriginalToggle
{
    private readonly AppServices _app;
    private readonly PostDto _post;

    public PostCardViewModel(AppServices app, PostDto post, bool showCommunity)
    {
        _app = app;
        _post = post;
        ShowCommunity = showCommunity;
        IsCompact = ContentPrefs.CompactByDefault;          // 设置 › 默认视图
        IsMediaBlurred = ContentPrefs.BlurMedia(post);     // 设置 › 虚化成人图像和媒体
        Header = showCommunity ? "v/" + post.Subduxiva : Loc.D(post.Author);
        FlairBrush = post.Flair == "Question" ? new SolidColorBrush(Color.Parse("#EB001F")) : new SolidColorBrush(Color.Parse("#006CE0"));
        IconBrush = SolidColorBrush.Parse(post.SubduxivaColor ?? "#8BA2AD");
        Vote = new VoteViewModel(post.Score, VoteViewModel.FromDir(post.MyVote), dir => app.Vote(post.Id, dir));
        Title = Loc.D(post.Title);
        Body = post.Body;
        IsMarkdown = post.IsMarkdown;
        _orig = new OriginalTextState(app, post.Id, post.Title, post.Body, (t, b) => { Title = t ?? ""; Body = b; OnPropertyChanged(nameof(IsShowingOriginal)); });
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
        Body = _post.Body;
        IsMarkdown = _post.IsMarkdown;
        OnPropertyChanged(nameof(Age));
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
    public string? Flair => _post.Flair;
    public bool HasFlair => !string.IsNullOrEmpty(Flair);
    public IBrush FlairBrush { get; }
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(HasBody))]
    public partial string? Body { get; private set; }
    /// <summary>正文预览：有图时也显示（Markdown 帖的图在正文里，图交给轮播、文字照常预览）。</summary>
    public bool HasBody => !string.IsNullOrEmpty(Body) && !_post.IsVideo;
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
    public double MediaAspect => Math.Clamp(_post.ImageAspect > 0 ? _post.ImageAspect : 1, 0.8, 2.0);
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial int MediaIndex { get; set; }
    public string DurationText => Format.Duration(TimeSpan.FromSeconds(_post.VideoSeconds));

    /// <summary>社区头像（showCommunity）或作者头像。</summary>
    public string? IconUrl => ShowCommunity ? _post.SubduxivaIcon : _post.AuthorAvatar;
    public bool HasIcon => !string.IsNullOrEmpty(IconUrl);
    public IBrush IconBrush { get; }
    public VoteViewModel Vote { get; }
    public string CommentText => Format.Count(_post.CommentCount);

    /// <summary>「已保存」列表设置：菜单里「取消保存」交给列表（移除卡片 + 撤销）。</summary>
    public Action? Unsave { get; set; }

    /// <summary>信息流列表设置：菜单里「隐藏」交给列表（移除卡片 + 撤销）。</summary>
    public Action? Hide { get; set; }

    [RelayCommand] private void OpenMenu() => PostActions.OpenMenu(_app, _post, where: ShowCommunity ? PostActions.MenuContext.Detail : PostActions.MenuContext.Feed,
        orig: this, unsave: Unsave, hide: Hide);

    /// <summary>卡片头部：首页信息流里是社区（→ 社区页），社区页里是作者（→ 用户主页）。</summary>
    [RelayCommand]
    private void OpenHeader()
    {
        if (ShowCommunity) Community.CommunityViewModel.Open(_app, _post.Subduxiva);
        else Profile.ProfileViewModel.Open(_app, _post.Author, _post.AuthorId, _post.AuthorAvatar);
    }
    [RelayCommand] private void Share() => PostActions.OpenShare(_app, _post);

    /// <summary>点图片：直接打开全屏查看器（从被点的那张开始），不进帖子详情。</summary>
    [RelayCommand]
    private void OpenMedia(int index) =>
        _app.Nav.Push(new Media.MediaViewerViewModel(_app, _post, index, Vote));

    /// <summary>点视频封面：全屏查看器的视频模式（播放 / 暂停 + 进度条）。</summary>
    [RelayCommand]
    private void OpenVideo() => _app.Nav.Push(new Media.MediaViewerViewModel(_app, _post, 0, Vote));

    // ---- 转帖：嵌入的原帖小卡片（PostDto.CrosspostParent；服务端暂无 crosspost_parent，只有 Mock 有） ----
    public CrosspostParent? Crosspost => _post.CrosspostParent;
    public bool HasCrosspost => _post.CrosspostParent is not null;
    public string CrosspostMeta => _post.CrosspostParent is { } x ? $"v/{x.Subduxiva} • {Loc.Age(x.Age)} • m/{x.Author}" : "";
    public string CrosspostStats => _post.CrosspostParent is { } x ? Loc.P("post.votes", x.Score, Format.Count(x.Score)) + " • " + Loc.P("post.comments", x.CommentCount, Format.Count(x.CommentCount)) : "";
    public bool HasCrosspostThumb => !string.IsNullOrEmpty(_post.CrosspostParent?.Thumb);

    /// <summary>点嵌入卡片：打开原帖（GET posts/{id}）。</summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task OpenCrosspost()
    {
        if (_post.CrosspostParent is not { } x) return;
        try
        {
            var orig = await _app.Data.Feed.GetPostAsync(x.Id);
            if (orig.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, orig));
            else _app.Nav.Push(new PostDetailViewModel(_app, orig));
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    [RelayCommand]
    private void Open()
    {
        if (_post.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, _post));
        else _app.Nav.Push(new PostDetailViewModel(_app, _post));
    }
}
