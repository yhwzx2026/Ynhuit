using System;
using Avalonia.Controls;
using Ynhuit.Controls;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>
/// 视频播放器的平台宿主（一个原生 WebView 控件）。
/// 实现在平台项目里（Android：Ynhuit.Android/VideoWebViewHost.cs，官方
/// Avalonia.Controls.WebView 的 NativeWebView）；共享代码只认这个接口，不直接碰平台 API。
/// </summary>
public interface IVideoWebViewHost
{
    /// <summary>挂进卡片里的 Avalonia 控件（官方 NativeWebView）。</summary>
    Control View { get; }
    /// <summary>加载一个地址（已挂载时立即加载，未挂载时记下来、挂上后加载）。
    /// webNavigation=false 是视频嵌入模式：导航守卫只放行播放器域名，其余跳系统浏览器；
    /// true 是文档嵌入模式（2026-12-16）：分享页在卡内正常导航（重定向/子页都留在卡内），
    /// 只有非 http(s) 协议才交系统。两种模式共用同一个宿主实例。</summary>
    void Load(string url, bool webNavigation = false);
    /// <summary>加载一段 HTML（AcFun m3u8 极简播放页）；baseUri 是页面来源标识。</summary>
    void LoadHtml(string html, Uri baseUri);
    /// <summary>停掉当前加载/播放（切走、暂停时调；宿主本身不销毁，留给下次复用）。</summary>
    void StopLoading();
    /// <summary>在当前页执行 JS 并取字符串结果（音乐进度条 seek/查进度用）；失败返回 null。</summary>
    System.Threading.Tasks.Task<string?> ExecuteScriptAsync(string script);
    /// <summary>主页面加载失败（断网、解析不出等）：卡片据此切到兜底图。</summary>
    event EventHandler? LoadFailed;
    /// <summary>主页面一次导航完成（最终地址 + 是否成功）：文档卡据此识别登录墙降级超链接。</summary>
    event EventHandler<WebViewNavigatedEventArgs>? Navigated;
    /// <summary>当前是否处于视频全屏（Android：播放器全屏视图挂在 Activity decor 上）。</summary>
    bool IsFullscreen { get; }
    /// <summary>退出视频全屏（返回键先退全屏时调）；不在全屏时返回 false。</summary>
    bool TryExitFullscreen();
}

/// <summary>
/// 一次主页面导航完成的结果（文档卡识别登录墙用；视频卡不关心）。
public sealed class WebViewNavigatedEventArgs : EventArgs
{
    public WebViewNavigatedEventArgs(string? url, bool isSuccess) { Url = url; IsSuccess = isSuccess; }
    public string? Url { get; }
    public bool IsSuccess { get; }
}

/// <summary>能挂共用 WebView 宿主的卡片（视频卡 / 文档卡）。池子同一时间只挂一张。</summary>
public interface IWebViewSlot
{
    void AttachWebView(Control view);
    void DetachWebView();
    /// <summary>主页面加载失败（池子已停掉宿主）：卡片切自己的兜底态。</summary>
    void OnWebViewLoadFailed();
    /// <summary>主页面导航完成（最终地址）：文档卡识别登录墙；视频卡空实现。</summary>
    void OnWebViewNavigated(string? url, bool isSuccess);
}

/// <summary>
/// 共用 WebView 池：全 App 同一时间只存在一个活动的 WebView 宿主实例，视频卡与文档卡共用。
/// 点哪张卡片，宿主就挂到哪张卡片上（从上一张卡片上摘下来）；列表滑走、切页、进详情/回列表时
/// 卡片脱离视觉树即停——宿主被摘下并停掉加载，不会一张卡一个 WebView。
/// 桌面/无头环境没有平台宿主（PlatformFactory 为 null），TryShow 返回 false，调用方走占位/外部打开兜底。
/// </summary>
public sealed class VideoPlayerPool
{
    public static VideoPlayerPool Current { get; } = new();

    private VideoPlayerPool() { }

    /// <summary>平台宿主工厂：Android 在 CustomizeAppBuilder 里赋值；只在第一次播放时调一次。</summary>
    public Func<IVideoWebViewHost?>? PlatformFactory { get; set; }

    private IVideoWebViewHost? _host;
    private IWebViewSlot? _slot;
    /// <summary>当前宿主正在播的地址/HTML 标识：同槽换歌（胶囊下一首 Spotify/YTM）
    /// 地址不同必须重载，原来同槽直接返回成功、旧歌继续播新标题（2026-12-19 修）。</summary>
    private string? _currentKey;

    /// <summary>当前挂着宿主的卡片（没有时为 null）。</summary>
    public IWebViewSlot? CurrentSlot => _slot;

    /// <summary>当前是否处于视频全屏（Android 播放器全屏视图挂在 Activity decor 上）。</summary>
    public bool IsFullscreen => _host?.IsFullscreen == true;

    /// <summary>退出视频全屏（返回键时调）；不在全屏时返回 false，调用方继续走正常返回。</summary>
    public bool TryExitFullscreen() => _host?.TryExitFullscreen() == true;

    /// <summary>本设备有没有可用的站内播放器。</summary>
    public bool HasPlatformHost => PlatformFactory is not null;

    /// <summary>
    /// 在指定视频卡上播放：停掉当前卡，把共用宿主挂进这张卡、加载播放页。
    /// 没有平台宿主（桌面/无头）或 EmbedUrl 为空时返回 false，调用方走“外部打开”。
    /// </summary>
    public bool TryPlay(VideoEmbedCard card, VideoEmbed embed)
        => embed.EmbedUrl is not null && TryShow(card, embed.EmbedUrl, webNavigation: false);

    /// <summary>在指定视频卡上播一段 HTML 播放页（AcFun m3u8）；无平台宿主返回 false。</summary>
    public bool TryPlayHtml(IWebViewSlot card, string html)
    {
        // 同槽换内容（胶囊下一首）必须重载，不能因同 slot 直接返回。
        Stop();
        if (_host is null)
        {
            _host = PlatformFactory?.Invoke();
            if (_host is null) return false;
            _host.LoadFailed += OnHostLoadFailed;
            _host.Navigated += OnHostNavigated;
        }
        _slot = card;
        _currentKey = "html:" + html.GetHashCode(StringComparison.Ordinal);
        card.AttachWebView(_host.View);
        _host.LoadHtml(html, VideoPlayerWeb.YouTubeBaseUri);
        return true;
    }

    /// <summary>
    /// 把共用宿主挂进指定卡片并加载地址（视频嵌入 / 文档分享页两种导航模式）。
    /// 同一张卡重复调直接成功（不重载）；没有平台宿主返回 false，调用方走占位兜底。
    /// </summary>
    public bool TryShow(IWebViewSlot slot, string url, bool webNavigation)
    {
        if (_slot == slot && _host is not null && _currentKey == url) return true;
        Stop();
        if (_host is null)
        {
            _host = PlatformFactory?.Invoke();
            if (_host is null) return false;
            _host.LoadFailed += OnHostLoadFailed;
            _host.Navigated += OnHostNavigated;
        }
        _slot = slot;
        _currentKey = url;
        slot.AttachWebView(_host.View);
        _host.Load(url, webNavigation);
        return true;
    }

    /// <summary>停：当前卡片摘下宿主、宿主停掉加载（宿主实例保留，下次复用）。</summary>
    public void Stop()
    {
        _currentKey = null;
        if (_slot is not null)
        {
            var slot = _slot;
            _slot = null;
            slot.DetachWebView();
        }
        try { _host?.StopLoading(); } catch { /* 平台宿主异常不抛到 UI */ }
    }

    /// <summary>当前宿主页执行 JS（音乐 seek/进度）；无宿主返回 null。</summary>
    public System.Threading.Tasks.Task<string?> ExecuteScriptAsync(string script)
        => _host?.ExecuteScriptAsync(script) ?? System.Threading.Tasks.Task.FromResult<string?>(null);

    private void OnHostLoadFailed(object? sender, EventArgs e)
    {
        var slot = _slot;
        Stop();
        slot?.OnWebViewLoadFailed();
    }

    private void OnHostNavigated(object? sender, WebViewNavigatedEventArgs e)
        => _slot?.OnWebViewNavigated(e.Url, e.IsSuccess);
}
