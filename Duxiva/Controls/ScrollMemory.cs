// 记住一个 ScrollViewer 的滚动位置（信息流、评论列表共用同一套）。
// 根因：View 每次导航都会重建（ViewLocator.Build 每次 new View），滚动偏移只活在视觉树的 ScrollViewer 里，
// ViewModel 虽然保留在导航栈 / Tab 里，位置还是归零。本类在滚动时节流保存、离开页面时保存一次，
// 新 View 挂到视觉树后等数据就绪再恢复：锚点（首个可见条目的 id + 相对视口位置）优先，找不到锚点回落到数字偏移。
// 不用 DispatcherTimer（无头环境不稳定）：恢复重试由 LayoutUpdated 驱动，数据一到、布局一变就试，5 秒后放弃。
using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Duxiva.Services;

namespace Duxiva.Controls;

public sealed class ScrollMemory : IDisposable
{
    private readonly ScrollViewer _scroller;
    private readonly ItemsControl _list;
    private readonly string _key;
    private readonly Func<object?, string?> _idOf;
    private readonly Func<bool>? _skip;
    private bool _restored;
    private bool _restoring;
    private bool _disposed;
    private DateTime _restoreDeadline = DateTime.MinValue;
    private DateTime _lastSave = DateTime.MinValue;

    /// <param name="scroller">要记住位置的 ScrollViewer。</param>
    /// <param name="list">列表（用于锚点：按 DataContext 的 id 找条目容器）。</param>
    /// <param name="key">位置键（"home" / "feed:popular" / "community:v/xx" / "post:&lt;id&gt;"）。</param>
    /// <param name="idOf">条目 DataContext → id（帖子 / 评论的 Id）。</param>
    /// <param name="skip">为 true 时不保存也不恢复（如详情页正在搜评论、通知深链要跳到指定评论）。</param>
    public ScrollMemory(ScrollViewer scroller, ItemsControl list, string key, Func<object?, string?> idOf, Func<bool>? skip = null)
    {
        _scroller = scroller;
        _list = list;
        _key = key;
        _idOf = idOf;
        _skip = skip;
        _scroller.ScrollChanged += OnScrollChanged;
        _scroller.AttachedToVisualTree += OnAttached;
        _scroller.DetachedFromVisualTree += OnDetached;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Save();
        ScrollPositionStore.Flush();
        _scroller.ScrollChanged -= OnScrollChanged;
        _scroller.AttachedToVisualTree -= OnAttached;
        _scroller.DetachedFromVisualTree -= OnDetached;
        _scroller.LayoutUpdated -= OnLayoutUpdated;
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _restored = false;
        _restoreDeadline = DateTime.UtcNow.AddSeconds(5);
        _scroller.LayoutUpdated += OnLayoutUpdated;
        TryRestore();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        Save();
        ScrollPositionStore.Flush();
        _scroller.LayoutUpdated -= OnLayoutUpdated;
        _restored = true;   // 离开页面：下次挂回来重新走 AttachedToVisualTree
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (_restored || _disposed) { _scroller.LayoutUpdated -= OnLayoutUpdated; return; }
        if (DateTime.UtcNow > _restoreDeadline) { _restored = true; _scroller.LayoutUpdated -= OnLayoutUpdated; return; }
        if (TryRestore()) { _restored = true; _scroller.LayoutUpdated -= OnLayoutUpdated; }
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_restoring || _disposed) return;
        // 恢复完成前、偏移为 0 的变化（数据刚到、extent 撑开）不能把已存位置清掉
        if (!_restored && _scroller.Offset.Y <= 0) return;
        if ((DateTime.UtcNow - _lastSave).TotalMilliseconds < 250) return;
        _lastSave = DateTime.UtcNow;
        Save();
    }

    private void Save()
    {
        if (_skip?.Invoke() == true) return;
        var offset = _scroller.Offset.Y;
        string? anchorId = null;
        var anchorRel = 0.0;
        if (_scroller.Content is Visual content)
        {
            // 首个（部分）可见的条目做锚点：相对视口的位置记下来，图片后加载撑高时仍能 pin 回去
            var best = _list.GetRealizedContainers()
                .Select(c => (c, pt: c.TranslatePoint(default, content)))
                .Where(t => t.pt is not null && t.c.Bounds.Height > 0 && t.pt.Value.Y + t.c.Bounds.Height > offset)
                .OrderBy(t => t.pt!.Value.Y)
                .FirstOrDefault();
            if (best.c is not null && best.pt is { } pt)
            {
                anchorId = _idOf(best.c.DataContext);
                anchorRel = pt.Y - offset;
            }
        }
        ScrollPositionStore.Save(_key, offset, anchorId, anchorRel);
    }

    private bool TryRestore()
    {
        if (_skip?.Invoke() == true) return true;   // 跳过本次恢复（如搜评论中）：不再重试
        var saved = ScrollPositionStore.Get(_key);
        if (saved is null || saved.Offset <= 0) return true;
        var max = Math.Max(0, _scroller.Extent.Height - _scroller.Viewport.Height);
        if (max <= 0) return false;   // 内容还没布局出来，等下一次布局
        if (saved.AnchorId is { Length: > 0 } && _scroller.Content is Visual content)
        {
            var box = _list.GetRealizedContainers().FirstOrDefault(c => _idOf(c.DataContext) == saved.AnchorId);
            if (box is not null && box.Bounds.Height > 0 && box.TranslatePoint(default, content) is { } pt)
            {
                SetOffset(Math.Clamp(pt.Y - saved.AnchorRel, 0, max));
                return true;
            }
            // 锚点条目还没出现（下一页没加载 / 已删除）：内容已够长就回落到数字偏移
            if (_scroller.Extent.Height >= saved.Offset + _scroller.Viewport.Height)
            {
                SetOffset(Math.Min(saved.Offset, max));
                return true;
            }
            return false;
        }
        SetOffset(Math.Min(saved.Offset, max));
        return true;
    }

    private void SetOffset(double y)
    {
        _restoring = true;
        try { _scroller.Offset = new Vector(_scroller.Offset.X, y); }
        finally { _restoring = false; }
    }
}
