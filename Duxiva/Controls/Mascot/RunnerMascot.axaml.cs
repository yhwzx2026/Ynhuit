using System;
using Avalonia;
using Avalonia.Controls;

namespace Duxiva.Controls;

/// <summary>
/// 整页加载动画「奔跑的小机器人」。XAML 动画只推进 <see cref="Progress"/>（0→1 循环），
/// 这里把进度换算成手脚摆角和身体起伏；截图工具可以去掉 anim 类后直接设 Progress 取帧。
/// </summary>
public partial class RunnerMascot : UserControl
{
    public static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<RunnerMascot, double>(nameof(Progress));

    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    private const double LegSwing = 48, ArmSwing = 55;

    public RunnerMascot()
    {
        InitializeComponent();
        Apply(0);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ProgressProperty) Apply(Progress);
    }

    private static Avalonia.Media.RotateTransform R(Border b) => (Avalonia.Media.RotateTransform)b.RenderTransform!;

    private void Apply(double t)
    {
        var bob = (Avalonia.Media.TranslateTransform)((Avalonia.Media.TransformGroup)Runner.RenderTransform!).Children[1];
        var w = Math.Sin(t * Math.PI * 2);
        R(FrontLeg).Angle = LegSwing * w + 4;
        R(BackLeg).Angle = -LegSwing * w + 4;
        // 手臂和同侧腿反相
        R(FrontArm).Angle = -ArmSwing * w - 10;
        R(BackArm).Angle = ArmSwing * w - 10;
        // 每步落地时最低，腾空时最高
        bob.Y = -1.2 + 1.4 * Math.Abs(Math.Cos(t * Math.PI * 2));
    }
}
