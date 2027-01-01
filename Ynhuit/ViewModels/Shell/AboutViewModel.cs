using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Shell;

/// <summary>关于页：图标 / 名字 / 版本 / 仓库链接 / 云湖群链接 / 作者。</summary>
public partial class AboutViewModel : ViewModelBase
{
    private readonly AppServices _app;
    public AboutViewModel(AppServices app) => _app = app;
    public AboutViewModel() : this(new AppServices()) { }

    public string AppName => Branding.Brand.AppName;
    public string Version => Branding.Brand.Version;
    public string Author => "Tory";

    [RelayCommand] private void Back() => _app.Nav.GoBack();
    [RelayCommand] private void OpenRepo() => _app.OpenUrlExternal("https://github.com/yhwzx2026/Ynhuit");
    [RelayCommand] private void OpenGroup() =>
        _app.OpenUrlExternal("https://yhfx.jwznb.com/share?key=rCWmMRLbOTbN&ts=1797598840");
}
