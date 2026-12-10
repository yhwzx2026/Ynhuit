using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Duxiva.ViewModels.Bots;

namespace Duxiva.Views.Bots;

public partial class BotChatView : UserControl
{
    private BotChatViewModel? _vm;

    public BotChatView()
    {
        InitializeComponent();
        // 桌面：Enter 发送，Shift+Enter 换行（Android 软键盘的回车照常换行，用发送按钮）
        Input.AddHandler(KeyDownEvent, OnInputKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // 触屏长按叠放的消息：临时显示它的时间（桌面悬停即显示，见 Styles/Bots.axaml 的 bx-hover-time）
        MessageList.AddHandler(HoldingEvent, OnHolding);
    }

    private void OnHolding(object? sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState != HoldingState.Started || _vm is null) return;
        if ((e.Source as Avalonia.StyledElement)?.DataContext is BotMessageRow row) _vm.TogglePeek(row);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.ScrollToEndRequested -= OnScrollToEnd;
        _vm = DataContext as BotChatViewModel;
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
