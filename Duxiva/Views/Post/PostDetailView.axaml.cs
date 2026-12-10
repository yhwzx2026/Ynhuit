using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Duxiva.Controls;
using Duxiva.Platform;
using Duxiva.ViewModels.Post;

namespace Duxiva.Views.Post;

public partial class PostDetailView : UserControl
{
    private ScrollMemory? _scrollMemory;

    public PostDetailView()
    {
        InitializeComponent();
        Scroller.ScrollChanged += (_, _) =>
        {
            // 滚过帖子头部后，顶栏显示社区名
            if (DataContext is PostDetailViewModel vm)
                vm.ShowTitleInBar = Scroller.Offset.Y > 140;
        };
        NextCommentButton.Click += OnNextComment;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not PostDetailViewModel vm) return;
            // 记住评论位置：离开（进链接 / 用户主页 / 图片查看器）再回来恢复到离开时的评论处（和信息流同一套机制）；
            // 正在搜评论、或通知深链要跳到指定评论时不记不恢复，深链优先
            _scrollMemory?.Dispose();
            _scrollMemory = new ScrollMemory(Scroller, CommentList, vm.ScrollKey,
                dc => (dc as CommentViewModel)?.Id,
                () => vm.IsSearching || vm.TargetCommentId is not null);
            vm.ScrollToCommentRequested += (_, c) => Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToComment(c),
                Avalonia.Threading.DispatcherPriority.Loaded);
            if (vm.Highlighted is { } h0)   // 评论在视图创建前已加载完（Mock 同步返回）
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToComment(h0), Avalonia.Threading.DispatcherPriority.Loaded);
            vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PostDetailViewModel.IsSearching) && vm.IsSearching)
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => SearchBox.Focus());
                };
        };
        Unloaded += (_, _) =>
        {
            FontScale.Changed -= OnFontScaleChanged;
            _scrollMemory?.Dispose(); _scrollMemory = null;
        };
        ApplyChrome();
        FontScale.Changed += OnFontScaleChanged;
    }

    /// <summary>顶栏 / 搜索行 / 底部「加入对话」跟字号走：小字号变窄变矮（0.9 倍时顶栏 56→50、搜索行 64→58、「加入对话」58→52），
    /// 大字号变高；搜索框本身 48 不缩（里面有个 48 高的清除按钮，框缩了按钮会戳出来）。</summary>
    private void ApplyChrome()
    {
        TopBar.MinHeight = FontScale.Chrome(56);
        SearchRow.Height = FontScale.Chrome(64);
        JoinButton.MinHeight = FontScale.Chrome(48);
        JoinButton.CornerRadius = new CornerRadius(FontScale.Chrome(24));
    }

    private void OnFontScaleChanged(object? sender, System.EventArgs e) => ApplyChrome();

    /// <summary>把通知目标评论滚到视口上方约 1/4 处（ItemsControl 不虚拟化，容器都已生成）。</summary>
    public void ScrollToComment(CommentViewModel target) => ScrollToComment(target, 4);

    private void ScrollToComment(CommentViewModel target, int retries)
    {
        var content = Scroller.Content as Visual;
        var box = CommentList.GetRealizedContainers().FirstOrDefault(c => c.DataContext == target);
        if (content is null || box is null || box.TranslatePoint(default, content) is not { } pt || box.Bounds.Height <= 0)
        {
            // 还没布局完：等下一次布局再试几次
            if (retries <= 0) return;
            void Once(object? s, System.EventArgs e) { LayoutUpdated -= Once; Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToComment(target, retries - 1)); }
            LayoutUpdated += Once;
            return;
        }
        var y = System.Math.Max(0, pt.Y - Scroller.Viewport.Height / 4);
        Scroller.Offset = new Vector(Scroller.Offset.X, System.Math.Min(y, System.Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height)));
    }

    /// <summary>右下角 ⌄：滚动到当前视口下方的下一条一级评论。</summary>
    private void OnNextComment(object? sender, RoutedEventArgs e)
    {
        var content = Scroller.Content as Visual;
        if (content is null) return;
        var current = Scroller.Offset.Y + 4;
        var next = CommentList.GetRealizedContainers()
            .Where(c => c.DataContext is CommentViewModel { IsTopLevel: true })
            .Select(c => c.TranslatePoint(default, content)?.Y ?? double.MaxValue)
            .Where(y => y > current)
            .DefaultIfEmpty(double.NaN)
            .Min();
        if (!double.IsNaN(next))
            Scroller.Offset = new Vector(Scroller.Offset.X, next);
    }
}
