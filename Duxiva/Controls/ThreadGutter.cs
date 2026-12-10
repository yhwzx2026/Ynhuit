using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Duxiva.Controls;

/// <summary>
/// 评论树左侧缩进区：为每一层祖先画一条竖线（位于该层头像中心下方）。
/// 宽度 = 16 + Depth × Step；竖线 x = 32 + i × Step。
/// </summary>
public class ThreadGutter : Control
{
    public static readonly StyledProperty<int> DepthProperty =
        AvaloniaProperty.Register<ThreadGutter, int>(nameof(Depth));
    public static readonly StyledProperty<double> StepProperty =
        AvaloniaProperty.Register<ThreadGutter, double>(nameof(Step), 20);
    public static readonly StyledProperty<IBrush?> LineBrushProperty =
        AvaloniaProperty.Register<ThreadGutter, IBrush?>(nameof(LineBrush));

    public int Depth { get => GetValue(DepthProperty); set => SetValue(DepthProperty, value); }
    public double Step { get => GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public IBrush? LineBrush { get => GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }

    static ThreadGutter()
    {
        AffectsMeasure<ThreadGutter>(DepthProperty, StepProperty);
        AffectsRender<ThreadGutter>(DepthProperty, StepProperty, LineBrushProperty);
    }

    protected override Size MeasureOverride(Size availableSize) => new(16 + Depth * Step, 0);

    public override void Render(DrawingContext context)
    {
        if (Depth == 0 || LineBrush is null) return;
        var pen = new Pen(LineBrush, 1.2);
        for (var i = 0; i < Depth; i++)
        {
            var x = 32 + i * Step;
            context.DrawLine(pen, new Point(x, 0), new Point(x, Bounds.Height));
        }
    }
}
