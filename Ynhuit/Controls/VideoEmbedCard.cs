using System;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.Controls;

/// <summary>
/// 帖子正文里的视频嵌入卡片（16:9 圆角，卡片与详情页共用）。
/// 三态：预览（缩略图 + 大播放键 + “外部打开”；没有缩略图可显示时——b23 短链未解析、解析失败、
/// 无网络、加载失败——一律显示兜底图，播放键照常叠在图上面可点）→ 播放（共用 WebView 宿主挂进来）
/// → 失败（点播放后解析不出 / 播放页加载失败，兜底图，框比例不变，播放键仍在可点重试，“外部打开”仍在）。
/// 播放只在用户点了播放后才挂载 WebView；宿主是全 App 共用的一个（<see cref="VideoPlayerPool"/>），
/// 点哪张卡就挂哪张；卡片滑出视觉树（列表复用、切页、回列表）时自动停播。
/// </summary>
public class VideoEmbedCard : Panel, IWebViewSlot
{
    public static readonly StyledProperty<VideoEmbed?> EmbedProperty =
        AvaloniaProperty.Register<VideoEmbedCard, VideoEmbed?>(nameof(Embed));
    public VideoEmbed? Embed { get => GetValue(EmbedProperty); set => SetValue(EmbedProperty, value); }

    /// <summary>“外部打开”命令（参数 = OriginalUrl）：父视图从 VM 绑 AppServices.OpenUrl；没绑时走系统浏览器。</summary>
    public static readonly StyledProperty<ICommand?> OpenExternalCommandProperty =
        AvaloniaProperty.Register<VideoEmbedCard, ICommand?>(nameof(OpenExternalCommand));
    public ICommand? OpenExternalCommand { get => GetValue(OpenExternalCommandProperty); set => SetValue(OpenExternalCommandProperty, value); }

    /// <summary>正在站内播放（共用宿主已挂进这张卡）。</summary>
    public bool IsPlaying { get; private set; }
    /// <summary>点播放后解析不出 / 播放页加载失败：显示兜底图，框比例不变，播放键仍在可点重试。
    /// 注意：b23 短链只是还没解析出来时也不是失败态，但预览同样显示兜底图（用户要求：
    /// 不管是哪一个，播不出来就用兜底图，不再用黑底品牌占位）。</summary>
    public bool HasFailed { get; private set; }

    private static Bitmap? _fallbackBitmap;
    private static Bitmap FallbackBitmap => _fallbackBitmap ??=
        new Bitmap(AssetLoader.Open(new Uri("avares://Ynhuit/Assets/Images/video-unavailable.jpg")));

    private readonly Border _bg;
    private readonly Image _thumb;
    private readonly Image _fallback;
    private readonly Border _platformChip;
    private readonly TextBlock _platformText;
    private readonly Button _playArea;
    private readonly PathIcon _playIcon;
    private readonly Button _openButton;
    private readonly Panel _hostSlot;

    public VideoEmbedCard()
    {
        _bg = new Border { Background = Brushes.Black, CornerRadius = new CornerRadius(16), ClipToBounds = true };
        _thumb = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
        RemoteImage.SetDecodeWidth(_thumb, 480);
        _fallback = new Image { Source = FallbackBitmap, Stretch = Stretch.Uniform, IsHitTestVisible = false };
        _platformChip = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0, 0, 0)),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 3), IsHitTestVisible = false,
        };
        _platformText = new TextBlock { FontSize = 13, FontWeight = FontWeight.Bold, Foreground = Brushes.White };
        _platformChip.Child = _platformText;
        _playArea = new Button
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
            // 关键：Fluent 主题下 Button 默认对齐是 Left/Center（不是 Stretch），没有内容时
            // DesiredSize 是 (0,0)；ArrangeOverride 里 Arrange(new Rect(final)) 不会把它撑满，
            // 实测 Bounds 会缩成 (0,430,0,0)、永远点不到——这就是真机上点播放没反应的根因。
            // 必须显式 Stretch，才会按 arrange 矩形铺满整张卡（同款做法见 PostCardView.axaml 里
            // Button.nsfw-cover 的 Stretch 样式；_openButton 有内容、按 DesiredSize 排所以没事）。
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        };
        _playArea.Click += (_, _) => Play();
        // 缩略图加载失败（断网、404 等）时切兜底图：RemoteImage.LoadFailed 变化即重算显示。
        _thumb.PropertyChanged += (_, e) =>
        {
            if (e.Property == RemoteImage.LoadFailedProperty) UpdateVisuals();
        };
        _playIcon = new PathIcon
        {
            Data = FindIcon("Ph.PlayCircleFill"),
            Width = 56, Height = 56, Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)),
            IsHitTestVisible = false,
        };
        _openButton = new Button
        {
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0, 0, 0)),
            CornerRadius = new CornerRadius(999), Padding = new Thickness(12, 6),
        };
        var openContent = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
        openContent.Children.Add(new PathIcon
        {
            Data = FindIcon("Ph.ArrowSquareOut"),
            Width = 16, Height = 16, Foreground = Brushes.White,
        });
        openContent.Children.Add(new TextBlock
        {
            Text = Loc.T("video.openExternal"), FontSize = 13, FontWeight = FontWeight.Bold, Foreground = Brushes.White,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        });
        _openButton.Content = openContent;
        _openButton.Click += (_, _) => OpenExternal();
        // “外部打开”自己的点按不要冒泡到 _playArea（否则一点它就播放）。
        _openButton.PointerPressed += (_, e) => e.Handled = true;
        _hostSlot = new Panel { IsVisible = false };
        Children.Add(_bg);
        Children.Add(_thumb);
        Children.Add(_fallback);
        Children.Add(_platformChip);
        Children.Add(_playArea);
        Children.Add(_playIcon);
        Children.Add(_openButton);
        Children.Add(_hostSlot);
    }

    static VideoEmbedCard()
    {
        EmbedProperty.Changed.AddClassHandler<VideoEmbedCard>((c, _) => c.OnEmbedChanged());
    }

    private void OnEmbedChanged()
    {
        if (IsPlaying) VideoPlayerPool.Current.Stop();
        // 未解析的 b23 短链（EmbedUrl 为 null）不是失败：预览显示兜底图 + 播放键，
        // 点播放时再解析；解析失败才进失败态（同样兜底图）。之前这里直接判失败，
        // 真机上 B 站卡一开始就是兜底图、没有播放键，成了死胡同；上一轮改成黑底品牌占位，
        // 用户又问“怎么是黑色”，所以现在未解析态也用兜底图（播放键照常在）。
        HasFailed = false;
        UpdateVisuals();
        ResolveGated();
    }

    /// <summary>滚动闸门：甩动中不发解析/封面请求，停稳再补（点播放走 Play 直达不等闸门）。</summary>
    private void ResolveGated()
    {
        var embed = Embed;
        if (embed is null) return;
        if (ScrollGate.IsActive)
        {
            ScrollGate.PostWhenIdle("video-resolve:" + embed.OriginalUrl, () =>
            { if (Embed == embed && VisualRoot is not null) ResolveGated(); });
            return;
        }
        _ = TryResolveAsync();
        _ = TryFetchCoverAsync();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ResolveGated();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // 滑出列表 / 切页 / 回列表：正在播就停掉（宿主摘下、停加载，不留后台播放）。
        if (IsPlaying) VideoPlayerPool.Current.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private async Task TryResolveAsync()
    {
        var embed = Embed;
        if (embed?.NeedsResolution != true) return;
        if (await VideoLinkResolver.TryResolveB23Async(embed))
        {
            // 解析成功且卡片还在显示同一个短链：重算显示；封面后台取，取到后重算显示
            // （解析链路里已顺手发了封面请求，这里等同一份结果，不重复发请求）。
            if (Embed == embed && VisualRoot is not null) { HasFailed = false; UpdateVisuals(); }
            _ = TryFetchCoverAsync();
        }
    }

    /// <summary>取封面当预览图（B 站视频页 / niconico 嵌入页 / AcFun 移动页）；取到后重算显示。
    /// 取不到时卡片继续用兜底图（不判死刑、不影响播放）。</summary>
    private async Task TryFetchCoverAsync()
    {
        var embed = Embed;
        if (embed is null || embed.Platform == VideoPlatform.YouTube || embed.VideoId is null || embed.CoverUrl is not null) return;
        if (await VideoLinkResolver.TryFetchCoverAsync(embed))
        {
            if (Embed == embed && VisualRoot is not null) UpdateVisuals();
        }
    }

    /// <summary>点播放：b23 短链先现解析（带重试）再播；有站内播放器就挂载（IsPlaying = true），
    /// 没有（桌面/无头）或播不了就走“外部打开”。失败态点播放是重试（再解析 / 再挂载）。</summary>
    public void Play()
    {
        var embed = Embed;
        if (embed is null) return;
        if (embed.NeedsResolution)
        {
            _ = PlayAfterResolveAsync(embed);
            return;
        }
        if (embed.EmbedUrl is null) { OpenExternal(); return; }
        // AcFun 不加载 A 站整页：点开现抓 playInfo 的 m3u8，极简 HTML5 video 卡内播；
        // 解析失败进失败态（兜底图 + 外部打开仍在，可点播放重试）。
        if (embed.Platform == VideoPlatform.AcFun) { _ = PlayAcFunAsync(embed); return; }
        if (!VideoPlayerPool.Current.TryPlay(this, embed)) OpenExternal();
    }

    /// <summary>b23 短链点播放时现解析：解析出 BV 号就站内播；解析失败才进失败态
    /// （兜底图 + “外部打开”仍在），点兜底图上的播放键可再试。</summary>
    private async Task PlayAfterResolveAsync(VideoEmbed embed)
    {
        try
        {
            var ok = await VideoLinkResolver.TryResolveB23Async(embed, retry: true);
            if (Embed != embed || VisualRoot is null) return;
            if (ok && embed.EmbedUrl is not null)
            {
                // 封面还没取到时后台再取一次（不堵播放；解析链路里已发过请求时等同一份结果）。
                _ = VideoLinkResolver.TryFetchCoverAsync(embed, retry: true);
                if (!VideoPlayerPool.Current.TryPlay(this, embed)) OpenExternal();
            }
            else
            {
                HasFailed = true;
                UpdateVisuals();
            }
        }
        catch
        {
            if (Embed == embed && VisualRoot is not null) { HasFailed = true; UpdateVisuals(); }
        }
    }

    private async Task PlayAcFunAsync(VideoEmbed embed)
    {
        try
        {
            var m3u8 = await VideoLinkResolver.TryFetchAcFunStreamAsync(embed);
            if (Embed != embed || VisualRoot is null) return;
            if (m3u8 is not null
                && VideoPlayerPool.Current.TryPlayHtml(this, VideoPlayerWeb.BuildHlsPlayerHtml(m3u8)))
                return;
            if (m3u8 is not null && !VideoPlayerPool.Current.HasPlatformHost) { OpenExternal(); return; }
            HasFailed = true;
            UpdateVisuals();
        }
        catch
        {
            if (Embed == embed && VisualRoot is not null) { HasFailed = true; UpdateVisuals(); }
        }
    }

    /// <summary>共用宿主挂进这张卡（只由 <see cref="VideoPlayerPool"/> 调）。</summary>
    public void AttachPlayer(Control view)
    {
        _hostSlot.Children.Clear();
        _hostSlot.Children.Add(view);
        IsPlaying = true;
        HasFailed = false;
        UpdateVisuals();
    }

    /// <summary>共用宿主从这张卡摘下（只由 <see cref="VideoPlayerPool"/> 调）。</summary>
    public void DetachPlayer()
    {
        _hostSlot.Children.Clear();
        IsPlaying = false;
        UpdateVisuals();
    }

    // IWebViewSlot：与文档卡共用同一个 WebView 宿主（VideoPlayerPool 单活动实例）。
    public void AttachWebView(Control view) => AttachPlayer(view);
    public void DetachWebView() => DetachPlayer();
    public void OnWebViewLoadFailed() => OnPlayerLoadFailed();
    public void OnWebViewNavigated(string? url, bool isSuccess) { /* 视频卡不识别登录墙 */ }

    /// <summary>播放页加载失败（断网等）：停播并切兜底图，框比例不变。</summary>
    public void OnPlayerLoadFailed()
    {
        HasFailed = true;
        IsPlaying = false;
        UpdateVisuals();
    }

    private static StreamGeometry? FindIcon(string key) =>
        Application.Current is not null && Application.Current.TryFindResource(key, out var r) && r is StreamGeometry g ? g : null;

    private void OpenExternal()
    {
        var url = Embed?.OriginalUrl;
        if (string.IsNullOrEmpty(url)) return;
        if (OpenExternalCommand is { } cmd && cmd.CanExecute(url)) { cmd.Execute(url); return; }
        // 没接命令时直接走系统浏览器（视频本来就该在真浏览器里看）。
        try { _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(url)); } catch { /* 打不开就静默 */ }
    }

    private void UpdateVisuals()
    {
        var embed = Embed;
        // 只有真实缩略图加载出来时才显示缩略图（YouTube 固定格式缩略图、B 站视频页封面）；
        // 其他一切播不出来的情形——未解析（b23 短链还没解析出 BV 号）、解析失败、无网络、
        // 加载失败、封面取不到——一律显示兜底图，不再用黑底品牌占位；播放键照常叠在图上面，可点重试。
        var showThumb = !IsPlaying && !HasFailed && embed?.ThumbnailUrl is not null
            && !RemoteImage.GetLoadFailed(_thumb);
        _platformText.Text = embed?.PlatformName ?? "";
        RemoteImage.SetUrl(_thumb, !HasFailed ? embed?.ThumbnailUrl : null);
        _playArea.IsVisible = !IsPlaying;
        // 播放键在预览和失败态都显示：失败态点它是重试（再解析 / 再挂载），不是死胡同。
        _playIcon.IsVisible = !IsPlaying && embed is not null;
        _openButton.IsVisible = !IsPlaying && embed is not null;
        _fallback.IsVisible = !IsPlaying && embed is not null && !showThumb;
        _thumb.IsVisible = showThumb;
        // 兜底图是整张画（文字在图里），平台角标会盖住图，只在真实缩略图上显示。
        _platformChip.IsVisible = !IsPlaying && showThumb && embed is not null;
        _hostSlot.IsVisible = IsPlaying;
    }

    // ---- 16:9 固定比例（MediaPager 同款量法：宽由父容器定，高 = 宽 × 9/16） ----

    protected override Size MeasureOverride(Size available)
    {
        var w = double.IsInfinity(available.Width) ? 400 : available.Width;
        var h = w * 9.0 / 16.0;
        if (!double.IsInfinity(available.Height)) h = Math.Min(h, available.Height);
        var size = new Size(w, h);
        foreach (var c in Children) c.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var c in Children)
        {
            if (c == _openButton)
            {
                var s = c.DesiredSize;
                c.Arrange(new Rect(final.Width - s.Width - 10, final.Height - s.Height - 10, s.Width, s.Height));
            }
            else if (c == _platformChip)
            {
                var s = c.DesiredSize;
                c.Arrange(new Rect(10, 10, s.Width, s.Height));
            }
            else if (c == _playIcon)
            {
                var s = c.DesiredSize;
                c.Arrange(new Rect((final.Width - s.Width) / 2, (final.Height - s.Height) / 2, s.Width, s.Height));
            }
            else c.Arrange(new Rect(final));
        }
        return final;
    }
}
