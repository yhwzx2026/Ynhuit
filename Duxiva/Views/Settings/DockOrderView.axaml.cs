using Avalonia.Controls;
using Avalonia.Input;
using Duxiva.ViewModels.Settings;

namespace Duxiva.Views.Settings;

/// <summary>Dock 顺序页：手柄拖动时每越过半行就与相邻项交换（实时重排，无需拖影）。</summary>
public partial class DockOrderView : UserControl
{
    private const double RowHeight = 58;
    private DockItem? _dragging;
    private double _startY;

    public DockOrderView() => InitializeComponent();

    private void OnHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: DockItem item }) return;
        _dragging = item;
        _startY = e.GetPosition(this).Y;
        e.Pointer.Capture((IInputElement)sender);
        e.Handled = true;
    }

    private void OnHandleMoved(object? sender, PointerEventArgs e)
    {
        if (_dragging is null || DataContext is not DockOrderViewModel vm) return;
        var y = e.GetPosition(this).Y;
        var steps = (int)((y - _startY) / (RowHeight / 2));
        if (steps == 0) return;
        var delta = steps > 0 ? 1 : -1;
        var idx = vm.Items.IndexOf(_dragging);
        if (idx + delta < 0 || idx + delta >= vm.Items.Count) return;
        vm.MoveTo(_dragging, idx + delta);
        _startY += delta * RowHeight;
    }

    private void OnHandleReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragging = null;
        e.Pointer.Capture(null);
    }

    private void OnHandleCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _dragging = null;
}
