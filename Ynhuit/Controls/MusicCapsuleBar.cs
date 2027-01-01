using System;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.Controls;

/// <summary>
/// 帖内胶囊播放栏（评论框上方，参考图：封面 + 歌名-歌手 + VIP + 播放 + 下一首）。
/// 展开时含可拉动进度条（拖动 seek，JS 桥接播放器；查不到真实进度用时长估算推进，
/// 拖动以用户位置为准）与播放器 WebView（共用池单实例）。
/// </summary>
public class MusicCapsuleBar : Border, IWebViewSlot
{
    public static readonly StyledProperty<MusicEmbed?> EmbedProperty =
        AvaloniaProperty.Register<MusicCapsuleBar, MusicEmbed?>(nameof(Embed));
    public MusicEmbed? Embed { get => GetValue(EmbedProperty); set => SetValue(EmbedProperty, value); }

    public static readonly StyledProperty<ICommand?> NextCommandProperty =
        AvaloniaProperty.Register<MusicCapsuleBar, ICommand?>(nameof(NextCommand));
    public ICommand? NextCommand { get => GetValue(NextCommandProperty); set => SetValue(NextCommandProperty, value); }

    public static readonly StyledProperty<ICommand?> CloseCommandProperty =
        AvaloniaProperty.Register<MusicCapsuleBar, ICommand?>(nameof(CloseCommand));
    public ICommand? CloseCommand { get => GetValue(CloseCommandProperty); set => SetValue(CloseCommandProperty, value); }

    public bool IsPlaying { get; private set; }
    public bool IsPaused { get; private set; }
    /// <summary>当前进度秒（真实查询优先，估算兜底）。</summary>
    public double PositionSeconds { get; private set; }

    private readonly Image _cover;
    private readonly TextBlock _title;
    private readonly Border _vipChip;
    private readonly PathIcon _playIcon;
    private readonly Panel _scrubTrack;
    private readonly Border _scrubFill;
    private readonly Border _scrubThumb;
    private double _scrubValue;
    private readonly TextBlock _timeText;
    private readonly Panel _hostSlot;
    private readonly DispatcherTimer _timer;
    private bool _scrubbing;
    private DateTimeOffset _lastTick;

    public MusicCapsuleBar()
    {
        CornerRadius = new CornerRadius(26); Height = 52; ClipToBounds = true;
        Padding = new Thickness(8, 0);
        Bind(BackgroundProperty, this.GetResourceObservable("Dx.Brush.TabBar"));
        Bind(BorderBrushProperty, this.GetResourceObservable("Dx.Brush.Divider"));
        BorderThickness = new Thickness(1);

        _cover = new Image { Width = 38, Height = 38, Stretch = Stretch.UniformToFill };
        RemoteImage.SetDecodeWidth(_cover, 140);
        var coverBox = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(19), ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center, Child = _cover,
            Background = new SolidColorBrush(Color.Parse("#2A2A32")),
        };
        _title = new TextBlock
        {
            FontSize = 15, FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 6, 0),
        };
        _vipChip = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1),
            BorderBrush = new SolidColorBrush(Color.Parse("#C9A86A")), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, IsVisible = false,
            Child = new TextBlock { Text = "VIP", FontSize = 11, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#C9A86A")) },
        };
        _playIcon = new PathIcon { Width = 26, Height = 26, Data = FindIcon("Ph.PauseFill") };
        _playIcon.Bind(PathIcon.ForegroundProperty, _playIcon.GetResourceObservable("Dx.Brush.TextPrimary"));
        var playBtn = IconButton(_playIcon, TogglePause);
        var nextIcon = new PathIcon { Width = 24, Height = 24, Data = FindIcon("Ph.PlayFill") };
        nextIcon.Bind(PathIcon.ForegroundProperty, nextIcon.GetResourceObservable("Dx.Brush.TextPrimary"));
        // 下一首图标：播放三角 + 竖条（参考图 ⏭），无现成图标时用三角叠竖线
        var nextContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
        nextContent.Children.Add(nextIcon);
        nextContent.Children.Add(new Border { Width = 3, Height = 20, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Center }
            .Also(b => b.Bind(Border.BackgroundProperty, b.GetResourceObservable("Dx.Brush.TextPrimary"))));
        var nextBtn = IconButton(nextContent, () =>
        {
            if (NextCommand is { } cmd && cmd.CanExecute(null)) cmd.Execute(null);
        });
        var closeBtn = IconButton(
            new PathIcon { Width = 16, Height = 16, Data = FindIcon("Ph.X"), Foreground = new SolidColorBrush(Color.Parse("#8A8A93")) },
            () =>
            {
                StopPlayback();
                if (CloseCommand is { } cmd && cmd.CanExecute(null)) cmd.Execute(null);
            });

        var row = new DockPanel();
        DockPanel.SetDock(coverBox, Dock.Left);
        DockPanel.SetDock(closeBtn, Dock.Right);
        DockPanel.SetDock(nextBtn, Dock.Right);
        DockPanel.SetDock(playBtn, Dock.Right);
        DockPanel.SetDock(_vipChip, Dock.Right);
        row.Children.Add(coverBox);
        row.Children.Add(closeBtn);
        row.Children.Add(nextBtn);
        row.Children.Add(playBtn);
        row.Children.Add(_vipChip);
        row.Children.Add(_title);

        // 进度条即胶囊底边：底边描边随播放推进（绿填充+圆点位置可见），拖底边调进度。
        _timeText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 118, 5), HorizontalAlignment = HorizontalAlignment.Right, ZIndex = 2 };
        _timeText.Bind(TextBlock.ForegroundProperty, _timeText.GetResourceObservable("Dx.Brush.TextSecondary"));
        var trackBg = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(14, 0, 14, 0) };
        trackBg.Bind(Border.BackgroundProperty, trackBg.GetResourceObservable("Dx.Brush.Divider"));
        _scrubFill = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(14, 0, 0, 0), Width = 0, Background = new SolidColorBrush(Color.Parse("#22D36B")) };
        _scrubThumb = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(9, 0, 0, -3.5), Background = new SolidColorBrush(Color.Parse("#22D36B")), BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5) };
        _scrubTrack = new Panel { Height = 16, VerticalAlignment = VerticalAlignment.Bottom, ZIndex = 3, Background = Brushes.Transparent, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
        _scrubTrack.Children.Add(trackBg);
        _scrubTrack.Children.Add(_scrubFill);
        _scrubTrack.Children.Add(_scrubThumb);
        _scrubTrack.PointerPressed += (_, e) => { _scrubbing = true; e.Pointer.Capture(_scrubTrack); ScrubToPointer(e); };
        _scrubTrack.PointerMoved += (_, e) => { if (_scrubbing) ScrubToPointer(e); };
        _scrubTrack.PointerReleased += (_, _) => { if (_scrubbing) { _scrubbing = false; SeekToFraction(_scrubValue); } };
        _scrubTrack.PointerCaptureLost += (_, _) => { if (_scrubbing) { _scrubbing = false; SeekToFraction(_scrubValue); } };
        _scrubTrack.SizeChanged += (_, _) => SetScrubValue(_scrubValue);

        // 1×1 贴左下角：原生 WebView 不吃 Opacity，横贯全宽会在胶囊中部画一条黑线
        _hostSlot = new Panel { Width = 1, Height = 1, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false, Opacity = 0, IsHitTestVisible = false };
        // 真胶囊：与评论框同高 52/半径 26，进度条贴底叠加收进胶囊内不撑高，播放器 1px 隐藏只出声
        row.VerticalAlignment = VerticalAlignment.Center;
        var root = new Panel();
        root.Children.Add(row);
        root.Children.Add(_timeText);
        root.Children.Add(_scrubTrack);
        root.Children.Add(_hostSlot);
        Child = root;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += async (_, _) => await TickAsync();
    }

    static MusicCapsuleBar() =>
        EmbedProperty.Changed.AddClassHandler<MusicCapsuleBar>((c, _) => c.OnEmbedChanged());

    private static Button IconButton(Control content, Action onClick)
    {
        var b = new Button
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(8), Content = content, VerticalAlignment = VerticalAlignment.Center,
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private void OnEmbedChanged()
    {
        PositionSeconds = 0;
        SetScrubValue(0);
        IsPaused = false;
        UpdateVisuals();
        if (Embed is { CanPlayInApp: true } embed && VisualRoot is not null)
            MusicPlayerJs.TryPlay(this, embed, stillCurrent: () => Embed == embed && VisualRoot is not null);
        _ = ResolveAsync();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Embed is { CanPlayInApp: true } embed && !IsPlaying)
            MusicPlayerJs.TryPlay(this, embed, stillCurrent: () => Embed == embed && VisualRoot is not null);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopPlayback();
        base.OnDetachedFromVisualTree(e);
    }

    private async Task ResolveAsync()
    {
        var embed = Embed;
        if (embed is null) return;
        if (await MusicMetadataResolver.TryResolveAsync(embed) && Embed == embed && VisualRoot is not null)
            UpdateVisuals();
    }

    private void TogglePause()
    {
        if (!IsPlaying && Embed is { CanPlayInApp: true } embed)
        {
            MusicPlayerJs.TryPlay(this, embed, stillCurrent: () => Embed == embed && VisualRoot is not null);
            return;
        }
        IsPaused = !IsPaused;
        _ = SetPausedVerifiedAsync(IsPaused);
        UpdateVisuals();
    }

    /// <summary>暂停/继续真生效：下发后查真实 paused 态，不一致重试一次（不靠关闭栏）。</summary>
    private async Task SetPausedVerifiedAsync(bool paused)
    {
        for (var i = 0; i < 3; i++)
        {
            await VideoPlayerPool.Current.ExecuteScriptAsync(MusicPlayerJs.SetPaused(paused));
            await Task.Delay(350);
            var r = await VideoPlayerPool.Current.ExecuteScriptAsync(MusicPlayerJs.Query);
            if (!TryParseQuery(r, out _, out _, out var actualPaused)) return; // 查不到不假装，估算兜底
            if (actualPaused == paused) { IsPaused = paused; UpdateVisuals(); return; }
        }
    }

    /// <summary>底边进度位置：填充宽与圆点随比例走，位置始终可见。</summary>
    private void SetScrubValue(double fraction)
    {
        _scrubValue = Math.Clamp(fraction, 0, 1);
        var w = Math.Max(0, _scrubTrack.Bounds.Width - 28);
        _scrubFill.Width = w * _scrubValue;
        _scrubThumb.Margin = new Thickness(9 + w * _scrubValue, 0, 0, -3.5);
    }

    private void ScrubToPointer(Avalonia.Input.PointerEventArgs e)
    {
        var w = Math.Max(1, _scrubTrack.Bounds.Width - 28);
        var x = e.GetPosition(_scrubTrack).X - 14;
        SetScrubValue(x / w);
        UpdateTimeText(_scrubValue);
    }

    /// <summary>拖进度条松手：按比例 seek（时长未知时按 0 处理不 seek，只记位置）。</summary>
    public void SeekToFraction(double fraction)
    {
        var dur = Embed?.DurationSeconds ?? 0;
        if (dur <= 0) return;
        PositionSeconds = Math.Clamp(fraction, 0, 1) * dur;
        SetScrubValue(fraction);
        UpdateTimeText(fraction);
        _ = SeekVerifiedAsync(Math.Clamp(fraction, 0, 1), PositionSeconds);
    }

    /// <summary>seek 真生效：下发后查真实位置，偏差大重试一次；查不到靠估算位置推进。</summary>
    private async Task SeekVerifiedAsync(double fraction, double seconds)
    {
        for (var i = 0; i < 3; i++)
        {
            await VideoPlayerPool.Current.ExecuteScriptAsync(MusicPlayerJs.SeekFraction(fraction, seconds));
            await Task.Delay(450);
            var r = await VideoPlayerPool.Current.ExecuteScriptAsync(MusicPlayerJs.Query);
            if (!TryParseQuery(r, out var pos, out _)) return;
            if (Math.Abs(pos - seconds) <= 2.5) { PositionSeconds = pos; return; }
        }
    }

    private async Task TickAsync()
    {
        var now = DateTimeOffset.Now;
        var elapsed = (now - _lastTick).TotalSeconds;
        _lastTick = now;
        if (!IsPlaying || IsPaused || _scrubbing) return;
        // 真实进度优先（audio 元素可查时）；查不到用估算推进。
        var result = await VideoPlayerPool.Current.ExecuteScriptAsync(MusicPlayerJs.Query);
        if (TryParseQuery(result, out var pos, out var dur, out var paused))
        {
            PositionSeconds = pos;
            if (paused != IsPaused) { IsPaused = paused; UpdateVisuals(); }
            if (Embed is not null && dur > 0 && Embed.DurationSeconds <= 0)
                Embed.SetMetadata(null, null, null, Embed.IsVip, dur);
        }
        else PositionSeconds += Math.Clamp(elapsed, 0, 2); // 查不到真实进度也按播放时钟推进，不写死 0:00
        var total = Embed?.DurationSeconds ?? 0;
        if (total > 0)
        {
            PositionSeconds = Math.Min(PositionSeconds, total);
            SetScrubValue(PositionSeconds / total);
        }
        UpdateTimeText(total > 0 ? PositionSeconds / total : 0);
    }

    public static bool TryParseQuery(string? result, out double pos, out double dur) =>
        TryParseQuery(result, out pos, out dur, out _);

    public static bool TryParseQuery(string? result, out double pos, out double dur, out bool paused)
    {
        pos = dur = 0; paused = false;
        if (string.IsNullOrWhiteSpace(result)) return false;
        var parts = result.Trim().Trim('"').Split('|');
        return parts.Length >= 2
            && double.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out pos)
            && double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out dur)
            && dur > 0
            && (paused = parts.Length >= 3 && parts[2].Trim() == "1", true).Item2;
    }

    private void UpdateTimeText(double fraction)
    {
        var total = Embed?.DurationSeconds ?? 0;
        var cur = total > 0 ? fraction * total : PositionSeconds;
        _timeText.Text = total > 0 ? $"{Fmt(cur)} / {Fmt(total)}" : Fmt(cur);
        static string Fmt(double s) => $"{(int)s / 60}:{(int)s % 60:00}";
    }

    private void StopPlayback()
    {
        _timer.Stop();
        if (IsPlaying) VideoPlayerPool.Current.Stop();
    }

    public void AttachWebView(Control view)
    {
        _hostSlot.Children.Clear();
        _hostSlot.Children.Add(view);
        IsPlaying = true;
        // 播放器 1px+透明+不吃触摸，只出声不撑胶囊；不能 IsVisible=false——
        // 原生 WebView 被 GONE 后部分机型会停媒体/销毁适配器（无声嫌疑之一，2026-12-19）。
        _hostSlot.IsVisible = true;
        _lastTick = DateTimeOffset.Now;
        _timer.Start();
        UpdateVisuals();
    }

    public void DetachWebView()
    {
        _hostSlot.Children.Clear();
        IsPlaying = false;
        _hostSlot.IsVisible = false;
        _timer.Stop();
        UpdateVisuals();
    }

    public void OnWebViewLoadFailed()
    {
        IsPlaying = false;
        _hostSlot.IsVisible = false;
        _timer.Stop();
        _title.Text = (Embed?.DisplayTitle ?? "") + " · " + Loc.T("music.loadFailed");
    }

    public void OnWebViewNavigated(string? url, bool isSuccess)
    {
        if (isSuccess && IsPlaying && !IsPaused)
            _ = VideoPlayerPool.Current.ExecuteScriptAsync(MusicPlayerJs.Play);
    }

    private void UpdateVisuals()
    {
        var embed = Embed;
        _title.Text = embed is null ? "" : embed.DisplayTitle
            + (string.IsNullOrEmpty(embed.DisplayArtist) ? "" : " - " + embed.DisplayArtist);
        _vipChip.IsVisible = embed?.IsVip == true;
        RemoteImage.SetUrl(_cover, embed?.CoverUrl);
        _playIcon.Data = FindIcon(IsPlaying && !IsPaused ? "Ph.PauseFill" : "Ph.PlayFill");
        var total = Embed?.DurationSeconds ?? 0;
        UpdateTimeText(total > 0 ? PositionSeconds / total : 0);
    }

    private static StreamGeometry? FindIcon(string key) =>
        Application.Current is not null && Application.Current.TryFindResource(key, out var r) && r is StreamGeometry g ? g : null;
}

internal static class MusicControlExtensions
{
    public static T Also<T>(this T value, Action<T> action) { action(value); return value; }
}
