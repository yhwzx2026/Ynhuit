using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Post;

/// <summary>
/// 仓库小卡的状态（帖子详情正文里的 GitHub/Gitee/GitLab 裸链接，2026-12-13）。
/// 紧凑横条、与引用帖子微卡一个量级：左侧平台小标识，中间 owner/repo 一行 +
/// 简介/star·语言小字一行，右侧外链箭头。不要大封面/多行详情/README 预览。
/// 元数据走 AppServices.RepoCards 缓存 + 在飞去重，详情页挂载时才拉；
/// 拉不到就只显示平台+owner/repo，照样能点（外部浏览器打开仓库页）。
/// </summary>
public sealed partial class RepoCardViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private bool _loadStarted;

    public RepoCardViewModel(AppServices app, RepoEmbed embed)
    {
        _app = app;
        Embed = embed;
        Metadata = app.RepoCards.Peek(embed);   // 缓存命中直接显示，不闪
        if (Metadata is not null) _loadStarted = true;
    }

    public RepoEmbed Embed { get; }
    public string Key => Embed.Key;
    public string PlatformName => Embed.PlatformName;
    public string BadgeText => Embed.BadgeText;
    public IBrush BadgeBrush => SolidColorBrush.Parse(Embed.BadgeColor);
    /// <summary>标题行：owner/repo。</summary>
    public string TitleText => Embed.FullName;

    /// <summary>公开 API 拉到的元数据（拉到前/拉不到为 null，小卡只显示平台+owner/repo）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description), nameof(HasDescription),
        nameof(StatsText), nameof(HasStats), nameof(HasSubLine), nameof(HasStars))]
    public partial RepoMetadata? Metadata { get; private set; }

    /// <summary>小字行左：简介（界面单行截断）。</summary>
    public string? Description => Metadata?.Description;
    public bool HasDescription => !string.IsNullOrEmpty(Description);
    /// <summary>小字行右：star 数 · 语言（能拿到才显示）。</summary>
    public string StatsText
    {
        get
        {
            var stars = Metadata?.Stars is { } s ? Format.Count((int)System.Math.Min(s, int.MaxValue)) : null;
            var lang = Metadata?.Language;
            return (stars, lang) switch
            {
                (not null, not null) => stars + " · " + lang,
                (not null, null) => stars,
                (null, not null) => lang,
                _ => "",
            };
        }
    }
    public bool HasStats => StatsText.Length > 0;
    /// <summary>有没有小字行（简介或 star/语言至少一样）；都没有时小卡只有标题行，更紧凑。</summary>
    public bool HasSubLine => HasDescription || HasStats;
    public bool HasStars => Metadata?.Stars is not null;

    /// <summary>触发拉取（详情页构造/正文更新时调）；重复调只拉一次，失败负缓存防轰炸。</summary>
    public void EnsureLoaded()
    {
        if (_loadStarted) return;
        _loadStarted = true;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        var meta = await _app.RepoCards.ResolveAsync(Embed);
        if (meta is not null) Metadata = meta;
    }

    /// <summary>点小卡：外部浏览器打开仓库页（走“打开链接”设置，与视频卡外部打开同款）。</summary>
    [RelayCommand]
    private void Open() => _app.OpenUrlExternal(Embed.CanonicalUrl); // 仓库已定义链接：原处理
}
