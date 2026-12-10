using Avalonia.Controls;
using Duxiva.ViewModels.Search;

namespace Duxiva.Views.Search;

public partial class SearchResultsView : UserControl
{
    public SearchResultsView()
    {
        InitializeComponent();
        // 滚到离底部 300px 内：自动加载下一页
        Scroller.ScrollChanged += (_, _) =>
        {
            if (DataContext is SearchResultsViewModel vm && vm.HasMore
                && Scroller.Offset.Y + Scroller.Viewport.Height >= Scroller.Extent.Height - 300)
                _ = vm.LoadMoreAsync();
        };
    }
}
