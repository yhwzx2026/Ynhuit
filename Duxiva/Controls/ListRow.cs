using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Duxiva.Controls;

/// <summary>
/// 设置页 / 菜单中的通用列表行：左侧图标 + 标题，右侧可选的值文本、箭头或自定义内容（如开关）。
/// 继承 Button，因此可以直接绑定 Command。
/// </summary>
public class ListRow : Button
{
    public static readonly StyledProperty<Geometry?> IconProperty =
        AvaloniaProperty.Register<ListRow, Geometry?>(nameof(Icon));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<ListRow, string?>(nameof(Title));

    public static readonly StyledProperty<string?> SubtitleProperty =
        AvaloniaProperty.Register<ListRow, string?>(nameof(Subtitle));

    public static readonly StyledProperty<string?> ValueProperty =
        AvaloniaProperty.Register<ListRow, string?>(nameof(Value));

    public static readonly StyledProperty<bool> ShowChevronProperty =
        AvaloniaProperty.Register<ListRow, bool>(nameof(ShowChevron), true);

    public static readonly StyledProperty<object?> TrailingProperty =
        AvaloniaProperty.Register<ListRow, object?>(nameof(Trailing));

    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Subtitle { get => GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public string? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public bool ShowChevron { get => GetValue(ShowChevronProperty); set => SetValue(ShowChevronProperty, value); }
    public object? Trailing { get => GetValue(TrailingProperty); set => SetValue(TrailingProperty, value); }

    protected override Type StyleKeyOverride => typeof(ListRow);
}
