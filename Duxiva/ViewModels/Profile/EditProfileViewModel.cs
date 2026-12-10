using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Profile;

/// <summary>
/// 编辑个人资料（浅色主题页面）。实现 <see cref="ILightPage"/>，MainView 据此切换主题。
/// 任意字段改动后「保存」可用。
/// </summary>
public partial class EditProfileViewModel : ViewModelBase, ILightPage
{
    public const int MaxDisplayName = 90;
    public const int MaxAbout = 200;

    private readonly AppServices _app;

    public EditProfileViewModel(AppServices app)
    {
        _app = app;
        // 用服务器上的现有资料预填
        _origName = DisplayName = app.CurrentAccount.DisplayName;
        _origAbout = About = app.CurrentAccount.About;
        foreach (var l in app.CurrentAccount.SocialLinks) SocialLinks.Add(new SocialLinkChip(l));
    }

    // ---- 社交链接（最多 5 个，增删立即保存：IAccountService.SetSocialLinksAsync） ----
    public const int MaxSocialLinks = 5;
    public System.Collections.ObjectModel.ObservableCollection<SocialLinkChip> SocialLinks { get; } = new();
    public bool CanAddSocialLink => SocialLinks.Count < MaxSocialLinks;

    private async System.Threading.Tasks.Task SaveLinksAsync(System.Action rollback)
    {
        OnPropertyChanged(nameof(CanAddSocialLink));
        try { _app.CurrentAccount = await _app.Data.Accounts.SetSocialLinksAsync(System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(SocialLinks, c => c.Link))); }
        catch (System.Exception e) { rollback(); OnPropertyChanged(nameof(CanAddSocialLink)); _app.ReportError(e); }
    }

    [RelayCommand]
    private void RemoveSocialLink(SocialLinkChip c)
    {
        var i = SocialLinks.IndexOf(c);
        SocialLinks.Remove(c);
        _ = SaveLinksAsync(() => SocialLinks.Insert(i, c));
    }

    private readonly string? _origName, _origAbout;
    private static string N(string? s) => s ?? "";

    /// <summary>头像 / 横幅地址（后端给 URL，Mock 用本地资源）。</summary>
    public string AvatarUrl => _app.CurrentAccount.Avatar;
    public string BannerUrl => _app.CurrentAccount.Banner ?? "banner_profile_doodle.jpg";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }
    public EditProfileViewModel() : this(new AppServices()) { }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayNameRemaining))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string? DisplayName { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AboutRemaining))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string? About { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsNsfw { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool ContentVisible { get; set; }

    public int DisplayNameRemaining => MaxDisplayName - (DisplayName?.Length ?? 0);
    public int AboutRemaining => MaxAbout - (About?.Length ?? 0);

    [RelayCommand] private void ToggleNsfw() => IsNsfw = !IsNsfw;
    [RelayCommand] private void ToggleContentVisible() => ContentVisible = !ContentVisible;

    private bool IsDirty() => !IsSaving &&
        (N(DisplayName) != N(_origName) || N(About) != N(_origAbout) || IsNsfw || ContentVisible);

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private async System.Threading.Tasks.Task Save()
    {
        IsSaving = true;
        try
        {
            _app.CurrentAccount = await _app.Data.Accounts.UpdateProfileAsync(
                new Models.UpdateProfileRequest(DisplayName, About, IsNsfw, ContentVisible));
            _app.Nav.GoBack();
        }
        catch (System.Exception e) { _app.ReportError(e); }
        finally { IsSaving = false; }
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();
    [RelayCommand]
    private void AddSocialLink()
    {
        if (!CanAddSocialLink) { _app.Toast($"最多添加 {MaxSocialLinks} 个链接"); return; }
        _app.Sheets.Show(new SocialLinkSheetViewModel(_app, link =>
        {
            var chip = new SocialLinkChip(link);
            SocialLinks.Add(chip);
            _ = SaveLinksAsync(() => SocialLinks.Remove(chip));
        }));
    }

    [RelayCommand] private System.Threading.Tasks.Task EditBanner() => ChangeImageAsync("banner", "横幅已更新");
    [RelayCommand] private System.Threading.Tasks.Task EditAvatar() => ChangeImageAsync("avatar", "头像已更新");

    /// <summary>选择图片 → IComposeService.UploadMediaAsync → IAccountService.SetProfileImageAsync。</summary>
    private async System.Threading.Tasks.Task ChangeImageAsync(string kind, string done)
    {
        if (_app.MediaPicker is not { } picker) { _app.Toast("当前设备不支持选择文件"); return; }
        try
        {
            var picked = await picker.PickAsync(Services.MediaKind.Image);
            if (picked is null) return;
            await using (picked.Content)
            {
                var up = await _app.Data.Compose.UploadMediaAsync(picked.Content, picked.FileName, picked.ContentType);
                _app.CurrentAccount = await _app.Data.Accounts.SetProfileImageAsync(kind, up.Id);
            }
            OnPropertyChanged(nameof(AvatarUrl));
            OnPropertyChanged(nameof(BannerUrl));
            _app.Toast(done);
        }
        catch (System.Exception e) { _app.ReportError(e); }
    }
}
