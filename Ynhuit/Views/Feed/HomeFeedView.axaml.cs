using Avalonia.Controls;
using Ynhuit.Controls;
using Ynhuit.Platform;

namespace Ynhuit.Views.Feed;

public partial class HomeFeedView : UserControl
{
    private ScrollMemory? _scrollMemory;

    public HomeFeedView()
    {
        InitializeComponent();
        // 记住信息流位置：返回 / 切 Tab 后恢复到离开时的位置（View 每次导航重建，偏移只活在视觉树里）
        _scrollMemory = new ScrollMemory(FeedScroller, PostList, ViewModels.Feed.HomeFeedViewModel.ScrollKey,
            dc => (dc as ViewModels.Feed.PostCardViewModel)?.Id);
        // 接近尾部才物化已缓冲的下一页（预载数据在后台缓冲里，不提前塞列表堵 UI）。
        FeedScroller.ScrollChanged += (_, _) =>
        {
            if (DataContext is not ViewModels.Feed.HomeFeedViewModel vm) return;
            var extent = FeedScroller.Extent.Height;
            if (extent <= 0) return;
            var remaining = extent - (FeedScroller.Offset.Y + FeedScroller.Viewport.Height);
            if (remaining <= System.Math.Max(2400, FeedScroller.Viewport.Height * 4))
                _ = vm.LoadMoreCommand.ExecuteAsync(null);
        };
        ApplyChrome();
        FontScale.Changed += OnFontScaleChanged;
        Unloaded += (_, _) =>
        {
            FontScale.Changed -= OnFontScaleChanged;
            _scrollMemory?.Dispose(); _scrollMemory = null;
        };
    }

    /// <summary>顶栏行高跟字号走；菜单圆钮直径与搜索胶囊高 = Chrome(48)（缩窄后）
    /// （TopBarChrome 附加属性统一写，2026-12-15），行高留上下各 4。</summary>
    private void ApplyChrome()
    {
        TopBarRow.Height = FontScale.Chrome(56);
    }

    private void OnFontScaleChanged(object? sender, System.EventArgs e) => ApplyChrome();
}
