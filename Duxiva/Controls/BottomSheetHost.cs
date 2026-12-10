using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Duxiva.Controls.Glass;
using Duxiva.Controls.Motion;

namespace Duxiva.Controls;

/// <summary>
/// 底部弹窗宿主：半透明遮罩 + 从底部滑入的圆角面板（带拖拽手柄）。
/// 面板底 = Regular 液态玻璃（<see cref="SheetGlass"/>，档位 Off = 实心半透明）；弹窗声明了 SheetBackground 时用它的实色。
/// 开合用弹簧（<see cref="Spring"/>，近临界阻尼，不露底缝），拖拽松手带速度回弹；静止不重绘。
/// 点遮罩、向下拖动超过 30% 高度都会关闭；关闭时把 Sheet 置空（双向绑定回 SheetService）。
/// 放在页面最上层，Sheet 为 null 时完全不可见、不拦截点击。
/// </summary>
public class BottomSheetHost : Panel
{
    public static readonly StyledProperty<object?> SheetProperty =
        AvaloniaProperty.Register<BottomSheetHost, object?>(nameof(Sheet), defaultBindingMode: BindingMode.TwoWay);

    public object? Sheet { get => GetValue(SheetProperty); set => SetValue(SheetProperty, value); }

    /// <summary>
    /// 附加属性：弹窗视图可声明自己的面板底色（如评论编辑器用 Surface，社区类型用 Background）。
    /// </summary>
    public static readonly AttachedProperty<IBrush?> SheetBackgroundProperty =
        AvaloniaProperty.RegisterAttached<BottomSheetHost, Control, IBrush?>("SheetBackground");

    public static IBrush? GetSheetBackground(Control c) => c.GetValue(SheetBackgroundProperty);
    public static void SetSheetBackground(Control c, IBrush? v) => c.SetValue(SheetBackgroundProperty, v);

    /// <summary>
    /// 附加属性：遮罩不透明度（默认 1）。评论编辑器设为 0：原版打开编辑器时背景不变暗，
    /// 但点按编辑器外部仍可关闭。
    /// </summary>
    public static readonly AttachedProperty<double> ScrimOpacityProperty =
        AvaloniaProperty.RegisterAttached<BottomSheetHost, Control, double>("ScrimOpacity", 1.0);

    public static double GetScrimOpacity(Control c) => c.GetValue(ScrimOpacityProperty);
    public static void SetScrimOpacity(Control c, double v) => c.SetValue(ScrimOpacityProperty, v);

    /// <summary>附加属性：是否显示顶部拖拽手柄（默认显示；登录弹窗不显示）。</summary>
    public static readonly AttachedProperty<bool> ShowHandleProperty =
        AvaloniaProperty.RegisterAttached<BottomSheetHost, Control, bool>("ShowHandle", true);

    public static bool GetShowHandle(Control c) => c.GetValue(ShowHandleProperty);
    public static void SetShowHandle(Control c, bool v) => c.SetValue(ShowHandleProperty, v);

    /// <summary>
    /// 附加属性：弹窗希望的高度（如广告说明 760、社区类型 780）。实际高度 = min(值, 屏幕可用高度)，
    /// 小屏上不会顶出屏幕；内容自己用 ScrollViewer 滚动。代替以前写死的 Height / MinHeight。
    /// </summary>
    public static readonly AttachedProperty<double> PreferredHeightProperty =
        AvaloniaProperty.RegisterAttached<BottomSheetHost, Control, double>("PreferredHeight", double.NaN);

    public static double GetPreferredHeight(Control c) => c.GetValue(PreferredHeightProperty);
    public static void SetPreferredHeight(Control c, double v) => c.SetValue(PreferredHeightProperty, v);

    /// <summary>平板 / 桌面上弹窗最大宽度，居中显示。</summary>
    public const double SheetMaxWidth = 640;

    private Border? _handle;

    private double ScrimTarget => _presenter.Child is Control c ? GetScrimOpacity(c) : 1.0;

    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(240);

    /// <summary>面板下移量（0 = 完全展开）。弹簧动画这个属性，回调里写进 TranslateTransform。</summary>
    public static readonly StyledProperty<double> SheetOffsetProperty =
        AvaloniaProperty.Register<BottomSheetHost, double>(nameof(SheetOffset));

    public double SheetOffset { get => GetValue(SheetOffsetProperty); set => SetValue(SheetOffsetProperty, value); }

    /// <summary>打开：近临界阻尼（ζ≈0.97），干脆、不越过 0（越过会在底边露缝）。关闭：更硬，快速落下。</summary>
    private static readonly SpringConfig OpenSpring = new(360, 37);
    private static readonly SpringConfig CloseSpring = new(520, 46);

    private readonly SheetGlass _glass = new();
    private Spring? _spring;

    private readonly Border _scrim;
    private readonly Border _sheet;
    private readonly ContentPresenter _presenter;
    private readonly TranslateTransform _translate = new();
    private readonly DoubleTransition _fade;

    private Point? _dragStart;
    private bool _closing;

    public BottomSheetHost()
    {
        IsVisible = false;

        _fade = new DoubleTransition { Property = OpacityProperty, Duration = Duration };
        _scrim = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)),
            Opacity = 0,
            Transitions = new Transitions { _fade },
        };
        _scrim.PointerPressed += (_, e) => { RequestClose(); e.Handled = true; };

        var handle = new Border
        {
            Width = 36, Height = 4, CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 10, 0, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            [!Border.BackgroundProperty] = this.GetResourceObservable("Dx.Brush.TextDisabled").ToBinding(),
        };
        _handle = handle;
        var handleArea = new Border { Background = Brushes.Transparent, Child = handle };
        handleArea.PointerPressed += OnDragStart;
        handleArea.PointerMoved += OnDragMove;
        handleArea.PointerReleased += OnDragEnd;
        handleArea.PointerCaptureLost += (_, _) => FinishDrag(0);

        _presenter = new ContentPresenter();
        _presenter.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentPresenter.ChildProperty) ApplySheetBackground();
        };

        var layout = new DockPanel();
        DockPanel.SetDock(handleArea, Dock.Top);
        layout.Children.Add(handleArea);
        layout.Children.Add(_presenter);

        _glass.Children.Add(layout);

        _sheet = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            MaxWidth = SheetMaxWidth,
            CornerRadius = new CornerRadius(24, 24, 0, 0),
            ClipToBounds = true,
            RenderTransform = _translate,
            Child = _glass,
        };
        // 果冻形变：原点在底边中点（底边贴屏，不露缝）
        Jelly.SetOriginX(_sheet, 0.5); Jelly.SetOriginY(_sheet, 1);
        // 面板内的点击不要穿透到遮罩
        _sheet.PointerPressed += (_, e) => e.Handled = true;

        Children.Add(_scrim);
        Children.Add(_sheet);
    }

    private void ApplySheetBackground()
    {
        if (_handle is not null) _handle.IsVisible = _presenter.Child is not Control hc || GetShowHandle(hc);
        // 声明了实色底的弹窗（登录页深色底、ActionMenu 自绘面板的 Transparent）用它自己的；其余用玻璃
        if (_presenter.Child is Control child && GetSheetBackground(child) is { } brush)
        {
            _sheet.Background = brush;
            _glass.Glass.IsVisible = false;
        }
        else
        {
            _sheet.Background = null;
            _glass.Glass.IsVisible = true;
        }
        if (IsVisible && !_closing && _scrim.Opacity > 0) _scrim.Opacity = ScrimTarget;
        ApplyPreferredHeight();
    }

    private void ApplyPreferredHeight()
    {
        if (_presenter.Child is not Control c) return;
        var pref = GetPreferredHeight(c);
        if (double.IsNaN(pref)) return;
        var handleH = _handle?.IsVisible == true ? 24 : 0;
        var avail = double.IsInfinity(_sheet.MaxHeight) || _sheet.MaxHeight <= 0 ? pref : _sheet.MaxHeight - handleH;
        c.Height = Math.Max(0, Math.Min(pref, avail));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SheetOffsetProperty) { _translate.Y = SheetOffset; return; }
        // 弹窗最高到距顶部 24dp（全高弹窗如「社区类型」）
        if (change.Property == BoundsProperty)
        {
            _sheet.MaxHeight = Math.Max(0, Bounds.Height - 24);
            ApplyPreferredHeight();
        }
        if (change.Property == SheetProperty)
        {
            if (change.NewValue is not null) Open(change.NewValue);
            else AnimateOut();
        }
    }

    private void Open(object content)
    {
        _closing = false;
        _presenter.Content = content;
        IsVisible = true;
        // 先瞬移到屏幕外，再用弹簧滑入
        Springy.Snap(Math.Max(Bounds.Height, 1000));
        Dispatcher.UIThread.Post(() =>
        {
            if (_closing) return;
            // 面板量好后从自身高度处起跳（比整屏高度短，弹簧时长更贴合面板大小）
            if (Motion.MotionPrefs.Reduced) { Springy.Snap(0); _scrim.Opacity = ScrimTarget; return; }   // 减少动态效果：直接出现
            if (_sheet.Bounds.Height > 0) Springy.Snap(Math.Min(SheetOffset, _sheet.Bounds.Height + 24));
            Springy.Config = OpenSpring;
            Springy.AnimateTo(0);
            Jelly.Appear(_sheet);            // blob-in：0.85 → 1.04 → 1 + 长宽比摆动（减少动态效果时无形变）
            _scrim.Opacity = ScrimTarget;
        }, DispatcherPriority.Render);
    }

    /// <summary>用户手势关闭：置空 Sheet，触发动画并同步回 ViewModel。</summary>
    public void RequestClose() => SetCurrentValue(SheetProperty, null);

    private void AnimateOut()
    {
        if (!IsVisible || _closing) return;
        _closing = true;
        _scrim.Opacity = 0;
        if (Motion.MotionPrefs.Reduced) { Springy.Snap(_sheet.Bounds.Height + 24); FinishClose(); return; }
        Springy.Config = CloseSpring;
        Springy.AnimateTo(_sheet.Bounds.Height + 24);
        if (!Springy.IsRunning) FinishClose();       // 未挂到可视树：弹簧直接跳到终点
        // 兜底：弹簧被打断（拖拽中途关闭等）也保证收起
        DispatcherTimer.RunOnce(() => { if (_closing && !Springy.IsRunning) FinishClose(); }, TimeSpan.FromMilliseconds(700));
    }

    private Spring Springy
    {
        get
        {
            if (_spring is null)
            {
                _spring = new Spring(this, SheetOffsetProperty, OpenSpring) { RestDelta = 0.4, RestVelocity = 4 };
                _spring.Settled += () => { if (_closing) FinishClose(); };
            }
            return _spring;
        }
    }

    private void FinishClose()
    {
        if (!_closing) return;
        IsVisible = false;
        _presenter.Content = null;
        _closing = false;
    }

    private void OnDragStart(object? sender, PointerPressedEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        Springy.Stop();
        _dragLastY = SheetOffset; _dragLastT = DateTime.UtcNow; _dragVel = 0;
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    private void OnDragMove(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start) return;
        var raw = e.GetPosition(this).Y - start.Y;
        var y = Math.Max(0, raw);
        Jelly.Stretch(_sheet, 0, Math.Abs(raw));   // 拖拽橡皮筋：越拉越「高瘦」，上拉同样拉伸
        var now = DateTime.UtcNow; var dt = (now - _dragLastT).TotalSeconds;
        if (dt > 0.004) { _dragVel = 0.6 * _dragVel + 0.4 * (y - _dragLastY) / dt; _dragLastY = y; _dragLastT = now; }
        Springy.Snap(y);
    }

    private double _dragLastY, _dragVel;
    private DateTime _dragLastT;

    private void OnDragEnd(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragStart is not { } start) return;
        var dy = e.GetPosition(this).Y - start.Y;
        e.Pointer.Capture(null);
        FinishDrag(dy);
    }

    private void FinishDrag(double dy)
    {
        if (_dragStart is null) return;
        _dragStart = null;
        Jelly.EndStretch(_sheet);
        // 下甩够快（> 900dp/s）也关闭；否则带着松手速度弹回
        if (dy > _sheet.Bounds.Height * 0.3 || _dragVel > 900) { Springy.Velocity = Math.Max(0, _dragVel); RequestClose(); }
        else { Springy.Config = OpenSpring; Springy.AnimateTo(0, _dragVel); }
    }
}
