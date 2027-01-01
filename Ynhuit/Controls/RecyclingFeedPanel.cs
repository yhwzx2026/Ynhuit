using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Generators;
using Avalonia.Input;
using Avalonia.VisualTree;
using Ynhuit.Platform;
using Ynhuit.ViewModels.Feed;

namespace Ynhuit.Controls;

/// <summary>
/// 信息流虚拟化面板（2026-12-30 常驻容器池 + 视口锚定）：
/// 替换 VirtualizingStackPanel 的回收池。
///
/// 背景（无头实测 + dotnet-trace）：Avalonia 的 VSP 回收容器时会
/// RemoveInternalChild → 下次复用再 AddInternalChild，重新挂回逻辑树触发整棵子树
/// ApplyStyling（一屏一跳的 27 帧里占主线程 20%，RealizeElements 占 48%）。
/// 本面板让容器一直留在 Children 里：滚动只做 PrepareItemContainer（换 DataContext）
/// + Measure/Arrange，不再 detach/attach；同时把后面两张卡的自绘 TextLayout 交给
/// 后台预热（FeedItemsControl.Prepare 里的 WarmFor）。
///
/// 布局锚定（2026-12-30 修抖动）：不能每次都用「第 0 条到当前条」的前缀和摆位——
/// 未测过的条目用估算高度，估算值随新测到的卡片漂移，滚动向上/快甩时新实现的卡片
/// 一测出来，它下面所有已实现卡片的位置就整体平移（实测单帧跳 20~70px）。
/// 这里和 VSP 一样做锚定：记住当前锚点条目（视口顶部那张）在内容坐标系的 Y，
/// 每次测量后只重算「锚点以下」的相对位置，锚点以上的高度修正由全局 _shift 吸收，
/// 可见内容不随估算修正移动。高度仍按条目记忆，供总高度与未实现区估算。
/// </summary>
public sealed class RecyclingFeedPanel : VirtualizingPanel
{
    private const double CacheViewports = 1.0;   // 上下各缓存一屏（与旧 CacheLength=1 对齐）
    private const double DefaultEstimate = 280;

    private readonly List<Control> _pool = new();
    private readonly List<object?> _poolItem = new();
    private readonly List<object?> _poolKey = new();
    private readonly List<int> _poolIndex = new();
    private readonly Dictionary<object, double> _heights = new(ReferenceEqualityComparer.Instance);
    private double[] _raw = new double[16];
    private ScrollViewer? _sv;
    private double _lastWidth;
    private double _lastOriginY;

    // 锚定状态：锚点条目 + 它在内容坐标系的 Y（跨测量保持不变）
    private object? _anchorItem;
    private double _anchorY;
    private double _shift;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _sv = this.FindAncestorOfType<ScrollViewer>();
        if (_sv is not null) _sv.ScrollChanged += OnScrollChanged;
        LayoutUpdated += OnLayoutUpdated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_sv is not null) _sv.ScrollChanged -= OnScrollChanged;
        _sv = null;
        LayoutUpdated -= OnLayoutUpdated;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>面板在 ScrollViewer 内容坐标系的原点 Y。信息流列表贴顶=0；
    /// 评论列表上方有帖子正文、个人页列表上方有资料头，原点远大于 0——
    /// 窗口计算必须先减原点，否则把 Offset 当列表本地坐标，滑进评论区
    /// 实现的却是远处条目，视口整片空白（2026-12-31 评论滑动空白根因）。
    /// 上方内容长高（正文/图片加载）使原点变化时重测一拍对齐窗口。</summary>
    private double PanelOriginY()
    {
        if (_sv?.Content is not Visual content) return 0;
        return this.TranslatePoint(default, content)?.Y ?? 0;
    }

    private void OnLayoutUpdated(object? s, EventArgs e)
    {
        if (_sv is null || Items.Count == 0) return;
        if (Math.Abs(PanelOriginY() - _lastOriginY) > 0.5) InvalidateMeasure();
    }

    private void OnScrollChanged(object? s, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.OffsetDelta.Y) > 0.01) InvalidateMeasure();
    }

    protected override void OnItemsChanged(IReadOnlyList<object> items, NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(items, e);
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _heights.Clear();
            _anchorItem = null; _anchorY = 0; _shift = 0;
        }
        else if (e.OldItems is not null)
        {
            foreach (var old in e.OldItems)
            {
                _heights.Remove(old);
                if (ReferenceEquals(old, _anchorItem)) { _anchorItem = null; _anchorY = 0; _shift = 0; }
            }
        }
        InvalidateMeasure();
    }

    /// <summary>条目高度：帖子卡按 CardMetrics 由元数据直接算出（定版，不用等测量/估算）；
    /// 其它条目（评论等）沿用实测记忆 + 均值估算。</summary>
    private double HeightOf(object item, double estimate, double width)
    {
        if (item is PostCardViewModel vm)
            return CardMetrics.Height(vm, width, FontScale.Scale);
        return _heights.TryGetValue(item, out var h) && h > 0 ? h : estimate;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var items = Items;
        var n = items.Count;
        if (n == 0) { HideAll(); return default; }
        var width = double.IsInfinity(availableSize.Width) ? 412 : availableSize.Width;
        _lastWidth = width;

        double sum = 0; int cnt = 0;
        foreach (var kv in _heights) if (kv.Value > 0) { sum += kv.Value; cnt++; }
        var estimate = cnt > 0 ? sum / cnt : DefaultEstimate;

        if (_raw.Length < n + 1) _raw = new double[Math.Max(n + 1, _raw.Length * 2)];
        var raw = _raw;
        raw[0] = 0;
        for (var i = 0; i < n; i++) raw[i + 1] = raw[i] + HeightOf(items[i], estimate, width);

        _lastOriginY = PanelOriginY();
        var offset = (_sv?.Offset.Y ?? 0) - _lastOriginY;   // 换算到列表本地坐标
        var viewport = Math.Max(1, _sv?.Viewport.Height ?? 860);
        var lo = offset - viewport * CacheViewports;
        var hi = offset + viewport * (1 + CacheViewports);

        // 1) 锚点 = 视口顶部那张（上一拍的坐标）。同一张卡继续当锚点时保留它上一拍的 Y，
        //    这样它上方（缓存区里、视口外）的卡片测出真实高度后由 _shift 吸收，可见内容不动；
        //    锚点换卡（滚动跨过卡片边界）时用上一拍的 _shift 换算新卡 Y，内容坐标连续。
        //    第 0 条永远在内容坐标 0，滚到顶时顺带把累计偏移归零。
        var anchorIdx = 0;
        for (var i = 0; i < n; i++)
        {
            var y = raw[i] + _shift;
            if (y + HeightOf(items[i], estimate, width) > offset) { anchorIdx = i; break; }
            anchorIdx = i;
        }
        if (anchorIdx == 0)
        {
            _anchorItem = items[0];
            _anchorY = 0;
        }
        else if (!ReferenceEquals(_anchorItem, items[anchorIdx]))
        {
            _anchorItem = items[anchorIdx];
            _anchorY = raw[anchorIdx] + _shift;
        }
        _shift = _anchorY - raw[anchorIdx];

        // 2) 扩展视口窗口 [first..last]（用锚定后的坐标）
        var first = 0;
        while (first < n && raw[first + 1] + _shift <= lo) first++;
        if (first > 0) first--;
        if (first > anchorIdx) first = anchorIdx;
        var last = first;
        while (last + 1 < n && raw[last + 1] + _shift < hi) last++;
        if (last < anchorIdx) last = anchorIdx;

        var gen = ItemContainerGenerator;

        // 3) 仍绑定在窗口内的容器保留，其余释放为自由池
        for (var c = 0; c < _pool.Count; c++)
        {
            var item = _poolItem[c];
            if (item is null) continue;
            var idx = -1;
            for (var i = first; i <= last; i++)
                if (ReferenceEquals(items[i], item)) { idx = i; break; }
            if (idx < 0) { _poolItem[c] = null; _poolIndex[c] = -1; }
            else _poolIndex[c] = idx;
        }

        // 4) 给窗口内每个条目分配容器（已有复用 / 空闲复用 / 新建）
        for (var i = first; i <= last; i++)
        {
            var item = items[i];
            var found = -1;
            for (var c = 0; c < _pool.Count; c++)
                if (ReferenceEquals(_poolItem[c], item)) { found = c; break; }
            if (found >= 0)
            {
                if (_poolIndex[found] != i)
                {
                    var oldIndex = _poolIndex[found];
                    _poolIndex[found] = i;
                    gen.ItemContainerIndexChanged(_pool[found], oldIndex, i);
                }
                continue;
            }

            gen.NeedsContainer(item, i, out var key);
            var free = -1;
            for (var c = 0; c < _pool.Count; c++)
            {
                if (_poolItem[c] is not null) continue;
                if (Equals(_poolKey[c], key)) { free = c; break; }
            }

            Control container;
            if (free >= 0)
            {
                container = _pool[free];
                _poolItem[free] = item;
                _poolIndex[free] = i;
                gen.PrepareItemContainer(container, item, i);
                gen.ItemContainerPrepared(container, item, i);
            }
            else
            {
                container = gen.CreateContainer(item, i, key);
                AddInternalChild(container);
                _pool.Add(container);
                _poolItem.Add(item);
                _poolKey.Add(key);
                _poolIndex.Add(i);
                gen.PrepareItemContainer(container, item, i);
                gen.ItemContainerPrepared(container, item, i);
            }
        }

        // 5) 隐藏空闲容器，测量窗口内容器并记录实际高度
        for (var c = 0; c < _pool.Count; c++)
        {
            var idx = _poolIndex[c];
            var container = _pool[c];
            if (idx < 0 || idx >= n)
            {
                if (container.IsVisible) container.IsVisible = false;
                continue;
            }
            if (!container.IsVisible) container.IsVisible = true;
            container.Measure(new Size(width, double.PositiveInfinity));
            if (items[idx] is PostCardViewModel) continue;   // 帖子卡高度由 CardMetrics 定版，不学测量值
            var h = container.DesiredSize.Height;
            if (h > 0 && (!_heights.TryGetValue(items[idx], out var old) || Math.Abs(old - h) > 0.1))
                _heights[items[idx]] = h;
        }

        // 6) 高度更新后重算前缀和：只让锚点以上的修正被 _shift 吸收，锚点及以下位置不动
        raw[0] = 0;
        for (var i = 0; i < n; i++) raw[i + 1] = raw[i] + HeightOf(items[i], estimate, width);
        _shift = _anchorY - raw[anchorIdx];
        for (var c = 0; c < _pool.Count; c++)
        {
            var idx = _poolIndex[c];
            if (idx < 0 || idx >= n) continue;
            var h = HeightOf(items[idx], estimate, width);
            _pool[c].Arrange(new Rect(0, raw[idx] + _shift, width, h));
        }
        var extent = raw[n] + _shift;
        return new Size(width, Math.Max(extent, 0));
    }

    private void HideAll()
    {
        for (var c = 0; c < _pool.Count; c++)
        {
            _poolItem[c] = null;
            _poolIndex[c] = -1;
            if (_pool[c].IsVisible) _pool[c].IsVisible = false;
        }
    }

    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    protected override IEnumerable<Control> GetRealizedContainers()
    {
        for (var c = 0; c < _pool.Count; c++)
            if (_poolIndex[c] >= 0) yield return _pool[c];
    }

    protected override Control? ContainerFromIndex(int index)
    {
        for (var c = 0; c < _pool.Count; c++)
            if (_poolIndex[c] == index) return _pool[c];
        return null;
    }

    protected override int IndexFromContainer(Control container)
    {
        var c = _pool.IndexOf(container);
        return c >= 0 ? _poolIndex[c] : -1;
    }

    protected override Control? ScrollIntoView(int index)
    {
        var items = Items;
        if (index < 0 || index >= items.Count) return null;
        if (_sv is not null)
        {
            double sum = 0; int cnt = 0;
            foreach (var kv in _heights) if (kv.Value > 0) { sum += kv.Value; cnt++; }
            var estimate = cnt > 0 ? sum / cnt : DefaultEstimate;
            var width = _lastWidth > 0 ? _lastWidth : _sv.Viewport.Width > 0 ? _sv.Viewport.Width : 412;
            double y = 0;
            for (var i = 0; i < index; i++) y += HeightOf(items[i], estimate, width);
            _anchorItem = items[index];
            _anchorY = y;
            _shift = 0;
            _sv.Offset = new Vector(_sv.Offset.X, PanelOriginY() + y);
        }
        return ContainerFromIndex(index);
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap) => null;
}
