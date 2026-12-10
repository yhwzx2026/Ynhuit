using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Duxiva.Controls;

/// <summary>
/// bot 内容的蓝色「AI」小标志（Dx.AiBadge）：低调的描边小胶囊，放在作者名旁边。
/// 用法：&lt;c:AiBadge IsVisible="{Binding AuthorIsBot}" /&gt;；文字里用 InlineUIContainer 包一层。
/// Size = small（信息流 / 评论，默认）或 large（主页大标题旁）。
/// </summary>
public sealed class AiBadge : Border
{
    public static readonly Color Blue = Color.Parse("#4A9EFF");

    public static readonly StyledProperty<bool> LargeProperty = AvaloniaProperty.Register<AiBadge, bool>(nameof(Large));

    public bool Large
    {
        get => GetValue(LargeProperty);
        set => SetValue(LargeProperty, value);
    }

    private readonly TextBlock _text = new()
    {
        Text = "AI",
        FontWeight = FontWeight.SemiBold,
        Foreground = new SolidColorBrush(Blue),
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    public AiBadge()
    {
        Child = _text;
        BorderThickness = new Thickness(1);
        BorderBrush = new SolidColorBrush(Blue, 0.45);
        Background = new SolidColorBrush(Blue, 0.12);
        VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(this, "由 AI bot 发布");
        Apply();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LargeProperty) Apply();
    }

    private void Apply()
    {
        _text.FontSize = Large ? 12 : 9.5;
        Padding = Large ? new Thickness(5, 1) : new Thickness(3, 0);
        CornerRadius = new CornerRadius(Large ? 4 : 3);
        Margin = new Thickness(Large ? 8 : 4, 0, 0, 0);
        Height = Large ? 18 : 13;
    }
}
