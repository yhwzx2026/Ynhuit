using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Duxiva.Controls;

/// <summary>
/// 空状态页：加载完成但什么都没有时显示（图标 + 标题 + 副标题 + 刷新/重试入口）。
/// 图标不传就不显示；重试按钮只在 ShowRetry 且传了 RetryCommand 时显示。
/// </summary>
public partial class EmptyState : UserControl
{
    public static readonly StyledProperty<Geometry?> IconProperty =
        AvaloniaProperty.Register<EmptyState, Geometry?>(nameof(Icon));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Title));

    public static readonly StyledProperty<string?> SubtitleProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Subtitle));

    public static readonly StyledProperty<ICommand?> RetryCommandProperty =
        AvaloniaProperty.Register<EmptyState, ICommand?>(nameof(RetryCommand));

    public static readonly StyledProperty<bool> ShowRetryProperty =
        AvaloniaProperty.Register<EmptyState, bool>(nameof(ShowRetry), true);

    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Subtitle { get => GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public ICommand? RetryCommand { get => GetValue(RetryCommandProperty); set => SetValue(RetryCommandProperty, value); }
    public bool ShowRetry { get => GetValue(ShowRetryProperty); set => SetValue(ShowRetryProperty, value); }

    public EmptyState() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty && IconHost is not null) IconHost.IsVisible = Icon is not null;
        else if ((change.Property == RetryCommandProperty || change.Property == ShowRetryProperty) && RetryButton is not null)
            RetryButton.IsVisible = ShowRetry && RetryCommand is not null;
    }
}
