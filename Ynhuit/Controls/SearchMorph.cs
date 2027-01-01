using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ynhuit.ViewModels;
using Ynhuit.Services;
using Ynhuit.ViewModels.Search;

namespace Ynhuit.Controls;

/// <summary>
/// 搜索框 → 搜索卡片的 GSAP Flip 式变形过渡（morph），把 Flip 翻译成 Avalonia。
///
/// 翻译表（GSAP Flip → Avalonia）：
///   Flip.getState(target)            → 记下入口控件（胶囊 / 放大镜）在 Root 坐标系里的 rect（First）。
///                                      入口按钮在 XAML 里打 Tag="SearchEntry" 标记；卡片在
///                                      SearchView.axaml 里叫 SearchCard。
///   改布局（NavigationPage Push/Pop） → 切页本身（不带页面转场，morph 就是转场）。
///                                      切页会 detach 首页，所以变形层放在 MainView.Root 一级
///                                      （跨导航存活），不用快照也不依赖首页还活着。
///   Flip.from(state, {scale:true})   → 2026-12-07 起不用 scale：非等比缩放会把文字、图标、圆角拉扁。
///                                      ghost 是一块不带内容的圆角底色，每帧直接插值宽高 + 位置。
///   Flip.from(state, {absolute:true})→ ghost 是 Root 里的绝对定位覆盖层（最后加进 Root，最上层，
///                                      IsHitTestVisible 挡住变形期间的点击），不参与任何页面的布局。
///   Flip.from(state, {props})        → CornerRadius 24（胶囊/圆按钮）→ 26（卡片），跟同一进度走。
///   Flip.from(state, {fade:true})    → 变形期间不显示任何文字（ghost 只有底色），结束后真实卡片 / 入口
///                                      140ms 淡入；搜索页卡片下方内容是 onEnter 元素，跟 morph 进度淡入。
///   Flip.from(state, {nested})       → 不适用：只有一个 ghost，没有嵌套的被翻元素。
///   Flip.from(state, {duration:0.45, ease:"power3.inOut"})
///                                    → 450ms（页面/Sheet 令牌 0.45–0.6s 的下限），
///                                      FrameAnimator.Easing.CubicInOut。
///   onEnter / onLeave                → 进入：搜索页内容淡入；离开：首页直接 detach，ghost 盖住切页。
///   data-flip-id                     → 入口与卡片是同一个搜索框：Tag="SearchEntry" 的入口控件
///                                      与 SearchCard 配对；SearchViewModel.MorphEntry 标记这次进入要变形。
///
/// 残影修法：变形期间真实卡片 Opacity=0（不以最终位置直接出现），ghost 盖住整个过渡；
/// 变形结束才把真实卡片与内容恢复为 1 并撤掉 ghost。掉帧时也一样——ghost 始终盖在卡片位置上，
/// 看不到卡片顶边比胶囊高的残影。返回时反向：先记卡片 rect 再 pop，ghost 从卡片变回胶囊。
///
/// 入口：首页胶囊、社区页 / 个人主页 / 关于页的放大镜（4 个，MorphEntry=true，
/// Push 时不带 CrossFade——morph 取代它）。DevHome 不走 morph（保持原样：无转场硬切）。
/// </summary>
public sealed class SearchMorph
{
    /// <summary>变形时长：450ms，页面/Sheet 令牌下限，power3.inOut。</summary>
    public const int DurationMs = 450;

    /// <summary>探针 / 调试用：当前正在播的 ghost（没有时为 null）、已开始 / 已完成的变形次数。</summary>
    public static Border? CurrentGhost { get; private set; }
    public static int MorphsStarted { get; private set; }
    public static int MorphsCompleted { get; private set; }

    private const double EntryRadius = 24;   // 胶囊（48 高药丸）/ 放大镜圆按钮的圆角
    private const double CardRadius = 26;    // 搜索卡片 Border 的圆角

    private Panel? _root;
    private NavigationPage? _host;
    private NavigationService? _nav;

    private readonly FrameAnimator _anim = new();
    private Border? _ghost;

    private Rect? _pendingForwardFrom;   // 正向：入口 rect（切页前记下）
    private Rect? _pendingReverseFrom;   // 反向：卡片 rect（pop 前记下）
    private ViewModelBase? _lastCurrent;
    private Control? _hiddenCard;        // 正向变形期间藏起来的真实卡片
    private Control? _hiddenContent;     // 正向变形期间淡入的搜索页内容
    private Control? _hiddenEntry;       // 反向变形期间藏起来的真实入口
    private int _generation;

    public void Attach(NavigationService nav, Panel root, NavigationPage host)
    {
        Detach();
        _nav = nav;
        _root = root;
        _host = host;
        _lastCurrent = nav.Current;
        nav.PropertyChanged += OnNavChanged;
        host.Pushed += OnPushed;
        host.Popped += OnPopped;
        host.PoppedToRoot += OnPopped;
    }

    public void Detach()
    {
        CancelMorph();
        if (_nav is not null) _nav.PropertyChanged -= OnNavChanged;
        if (_host is not null) { _host.Pushed -= OnPushed; _host.Popped -= OnPopped; _host.PoppedToRoot -= OnPopped; }
        _nav = null;
        _root = null;
        _host = null;
    }

    // ---------------- 触发：Nav.Current 变化时同步记 rect（此时旧页还没 detach） ----------------

    private void OnNavChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NavigationService.Current)) return;
        if (_nav is null) return;
        // 注意：Current 是在 Push/GoBack 里同步改的，真正的 PushAsync/PopAsync 还排着队，
        // 所以这里旧页仍在树上，能量到 rect。
        var current = _nav.Current;
        var previous = _lastCurrent;
        _lastCurrent = current;
        if (current is SearchViewModel { MorphEntry: true })
        {
            // 正向：进入搜索页。记入口 rect，等 Pushed 后开变形。
            _pendingForwardFrom = GetEntryRect();
            _pendingReverseFrom = null;
        }
        else if (previous is SearchViewModel { MorphEntry: true })
        {
            // 反向：从 morph 搜索页离开（返回 / 回根）。记卡片 rect，等 Popped 后开变形。
            _pendingReverseFrom = GetCardRect();
            _pendingForwardFrom = null;
        }
    }

    private void OnPushed(object? sender, EventArgs e)
    {
        // 任何一次 push 都说明在往前走，之前待处理的反向作废（比如搜索页里点进社区）。
        _pendingReverseFrom = null;
        // 前进切页且当前页不是搜索页：正向变形已无意义，立刻取消，
        // 否则 ghost 会盖在新页面上直到变形播完（约 450ms）。探针 D 复现过。
        if (_ghost is not null && _nav?.Current is not SearchViewModel) CancelMorph();
        if (_pendingForwardFrom is not { } from) return;
        _pendingForwardFrom = null;
        Dispatcher.UIThread.Post(() => TryStartForward(from), DispatcherPriority.Loaded);
    }

    private void OnPopped(object? sender, EventArgs e)
    {
        if (_pendingReverseFrom is not { } from) return;
        _pendingReverseFrom = null;
        Dispatcher.UIThread.Post(() => TryStartReverse(from), DispatcherPriority.Loaded);
    }

    // ---------------- 正向：入口 → 卡片 ----------------

    private void TryStartForward(Rect entryRect)
    {
        if (_root is null) return;
        // 守门：push 进搜索页后、Loaded 回调跑到之前，用户可能已经又前进切走了
        // （比如快速点进社区），此时再开变形只会把 ghost 盖在新页面上。
        if (_nav?.Current is not SearchViewModel) return;
        var searchView = FindSearchView();
        var card = FindCard(searchView);
        if (searchView is null || card is null) return;
        var cardRect = RectInRoot(card);
        if (cardRect is null || cardRect.Value.Width <= 0 || cardRect.Value.Height <= 0)
        {
            // 卡片还没布局好：等它布局完再试一次（闭包带上已记好的入口 rect）。
            void Retry(object? s, EventArgs e)
            {
                if (s is Control v) v.LayoutUpdated -= Retry;
                TryStartForward(entryRect);
            }
            searchView.LayoutUpdated += Retry;
            return;
        }
        StartMorph(cardRect.Value, entryRect, reverse: false, searchView, card);
    }

    private void StartMorph(Rect cardRect, Rect entryRect, bool reverse, Control? searchView, Control? card)
    {
        CancelMorph();
        if (_root is null) return;
        var gen = ++_generation;

        // 真实卡片在变形完成前不要以最终位置出现：正向藏卡片 + 内容从 0 淡入；
        // 反向藏入口（首页胶囊），首页内容本身已在那，不用淡。
        if (!reverse)
        {
            _hiddenCard = card;
            if (card is not null) card.Opacity = 0;
            _hiddenContent = FindContent(searchView);
            if (_hiddenContent is not null) _hiddenContent.Opacity = 0;
        }
        else
        {
            _hiddenEntry = FindEntry();
            if (_hiddenEntry is not null) _hiddenEntry.Opacity = 0;
        }

        // ghost 永远按卡片 rect 摆放（内容按卡片尺寸布局，不会被从小放大而糊掉）；
        // 变换在入口 rect 与卡片 rect 之间插值。
        var ghost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Width = cardRect.Width,
            Height = cardRect.Height,
            Margin = new Thickness(cardRect.X, cardRect.Y, 0, 0),
            CornerRadius = new CornerRadius(reverse ? CardRadius : EntryRadius),
            IsHitTestVisible = true,
        };
        ghost.Bind(Border.BackgroundProperty, ghost.GetResourceObservable("Dx.Brush.Fill"));

        // 2026-12-07 修：以前 ghost 按卡片尺寸布局、用非等比 ScaleTransform 缩到胶囊，里面的“搜索 Ynhuit”、
        // 图标和圆角都会被横向/纵向拉扁（变形期间文字变形）。现在 ghost 只是一块圆角底色、不放任何文字/图标，
        // 每帧直接改宽高和位置（只有这一个空 Border，布局开销可以忽略），圆角也就始终是正圆角。
        // 文字只在变形结束后由真实卡片 / 入口短暂淡入。

        _root.Children.Add(ghost);
        _ghost = ghost;
        CurrentGhost = ghost;
        MorphsStarted++;

        // 起始态：正向 ghost 在入口 rect（卡片层 0、胶囊层 1）；反向 ghost 在卡片 rect（反之）。
        ApplyMorphFrame(cardRect, entryRect, reverse, 0);
        _anim.Start(0, 1, TimeSpan.FromMilliseconds(DurationMs), FrameAnimator.Easing.CubicInOut,
            e =>
            {
                if (gen != _generation) return;
                ApplyMorphFrame(cardRect, entryRect, reverse, e);
            },
            () =>
            {
                if (gen != _generation) return;
                MorphsCompleted++;
                FinishMorph(reverse, searchView);
            });
    }

    private void ApplyMorphFrame(Rect cardRect, Rect entryRect, bool reverse, double e)
    {
        if (_ghost is null) return;
        // 当前渲染 rect：在入口与卡片之间插值（正向：入口→卡片；反向：卡片→入口）。
        var from = reverse ? cardRect : entryRect;
        var to = reverse ? entryRect : cardRect;
        var x = from.X + (to.X - from.X) * e;
        var y = from.Y + (to.Y - from.Y) * e;
        var w = from.Width + (to.Width - from.Width) * e;
        var h = from.Height + (to.Height - from.Height) * e;
        _ghost.Width = Math.Max(1, w);
        _ghost.Height = Math.Max(1, h);
        _ghost.Margin = new Thickness(x, y, 0, 0);
        _ghost.CornerRadius = new CornerRadius(reverse
            ? CardRadius + (EntryRadius - CardRadius) * e
            : EntryRadius + (CardRadius - EntryRadius) * e);
        // 搜索页内容跟 morph 进度淡入（正向）；反向首页内容已在那，不动。
        if (!reverse && _hiddenContent is not null) _hiddenContent.Opacity = e;
    }

    private void FinishMorph(bool reverse, Control? searchView)
    {
        var gen = _generation;
        // ghost 是纯色块，真实卡片 / 入口直接从 0 显示会“啪”一下冒出文字：撤 ghost 前先让它们短暂淡入。
        var reveal = reverse ? _hiddenEntry : _hiddenCard;
        if (reveal is not null) FadeIn(reveal);
        RevealHidden();
        RemoveGhost();
        if (!reverse)
        {
            // 聚焦放到变形播完后（与原来“转场播完 200ms 后聚焦”同理，但现在是 morph 播完）。
            var input = FindInput(searchView);
            if (input is not null)
                Dispatcher.UIThread.Post(() =>
                {
                    if (gen == _generation && input.IsAttachedToVisualTree()) input.Focus();
                }, DispatcherPriority.Input);
        }
    }

    private const int RevealMs = 140;

    private static void FadeIn(Control c)
    {
        var old = c.Transitions;
        var mine = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(RevealMs) },
        };
        c.Transitions = mine;   // 调用方紧接着把 Opacity 0 → 1，过渡就从这里开始
        DispatcherTimer.RunOnce(() => { if (ReferenceEquals(c.Transitions, mine)) c.Transitions = old; },
            TimeSpan.FromMilliseconds(RevealMs + 60));
    }

    // ---------------- 反向：卡片 → 入口 ----------------

    private void TryStartReverse(Rect cardRect)
    {
        if (_root is null) return;
        var entry = FindEntry();
        if (entry is null) return;
        var entryRect = RectInRoot(entry);
        if (entryRect is null || entryRect.Value.Width <= 0 || entryRect.Value.Height <= 0) return;
        StartMorph(cardRect, entryRect.Value, reverse: true, searchView: null, card: null);
    }

    // ---------------- 取消 / 收尾 ----------------

    private void CancelMorph()
    {
        _generation++;
        _anim.Stop();
        RevealHidden();
        RemoveGhost();
    }

    private void RevealHidden()
    {
        if (_hiddenCard is not null) { _hiddenCard.Opacity = 1; _hiddenCard = null; }
        if (_hiddenContent is not null) { _hiddenContent.Opacity = 1; _hiddenContent = null; }
        if (_hiddenEntry is not null) { _hiddenEntry.Opacity = 1; _hiddenEntry = null; }
    }

    private void RemoveGhost()
    {
        if (_ghost is not null && _root is not null) _root.Children.Remove(_ghost);
        _ghost = null;
        CurrentGhost = null;
    }

    // ---------------- 在树里找控件 / 量 rect（Root 坐标系） ----------------

    private Control? FindEntry() =>
        _root?.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => c.Tag as string == "SearchEntry" && c.IsEffectivelyVisible);

    private Control? FindSearchView() =>
        _root?.GetVisualDescendants().OfType<Views.Search.SearchView>().FirstOrDefault();

    private static Control? FindCard(Control? searchView) =>
        searchView?.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "SearchCard");

    private static Control? FindContent(Control? searchView) =>
        searchView?.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "ContentScroll");

    private static Control? FindInput(Control? searchView) =>
        searchView?.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "Input");

    private Rect? GetEntryRect()
    {
        var entry = FindEntry();
        return entry is null ? null : RectInRoot(entry);
    }

    private Rect? GetCardRect()
    {
        var card = FindCard(FindSearchView());
        return card is null ? null : RectInRoot(card);
    }

    private Rect? RectInRoot(Visual v)
    {
        if (_root is null) return null;
        var pt = v.TranslatePoint(new Point(0, 0), _root);
        if (pt is null) return null;
        var b = (v as Control)?.Bounds ?? new Rect(0, 0, 0, 0);
        if (b.Width <= 0 || b.Height <= 0) return null;
        return new Rect(pt.Value.X, pt.Value.Y, b.Width, b.Height);
    }
}
