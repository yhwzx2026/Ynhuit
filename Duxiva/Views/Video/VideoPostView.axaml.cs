using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Duxiva.ViewModels.Post;
using Duxiva.ViewModels.Video;

namespace Duxiva.Views.Video;

/// <summary>
/// 视频页的布局计算放在这里：
/// - 视频画面固定 16:9（宽 = 页面宽）；
/// - 沉浸模式视频区域占满整页、画面垂直居中；对话模式视频区域收缩成画面高度，下方是对话面板。
/// - 进入页面开始播放，离开暂停。
/// </summary>
public partial class VideoPostView : UserControl
{
    private VideoPostViewModel? _vm;
    private Point? _dragStart;

    public VideoPostView()
    {
        InitializeComponent();
        Root.SizeChanged += (_, _) => Relayout();
        NextCommentButton.Click += OnNextComment;
        Handle.PointerPressed += (_, e) => _dragStart = e.GetPosition(this);
        Handle.PointerMoved += OnHandleMoved;
        Handle.PointerReleased += (_, _) => _dragStart = null;
        VideoTap.Tapped += (_, _) => _vm?.TogglePlayCommand.Execute(null);
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as VideoPostViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmChanged;
        Relayout();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm?.OnShown();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _vm?.OnHidden();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VideoPostViewModel.IsConversationOpen)) Relayout();
        if (e.PropertyName == nameof(VideoPostViewModel.IsBodyExpanded))
            BodyText.MaxLines = _vm!.IsBodyExpanded ? 0 : 3;
    }

    private void Relayout()
    {
        var w = Root.Bounds.Width;
        var h = Root.Bounds.Height;
        if (w <= 0 || h <= 0) return;
        var surface = w * 9 / 16;
        var open = _vm?.IsConversationOpen == true;

        VideoSurface.Height = surface;
        if (double.IsNaN(VideoHost.Height))
        {
            // 首次布局不做动画（从 NaN 过渡会出错）
            var t = VideoHost.Transitions;
            VideoHost.Transitions = null;
            VideoHost.Height = open ? surface : h;
            VideoHost.Transitions = t;
        }
        else VideoHost.Height = open ? surface : h;
        ImmersiveLayer.Opacity = open ? 0 : 1;
        ConversationLayer.Opacity = open ? 1 : 0;
        MiniControls.Margin = new Thickness(0, surface - 52, 10, 0);
        ConvPanel.Margin = new Thickness(0, surface + 8, 0, 0);
    }

    private void OnHandleMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is { } s && e.GetPosition(this).Y - s.Y > 60)
        {
            _dragStart = null;
            _vm?.CloseConversationCommand.Execute(null);
        }
    }

    /// <summary>⌄：滚到视口下方的下一条一级评论（同帖子详情页）。</summary>
    private void OnNextComment(object? sender, RoutedEventArgs e)
    {
        if (ConvScroller.Content is not Visual content) return;
        var current = ConvScroller.Offset.Y + 4;
        var next = CommentList.GetRealizedContainers()
            .Where(c => c.DataContext is CommentViewModel { IsTopLevel: true })
            .Select(c => c.TranslatePoint(default, content)?.Y ?? double.MaxValue)
            .Where(y => y > current)
            .DefaultIfEmpty(double.NaN)
            .Min();
        if (!double.IsNaN(next)) ConvScroller.Offset = new Vector(ConvScroller.Offset.X, next);
    }
}
