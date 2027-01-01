using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;
using Ynhuit.ViewModels.CreateCommunity;
using Ynhuit.ViewModels.Post;
using Ynhuit.ViewModels.Settings;

namespace Ynhuit.ViewModels.Home;

/// <summary>开发期入口页：列出已还原的页面，方便逐个检查。底部 Tab 完成后会被替换。</summary>
public partial class DevHomeViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public DevHomeViewModel(AppServices app)
    {
        _app = app;
        FrameStats.Current.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FrameStats.IsEnabled)) OnPropertyChanged(nameof(FrameStatsState));
        };
    }
    public DevHomeViewModel() : this(new AppServices()) { }

    /// <summary>帧率浮层开关状态（仅当次运行，默认关）。</summary>
    public string FrameStatsState => FrameStats.Current.IsEnabled ? "已开" : "已关";

    [RelayCommand]
    private void ToggleFrameStats()
    {
        FrameStats.Current.IsEnabled = !FrameStats.Current.IsEnabled;
        OnPropertyChanged(nameof(FrameStatsState));
    }


    [RelayCommand]
    private void OpenListKitTest() => _app.Nav.Push(new ListKitTestViewModel());

    [RelayCommand]
    private void OpenDrawnCardAb() => _app.Nav.Push(new DrawnCardAbViewModel(_app));

    [RelayCommand]
    private void OpenSettings() => _app.Nav.Push(new SettingsViewModel(_app));

    [RelayCommand]
    private void OpenPostDetail() => _app.Nav.Push(new PostDetailViewModel(_app));

    [RelayCommand] private void OpenProfile() => _app.Nav.Push(new Profile.ProfileViewModel(_app));
    [RelayCommand] private void OpenAccountSheet() => _app.Sheets.Show(new Profile.AccountSheetViewModel(_app, new Profile.ProfileViewModel(_app)));
    [RelayCommand] private void OpenEditProfile() => _app.Nav.Push(new Profile.EditProfileViewModel(_app));
    [RelayCommand] private void OpenSearch() => _app.Nav.Push(new Search.SearchViewModel(_app));
    [RelayCommand] private void OpenCommunity() => _app.Nav.Push(new Community.CommunityViewModel(_app, Models.MockCatalog.AgeOfCivilization));
    [RelayCommand]
    private void OpenNewCommunity()
    {
        var info = new Models.CommunityInfo { Name = "BBWorldDev", IsModerator = true, IsNew = true,
            Description = "专注于Blackberry软件开发，分享开发经验、工具和资源。欢迎开发者交流。" };
        _app.Nav.Push(new Community.CommunityViewModel(_app, info));
        _app.Sheets.Show(new Community.ModWelcomeSheetViewModel(_app, info.Name));
    }
    [RelayCommand] private void OpenVideo() => _app.Nav.Push(new Video.VideoPostViewModel(_app, Models.MockCatalog.VideoPost));
    [RelayCommand] private void OpenAdSheet() => _app.Sheets.Show(new Ads.AdPersonalizationSheetViewModel(_app));

    [RelayCommand]
    private void OpenCreateCommunity() => _app.Nav.Push(new CreateCommunityViewModel(_app));
}
