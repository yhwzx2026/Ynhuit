using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Profile;

public sealed record SocialPlatform(string Id, string Name, string Color, string Prefix, string Placeholder)
{
    public string Initial => Name[..1];
    public Avalonia.Media.IBrush Brush { get; } = Avalonia.Media.SolidColorBrush.Parse(Color);
    public bool IsCustom => Id == "custom";
}

/// <summary>
/// 「添加社交媒体链接」：第一步选平台，第二步填用户名（自定义网址还要填显示名称）。
/// 保存由调用方（EditProfileViewModel）整组提交 IAccountService.SetSocialLinksAsync。
/// </summary>
public partial class SocialLinkSheetViewModel : ViewModelBase
{
    public static IReadOnlyList<SocialPlatform> Platforms { get; } =
    [
        new("instagram", "Instagram", "#E1306C", "https://instagram.com/", "用户名"),
        new("x", "X", "#000000", "https://x.com/", "用户名"),
        new("youtube", "YouTube", "#FF0000", "https://youtube.com/@", "频道名"),
        new("tiktok", "TikTok", "#25F4EE", "https://tiktok.com/@", "用户名"),
        new("discord", "Discord", "#5865F2", "https://discord.gg/", "邀请码"),
        new("twitch", "Twitch", "#9146FF", "https://twitch.tv/", "用户名"),
        new("facebook", "Facebook", "#1877F2", "https://facebook.com/", "用户名"),
        new("github", "GitHub", "#6E7681", "https://github.com/", "用户名"),
        new("custom", "自定义网址", "#3A4448", "", "https://"),
    ];

    private readonly AppServices _app;
    private readonly Action<SocialLink> _add;

    public SocialLinkSheetViewModel(AppServices app, Action<SocialLink> add)
    {
        _app = app;
        _add = add;
    }

    public SocialLinkSheetViewModel() : this(new AppServices(), _ => { }) { }

    IReadOnlyList<SocialPlatform> AllPlatforms => Platforms;
    public IReadOnlyList<SocialPlatform> Items => Platforms;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPicking), nameof(IsEditing), nameof(Title))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial SocialPlatform? Platform { get; private set; }

    public bool IsPicking => Platform is null;
    public bool IsEditing => Platform is not null;
    public string Title => Platform is null ? "添加社交媒体链接" : Platform.Name;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string? Value { get; set; }

    [ObservableProperty] public partial string? Label { get; set; }

    [RelayCommand] private void Pick(SocialPlatform p) { Platform = p; Value = null; Label = null; }
    [RelayCommand] private void Back() => Platform = null;

    private bool CanSave => Platform is not null && !string.IsNullOrWhiteSpace(Value);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        var p = Platform!;
        var v = Value!.Trim().TrimStart('@');
        var url = p.IsCustom ? (v.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? v : "https://" + v) : p.Prefix + v;
        _app.Sheets.Close();
        // 新格式 &[文字说明](链接)：平台链接说明用平台名，自定义用填的显示名称（没填用域名/网址）
        _add(new SocialLink { Platform = p.Id, Label = p.IsCustom ? (string.IsNullOrWhiteSpace(Label) ? BioSocialLinks.FromUrl(url).Label : Label.Trim()) : p.Name, Url = url });
    }

    [RelayCommand] private void Close() => _app.Sheets.Close();
}

/// <summary>编辑资料页上已添加的链接。</summary>
public sealed class SocialLinkChip(SocialLink link)
{
    public SocialLink Link { get; } = link;
    public string Label => Link.Label;
    private SocialPlatform P { get; } = System.Linq.Enumerable.FirstOrDefault(SocialLinkSheetViewModel.Platforms, x => x.Id == link.Platform)
                                        ?? SocialLinkSheetViewModel.Platforms[^1];
    public Avalonia.Media.IBrush Brush => P.Brush;
    public string Initial => P.Initial;
}
