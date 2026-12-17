using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;
using Ynhuit.Services.Data;

namespace Ynhuit.ViewModels.Profile;

/// <summary>
/// 编辑个人资料。跟随全局主题（2026-12-13 按 参考客户端 深色编辑页改版，深底大圆角输入框；
/// 不再固定浅色）。云湖字段：头像 edit-avatar proto、昵称 edit-nickname proto、
/// 个性签名/性别(1男2女3其他)/生日(Unix 秒)/所在地(省市区+locationCode) 走 save-user-data；
/// 预填走 GetMeAsync（user/info + get-user-data 合并）。
/// 社交媒体链接不走独立存储：追加在个性签名所有文字最后（一行一条裸 URL，BioSocialLinks），
/// 随 introduction 一起保存，主页展示时解析成小按钮卡片。
/// 横幅/成人标记/内容可见性云湖没有对应字段：云湖模式隐藏入口并明示暂未开放，不假保存。
/// </summary>
public partial class EditProfileViewModel : ViewModelBase
{
    public const int MaxDisplayName = 90;
    public const int MaxAbout = 200;

    private readonly AppServices _app;
    private bool _loaded;

    public EditProfileViewModel(AppServices app)
    {
        _app = app;
        SocialLinks.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(AboutRemaining));
            OnPropertyChanged(nameof(CanAddSocialLink));
            SaveCommand.NotifyCanExecuteChanged();
        };
        ApplyAccount(app.CurrentAccount);
        foreach (var p in ChinaRegions.Load()) Provinces.Add(p.Name);
        ApplyRegionSelection(app.CurrentAccount);
        _ = LoadAsync();
    }

    public bool IsYunhu => AppConfig.Current.UseYunhu;

    /// <summary>进页拉一次真资料预填（昵称/头像/签名/性别/生日/所在地）；拉不到保留现有显示。</summary>
    private async System.Threading.Tasks.Task LoadAsync()
    {
        try
        {
            var me = await _app.Data.Accounts.GetMeAsync();
            _app.CurrentAccount = me;
            if (!_loaded && !IsDirty()) { ApplyAccount(me); ApplyRegionSelection(me); }
            _loaded = true;
        }
        catch { /* 预填失败不挡编辑，保存时服务端仍会校验 */ }
    }

    private void ApplyAccount(Models.AccountInfo a)
    {
        _origName = DisplayName = a.DisplayName ?? a.Name;
        // 简介拆正文 + 末尾社交链接行；旧独立存储的链接（Mock/原生）并进来，保存时统一写回简介末尾
        var (body, links) = BioSocialLinks.Parse(a.About);
        foreach (var l in a.SocialLinks)
            if (!links.Any(x => string.Equals(x.Url, l.Url, System.StringComparison.OrdinalIgnoreCase))) links.Add(l);
        About = body;
        SocialLinks.Clear();
        foreach (var l in links) SocialLinks.Add(new SocialLinkChip(l));
        _origAbout = ComposedAbout;
        AvatarUrl = a.Avatar;
        BannerUrl = a.Banner ?? (IsYunhu ? null : "banner_profile_doodle.jpg"); // 云湖无横幅字段：深色空横幅区，不放涂鸦占位
        _origGender = Gender = a.Gender is >= 1 and <= 3 ? a.Gender : null;
        _origBirthday = Birthday = a.Birthday is > 0
            ? DateTimeOffset.FromUnixTimeSeconds(a.Birthday.Value)
            : null;
        OnPropertyChanged(nameof(HasAvatar));
        SaveCommand.NotifyCanExecuteChanged();
    }

    private void ApplyRegionSelection(Models.AccountInfo a)
    {
        var (p, c, d) = ChinaRegions.Resolve(a.Province, a.City, a.District, a.LocationCode);
        _applyingRegion = true;
        SelectedProvinceIndex = p;
        RefreshCities();
        SelectedCityIndex = c;
        RefreshDistricts();
        SelectedDistrictIndex = d;
        _applyingRegion = false;
        _origRegion = RegionTuple();
        OnPropertyChanged(nameof(LocationText));
        SaveCommand.NotifyCanExecuteChanged();
    }

    // ---- 社交链接（最多 5 个）：存在简介末尾，增删只改本地，点保存随 introduction 一起落服务端 ----
    public const int MaxSocialLinks = 5;
    public ObservableCollection<SocialLinkChip> SocialLinks { get; } = new();
    public bool CanAddSocialLink => SocialLinks.Count < MaxSocialLinks;

    /// <summary>完整简介 = 正文 + 末尾链接行（保存 introduction 的真值）。</summary>
    public string ComposedAbout => BioSocialLinks.Compose(About, SocialLinks.Select(c => c.Link));

    [RelayCommand]
    private void RemoveSocialLink(SocialLinkChip c) => SocialLinks.Remove(c);

    private string? _origName, _origAbout;
    private int? _origGender;
    private DateTimeOffset? _origBirthday;
    private (string, string, string, string) _origRegion = ("", "", "", "");
    private static string N(string? s) => s ?? "";

    [ObservableProperty] public partial string? AvatarUrl { get; private set; }
    [ObservableProperty] public partial string? BannerUrl { get; private set; }
    public bool HasAvatar => !string.IsNullOrWhiteSpace(AvatarUrl) && AvatarUrl != "avatar_me.png";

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

    /// <summary>性别：1-男 2-女 3-其他（Murexide user.proto ProfileInfo 注释）；null=未设置。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGenderMale), nameof(IsGenderFemale), nameof(IsGenderOther))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial int? Gender { get; set; }
    public bool IsGenderMale => Gender == 1;
    public bool IsGenderFemale => Gender == 2;
    public bool IsGenderOther => Gender == 3;
    [RelayCommand] private void GenderMale() => Gender = 1;
    [RelayCommand] private void GenderFemale() => Gender = 2;
    [RelayCommand] private void GenderOther() => Gender = 3;

    /// <summary>生日（UTC 日期；保存时转 Unix 秒零点，与 Murexide DatePicker 毫秒/1000 一致）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial DateTimeOffset? Birthday { get; set; }

    // ---- 所在地：省/市/区三级选择（ChinaRegions 离线数据） ----
    public ObservableCollection<string> Provinces { get; } = new();
    public ObservableCollection<string> Cities { get; } = new();
    public ObservableCollection<string> Districts { get; } = new();
    private bool _applyingRegion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial int SelectedProvinceIndex { get; set; } = -1;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial int SelectedCityIndex { get; set; } = -1;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial int SelectedDistrictIndex { get; set; } = -1;

    partial void OnSelectedProvinceIndexChanged(int value)
    {
        if (_applyingRegion) return;
        RefreshCities();
        SelectedCityIndex = Cities.Count > 0 ? 0 : -1;
    }
    partial void OnSelectedCityIndexChanged(int value)
    {
        if (_applyingRegion) return;
        RefreshDistricts();
        SelectedDistrictIndex = Districts.Count > 0 ? 0 : -1;
    }

    private void RefreshCities()
    {
        Cities.Clear();
        var regions = ChinaRegions.Load();
        if (SelectedProvinceIndex >= 0 && SelectedProvinceIndex < regions.Count)
            foreach (var c in regions[SelectedProvinceIndex].Cities) Cities.Add(c.Name);
    }
    private void RefreshDistricts()
    {
        Districts.Clear();
        var regions = ChinaRegions.Load();
        if (SelectedProvinceIndex >= 0 && SelectedProvinceIndex < regions.Count &&
            SelectedCityIndex >= 0 && SelectedCityIndex < regions[SelectedProvinceIndex].Cities.Count)
            foreach (var d in regions[SelectedProvinceIndex].Cities[SelectedCityIndex].Districts) Districts.Add(d.Name);
    }

    private (string Province, string City, string District, string Code) RegionTuple()
    {
        var regions = ChinaRegions.Load();
        if (SelectedProvinceIndex < 0 || SelectedProvinceIndex >= regions.Count) return ("", "", "", "");
        var p = regions[SelectedProvinceIndex];
        if (SelectedCityIndex < 0 || SelectedCityIndex >= p.Cities.Count) return (p.Name, "", "", p.Code);
        var c = p.Cities[SelectedCityIndex];
        if (SelectedDistrictIndex < 0 || SelectedDistrictIndex >= c.Districts.Count) return (p.Name, c.Name, "", c.Code);
        var d = c.Districts[SelectedDistrictIndex];
        return (p.Name, c.Name, d.Name, d.Code);
    }

    public string LocationText
    {
        get
        {
            var (p, c, d, _) = RegionTuple();
            var parts = new[] { p, c, d }.Where(s => s.Length > 0);
            var text = string.Join(" · ", parts);
            return text.Length > 0 ? text : "请选择所在地";
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsNsfw { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool ContentVisible { get; set; }

    public int DisplayNameRemaining => MaxDisplayName - (DisplayName?.Length ?? 0);
    public int AboutRemaining => MaxAbout - ComposedAbout.Length;

    [RelayCommand] private void ToggleNsfw() => IsNsfw = !IsNsfw;
    [RelayCommand] private void ToggleContentVisible() => ContentVisible = !ContentVisible;

    private bool IsDirty() => !IsSaving &&
        (N(DisplayName) != N(_origName) || ComposedAbout != N(_origAbout) ||
         Gender != _origGender || Birthday?.Date != _origBirthday?.Date ||
         RegionTuple() != _origRegion || IsNsfw || ContentVisible);

    [RelayCommand(CanExecute = nameof(IsDirty))]
    private async System.Threading.Tasks.Task Save()
    {
        IsSaving = true;
        try
        {
            var (province, city, district, code) = RegionTuple();
            var regionChanged = (province, city, district, code) != _origRegion;
            _app.CurrentAccount = await _app.Data.Accounts.UpdateProfileAsync(
                new Models.UpdateProfileRequest(
                    N(DisplayName) != N(_origName) ? DisplayName?.Trim() : null,
                    ComposedAbout != N(_origAbout) ? ComposedAbout : null,
                    IsNsfw, ContentVisible)
                {
                    Gender = Gender != _origGender ? Gender : null,
                    Birthday = Birthday?.Date != _origBirthday?.Date && Birthday is { } b
                        ? new DateTimeOffset(b.Date, TimeSpan.Zero).ToUnixTimeSeconds()
                        : null,
                    Province = regionChanged ? province : null,
                    City = regionChanged ? city : null,
                    District = regionChanged ? district : null,
                    LocationCode = regionChanged ? code : null,
                });
            _app.Toast("资料已保存");
            _app.Nav.GoBack();
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsSaving = false; }
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();
    [RelayCommand]
    private void AddSocialLink()
    {
        if (!CanAddSocialLink) { _app.Toast($"最多添加 {MaxSocialLinks} 个链接"); return; }
        _app.Sheets.Show(new SocialLinkSheetViewModel(_app, link =>
        {
            if (SocialLinks.Any(c => string.Equals(c.Link.Url, link.Url, System.StringComparison.OrdinalIgnoreCase)))
            { _app.Toast("这个链接已经添加过了"); return; }
            SocialLinks.Add(new SocialLinkChip(link));
        }));
    }

    [RelayCommand] private System.Threading.Tasks.Task EditBanner() => ChangeImageAsync("banner", "横幅已更新");
    [RelayCommand] private System.Threading.Tasks.Task EditAvatar() => ChangeImageAsync("avatar", "头像已更新");

    /// <summary>选择图片 → UploadMediaAsync（云湖图床，Id=完整 URL）→ SetProfileImageAsync（edit-avatar proto）。</summary>
    private async System.Threading.Tasks.Task ChangeImageAsync(string kind, string done)
    {
        if (_app.MediaPicker is not { } picker) { _app.Toast("当前设备不支持选择文件"); return; }
        try
        {
            var picked = await picker.PickAsync(MediaKind.Image);
            if (picked is null) return;
            await using (picked.Content)
            {
                var up = await _app.Data.Compose.UploadMediaAsync(picked.Content, picked.FileName, picked.ContentType);
                _app.CurrentAccount = await _app.Data.Accounts.SetProfileImageAsync(kind, up.Id);
            }
            AvatarUrl = _app.CurrentAccount.Avatar;
            BannerUrl = _app.CurrentAccount.Banner ?? BannerUrl;
            OnPropertyChanged(nameof(HasAvatar));
            _app.Toast(done);
        }
        catch (Exception e) { _app.ReportError(e); }
    }
}
