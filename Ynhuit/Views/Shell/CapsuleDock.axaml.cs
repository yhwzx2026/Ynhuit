using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ynhuit.Controls;
using Ynhuit.Platform;
using Ynhuit.Services;
using Ynhuit.ViewModels.Shell;

namespace Ynhuit.Views.Shell;

/// <summary>
/// 底部 Dock（翻新第 4 步，2026-12-04）：GlassDock 砍掉后的替代。
/// 左侧一个创建帖子圆形按钮 + 右侧一个 TabbedPage 胶囊 dock（主页 / 通知 / 我的）。
/// TabbedPage 只做 tab 条：3 个占位 ContentPage（内容为空），真实页面仍走
/// MainShellViewModel.CurrentPage + PageContent——TabbedPage 会卸载非活动 tab 的内容
/// （tabprobe 实测 R2：切 tab 后只有选中页在可视树里），页面放它里面会丢滚动位置，所以不放。
/// 选中指示器是 TabItem.IndicatorTemplate 画的矮胶囊（24×6，品牌绿，居中，不裁剪——实测
/// 槽位 137×2 但模板子元素可溢出显示）；注意 IndicatorTemplate 只在 TabItem 上生效，
/// 设在 TabbedPage 上不会传到各 tab（tabprobe 实测）。
/// 尺寸（第十九刀比例，字号跟随）：胶囊高 = Chrome(56)，创建钮直径 = Chrome(53)
/// （差 3px；字号变化时该差仅 ±1px——Chrome(56)−Chrome(53) 在 0.85~1.3 档位里是 2.55~3.9），
/// 图标 = Chrome(22)，头像 = Chrome(28)。字号变化时 MainView 重建页面，dock 跟着重建。
/// Discover / Bots 不在 dock 里（用户拍板砍掉）：切到它们时 TabbedPage 保持上一个主 tab 的选中态
/// （TabbedPage 不接受 SelectedIndex = -1，实测会被纠回 0），页面照常由 MainShellViewModel.CurrentPage 显示；
/// 入口去向待用户定。
/// </summary>
public partial class CapsuleDock : UserControl
{
    private TabBarViewModel? _tabs;
    private bool _built;
    private bool _syncing;
    private int _lastIndex = -1;

    /// <summary>胶囊里三个 tab 的当前顺序（主页 / 通知 / 我的），由 UserSettings.DockOrder 决定；
    /// 旧存量里的 create / discover 键忽略、缺失的补在后面。所有下标 ↔ AppTab 的映射都走它，不写死 0/1/2。</summary>
    private List<AppTab> _order = new() { AppTab.Home, AppTab.Inbox, AppTab.Profile };
    private static readonly AppTab[] CapsuleTabs = { AppTab.Home, AppTab.Inbox, AppTab.Profile };

    private static IReadOnlyList<AppTab> NormalizeOrder(IReadOnlyList<string>? raw)
    {
        var tabs = (raw ?? Array.Empty<string>()).Select(k => k switch
        {
            "home" => (AppTab?)AppTab.Home,
            "inbox" => (AppTab?)AppTab.Inbox,
            "profile" => (AppTab?)AppTab.Profile,
            _ => null,   // 旧存量 create / discover 与未知键：忽略
        }).Where(t => t is not null).Select(t => t!.Value).Distinct().ToList();
        foreach (var t in CapsuleTabs) if (!tabs.Contains(t)) tabs.Add(t);
        return tabs;
    }

    private int IndexOf(AppTab tab) => _order.IndexOf(tab);
    private AppTab TabAt(int idx) => _order[idx];

    private double _h, _createD, _icon, _avatar, _capsuleW, _edge = 12, _bottom = 12;

    // 每 tab 的图标视觉（IconTemplate 工厂里建，ApplyTabState 按选中态切换）
    private readonly Dictionary<AppTab, (PathIcon Outline, PathIcon Fill)> _icons = new();
    // 每 tab 的刷新加载圆（IconTemplate 工厂里建，刷新进行时替掉图标；2026-12-08 下拉刷新阉割后，dock 点按刷新的唯一指示）
    private readonly Dictionary<AppTab, Controls.Spinner> _spinners = new();
    private (Image Img, PathIcon Fallback, Border Ring, Ellipse Dot)? _profileParts;
    private (Border Badge, TextBlock BadgeText)? _inboxBadge;

    /// <summary>胶囊高（dp，字号跟随后）。snap 截图核对用。</summary>
    public double CapsuleHeight => _h;
    /// <summary>创建钮直径（dp）。snap 截图核对用。</summary>
    public double CreateDiameter => _createD;
    /// <summary>当前让出的底部空间（DockInset.Reserve）。</summary>
    public double Reserve => IsVisible ? _bottom + _h + 8 : 0;

    public CapsuleDock()
    {
        InitializeComponent();
        VerticalAlignment = VerticalAlignment.Bottom;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        ComputeFontSizes();
        ApplyStaticSizes();
        DockTabs.SelectionChanged += OnTabsSelectionChanged;
        // TabItem 在 OnPointerPressed 里改选中后把事件标成 Handled，普通 += 订阅收不到（真实点击实测：指示器动了、页面不切）；
        // 必须 handledEventsToo 才能在冒泡到 TabbedPage 时执行命令。
        DockTabs.AddHandler(PointerPressedEvent, OnTabsPointerPressed, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        DockTabs.LayoutUpdated += (_, _) => ApplyTabItemSetup();
        CreateButton.Click += (_, _) => _tabs?.SelectCommand.Execute(AppTab.Create);
    }

    private void ComputeFontSizes()
    {
        _h = FontScale.Chrome(56);
        _createD = FontScale.Chrome(53);
        _icon = FontScale.Chrome(22);
        _avatar = FontScale.Chrome(28);
        _capsuleW = 3 * _h;   // 每格宽 = 胶囊高：首末格图标/头像圆心与胶囊端弧同心（2026-12-15）
    }

    private void ApplyStaticSizes()
    {
        Height = _bottom + _h;
        CreateButton.Width = CreateButton.Height = _createD;
        CreateButton.CornerRadius = new CornerRadius(_createD / 2);
        CreateIcon.Width = CreateIcon.Height = Math.Round(_createD * 0.45);
        Capsule.Width = _capsuleW;
        Capsule.Height = _h;
        Capsule.CornerRadius = new CornerRadius(_h / 2);
        DockTabs.Width = _capsuleW;
        DockTabs.Height = _h;
        DockTabs.Clip = RoundedRectClip(_capsuleW, _h, _h / 2);
    }

    /// <summary>圆角矩形裁剪（Avalonia 没有 RoundedRectGeometry，用 StreamGeometry 画）。</summary>
    private static Geometry RoundedRectClip(double w, double h, double r)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        ctx.BeginFigure(new Point(r, 0), isFilled: true);
        ctx.LineTo(new Point(w - r, 0));
        ctx.ArcTo(new Point(w, r), new Size(r, r), 0, false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(w, h - r));
        ctx.ArcTo(new Point(w - r, h), new Size(r, r), 0, false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(r, h));
        ctx.ArcTo(new Point(0, h - r), new Size(r, r), 0, false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(0, r));
        ctx.ArcTo(new Point(r, 0), new Size(r, r), 0, false, SweepDirection.Clockwise);
        ctx.EndFigure(isClosed: true);
        return g;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EnsureBuilt();
        SubscribeTabs();
        ApplyWidthLayout();
        ApplyTabItemSetup();
        PublishReserve();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) ApplyWidthLayout();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        UnsubscribeTabs();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_built) return;
        EnsureBuilt();
        ApplyTabItemSetup();
    }

    /// <summary>宽度相关：左右边距 + 下边距按屏宽算（沿用 GlassDock 的 clamp），改尺寸后重发 Reserve。</summary>
    private void ApplyWidthLayout()
    {
        var w = Math.Max(1, Bounds.Width);
        _edge = Math.Round(Math.Clamp(w * 0.03, 8, 18));
        _bottom = Math.Round(Math.Clamp(w * 0.028, 10, 18));
        Height = _bottom + _h;
        CreateButton.Margin = new Thickness(_edge, 0, 0, _bottom);
        Capsule.Margin = new Thickness(0, 0, _edge, _bottom);
        PublishReserve();
    }

    private void PublishReserve()
    {
        if (Parent is not Control host) return;
        var reserve = Reserve;
        if (Math.Abs(DockInset.GetReserve(host) - reserve) > 0.5) DockInset.SetReserve(host, reserve);
    }

    // NavigationPage 只把当前页留在可视树里：切到详情页时壳子被摘下（detach），回根时再挂回。
    // 所以 Tabs 的订阅不能只在 EnsureBuilt 里做一次——每次 attach 都要重新订阅，
    // 每次 detach 都要取消订阅（否则 detach 后还收通知；_built 为真时 EnsureBuilt 不会重跑）。
    private bool _subscribed;
    private void SubscribeTabs()
    {
        if (_tabs is null || _subscribed) return;
        _tabs.PropertyChanged += OnTabsChanged;
        UserSettings.Current.PropertyChanged += OnSettingsChanged;
        _subscribed = true;
    }

    private void UnsubscribeTabs()
    {
        if (_tabs is null || !_subscribed) return;
        _tabs.PropertyChanged -= OnTabsChanged;
        UserSettings.Current.PropertyChanged -= OnSettingsChanged;
        _subscribed = false;
    }

    /// <summary>DockOrder 变化 → 按新顺序重建胶囊 tab（设置页里改完立即生效；重启后从持久化值读回，同样生效）。</summary>
    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UserSettings.DockOrder)) RebuildTabs();
    }

    /// <summary>按当前 DockOrder 重建 TabbedPage 的页：顺序变了就整页换掉（TabItem 由 ApplyTabItemSetup 在
    /// LayoutUpdated 里重做）；图标/角标/头像的视觉引用随模板重建而失效，先清掉，等新模板建好再填。
    /// 注意：选中同步不能只在重建时做一次——TabbedPage 在布局实现新 TabItem 时会自动选中第 0 个，
    /// 会把同步盖掉；所以再发一次 Background 优先级的同步（晚于 Render 布局），等布局完成后再纠正。</summary>
    private void RebuildTabs()
    {
        if (!_built || _tabs is null) return;
        var order = NormalizeOrder(UserSettings.Current.DockOrder);
        if (order.SequenceEqual(_order)) return;
        _order = order.ToList();
        _icons.Clear();
        _spinners.Clear();
        _profileParts = null;
        _inboxBadge = null;
        _tabItemsSetup = false;
        DockTabs.Pages = _order.Select(MkPageFor).ToArray();
        SyncSelectedIndex();
        PostSyncSelectedIndex();
    }

    private ContentPage MkPageFor(AppTab tab) => tab switch
    {
        AppTab.Inbox => MkPage(tab, BuildIconTab("Ph.Bell", "Ph.BellFill", tab, withBadge: true)),
        AppTab.Profile => MkPage(tab, BuildAvatarTab()),
        _ => MkPage(tab, BuildIconTab("Ph.House", "Ph.HouseFill", tab, withBadge: false)),
    };

    private void EnsureBuilt()
    {
        var tabs = DataContext as TabBarViewModel;
        if (tabs is not null && !ReferenceEquals(tabs, _tabs))
        {
            UnsubscribeTabs();
            _tabs = tabs;
            SubscribeTabs();
        }
        if (_built) return;
        if (_tabs is null) return;
        _built = true;
        _order = NormalizeOrder(UserSettings.Current.DockOrder).ToList();
        DockTabs.Pages = _order.Select(MkPageFor).ToArray();
        // 初始选中要跟 Tabs.Selected 一致（不能总默认 Home）：社区页从通知切进来时，
        // dock 应显示通知选中。Bots/Discover 没有对应 tab，不动（TabbedPage 默认 0）。
        var initIdx = IndexOf(_tabs.Selected);
        if (initIdx >= 0)
        {
            _syncing = true;
            try { DockTabs.SelectedIndex = initIdx; }
            finally { _syncing = false; }
            _lastIndex = initIdx;
        }
        PostSyncSelectedIndex();   // 首次实现时 TabbedPage 也会自动选中第 0 个，布局完成后再纠正一次
    }

    /// <summary>布局完成后再同步一次选中（Background 优先级，晚于 Render 布局）：
    /// TabbedPage 实现新 TabItem 时自动选中第 0 个，同步写早了会被盖掉。</summary>
    private void PostSyncSelectedIndex()
    {
        Dispatcher.UIThread.Post(() => { SyncSelectedIndex(); ApplyTabState(); }, DispatcherPriority.Background);
    }

    private static ContentPage MkPage(AppTab tab, IDataTemplate iconTemplate)
    {
        var p = new ContentPage
        {
            // Header 留空：tab 条只显示图标，不显示文字；无障碍名直接写在 TabItem 上
            Icon = tab.ToString(),
            IconTemplate = iconTemplate,
            Content = null,   // 占位页：内容为空，真实页面在 PageContent 里
        };
        NavigationPage.SetHasNavigationBar(p, false);
        return p;
    }

    private static Geometry? Geo(string key) =>
        Application.Current?.TryFindResource(key, out var r) == true ? r as Geometry : null;

    /// <summary>图标 tab（主页 / 通知）：描边 + 实心两套 PathIcon，选中时切实心 + 品牌绿；通知带角标。</summary>
    private IDataTemplate BuildIconTab(string outlineKey, string fillKey, AppTab tab, bool withBadge)
    {
        return new FuncDataTemplate<object>((_, _) =>
        {
            var outline = new PathIcon
            {
                Data = Geo(outlineKey), Width = _icon, Height = _icon,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            outline.Bind(PathIcon.ForegroundProperty, outline.GetResourceObservable("Dx.Brush.TextPrimary"));
            var fill = new PathIcon
            {
                Data = Geo(fillKey), Width = _icon, Height = _icon, IsVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            fill.Bind(PathIcon.ForegroundProperty, fill.GetResourceObservable("Dx.Brush.Brand"));
            var panel = new Panel { Width = _icon + 8, Height = _icon + 8 };
            panel.Children.Add(outline);
            panel.Children.Add(fill);
            // 刷新加载圆：平时隐藏，点按刷新进行时替掉图标（IsSpinning=true 常驻，
            // 可见性变化时 Spinner 自己订阅 / 退订 FrameClock）
            var spinner = new Controls.Spinner
            {
                Width = _icon, Height = _icon, IsVisible = false, IsSpinning = true,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            spinner.Bind(Controls.Spinner.ForegroundProperty, spinner.GetResourceObservable("Dx.Brush.Brand"));
            panel.Children.Add(spinner);
            _spinners[tab] = spinner;
            if (withBadge)
            {
                var bh = Math.Round(Math.Clamp(_icon * 0.72, 14, 18));
                var badgeText = new TextBlock
                {
                    FontWeight = FontWeight.Bold, Foreground = Brushes.White,
                    FontSize = Math.Round(bh * 0.62),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                var badge = new Border
                {
                    Child = badgeText, IsVisible = false, IsHitTestVisible = false,
                    Height = bh, MinWidth = bh, CornerRadius = new CornerRadius(bh / 2),
                    Padding = new Thickness(Math.Round(bh * 0.24), 0),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -2, 0, 0),
                };
                badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable("Dx.Brush.Danger"));
                panel.Children.Add(badge);
                _inboxBadge = (badge, badgeText);
            }
            _icons[tab] = (outline, fill);
            ApplyTabState();
            return panel;
        });
    }

    /// <summary>「我的」tab：头像缩小版（圆形裁剪 + 未登录时默认 Ph.User 图标）+ 选中时品牌绿圈 + 在线绿点。</summary>
    private IDataTemplate BuildAvatarTab()
    {
        return new FuncDataTemplate<object>((_, _) =>
        {
            var img = new Image
            {
                Stretch = Stretch.UniformToFill, Width = _avatar, Height = _avatar,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            RemoteImage.SetDecodeWidth(img, 64);
            var clip = new Border
            {
                Width = _avatar, Height = _avatar, CornerRadius = new CornerRadius(_avatar / 2),
                ClipToBounds = true, Child = img,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var fallback = new PathIcon
            {
                Data = Geo("Ph.User"), Width = _icon, Height = _icon,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            fallback.Bind(PathIcon.ForegroundProperty, fallback.GetResourceObservable("Dx.Brush.TextSecondary"));
            var ring = new Border
            {
                Width = _avatar, Height = _avatar, CornerRadius = new CornerRadius(_avatar / 2),
                BorderThickness = new Thickness(2), IsVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            ring.Bind(Border.BorderBrushProperty, ring.GetResourceObservable("Dx.Brush.Brand"));
            var dot = new Ellipse
            {
                Width = 10, Height = 10, IsVisible = false, IsHitTestVisible = false,
                Fill = new SolidColorBrush(Color.Parse("#14C8B4")), StrokeThickness = 2,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 3, 3),
            };
            dot.Bind(Shape.StrokeProperty, dot.GetResourceObservable("Dx.Brush.Background"));
            var panel = new Panel { Width = _avatar + 8, Height = _avatar + 8 };
            panel.Children.Add(fallback);
            panel.Children.Add(clip);
            panel.Children.Add(ring);
            panel.Children.Add(dot);
            // 刷新加载圆：平时隐藏，点按刷新进行时替掉头像（与图标 tab 同款）
            var spinner = new Controls.Spinner
            {
                Width = _icon, Height = _icon, IsVisible = false, IsSpinning = true,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            spinner.Bind(Controls.Spinner.ForegroundProperty, spinner.GetResourceObservable("Dx.Brush.Brand"));
            panel.Children.Add(spinner);
            _spinners[AppTab.Profile] = spinner;
            _profileParts = (img, fallback, ring, dot);
            ApplyTabState();
            return panel;
        });
    }

    /// <summary>TabItem 生成后（load 时）：定高 = 胶囊高、指示器模板、无障碍名、初始选中。
    /// TabItem 在 TabbedPage 第一次 layout 时才生成，attach 时可能还没有——LayoutUpdated 里补调。</summary>
    private bool _tabItemsSetup;
    private void ApplyTabItemSetup()
    {
        if (_tabItemsSetup) return;
        var items = DockTabs.GetVisualDescendants().OfType<TabItem>().ToArray();
        if (items.Length == 0) return;
        _tabItemsSetup = true;
        var names = _order.Select(t => t switch { AppTab.Home => "dock.home", AppTab.Inbox => "dock.inbox", _ => "dock.me" }).ToArray();
        var indicator = new FuncDataTemplate<object>((_, _) => new Border
        {
            Width = 24, Height = 6, CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.Parse("#22D36B")),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        for (var i = 0; i < items.Length; i++)
        {
            var ti = items[i];
            ti.MinHeight = _h;
            ti.Height = _h;
            ti.IndicatorTemplate = indicator;
            if (i < names.Length) AutomationProperties.SetName(ti, Loc.T(names[i]));
        }
        SyncSelectedIndex();
        ApplyTabState();
    }

    private void OnTabsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_tabs is null) return;
        switch (e.PropertyName)
        {
            case nameof(TabBarViewModel.Selected):
                SyncSelectedIndex();   // 先同步 tab 条，再按有效选中态刷图标（Bots 时保持上一个主 tab）
                ApplyTabState();
                break;
            case nameof(TabBarViewModel.AvatarUrl):
            case nameof(TabBarViewModel.InboxBadge):
            case nameof(TabBarViewModel.InboxBadgeText):
            case nameof(TabBarViewModel.HasInboxBadge):
            case nameof(TabBarViewModel.IsUserOnline):
            case nameof(TabBarViewModel.IsHomeRefreshing):
            case nameof(TabBarViewModel.IsInboxRefreshing):
            case nameof(TabBarViewModel.IsProfileRefreshing):
                ApplyTabState();
                break;
        }
    }

    /// <summary>测试用：某 tab 的 dock 图标当前是不是加载圆。</summary>
    public bool TestIsSpinnerVisible(AppTab tab) => _spinners.TryGetValue(tab, out var s) && s.IsVisible;

    /// <summary>测试用：某 tab 的 dock 正常图标当前是不是可见（刷新时应为 false）。</summary>
    public bool TestIsIconVisible(AppTab tab)
    {
        if (_icons.TryGetValue(tab, out var parts)) return parts.Outline.IsVisible || parts.Fill.IsVisible;
        if (tab == AppTab.Profile && _profileParts is { } ap) return ap.Fallback.IsVisible || ap.Img.IsVisible;
        return false;
    }

    /// <summary>dock 上实际选中的主 tab（TabbedPage 的 SelectedIndex 为准；还没选中时退到 Tabs.Selected）。</summary>
    private AppTab EffectiveTab()
    {
        var idx = DockTabs.SelectedIndex;
        if (idx >= 0 && idx < _order.Count) return TabAt(idx);
        return _tabs?.Selected switch { AppTab.Home => AppTab.Home, AppTab.Inbox => AppTab.Inbox, AppTab.Profile => AppTab.Profile, _ => AppTab.Home };
    }

    /// <summary>按 Tabs.Selected 更新图标选中态（描边/实心、头像绿圈、在线点、角标、头像地址）。</summary>
    private void ApplyTabState()
    {
        if (_tabs is null) return;
        var sel = EffectiveTab();
        foreach (var (tab, parts) in _icons)
        {
            var on = tab == sel;
            parts.Outline.IsVisible = !on;
            parts.Fill.IsVisible = on;
        }
        if (_profileParts is { } ap)
        {
            ap.Ring.IsVisible = sel == AppTab.Profile;
            ap.Dot.IsVisible = _tabs.IsUserOnline;
            var url = _tabs.AvatarUrl;
            if (RemoteImage.GetUrl(ap.Img) != url) RemoteImage.SetUrl(ap.Img, url);
        }
        if (_inboxBadge is { } ib)
        {
            ib.Badge.IsVisible = _tabs.HasInboxBadge;
            if (_tabs.HasInboxBadge) ib.BadgeText.Text = _tabs.InboxBadgeText;
        }
        // 点按刷新进行中：对应 tab 的图标换成加载圆（2026-12-08：下拉刷新阉割后唯一的刷新指示）。
        // 放在 ApplyTabState 最后：选中态 / 角标 / 头像圈先按正常态刷一遍，再由刷新态覆盖。
        foreach (var (tab, spinner) in _spinners)
        {
            var refreshing = _tabs.IsTabRefreshing(tab);
            spinner.IsVisible = refreshing;
            if (!refreshing)
            {
                // 刷完恢复：头像 Fallback / Img 的可见性只有这里管（普通态从不碰它俩，头像有图时 Fallback 被盖在下面）
                if (tab == AppTab.Profile && _profileParts is { } ap0) { ap0.Fallback.IsVisible = true; ap0.Img.IsVisible = true; }
                continue;
            }
            if (_icons.TryGetValue(tab, out var parts)) { parts.Outline.IsVisible = false; parts.Fill.IsVisible = false; }
            if (tab == AppTab.Inbox && _inboxBadge is { } ib2) ib2.Badge.IsVisible = false;
            if (tab == AppTab.Profile && _profileParts is { } ap2)
            {
                ap2.Fallback.IsVisible = false;
                ap2.Img.IsVisible = false;
                ap2.Ring.IsVisible = false;
                ap2.Dot.IsVisible = false;
            }
        }
    }

    /// <summary>Tabs.Selected → TabbedPage.SelectedIndex。Bots/Discover/Create 在 dock 里没有对应 tab，
    /// 不动 SelectedIndex（保留上一个主 tab 的选中态——就像从某个 tab 点进详情页时 tab 仍选中）。</summary>
    private void SyncSelectedIndex()
    {
        if (_tabs is null || _syncing) return;
        var idx = IndexOf(_tabs.Selected);
        if (idx < 0) return;   // TabbedPage 不接受 -1（实测会被纠回 0），所以直接不动
        if (DockTabs.SelectedIndex == idx) { _lastIndex = idx; return; }
        _syncing = true;
        try { DockTabs.SelectedIndex = idx; }
        finally { _syncing = false; }
        _lastIndex = DockTabs.SelectedIndex;
    }

    /// <summary>
    /// TabbedPage 选中变化：只记 _lastIndex，不执行命令。
    /// 命令只走 PointerPressed（真实按压）——TabbedPage 首次实现时会自动选中第 0 个 tab，
    /// 若这里执行 SelectCommand(Home) 会 PopToRoot，把刚 push 进来的社区页/关于页自己弹掉
    /// （社区场景实测：push 后截图只剩首页）。键盘切 tab 不再导航（桌面端小回归，见注）。
    /// </summary>
    private void OnTabsSelectionChanged(object? sender, PageSelectionChangedEventArgs e)
    {
        _lastIndex = DockTabs.SelectedIndex;
    }

    /// <summary>
    /// 点 tab（真实按压）：执行 SelectCommand（先 PopToRoot 再切 tab；重 tap 已选中的 tab 也回根）。
    /// TabItem 在 press-down 时就改选中，所以新 tab 与重 tap 都到这里；SelectionChanged 不再执行命令，
    /// 这里不需要再用 200ms 窗口区分。
    /// </summary>
    private void OnTabsPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        try { Haptics.Tick(); } catch { }
        if (_tabs is null) return;
        if (e.Source is not Visual v) return;
        var item = v as TabItem ?? v.FindAncestorOfType<TabItem>();
        if (item is null) return;
        var items = DockTabs.GetVisualDescendants().OfType<TabItem>().ToArray();
        var idx = Array.IndexOf(items, item);
        if (idx < 0 || idx >= _order.Count) return;
        var tab = TabAt(idx);
        _tabs.SelectCommand.Execute(tab);
    }
}
