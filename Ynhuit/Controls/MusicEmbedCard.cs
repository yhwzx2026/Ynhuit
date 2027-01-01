using System;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.Controls;

/// <summary>音乐播放 JS 桥：seek / 查进度 / 暂停恢复。网易云 outchain 页有 audio 元素；
/// YouTube 包装页走 iframe postMessage API；Spotify embed 尽力而为（audio/postMessage）。
/// 查不到真实进度时调用方用时长估算，不假装精确。</summary>
public static class MusicPlayerJs
{
    /// <summary>网易云自有 audio 包装页：outchain 页的 audio 是 new Audio() 不在 DOM 里
    /// （2026-12-19 拆 outchain JS 核实），seek/查进度/暂停查不到。上一批把 outer 直链
    /// 塞进自有 audio 后无声：outer 在包装页来源下被防盗链挡（沙箱实测 302 跳 /404）。
    /// 现在流地址先由原生层走官方 outchain 同款 player/url 接口拿签名 CDN 直链再塞进来；
    /// referrerpolicy=no-referrer 防 CDN 按外站 Referer 挡（包装页 baseUri 是应用标识）。
    /// streamUrl 为空时才用 outer 兜底（一般走不到，调用方先回落 outchain）。</summary>
    public static string BuildNetEaseHtml(string trackId, string? streamUrl = null)
    {
        var src = System.Net.WebUtility.HtmlEncode(streamUrl
            ?? $"https://music.163.com/song/media/outer/url?id={trackId}.mp3");
        return "<!DOCTYPE html><html><head><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
            + "<meta name=\"referrer\" content=\"no-referrer\">"
            + "<style>html,body{margin:0;background:#000}</style></head><body>"
            + "<audio id=\"a\" src=\"" + src + "\" autoplay preload=\"auto\" playsinline referrerpolicy=\"no-referrer\"></audio>"
            + "<script>var a=document.getElementById('a');"
            + "function go(){var p=a.play();if(p&&p.catch)p.catch(function(){});}"
            + "a.addEventListener('canplay',go);go();</script>"
            + "</body></html>";
    }

    /// <summary>站内播放入口：一律官方 EmbedUrl。网易云即官方 outchain 页
    /// （2026-12-19 真机能上声的唯一链路；outer/签名流自有 audio 包装页两版均无声，
    /// 已回退不再换链路）。底边进度/暂停/seek 在 outchain 页上操作：
    /// 进度读其 DOM 时间/进度填充、暂停点 #pause/#play、seek 点其进度条。
    /// stillCurrent/onFailed 保留签名兼容调用方；无平台宿主同步返回 false。</summary>
    public static bool TryPlay(IWebViewSlot slot, MusicEmbed embed,
        Func<bool>? stillCurrent = null, Action? onFailed = null)
    {
        var ok = embed.EmbedUrl is not null
            && VideoPlayerPool.Current.TryShow(slot, embed.EmbedUrl, webNavigation: false);
        if (!ok) onFailed?.Invoke();
        return ok;
    }

    public static string Seek(double seconds) =>
        "(function(){var s=" + seconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + ";"
        + "var a=document.querySelector('audio,video');if(a){try{a.currentTime=s;}catch(e){}"
        + "if(a.readyState<1)a.addEventListener('loadedmetadata',function h(){a.removeEventListener('loadedmetadata',h);try{a.currentTime=s;}catch(e){}});return 'audio';}"
        + "var f=document.querySelector('iframe');"
        + "if(f&&f.contentWindow){f.contentWindow.postMessage(JSON.stringify({event:'command',func:'seekTo',args:[s,true]}),'*');"
        + "f.contentWindow.postMessage({command:'seek',timestamp:s*1000},'*');return 'frame';}"
        + "window.postMessage({command:'seek',timestamp:s*1000},'*');return 'none';})()";

    /// <summary>加载后主动播：outchain 页 auto=1 不一定真播，点它自己的 #play 并 audio.play()。</summary>
    public const string Play =
        "(function(){var a=document.querySelector('audio,video');if(a){var p=a.play();if(p&&p.catch)p.catch(function(){});return 'audio';}"
        + "var b=document.querySelector('#play,[data-action=play]');if(b&&!b.classList.contains('f-hide')&&b.offsetParent!==null){b.click();return 'click';}return 'already';return 'none';})()";

    public static string SeekFraction(double fraction, double seconds) =>
        "(function(){var f=" + fraction.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)
        + ",s=" + seconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + ";"
        + "function seekDoc(d){try{var a=d.querySelector('audio,video');if(a){try{a.currentTime=s;}catch(e){}"
        + "if(a.readyState<1)a.addEventListener('loadedmetadata',function h(){a.removeEventListener('loadedmetadata',h);try{a.currentTime=s;}catch(e){}});return true;}"
        + "var fs=d.querySelectorAll('iframe');for(var i=0;i<fs.length;i++){try{if(fs[i].contentDocument&&seekDoc(fs[i].contentDocument))return true;}catch(e){}}"
        + "var bars=d.querySelectorAll('.progress,[class*=progress],[class*=barbg],.bar');"
        + "for(var j=0;j<bars.length;j++){var r=bars[j].getBoundingClientRect();"
        + "if(r.width>80&&r.height>0&&r.height<30){var x=r.left+r.width*f,y=r.top+r.height/2;"
        + "['pointerdown','mousedown','pointerup','mouseup','click'].forEach(function(t){"
        + "bars[j].dispatchEvent(new MouseEvent(t,{bubbles:true,clientX:x,clientY:y}));});return true;}}"
        + "}catch(e){}return false;}"
        + "if(seekDoc(document))return 'ok';"
        + "var fr=document.querySelector('iframe');"
        + "if(fr&&fr.contentWindow){fr.contentWindow.postMessage(JSON.stringify({event:'command',func:'seekTo',args:[s,true]}),'*');return 'frame';}"
        + "return 'none';})()";

    public const string Query =
        "(function(){function q(d){try{var a=d.querySelector('audio,video');"
        + "if(a&&a.duration>0)return a.currentTime+'|'+a.duration+'|'+(a.paused?1:0);"
        // outchain: audio 不在 DOM，读页面时间文本与进度填充、#pause/#play 显隐判暂停
        + "var ts=(d.body?d.body.innerText:'').match(/\\d{1,2}:\\d{2}/g)||[];"
        + "function sec(t){var p=t.split(':');return (+p[0])*60+(+p[1]);}"
        + "var play=d.querySelector('#play'),pause=d.querySelector('#pause');"
        + "function vis(e){return !!e&&!e.classList.contains('f-hide')&&e.offsetParent!==null;}"
        + "var paused=vis(play)&&!vis(pause)?1:0;"
        + "if(ts.length>=2&&sec(ts[1])>0)return sec(ts[0])+'|'+sec(ts[1])+'|'+paused;"
        + "var cur=d.querySelector('.cur,[class*=cur]');var bg=d.querySelector('.barbg,[class*=barbg],.progress,[class*=progress]');"
        + "if(cur&&bg&&bg.getBoundingClientRect().width>0){var f=cur.getBoundingClientRect().width/bg.getBoundingClientRect().width;"
        + "if(ts.length>=1&&sec(ts[0])>0&&f>0.001)return sec(ts[0])+'|'+(sec(ts[0])/f)+'|'+paused;}"
        + "var fs=d.querySelectorAll('iframe');for(var i=0;i<fs.length;i++){try{"
        + "if(fs[i].contentDocument){var r=q(fs[i].contentDocument);if(r)return r;}}catch(e){}}"
        + "}catch(e){}return '';}return q(document);})()";

    public static string SetPaused(bool paused) =>
        "(function(){var a=document.querySelector('audio,video');if(a){" + (paused ? "a.pause();" : "var p=a.play();if(p&&p.catch)p.catch(function(){});") + "return 'audio';}"
        // outchain 回落页 audio 不在 DOM：点它自己的暂停/播放钮（#pause/#play）
        + "var b=document.querySelector('" + (paused ? "#pause" : "#play") + "');"
        + "if(b&&!b.classList.contains('f-hide')){b.click();return 'click';}"
        + "var f=document.querySelector('iframe');"
        + "if(f&&f.contentWindow){f.contentWindow.postMessage(JSON.stringify({event:'command',func:'"
        + (paused ? "pauseVideo" : "playVideo") + "',args:[]}),'*');"
        + "f.contentWindow.postMessage({command:'" + (paused ? "pause" : "play") + "'},'*');return 'frame';}return 'none';})()";
}

/// <summary>
/// 音乐裸链接卡（信息流/帖子正文共用，2026-12-18）：封面 + 歌名-歌手 + 平台/VIP + 播放键。
/// 能站内播的点播放：详情页交给评论框上方胶囊播放栏（PlayCommand 已绑时），信息流卡内展开播放器；
/// 不能播的（QQ/汽水/酷狗/酷我）降级标注 + 外部打开，不假装能播。
/// </summary>
public class MusicEmbedCard : Border, IWebViewSlot
{
    public static readonly StyledProperty<MusicEmbed?> EmbedProperty =
        AvaloniaProperty.Register<MusicEmbedCard, MusicEmbed?>(nameof(Embed));
    public MusicEmbed? Embed { get => GetValue(EmbedProperty); set => SetValue(EmbedProperty, value); }

    public static readonly StyledProperty<ICommand?> OpenExternalCommandProperty =
        AvaloniaProperty.Register<MusicEmbedCard, ICommand?>(nameof(OpenExternalCommand));
    public ICommand? OpenExternalCommand { get => GetValue(OpenExternalCommandProperty); set => SetValue(OpenExternalCommandProperty, value); }

    /// <summary>详情页绑：点播放把 embed 交给胶囊播放栏；未绑（信息流）卡内展开播。</summary>
    public static readonly StyledProperty<ICommand?> PlayCommandProperty =
        AvaloniaProperty.Register<MusicEmbedCard, ICommand?>(nameof(PlayCommand));
    public ICommand? PlayCommand { get => GetValue(PlayCommandProperty); set => SetValue(PlayCommandProperty, value); }

    public bool IsPlaying { get; private set; }
    public bool HasFailed { get; private set; }

    private readonly Image _cover;
    private readonly Border _coverFallback;
    private readonly TextBlock _title;
    private readonly TextBlock _meta;
    private readonly Border _vipChip;
    private readonly PathIcon _playIcon;
    private readonly Panel _hostSlot;

    public MusicEmbedCard()
    {
        CornerRadius = new CornerRadius(16);
        Padding = new Thickness(12, 10);
        Bind(BackgroundProperty, this.GetResourceObservable("Dx.Brush.Fill"));
        _cover = new Image { Width = 52, Height = 52, Stretch = Stretch.UniformToFill };
        RemoteImage.SetDecodeWidth(_cover, 160);
        var coverBox = new Border
        {
            Width = 52, Height = 52, CornerRadius = new CornerRadius(10), ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _coverFallback = new Border
        {
            Width = 52, Height = 52, CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.Parse("#2A2A32")),
            Child = new TextBlock
            {
                Text = "♪", FontSize = 24, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var coverPanel = new Panel();
        coverPanel.Children.Add(_coverFallback);
        coverPanel.Children.Add(_cover);
        coverBox.Child = coverPanel;

        _title = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _meta = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
        _meta.Bind(TextBlock.ForegroundProperty, _meta.GetResourceObservable("Dx.Brush.TextSecondary"));
        _vipChip = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1),
            BorderBrush = new SolidColorBrush(Color.Parse("#C9A86A")), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, IsVisible = false,
            Child = new TextBlock { Text = "VIP", FontSize = 11, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#C9A86A")) },
        };
        var titleRow = new DockPanel();
        DockPanel.SetDock(_vipChip, Dock.Right);
        titleRow.Children.Add(_vipChip);
        titleRow.Children.Add(_title);
        var texts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        texts.Children.Add(titleRow);
        texts.Children.Add(_meta);

        _playIcon = new PathIcon { Width = 26, Height = 26, Data = FindIcon("Ph.PlayFill") };
        _playIcon.Bind(PathIcon.ForegroundProperty, _playIcon.GetResourceObservable("Dx.Brush.TextPrimary"));
        var playBtn = new Button
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(10),
            Content = _playIcon, VerticalAlignment = VerticalAlignment.Center,
        };
        playBtn.Click += (_, _) => Play();
        var openBtn = new Button
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new PathIcon { Width = 18, Height = 18, Data = FindIcon("Ph.ArrowSquareOut"), Foreground = new SolidColorBrush(Color.Parse("#8A8A93")) },
        };
        openBtn.Click += (_, _) => OpenExternal();

        var row = new DockPanel();
        DockPanel.SetDock(coverBox, Dock.Left);
        DockPanel.SetDock(openBtn, Dock.Right);
        DockPanel.SetDock(playBtn, Dock.Right);
        row.Children.Add(coverBox);
        row.Children.Add(openBtn);
        row.Children.Add(playBtn);
        row.Children.Add(texts);

        _hostSlot = new Panel { Height = 1, IsVisible = false, Margin = new Thickness(0, 10, 0, 0) };
        var root = new StackPanel();
        root.Children.Add(row);
        root.Children.Add(_hostSlot);
        Child = root;
    }

    static MusicEmbedCard() =>
        EmbedProperty.Changed.AddClassHandler<MusicEmbedCard>((c, _) => c.OnEmbedChanged());

    private void OnEmbedChanged()
    {
        if (IsPlaying) VideoPlayerPool.Current.Stop();
        HasFailed = false;
        UpdateVisuals();
        ResolveGated();
    }

    /// <summary>滚动闸门：甩动中不发元数据请求，停稳再补（点播放走 Play 直达不等闸门）。</summary>
    private void ResolveGated()
    {
        var embed = Embed;
        if (embed is null) return;
        if (ScrollGate.IsActive)
        {
            ScrollGate.PostWhenIdle("music-resolve:" + embed.OriginalUrl, () =>
            { if (Embed == embed && VisualRoot is not null) ResolveGated(); });
            return;
        }
        _ = ResolveAsync();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ResolveGated();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (IsPlaying) VideoPlayerPool.Current.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private async Task ResolveAsync()
    {
        var embed = Embed;
        if (embed is null) return;
        if (await MusicMetadataResolver.TryResolveAsync(embed) && Embed == embed && VisualRoot is not null)
            UpdateVisuals();
    }

    public void Play()
    {
        var embed = Embed;
        if (embed is null) return;
        if (IsPlaying) { VideoPlayerPool.Current.Stop(); return; }
        if (!embed.CanPlayInApp)
        {
            // 短链还没解析出 id 时先解析一次，能播再播；确实不能播走外部打开（降级标注已在卡面）。
            if (embed.NeedsResolution) { _ = PlayAfterResolveAsync(embed); return; }
            OpenExternal();
            return;
        }
        if (PlayCommand is { } cmd && cmd.CanExecute(embed)) { cmd.Execute(embed); return; }
        if (!MusicPlayerJs.TryPlay(this, embed,
                stillCurrent: () => Embed == embed && VisualRoot is not null,
                onFailed: OpenExternal))
            OpenExternal();
    }

    private async Task PlayAfterResolveAsync(MusicEmbed embed)
    {
        await MusicMetadataResolver.TryResolveAsync(embed, retry: true);
        if (Embed != embed || VisualRoot is null) return;
        UpdateVisuals();
        if (embed.CanPlayInApp) Play(); else OpenExternal();
    }

    public void AttachWebView(Control view)
    {
        _hostSlot.Children.Clear();
        _hostSlot.Children.Add(view);
        IsPlaying = true;
        HasFailed = false;
        UpdateVisuals();
    }

    public void DetachWebView()
    {
        _hostSlot.Children.Clear();
        IsPlaying = false;
        UpdateVisuals();
    }

    public void OnWebViewLoadFailed()
    {
        HasFailed = true;
        IsPlaying = false;
        UpdateVisuals();
    }

    public void OnWebViewNavigated(string? url, bool isSuccess)
    {
        if (isSuccess && IsPlaying) _ = VideoPlayerPool.Current.ExecuteScriptAsync(MusicPlayerJs.Play);
    }

    private void OpenExternal()
    {
        var url = Embed?.OriginalUrl;
        if (string.IsNullOrEmpty(url)) return;
        if (OpenExternalCommand is { } cmd && cmd.CanExecute(url)) { cmd.Execute(url); return; }
        try { _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(url)); } catch { }
    }

    private void UpdateVisuals()
    {
        var embed = Embed;
        _title.Text = embed is null ? "" : embed.DisplayTitle
            + (string.IsNullOrEmpty(embed.DisplayArtist) ? "" : " - " + embed.DisplayArtist);
        var meta = embed?.PlatformName ?? "";
        if (HasFailed) meta += " · " + Loc.T("music.loadFailed");
        else if (embed?.DegradeNoteKey is { } key && !embed.CanPlayInApp) meta += " · " + Loc.T(key);
        else if (embed?.DegradeNoteKey is { } rkey) meta += " · " + Loc.T(rkey);
        _meta.Text = meta;
        _vipChip.IsVisible = embed?.IsVip == true;
        RemoteImage.SetUrl(_cover, embed?.CoverUrl);
        _cover.IsVisible = embed?.CoverUrl is not null;
        _coverFallback.IsVisible = embed?.CoverUrl is null;
        _playIcon.Data = FindIcon(IsPlaying ? "Ph.PauseFill" : "Ph.PlayFill");
        _hostSlot.IsVisible = IsPlaying;
    }

    private static StreamGeometry? FindIcon(string key) =>
        Application.Current is not null && Application.Current.TryFindResource(key, out var r) && r is StreamGeometry g ? g : null;
}
