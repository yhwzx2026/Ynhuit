using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Ads;

/// <summary>「你的广告个性化选择」弹窗：长文本 + 拒绝 / 接受。</summary>
public partial class AdPersonalizationSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public AdPersonalizationSheetViewModel(AppServices app) => _app = app;
    public AdPersonalizationSheetViewModel() : this(new AppServices()) { }

    /// <summary>null = 未选择；true 接受；false 拒绝。</summary>
    [ObservableProperty]
    public partial bool? Personalized { get; private set; }

    [RelayCommand] private void Accept() { Personalized = true; _app.Sheets.Close(); }
    [RelayCommand] private void Decline() { Personalized = false; _app.Sheets.Close(); }
    [RelayCommand] private void Close() => _app.Sheets.Close();
    /// <summary>正文里的链接（Cookie 声明 / 隐私政策 / Premium）。</summary>
    [RelayCommand]
    private void OpenLink(string key) => _app.OpenUrl(key switch
    {
        "premium" => "https://www.duxiva.com/premium",
        "cookies" => "https://www.duxiva.com/policies/cookie-notice",
        _ => "https://www.duxiva.com/policies/privacy-policy",
    });
}
