using Avalonia.Controls;
using Duxiva.Controls;
using Duxiva.ViewModels.Feed;

namespace Duxiva.Views.Feed;

public partial class FeedPageView : UserControl
{
    private ScrollMemory? _scrollMemory;

    public FeedPageView()
    {
        InitializeComponent();
        // 记住信息流位置：返回后恢复到离开时的位置（View 每次导航重建，偏移只活在视觉树里）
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
