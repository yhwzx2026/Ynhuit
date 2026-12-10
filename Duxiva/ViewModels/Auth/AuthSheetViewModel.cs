using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Auth;

public enum AuthMode { SignUp, SignIn }

/// <summary>
/// 「开始」/「登录」弹窗：Google、电话号码、电子邮件（注册）或 电子邮件/用户名（登录），
/// 营销邮件勾选框、用户协议 / 隐私政策、取消。
/// </summary>
public partial class AuthSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;

    /// <param name="addingAccount">从「账户 → 添加账户」打开：登录 / 注册成功后保留当前账户，可随时切回。</param>
    public AuthSheetViewModel(AppServices app, AuthMode mode, bool addingAccount = false)
    {
        _app = app;
        Mode = mode;
        AddingAccount = addingAccount;
    }

    public bool AddingAccount { get; }
    public string SwitchPrompt => IsSignUp ? "已经有账户？" : "还没有账户？";
    public string SwitchText => IsSignUp ? "登录" : "注册";

    /// <summary>注册 ↔ 登录 互换（同一个弹窗换模式）。</summary>
    [RelayCommand] private void SwitchMode() => _app.Sheets.Show(new AuthSheetViewModel(_app, IsSignUp ? AuthMode.SignIn : AuthMode.SignUp, AddingAccount));

    public AuthSheetViewModel() : this(new AppServices(), AuthMode.SignUp) { }

    public AuthMode Mode { get; }
    public bool IsSignUp => Mode == AuthMode.SignUp;
    public string Title => AddingAccount ? (IsSignUp ? "注册新账户" : "添加账户") : IsSignUp ? "开始" : "登录";
    public string EmailText => IsSignUp ? "用户名和电子邮件注册" : "使用用户名或电子邮件";

    /// <summary>「我同意接收有关 Duxiva 上精彩内容的电子邮件」</summary>
    [ObservableProperty] public partial bool MarketingOptIn { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoogleCommand), nameof(PhoneCommand), nameof(EmailCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(Error);

    private bool CanAct() => !IsBusy;

    [RelayCommand] private void ToggleOptIn() => MarketingOptIn = !MarketingOptIn;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task Google()
    {
        IsBusy = true;
        Error = null;
        try
        {
            var token = await _app.Google.GetIdTokenAsync();
            if (token is null) return; // 用户取消
            if (AddingAccount) _app.Data.Auth.BeginAddAccount();
            await _app.Data.Auth.SignInWithGoogleAsync(token, MarketingOptIn);
            _app.Sheets.Close(); // 会话变化后 MainViewModel 自动进入主界面
        }
        catch (Exception e) { Error = AuthErrors.Map(e).Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Phone() => OpenForm(AuthFormKind.Phone);

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Email() => OpenForm(IsSignUp ? AuthFormKind.EmailSignUp : AuthFormKind.Password);

    private void OpenForm(AuthFormKind kind)
    {
        _app.Sheets.Close();
        if (AddingAccount) _app.Data.Auth.BeginAddAccount();
        // 注册走用户名 + 密码 + 邮箱（服务端 /auth/register）；邮件验证码注册服务端暂无
        _app.Nav.Push(kind == AuthFormKind.EmailSignUp ? new RegisterViewModel(_app) : new AuthFormViewModel(_app, kind, MarketingOptIn));
    }

    [RelayCommand] private void OpenTerms() => _app.OpenUrl(Services.Data.AppConfig.Current.TermsUrl);
    [RelayCommand] private void OpenPrivacy() => _app.OpenUrl(Services.Data.AppConfig.Current.PrivacyUrl);
    [RelayCommand] private void Cancel() => _app.Sheets.Close();
}
