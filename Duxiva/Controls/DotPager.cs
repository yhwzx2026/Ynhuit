using System;
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Duxiva.Controls;

/// <summary>
/// 轮播的点式分页器。
/// - 横向 <see cref="ItemsControl"/> 排列指示器；<see cref="SelectedIndex"/> 默认双向绑定（可直接绑 Carousel.SelectedIndex / MediaPager.Index），
///   点某个点会写回 SelectedIndex。
/// - 激活态：24×6 胶囊；非激活态：6×6 圆点（半透明白）；整条底下垫一层半透明黑色胶囊遮罩，浅色图上也看得清。
/// - 动画：每个点的 Width / Opacity 挂 Control.Transitions（DoubleTransition，220ms CubicEaseOut）。上一个胶囊收窄、下一个展开，
///   相邻点随宽度变化自然位移，看起来是胶囊滑过去；不用 Composition 动画。
/// - 页数 &gt; <see cref="MaxDots"/>（7）时自动降级为「1/N」数字；只有 1 页时整个隐藏。
/// </summary>
public partial class DotPager : Border
{
    public static readonly StyledProperty<int> CountProperty =
        AvaloniaProperty.Register<DotPager, int>(nameof(Count));

    public static readonly StyledProperty<int> SelectedIndexProperty =
        AvaloniaProperty.Register<DotPager, int>(nameof(SelectedIndex), defaultBindingMode: BindingMode.TwoWay,
            coerce: (o, v) => o is DotPager p ? Math.Clamp(v, 0, Math.Max(0, p.Count - 1)) : v);

    public int Count { get => GetValue(CountProperty); set => SetValue(CountProperty, value); }
    public int SelectedIndex { get => GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }

    public const int MaxDots = 7;
    public const double DotSize = 6, ActiveWidth = 24, Gap = 6;
    private const double InactiveOpacity = 0.5;
    private static readonly TimeSpan AnimDuration = TimeSpan.FromMilliseconds(220);

    private readonly ObservableCollection<Dot> _dots = new();
    private readonly ItemsControl _items;
    private readonly TextBlock _counter;

    public DotPager()
    {
        Background = new SolidColorBrush(Color.FromArgb(0x59, 0, 0, 0));
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(6, 5);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Bottom;

        _items = new ItemsControl
        {
            ItemsSource = _dots,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gap }),
            ItemTemplate = new FuncDataTemplate<Dot>((_, _) => BuildDot(), supportsRecycling: true),
        };
        _counter = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.Bold,
            Foreground = Brushes.White,
            Margin = new Thickness(4, -2, 4, -2),
            IsVisible = false,
        };
        Child = new Panel { Children = { _items, _counter } };
        IsVisible = false;
    }

    private Grid BuildDot()
    {
        var b = new Border
        {
            Height = DotSize,
            CornerRadius = new CornerRadius(DotSize / 2),
            Background = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Transitions = new Transitions
            {
                new DoubleTransition { Property = WidthProperty, Duration = AnimDuration, Easing = new CubicEaseOut() },
                new DoubleTransition { Property = OpacityProperty, Duration = AnimDuration, Easing = new CubicEaseOut() },
            },
        };
        // 触控热区（四件批量第一件）：点本身只有 6px 高、6~24px 宽，手指点不中。
        // 外面包一层与点同宽的 Grid，底层垫透明 Border 向外扩（横向各 6 = 点间距的一半，正好伸到
        // 相邻点的中点、不盖邻点的可见圆点；竖直各 11 → 命中 28 高），点按垫层即选点。
        // Grid 的 Width 跟着点的 Width 走（Sync 里同步），分页器总宽与原来一致，视觉不动。
        // 竖直方向垫层伸进图片区 11px：该条带原来点图片进查看器，改后点它选页——点区本就盖在图片上，
        // 只是条带上下各宽了 11px；左右滑动翻页不受影响（垫层只接 PointerPressed，不管拖动）。
        var hit = new Border
        {
            Background = Brushes.Transparent,
            Margin = new Thickness(-6, -11),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        var cell = new Grid
        {
            // 格子宽度与点同宽、同样过渡：激活点变宽时邻点跟着滑过去（原来是点自身宽度过渡带布局走）
            Transitions = new Transitions
            {
                new DoubleTransition { Property = WidthProperty, Duration = AnimDuration, Easing = new CubicEaseOut() },
            },
        };
        cell.Children.Add(hit);
        cell.Children.Add(b);
        // 点按：垫层和可见圆点都冒泡到 cell 上接住（只挂一处，避免两份处理）。
        cell.PointerPressed += (s, e) =>
        {
            if ((s as Control)?.DataContext is Dot d)
            {
                SetCurrentValue(SelectedIndexProperty, d.Index);
                e.Handled = true;
            }
        };
        // 不用反射绑定（Android 裁剪安全）：跟着数据项的属性变化直接写 Width / Opacity，Transitions 负责插值
        Dot? current = null;
        void Sync(object? _, System.ComponentModel.PropertyChangedEventArgs? __)
        {
            if (current is null) return;
            b.Width = current.Width;
            b.Opacity = current.Opacity;
            cell.Width = current.Width;
        }
        b.DataContextChanged += (_, _) =>
        {
            if (current is not null) current.PropertyChanged -= Sync;
            current = b.DataContext as Dot;
            if (current is null) return;
            current.PropertyChanged += Sync;
            // 新挂上的点先无动画就位（点与格子都停过渡）
            var t = b.Transitions; b.Transitions = null;
            var tc = cell.Transitions; cell.Transitions = null;
            Sync(null, null);
            b.Transitions = t;
            cell.Transitions = tc;
        };
        return cell;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CountProperty)
        {
            CoerceValue(SelectedIndexProperty);
            Rebuild();
        }
        else if (change.Property == SelectedIndexProperty) Refresh();
    }

    private void Rebuild()
    {
        var n = Math.Max(0, Count);
        IsVisible = n > 1;
        var useDots = n is > 1 and <= MaxDots;
        _items.IsVisible = useDots;
        _counter.IsVisible = n > MaxDots;
        if (!useDots) { _dots.Clear(); Refresh(); return; }
        while (_dots.Count > n) _dots.RemoveAt(_dots.Count - 1);
        while (_dots.Count < n) _dots.Add(new Dot(_dots.Count));
        Refresh();
    }

    private void Refresh()
    {
        var cur = SelectedIndex;
        foreach (var d in _dots)
        {
            var on = d.Index == cur;
            d.Width = on ? ActiveWidth : DotSize;
            d.Opacity = on ? 1 : InactiveOpacity;
        }
        if (Count > MaxDots) _counter.Text = $"{cur + 1}/{Count}";
    }

    private sealed partial class Dot(int index) : ObservableObject
    {
        public int Index { get; } = index;
        [ObservableProperty] public partial double Width { get; set; } = DotSize;
        [ObservableProperty] public partial double Opacity { get; set; } = InactiveOpacity;
    }
}
