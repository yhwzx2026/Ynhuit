using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Ynhuit.Controls;

/// <summary>
/// 信息流滚动稳定（2026-12-17 跳变/惯性修复）：挂在信息流 ScrollViewer 上。
/// 1) 惯性：Avalonia IsScrollInertiaEnabled 默认虽为 true，真机甩动却无惯性（手势竞争/
    ///    虚拟化 extent 修正吃掉），故关原生、自研 fling：跟踪手指速度，松手按指数衰减
    ///    继续滑（竖向占优才触发，横滑翻页不抢），按下即停。
/// 2) 锚定当前可见卡片而非绝对偏移：记录首个（部分）可见条目容器在内容坐标系的 Y；
///    布局后若它变了（上方卡片图片加载改高、全文回填加图、虚拟化高度估算修正），
///    把 Offset 同步增减相同量，可见卡片在视口中的位置不动，不跳回已滑过区域。
///    正常滚动只改 Offset 不改内容 Y，不会被锚定抵消；惯性滚动同理。
///    在顶部（Offset≈0）不锚定，刷新/回填不把人顶离顶部。
/// 用法：c:FeedScroll.Enabled="True"（列表须带 dx-feed 类）。
/// </summary>
public static class FeedScroll
{
    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, bool>("Enabled", typeof(FeedScroll));

    public static bool GetEnabled(ScrollViewer sv) => sv.GetValue(EnabledProperty);
    public static void SetEnabled(ScrollViewer sv, bool v) => sv.SetValue(EnabledProperty, v);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, Anchor> Anchors = new();

    static FeedScroll()
    {
        EnabledProperty.Changed.AddClassHandler<ScrollViewer>((sv, e) =>
        {
            if (e.GetNewValue<bool>()) Anchors.AddOrUpdate(sv, new Anchor(sv));
        });
    }

    /// <summary>探针入口：直接以给定速度启动 fling 验衰减。</summary>
    public static bool TryStartFling(ScrollViewer sv, double velocity)
    {
        if (!Anchors.TryGetValue(sv, out var a)) return false;
        a.StartFling(velocity);
        return true;
    }

    private sealed class Anchor
    {
        private readonly ScrollViewer _sv;
        private Control? _anchor;
        private object? _anchorData;
        private double _anchorY;
        private bool _adjusting;
        // fling 状态
        private readonly System.Collections.Generic.List<(double t, double y)> _samples = new();
        private Point _pressPos;
        private bool _tracking;
        private bool _flingActive;
        private TimeSpan _flingLastTs;
        private double _flingVelocity; // Offset 速度 dp/s（手指上滑为正）
        private DateTime _flingLast;

        public Anchor(ScrollViewer sv)
        {
            _sv = sv;
            sv.IsScrollInertiaEnabled = false; // 自研 fling 替代，避免双份惯性
            sv.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            sv.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            sv.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            sv.LayoutUpdated += OnLayout;
            sv.DetachedFromVisualTree += (_, _) => { _anchor = null; _anchorData = null; };
        }

        private void OnPressed(object? s, PointerPressedEventArgs e)
        {
            StopFling();
            _tracking = e.Pointer.Type is PointerType.Touch or PointerType.Pen;
            _pressPos = e.GetPosition(_sv);
            _samples.Clear();
            if (_tracking) _samples.Add((Now(), _pressPos.Y));
        }

        private void OnMoved(object? s, PointerEventArgs e)
        {
            if (!_tracking) return;
            var p = e.GetPosition(_sv);
            // 横向占优（轮播翻页/抽屉）：放弃竖向 fling 跟踪
            if (Math.Abs(p.X - _pressPos.X) > Math.Abs(p.Y - _pressPos.Y) + 12) { _tracking = false; return; }
            _samples.Add((Now(), p.Y));
            while (_samples.Count > 2 && Now() - _samples[0].t > 0.12) _samples.RemoveAt(0);
        }

        private void OnReleased(object? s, PointerReleasedEventArgs e)
        {
            if (!_tracking) return;
            _tracking = false;
            if (_samples.Count < 2) return;
            var (t0, y0) = _samples[0];
            var (t1, y1) = _samples[^1];
            if (t1 - t0 < 0.016) return;
            var fingerVy = (y1 - y0) / (t1 - t0);
            if (Math.Abs(fingerVy) > 250) StartFling(-fingerVy);
        }

        private static double Now() => DateTime.UtcNow.Ticks / 1e7;

        /// <summary>松手惯性：指数衰减（时间常数 0.35s），到界/低速停。探针可反射调用。</summary>
        internal void StartFling(double velocity)
        {
            _flingVelocity = Math.Clamp(velocity, -6000, 6000);
            _flingLast = DateTime.UtcNow;
            _flingLastTs = TimeSpan.Zero;
            if (!_flingActive) { _flingActive = true; FrameClock.Subscribe(OnFlingFrame); }
        }

        private void OnFlingFrame(TimeSpan ts)
        {
            var dt = _flingLastTs == TimeSpan.Zero ? 1 / 60.0
                : Math.Clamp((ts - _flingLastTs).TotalSeconds, 0.001, 0.05);
            _flingLastTs = ts;
            var max = Math.Max(0, _sv.Extent.Height - _sv.Viewport.Height);
            var next = Math.Clamp(_sv.Offset.Y + _flingVelocity * dt, 0, max);
            _sv.Offset = new Vector(_sv.Offset.X, next);
            _flingVelocity *= Math.Exp(-dt / 0.35);
            if (Math.Abs(_flingVelocity) < 25 || next <= 0 || next >= max) StopFling();
        }

        private void StopFling()
        {
            if (!_flingActive) return;
            _flingActive = false;
            FrameClock.Unsubscribe(OnFlingFrame);
        }

        private ItemsControl? List => _sv.GetVisualDescendants().OfType<ItemsControl>()
            .FirstOrDefault(i => i.Classes.Contains("dx-feed"));

        private void OnLayout(object? sender, EventArgs e)
        {
            if (_adjusting || _sv.Content is not Visual content || List is not { } list) return;
            var offset = _sv.Offset.Y;

            // 锚点失效（回收换数据 / 已滑出视口上方 / 不再实现）：重新选首个可见条目，本帧不补偿
            var anchorValid = _anchor is not null
                && ReferenceEquals(_anchor.DataContext, _anchorData)
                && _anchor.TranslatePoint(default, content) is { } cur
                && cur.Y + _anchor.Bounds.Height > offset
                && cur.Y < offset + Math.Max(_sv.Viewport.Height, 1);
            if (!anchorValid)
            {
                var best = list.GetRealizedContainers()
                    .Select(c => (c, pt: c.TranslatePoint(default, content)))
                    .Where(t => t.pt is not null && t.c.Bounds.Height > 0
                                && t.pt.Value.Y + t.c.Bounds.Height > offset)
                    .OrderBy(t => t.pt!.Value.Y)
                    .FirstOrDefault();
                _anchor = best.c;
                _anchorData = best.c?.DataContext;
                _anchorY = best.pt?.Y ?? 0;
                return;
            }

            var y = _anchor!.TranslatePoint(default, content)!.Value.Y;
            var delta = y - _anchorY;
            _anchorY = y;
            if (Math.Abs(delta) < 0.5 || offset <= 1) return;
            var max = Math.Max(0, _sv.Extent.Height - _sv.Viewport.Height);
            var next = Math.Clamp(offset + delta, 0, max);
            if (Math.Abs(next - offset) < 0.5) return;
            _adjusting = true;
            try { _sv.Offset = new Vector(_sv.Offset.X, next); }
            finally { _adjusting = false; }
        }
    }
}
