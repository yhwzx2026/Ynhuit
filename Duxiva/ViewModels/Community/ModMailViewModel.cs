using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Community;

/// <summary>「向版主发送消息」：主题 + 正文。后端：ICommunityService.SendModMailAsync。</summary>
public partial class ModMailViewModel(AppServices app, string community) : ViewModelBase
{
    public ModMailViewModel() : this(new AppServices(), "AgeOfCivilization") { }

    public string To => "v/" + community;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string? Subject { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string? Body { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool IsSending { get; private set; }

    private bool CanSend => !IsSending && !string.IsNullOrWhiteSpace(Subject) && !string.IsNullOrWhiteSpace(Body);

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task Send()
    {
        IsSending = true;
        try
        {
            await app.Data.Communities.SendModMailAsync(community, Subject!.Trim(), Body!.Trim());
            app.Nav.GoBack();
            app.Toast("消息已发送给版主");
        }
        catch (Exception e) { app.ReportError(e); }
        finally { IsSending = false; }
    }

    [RelayCommand] private void Close() => app.Nav.GoBack();
}
