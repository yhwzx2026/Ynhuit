using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using Avalonia.Controls;
using Avalonia.Platform;
using Ynhuit.Services;

namespace Ynhuit.Android;

/// <summary>
/// 视频播放器的 Android 宿主：官方 Avalonia.Controls.WebView 12.1.2（MIT，公开仓库
/// https://github.com/AvaloniaUI/Avalonia.Controls.WebView）的 NativeWebView，不需要商业许可证
/// （早前“需要 Avalonia Accelerate 商业许可证”的说法是错的——文档放在
/// docs.avaloniaui.net/accelerate/ 路径下造成的误读；仓库 License 就是 MIT）。
/// 全 App 只有一个实例（<see cref="VideoPlayerPool"/> 持有），点哪张卡片就挂到哪张卡片上；
/// 脱离视觉树时官方控件销毁底层 WebView，下次挂载时重建并重播待播地址（挂载前调用
/// <see cref="Load"/> 由控件排队、适配器建好后自动重放，不用自己记 pendingUrl）。
/// 官方控件自带：JS 开、DOM 存储开（环境参数默认值）、导航守卫
/// （<see cref="NativeWebView.NavigationStarted"/> 可取消）、主页面加载失败
/// （<see cref="NativeWebView.NavigationCompleted"/> 的 IsSuccess，断网/DNS 失败时为 false）、
/// 新窗口请求（<see cref="NativeWebView.NewWindowRequested"/>）、渲染进程崩溃
/// （<see cref="NativeWebView.ProcessTerminated"/>）。
/// 官方控件唯一缺的是视频全屏：它在 Android 下装的是一个空白 WebChromeClient，
/// 不实现 onShowCustomView，播放器里的全屏按钮点了没反应。所以只保留最小一块手写——
/// <see cref="NativeWebView.AdapterCreated"/> 后从平台句柄拿到系统 WebView，
/// 装一个只实现 onShowCustomView / onHideCustomView 的 FullscreenWebChromeClient，
/// 并补官方环境参数里没有的两个播放器必需项（混合内容放行、自动播放不需手势）；
/// 其余全部走官方控件。官方的空白 WebChromeClient 没有任何覆写，换掉它不丢任何行为。
/// 全屏：视频视图进 Activity decor 上的全屏容器、强制横屏、隐藏系统栏；WebView 本体留在卡片里，
/// 退出全屏后继续播不断流；返回键先退全屏（<see cref="TryExitFullscreen"/>，经
/// <see cref="VideoPlayerPool"/> 挂到 MainViewModel.HandleBack() 最前面）。
/// 已知与旧手写宿主的一处差别：官方客户端没有覆写 OnReceivedHttpError，主页面返回 HTTP 4xx/5xx
/// 时 NavigationCompleted 仍报成功（只报网络层失败）；这种情形播放器页自己会显示错误内容，
/// 不切兜底图。
/// 两处播放器配置（2026-12-08 真机问题，修法见 <see cref="VideoPlayerWeb"/>）：
/// ① YouTube 直接导航到 embed 地址没有 Referer，播放器报 153——Load() 里改走 iframe 包装页
/// （NavigateToString，baseUri 是应用标识）；② B 站嵌入页在移动端 UA 下自己跳到移动版播放器
/// mbplayer.html，导航守卫放行这条路，否则点播放直接跳系统浏览器；③ 宿主底色设成黑，不再白屏一闪。
/// </summary>
public sealed class AndroidVideoWebViewHost : NativeWebView, IVideoWebViewHost
{
    // ---- 全屏态（播放器全屏按钮 → WebChromeClient.onShowCustomView） ----
    private FrameLayout? _fullscreenContainer;
    private View? _fullscreenView;
    private WebChromeClient.ICustomViewCallback? _fullscreenCallback;
    private global::Android.Content.PM.ScreenOrientation _savedOrientation;
    private StatusBarVisibility _savedSystemUiVisibility;

    public Control View => this;

    public event EventHandler? LoadFailed;
    public event EventHandler<WebViewNavigatedEventArgs>? Navigated;

    /// <summary>文档嵌入模式（分享页卡内导航）；false = 视频嵌入模式（守卫只放行播放器域名）。
    /// 两种模式共用本宿主单实例，Load 时切换。</summary>
    private bool _webNavigation;
    private global::Android.Webkit.WebView? _nativeWebView;

    /// <summary>当前是否处于视频全屏（视频视图挂在 Activity decor 上的全屏容器里）。</summary>
    public bool IsFullscreen => _fullscreenView is not null;

    /// <summary>退出视频全屏（返回键先退全屏时调）；不在全屏时返回 false，调用方继续走正常返回。</summary>
    public bool TryExitFullscreen() => ExitFullscreen();

    public AndroidVideoWebViewHost()
    {
        NavigationStarted += OnNavigationStarted;
        NavigationCompleted += OnNavigationCompleted;
        NewWindowRequested += OnNewWindowRequested;
        ProcessTerminated += (_, _) => RaiseLoadFailed();
        AdapterCreated += OnAdapterCreated;
        AdapterDestroyed += OnAdapterDestroyed;
    }

    public void Load(string url, bool webNavigation = false)
    {
        _webNavigation = webNavigation;
        ApplyNativeSettings();
        try
        {
            // YouTube：直接导航到 embed 地址没有 Referer，播放器报 153（见 VideoPlayerWeb 顶部注释）；
            // 改走带真实来源的 iframe 包装页（NavigateToString → Android 侧 loadDataWithBaseURL，
            // baseUri 是应用标识 https://com.ynhuit.duxiva），其他播放器仍直接导航。
            if (VideoPlayerWeb.IsYouTubeEmbed(url))
                NavigateToString(VideoPlayerWeb.BuildYouTubePlayerHtml(url), VideoPlayerWeb.YouTubeBaseUri);
            else
                Navigate(new Uri(url));
        }
        catch { /* 适配器未建好时 Navigate 只排队不抛错；无效地址静默丢弃 */ }
    }

    public void LoadHtml(string html, Uri baseUri)
    {
        _webNavigation = false;
        ApplyNativeSettings();
        try { NavigateToString(html, baseUri); }
        catch { /* 适配器未建好时只排队；无效内容静默丢弃 */ }
    }

    public void StopLoading()
    {
        // 全屏中被停播（切页/滑出列表/换一张卡）：先退全屏、恢复方向与系统栏，
        // 再停加载，否则全屏容器会留下一块黑屏盖在界面上。
        ExitFullscreen();
        try
        {
            Stop();
            // about:blank 停掉正在播的视频（只停加载不够，音频会继续）。
            // 导航守卫放行 about:blank（见 OnNavigationStarted）。
            if (Source?.ToString() is not "about:blank") Navigate(new Uri("about:blank"));
        }
        catch { /* 宿主已销毁时静默 */ }
    }

    public async System.Threading.Tasks.Task<string?> ExecuteScriptAsync(string script)
    {
        try { return await InvokeScript(script); } catch { return null; }
    }

    internal void RaiseLoadFailed() => LoadFailed?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 适配器建好（底层系统 WebView 已创建）：拿到它，补官方环境参数里没有的播放器配置，
    /// 并装全屏客户端。此时待播地址的加载是异步投递的（官方适配器 NavigateCore 用
    /// WebViewDispatcher.InvokeAsync 投递 LoadUrl），本方法同步执行，所以配置一定赶在加载前生效。
    /// 适配器每次重建（脱离/重挂视觉树）都会重新进这里，配置跟着重做一遍。
    /// </summary>
    private void OnAdapterCreated(object? sender, WebViewAdapterEventArgs e)
    {
        var handle = (TryGetPlatformHandle() ?? e.TryGetPlatformHandle()) as IAndroidWebViewPlatformHandle;
        if (handle?.WebKitWebView == IntPtr.Zero) return;
        // DoNotTransfer：底层 WebView 归官方适配器所有，这里只拿一个托管包装来配设置、装全屏客户端；
        // 包装被回收不影响 Java 侧对象（适配器持有它，全屏客户端也被 WebView 持有）。
        var webView = Java.Lang.Object.GetObject<global::Android.Webkit.WebView>(
            handle!.WebKitWebView, global::Android.Runtime.JniHandleOwnership.DoNotTransfer);
        if (webView is null) return;
        _nativeWebView = webView;
        ApplyNativeSettings();
        webView.SetWebChromeClient(new FullscreenWebChromeClient(this));
    }

    /// <summary>按模式配原生 WebView：视频黑底防白闪；文档白底 + 双指缩放（分享页多为浅色排版）。</summary>
    private void ApplyNativeSettings()
    {
        var webView = _nativeWebView;
        if (webView is null) return;
        try
        {
            webView.SetBackgroundColor(_webNavigation
                ? global::Android.Graphics.Color.White
                : global::Android.Graphics.Color.Black);
            var s = webView.Settings;
            s.MixedContentMode = MixedContentHandling.AlwaysAllow; // B 站播放器/分享页会拉 http 资源
            s.MediaPlaybackRequiresUserGesture = false; // embed 地址带 autoplay=1，点了播放才加载
            s.JavaScriptCanOpenWindowsAutomatically = false;
            s.AllowFileAccess = false;
            s.BuiltInZoomControls = _webNavigation; // 文档页可双指缩放，视频页不缩放
            s.DisplayZoomControls = false;
        }
        catch { /* 适配器已销毁时静默 */ }
    }

    /// <summary>适配器销毁（宿主脱离视觉树）：底层 WebView 被官方控件销毁；全屏若还挂着先退掉，防黑屏残留。</summary>
    private void OnAdapterDestroyed(object? sender, WebViewAdapterEventArgs e) => ExitFullscreen();

    /// <summary>
    /// 嵌入页的导航守卫：只让播放器自己的域名和 about:blank 在 WebView 里跳
    /// （player.bilibili.com / YouTube 嵌入域 / YouTube 包装页的 baseUri；
    /// B 站嵌入页在移动端 UA 下自己跳到 www.bilibili.com/blackboard/webplayer/mbplayer.html，
    /// 这条也在放行名单里——之前没放，B 站点播放直接跳系统浏览器就是这个原因）。
    /// 播放器里的其他链接（视频标题、up 主主页等）一律交给系统浏览器，不让 WebView 整页被带走。
    /// 官方适配器对初始导航也会调一次 NavigationStarted（它自己在 NavigateCore 里补调），
    /// 所以放行名单必须含嵌入地址本身。放行名单本体在 <see cref="VideoPlayerWeb.IsEmbedUrl"/>，
    /// 共享代码，探针可直接验。
    /// </summary>
    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs e)
    {
        var url = e.Request?.ToString();
        if (url is null) return;
        if (_webNavigation)
        {
            // 文档模式：分享页重定向/子页都在卡内走（金山 singlesign、飞书 wiki 子页等）；
            // 只有非 http(s) 协议（调起 App 的 scheme）交系统，不让卡内整页被带走。
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || url == "about:blank") return;
            e.Cancel = true;
            OpenExternal(url);
            return;
        }
        if (VideoPlayerWeb.IsEmbedUrl(url)) return;
        e.Cancel = true;
        OpenExternal(url);
    }

    /// <summary>主页面导航完成：先报最终地址（文档卡识别登录墙降级），失败再报 LoadFailed 切兜底。</summary>
    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        Navigated?.Invoke(this, new WebViewNavigatedEventArgs(e.Request?.ToString(), e.IsSuccess));
        if (!e.IsSuccess) RaiseLoadFailed();
    }

    /// <summary>新窗口链接（target=_blank 等）：视频模式走系统浏览器；
    /// 文档模式 http(s) 在卡内导航（分享页里的子文档链接不跳出应用）。</summary>
    private void OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs e)
    {
        var url = e.Request?.ToString();
        if (url is null) return;
        e.Handled = true;
        if (_webNavigation && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            try { Navigate(new Uri(url)); return; } catch { /* 落回系统浏览器 */ }
        }
        OpenExternal(url);
    }

    private static void OpenExternal(string url)
    {
        try
        {
            var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(url));
            intent.AddFlags(ActivityFlags.NewTask);
            Application.Context.StartActivity(intent);
        }
        catch { /* 打不开浏览器时静默，播放器不受影响 */ }
    }

    /// <summary>
    /// 进全屏（播放器全屏按钮 → onShowCustomView）：视频视图放进 Activity decor 上的黑色全屏容器、
    /// 强制横屏（SensorLandscape，跟随设备横向）、隐藏状态栏与导航栏。
    /// WebView 本体一直留在卡片里不动，所以退出全屏后回到原卡片继续播、不重新加载、不断流。
    /// 拿不到 Activity（宿主比 Activity 活得久等极端情况）时拒绝全屏，通知 WebView 收回请求。
    /// </summary>
    internal void EnterFullscreen(View view, WebChromeClient.ICustomViewCallback callback)
    {
        if (_fullscreenView is not null) { try { callback.OnCustomViewHidden(); } catch { } return; }
        var activity = MainActivity.Current;
        var decor = activity?.Window?.DecorView as ViewGroup;
        if (activity is null || decor is null)
        {
            try { callback.OnCustomViewHidden(); } catch { }
            return;
        }
        _savedOrientation = activity.RequestedOrientation;
        _savedSystemUiVisibility = decor.SystemUiVisibility;
        _fullscreenCallback = callback;
        _fullscreenView = view;
        var container = new FrameLayout(activity)
        {
            Background = new global::Android.Graphics.Drawables.ColorDrawable(global::Android.Graphics.Color.Black),
        };
        container.AddView(view, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _fullscreenContainer = container;
        decor.AddView(container, new ViewGroup.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        activity.RequestedOrientation = global::Android.Content.PM.ScreenOrientation.SensorLandscape;
        HideSystemBars(activity);
    }

    /// <summary>
    /// 退全屏：视频视图从全屏容器摘下、回调通知 WebView（它自己把视频面接回去）、
    /// 恢复进全屏前的方向与系统栏。已不在全屏时是空操作，返回 false。
    /// 三路都会调到这里：播放器里再点全屏按钮（WebView 调 onHideCustomView）、
    /// 返回键（池子调 TryExitFullscreen）、停播/销毁（StopLoading / AdapterDestroyed）。
    /// </summary>
    internal bool ExitFullscreen()
    {
        if (_fullscreenView is null) return false;
        try
        {
            (_fullscreenView.Parent as ViewGroup)?.RemoveView(_fullscreenView);
            var activity = MainActivity.Current;
            if (_fullscreenContainer is not null)
                (activity?.Window?.DecorView as ViewGroup)?.RemoveView(_fullscreenContainer);
            _fullscreenContainer = null;
            _fullscreenView = null;
            _fullscreenCallback?.OnCustomViewHidden();
            _fullscreenCallback = null;
            if (activity is not null)
            {
                activity.RequestedOrientation = _savedOrientation;
                ShowSystemBars(activity);
            }
        }
        catch { /* 退出全屏时异常不抛到 UI */ }
        return true;
    }

    private static void HideSystemBars(Activity activity)
    {
        var window = activity.Window;
        if (window is null) return;
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var controller = window.InsetsController;
                controller?.Hide(WindowInsets.Type.StatusBars() | WindowInsets.Type.NavigationBars());
                if (controller is not null)
                    controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
            }
            else
            {
#pragma warning disable CA1416 // 已用 IsAndroidVersionAtLeast 分支，低版本走 SystemUiVisibility
                window.DecorView.SystemUiVisibility = (StatusBarVisibility)(
                    SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation | SystemUiFlags.ImmersiveSticky |
                    SystemUiFlags.LayoutStable | SystemUiFlags.LayoutHideNavigation | SystemUiFlags.LayoutFullscreen);
#pragma warning restore CA1416
            }
        }
        catch { /* 系统栏隐藏失败不影响播放 */ }
    }

    private void ShowSystemBars(Activity activity)
    {
        var window = activity.Window;
        if (window is null) return;
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                window.InsetsController?.Show(WindowInsets.Type.StatusBars() | WindowInsets.Type.NavigationBars());
            }
            else
            {
#pragma warning disable CA1416 // 已用 IsAndroidVersionAtLeast 分支，低版本走 SystemUiVisibility
                window.DecorView.SystemUiVisibility = _savedSystemUiVisibility;
#pragma warning restore CA1416
            }
        }
        catch { /* 系统栏恢复失败不影响播放 */ }
    }

    /// <summary>
    /// 全屏回调：播放器里的全屏按钮（B 站/YouTube 嵌入页自带）调 onShowCustomView 进全屏、
    /// 再点一次或播完调 onHideCustomView 退出。官方控件装的默认 WebChromeClient 不实现这两个回调，
    /// 所以全屏按钮原来点了没反应；这里只做转交，真正的进/出逻辑在宿主的
    /// <see cref="EnterFullscreen"/> / <see cref="ExitFullscreen"/> 里。
    /// </summary>
    private sealed class FullscreenWebChromeClient : WebChromeClient
    {
        private readonly AndroidVideoWebViewHost _host;
        public FullscreenWebChromeClient(AndroidVideoWebViewHost host) => _host = host;

        public override void OnShowCustomView(View? view, ICustomViewCallback? callback)
        {
            if (view is null || callback is null) return;
            _host.EnterFullscreen(view, callback);
        }

        public override void OnHideCustomView() => _host.ExitFullscreen();
    }
}
