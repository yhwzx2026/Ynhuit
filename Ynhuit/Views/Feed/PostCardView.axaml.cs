using Avalonia;
using Avalonia.Controls;
using Ynhuit.ViewModels.Feed;

namespace Ynhuit.Views.Feed;

public partial class PostCardView : UserControl
{
    private bool _attached;

    public PostCardView()
    {
        InitializeComponent();
        // 引用微卡懒拉取：卡片真正挂到视觉树（虚拟化实现到视口附近）才按 id 拉原帖摘要，
        // 不为整页信息流预拉；回收重绑时 EnsureQuotedLoaded 内部去重、防串卡。
        DataContextChanged += (_, _) =>
        {
            if (_attached) (DataContext as PostCardViewModel)?.EnsureQuotedLoaded();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        (DataContext as PostCardViewModel)?.EnsureQuotedLoaded();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        base.OnDetachedFromVisualTree(e);
    }
}
