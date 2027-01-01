using System;
using System.Collections.Generic;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.Services.Video;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.ViewModels.Media;

/// <summary>
/// 全屏媒体查看器（黑底）。从信息流卡片 / 帖子详情点图片或视频直接进入。
/// - 图片：同一帖子的所有图片左右滑动翻页，顶部「2/5」，双击 / 捏合缩放、拖动平移，下滑或返回关闭。
/// - 视频：沿用 <see cref="IVideoPlayer"/>（当前 MockVideoPlayer 按进度切换静帧），播放 / 暂停、进度条可拖动。
/// - 底部操作栏：赞 / 踩（与卡片共用同一个 VoteViewModel）、评论（打开帖子）、分享；点画面显示 / 隐藏界面。
/// </summary>
public partial class MediaViewerViewModel : ViewModelBase, IDarkPage, IFullBleedPage
{
    private readonly AppServices _app;
    private readonly PostDto _post;
    private readonly bool _fromDetail;
    private readonly List<string> _frames;
    private string? _lastFrame;

    public MediaViewerViewModel(AppServices app, PostDto post, int startIndex = 0, VoteViewModel? vote = null,
        bool fromDetail = false, IVideoPlayer? player = null)
    {
        _app = app;
        _post = post;
        _fromDetail = fromDetail;
        Vote = vote ?? new VoteViewModel(post.Score, VoteViewModel.FromDir(post.MyVote),
            d => { post.MyVote = d; post.Score = Vote.Score; app.Vote(post.Id, d); }, post.Id);
        var bus = CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default;
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<MediaViewerViewModel, PostVoteChangedMessage>(bus, this, (r, m) =>
        {
            if (m.PostId != r._post.Id) return;
            r._post.MyVote = m.Dir;
            r._post.Score = m.Score;
            if (!ReferenceEquals(m.Source, r.Vote)) r.Vote.SyncFrom(m.Dir, m.Score);
        });
        Images = ImagesOf(post);
        Index = Math.Clamp(startIndex, 0, Math.Max(0, Images.Count - 1));
        _frames = post.VideoFrames ?? new();
        if (IsVideo)
        {
            Player = player ?? new MockVideoPlayer(TimeSpan.FromSeconds(Math.Max(1, post.VideoSeconds)));
            Player.PropertyChanged += OnPlayerChanged;
        }
    }

    public MediaViewerViewModel() : this(new AppServices(), MockCatalog.GalleryPost, 1) { }

    /// <summary>帖子的图片列表：多图帖取 Gallery，否则单张 Image。</summary>
    public static IList<string> ImagesOf(PostDto p) =>
        p.Gallery is { Count: > 0 } g ? g : string.IsNullOrEmpty(p.Image) ? Array.Empty<string>() : new[] { p.Image };

    public bool IsFullBleed => true;

    public IList<string> Images { get; }
    public bool IsVideo => _post.IsVideo;
    public bool IsImage => !IsVideo;

    /// <summary>分页容器的数据源：图片帖 = 全部图片；视频 = 当前静帧（MockVideoPlayer）。</summary>
    public IList<string> PagerSources => IsVideo ? (FrameUrl is { } f ? new[] { f } : Array.Empty<string>()) : Images;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndexText))]
    public partial int Index { get; set; }

    public string IndexText => $"{Index + 1}/{Images.Count}";
    public bool ShowIndex => IsImage && Images.Count > 1;

    /// <summary>点画面切换：顶栏 / 底栏显示或隐藏（沉浸看图）。</summary>
    [ObservableProperty] public partial bool ChromeVisible { get; set; } = true;

    /// <summary>下滑关闭时背景和界面淡出（1 → 0.3）。</summary>
    [ObservableProperty] public partial double BackdropOpacity { get; set; } = 1;

    public string Community => !_post.HasKnownBoard ? _post.Author : "v/" + _post.Subynhuit;
    public string Title => _post.Title;
    public VoteViewModel Vote { get; }
    public string CommentText => Format.Count(_post.CommentCount);

    // ---------------- 视频
    public IVideoPlayer? Player { get; }
    public string? FrameUrl => _frames.Count == 0 ? _post.Image
        : _frames[Math.Min(_frames.Count - 1, (int)((Player?.Progress ?? 0) * _frames.Count))];
    public bool IsPlaying => Player?.IsPlaying == true;
    public bool ShowCenterPlay => IsVideo && !IsPlaying;
    public string TimeText => Player is null ? "" : $"{Format.Duration(Player.Position)} / {Format.Duration(Player.Duration)}";

    public double Progress
    {
        get => Player?.Progress ?? 0;
        set => Player?.Seek(value);
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IVideoPlayer.Position):
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(TimeText));
                if (FrameUrl != _lastFrame)
                {
                    _lastFrame = FrameUrl;
                    OnPropertyChanged(nameof(FrameUrl));
                    OnPropertyChanged(nameof(PagerSources));
                }
                break;
            case nameof(IVideoPlayer.IsPlaying):
                OnPropertyChanged(nameof(IsPlaying));
                OnPropertyChanged(nameof(ShowCenterPlay));
                break;
        }
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (Player is null) return;
        if (Player.IsPlaying) Player.Pause(); else Player.Play();
    }

    /// <summary>点画面：视频切换播放，图片切换界面显示。</summary>
    [RelayCommand]
    private void Tap()
    {
        if (IsVideo) TogglePlay();
        else ChromeVisible = !ChromeVisible;
    }

    /// <summary>设置 › 自动播放媒体 = 从不（或低数据模式）时停在中央播放按钮。</summary>
    public void OnShown() { if (Services.ContentPrefs.Autoplay) Player?.Play(); }
    public void OnHidden() => Player?.Pause();

    // ---------------- 导航 / 操作
    [RelayCommand] private void Close() => _app.Nav.GoBack();

    /// <summary>评论 / 标题：打开帖子（从帖子详情进来时直接返回详情）。</summary>
    [RelayCommand]
    private void OpenPost()
    {
        _app.Nav.GoBack();
        if (_fromDetail) return;
        if (_post.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, _post));
        else _app.Nav.Push(new PostDetailViewModel(_app, _post));
    }

    [RelayCommand] private void Share() => PostActions.OpenShare(_app, _post);
}
