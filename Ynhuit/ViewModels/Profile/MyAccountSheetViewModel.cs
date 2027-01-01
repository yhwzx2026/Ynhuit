using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Profile;

/// <summary>「我的」页右上角汉堡菜单 → 从底部滑上来的「我的账户」弹窗（标题 + 右上角 X，点外面或 X 关闭）。
/// 行点按才跳对应功能；没有对应后端或接口的行不硬编，点按显示「该功能暂未开放」：
/// 草稿——应用不保存草稿（发帖放弃时直接丢弃），云湖也没有草稿列表接口，角标恒为 0；
/// 历史记录——应用没有浏览历史功能（只有 ShouldRecordHistory 预留位）；
/// 在线状态——云湖没有在线状态接口（登录即在线，见 TabBarViewModel），开关只显示当前状态，不可改；
/// 设置头像风格——云湖没有头像风格接口，头像只是上传一张图（在「个人资料打理」里换）；
/// 添加到定制信息流——云湖没有定制信息流接口（GetCustomFeeds / Create / SetMember 全抛 Pending），且该接口只接受社区名、不是个人主页。</summary>
public partial class MyAccountSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public MyAccountSheetViewModel(AppServices app) => _app = app;

    /// <summary>设计器预览用。</summary>
    public MyAccountSheetViewModel() : this(new AppServices()) { }

    /// <summary>草稿数：应用不保存草稿，恒为 0。</summary>
    public int DraftCount => ComposeDraftStore.Count;

    /// <summary>在线状态：云湖没有在线状态接口，登录即在线，只显示当前状态。</summary>
    public bool IsOnline => _app.Data.Auth.IsSignedIn;

    // 弹窗文案（走 i18n，视图绑定）
    public string Title => Loc.T("profile.myAccount");
    public string SettingsLabel => Loc.T("profile.myAccount.settings");
    public string EditProfileLabel => Loc.T("profile.myAccount.editProfile");
    public string DraftsLabel => Loc.T("profile.myAccount.drafts");
    public string HistoryLabel => Loc.T("profile.myAccount.history");
    public string OnlineLabel => Loc.T("profile.myAccount.online");
    public string AvatarStyleLabel => Loc.T("profile.myAccount.avatarStyle");
    public string AddToCustomFeedLabel => Loc.T("profile.myAccount.addToCustomFeed");

    [RelayCommand]
    private void OpenSettings()
    {
        _app.Sheets.Close();
        _app.Nav.Push(new Ynhuit.ViewModels.Settings.SettingsViewModel(_app));
    }

    [RelayCommand]
    private void EditProfile()
    {
        _app.Sheets.Close();
        _app.Nav.Push(new EditProfileViewModel(_app));
    }

    [RelayCommand]
    private void OpenDrafts()
    {
        _app.Sheets.Close();
        _app.Nav.Push(new Compose.DraftsViewModel(_app));
    }
    [RelayCommand]
    private void OpenHistory()
    {
        _app.Sheets.Close();
        _app.Nav.Push(new HistoryViewModel(_app));
    }
    [RelayCommand] private void OpenOnlineStatus() => _app.Toast(Loc.T("common.pending"));
    [RelayCommand] private void OpenAvatarStyle() => _app.Toast(Loc.T("common.pending"));
    [RelayCommand] private void AddToCustomFeed() => _app.Toast(Loc.T("common.pending"));

    [RelayCommand] private void Close() => _app.Sheets.Close();
}
