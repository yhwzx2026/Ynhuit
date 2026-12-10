using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.Services.Data;

namespace Duxiva.ViewModels.Auth;

public enum AuthFormKind { Phone, EmailSignUp, Password }

/// <summary>
/// 电话 / 电子邮件 / 密码登录表单（原版截图未提供，按同风格简化实现）。
/// 电话、邮件两步：输入目标 → 发送验证码（StartXxxAsync）→ 输入验证码（VerifyXxxAsync）。
/// 密码一步：SignInWithPasswordAsync。成功后会话变化，MainViewModel 自动切到主界面。
/// 云湖手机号多一步图片验证（StartPhoneAsync 只取图不发短信）：输入号码 → 解图片验证码
/// → SendPhoneCodeAsync 发短信 → 输入短信验证码。没有 CaptchaPng 的后端（Duxiva / Mock）直接跳过这步。
/// </summary>
public partial class AuthFormViewModel : ViewModelBase, IDarkPage
{
    private readonly AppServices _app;
    private readonly bool _optIn;
    private VerificationChallenge? _challenge;

    public AuthFormViewModel(AppServices app, AuthFormKind kind, bool marketingOptIn)
    {
        _app = app;
        Kind = kind;
        _optIn = marketingOptIn;
    }

    public AuthFormViewModel() : this(new AppServices(), AuthFormKind.Phone, false) { }

    public AuthFormKind Kind { get; }
    public bool IsPassword => Kind == AuthFormKind.Password;

    /// <summary>云湖模式（Ynhuit）：登录表单顶部显示“云湖账户登录”。Duxiva / Mock 模式不显示。</summary>
    public bool IsYunhu => AppConfig.Current.UseYunhu;

    /// <summary>第二步：输入验证码</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Subtitle), nameof(PrimaryText), nameof(FieldWatermark), nameof(IsFirstStep))]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial bool IsCodeStep { get; private set; }

    /// <summary>云湖图片验证步：输入号码后先解图，再发短信（只有 challenge 带 CaptchaPng 时才出现）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Subtitle), nameof(PrimaryText), nameof(FieldWatermark), nameof(IsFirstStep))]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial bool IsCaptchaStep { get; private set; }

    public bool IsFirstStep => !IsCodeStep && !IsCaptchaStep;

    public string Title => IsCaptchaStep ? "输入图片验证码" : IsCodeStep ? "输入验证码" : Kind switch
    {
        AuthFormKind.Phone => "输入你的电话号码",
        AuthFormKind.EmailSignUp => "输入你的电子邮件地址",
        _ => "登录 Ynhuit",
    };

    public string Subtitle => IsCaptchaStep
        ? $"请先完成图片验证，我们再把短信验证码发到 {_challenge?.MaskedTarget}。"
        : IsCodeStep
            ? $"我们已将验证码发送到 {_challenge?.MaskedTarget}"
            : Kind switch
            {
                AuthFormKind.Phone => "我们会向这个号码发送一条短信验证码。",
                AuthFormKind.EmailSignUp => "我们会向这个地址发送一封验证邮件。",
                _ => "欢迎回来！使用你的用户名或电子邮件登录。",
            };

    public string FieldWatermark => IsCodeStep ? "验证码" : Kind switch
    {
        AuthFormKind.Phone => "电话号码",
        AuthFormKind.EmailSignUp => "电子邮件",
        _ => "用户名或电子邮件",
    };

    public string PrimaryText => IsPassword ? "登录" : IsCaptchaStep ? "发送验证码" : IsCodeStep ? "继续" : "发送验证码";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial string? Field { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial string? Password { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial string? Code { get; set; }

    /// <summary>图片验证码的解法（用户输入）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial string? CaptchaText { get; set; }

    /// <summary>图片验证码（challenge 自带；换一张时重新生成）。</summary>
    [ObservableProperty]
    public partial Bitmap? CaptchaImage { get; private set; }

    private void SetCaptchaImage(byte[]? png)
    {
        CaptchaImage?.Dispose();
        CaptchaImage = png is { Length: > 0 } ? new Bitmap(new MemoryStream(png)) : null;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(Error);

    private bool CanSubmit() => !IsBusy && (IsCaptchaStep
        ? !string.IsNullOrWhiteSpace(CaptchaText)
        : IsCodeStep
            ? !string.IsNullOrWhiteSpace(Code)
            : !string.IsNullOrWhiteSpace(Field) && (!IsPassword || !string.IsNullOrEmpty(Password)));

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task Submit()
    {
        IsBusy = true;
        Error = null;
        try
        {
            var auth = _app.Data.Auth;
            if (IsPassword)
                await auth.SignInWithPasswordAsync(Field!.Trim(), Password!);
            else if (IsCaptchaStep)
            {
                _challenge = await auth.SendPhoneCodeAsync(_challenge!.ChallengeId, CaptchaText!.Trim());
                SetCaptchaImage(null);
                CaptchaText = null;
                IsCaptchaStep = false;
                IsCodeStep = true;
            }
            else if (!IsCodeStep)
            {
                _challenge = Kind == AuthFormKind.Phone
                    ? await auth.StartPhoneAsync(Field!.Trim())
                    : await auth.StartEmailAsync(Field!.Trim(), _optIn);
                if (_challenge.CaptchaPng is { Length: > 0 })
                {
                    SetCaptchaImage(_challenge.CaptchaPng);
                    IsCaptchaStep = true;
                }
                else IsCodeStep = true;
            }
            else if (Kind == AuthFormKind.Phone)
                await auth.VerifyPhoneAsync(_challenge!.ChallengeId, Code!.Trim(), _optIn);
            else
                await auth.VerifyEmailAsync(_challenge!.ChallengeId, Code!.Trim(), _optIn);
        }
        catch (Exception e) { Error = AuthErrors.Map(e).Message; }
        finally { IsBusy = false; }
    }

    /// <summary>图片验证码看不清：重新取一张（手机号不变）。</summary>
    [RelayCommand]
    private async Task RefreshCaptcha()
    {
        if (IsBusy || !IsCaptchaStep || string.IsNullOrWhiteSpace(Field)) return;
        IsBusy = true;
        Error = null;
        try
        {
            _challenge = await _app.Data.Auth.StartPhoneAsync(Field!.Trim());
            if (_challenge.CaptchaPng is { Length: > 0 }) SetCaptchaImage(_challenge.CaptchaPng);
            else { SetCaptchaImage(null); IsCaptchaStep = false; IsCodeStep = true; }
        }
        catch (Exception e) { Error = AuthErrors.Map(e).Message; }
        finally { IsBusy = false; }
    }

    [ObservableProperty] public partial bool ShowPassword { get; set; }
    [RelayCommand] private void ToggleShowPassword() => ShowPassword = !ShowPassword;

    /// <summary>服务端没有找回密码接口（internal/auth 只有 register/login/refresh/logout），先提示。</summary>
    [RelayCommand] private void ForgotPassword() => _app.Toast("暂不支持在线找回密码，请联系管理员重置");

    /// <summary>「没有账户？注册」：换成注册页。</summary>
    [RelayCommand]
    private void GoRegister()
    {
        _app.Nav.GoBack();
        _app.Nav.Push(new RegisterViewModel(_app));
    }

    [RelayCommand]
    private void Back()
    {
        if (IsCodeStep) { IsCodeStep = false; Code = null; Error = null; }
        else _app.Nav.GoBack();
    }
}
