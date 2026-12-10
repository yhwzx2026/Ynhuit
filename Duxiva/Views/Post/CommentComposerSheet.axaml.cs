using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Duxiva.Platform;

namespace Duxiva.Views.Post;

public partial class CommentComposerSheet : UserControl
{
    public CommentComposerSheet() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyChrome();
        FontScale.Changed += OnFontScaleChanged;
        // 打开即聚焦，弹出软键盘
        Dispatcher.UIThread.Post(() => Input.Focus(), DispatcherPriority.Input);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        FontScale.Changed -= OnFontScaleChanged;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>打字框 / 发送键 / GIF 搜索框跟字号走：小字号变窄变矮（0.9 倍时输入框 48→43、发送键 50→45），大字号变高；
    /// 工具栏那四个 48 热区键不缩。</summary>
    private void ApplyChrome()
    {
        Input.MinHeight = FontScale.Chrome(48);
        SendButton.Width = SendButton.Height = FontScale.Chrome(50);
        SendButton.CornerRadius = new CornerRadius(FontScale.Chrome(25));
        GifBorder.MinHeight = FontScale.Chrome(44);
    }

    private void OnFontScaleChanged(object? sender, System.EventArgs e) => ApplyChrome();
}
