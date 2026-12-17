using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Ynhuit.Views.Shell;

public partial class TitleBar : UserControl
{
    /// <summary>桌面标题条总开关（默认开）。snap 每场景开头会关掉，只在 titlebar 场景打开；
    /// MainView 只在经典桌面 lifetime 下才真正显示（Android / iOS 不显示）。</summary>
    public static bool ShowTitleBar { get; set; } = true;

    private Window? _window;

    public TitleBar() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is null) return;
        _window.PropertyChanged += OnWindowPropertyChanged;
        SyncMaxIcon();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.PropertyChanged -= OnWindowPropertyChanged;
        _window = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty) SyncMaxIcon();
    }

    private void SyncMaxIcon()
    {
        var maximized = _window?.WindowState == WindowState.Maximized;
        MaxIcon.IsVisible = !maximized;
        RestoreIcon.IsVisible = maximized;
    }

    private void OnMinimize(object? sender, RoutedEventArgs e)
    {
        if (_window is not null) _window.WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestore(object? sender, RoutedEventArgs e)
    {
        if (_window is null) return;
        _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => _window?.Close();
}
