using System;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Duxiva.Controls.Motion;

namespace Duxiva.Controls;

/// <summary>
/// 「呼吸」点按反馈（全局统一）：按下时一层柔和的半透明遮罩淡入，同时轻微缩小（小控件 0.97，卡片 / 组件尺寸以上 0.96）；
/// 松开后弹簧回弹（略微越过 1 再落定）。没有硬闪色、没有 Fluent 的按下底色。
/// 按下那一下还震一记轻的（<see cref="Haptics.Tick"/>，Android 上是 EffectClick）：物理反馈只在按下时触发一次，
/// 松手、拖动、滚动不补震；投票按钮也只得这一记，不再另加缩放（它的弹跳在 VoteButton 里已有）。
/// 2026-11-05：缓动从 FrameAnimator（sine）换成弹簧积分器 <see cref="Spring"/>（Controls/Motion/Spring.cs），调用方式不变。
///
/// 实现：
/// - 监听控件的 <c>:pressed</c> 伪类（Button / ToggleButton / RadioButton / ListBoxItem / MenuItem 都有）。
/// - 动画推进可动画的 double 附加属性 <see cref="LevelProperty"/>（0 → 1），再在代码里换算成 ScaleTransform 和遮罩不透明度
///   （Avalonia 12 的 RenderTransform 没有动画器）。
/// - 遮罩画在 AdornerLayer 上（直接加到 layer.Children + SetAdornedElement，不占用控件唯一的 Adorner，键盘焦点框照常显示），
///   圆角取控件 CornerRadius，或按钮内容 Border 的圆角，也可用 <see cref="CornerRadiusProperty"/> 指定。
/// - 遮罩颜色随主题：主题字典里的 <c>Dx.Brush.Breath</c>（深色约 10% 白、浅色约 8% 黑）；
///   控件自身是不透明浅色底（如白色主按钮）时自动改用黑色遮罩。
/// - 快速轻点也能看到完整一次「呼吸」：按下动画没走完就松开时，先走完再回落。
///
/// 全局开启见 Styles/Feedback.axaml（<c>c:BreathFeedback.IsEnabled</c>）。底部导航胶囊不使用（保留 PopScale 弹跳）。
/// </summary>
public static class BreathFeedback
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsEnabled", typeof(BreathFeedback));

    /// <summary>呼吸进度 0（静止）~ 1（完全按下）。可以被 Animation / Transition 驱动。</summary>
    public static readonly AttachedProperty<double> LevelProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("Level", typeof(BreathFeedback));

    /// <summary>按下时的缩放；NaN（默认）= 自动：组件尺寸以上（短边 ≥ 64、长边 ≥ 120，如卡片 / 磁贴）0.96；
    /// 其余小控件 / 细长整行按「最多缩进约 8px」取值（不小于 0.97、不大于 0.99）。</summary>
    public static readonly AttachedProperty<double> ScaleProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("Scale", typeof(BreathFeedback), double.NaN);

    /// <summary>遮罩圆角（不设时自动推断）。</summary>
    public static readonly AttachedProperty<CornerRadius?> CornerRadiusProperty =
        AvaloniaProperty.RegisterAttached<Control, CornerRadius?>("CornerRadius", typeof(BreathFeedback));

    /// <summary>是否画遮罩（默认 true；false 时只有缩放）。</summary>
    public static readonly AttachedProperty<bool> OverlayProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Overlay", typeof(BreathFeedback), true);

    public static bool GetIsEnabled(Control c) => c.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(Control c, bool v) => c.SetValue(IsEnabledProperty, v);
    public static double GetLevel(Control c) => c.GetValue(LevelProperty);
    public static void SetLevel(Control c, double v) => c.SetValue(LevelProperty, v);
    public static double GetScale(Control c) => c.GetValue(ScaleProperty);
    public static void SetScale(Control c, double v) => c.SetValue(ScaleProperty, v);
    public static CornerRadius? GetCornerRadius(Control c) => c.GetValue(CornerRadiusProperty);
    public static void SetCornerRadius(Control c, CornerRadius? v) => c.SetValue(CornerRadiusProperty, v);
    public static bool GetOverlay(Control c) => c.GetValue(OverlayProperty);
    public static void SetOverlay(Control c, bool v) => c.SetValue(OverlayProperty, v);

    /// <summary>按下：干脆、几乎不过冲。</summary>
    public static readonly SpringConfig PressSpring = SpringConfig.Snappy;
    /// <summary>松开：轻微过冲的回弹（ζ≈0.6）。</summary>
    public static readonly SpringConfig ReleaseSpring = new(320, 22);
    /// <summary>按下时给的初速度（level/秒）：快速轻点也能看到一次完整的「呼吸」。</summary>
    public const double PressKick = 9;

    private sealed class State
    {
        public Spring? Spring;
        public readonly ScaleTransform Scale = new(1, 1);
        /// <summary>写给控件的变换 = 控件原有 RenderTransform（如本地 scale(0.8)）× 呼吸缩放。</summary>
        public readonly MatrixTransform Combined = new();
        public Matrix BaseMatrix = Matrix.Identity;
        public IDisposable? TransformToken;
        public Border? Overlay;
        public AdornerLayer? Layer;
        public bool Pressed;
        public NotifyCollectionChangedEventHandler? Handler;
        public double TargetScale = 0.97;
    }

    private static readonly ConditionalWeakTable<Control, State> States = new();

    static BreathFeedback()
    {
        IsEnabledProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            if (e.GetNewValue<bool>()) Attach(c); else Detach(c);
        });
        LevelProperty.Changed.AddClassHandler<Control>((c, e) => Apply(c, e.GetNewValue<double>()));
    }

    /// <summary>截图 / 测试用：不经过指针直接模拟按下或松开。不震动（模拟不是真人按压）。</summary>
    public static void Simulate(Control c, bool pressed) => OnPressedChanged(c, pressed, haptic: false);

    private static void Attach(Control c)
    {
        if (States.TryGetValue(c, out _)) return;
        var s = new State();
        s.Handler = (_, _) =>
        {
            var pressed = c.Classes.Contains(":pressed");
            if (pressed != s.Pressed) OnPressedChanged(c, pressed);
        };
        States.Add(c, s);
        c.Classes.CollectionChanged += s.Handler;
        c.DetachedFromVisualTree += OnDetached;
    }

    private static void Detach(Control c)
    {
        if (!States.TryGetValue(c, out var s)) return;
        c.Classes.CollectionChanged -= s.Handler;
        c.DetachedFromVisualTree -= OnDetached;
        s.Spring?.Stop();
        Reset(c, s);
        States.Remove(c);
    }

    private static void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control c && States.TryGetValue(c, out var s))
        {
            s.Spring?.Stop();
            s.Pressed = false;
            Reset(c, s);
        }
    }

    private static void OnPressedChanged(Control c, bool pressed, bool haptic = true)
    {
        if (!States.TryGetValue(c, out var s))
        {
            Attach(c);
            if (!States.TryGetValue(c, out s)) return;
        }
        s.Pressed = pressed;
        if (s.Spring is null)
        {
            s.Spring = new Spring(c, LevelProperty, PressSpring) { RestDelta = 0.002, RestVelocity = 0.02 };
            s.Spring.Settled += () => { if (!s.Pressed) Reset(c, s); };
        }
        if (pressed)
        {
            // 物理按压反馈：按下那一下震一记轻的（Tick），不要等 Click；同一按压只震一次
            // （:pressed 只变一次；即使 Jelly / PopScale 也在同一按压上 Tick，Haptics 50ms 内会合并）。
            // 松手不补震；按压后拖走（列表滑动）也不再补震。
            if (haptic) Haptics.Tick();
            Prepare(c, s);
            s.Spring.Config = PressSpring;
            // 保留当前速度（松开后又按下时手势连续），但至少给一个向下的初速度
            s.Spring.AnimateTo(1, Math.Max(s.Spring.Velocity, PressKick));
        }
        else Release(c, s);
    }

    private static void Release(Control c, State s)
    {
        if (s.Spring is null || GetLevel(c) == 0 && !s.Spring.IsRunning) { Reset(c, s); return; }
        // 直接改目标：按下动画没走完时，速度带着它继续往下一点再弹回 —— 轻点也有完整的一次「呼吸」
        s.Spring.Config = ReleaseSpring;
        s.Spring.AnimateTo(0);
        if (!s.Spring.IsRunning && !s.Pressed) Reset(c, s);   // 不在可视树上：Spring 直接跳到 0，不会触发 Settled
    }

    /// <summary>按下开始：确定缩放目标、接管 RenderTransform、在 AdornerLayer 上放遮罩。</summary>
    private static void Prepare(Control c, State s)
    {
        var scale = GetScale(c);
        if (double.IsNaN(scale))
        {
            var max = Math.Max(c.Bounds.Width, c.Bounds.Height);
            var min = Math.Min(c.Bounds.Width, c.Bounds.Height);
            scale = max <= 0 ? 0.97
                : min >= 64 && max >= 120 ? 0.96            // 组件尺寸以上（卡片 / 磁贴）
                : Math.Clamp(1 - 8 / max, 0.97, 0.99);
        }
        s.TargetScale = scale;

        if (s.TransformToken is null)
        {
            // 保留控件原有的变换（本地 / 样式值，但不含 Fluent :pressed 的 0.98 缩小），再乘上呼吸缩放
            var existing = c.RenderTransform;
            s.BaseMatrix = existing is null || c.Classes.Contains(":pressed") && IsFluentPressScale(existing)
                ? Matrix.Identity : existing.Value;
            s.Combined.Matrix = s.BaseMatrix;
            if (existing is null) c.RenderTransformOrigin = RelativePoint.Center;
            // Animation 优先级：盖过 Fluent 按下缩小等样式值，结束时 Dispose 还原
            s.TransformToken = c.SetValue(Visual.RenderTransformProperty, s.Combined, BindingPriority.Animation);
        }

        if (!GetOverlay(c) || s.Overlay is not null) return;
        var layer = AdornerLayer.GetAdornerLayer(c);
        if (layer is null) return;
        var overlay = new Border
        {
            IsHitTestVisible = false,
            Background = OverlayBrush(c),
            CornerRadius = ResolveCornerRadius(c),
            Opacity = 0,
            RenderTransform = s.Scale,
            RenderTransformOrigin = RelativePoint.Center,
        };
        AdornerLayer.SetAdornedElement(overlay, c);
        layer.Children.Add(overlay);
        s.Overlay = overlay;
        s.Layer = layer;
    }

    private static void Apply(Control c, double level)
    {
        if (!States.TryGetValue(c, out var s)) return;
        // 弹簧回弹时 level 会略小于 0（缩放略大于 1）；遮罩不透明度钳到 [0,1]
        level = Math.Max(level, -0.35);
        var k = 1 - (1 - s.TargetScale) * level;
        s.Scale.ScaleX = k;
        s.Scale.ScaleY = k;
        s.Combined.Matrix = s.BaseMatrix * Matrix.CreateScale(k, k);
        if (s.Overlay is not null) s.Overlay.Opacity = Math.Clamp(level, 0, 1);
    }

    private static void Reset(Control c, State s)
    {
        s.Scale.ScaleX = s.Scale.ScaleY = 1;
        s.TransformToken?.Dispose();
        s.TransformToken = null;
        if (s.Overlay is not null)
        {
            s.Layer?.Children.Remove(s.Overlay);
            s.Overlay = null;
            s.Layer = null;
        }
        if (GetLevel(c) != 0) c.SetValue(LevelProperty, 0d);
    }

    /// <summary>Fluent 按钮主题按下时的 scale(0.98)：不当作控件原有变换保留。</summary>
    private static bool IsFluentPressScale(ITransform t) =>
        Math.Abs(t.Value.M11 - 0.98) < 0.001 && Math.Abs(t.Value.M22 - 0.98) < 0.001 && t.Value.M12 == 0 && t.Value.M21 == 0;

    private static IBrush OverlayBrush(Control c)
    {
        // 自身是不透明浅色底（白色主按钮、浅色胶囊）：白色遮罩看不见，改用黑色
        if (c is TemplatedControl { Background: ISolidColorBrush { Color: var bg } } && bg.A > 200)
        {
            var lum = (0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B) / 255;
            if (lum > 0.6) return new SolidColorBrush(Color.FromArgb(0x1A, 0, 0, 0));
            if (lum < 0.4) return new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        }
        if (c.TryFindResource("Dx.Brush.Breath", c.ActualThemeVariant, out var r) && r is IBrush b) return b;
        return new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
    }

    private static CornerRadius ResolveCornerRadius(Control c)
    {
        if (GetCornerRadius(c) is { } explicitRadius) return explicitRadius;
        var r = c is TemplatedControl tc ? tc.CornerRadius : default;
        if (r == default && c is ContentControl { Content: Border b }) r = b.CornerRadius;
        if (r == default && c is Border own) r = own.CornerRadius;
        // 胶囊（999）按实际尺寸收成半高，避免遮罩圆角溢出
        var half = Math.Min(c.Bounds.Width, c.Bounds.Height) / 2;
        if (half > 0)
            r = new CornerRadius(Math.Min(r.TopLeft, half), Math.Min(r.TopRight, half),
                Math.Min(r.BottomRight, half), Math.Min(r.BottomLeft, half));
        return r;
    }
}
