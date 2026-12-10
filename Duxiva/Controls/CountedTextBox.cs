using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;

namespace Duxiva.Controls;

/// <summary>
/// 带标签、必填星号、前缀、字数余量的输入框（社区理念 / 社区名称 / 显示名称 …）。
/// 获得焦点时显示橙色描边。多行模式下余量显示在框内右下角，单行模式显示在下方提示行右侧。
/// </summary>
public class CountedTextBox : TemplatedControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<CountedTextBox, string?>(nameof(Text), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<CountedTextBox, string?>(nameof(Label));
    public static readonly StyledProperty<bool> IsRequiredProperty =
        AvaloniaProperty.Register<CountedTextBox, bool>(nameof(IsRequired));
    public static readonly StyledProperty<string?> PrefixProperty =
        AvaloniaProperty.Register<CountedTextBox, string?>(nameof(Prefix));
    public static readonly StyledProperty<string?> HelperProperty =
        AvaloniaProperty.Register<CountedTextBox, string?>(nameof(Helper));
    public static readonly StyledProperty<int> MaxLengthProperty =
        AvaloniaProperty.Register<CountedTextBox, int>(nameof(MaxLength), 100);
    public static readonly StyledProperty<bool> AcceptsReturnProperty =
        AvaloniaProperty.Register<CountedTextBox, bool>(nameof(AcceptsReturn));
    public static readonly StyledProperty<double> InputMinHeightProperty =
        AvaloniaProperty.Register<CountedTextBox, double>(nameof(InputMinHeight));
    public static readonly DirectProperty<CountedTextBox, int> RemainingProperty =
        AvaloniaProperty.RegisterDirect<CountedTextBox, int>(nameof(Remaining), o => o.Remaining);

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public bool IsRequired { get => GetValue(IsRequiredProperty); set => SetValue(IsRequiredProperty, value); }
    public string? Prefix { get => GetValue(PrefixProperty); set => SetValue(PrefixProperty, value); }
    public string? Helper { get => GetValue(HelperProperty); set => SetValue(HelperProperty, value); }
    public int MaxLength { get => GetValue(MaxLengthProperty); set => SetValue(MaxLengthProperty, value); }
    public bool AcceptsReturn { get => GetValue(AcceptsReturnProperty); set => SetValue(AcceptsReturnProperty, value); }
    public double InputMinHeight { get => GetValue(InputMinHeightProperty); set => SetValue(InputMinHeightProperty, value); }

    private int _remaining = 100;
    public int Remaining { get => _remaining; private set => SetAndRaise(RemainingProperty, ref _remaining, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == MaxLengthProperty)
            Remaining = Math.Max(0, MaxLength - (Text?.Length ?? 0));
        if (change.Property == AcceptsReturnProperty)
            PseudoClasses.Set(":multiline", AcceptsReturn);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        PseudoClasses.Set(":multiline", AcceptsReturn);
        Remaining = Math.Max(0, MaxLength - (Text?.Length ?? 0));
    }
}
