using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ynhuit.Services;

namespace Ynhuit.Controls;

/// <summary>
/// 信息流滚动稳定（2026-12-17 原生惯性恢复）：挂在信息流 ScrollViewer 上。
/// 滚动与惯性完全交给 Avalonia 官方机制（IsScrollInertiaEnabled=true，
/// 内置 ScrollGestureRecognizer），不自研 Fling、不主动改 Offset 驱动滚动。
/// 本类只做锚定补偿：记录首个（部分）可见条目容器在内容坐标系的 Y；上方内容
/// 长高/插入/删除（图片加载、全文回填、虚拟化估算修正、新帖插入）使锚点 Y 变化时，
/// 把 Offset 同步增减相同量，可见卡片在视口中的位置不动。
/// 补偿只在 Idle（手指未按下且 Offset 已稳定）时执行；拖动/官方惯性期间
/// 只累积待补偿量，停稳后一次性应用，绝不与官方滚动抢控制权。
/// 在顶部（Offset≈0）不锚定，刷新/回填不把人顶离顶部。
/// 用法：c:FeedScroll.Enabled="True"（列表须带 dx-feed 类）。
/// </summary>
public static class FeedScroll
{
    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, bool>("Enabled", typeof(FeedScroll));

    public static bool GetEnabled(ScrollViewer sv) => sv.GetValue(EnabledProperty);
    public static void SetEnabled(ScrollViewer sv, bool v) => sv.SetValue(EnabledProperty, v);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, Anchor> Anchors = new();

    /// <summary>最近滚动速度 px/s（EMA，预测窗口/调度器输入）：快甩时瞬态卡不全备。</summary>
    public static double VelocityY { get; private set; }
    public static double OffsetY { get; private set; }
    public static double ViewportHeight { get; private set; } = 860;

    static FeedScroll()
    {
        EnabledProperty.Changed.AddClassHandler<ScrollViewer>((sv, e) =>
        {
            if (e.GetNewValue<bool>()) Anchors.AddOrUpdate(sv, new Anchor(sv));
        });
    }

    private sealed class Anchor
    {
        // Offset 变化后多久算停稳（官方惯性衰减尾段位移小，150ms 无变化即 Idle）
        private static readonly TimeSpan IdleAfter = TimeSpan.FromMilliseconds(150);

        private readonly ScrollViewer _sv;
        private Control? _anchor;
        private object? _anchorData;
        private double _anchorY;
        private double _pendingDelta;
        private bool _adjusting;
        private int _pressedCount;
        private DateTime _lastOffsetChange = DateTime.MinValue;
        private DispatcherTimer? _idleTimer;

        public Anchor(ScrollViewer sv)
        {
            _sv = sv;
            sv.IsScrollInertiaEnabled = true; // 官方惯性，不自研
            sv.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden;
            sv.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
            sv.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            sv.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            sv.AddHandler(InputElement.PointerCaptureLostEvent, OnCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);
            sv.ScrollChanged += OnScrollChanged;
            sv.LayoutUpdated += OnLayout;
            sv.DetachedFromVisualTree += (_, _) =>
            {
                _anchor = null; _anchorData = null; _pendingDelta = 0; _pressedCount = 0;
                _list = null;
                _idleTimer?.Stop();
            };
        }

        private void OnPressed(object? s, PointerPressedEventArgs e) { _pressedCount++; ScrollGate.NotifyActivity(); }
        private void OnReleased(object? s, PointerReleasedEventArgs e)
        {
            if (_pressedCount > 0) _pressedCount--;
            ScheduleIdleCheck();
        }
        private void OnCaptureLost(object? s, PointerCaptureLostEventArgs e)
        {
            if (_pressedCount > 0) _pressedCount--;
            ScheduleIdleCheck();
        }

        private DateTime _lastScrollAt = DateTime.MinValue;
        private void OnScrollChanged(object? s, ScrollChangedEventArgs e)
        {
            if (_adjusting) return;
            if (Math.Abs(e.OffsetDelta.Y) > 0.01)
            {
                var now = DateTime.UtcNow;
                var dt = (now - _lastScrollAt).TotalSeconds;
                if (dt is > 0.001 and < 0.5)
                {
                    var v = e.OffsetDelta.Y / dt;
                    VelocityY = VelocityY * 0.6 + v * 0.4;
                }
                _lastScrollAt = now;
                OffsetY = _sv.Offset.Y;
                ViewportHeight = Math.Max(1, _sv.Viewport.Height);
                Services.Perf.FeedPerf.OnScroll(OffsetY, VelocityY, ViewportHeight, _sv.Extent.Height);
                _lastOffsetChange = now;
                ScrollGate.NotifyActivity();
            }
        }

        private bool IsIdle => _pressedCount == 0 && DateTime.UtcNow - _lastOffsetChange >= IdleAfter;

        private void ScheduleIdleCheck()
        {
            if (Math.Abs(_pendingDelta) < 0.5) return;
            _idleTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _idleTimer.Tick -= OnIdleTick;
            _idleTimer.Tick += OnIdleTick;
            _idleTimer.Stop();
            _idleTimer.Start();
        }

        private void OnIdleTick(object? s, EventArgs e)
        {
            _idleTimer?.Stop();
            if (Math.Abs(_pendingDelta) < 0.5) { _pendingDelta = 0; return; }
            if (!IsIdle) { ScheduleIdleCheck(); return; } // 还在拖动/惯性，等下一轮
            ApplyPending();
        }

        private void ApplyPending()
        {
            var delta = _pendingDelta;
            _pendingDelta = 0;
            if (Math.Abs(delta) < 0.5 || _sv.Offset.Y <= 1) return;
            var max = Math.Max(0, _sv.Extent.Height - _sv.Viewport.Height);
            var next = Math.Clamp(_sv.Offset.Y + delta, 0, max);
            if (Math.Abs(next - _sv.Offset.Y) < 0.5) return;
            _adjusting = true;
            try { _sv.Offset = new Vector(_sv.Offset.X, next); }
            finally { _adjusting = false; }
        }

        private ItemsControl? _list;
        // 缓存列表引用：LayoutUpdated 每帧触发，不能每次全树遍历找列表；
        // 缓存失效（脱离本 ScrollViewer）时才重找一次。
        private ItemsControl? List
        {
            get
            {
                // 热路径零分配：沿父链手走校验缓存，不用 GetVisualAncestors().Contains
                // （每帧 LayoutUpdated 都分配枚举器）。失效才全树找一次。
                if (_list is not null)
                {
                    for (Visual? v = _list; v is not null; v = v.GetVisualParent())
                        if (ReferenceEquals(v, _sv)) return _list;
                    _list = null;
                }
                foreach (var d in _sv.GetVisualDescendants())
                    if (d is ItemsControl i && i.Classes.Contains("dx-feed")) { _list = i; break; }
                return _list;
            }
        }

        private void OnLayout(object? sender, EventArgs e)
        {
            if (_adjusting || _sv.Content is not Visual content || List is not { } list) return;
            var offset = _sv.Offset.Y;

            // 锚点按数据项跟踪：顶部插入/删除时容器可能被回收换绑，
            // 找到仍承载锚点数据的容器即视为同一锚点，Y 变化照常补偿。
            // 热路径零 LINQ/零分配：手写循环找容器，TranslatePoint 只算一次。
            if (_anchorData is not null && (_anchor is null || !ReferenceEquals(_anchor.DataContext, _anchorData)))
            {
                foreach (var c in list.GetRealizedContainers())
                    if (ReferenceEquals(c.DataContext, _anchorData)) { _anchor = c; break; }
            }
            Point? anchorPt = null;
            if (_anchor is not null && ReferenceEquals(_anchor.DataContext, _anchorData))
                anchorPt = _anchor.TranslatePoint(default, content);
            var anchorValid = anchorPt is { } ap
                && ap.Y + _anchor!.Bounds.Height > offset
                && ap.Y < offset + Math.Max(_sv.Viewport.Height, 1);
            if (!anchorValid)
            {
                Control? best = null;
                var bestY = double.MaxValue;
                foreach (var c in list.GetRealizedContainers())
                {
                    if (c.Bounds.Height <= 0) continue;
                    if (c.TranslatePoint(default, content) is not { } pt) continue;
                    if (pt.Y + c.Bounds.Height > offset && pt.Y < bestY) { best = c; bestY = pt.Y; }
                }
                _anchor = best;
                _anchorData = best?.DataContext;
                _anchorY = best is null ? 0 : bestY;
                _pendingDelta = 0;
                return;
            }

            var delta = anchorPt!.Value.Y - _anchorY;
            _anchorY = anchorPt.Value.Y;
            if (Math.Abs(delta) < 0.5) return;
            if (offset <= 1) { _pendingDelta = 0; return; }
            _pendingDelta += delta;
            if (IsIdle) ApplyPending();
            else ScheduleIdleCheck(); // 拖动/惯性中只累积，停稳后补
        }
    }
}
