using Ynhuit.Services;
using Ynhuit.ViewModels.Shell;

namespace Ynhuit.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    public AppServices App { get; } = new();
    public NavigationService Nav => App.Nav;
    public SheetService Sheets => App.Sheets;

    public MainViewModel()
    {
        // UI 线程异常的可视出口：布局/渲染期抛错时弹 Toast 报原因，不再静默（2026-12-03 搜索胶囊兜底）。
        // 赋值而非订阅：MainViewModel 重建时旧实例不会残留，Toast 永远走到当前这份 AppServices。
        Ynhuit.App.UiErrorToast = msg => App.Toast(msg);
        // 未登录 → 开始界面；登录 / 退出时自动切换根页面
        App.Data.Auth.SessionChanged += (_, _) => ShowRoot();
        ShowRoot();
        Loc.Changed += OnLanguageChanged;
    }

    /// <summary>
    /// 切换应用语言：XAML 里的 {loc:Tr} 会自己更新，但 ViewModel 生成的字符串（设置行、抽屉标题、Dock 名称…）在构造时取值，
    /// 所以重建根页面；若是在设置里切换的，重建后回到「设置 › 内容与语言 › 语言和翻译」。
    /// </summary>
    private void OnLanguageChanged(object? sender, System.EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        var fromSettings = Nav.Current is Settings.SettingsPageViewModel;
        Sheets.Close();
        if (_signedIn != true) { Nav.SetRoot(new Auth.WelcomeViewModel(App)); return; }
        Nav.SetRoot(new MainShellViewModel(App));
        if (!fromSettings) return;
        Nav.Push(new Settings.SettingsViewModel(App));
        Nav.Push(Settings.SettingsPages.Content(App));
        Nav.Push(Settings.SettingsPages.Language(App));
    });

    private bool? _signedIn;
    private string? _accountKey;

    private void ShowRoot()
    {
        // 隐身模式：没有会话但仍进主界面（匿名浏览），按独立「账户」重建
        var incognito = App.Data.Auth.IsIncognito;
        var signedIn = App.Data.Auth.IsSignedIn || incognito;
        var key = incognito ? "\u0001incognito"
            : App.Data.Auth.Session?.Account is { } a ? (string.IsNullOrEmpty(a.Id) ? a.Name.ToLowerInvariant() : a.Id) : null;
        // 刷新令牌也会触发 SessionChanged：登录状态和账户都没变就不重建；切换 / 添加账户时重建主界面（所有信息流重新加载）
        if (_signedIn == signedIn && (!signedIn || _accountKey == key)) return;
        _signedIn = signedIn;
        _accountKey = key;
        Sheets.Close();
        Nav.SetRoot(signedIn ? new MainShellViewModel(App) : new Auth.WelcomeViewModel(App));
    }

    /// <summary>Android 返回键：视频全屏 → 弹窗 → 页面自身（向导上一步）→ 页面栈。</summary>
    public bool HandleBack()
    {
        // 视频全屏时返回键先退全屏（回到原卡片继续播），再按一次才走正常返回。
        if (VideoPlayerPool.Current.TryExitFullscreen()) return true;
        if (Sheets.IsOpen) { Sheets.Close(); return true; }
        if (Nav.Current is IBackHandler h && h.HandleBack()) return true;
        return Nav.GoBack();
    }
}
