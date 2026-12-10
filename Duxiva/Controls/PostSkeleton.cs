using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Duxiva.Controls;

/// <summary>
/// 帖子卡片骨架屏：加载中按卡片形状占位（头像 + 标题 + 图片区 + 正文行 + 操作栏），呼吸式明暗脉冲。
/// 纯代码搭建：Rows 配行数（下拉刷新时只露 2 行），ShowHeader 配板块横幅占位；不参与点击、不进滚动记忆
/// （盖在 ScrollViewer 外面做整页加载态，滚动恢复仍按锚点走，不受骨架影响）。
/// </summary>
public sealed class PostSkeleton : UserControl
{
    public static readonly StyledProperty<int> RowsProperty =
        AvaloniaProperty.Register<PostSkeleton, int>(nameof(Rows), 3);

    public static readonly StyledProperty<bool> ShowHeaderProperty =
        AvaloniaProperty.Register<PostSkeleton, bool>(nameof(ShowHeader));

    public int Rows { get => GetValue(RowsProperty); set => SetValue(RowsProperty, value); }
    public bool ShowHeader { get => GetValue(ShowHeaderProperty); set => SetValue(ShowHeaderProperty, value); }

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly List<Control> _cards = new();
    private double _phase;
    private bool _built;
    private bool _attached;

    public PostSkeleton()
    {
        IsHitTestVisible = false;
        _timer.Tick += (_, _) => Pulse();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        if (!_built) { Build(); _built = true; }
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        _timer.Stop();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RowsProperty || change.Property == ShowHeaderProperty)
        {
            _built = false;
            if (_attached) { Build(); _built = true; }
        }
        else if (change.Property == IsVisibleProperty) UpdateTimer();
    }

    private void UpdateTimer()
    {
        var run = IsVisible && _attached;
        if (run && !_timer.IsEnabled) _timer.Start();
        else if (!run && _timer.IsEnabled) _timer.Stop();
    }

    /// <summary>呼吸脉冲：各卡依次明暗（正弦错相），像内容正在“长出来”。</summary>
    private void Pulse()
    {
        _phase += 0.09;
        for (var i = 0; i < _cards.Count; i++)
            _cards[i].Opacity = 0.55 + 0.45 * (0.5 + 0.5 * Math.Sin(_phase - i * 0.9));
    }

    private void Build()
    {
        _cards.Clear();
        var root = new StackPanel();
        if (ShowHeader)
        {
            root.Children.Add(Bar(null, 190, 0));   // 横幅占位（顶到状态栏下，和真横幅一样从顶端开始）
            var head = new DockPanel { Margin = new Thickness(16, 12, 16, 0) };
            var avatar = Bar(56, 56, 28);
            avatar.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(avatar, Dock.Left);
            head.Children.Add(avatar);
            var names = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(Bar(160, 18, 7));
            names.Children.Add(Bar(220, 14, 7));
            head.Children.Add(names);
            root.Children.Add(head);
            var desc = Bar(null, 14, 7);
            desc.Margin = new Thickness(16, 14, 16, 0);
            root.Children.Add(desc);
        }
        var rows = Math.Clamp(Rows, 1, 5);
        for (var i = 0; i < rows; i++)
        {
            var card = BuildCard(withMedia: i % 2 == 0);
            _cards.Add(card);
            root.Children.Add(card);
        }
        Content = root;
        Pulse();   // 初始透明度就错开，别全亮
    }

    /// <summary>一张骨架卡片，对齐 PostCardView 的非紧凑布局：头部 28 头像 + 标题两行 + 图片区（隔一张有）+ 正文两行 + 操作栏三枚胶囊。</summary>
    private StackPanel BuildCard(bool withMedia)
    {
        var card = new StackPanel { Margin = new Thickness(16, 12, 16, 0), Spacing = 10 };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(Bar(28, 28, 14));
        var name = Bar(150, 14, 7);
        name.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(name);
        card.Children.Add(header);

        var title = new StackPanel { Spacing = 8 };
        title.Children.Add(Bar(null, 20, 7));
        title.Children.Add(Bar(230, 20, 7));
        card.Children.Add(title);

        if (withMedia)
            card.Children.Add(Bar(null, 200, 16));   // 图片区（和轮播同款圆角 16、高 200 占位）

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Bar(null, 14, 7));
        body.Children.Add(Bar(280, 14, 7));
        card.Children.Add(body);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(Bar(76, 32, 16));
        actions.Children.Add(Bar(64, 32, 16));
        actions.Children.Add(Bar(44, 32, 16));
        card.Children.Add(actions);

        var divider = new Border { Height = 1, Margin = new Thickness(-16, 2, -16, 0) };
        divider.Bind(Border.BackgroundProperty, divider.GetResourceObservable("Dx.Brush.Divider"));
        card.Children.Add(divider);
        return card;
    }

    /// <summary>一根占位条：主题自适应的填充灰（Dx.Brush.Fill，深色 #283336 / 浅色 #EAEDEF）。width 为空 = 横向拉满。</summary>
    private static Border Bar(double? width, double height, double radius)
    {
        var b = new Border { Height = height, CornerRadius = new CornerRadius(radius) };
        if (width.HasValue) b.Width = width.Value;
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable("Dx.Brush.Fill"));
        return b;
    }
}
