using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Auth;

public enum NameState { None, Invalid, Checking, Available, Taken }

/// <summary>
/// 注册（POST /v1/auth/register {username,email,password}）三步：用户名 → 密码 → 邮箱 + 同意用户协议。
/// 规则与服务端一致：用户名 ^[A-Za-z0-9_-]{3,20}$，邮箱必填，密码 8–128 字符且不能等于用户名 / 邮箱。
/// 用户名可用性：服务端没有专门的检查接口，借用公开主页 GET /users/{username}（404 = 可用）；保留名仍以提交结果为准。
/// 成功后会话写入 IAuthService → MainViewModel 自动进入主界面。
/// </summary>
public partial class RegisterViewModel : ViewModelBase, IDarkPage, IBackHandler
{
    private static readonly Regex NameRe = new("^[A-Za-z0-9_-]{3,20}$", RegexOptions.Compiled);
    private static readonly Regex EmailRe = new(@"^[^@\s]+@[^@\s]+\.[^@\s.]+$", RegexOptions.Compiled);
    private readonly AppServices _app;
    private CancellationTokenSource? _check;

    public RegisterViewModel(AppServices app) => _app = app;
    public RegisterViewModel() : this(new AppServices()) { }

    public const int StepCount = 3;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Subtitle), nameof(IsNameStep), nameof(IsPasswordStep), nameof(IsEmailStep),
        nameof(PrimaryText), nameof(StepText), nameof(Progress))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial int Step { get; private set; }

    public bool IsNameStep => Step == 0;
    public bool IsPasswordStep => Step == 1;
    public bool IsEmailStep => Step == 2;
    public string StepText => $"第 {Step + 1} 步，共 {StepCount} 步";
    public double Progress => (Step + 1) / (double)StepCount;

    public string Title => Step switch { 0 => "创建用户名", 1 => "设置密码", _ => "最后一步" };
    public string Subtitle => Step switch
    {
        0 => "用户名会显示在你的主页和帖子上（m/用户名），之后不能修改。",
        1 => "至少 8 个字符。建议混合字母、数字和符号。",
        _ => "邮箱用于登录和找回账户，不会公开显示。",
    };
    public string PrimaryText => IsEmailStep ? "注册" : "继续";

    // ---- 用户名 ----
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial string? Username { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameHint), nameof(NameOk), nameof(NameBad), nameof(NameChecking), nameof(HasNameHint))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial NameState NameStatus { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameHint), nameof(HasNameHint))]
    public partial string? NameMessage { get; private set; }

    public string NameHint => NameMessage ?? "3–20 位字母、数字、_ 或 -";
    public bool HasNameHint => true;
    public bool NameOk => NameStatus == NameState.Available;
    public bool NameBad => NameStatus is NameState.Invalid or NameState.Taken;
    public bool NameChecking => NameStatus == NameState.Checking;

    partial void OnUsernameChanged(string? value)
    {
        _check?.Cancel();
        var name = value?.Trim() ?? "";
        if (name.Length == 0) { NameStatus = NameState.None; NameMessage = null; return; }
        if (!NameRe.IsMatch(name))
        {
            NameStatus = NameState.Invalid;
            NameMessage = name.Length < 3 ? "至少 3 个字符" : name.Length > 20 ? "最多 20 个字符" : "只能包含字母、数字、_ 和 -";
            return;
        }
        NameStatus = NameState.Checking;
        NameMessage = "正在检查…";
        var cts = _check = new CancellationTokenSource();
        _ = CheckNameAsync(name, cts.Token);
    }

    private async Task CheckNameAsync(string name, CancellationToken ct)
    {
        try
        {
            await Task.Delay(350, ct);
            await _app.Data.Accounts.GetUserAsync(name, null, ct);
            if (ct.IsCancellationRequested) return;
            NameStatus = NameState.Taken; NameMessage = "这个用户名已被占用";
        }
        catch (OperationCanceledException) { }
        catch (Services.Data.ApiException e) when (e.StatusCode == 404)
        {
            if (ct.IsCancellationRequested) return;
            NameStatus = NameState.Available; NameMessage = "用户名可用";
        }
        catch
        {
            // 网络错误：不阻止继续，提交时由服务端判定
            if (ct.IsCancellationRequested) return;
            NameStatus = NameState.None; NameMessage = "格式正确（暂时无法检查是否被占用）";
        }
    }

    // ---- 密码 ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordHint), nameof(PasswordBad), nameof(Strength), nameof(StrengthText), nameof(HasStrength), nameof(Bar2Opacity), nameof(Bar3Opacity), nameof(StrengthBrush))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial string? Password { get; set; }

    [ObservableProperty]
    public partial bool ShowPassword { get; set; }

    [RelayCommand] private void ToggleShowPassword() => ShowPassword = !ShowPassword;

    private string? PasswordProblem()
    {
        var p = Password ?? "";
        if (p.Length == 0) return null;
        var n = p.EnumerateRunes().Count();
        if (n < 8) return $"还差 {8 - n} 个字符";
        if (n > 128) return "最多 128 个字符";
        if (string.Equals(p, Username?.Trim(), StringComparison.OrdinalIgnoreCase)) return "不能与用户名相同";
        return null;
    }

    public bool PasswordBad => PasswordProblem() is not null;
    public string PasswordHint => PasswordProblem() ?? (string.IsNullOrEmpty(Password) ? "8–128 个字符，不能与用户名或邮箱相同" : "密码可用");

    /// <summary>0–3：弱 / 一般 / 强（只是提示，不影响提交）。</summary>
    public int Strength
    {
        get
        {
            var p = Password ?? "";
            if (p.Length < 8) return 0;
            int kinds = (Regex.IsMatch(p, "[a-z]") ? 1 : 0) + (Regex.IsMatch(p, "[A-Z]") ? 1 : 0) + (Regex.IsMatch(p, "[0-9]") ? 1 : 0) + (Regex.IsMatch(p, "[^A-Za-z0-9]") ? 1 : 0);
            return kinds >= 3 && p.Length >= 12 ? 3 : kinds >= 2 ? 2 : 1;
        }
    }
    public bool HasStrength => Strength > 0;
    public double Bar2Opacity => Strength >= 2 ? 1 : 0.2;
    public double Bar3Opacity => Strength >= 3 ? 1 : 0.2;
    public Avalonia.Media.IBrush StrengthBrush => Avalonia.Media.Brush.Parse(Strength switch { 1 => "#FF8A3D", 2 => "#E8C547", _ => "#22D36B" });
    public string StrengthText => Strength switch { 0 => "", 1 => "强度：弱", 2 => "强度：一般", _ => "强度：强" };

    // ---- 邮箱 + 协议 ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmailBad), nameof(EmailHint))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial string? Email { get; set; }

    public bool EmailBad => !string.IsNullOrWhiteSpace(Email) && !EmailRe.IsMatch(Email.Trim());
    public string EmailHint => EmailBad ? "请输入有效的邮箱地址"
        : string.Equals(Email?.Trim(), Password, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(Password) ? "密码不能与邮箱相同" : "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial bool AgreeTerms { get; set; }

    [RelayCommand] private void ToggleAgree() => AgreeTerms = !AgreeTerms;
    [RelayCommand] private void OpenTerms() { if (Shell.InfoPageViewModel.For(_app, "agreement") is { } p) _app.Nav.Push(p); }
    [RelayCommand] private void OpenPrivacy() { if (Shell.InfoPageViewModel.For(_app, "privacy") is { } p) _app.Nav.Push(p); }

    // ---- 提交 ----
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(Error);

    private bool CanNext() => !IsBusy && Step switch
    {
        0 => NameRe.IsMatch(Username?.Trim() ?? "") && NameStatus is not (NameState.Taken or NameState.Checking),
        1 => !string.IsNullOrEmpty(Password) && !PasswordBad,
        _ => !string.IsNullOrWhiteSpace(Email) && !EmailBad && AgreeTerms,
    };

    [RelayCommand(CanExecute = nameof(CanNext))]
    private async Task Next()
    {
        Error = null;
        if (Step < StepCount - 1) { Step++; return; }
        if (string.Equals(Email!.Trim(), Password, StringComparison.OrdinalIgnoreCase)) { Error = "密码不能与邮箱相同"; return; }
        IsBusy = true;
        try
        {
            await _app.Data.Auth.RegisterAsync(Username!.Trim(), Email!.Trim(), Password!);
            _app.Toast("欢迎来到 Ynhuit，m/" + Username!.Trim());
        }
        catch (Exception e)
        {
            var (field, msg) = AuthErrors.Map(e);
            Error = msg;
            // 回到出错的那一步
            if (field == "username") { Step = 0; NameStatus = NameState.Taken; NameMessage = msg; Error = null; }
            else if (field == "password") Step = 1;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void GoSignIn()
    {
        _app.Nav.GoBack();
        _app.Nav.Push(new AuthFormViewModel(_app, AuthFormKind.Password, false));
    }

    [RelayCommand] private void Back() { if (!HandleBack()) _app.Nav.GoBack(); }

    public bool HandleBack()
    {
        if (Step == 0) return false;
        Step--; Error = null;
        return true;
    }
}
