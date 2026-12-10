using Avalonia.Controls;
using Duxiva.ViewModels.Profile;

namespace Duxiva.Views.Profile;

public partial class ProfileView : UserControl
{
    public ProfileView()
    {
        InitializeComponent();
        // 滚到离底部 300px 内：当前 Tab（帖子 / 评论 / 已保存）自动加载下一页
        Scroller.ScrollChanged += (_, _) =>
        {
            // 内容不足一屏时也继续加载（LoadMoreAsync 自带 HasMore / IsLoading 防重入）
            if (DataContext is ProfileViewModel vm && Scroller.Extent.Height > 0
                && Scroller.Offset.Y + Scroller.Viewport.Height >= Scroller.Extent.Height - 300)
                _ = vm.LoadMoreCurrentAsync();
        };
    }
}
