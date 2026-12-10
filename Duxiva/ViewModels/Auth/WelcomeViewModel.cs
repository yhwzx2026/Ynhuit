using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;
using Duxiva.Services.Data;

namespace Duxiva.ViewModels.Auth;

/// <summary>
/// 开始界面（未登录时的根页面）：Logo、标语、插画、「开始」「已经有账户」。
/// 两个按钮分别弹出注册 / 登录方式弹窗。登录成功后 IAuthService.SessionChanged → MainViewModel 切到主界面。
/// 文案（标语等）放在 ViewModel，方便以后由后端下发或做多语言。
/// </summary>
public partial class WelcomeViewModel : ViewModelBase, IFullBleedPage, IDarkPage
{
    private readonly AppServices _app;

    public WelcomeViewModel(AppServices app) => _app = app;
    public WelcomeViewModel() : this(new AppServices()) { }

    public bool IsFullBleed => true;

    /// <summary>云湖模式（Ynhuit）：开始界面底部注明“使用云湖账户登录”。Duxiva / Mock 模式不显示。</summary>
    public bool IsYunhu => AppConfig.Current.UseYunhu;

    public string Tagline => Branding.Brand.Tagline;

    /// <summary>全屏背景（以后换看板娘插画）：见 Brand.WelcomeBackground，可由后端 / CDN 下发。</summary>
    public string HeroImageUrl => Branding.Brand.WelcomeBackground;

    [RelayCommand] private void GetStarted() => _app.Sheets.Show(new AuthSheetViewModel(_app, AuthMode.SignUp));
    [RelayCommand] private void HaveAccount() => _app.Sheets.Show(new AuthSheetViewModel(_app, AuthMode.SignIn));
}
