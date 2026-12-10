using Avalonia.Controls;
using Duxiva.ViewModels.Inbox;

namespace Duxiva.Views.Inbox;

public partial class InboxView : UserControl
{
    public InboxView()
    {
        InitializeComponent();
        // 下拉刷新（触屏）：等 RefreshAsync 完成再收起指示器
        NotifyRefresh.RefreshRequested += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try { if (DataContext is InboxViewModel vm) await vm.RefreshAsync(); }
            finally { deferral.Complete(); }
        };
        // 滚到距底部 240px 内：加载下一页
        NotifyScroller.ScrollChanged += (_, _) =>
        {
            if (DataContext is not InboxViewModel vm || !vm.HasMore) return;
            if (NotifyScroller.Offset.Y + NotifyScroller.Viewport.Height >= NotifyScroller.Extent.Height - 240)
                _ = vm.LoadMoreAsync();
        };
    }
}
