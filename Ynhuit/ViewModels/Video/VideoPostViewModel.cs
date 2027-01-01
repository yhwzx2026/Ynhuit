using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.Services.Video;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.ViewModels.Video;


/// <summary>
/// 全屏视频帖。两种状态：
/// 1) 沉浸播放：顶栏（关闭 / 社区 / 更多）、右侧操作栏、底部作者+标题+进度条、「查看对话」；
/// 2) 对话展开：视频缩到顶部，下方弹出面板（作者、完整正文、广告卡片、评论树、加入对话）。
/// 评论树和评论编辑器直接复用 PostDetailViewModel。
/// </summary>
public partial class VideoPostViewModel : ViewModelBase, IBackHandler, Post.IOriginalToggle
{
    private readonly AppServices _app;
    private readonly PostDto _post;
    private readonly List<string> _frames;

    public VideoPostViewModel(AppServices app, PostDto post, IVideoPlayer? player = null)
    {
        _app = app;
        _post = post;
        Title = post.Title;
        Body = post.Body ?? "";
        _frames = post.VideoFrames ?? new();
        // 真实视频：PostDto.VideoUrl 交给 IVideoPlayer 实现（ExoPlayer / LibVLC）；当前为 Mock 播放器
        Player = player ?? new MockVideoPlayer(TimeSpan.FromSeconds(Math.Max(1, post.VideoSeconds)));
        Player.PropertyChanged += OnPlayerChanged;
        Discussion = new PostDetailViewModel(app, post);
        Vote = Discussion.Vote;
        _ = LoadAdAsync();
        Discussion.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PostDetailViewModel.CommentCountText)) OnPropertyChanged(nameof(CommentText));
        };
    }

    public VideoPostViewModel() : this(new AppServices(), MockCatalog.VideoPost) { }

    public IVideoPlayer Player { get; }
    public PostDetailViewModel Discussion { get; }
    public VoteViewModel Vote { get; }
    /// <summary>帖子内广告（IFeedService.GetPostAdAsync），没有时隐藏卡片。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAd))]
    public partial AdDto? Ad { get; private set; }

    public bool HasAd => Ad is not null;

    private async System.Threading.Tasks.Task LoadAdAsync()
    {
        try { Ad = await _app.Data.Feed.GetPostAdAsync(_post.Id); }
        catch { Ad = null; } // 广告失败不打扰用户
    }

    public string Community => !_post.HasKnownBoard ? _post.Author : "v/" + _post.Subynhuit;
    public string? CommunityIconUrl => _post.SubynhuitIcon;
    public string Author => _post.Author;
    public bool AuthorIsBot => _post.AuthorIsBot;
    public string? AuthorAvatarUrl => _post.AuthorAvatar;
    [ObservableProperty] public partial string Title { get; private set; } = "";
    [ObservableProperty] public partial string Body { get; private set; } = "";

    private Post.OriginalTextState? _orig;
    private Post.OriginalTextState Orig => _orig ??= new Post.OriginalTextState(_app, _post.Id, _post.Title, _post.Body,
        (t, b) => { Title = t ?? ""; Body = b ?? ""; });
    public string ThingId => _post.Id;
    public bool IsShowingOriginal => Orig.IsShowingOriginal;
    public System.Threading.Tasks.Task ToggleOriginalAsync() => Orig.ToggleAsync();
    public double VideoAspect => _post.VideoAspect;

    public string CommentText => Discussion.CommentCountText;
    public string CrosspostText => Format.Count(_post.CrosspostCount);
    public string ShareText => "13";

    // ---- 播放 ----
    public string? FrameUrl => _frames.Count == 0 ? null : _frames[Math.Min(_frames.Count - 1, (int)(Player.Progress * _frames.Count))];
    public bool IsPlaying => Player.IsPlaying;
    public bool IsMuted => Player.IsMuted;
    public string TimeText => Format.Duration(Player.Position);

    /// <summary>进度条双向绑定：拖动即 Seek。</summary>
    public double Progress
    {
        get => Player.Progress;
        set => Player.Seek(value);
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IVideoPlayer.Position):
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(TimeText));
                OnPropertyChanged(nameof(FrameUrl));
                break;
            case nameof(IVideoPlayer.IsPlaying): OnPropertyChanged(nameof(IsPlaying)); break;
            case nameof(IVideoPlayer.IsMuted): OnPropertyChanged(nameof(IsMuted)); break;
        }
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (Player.IsPlaying) Player.Pause(); else Player.Play();
    }

    [RelayCommand]
    private void ToggleMute() => Player.IsMuted = !Player.IsMuted;

    /// <summary>页面显示 / 离开时由 View 调用。设置 › 自动播放媒体 = 从不（或低数据模式）时不自动播放，等用户点播放。</summary>
    public void OnShown() { if (Services.ContentPrefs.Autoplay) Player.Play(); }
    public void OnHidden() => Player.Pause();

    // ---- 对话面板 ----
    [ObservableProperty]
    public partial bool IsConversationOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandText))]
    public partial bool IsBodyExpanded { get; set; } = true;

    public string ExpandText => IsBodyExpanded ? "更少内容" : "更多内容";

    [RelayCommand]
    private void OpenConversation() => IsConversationOpen = true;

    [RelayCommand]
    private void CloseConversation() => IsConversationOpen = false;

    [RelayCommand]
    private void ToggleBody() => IsBodyExpanded = !IsBodyExpanded;

    [RelayCommand]
    private void JoinConversation() => Discussion.OpenComposer(null);

    [RelayCommand]
    private void Close() => _app.Nav.GoBack();

    // ---- 菜单 / 转载 / 分享 / 广告 ----
    [RelayCommand]
    private void OpenMenu() => Post.PostActions.OpenMenu(_app, _post, onHidden: () => _app.Nav.GoBack(), where: Post.PostActions.MenuContext.Video, orig: this);

    [RelayCommand] private void Crosspost() => Post.PostActions.Crosspost(_app, _post);
    [RelayCommand] private void Share() => Post.PostActions.OpenShare(_app, _post);

    [RelayCommand]
    private void OpenAdMenu()
    {
        if (Ad is { } ad) Post.PostActions.OpenAdMenu(_app, ad, onHidden: () => Ad = null);
    }

    public bool HandleBack()
    {
        if (_app.Sheets.IsOpen) { _app.Sheets.Close(); return true; }
        if (IsConversationOpen) { IsConversationOpen = false; return true; }
        return false;
    }
}
