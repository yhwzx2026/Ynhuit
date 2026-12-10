using System;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace Duxiva.Controls;

/// <summary>
/// 点按「弹一下」：子元素 1.0 → 1.12 → 1.0（约 220ms，ease-out），期间带 <c>:popping</c> 伪类（用于把图标点亮成品牌色）。
/// Avalonia 12 里 RenderTransform 没有动画器，所以动画推进的是自定义 double 属性 <see cref="Pop"/>，
/// 再在代码里写进 ScaleTransform。默认在最近的祖先 Button 被点击时触发，也可以直接调用 <see cref="Play"/>。
/// 物理反馈：祖先 Button 按下那一下震一记轻的（<see cref="Haptics.Tick"/>）；<see cref="Play"/> 本身是 Click 时
/// 才跑的视觉动画，不再补震——按下已震过，Click 时再震就是一次按压震两次。
/// 注意：目前没有 XAML 在用 PopScale（底部 dock 的按压实际走 DockItemView + Jelly）；这里的接线是给这个
/// 控件本身的约定，以后有用到的地方直接生效。
/// 用法：<c>&lt;c:PopScale&gt;&lt;PathIcon .../&gt;&lt;/c:PopScale&gt;</c>
/// </summary>
public class PopScale : Decorator
{
    public static readonly StyledProperty<double> PopProperty =
        AvaloniaProperty.Register<PopScale, double>(nameof(Pop), 1.0);

    /// <summary>峰值缩放（默认 1.12：克制一点，1.18 太冲）。</summary>
    public static readonly StyledProperty<double> PeakProperty =
        AvaloniaProperty.Register<PopScale, double>(nameof(Peak), 1.12);

    /// <summary>动画时长（默认 220ms）。</summary>
    public static readonly StyledProperty<TimeSpan> DurationProperty =
        AvaloniaProperty.Register<PopScale, TimeSpan>(nameof(Duration), TimeSpan.FromMilliseconds(220));

    /// <summary>是否在祖先 Button 点击时自动播放（默认 true）。</summary>
    public static readonly StyledProperty<bool> PlayOnClickProperty =
        AvaloniaProperty.Register<PopScale, bool>(nameof(PlayOnClick), true);

    public double Pop { get => GetValue(PopProperty); set => SetValue(PopProperty, value); }
    public double Peak { get => GetValue(PeakProperty); set => SetValue(PeakProperty, value); }
    public TimeSpan Duration { get => GetValue(DurationProperty); set => SetValue(DurationProperty, value); }
    public bool PlayOnClick { get => GetValue(PlayOnClickProperty); set => SetValue(PlayOnClickProperty, value); }

    private readonly ScaleTransform _scale = new(1, 1);
    private Button? _button;
    private CancellationTokenSource? _cts;
    /// <summary>当前按压是否已震过（同一按压只震一次；松开 / 丢失捕获后复位）。</summary>
    private bool _down;

    public PopScale()
    {
        RenderTransform = _scale;
        RenderTransformOrigin = RelativePoint.Center;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PopProperty)
        {
            var v = change.GetNewValue<double>();
            _scale.ScaleX = v;
            _scale.ScaleY = v;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _button = this.FindAncestorOfType<Button>();
        if (_button is not null)
        {
            _button.Click += OnClick;
            // 物理反馈走「按下」不是 Click：按下那一下 Tick，松手（Click）时不再震。
            _button.PointerPressed += OnButtonPointerPressed;
            _button.PointerReleased += OnButtonPointerReleased;
            _button.PointerCaptureLost += OnButtonPointerCaptureLost;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_button is not null)
        {
            _button.Click -= OnClick;
            _button.PointerPressed -= OnButtonPointerPressed;
            _button.PointerReleased -= OnButtonPointerReleased;
            _button.PointerCaptureLost -= OnButtonPointerCaptureLost;
        }
        _button = null;
        _down = false;
        _cts?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnButtonPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_down || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _down = true;
        Haptics.Tick();
    }

    private void OnButtonPointerReleased(object? sender, PointerReleasedEventArgs e) => _down = false;

    private void OnButtonPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _down = false;

    private void OnClick(object? sender, RoutedEventArgs e)
    {
        if (PlayOnClick) Play();
    }

    /// <summary>播放一次弹跳；重复点击会从头开始。只做视觉动画，不震动（按下那一下已在
    /// <see cref="OnButtonPointerPressed"/> 里 Tick；这里再震就是一次按压震两次）。</summary>
    public async void Play()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        PseudoClasses.Set(":popping", true);
        var anim = new Animation
        {
            Duration = Duration,
            Easing = new CubicEaseOut(),
            FillMode = FillMode.None,
            Children =
            {
                new KeyFrame { Cue = new Cue(0.0), Setters = { new Setter(PopProperty, 1.0) } },
                new KeyFrame { Cue = new Cue(0.4), Setters = { new Setter(PopProperty, Peak) } },
                new KeyFrame { Cue = new Cue(1.0), Setters = { new Setter(PopProperty, 1.0) } },
            },
        };
        try { await anim.RunAsync(this, cts.Token); }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                Pop = 1.0;
                PseudoClasses.Set(":popping", false);
            }
        }
    }
}
