using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Duxiva.ViewModels.Inbox;

namespace Duxiva.Views.Inbox;

public partial class ChatView : UserControl
{
    private ChatViewModel? _vm;

    public ChatView()
    {
        InitializeComponent();
        // 桌面：Enter 发送，Shift+Enter 换行（Android 软键盘的回车照常换行，用发送按钮）
        Input.AddHandler(KeyDownEvent, OnInputKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // 触屏长按消息：打开消息菜单（回复 / 复制 / 编辑 / 撤回 / 转发 / 删除）
        MessageList.AddHandler(HoldingEvent, OnHolding);
    }

    private void OnHolding(object? sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState != HoldingState.Started || _vm is null) return;
        if ((e.Source as Avalonia.StyledElement)?.DataContext is ChatMessageRow row) _vm.OpenMessageMenu(row);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.ScrollToEndRequested -= OnScrollToEnd;
        _vm = DataContext as ChatViewModel;
        if (_vm is not null) _vm.ScrollToEndRequested += OnScrollToEnd;
    }

    private void OnScrollToEnd(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => Scroller.ScrollToEnd(), DispatcherPriority.Background);

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift) || _vm is null) return;
        if (OperatingSystem.IsAndroid()) return;
        e.Handled = true;
        if (_vm.SendCommand.CanExecute(null)) _vm.SendCommand.Execute(null);
    }
}
