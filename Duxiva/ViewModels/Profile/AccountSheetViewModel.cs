using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.ViewModels;

namespace Duxiva.ViewModels.Profile;

public sealed record AccountRow(AccountInfo Account, bool IsCurrent, bool IsIncognitoRow = false, bool IsPaused = false)
{
    /// <summary>隐身中被暂存的原账户：副标题「隐身期间已暂停」。</summary>
    public string Subtitle => IsPaused ? "隐身期间已暂停 · 点按恢复" : "";
    public bool HasSubtitle => IsPaused;
    public string AvatarUrl => Account.Avatar;
    public string Handle => "m/" + Account.Name;
}

/// <summary>「账户」底部弹窗：账户列表（当前账户打勾）、添加账户、隐身模式（临时未登录浏览，退出后原账户原样恢复）。</summary>
public partial class AccountSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly ProfileViewModel? _profile;

    /// <param name="profile">从「你」页打开时传入；抽屉头像菜单打开时为 null。</param>
    public AccountSheetViewModel(AppServices app, ProfileViewModel? profile)
    {
        _app = app;
        _profile = profile;
        _ = LoadAsync();
    }

    /// <summary>账户列表来自本机保存的会话（当前 + 「添加账户」登录过的），服务端没有「我的账户列表」接口。</summary>
    private System.Threading.Tasks.Task LoadAsync()
    {
        var auth = _app.Data.Auth;
        var rows = new List<AccountRow>();
        Incognito = auth.IsIncognito;
        if (auth.IsIncognito)
        {
            rows.Add(new AccountRow(AppServices.IncognitoAccount, true, IsIncognitoRow: true));
            if (auth.SessionBeforeIncognito?.Account is { } paused) rows.Add(new AccountRow(paused, false, IsPaused: true));
        }
        else if (auth.Session?.Account is { } cur) rows.Add(new AccountRow(cur.Name == _app.CurrentAccount.Name ? _app.CurrentAccount : cur, true));
        rows.AddRange(auth.OtherSessions.Where(o => o.Account is not null).Select(o => new AccountRow(o.Account!, false)));
        Rows = rows;
        return System.Threading.Tasks.Task.CompletedTask;
    }

    public AccountSheetViewModel() : this(new AppServices(), new ProfileViewModel()) { }

    [ObservableProperty] public partial List<AccountRow> Rows { get; private set; } = new();

    /// <summary>隐身模式开关（只显示状态；点整行切换）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotIncognito))]
    public partial bool Incognito { get; private set; }

    public bool NotIncognito => !Incognito;

    [RelayCommand]
    private void ToggleIncognito()
    {
        if (Incognito) _app.ExitIncognito(); else _app.EnterIncognito();
    }

    [RelayCommand]
    private void Switch(AccountRow row)
    {
        _app.Sheets.Close();
        if (row.IsCurrent) return;
        if (row.IsPaused) { _app.ExitIncognito(); return; }
        _app.Data.Auth.SwitchAccount(row.Account.Name);   // 换会话 → MainViewModel 重建主界面、重新加载信息流
        _app.Toast("已切换到 m/" + row.Account.Name);
    }

    /// <summary>添加账户：打开登录弹窗（可切到注册），成功后当前账户保留在列表里。</summary>
    [RelayCommand] private void AddAccount() => _app.Sheets.Show(new Auth.AuthSheetViewModel(_app, Auth.AuthMode.SignIn, addingAccount: true));

    /// <summary>退出当前账户：只移除这一个；还有其他账户时自动切过去。</summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task SignOutCurrent()
    {
        var name = _app.CurrentAccount.Name;
        _app.Sheets.Close();
        await _app.Data.Auth.SignOutAsync();
        if (_app.Data.Auth.IsSignedIn) _app.Toast($"已退出 m/{name}");
    }
    [RelayCommand] private void Close() => _app.Sheets.Close();
}
