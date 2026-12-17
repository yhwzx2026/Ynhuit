using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Shell;

/// <summary>应用内打开外链的 WebView 页（设置「打开链接=在应用程序内打开」）。
/// 顶栏：关闭（返回）+ 域名标题 + 在浏览器打开。已定义链接（视频/仓库/文档/yunhu 深链）不走这里。</summary>
public partial class WebPageViewModel : ViewModelBase
{
    private readonly AppServices _app;
    public string Url { get; }
    public string Title { get; }

    public WebPageViewModel(AppServices app, string url)
    {
        _app = app;
        Url = url;
        Title = System.Uri.TryCreate(url, System.UriKind.Absolute, out var u) ? u.Host : url;
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();

    [RelayCommand] private void OpenInBrowser() => _app.OpenUrlExternal(Url);
}
