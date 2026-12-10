using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using System.ComponentModel;
using Duxiva.Controls;
using Duxiva.ViewModels;

namespace Duxiva.Views;

public partial class MainView : UserControl
{
    private TopLevel? _topLevel;
    private INotifyPropertyChanged? _page;

    public MainView()
    {
        InitializeComponent();
        // 安全区由下面的 ApplySafeArea 手动处理（全出血页面需要区别对待），关闭 TopLevel 的自动内边距，避免重复让出
        TopLevel.SetAutoSafeAreaPadding(this, false);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.Nav.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(vm.Nav.Current)) ApplyPageTheme(vm.Nav.Current);
                };
                vm.App.Theme.Changed += (_, _) => ApplyPageTheme(vm.Nav.Current);
                ApplyPageTheme(vm.Nav.Current);
            }
        };
    }

    private bool IsFullBleed => _page is IFullBleedPage { IsFullBleed: true };

    private void TrackPage(object? page)
    {
        if (_page is not null) _page.PropertyChanged -= OnPageChanged;
        _page = page as INotifyPropertyChanged;
        if (_page is not null) _page.PropertyChanged += OnPageChanged;
        ApplySafeArea();
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IFullBleedPage.IsFullBleed))
        {
            ApplySafeArea();
            ApplySystemBar();
        }
    }

    private void ApplySystemBar()
    {
        if (_topLevel?.InsetsManager is not { } insets) return;
        var light = ThemeScope.RequestedThemeVariant == ThemeVariant.Light;
        // 状态栏底色与页面背景一致，Android 据此选择深/浅色图标
        insets.SystemBarColor = IsFullBleed ? Colors.Transparent
            : light ? Colors.White
            : ThemeScope.RequestedThemeVariant == Services.DxThemeVariants.Amoled ? Colors.Black
            : Color.Parse("#0C1214");
    }

    /// <summary>浅色页面（ILightPage）切换主题；同时让状态栏图标变深色。</summary>
    private void ApplyPageTheme(object? page)
    {
        // 编辑资料等 ILightPage 固定浅色；其余页面跟随全局主题（设置 → 深色模式）
        var variant = page is ILightPage ? ThemeVariant.Light
            : page is IDarkPage ? ThemeVariant.Dark
            : (DataContext as MainViewModel)?.App.Theme.Variant ?? ThemeVariant.Dark;
        ThemeScope.RequestedThemeVariant = variant;
        TrackPage(page);
        ApplySystemBar();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is null) return;
        TopLevel.SetAutoSafeAreaPadding(_topLevel, false);

        // 用户协议 / 隐私政策等外部链接；剪贴板；轻提示
        if (DataContext is MainViewModel mvm)
        {
            mvm.App.UriLauncher = async u => await _topLevel.Launcher.LaunchUriAsync(u);
            mvm.App.ClipboardWriter = async t => { if (_topLevel.Clipboard is { } cb) await cb.SetTextAsync(t); };
            mvm.App.MediaPicker = new StorageMediaPicker(_topLevel);
            mvm.App.ToastRequested -= OnToast;
            mvm.App.ToastRequested += OnToast;
            mvm.App.ToastActionRequested -= OnToastWithAction;
            mvm.App.ToastActionRequested += OnToastWithAction;
        }

        // Android 返回键 / 返回手势 → 页面栈后退
        _topLevel.BackRequested += OnBackRequested;
        // 设置 › 字体大小：系数变了就重建当前页面（FontScale 只在字号被设置时生效，已创建的控件要重建才会放大 / 缩小）
        Platform.FontScale.Changed -= OnFontScaleChanged;
        Platform.FontScale.Changed += OnFontScaleChanged;

        // 沉浸式：内容画到状态栏下面，再用安全区内边距把内容让出来
        if (_topLevel.InsetsManager is { } insets)
        {
            insets.DisplayEdgeToEdgePreference = true;
            insets.SafeAreaChanged += (_, _) => ApplySafeArea();
            ApplySafeArea();
        }
        ApplySystemBar();

        // 软键盘弹出：页面和弹窗都抬到键盘上方（评论编辑器、创建社区输入框）
        if (_topLevel.InputPane is { } pane)
            pane.StateChanged += (_, _) => ApplySafeArea();
    }

    private void OnFontScaleChanged(object? sender, System.EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => PageHost.ContentTemplate = new ViewLocator());   // 新实例 → ContentPresenter 重建页面视图

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Platform.FontScale.Changed -= OnFontScaleChanged;
        if (_topLevel is not null) _topLevel.BackRequested -= OnBackRequested;
        base.OnDetachedFromVisualTree(e);
    }

    private bool _hasRealTop;

    private void ApplySafeArea()
    {
        if (_topLevel?.InsetsManager is { } insets)
        {
            var p = insets.SafeAreaPadding;
            var keyboard = _topLevel.InputPane?.OccludedRect.Height ?? 0;
            var bottom = System.Math.Max(p.Bottom, keyboard);
            // 冷启动首帧：SafeAreaPadding.Top 常为 0、真实值随后才到，顶栏会先贴顶再下沉。
            // 在第一个真实值到达前，先按已知的状态栏高度（安卓同步读 / 上次缓存）让出；
            // 真实值到达后与之相同，不再跳变；之后只用真实值（横屏等状态栏消失时不误用初值）。
            if (p.Top > 0) { _hasRealTop = true; SafeArea.RememberTop(p.Top); }
            var top = _hasRealTop ? p.Top : SafeArea.InitialTop;
            // 全出血页面：不让出状态栏，改由页面内的 SafeArea 附加属性避让
            var fullBleed = IsFullBleed;
            PageHost.Margin = new Thickness(p.Left, fullBleed ? 0 : top, p.Right, bottom);
            SafeArea.SetTopInset(PageHost, fullBleed ? top : 0);
            // 弹窗只让出底部导航栏 / 键盘 / 横屏刘海，遮罩仍覆盖状态栏
            SheetHost.Margin = new Thickness(p.Left, 0, p.Right, bottom);
            ToastHost.Margin = new Thickness(24, 0, 24, 96 + bottom);
        }
    }

    private System.IDisposable? _toastTimer;

    private System.Action? _toastAction;

    private void OnToast(object? sender, string text) => ShowToast(text, null);

    private void OnToastWithAction(object? sender, Services.ToastAction t) => ShowToast(t.Text, t);

    private void ShowToast(string text, Services.ToastAction? action)
    {
        ToastText.Text = text;
        _toastAction = action?.Action;
        ToastAction.IsVisible = action is not null;
        ToastActionText.Text = action?.ActionText;
        ToastHost.IsHitTestVisible = action is not null;   // 普通提示不挡点击
        var wasShown = ToastHost.IsVisible && !_toastHiding;
        _toastHiding = false;
        ToastFade.Snap(1);
        ToastHost.IsVisible = true;
        Controls.Motion.Jelly.SetOriginX(ToastHost, 0.5); Controls.Motion.Jelly.SetOriginY(ToastHost, 1);
        if (!wasShown) Controls.Motion.Jelly.Appear(ToastHost, 0.7);   // 水滴弹入（减少动态效果时无形变）
        _toastTimer?.Dispose();
        _toastTimer = Avalonia.Threading.DispatcherTimer.RunOnce(HideToast, System.TimeSpan.FromSeconds(action is null ? 2 : 4));
    }

    private bool _toastHiding;
    private Controls.Motion.Spring? _toastFade;

    /// <summary>淡出弹簧（推进 ToastHost.Opacity，静止于 0 时收起）。</summary>
    private Controls.Motion.Spring ToastFade
    {
        get
        {
            if (_toastFade is null)
            {
                _toastFade = new Controls.Motion.Spring(ToastHost, Visual.OpacityProperty, new(700, 53)) { RestDelta = 0.01, RestVelocity = 0.1 };
                _toastFade.Settled += () => { if (_toastHiding) { ToastHost.IsVisible = false; _toastHiding = false; Controls.Motion.Jelly.Reset(ToastHost); } };
            }
            return _toastFade;
        }
    }

    private void HideToast()
    {
        _toastAction = null;
        ToastHost.IsHitTestVisible = false;
        if (!ToastHost.IsVisible) return;
        if (Controls.Motion.MotionPrefs.Reduced) { ToastHost.IsVisible = false; ToastFade.Snap(1); return; }
        _toastHiding = true;
        Controls.Motion.Jelly.Disappear(ToastHost, 0.82);   // 收缩
        ToastFade.AnimateTo(0);                              // + 淡出
        if (!ToastFade.IsRunning) { ToastHost.IsVisible = false; _toastHiding = false; }
    }

    private void OnToastAction(object? sender, RoutedEventArgs e)
    {
        var a = _toastAction;
        _toastTimer?.Dispose();
        HideToast();
        a?.Invoke();
    }

    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.HandleBack())
            e.Handled = true;
    }
}
