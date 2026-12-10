using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Duxiva.Views.Search;

public partial class SearchView : UserControl
{
    public SearchView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => Input.Focus(), DispatcherPriority.Input);
    }
}
