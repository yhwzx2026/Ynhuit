using System;
using Avalonia.Controls;
using Ynhuit.ViewModels.Feed;
using Ynhuit.Views.Feed;

namespace Ynhuit.Controls;

/// <summary>
/// 信息流列表：帖子卡片本身就是容器，虚拟化回收时整张 PostCardView 复用，只换 DataContext。
///
/// 为什么不能靠 ItemTemplate/ViewLocator 回收：Avalonia 的 ItemsControl 回收容器时
/// ClearContainerForItemOverride 会清掉 ContentPresenter.Content → UpdateChild(null) 把子视图丢掉，
/// 下次复用容器时再 Build 一个新的 PostCardView。真机探针：每张卡进屏 card.create 20–100ms + 首次 measure 30–60ms，
/// 越刷越卡。这里让 PostCardView 直接当容器，跳过 ContentPresenter 这一层。
/// </summary>
public class FeedItemsControl : ItemsControl
{
    private static readonly object PostCardKey = typeof(PostCardView);

    protected override Type StyleKeyOverride => typeof(ItemsControl);

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        if (item is PostCardViewModel)
        {
            recycleKey = PostCardKey;
            return true;
        }
        return base.NeedsContainerOverride(item, index, out recycleKey);
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
        => ReferenceEquals(recycleKey, PostCardKey)
            ? new PostCardView()
            : base.CreateContainerForItemOverride(item, index, recycleKey);

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        if (container is PostCardView card)
        {
            // 只换数据；PostCardView 在 DataContextChanged 里重挂订阅、切子树、懒拉引用
            Ynhuit.Services.Perf.StallProbe.Count("rebind");
            using (Ynhuit.Services.Perf.StallProbe.Enter("card.prepare"))
                card.DataContext = item;
            // 预热后面两张卡的自绘 TextLayout（后台线程建，滑入时直接命中）
            var items = Items;
            if (items is not null)
            {
                for (var k = 1; k <= 2 && index + k < items.Count; k++)
                    if (items[index + k] is PostCardViewModel next) card.WarmFor(next);
            }
            return;
        }
        base.PrepareContainerForItemOverride(container, item, index);
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        // 卡片进回收池：保留子树和旧 DataContext（下次 Prepare 直接覆盖），不清空，避免一次多余的解绑/重建
        if (container is PostCardView) return;
        base.ClearContainerForItemOverride(container);
    }
}
