using System;
using Avalonia;
using Avalonia.Controls;
using Duxiva.ViewModels.Media;

namespace Duxiva.Views.Media;

/// <summary>全屏查看器：把 MediaPager 的下滑手势接到背景淡出 / 关闭；进入页面视频自动播放，离开暂停。</summary>
public partial class MediaViewerView : UserControl
{
    private MediaViewerViewModel? Vm => DataContext as MediaViewerViewModel;

    public MediaViewerView()
    {
        InitializeComponent();
        Pager.DismissProgress += (_, p) => { if (Vm is { } vm) vm.BackdropOpacity = 1 - 0.7 * p; };
        Pager.DismissRequested += (_, _) => Vm?.CloseCommand.Execute(null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Vm?.OnShown();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Vm?.OnHidden();
    }
}
