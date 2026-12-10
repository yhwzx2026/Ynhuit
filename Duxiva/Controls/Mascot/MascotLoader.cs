using Avalonia;
using Avalonia.Controls;
using Duxiva.Branding;

namespace Duxiva.Controls;

/// <summary>
/// 吉祥物占位：挂到界面上时向 <see cref="Brand.MascotFactory"/> 要一个控件来显示。
/// 页面里只写 &lt;c:MascotLoader Mood="Loading" /&gt;，以后换看板娘不用改页面。
/// </summary>
public class MascotLoader : ContentControl
{
    public static readonly StyledProperty<MascotMood> MoodProperty =
        AvaloniaProperty.Register<MascotLoader, MascotMood>(nameof(Mood));

    public MascotMood Mood
    {
        get => GetValue(MoodProperty);
        set => SetValue(MoodProperty, value);
    }

    public MascotLoader()
    {
        Width = 62;
        Height = 62;
        IsHitTestVisible = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Content ??= Brand.MascotFactory(Mood);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MoodProperty && Content is not null) Content = Brand.MascotFactory(Mood);
    }
}
