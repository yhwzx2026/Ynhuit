using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Ynhuit.Platform;

namespace Ynhuit.Views.Post;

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

    /// <summary>打字框 / 发送键跟字号走（比例对齐 参考客户端 右图量测：底部加入对话胶囊约 52dp、文字约 16；
    /// 面板输入字 16、发送键 48，小字号 0.9 倍时输入框 44→40、发送键 48→43）。工具栏 44 热区键不缩。</summary>
    private void ApplyChrome()
    {
        Input.MinHeight = FontScale.Chrome(44);
        SendButton.Width = SendButton.Height = FontScale.Chrome(48);
        SendButton.CornerRadius = new CornerRadius(FontScale.Chrome(24));
    }

    private void OnFontScaleChanged(object? sender, System.EventArgs e) => ApplyChrome();
}
