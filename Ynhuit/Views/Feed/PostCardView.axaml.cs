using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Ynhuit.Controls;
using Ynhuit.Platform;
using Ynhuit.Services.Perf;
using Ynhuit.ViewModels.Feed;

namespace Ynhuit.Views.Feed;

public partial class PostCardView : UserControl
{
    private bool _attached;
    private PostCardViewModel? _vm;

    public PostCardView()
    {
        using (StallProbe.Enter("card.create"))
            InitializeComponent();
        ClipToBounds = true;
        // 文字弹簧反馈逐段（2026-12-31 修误触发陷卡）：频道段（头像+频道名）/标题/
        // 正文预览各自一段，按哪段只缩哪段（0.96，Press=Snappy 520/38、Release=320/22、
        // 初速 9，同旧版 BreathFeedback 参数）；菜单/翻译/订阅胶囊/媒体/操作栏不动。频道行整控件
        // 不缩，DrawnPostDisplay 变换头像圆+首字+频道名，叠加的头像图岛按同一
        // ChannelPressScale 同步缩放（锚点同为头像中心），与自绘段不脱节。
        // 上一版按下即 Pointer.Capture 到文字区：ScrollViewer 拿不到滚动手势，
        // 从文字区起滑整卡陷住划不动——本版绝不捕获、绝不标 Handled，滚动不吞；
        // 且按下先等 90ms 确认不是起滑（移动超 8px 直接取消、弹簧不触发不震），
        // 快点则在松手时补一次完整呼吸。滑动修复（回收面板/定版卡高/预热）未动。
        foreach (var drawn in new Control[] { TitleDrawn, BodyDrawn })
        {
            BreathFeedback.SetIsEnabled(drawn, true);
            BreathFeedback.SetScale(drawn, 0.96);
            BreathFeedback.SetOverlay(drawn, false);
        }
        // 头像图岛与频道段同变换：缩放系数只读 ChannelDrawn.ChannelPressScale，
        // 锚点头像中心（Border 28×28 在 Margin 16,12，中心即自绘头像中心）。
        _channelAvatarScale = new ScaleTransform(1, 1);
        ChannelAvatarIcon.RenderTransform = _channelAvatarScale;
        ChannelAvatarIcon.RenderTransformOrigin = RelativePoint.Center;
        ChannelDrawn.PropertyChanged += (_, e) =>
        {
            if (e.Property == DrawnPostDisplay.ChannelPressLevelProperty)
                SyncChannelAvatarScale();
        };
        _pressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _pressTimer.Tick += (_, _) => ActivatePress();
        HookPress(ChannelDrawn);
        HookPress(TitleDrawn);
        HookPress(BodyDrawn);
        // 引用微卡懒拉取：卡片真正挂到视觉树（虚拟化实现到视口附近）才按 id 拉原帖摘要，
        // 不为整页信息流预拉；回收重绑时 EnsureQuotedLoaded 内部去重、防串卡。
        DataContextChanged += (_, _) =>
        {
            using var _probe = StallProbe.Enter("card.bind");
            EndPress();
            ChannelDrawn.ResetChannelPress();   // 回收重绑无残留缩放（头像图岛随之归 1）
            SyncChannelAvatarScale();
            if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = DataContext as PostCardViewModel;
            if (_vm is not null) _vm.PropertyChanged += OnVmPropertyChanged;
            SyncSubtree();
            SyncMetrics();
            if (_attached) _vm?.EnsureQuotedLoaded();
        };
        SyncSubtree();
        // 自绘区点按分区：频道行（头像/名称）进社区/主页，标题/标识/正文进详情。
        // Tapped 手势与滚动拖动区分（拖动不触发），菜单岛是真控件不走这里。
        ChannelDrawn.Tapped += (_, e) =>
        {
            if (DataContext is not PostCardViewModel vm) return;
            var p = e.GetPosition(ChannelDrawn);
            // 右侧交互岛（订阅胶囊+翻译+菜单）是真控件自带点按；岛间空隙落到这里按进详情算
            var islandW = vm.ShowSubscribeCapsule ? 168 : 98;
            if (p.X < ChannelDrawn.Bounds.Width - islandW) vm.OpenHeaderCommand.Execute(null);
            else vm.OpenCommand.Execute(null);
        };
        TitleDrawn.Tapped += (_, _) =>
            (DataContext as PostCardViewModel)?.OpenCommand.Execute(null);
        BodyDrawn.Tapped += (_, _) =>
            (DataContext as PostCardViewModel)?.OpenCommand.Execute(null);
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PostCardViewModel.IsCompact))
        {
            SyncSubtree();
            SyncMetrics();
            InvalidateMeasure();
        }
        else if (e.PropertyName == nameof(PostCardViewModel.HasCrosspost))
        {
            SyncMetrics();
        }
        else if (e.PropertyName == nameof(PostCardViewModel.IsTranslated))
        {
            // 译文/原文切换改标题/正文行数：重测让面板按新槽高排版（锚点吸收位移）
            InvalidateMeasure();
        }
    }

    /// <summary>绑定零分配方向（P1）：紧凑/完整两棵子树只挂当前用的那棵。
    /// 以前两棵都在树里靠 IsVisible 切换——隐藏的那棵照样全量绑定、加载图片、
    /// 实现嵌入卡，回收重绑每张卡付双份。摘下的子树引用留着，切换时挂回。</summary>
    private void SyncSubtree()
    {
        var compact = _vm?.IsCompact == true;
        var want = compact ? (Avalonia.Controls.Control)CompactRoot : FullRoot;
        var drop = compact ? (Avalonia.Controls.Control)FullRoot : CompactRoot;
        if (CardRoot.Children.Contains(drop)) CardRoot.Children.Remove(drop);
        if (!CardRoot.Children.Contains(want))
            CardRoot.Children.Insert(0, want);
    }

    /// <summary>固定槽位高度（随字号系数）：引用微卡固定高，标题 1~2 行都不改卡高。</summary>
    private void SyncMetrics()
    {
        var h = CardMetrics.S(CardMetrics.QuoteCardH, FontScale.Scale);
        if (CrosspostCard is not null && (double.IsNaN(CrosspostCard.Height) || Math.Abs(CrosspostCard.Height - h) > 0.01))
            CrosspostCard.Height = h;
    }

    // 卡顿探针：整张卡的测量（含首次模板应用、样式匹配、子控件测量）
    protected override Size MeasureOverride(Size availableSize)
    {
        using (StallProbe.Enter("card.measure"))
        {
            var size = base.MeasureOverride(availableSize);
            if (_vm is not null && !double.IsInfinity(availableSize.Width))
            {
                var h = CardMetrics.Height(_vm, availableSize.Width, FontScale.Scale);
                if (h > 0) return new Size(size.Width, h);
            }
            return size;
        }
    }

    /// <summary>为另一张卡预热自绘 TextLayout（后台线程）：滑入 Measure 时直接命中，不在滑动帧塑形。</summary>
    public void WarmFor(PostCardViewModel vm)
    {
        var drawn = vm.Drawn;
        ChannelDrawn.Warm(drawn);
        TitleDrawn.Warm(drawn);
        BodyDrawn.Warm(drawn);
    }

    // ───────────── 弹簧反馈（频道段含头像/标题/预览逐段，滚动不吞） ─────────────
    // 铁律：不 Capture 指针、不标 Handled——ScrollViewer 的滚动手势完整保留，
    // 从任意一段起滑都能滚。按下只登记+起 90ms 确认计时：期间移动超 8px
    // （起滑）直接取消，弹簧/震动都不触发；确认是按住才激活该段弹簧；
    // 90ms 内快点松手则补一次完整呼吸。捕获被滚动接管（CaptureLost）同样取消。

    private readonly ScaleTransform _channelAvatarScale;
    private readonly DispatcherTimer _pressTimer;
    private Control? _pressTarget;
    private int _pressPointerId;
    private Point _pressOrigin;
    private bool _pressActive;   // 弹簧已激活（确认非起滑）

    private void HookPress(Control c)
    {
        c.AddHandler(InputElement.PointerPressedEvent, OnPressDown, RoutingStrategies.Bubble, handledEventsToo: true);
        c.AddHandler(InputElement.PointerReleasedEvent, OnPressUp, RoutingStrategies.Bubble, handledEventsToo: true);
        c.AddHandler(InputElement.PointerMovedEvent, OnPressMove, RoutingStrategies.Bubble, handledEventsToo: true);
        c.AddHandler(InputElement.PointerCaptureLostEvent, OnPressCaptureLost, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnPressDown(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control c || _pressTarget is not null) return;
        var pt = e.GetCurrentPoint(this);
        if (e.Pointer.Type == PointerType.Mouse && !pt.Properties.IsLeftButtonPressed) return;
        _pressTarget = c;
        _pressPointerId = e.Pointer.Id;
        _pressOrigin = e.GetPosition(this);
        _pressActive = false;
        _pressTimer.Stop();
        _pressTimer.Start();
        // 不 Capture、不 Handled：滚动手势归 ScrollViewer。
    }

    private void ActivatePress()
    {
        _pressTimer.Stop();
        if (_pressTarget is null || _pressActive) return;
        _pressActive = true;
        Haptics.Tick();
        SimulateSegment(_pressTarget, true);
    }

    private void SimulateSegment(Control c, bool pressed)
    {
        // 频道段缩头像+频道名（头像图岛经 PropertyChanged 同步）；标题/预览段整段缩。
        if (ReferenceEquals(c, ChannelDrawn)) ChannelDrawn.SimulateChannelPress(pressed);
        else BreathFeedback.Simulate(c, pressed);
    }

    private void SyncChannelAvatarScale()
    {
        var k = ChannelDrawn.ChannelPressScale;
        _channelAvatarScale.ScaleX = k;
        _channelAvatarScale.ScaleY = k;
    }

    private void OnPressUp(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressTarget is null || e.Pointer.Id != _pressPointerId) return;
        if (!_pressActive) ActivatePress();   // 快点：补一次完整呼吸再回弹
        EndPress();
    }

    private void OnPressCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_pressTarget is null || e.Pointer.Id != _pressPointerId) return;
        EndPress();   // 滚动接管：取消反馈，不补呼吸
    }

    private void OnPressMove(object? sender, PointerEventArgs e)
    {
        if (_pressTarget is null || e.Pointer.Id != _pressPointerId) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _pressOrigin.X) > 8 || Math.Abs(p.Y - _pressOrigin.Y) > 8)
            EndPress();   // 起滑：取消（未激活则弹簧从未触发）
    }

    private void EndPress()
    {
        _pressTimer.Stop();
        if (_pressTarget is null) return;
        if (_pressActive) SimulateSegment(_pressTarget, false);
        _pressTarget = null;
        _pressActive = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        FontScale.Changed += OnFontScaleChanged;
        SyncMetrics();
        (DataContext as PostCardViewModel)?.EnsureQuotedLoaded();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        FontScale.Changed -= OnFontScaleChanged;
        EndPress();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnFontScaleChanged(object? sender, EventArgs e) => SyncMetrics();
}
