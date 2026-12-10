using Avalonia.Controls;
using Duxiva.Controls;
using Duxiva.Platform;

namespace Duxiva.Views.Feed;

public partial class HomeFeedView : UserControl
{
    private ScrollMemory? _scrollMemory;

    public HomeFeedView()
    {
        InitializeComponent();
        // 记住信息流位置：返回 / 切 Tab 后恢复到离开时的位置（View 每次导航重建，偏移只活在视觉树里）
        _scrollMemory = new ScrollMemory(FeedScroller, PostList, ViewModels.Feed.HomeFeedViewModel.ScrollKey,
            dc => (dc as ViewModels.Feed.PostCardViewModel)?.Id);
        ApplyChrome();
        FontScale.Changed += OnFontScaleChanged;
        Unloaded += (_, _) =>
        {
            FontScale.Changed -= OnFontScaleChanged;
            _scrollMemory?.Dispose(); _scrollMemory = null;
        };
    }

    /// <summary>顶栏定高 chrome 跟字号走：小字号变窄变矮（0.9 倍时 68→61、53→48），大字号变高；字本身已由 FontScale 缩放。</summary>
    private void ApplyChrome()
    {
        TopBarRow.Height = FontScale.Chrome(64);
        MenuButton.Width = MenuButton.Height = FontScale.Chrome(48);
        SearchCapsule.Height = FontScale.Chrome(48);
    }

    private void OnFontScaleChanged(object? sender, System.EventArgs e) => ApplyChrome();
}
