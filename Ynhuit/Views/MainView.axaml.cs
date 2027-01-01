using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using System.ComponentModel;
using Ynhuit.Controls;
using Ynhuit.ViewModels;

namespace Ynhuit.Views;

public partial class MainView : UserControl
{
    private TopLevel? _topLevel;
    private INotifyPropertyChanged? _page;
    private readonly SearchMorph _searchMorph = new();

    public MainView()
    {
        InitializeComponent();
        // 安全区由下面的 ApplySafeArea 手动处理（全出血页面需要区别对待），关闭 TopLevel 的自动内边距，避免重复让出
        TopLevel.SetAutoSafeAreaPadding(this, false);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                // NavigationPage 接管外层导航：VM 栈由 NavigationService 适配层镜像到 Page 栈
                vm.Nav.AttachHost(PageHost);
                // 搜索 morph：ghost 挂在 Root（跨导航存活），监听 Nav.Current 变化记 rect
                _searchMorph.Attach(vm.Nav, Root, PageHost);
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

    /// <summary>桌面标题条：总开关开着、且不是移动端 lifetime 时显示。
    /// 经典桌面 lifetime 下显示；Android（Activity）/ iOS（SingleView）不显示；
    /// lifetime 为 null（snap 无头 / 设计器）时按桌面算，靠总开关控制。</summary>
    public void ApplyTitleBarVisibility()
    {
        var lifetime = Avalonia.Application.Current?.ApplicationLifetime;
        TitleBar.IsVisible = Views.Shell.TitleBar.ShowTitleBar
            && lifetime is not Avalonia.Controls.ApplicationLifetimes.IActivityApplicationLifetime
            && lifetime is not Avalonia.Controls.ApplicationLifetimes.ISingleViewApplicationLifetime;
        ApplySafeArea();   // 标题条显隐变了，页面顶边也变了，顶栏守卫用的 PageTop 跟着刷新
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        Ynhuit.Services.Perf.StallProbe.Current.Attach(_topLevel);
        if (_topLevel is null) return;
        Ynhuit.Controls.FrameClock.Attach(_topLevel);   // 动画统一按渲染帧推进
        TopLevel.SetAutoSafeAreaPadding(_topLevel, false);
        ApplyTitleBarVisibility();

        // 用户协议 / 隐私政策等外部链接；剪贴板；轻提示
        if (DataContext is MainViewModel mvm)
        {
            mvm.App.UriLauncher = async u => await _topLevel.Launcher.LaunchUriAsync(u);
            mvm.App.ClipboardWriter = async t => { if (_topLevel.Clipboard is { } cb) await cb.SetTextAsync(t); };
            mvm.App.MediaPicker = new StorageMediaPicker(_topLevel);
            mvm.App.FileSaver = async (name, content) =>
            {
                var file = await _topLevel.StorageProvider.SaveFilePickerAsync(
                    new Avalonia.Platform.Storage.FilePickerSaveOptions
                    {
                        SuggestedFileName = name,
                        FileTypeChoices = new[]
                        {
                            new Avalonia.Platform.Storage.FilePickerFileType("Log")
                            { Patterns = new[] { "*.log", "*.txt" } },
                        },
                    });
                if (file is null) return false;
                await using var stream = await file.OpenWriteAsync();
                await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(content));
                return true;
            };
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
        }
        ApplySafeArea();
        ApplySystemBar();

        // 顶栏守卫上报页面整体下沉（栏自己修不了）→ 重算安全区；
        // InitialTop 变了（MainActivity 在 OnResume 里重读状态栏高度）→ 也重算一次。
        Controls.Glass.GlassTopBar.PageSinkDetected -= OnPageSink;
        Controls.Glass.GlassTopBar.PageSinkDetected += OnPageSink;
        SafeArea.InitialTopChanged -= OnInitialTopChanged;
        SafeArea.InitialTopChanged += OnInitialTopChanged;

        // 软键盘弹出：页面和弹窗都抬到键盘上方（评论编辑器、创建社区输入框）
        if (_topLevel.InputPane is { } pane)
            pane.StateChanged += (_, _) => ApplySafeArea();
    }

    private void OnFontScaleChanged(object? sender, System.EventArgs e)
    {
        // 字号变了就重建栈里每一页的视图（原来是 PageHost.ContentTemplate = new ViewLocator()）
        if (DataContext is MainViewModel vm) vm.Nav.RebuildAllPages();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Platform.FontScale.Changed -= OnFontScaleChanged;
        Controls.Glass.GlassTopBar.PageSinkDetected -= OnPageSink;
        SafeArea.InitialTopChanged -= OnInitialTopChanged;
        if (_topLevel is not null) _topLevel.BackRequested -= OnBackRequested;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPageSink(Controls.Glass.GlassTopBar bar) => ApplySafeArea();

    private void OnInitialTopChanged() => ApplySafeArea();

    private bool _hasRealTop;

    private void ApplySafeArea()
    {
        // InsetsManager 为空时（无头 / 尚未就绪）也跑：用 InitialTop（MainActivity 同步读的
        // 状态栏高度或磁盘缓存）兜底，PageHost 边距与顶栏守卫用的 PageTop 照常发布；
        // 真实 insets 到达后 SafeAreaChanged 再按真实值重算。
        var top = SafeArea.InitialTop;
        var bottom = 0.0;
        var left = 0.0;
        var right = 0.0;
        if (_topLevel?.InsetsManager is { } insets)
        {
            var p = insets.SafeAreaPadding;
            var keyboard = _topLevel.InputPane?.OccludedRect.Height ?? 0;
            bottom = System.Math.Max(p.Bottom, keyboard);
            left = p.Left;
            right = p.Right;
            // 冷启动首帧：SafeAreaPadding.Top 常为 0、真实值随后才到，顶栏会先贴顶再下沉。
            // 在第一个真实值到达前，先按已知的状态栏高度（安卓同步读 / 上次缓存）让出；
            // 真实值到达后与之相同，不再跳变；之后只用真实值（横屏等状态栏消失时不误用初值）。
            // 但真实值也可能是脏的：冷启动瞬态 insets 曾报出比状态栏大得多的值（2026-12-08
            // 用户真机整页低约 73dp，约等于状态栏 + 导航栏），一旦采信并记盘，之后每次冷启动
            // 都沉、直到某次导航才回。权威值 SystemStatusBarHeight（MainActivity 实测 dimen）
            // 在时，p.Top 与它差超过 16dp 就不采信、不记盘、不置 _hasRealTop——顶栏守卫拿
            // PageTop（同一个 top 算出来的）对比，量不到这种误差，只能在这里挡住。
            var sysBar = SafeArea.SystemStatusBarHeight;
            if (p.Top > 0 && (sysBar is null || System.Math.Abs(p.Top - sysBar.Value) <= 16))
            {
                _hasRealTop = true;
                SafeArea.RememberTop(p.Top);
            }
            top = _hasRealTop ? p.Top : (sysBar ?? SafeArea.InitialTop);
        }
        // 兜底：top 再大也不可能是状态栏（脏缓存 / 脏 insets），钳到权威值。
        // 放在 if 外面：InsetsManager 为空（无头 / 尚未就绪）时 top 走 InitialTop 缓存，也要钳。
        if (SafeArea.SystemStatusBarHeight is { } sysBar2 && top > sysBar2 + 16) top = sysBar2;
        // 全出血页面：不让出状态栏，改由页面内的 SafeArea 附加属性避让
        var fullBleed = IsFullBleed;
        PageHost.Margin = new Thickness(left, fullBleed ? 0 : top, right, bottom);
        SafeArea.SetTopInset(PageHost, fullBleed ? top : 0);
        // 顶栏守卫用的页面顶边（窗口坐标）：桌面标题条 + PageHost 上边距。
        // 顶栏自己的设计位置 = PageTop + 设计 Margin.Top；页面整体沉了时守卫靠它发现。
        Controls.Glass.GlassTopBar.SetPageTop(PageHost, (TitleBar.IsVisible ? TitleBar.Height : 0) + (fullBleed ? 0 : top));
        // 弹窗只让出底部导航栏 / 键盘 / 横屏刘海，遮罩仍覆盖状态栏
        SheetHost.Margin = new Thickness(left, 0, right, bottom);
        ToastHost.Margin = new Thickness(24, 0, 24, 96 + bottom);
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
