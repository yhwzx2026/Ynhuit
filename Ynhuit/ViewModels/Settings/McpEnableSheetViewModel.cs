using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Settings;

/// <summary>开启本地 MCP 双重门控：开发者选项已解锁 + 输入自己的云湖 ID 与当前账户一致才开启。</summary>
public partial class McpEnableSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    public McpEnableSheetViewModel(AppServices app) => _app = app;
    public McpEnableSheetViewModel() : this(new AppServices()) { }

    [ObservableProperty] public partial string InputId { get; set; } = "";
    [ObservableProperty] public partial string ErrorText { get; set; } = "";

    [RelayCommand] private void Cancel() => _app.Sheets.Close();

    [RelayCommand]
    private async Task Confirm()
    {
        await _app.RefreshMeAsync();
        var myId = _app.CurrentAccount.Id;
        if (string.IsNullOrEmpty(myId))
        {
            ErrorText = "还没拿到当前账户 ID，登录后再试";
            return;
        }
        if (InputId.Trim() != myId)
        {
            ErrorText = "ID 与当前账户不一致，未开启";
            return;
        }
        UserSettings.Current.McpEnabled = true;
        var ok = _app.Mcp.Start();
        _app.Sheets.Close();
        _app.Toast(ok ? "本地 MCP 已开启（127.0.0.1:8765）" : "本地 MCP 启动失败（端口被占用？）");
    }
}
