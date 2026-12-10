using System;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Duxiva.Controls.Glass;

namespace Duxiva.Controls.Motion;

/// <summary>
/// 果冻 / 水滴形变（附加行为）。两个逐帧弹簧（<see cref="Spring"/>）推进自定义 double 附加属性：
/// <see cref="SqueezeProperty"/>（长宽比形变，sx = z·(1+q)，sy = z/(1+q)，面积守恒 sx·sy = z²）与 <see cref="SizeProperty"/>（整体缩放 z），
/// 回调里换算成 <see cref="ScaleXProperty"/> / <see cref="ScaleYProperty"/> 写进一个 ScaleTransform（Avalonia 12 的 RenderTransform 没有动画器）。
/// - 按下：水滴压扁（横 +6% / 纵 −6%），原点在触点；松开：欠阻尼回弹（ζ≈0.21，2–3 次可见振荡，≤500ms 静止）。
///   按下那一下还震一记轻的（<see cref="Haptics.Tick"/>，见 <see cref="Press"/>）；拖拽拉伸、出现 / 消失不震动。
/// - <see cref="Appear"/>：blob-in，整体 0.85 → 1.04 → 1，同时长宽比摆动一下。
/// - <see cref="Stretch"/> / <see cref="EndStretch"/>：拖拽时按位移橡皮筋拉伸，松手果冻回弹。
/// - 关联的 <see cref="LiquidGlass"/>（<see cref="GlassProperty"/>，或控件本身是 LiquidGlass）按压扁量得到 PressAmount（透镜鼓起 + 提亮）。
/// 弹簧静止即不再请求帧 → 闲置零重绘。<see cref="MotionPrefs.Reduced"/> 时全部退化为无形变。
/// XAML：<c>m:Jelly.IsEnabled="True"</c>（模板内的元素监听 TemplatedParent 的指针，按钮捕获指针也能收到松开）。
/// </summary>
public static class Jelly
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsEnabled", typeof(Jelly));
    /// <summary>长宽比形变 q（弹簧推进）。</summary>
    public static readonly AttachedProperty<double> SqueezeProperty =
        AvaloniaProperty.RegisterAttached<Visual, double>("Squeeze", typeof(Jelly));
    /// <summary>整体缩放 z（弹簧推进）。</summary>
    public static readonly AttachedProperty<double> SizeProperty =
        AvaloniaProperty.RegisterAttached<Visual, double>("Size", typeof(Jelly), 1.0);
    /// <summary>输出：当前横 / 纵缩放（只读语义，由回调写入，供调试 / 截图）。</summary>
    public static readonly AttachedProperty<double> ScaleXProperty =
        AvaloniaProperty.RegisterAttached<Visual, double>("ScaleX", typeof(Jelly), 1.0);
    public static readonly AttachedProperty<double> ScaleYProperty =
        AvaloniaProperty.RegisterAttached<Visual, double>("ScaleY", typeof(Jelly), 1.0);
    /// <summary>形变原点（相对 0..1）。按下时改为触点；NaN = 不覆盖控件自己的 RenderTransformOrigin。</summary>
    public static readonly AttachedProperty<double> OriginXProperty =
        AvaloniaProperty.RegisterAttached<Visual, double>("OriginX", typeof(Jelly), double.NaN);
    public static readonly AttachedProperty<double> OriginYProperty =
        AvaloniaProperty.RegisterAttached<Visual, double>("OriginY", typeof(Jelly), double.NaN);
    /// <summary>按压压扁量（默认 0.06）。</summary>
    public static readonly AttachedProperty<double> DepthProperty =
        AvaloniaProperty.RegisterAttached<Visual, double>("Depth", typeof(Jelly), 0.06);
    /// <summary>按压时整体缩小量（默认 0.02）。</summary>
    public static readonly AttachedProperty<double> ShrinkProperty =
        AvaloniaProperty.RegisterAttached<Visual, double>("Shrink", typeof(Jelly), 0.02);
    /// <summary>喂 PressAmount 的玻璃（null 且控件本身是 LiquidGlass 时用它自己）。</summary>
    public static readonly AttachedProperty<LiquidGlass?> GlassProperty =
        AvaloniaProperty.RegisterAttached<Visual, LiquidGlass?>("Glass", typeof(Jelly));

    /// <summary>挂到可视树时自动 <see cref="Appear"/>（弹出菜单 / 浮层的展示器）。</summary>
    public static readonly AttachedProperty<bool> AppearOnAttachProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("AppearOnAttach", typeof(Jelly));
    public static bool GetAppearOnAttach(Control c) => c.GetValue(AppearOnAttachProperty);
    public static void SetAppearOnAttach(Control c, bool v) => c.SetValue(AppearOnAttachProperty, v);

    public static bool GetIsEnabled(Control c) => c.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(Control c, bool v) => c.SetValue(IsEnabledProperty, v);
    public static double GetSqueeze(Visual c) => c.GetValue(SqueezeProperty);
    public static void SetSqueeze(Visual c, double v) => c.SetValue(SqueezeProperty, v);
    public static double GetSize(Visual c) => c.GetValue(SizeProperty);
    public static void SetSize(Visual c, double v) => c.SetValue(SizeProperty, v);
    public static double GetScaleX(Visual c) => c.GetValue(ScaleXProperty);
    public static void SetScaleX(Visual c, double v) => c.SetValue(ScaleXProperty, v);
    public static double GetScaleY(Visual c) => c.GetValue(ScaleYProperty);
    public static void SetScaleY(Visual c, double v) => c.SetValue(ScaleYProperty, v);
    public static double GetOriginX(Visual c) => c.GetValue(OriginXProperty);
    public static void SetOriginX(Visual c, double v) => c.SetValue(OriginXProperty, v);
    public static double GetOriginY(Visual c) => c.GetValue(OriginYProperty);
    public static void SetOriginY(Visual c, double v) => c.SetValue(OriginYProperty, v);
    public static double GetDepth(Visual c) => c.GetValue(DepthProperty);
    public static void SetDepth(Visual c, double v) => c.SetValue(DepthProperty, v);
    public static double GetShrink(Visual c) => c.GetValue(ShrinkProperty);
    public static void SetShrink(Visual c, double v) => c.SetValue(ShrinkProperty, v);
    public static LiquidGlass? GetGlass(Visual c) => c.GetValue(GlassProperty);
    public static void SetGlass(Visual c, LiquidGlass? v) => c.SetValue(GlassProperty, v);

    /// <summary>按下：快速、几乎不过冲。</summary>
    public static readonly SpringConfig PressSpring = new(900, 52);
    /// <summary>松开果冻：ω≈37rad/s（≈0.17s 周期），ζ≈0.21 → 2–3 次可见振荡，~0.45s 衰减到 &lt;0.002。</summary>
    public static readonly SpringConfig WobbleSpring = new(1400, 16);
    /// <summary>blob-in：ζ≈0.37，0.85 起跳过冲到 ≈1.04。</summary>
    public static readonly SpringConfig AppearSpring = new(600, 18);

    private sealed class State
    {
        public Spring? Q, Z;
        public readonly ScaleTransform Scale = new(1, 1);
        public ITransform? Foreign;
        public bool Installed, Pressed;
        public Action? Changed;
        public Control? Host;
        public EventHandler<PointerPressedEventArgs>? OnPress;
        public EventHandler<PointerReleasedEventArgs>? OnRelease;
        public EventHandler<PointerCaptureLostEventArgs>? OnLost;
    }

    private static readonly ConditionalWeakTable<Visual, State> States = new();

    static Jelly()
    {
        IsEnabledProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            if (e.NewValue is true) { c.AttachedToVisualTree += OnAttached; if (c.IsAttachedToVisualTree()) Hook(c); }
            else { c.AttachedToVisualTree -= OnAttached; Unhook(c); }
        });
        AppearOnAttachProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            c.AttachedToVisualTree -= OnAttachedAppear;
            if (e.NewValue is true) { c.AttachedToVisualTree += OnAttachedAppear; if (c.IsAttachedToVisualTree()) Appear(c, 0.9); }
        });
        SqueezeProperty.Changed.AddClassHandler<Visual>((v, _) => Apply(v));
        SizeProperty.Changed.AddClassHandler<Visual>((v, _) => Apply(v));
    }

    private static State Get(Visual v)
    {
        var s = States.GetValue(v, _ => new State());
        s.Q ??= new Spring(v, SqueezeProperty, WobbleSpring) { RestDelta = 0.002, RestVelocity = 0.05 };
        s.Z ??= new Spring(v, SizeProperty, AppearSpring) { RestDelta = 0.002, RestVelocity = 0.05 };
        return s;
    }

    /// <summary>每帧形变回调（如 dock 需要连带标脏整条玻璃）。</summary>
    public static void Observe(Visual v, Action onFrame) => Get(v).Changed += onFrame;

    /// <summary>当前是否有形变在动（截图 / 测试用）。</summary>
    public static bool IsAnimating(Visual v) =>
        States.TryGetValue(v, out var s) && (s.Q?.IsRunning == true || s.Z?.IsRunning == true);

    // ───────────── 公共动作 ─────────────

    /// <summary>按下：水滴压扁，原点在触点（相对 v 的坐标；null = 中心）。
    /// 按下那一下还震一记轻的（<see cref="Haptics.Tick"/>）：震动不是视觉动效，所以不跟随
    /// <see cref="MotionPrefs.Reduced"/>——玻璃 Off 时 Reduced 恒为真、形变已退化，触感仍要给。
    /// 拖拽拉伸（<see cref="Stretch"/> / <see cref="EndStretch"/>）、出现 / 消失不震动。</summary>
    public static void Press(Visual v, Point? at = null, bool haptic = true)
    {
        // 先震动再判断 Reduced：玻璃 Off 时 Press 会直接 Reset（无形变），但 Tick 仍要发出。
        if (haptic) Haptics.Tick();
        if (MotionPrefs.Reduced) { Reset(v); return; }
        var s = Get(v);
        s.Pressed = true;
        SetOrigin(v, at);
        s.Q!.Config = PressSpring; s.Q.AnimateTo(GetDepth(v), Math.Max(s.Q.Velocity, 0.8));
        s.Z!.Config = PressSpring; s.Z.AnimateTo(1 - GetShrink(v));
    }

    /// <summary>松开：欠阻尼果冻回弹（压扁量带着弹性越过 0 变「高瘦」再回来）。</summary>
    public static void Release(Visual v)
    {
        if (MotionPrefs.Reduced) { Reset(v); return; }
        var s = Get(v);
        s.Pressed = false;
        s.Q!.Config = WobbleSpring; s.Q.AnimateTo(0, Math.Min(s.Q.Velocity, 0) - 0.6);
        s.Z!.Config = WobbleSpring; s.Z.AnimateTo(1);
    }

    /// <summary>出现：blob-in（整体 from → ≈1.04 → 1，长宽比同时摆动）。</summary>
    public static void Appear(Visual v, double from = 0.85)
    {
        if (MotionPrefs.Reduced) { Reset(v); return; }
        var s = Get(v);
        s.Z!.Config = AppearSpring; s.Z.Snap(from); s.Z.AnimateTo(1);
        s.Q!.Config = WobbleSpring; s.Q.Snap(0); s.Q.AnimateTo(0, -1.1);   // 先高瘦、后扁宽，再静止
    }

    /// <summary>消失：整体收缩到 <paramref name="to"/>（快、不过冲）；配合调用方的淡出。减少动态效果时直接复位。</summary>
    public static void Disappear(Visual v, double to = 0.86)
    {
        if (MotionPrefs.Reduced) { Reset(v); return; }
        var s = Get(v);
        s.Q!.Config = PressSpring; s.Q.AnimateTo(0);
        s.Z!.Config = PressSpring; s.Z.AnimateTo(to);
    }

    private static void OnAttachedAppear(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control c) Appear(c, 0.9);
    }

    /// <summary>拖拽拉伸（橡皮筋，越拉越硬，上限约 ±10%）：横向位移 → 扁宽，纵向 → 高瘦。</summary>
    public static void Stretch(Visual v, double dx, double dy)
    {
        if (MotionPrefs.Reduced) return;
        var s = Get(v);
        s.Q!.Snap(Rubber(dx) - Rubber(dy));
    }

    /// <summary>拖拽结束：从当前拉伸量果冻回弹。</summary>
    public static void EndStretch(Visual v, double velocity = 0)
    {
        if (MotionPrefs.Reduced || !States.TryGetValue(v, out var s) || s.Q is null) return;
        s.Q.Config = WobbleSpring; s.Q.AnimateTo(0, velocity);
    }

    /// <summary>立即复位为无形变。</summary>
    public static void Reset(Visual v)
    {
        if (!States.TryGetValue(v, out var s)) return;
        s.Pressed = false;
        s.Q?.Snap(0); s.Z?.Snap(1);
    }

    private static double Rubber(double d) => Math.Sign(d) * 0.10 * (1 - 1 / (1 + Math.Abs(d) / 160));

    private static void SetOrigin(Visual v, Point? at)
    {
        var b = v.Bounds;
        if (at is { } p && b.Width > 0 && b.Height > 0)
        {
            SetOriginX(v, Math.Clamp(p.X / b.Width, 0.15, 0.85));
            SetOriginY(v, Math.Clamp(p.Y / b.Height, 0.15, 0.85));
        }
        else { SetOriginX(v, 0.5); SetOriginY(v, 0.5); }
    }

    // ───────────── 变换 ─────────────

    private static void Apply(Visual v)
    {
        if (!States.TryGetValue(v, out var s)) return;
        var q = Math.Clamp(GetSqueeze(v), -0.4, 0.4);
        var z = Math.Max(0.01, GetSize(v));
        var sx = z * (1 + q); var sy = z / (1 + q);
        v.SetValue(ScaleXProperty, sx); v.SetValue(ScaleYProperty, sy);
        if (!s.Installed)
        {
            var cur = v.RenderTransform;
            if (cur is null) v.RenderTransform = s.Scale;
            else if (!ReferenceEquals(cur, s.Scale))
            {
                s.Foreign = cur;
                var g = new TransformGroup();
                g.Children.Add(s.Scale);
                if (cur is Transform t) g.Children.Add(t);
                v.RenderTransform = g;
            }
            s.Installed = true;
        }
        var ox = GetOriginX(v); var oy = GetOriginY(v);
        if (!double.IsNaN(ox) && !double.IsNaN(oy)) v.RenderTransformOrigin = new RelativePoint(ox, oy, RelativeUnit.Relative);
        s.Scale.ScaleX = sx; s.Scale.ScaleY = sy;
        var glass = GetGlass(v) ?? v as LiquidGlass;
        if (glass is not null)
        {
            var depth = Math.Max(0.01, GetDepth(v));
            glass.PressAmount = Math.Clamp(Math.Max(0, q) / depth, 0, 1);
        }
        s.Changed?.Invoke();
    }

    // ───────────── XAML 行为（指针） ─────────────

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control c) Hook(c);
    }

    private static void Hook(Control c)
    {
        var s = Get(c);
        var host = c.TemplatedParent as Control ?? c;
        if (ReferenceEquals(s.Host, host)) return;
        Unhook(c);
        s.Host = host;
        // 玻璃按钮：果冻代替全局呼吸缩放（本地值高于全局样式）
        if (!ReferenceEquals(host, c)) BreathFeedback.SetIsEnabled(host, false);
        s.OnPress = (_, e) =>
        {
            if (!e.GetCurrentPoint(host).Properties.IsLeftButtonPressed) return;
            Press(c, e.GetPosition(c));
        };
        s.OnRelease = (_, _) => { if (s.Pressed) Release(c); };
        s.OnLost = (_, _) => { if (s.Pressed) Release(c); };
        host.AddHandler(InputElement.PointerPressedEvent, s.OnPress, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        host.AddHandler(InputElement.PointerReleasedEvent, s.OnRelease, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        host.AddHandler(InputElement.PointerCaptureLostEvent, s.OnLost, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static void Unhook(Control c)
    {
        if (!States.TryGetValue(c, out var s) || s.Host is not { } host) return;
        if (s.OnPress is not null) host.RemoveHandler(InputElement.PointerPressedEvent, s.OnPress);
        if (s.OnRelease is not null) host.RemoveHandler(InputElement.PointerReleasedEvent, s.OnRelease);
        if (s.OnLost is not null) host.RemoveHandler(InputElement.PointerCaptureLostEvent, s.OnLost);
        s.Host = null;
        Reset(c);
    }

    /// <summary>截图 / 测试：模拟一次点按（按下后立刻松开）。不震动（模拟不是真人按压）。</summary>
    public static void SimulateTap(Visual v, Point? at = null)
    {
        Press(v, at, haptic: false);
        Get(v).Q!.Snap(GetDepth(v)); Get(v).Z!.Snap(1 - GetShrink(v));
        Release(v);
    }
}
