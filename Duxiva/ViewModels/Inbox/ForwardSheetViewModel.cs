using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.Services.Data;

namespace Duxiva.ViewModels.Inbox;

/// <summary>转发消息：选一个 1v1 会话（群聊本轮不做，不列出来；来源会话本身也不列）。</summary>
public partial class ForwardSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly ChatMessage _message;
    private readonly int _sourceChatType;

    public ForwardSheetViewModel(AppServices app, ChatMessage message, int sourceChatType)
    {
        _app = app;
        _message = message;
        _sourceChatType = sourceChatType;
        _ = LoadAsync();
    }

    public ForwardSheetViewModel() : this(new AppServices(), new ChatMessage(), UserChatTypes.Private) { }

    public ObservableCollection<UserConversationRow> Conversations { get; } = new();
    public LoadState Load { get; } = new();
    public bool IsEmpty => Load.HasLoaded && Conversations.Count == 0;
    public string Title => Loc.T("chat.forwardTo");
    public string EmptyText => Loc.T("chat.forwardEmpty");

    private async Task LoadAsync()
    {
        await Load.RunAsync(async () =>
        {
            var list = await _app.Data.UserChats.ListConversationsAsync();
            Conversations.Clear();
            foreach (var c in list)
            {
                if (c.ChatType != UserChatTypes.Private) continue;
                if (c.ChatId == _message.ChatId && c.ChatType == _sourceChatType) continue;
                Conversations.Add(new UserConversationRow(c));
            }
        });
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand] private void Close() => _app.Sheets.Close();

    [RelayCommand]
    private async Task Forward(UserConversationRow row)
    {
        var c = row.Conversation;
        try
        {
            await _app.Data.UserChats.ForwardAsync(_message.Id, _sourceChatType, new[] { (c.ChatId, c.ChatType) });
            _app.Sheets.Close();
            _app.Toast(Loc.T("chat.forwarded", c.Name));
        }
        catch (Exception e) { _app.ReportError(e); }
    }
}
