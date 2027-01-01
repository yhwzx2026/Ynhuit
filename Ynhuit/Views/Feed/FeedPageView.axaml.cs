using Avalonia.Controls;
using Ynhuit.Controls;
using Ynhuit.ViewModels.Feed;

namespace Ynhuit.Views.Feed;

public partial class FeedPageView : UserControl
{
    private ScrollMemory? _scrollMemory;

    public FeedPageView()
    {
        InitializeComponent();
        // 记住信息流位置：返回后恢复到离开时的位置（View 每次导航重建，偏移只活在视觉树里）
        // 滚到底自动加载下一页（2026-12-08：PullRefresh 阉割后，加载更多改由这里触发）
        FeedScroller.ScrollChanged += (_, _) =>
        {
            if (DataContext is FeedPageViewModel vm && FeedScroller.Extent.Height > 0
                && FeedScroller.Offset.Y + FeedScroller.Viewport.Height >= FeedScroller.Extent.Height - 400)
                _ = vm.LoadMoreCommand.ExecuteAsync(null);
        };
        DataContextChanged += (_, _) =>
        {
            _scrollMemory?.Dispose();
            _scrollMemory = null;
            if (DataContext is FeedPageViewModel vm)
                _scrollMemory = new ScrollMemory(FeedScroller, PostList, vm.ScrollKey,
                    dc => (dc as PostCardViewModel)?.Id);
        };
        Unloaded += (_, _) => { _scrollMemory?.Dispose(); _scrollMemory = null; };
    }
}
