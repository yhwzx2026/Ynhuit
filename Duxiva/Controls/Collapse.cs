using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;

namespace Duxiva.Controls;

/// <summary>
/// 可折叠区域（设置页「更多选项」）。不对 Height 做过渡（Auto = NaN 无法插值），
/// 而是对 0..1 的 <see cref="Progress"/> 做过渡：期望高度 = 子元素高度 × Progress，超出部分裁掉，并同步淡入淡出。
/// 首次挂到视觉树时直接取终值（不播动画），之后切换 IsExpanded 才有展开 / 收起动画。
/// </summary>
public class Collapse : Decorator
{
    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<Collapse, bool>(nameof(IsExpanded));

    public static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<Collapse, double>(nameof(Progress));

    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    public static TimeSpan Duration { get; set; } = TimeSpan.FromMilliseconds(260);

    static Collapse()
    {
        AffectsMeasure<Collapse>(ProgressProperty);
        ClipToBoundsProperty.OverrideDefaultValue<Collapse>(true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsExpandedProperty) Progress = IsExpanded ? 1 : 0;
        else if (change.Property == ProgressProperty || change.Property == ChildProperty)
        {
            if (Child is { } c)
            {
                c.Opacity = Math.Clamp(Progress, 0, 1);
                c.IsHitTestVisible = Progress > 0.5;
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Transitions = null;
        Progress = IsExpanded ? 1 : 0;
        base.OnAttachedToVisualTree(e);
        Transitions = new Transitions
        {
            new DoubleTransition { Property = ProgressProperty, Duration = Duration, Easing = new CubicEaseOut() },
        };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Transitions = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is null) return default;
        Child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var d = Child.DesiredSize;
        return new Size(d.Width, d.Height * Math.Clamp(Progress, 0, 1));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // 子元素始终按完整高度排在顶部，外层只露出 Progress 比例
        Child?.Arrange(new Rect(0, 0, finalSize.Width, Child.DesiredSize.Height));
        return finalSize;
    }
}
