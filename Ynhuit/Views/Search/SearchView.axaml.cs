using System.Collections.Specialized;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Ynhuit.ViewModels.Search;

namespace Ynhuit.Views.Search;

public partial class SearchView : UserControl
{
    private CancellationTokenSource? _focusCts;
    private SearchViewModel? _vm;
    private NotifyCollectionChangedEventHandler? _suggestionsHandler;

    public SearchView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // 异步联想回填时打开下拉：AutoCompleteBox 只在打字那一刻按当时的 ItemsSource
        // 决定开不开，服务端联想是异步回来的，回来时它不会自己再开。
        _vm = DataContext as SearchViewModel;
        if (_vm is not null)
        {
            _suggestionsHandler = (_, _) => Dispatcher.UIThread.Post(UpdateDropDown, DispatcherPriority.Background);
            _vm.Suggestions.CollectionChanged += _suggestionsHandler;
        }
        // 延迟聚焦：进场转场 150ms 播完后再聚焦（200ms）。原来挂上就立即 Focus，
        // 与导航同一帧弹软键盘，安卓上窗口 resize + 重布局抢帧，是点开搜索页卡顿的主因之一。
        // MorphEntry 时不由这里聚焦：SearchMorph 播完（450ms）后才聚焦，避免键盘在变形中途弹起抢帧。
        _focusCts?.Cancel();
        var cts = _focusCts = new CancellationTokenSource();
        if (_vm is { MorphEntry: true })
        {
            // 变形由 SearchMorph 在 Pushed 之后（Loaded 优先级）才开始：这中间至少有一帧真实卡片带着文字
            // 出现在最终位置，看起来像闪一下。挂上就先藏起卡片和内容，SearchMorph 开播时接管、播完恢复；
            // 万一没播（入口量不到 rect 等），600ms 后兜底显示，不会一直空白。
            SearchCard.Opacity = 0;
            ContentScroll.Opacity = 0;
            DispatcherTimer.RunOnce(() =>
            {
                if (cts.IsCancellationRequested || Ynhuit.Controls.SearchMorph.CurrentGhost is not null) return;
                SearchCard.Opacity = 1;
                ContentScroll.Opacity = 1;
            }, System.TimeSpan.FromMilliseconds(Ynhuit.Controls.SearchMorph.DurationMs + 150));
            return;
        }
        _ = FocusAfterTransitionAsync(cts.Token);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _focusCts?.Cancel();
        if (_vm is not null && _suggestionsHandler is not null)
            _vm.Suggestions.CollectionChanged -= _suggestionsHandler;
        _vm = null;
        _suggestionsHandler = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateDropDown()
    {
        if (_vm is null) return;
        // 有结果且输入框仍有焦点才开；清空查询时 Suggestions.Clear 会把下拉关掉
        Input.IsDropDownOpen = _vm.Suggestions.Count > 0 && Input.IsKeyboardFocusWithin;
    }

    private async Task FocusAfterTransitionAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(200, token);
            if (!token.IsCancellationRequested && VisualRoot is not null)
                Dispatcher.UIThread.Post(() => { if (VisualRoot is not null) Input.Focus(); }, DispatcherPriority.Input);
        }
        catch (TaskCanceledException) { }
    }
}
