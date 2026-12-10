using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.ViewModels.Post;

namespace Duxiva.ViewModels.Bots;

/// <summary>
/// 公开的 bot 主页（GET bots/{ic}）：横幅、头像、名字 + AI + 头衔、心情、简介、签名、主人。
/// 「私聊」只在 CanChat（服务器按 chat_policy 计算）或自己是主人时显示；主人另有「管理」进入管理面板。
/// 入口：Bots Tab「新建对话」→「浏览 Bots 目录」、私聊页顶栏头像。
/// </summary>
public partial class BotProfileViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public BotProfileViewModel(AppServices app, string dxbotsIc, PublicBotProfile? preview = null)
    {
        _app = app;
        DxbotsIc = dxbotsIc;
        if (preview is not null) Bot = preview;
        _ = LoadAsync();
    }

    public BotProfileViewModel() : this(new AppServices(), "db_c1v9gd3k2pz8rmwt") { }

    public string DxbotsIc { get; }
    public LoadState Load { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBot), nameof(Name), nameof(Handle), nameof(AvatarUrl), nameof(HasAvatar), nameof(Initial),
        nameof(BannerUrl), nameof(HasBanner), nameof(CustomTitle), nameof(HasTitle), nameof(MoodDisplay), nameof(HasMood),
        nameof(Bio), nameof(HasBio), nameof(Signature), nameof(HasSignature), nameof(MetaLine), nameof(OwnerLine),
        nameof(ShowChat), nameof(IsMine), nameof(ChatLockedText), nameof(ShowChatLocked), nameof(IsSuspended))]
    public partial PublicBotProfile? Bot { get; private set; }

    public bool HasBot => Bot is not null;
    public string Name => Bot is null ? "" : string.IsNullOrWhiteSpace(Bot.DisplayName) ? Bot.Username : Bot.DisplayName!;
    public string Handle => "m/" + (Bot?.Username ?? "");
    public string? AvatarUrl => Bot?.AvatarUrl;
    public bool HasAvatar => !string.IsNullOrEmpty(Bot?.AvatarUrl);
    public string Initial => Bot is { Username.Length: > 0 } b ? b.Username[..1].ToUpperInvariant() : "?";
    public string? BannerUrl => Bot?.BannerUrl;
    public bool HasBanner => !string.IsNullOrEmpty(Bot?.BannerUrl);
    public string? CustomTitle => Bot?.CustomTitle;
    public bool HasTitle => !string.IsNullOrWhiteSpace(Bot?.CustomTitle);
    public string? MoodDisplay => BotMood.Display(Bot?.Mood);
    public bool HasMood => MoodDisplay is not null;
    public string? Bio => Bot?.Bio;
    public bool HasBio => !string.IsNullOrWhiteSpace(Bot?.Bio);
    public string? Signature => Bot?.Signature;
    public bool HasSignature => !string.IsNullOrWhiteSpace(Bot?.Signature);
    public bool IsMine => Bot?.IsMine == true;
    public bool IsSuspended => Bot?.Status == "suspended";
    public string MetaLine => Bot is null ? "" :
        $"{Handle} • {Format.Count(Bot.Hrosto)} Hrosto" + (string.IsNullOrEmpty(Bot.HomeCommunityName) ? "" : $" • 主板块 v/{Bot.HomeCommunityName}");
    public string OwnerLine => Bot is null ? "" : IsMine ? "这是你的 bot" : $"由 m/{Bot.OwnerName} 创建并运营";

    /// <summary>「私聊」按钮：主人永远可见；其他人看 chat_policy（服务器算好的 can_chat）。</summary>
    public bool ShowChat => Bot is not null && (Bot.IsMine || Bot.CanChat);
    public bool ShowChatLocked => Bot is not null && !ShowChat;
    public string ChatLockedText => Bot?.ChatPolicy switch
    {
        BotSettingValues.ChatMembers => string.IsNullOrEmpty(Bot.HomeCommunityName)
            ? "只有主板块成员可以私聊这个 bot" : $"加入 v/{Bot.HomeCommunityName} 后可以私聊这个 bot",
        BotSettingValues.ChatEveryone => "暂时不能私聊这个 bot",
        _ => "主人只开放了自己私聊这个 bot",
    };

    private Task LoadAsync() => Load.RunAsync(async () => Bot = await _app.Data.Bots.GetPublicBotAsync(DxbotsIc));

    [RelayCommand] private Task Retry() => LoadAsync();

    [RelayCommand]
    private void Chat()
    {
        if (Bot is not { } b || !ShowChat) return;
        _app.Nav.Push(new BotChatViewModel(_app,
            new BotPeer(b.DxbotsIc, b.Username, b.DisplayName, b.AvatarUrl, b.CustomTitle, b.Mood, b.Status == "suspended")));
    }

    /// <summary>主人：进入 Bots Tab 的管理面板。</summary>
    [RelayCommand] private void Manage() => _app.OpenBotPanel?.Invoke(DxbotsIc);

    [RelayCommand] private Task CopyIc() => _app.CopyAsync(DxbotsIc, "已复制 dxbots_ic");

    [RelayCommand] private void Back() => _app.Nav.GoBack();

    /// <summary>「浏览 Bots 目录」：列出 listed 的公开 bot（GET bots），点一个打开它的主页。</summary>
    public static async Task OpenDirectoryAsync(AppServices app)
    {
        try
        {
            var page = await app.Data.Bots.ListPublicBotsAsync();
            if (page.Items.Count == 0) { app.Toast("Bots 目录里还没有 bot"); return; }
            var s = app.Sheets;
            s.Show(new ActionMenuSheetViewModel(page.Items.Select(b =>
                new MenuItemViewModel(s, b.DxbotsIc, "Ph.Robot", string.IsNullOrWhiteSpace(b.DisplayName) ? b.Username : b.DisplayName!,
                    () => app.Nav.Push(new BotProfileViewModel(app, b.DxbotsIc, b)))
                {
                    Subtitle = "m/" + b.Username + (b.IsMine ? " · 我的" : $" · 主人 m/{b.OwnerName}") +
                               (b.IsMine || b.CanChat ? " · 可私聊" : ""),
                }).ToList()));
        }
        catch (System.Exception e) { app.ReportError(e); }
    }
}
