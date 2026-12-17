using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Ynhuit.Services;

namespace Ynhuit.Controls;

/// <summary>
/// 文档嵌入卡的 WebView 降级层（2026-12-16 用户决定）：正文抓不到的平台（金山元数据、
/// 博客 OG、抓取失败等）不停在元数据卡/超链接，详情点开在卡内嵌 WebView 直接加载分享页，
/// 同 YouTube/B 站视频卡。层级：能抓正文→原生展开（不走这里）；抓不到→卡内 WebView；
/// WebView 落到登录墙/加载失败→FailedCommand 通知 VM 降级超链接（打开原链接 + 可强制重试）。
/// 宿主与视频卡共用 <see cref="VideoPlayerPool"/> 单活动实例：点开才挂、收起/脱离视觉树即摘下停加载；
/// feed 小卡不实例化本控件，省流量帧率。桌面/无头没有平台宿主时显示占位说明（不装已加载）。
/// </summary>
public class DocWebViewCard : Panel, IWebViewSlot
{
    public static readonly StyledProperty<string?> UrlProperty =
        AvaloniaProperty.Register<DocWebViewCard, string?>(nameof(Url));
    public string? Url { get => GetValue(UrlProperty); set => SetValue(UrlProperty, value); }

    /// <summary>展开态（VM ShowWebView）：true 才挂宿主加载，false 摘下停加载。</summary>
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<DocWebViewCard, bool>(nameof(IsActive));
    public bool IsActive { get => GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

    /// <summary>强制在卡内打开（登录墙降级后用户主动重试、想在卡内登录）：不再因登录墙自动降级。</summary>
    public static readonly StyledProperty<bool> IgnoreLoginWallProperty =
        AvaloniaProperty.Register<DocWebViewCard, bool>(nameof(IgnoreLoginWall));
    public bool IgnoreLoginWall { get => GetValue(IgnoreLoginWallProperty); set => SetValue(IgnoreLoginWallProperty, value); }

    /// <summary>WebView 打不开（参数 "login"=登录墙 / "fail"=加载失败）：VM 据此降级超链接。</summary>
    public static readonly StyledProperty<ICommand?> FailedCommandProperty =
        AvaloniaProperty.Register<DocWebViewCard, ICommand?>(nameof(FailedCommand));
    public ICommand? FailedCommand { get => GetValue(FailedCommandProperty); set => SetValue(FailedCommandProperty, value); }

    /// <summary>宿主已挂进这张卡（真机 WebView 正在显示分享页）。</summary>
    public bool IsShowing { get; private set; }

    private readonly Border _placeholder;
    private readonly TextBlock _placeholderText;
    private readonly Panel _hostSlot;

    public DocWebViewCard()
    {
        _placeholderText = new TextBlock
        {
            FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16),
        };
        _placeholder = new Border
        {
            CornerRadius = new CornerRadius(4), ClipToBounds = true,
            Child = _placeholderText,
        };
        _hostSlot = new Panel { IsVisible = false };
        Children.Add(_placeholder);
        Children.Add(_hostSlot);
        UpdatePlaceholder();
    }

    static DocWebViewCard()
    {
        IsActiveProperty.Changed.AddClassHandler<DocWebViewCard>((c, _) => c.OnActiveChanged());
        UrlProperty.Changed.AddClassHandler<DocWebViewCard>((c, _) => c.OnActiveChanged());
        IgnoreLoginWallProperty.Changed.AddClassHandler<DocWebViewCard>((c, _) => c.OnActiveChanged());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (IsActive) Activate();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // 滑走/切页/回列表：摘下宿主停加载，不留后台页面（同视频卡停播）。
        if (VideoPlayerPool.Current.CurrentSlot == this) VideoPlayerPool.Current.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnActiveChanged()
    {
        if (!IsActive)
        {
            if (VideoPlayerPool.Current.CurrentSlot == this) VideoPlayerPool.Current.Stop();
            return;
        }
        if (VisualRoot is not null) Activate();
    }

    /// <summary>挂共用宿主加载分享页（展开时调；探针可直接调验单实例互斥）。</summary>
    public void Activate()
    {
        if (string.IsNullOrEmpty(Url)) return;
        if (VideoPlayerPool.Current.CurrentSlot == this && IsShowing) return;
        if (!VideoPlayerPool.Current.TryShow(this, Url, webNavigation: true))
            UpdatePlaceholder(); // 无平台宿主（桌面）：占位说明，不标记失败、不装已加载
    }

    private void UpdatePlaceholder()
    {
        _placeholderText.Text = Loc.T(VideoPlayerPool.Current.HasPlatformHost
            ? "doc.webLoading" : "doc.webUnavailable");
        // 占位底色跟主题填充色（DynamicResource 在代码里取一次，主题切换时卡片多半已重建）。
        if (Application.Current is not null
            && Application.Current.TryFindResource("Dx.Brush.Fill", out var fill) && fill is IBrush brush)
            _placeholder.Background = brush;
        if (Application.Current is not null
            && Application.Current.TryFindResource("Dx.Brush.TextSecondary", out var fg) && fg is IBrush fgBrush)
            _placeholderText.Foreground = fgBrush;
    }

    // ---- IWebViewSlot（只由 VideoPlayerPool 调） ----

    public void AttachWebView(Control view)
    {
        _hostSlot.Children.Clear();
        _hostSlot.Children.Add(view);
        IsShowing = true;
        _hostSlot.IsVisible = true;
        _placeholder.IsVisible = false;
    }

    public void DetachWebView()
    {
        _hostSlot.Children.Clear();
        IsShowing = false;
        _hostSlot.IsVisible = false;
        _placeholder.IsVisible = true;
        UpdatePlaceholder();
    }

    public void OnWebViewLoadFailed() => ReportFailed("fail");

    public void OnWebViewNavigated(string? url, bool isSuccess)
    {
        // 落到登录墙（金山 account.kdocs.cn/passport、飞书 accounts.feishu.cn 等）：
        // 卡内打不开正文，停掉宿主降级超链接；用户强制重试时放行（可在卡内登录）。
        if (!isSuccess || url is null || IgnoreLoginWall) return;
        if (!DocEmbedCache.IsLoginWall(url)) return;
        VideoPlayerPool.Current.Stop();
        ReportFailed("login");
    }

    private void ReportFailed(string kind)
    {
        if (FailedCommand is { } cmd && cmd.CanExecute(kind)) cmd.Execute(kind);
    }
}
