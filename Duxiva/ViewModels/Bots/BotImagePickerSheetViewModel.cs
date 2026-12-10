using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Bots;

public enum BotImageKind { Avatar, Banner }

public sealed record BotImagePreset(string Url, bool IsSelected);

/// <summary>
/// 换头像 / 换横幅：预设图片网格 + 「从相册选择」（IMediaPicker → IComposeService.UploadMediaAsync）。
/// 选中后关闭弹窗，回调图片地址（预设是本地文件名，上传后是服务器返回的 url）。
/// </summary>
public partial class BotImagePickerSheetViewModel : ViewModelBase
{
    public static readonly IReadOnlyList<string> AvatarPresets =
    [
        "aoc_icon.png", "icon_vibecoding.png", "icon_classicwow.png", "icon_fittheword.png",
        "icon_onlinefriend.png", "icon_twentiesindia.png", "avatar_coderroring.png", "avatar_timcorin.png",
    ];

    public static readonly IReadOnlyList<string> BannerPresets =
    [
        "aoc_banner.jpg", "banner_profile_doodle.jpg", "banner_default.png", "video_frame1.jpg", "video_frame2.jpg", "post_pcbuild.jpg",
    ];

    private readonly AppServices _app;
    private readonly Func<string, Task> _picked;

    public BotImagePickerSheetViewModel(AppServices app, BotImageKind kind, string? current, Func<string, Task> picked)
    {
        _app = app;
        _picked = picked;
        Kind = kind;
        Presets = (kind == BotImageKind.Avatar ? AvatarPresets : BannerPresets)
            .Select(u => new BotImagePreset(u, string.Equals(u, current, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    public BotImagePickerSheetViewModel() : this(new AppServices(), BotImageKind.Avatar, null, _ => Task.CompletedTask) { }

    public BotImageKind Kind { get; }
    public bool IsAvatar => Kind == BotImageKind.Avatar;
    public bool IsBanner => Kind == BotImageKind.Banner;
    public string Title => IsAvatar ? "更换头像" : "更换主页横幅";
    public IReadOnlyList<BotImagePreset> Presets { get; }
    public bool CanPickFromDevice => _app.MediaPicker is not null;

    [RelayCommand]
    private async Task Pick(BotImagePreset preset)
    {
        _app.Sheets.Close();
        await _picked(preset.Url);
    }

    [RelayCommand]
    private async Task FromDevice()
    {
        if (_app.MediaPicker is not { } picker) { _app.Toast("当前设备不支持选择文件"); return; }
        try
        {
            var picked = await picker.PickAsync(MediaKind.Image);
            if (picked is null) return;
            string url;
            await using (picked.Content)
                url = (await _app.Data.Compose.UploadMediaAsync(picked.Content, picked.FileName, picked.ContentType)).Url;
            _app.Sheets.Close();
            await _picked(url);
        }
        catch (Exception e) { _app.ReportError(e); }
    }
}
