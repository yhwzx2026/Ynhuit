using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Post;

/// <summary>
/// 文档嵌入卡状态（%[平台](链接)，2026-12-16）：
/// 信息流小卡（平台标识 + 图标/封面缩略 + 标题 + 首段摘要一行，不撑爆 feed、不加载 WebView）；
/// 详情文档卡三层降级：能抓正文→点按展开全文原生渲染；抓不到（金山元数据/OG/抓取失败/未知平台）
/// →点按卡内 WebView 加载分享页（同视频卡共用单宿主）；WebView 落登录墙/加载失败
/// →降级超链接（注明原因 + 打开原链接 + 可强制在卡内重试登录）。
/// 加载中骨架占位；卡内「打开原链接」+ 手动刷新常驻。
/// </summary>
public sealed partial class DocCardViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private bool _loadStarted;

    public DocCardViewModel(AppServices app, DocEmbed embed, bool compact = false)
    {
        _app = app;
        Embed = embed;
        IsCompact = compact;
        Document = app.DocCards.Peek(embed);
        if (Document is not null) _loadStarted = true;
        if (embed.Platform == DocPlatform.Unknown) Error = DocFetchError.Unsupported;
    }

    public DocEmbed Embed { get; }
    public string Key => Embed.Key;
    /// <summary>信息流小卡形态（不展开，点卡进帖子详情由外层处理）。</summary>
    public bool IsCompact { get; }
    public string PlatformName => Embed.PlatformName;
    public string BadgeText => Embed.BadgeText;
    public IBrush BadgeBrush => SolidColorBrush.Parse(Embed.BadgeColor);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitleText), nameof(SummaryText), nameof(HasSummary),
        nameof(IconText), nameof(HasIconText), nameof(IconUrl), nameof(HasIconUrl),
        nameof(CoverUrl), nameof(HasCover), nameof(HasBody), nameof(NeedsWebView),
        nameof(IsLoaded), nameof(ExpandedMarkdown), nameof(ShowMarkdown), nameof(ShowWebView),
        nameof(ShowWebFallback), nameof(ShowActions), nameof(ExpandText))]
    public partial DocDocument? Document { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    public partial bool IsFetching { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFailed), nameof(ErrorText), nameof(IsLoading),
        nameof(NeedsWebView), nameof(ShowWebView), nameof(ShowWebFallback),
        nameof(ShowActions), nameof(ExpandText))]
    public partial DocFetchError Error { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandText), nameof(ShowMarkdown), nameof(ShowWebView),
        nameof(ShowWebFallback), nameof(HasWebLoginHint))]
    public partial bool IsExpanded { get; private set; }

    /// <summary>WebView 打不开的原因（"login" 登录墙 / "fail" 加载失败）；空 = 没打不开过。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWebView), nameof(ShowWebFallback), nameof(WebBlockedText),
        nameof(HasWebLoginHint), nameof(ShowLoginInCard))]
    public partial string WebBlockedKind { get; private set; } = "";

    /// <summary>用户强制在卡内打开（登录墙降级后重试、想在卡内登录）：不再自动降级。</summary>
    [ObservableProperty]
    public partial bool WebViewForce { get; private set; }

    /// <summary>WebView 区展开高度（480 ↔ 720），长文档可拉高看。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WebViewHeight), nameof(TallText))]
    public partial bool WebViewTall { get; private set; }

    public bool IsLoaded => Document is not null;
    public bool IsFailed => Document is null && Error != DocFetchError.None;
    public bool IsLoading => Document is null && !IsFailed;
    public string TitleText => Document?.Title ?? Embed.Url;
    public string SummaryText => Document?.Summary ?? "";
    public bool HasSummary => SummaryText.Length > 0;
    public string? IconText => Document?.IconText;
    public bool HasIconText => !string.IsNullOrEmpty(IconText);
    /// <summary>作者头像（金山元数据 creator.avatar 等），摘要行前小圆图。</summary>
    public string? IconUrl => Document?.IconUrl;
    public bool HasIconUrl => !string.IsNullOrEmpty(IconUrl);
    public string? CoverUrl => Document?.CoverUrl; // 图标不当封面（2026-12-16 腾讯图标拉大）
    public bool HasCover => !string.IsNullOrEmpty(CoverUrl);
    public string ExpandedMarkdown => Document?.Markdown ?? "";
    /// <summary>正文抓到了（原生展开）；false 走 WebView 降级层。</summary>
    public bool HasBody => Document?.BodyAvailable == true;
    /// <summary>详情展开走卡内 WebView：只有元数据/OG、或抓取失败（链接本身没坏）、或未知平台。
    /// BadLink（链接里找不到文档）不试 WebView，直接超链接。feed 小卡永不加载 WebView。</summary>
    public bool NeedsWebView => !IsCompact
        && ((Document is not null && !Document.BodyAvailable)
            || (IsFailed && Error != DocFetchError.BadLink));
    public bool ShowMarkdown => IsExpanded && HasBody;
    public bool ShowWebView => IsExpanded && NeedsWebView && WebBlockedKind.Length == 0;
    /// <summary>加载失败的展开兜底面板；登录墙不展开面板，收回元数据卡面（用户拍板 2026-12-16：
    /// 不在帖子详情自动嵌 WebView 显示登录页，检测登录重定向保持卡面形态）。</summary>
    public bool ShowWebFallback => IsExpanded && NeedsWebView && WebBlockedKind == "fail";
    /// <summary>卡面登录提示行（登录墙收回卡面后显示，文件名/作者/大小卡面不变）。</summary>
    public bool HasWebLoginHint => !IsExpanded && WebBlockedKind == "login";
    /// <summary>「在卡内登录」入口：点开才嵌 WebView 登录页，登录一次 cookie 留存之后直接出正文。</summary>
    public bool ShowLoginInCard => !IsCompact && WebBlockedKind == "login";
    public bool ShowActions => !IsCompact && (IsLoaded || IsFailed);
    public double WebViewHeight => WebViewTall ? 720 : 480;
    public string TallText => Loc.T(WebViewTall ? "doc.shorter" : "doc.taller");
    public string WebBlockedText => Loc.T(WebBlockedKind == "login" ? "doc.webLoginWall" : "doc.webFailed");
    public string ExpandText => Loc.T(IsExpanded ? "doc.collapse"
        : NeedsWebView ? "doc.openInCard" : "doc.expand");

    public string ErrorText => Error switch
    {
        DocFetchError.NotPublic => Loc.T("doc.errNotPublic"),
        DocFetchError.Closed => Loc.T("doc.errClosed"),
        DocFetchError.Network => Loc.T("doc.errNetwork"),
        DocFetchError.BadLink => Loc.T("doc.errBadLink"),
        DocFetchError.Unsupported => Loc.T("doc.errUnsupported", Embed.Label),
        _ => "",
    };

    /// <summary>触发抓取（详情构造/卡片挂载时调）；重复调只拉一次，失败负缓存防轰炸。</summary>
    public void EnsureLoaded()
    {
        if (_loadStarted || Embed.Platform == DocPlatform.Unknown) return;
        _loadStarted = true;
        _ = LoadAsync(force: false);
    }

    private async Task LoadAsync(bool force)
    {
        IsFetching = true;
        try
        {
            var result = await _app.DocCards.ResolveAsync(Embed, force);
            // 信息流小卡回填改高：滚动中攒到停稳再应用；详情卡（非 compact）直接应用
            if (IsCompact)
                ScrollGate.PostWhenIdle("doc-apply:" + Key, () => Apply(result));
            else
                Apply(result);
        }
        finally { IsFetching = false; }
    }

    private void Apply(DocFetchResult result)
    {
        if (result.Document is { } doc) { Document = doc; Error = DocFetchError.None; }
        else Error = result.Error;
    }

    /// <summary>点卡：详情展开/收起（正文原生渲染或卡内 WebView）；链接本身坏了才直接打开原链接；
    /// 信息流小卡不处理（外层进详情）。</summary>
    [RelayCommand]
    private void Toggle()
    {
        if (IsCompact) return;
        if (IsLoaded || NeedsWebView) IsExpanded = !IsExpanded;
        else if (IsFailed) _app.OpenUrlExternal(Embed.Url); // 文档已定义链接：原处理
    }

    /// <summary>WebView 打不开：登录墙收回元数据卡面（不嵌登录页）+ 卡面提示 + 在卡内登录入口；
    /// 加载失败展开兜底面板降级超链接。</summary>
    [RelayCommand]
    private void MarkWebBlocked(string? kind)
    {
        WebBlockedKind = kind is "login" ? "login" : "fail";
        if (WebBlockedKind == "login") IsExpanded = false;
    }

    /// <summary>降级后强制在卡内重试（可在卡内登录金山/飞书，登录态留在应用 WebView 里）。</summary>
    [RelayCommand]
    private void RetryWebView()
    {
        WebViewForce = true;
        WebBlockedKind = "";
        IsExpanded = true;
    }

    [RelayCommand]
    private void ToggleTall() => WebViewTall = !WebViewTall;

    [RelayCommand]
    private void OpenOriginal() => _app.OpenUrlExternal(Embed.Url); // 文档已定义链接：原处理

    /// <summary>手动刷新：清缓存重拉（文档更新后看新版）。</summary>
    [RelayCommand]
    private Task Refresh()
    {
        _loadStarted = true;
        WebBlockedKind = "";
        WebViewForce = false;
        return LoadAsync(force: true);
    }
}
