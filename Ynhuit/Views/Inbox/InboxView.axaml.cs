using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Ynhuit.ViewModels.Inbox;

namespace Ynhuit.Views.Inbox;

public partial class InboxView : UserControl
{
    private InboxViewModel? _vm;
    private ChatViewModel? _chat;

    public InboxView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as InboxViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmChanged;
        AttachChat();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InboxViewModel.AssistantChat)) AttachChat();
    }

    // 内嵌的助手聊天 VM 要求滚到底（消息加载完 / 实时新通知到）：滚通知 Tab 的列表。
    private void AttachChat()
    {
        if (_chat is not null) _chat.ScrollToEndRequested -= OnScrollToEnd;
        _chat = _vm?.AssistantChat;
        if (_chat is not null) _chat.ScrollToEndRequested += OnScrollToEnd;
    }

    private void OnScrollToEnd(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => NotifyScroller.ScrollToEnd(), DispatcherPriority.Background);
}
