using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.Services.Data;
using Duxiva.ViewModels.Post;

namespace Duxiva.ViewModels.Bots;

/// <summary>token 列表的一行。</summary>
public sealed class BotTokenRowViewModel(BotToken t)
{
    public BotToken Token { get; } = t;
    public string Name => string.IsNullOrWhiteSpace(Token.Name) ? "未命名" : Token.Name;
    public string Meta => Token.Revoked ? "已吊销" :
        $"创建于 {Token.CreatedAt}" + (Token.LastUsedAt is { } u ? $" · 最近使用 {u}" : " · 尚未使用");
    public bool Revoked => Token.Revoked;
    public bool CanRevoke => !Token.Revoked;
    public double Opacity => Token.Revoked ? 0.45 : 1;
}

/// <summary>心情 emoji 预设。</summary>
public sealed partial class MoodEmojiOption(string emoji) : ObservableObject
{
    public string Emoji { get; } = emoji;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>心情自动清除：不清除 / 1 小时 / 4 小时 / 今天。</summary>
public sealed partial class MoodExpiryOption(string label, Func<DateTimeOffset, DateTimeOffset?> expiresAt) : ObservableObject
{
    public string Label { get; } = label;
    public Func<DateTimeOffset, DateTimeOffset?> ExpiresAt { get; } = expiresAt;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>
/// Bots Tab 里选中某个 bot 后的管理面板（取代原来的 设置 → 我的 Bots → 详情页）：
/// 横幅 + 头像 + 名字 + 头衔 + 心情；外观（头像、横幅）、个人主页签名、自定义头衔、自定义心情状态；
/// 主页资料（显示名、简介）、dxbots_ic、token（签发后明文只显示一次）、限制、暂停 / 恢复、注销。
/// 文字类改动统一由底部「保存」提交：显示名 / 简介 → PATCH me/bots/{ic}；其余 → PATCH me/bots/{ic}/profile。
/// </summary>
public partial class BotPanelViewModel : ViewModelBase
{
    public const int MaxDisplayName = 30;
    public const int MaxBio = 200;
    public const int MaxSignature = BotProfileRules.MaxSignature;
    public const int MaxTitle = BotProfileRules.MaxCustomTitle;
    public const int MaxMoodText = BotProfileRules.MaxMoodText;

    public static readonly IReadOnlyList<string> EmojiPresets = ["⚡", "☕", "⭐", "🤖", "💤", "🔥", "🎮", "📚", "🎉", "❤️"];

    private readonly AppServices _app;
    private readonly Action _changed;
    private readonly Action<string> _deleted;
    private string _origName = "", _origBio = "", _origSignature = "", _origTitle = "", _origEmoji = "", _origMoodText = "";
    private string? _origExpiresAt;

    public BotPanelViewModel(AppServices app, BotInfo bot, Action changed, Action<string> deleted)
    {
        _app = app;
        _changed = changed;
        _deleted = deleted;
        EmojiOptions = EmojiPresets.Select(e => new MoodEmojiOption(e)).ToList();
        ExpiryOptions =
        [
            new("不清除", _ => null),
            new("1 小时", n => n.AddHours(1)),
            new("4 小时", n => n.AddHours(4)),
            new("今天", n => new DateTimeOffset(n.Date.AddDays(1).AddSeconds(-1), n.Offset)),
        ];
        Bot = bot;
        Settings = new BotSettingsViewModel(app, bot.DxbotsIc, RecomputeDirty);
        ResetFields();
        _ = LoadTokensAsync();
    }

    public BotPanelViewModel() : this(new AppServices(), new BotInfo { Username = "aoc_helper", DxbotsIc = "db_k7d2qx4mvz6p3hna" }, () => { }, _ => { }) { }

    /// <summary>「行为与权限」分组（GET / PATCH me/bots/{ic}/settings），改动并入同一个保存条。</summary>
    public BotSettingsViewModel Settings { get; }

    /// <summary>刚注册完：顶部提示。</summary>
    [ObservableProperty] public partial bool JustCreated { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Handle), nameof(AvatarUrl), nameof(HasAvatar), nameof(Initial), nameof(Ic),
        nameof(BannerUrl), nameof(HasBanner), nameof(SavedTitle), nameof(HasSavedTitle), nameof(MoodDisplay), nameof(HasMood),
        nameof(IsSuspended), nameof(IsRunning), nameof(StatusText), nameof(LimitsText), nameof(HrostoText), nameof(MoodExpiryNote))]
    public partial BotInfo Bot { get; private set; }

    public string Name => string.IsNullOrWhiteSpace(Bot.DisplayName) ? Bot.Username : Bot.DisplayName!;
    public string Handle => "m/" + Bot.Username;
    public string? AvatarUrl => Bot.AvatarUrl;
    public bool HasAvatar => !string.IsNullOrEmpty(Bot.AvatarUrl);
    public string Initial => Bot.Username.Length == 0 ? "?" : Bot.Username[..1].ToUpperInvariant();
    public string Ic => Bot.DxbotsIc;
    public string? BannerUrl => Bot.BannerUrl;
    public bool HasBanner => !string.IsNullOrEmpty(Bot.BannerUrl);
    public string? SavedTitle => Bot.CustomTitle;
    public bool HasSavedTitle => !string.IsNullOrWhiteSpace(Bot.CustomTitle);
    public string? MoodDisplay => BotMood.Display(Bot.Mood);
    public bool HasMood => MoodDisplay is not null;
    public bool IsSuspended => Bot.IsSuspended;
    public bool IsRunning => !Bot.IsSuspended;
    public string StatusText => Bot.IsSuspended ? "已暂停，bot 的所有请求都会被拒绝" : "运行中，关闭即可暂停";
    public string LimitsText => $"每分钟 {Bot.Limits.RequestsPerMinute} 次请求 · 同时 {Bot.Limits.MaxInflight} 个 · 每小时 5 帖 / 30 评论";
    public string HrostoText => $"{Format.Count(Bot.Hrosto)} Hrosto";
    public string IcHeader => BotRules.IcHeader;
    public string NotAllowedText => "bot 不能" + string.Join("、", BotRules.NotAllowed) + "。";

    // ---- 可编辑字段 ----
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DisplayNameRemaining))] public partial string? DisplayName { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(BioRemaining))] public partial string? Bio { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SignatureRemaining))] public partial string? Signature { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TitleRemaining), nameof(TitlePreview), nameof(HasTitlePreview))] public partial string? CustomTitle { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MoodTextRemaining), nameof(MoodPreview), nameof(CanClearMood))] public partial string? MoodText { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MoodPreview), nameof(CanClearMood))] public partial string? MoodEmoji { get; set; }

    /// <summary>null = 沿用已保存的过期时间（没动过过期选项）。</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MoodExpiryNote))] public partial MoodExpiryOption? SelectedExpiry { get; private set; }

    public IReadOnlyList<MoodEmojiOption> EmojiOptions { get; }
    public IReadOnlyList<MoodExpiryOption> ExpiryOptions { get; }

    public int DisplayNameRemaining => MaxDisplayName - (DisplayName?.Length ?? 0);
    public int BioRemaining => MaxBio - (Bio?.Length ?? 0);
    public string SignatureRemaining => $"{Signature?.Length ?? 0} / {MaxSignature}";
    public string TitleRemaining => $"{CustomTitle?.Length ?? 0} / {MaxTitle}";
    public string MoodTextRemaining => $"{MoodText?.Length ?? 0} / {MaxMoodText}";
    public string? TitlePreview => string.IsNullOrWhiteSpace(CustomTitle) ? null : CustomTitle.Trim();
    public bool HasTitlePreview => TitlePreview is not null;
    public string MoodPreview => BotMood.Display(new BotMood { Emoji = MoodEmoji, Text = MoodText }) ?? "未设置心情";
    public bool CanClearMood => !string.IsNullOrWhiteSpace(MoodEmoji) || !string.IsNullOrWhiteSpace(MoodText);

    public string? MoodExpiryNote => SelectedExpiry is null && BotTime.Parse(_origExpiresAt) is not null && Bot.Mood is not null
        ? $"当前心情将在 {BotTime.Stamp(_origExpiresAt)} 自动清除" : null;

    [ObservableProperty] public partial bool IsDirty { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsBusy { get; private set; }

    private static string N(string? s) => (s ?? "").Trim();

    private bool NameDirty => N(DisplayName) != _origName || N(Bio) != _origBio;
    private bool ProfileDirty => N(Signature) != _origSignature || N(CustomTitle) != _origTitle ||
                                 N(MoodEmoji) != _origEmoji || N(MoodText) != _origMoodText || SelectedExpiry is not null;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(DisplayName) or nameof(Bio) or nameof(Signature) or nameof(CustomTitle)
            or nameof(MoodEmoji) or nameof(MoodText) or nameof(SelectedExpiry))
        {
            RecomputeDirty();
            if (e.PropertyName == nameof(MoodEmoji))
                foreach (var o in EmojiOptions) o.IsSelected = o.Emoji == MoodEmoji;
        }
    }

    private void RecomputeDirty()
    {
        IsDirty = NameDirty || ProfileDirty || (Settings?.IsDirty ?? false);
        SaveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SaveHint));
    }

    /// <summary>保存条左侧文字：设置不完整时提示原因。</summary>
    public string SaveHint => Settings is { IsDirty: true, IsValid: false } ? "请先选择主板块" : "有未保存的改动";

    private void ResetFields()
    {
        _origName = N(Bot.DisplayName); _origBio = N(Bot.Bio);
        _origSignature = N(Bot.Signature); _origTitle = N(Bot.CustomTitle);
        var mood = Bot.Mood is { IsExpired: false } m ? m : null;
        _origEmoji = N(mood?.Emoji); _origMoodText = N(mood?.Text); _origExpiresAt = mood?.ExpiresAt;
        DisplayName = Bot.DisplayName; Bio = Bot.Bio; Signature = Bot.Signature; CustomTitle = Bot.CustomTitle;
        MoodEmoji = mood?.Emoji; MoodText = mood?.Text;
        SetExpiry(null);
        RecomputeDirty();
        OnPropertyChanged(nameof(MoodExpiryNote));
    }

    private void SetExpiry(MoodExpiryOption? o)
    {
        foreach (var x in ExpiryOptions) x.IsSelected = x == o;
        if (o is null && _origExpiresAt is null) ExpiryOptions[0].IsSelected = true;
        SelectedExpiry = o;
    }

    [RelayCommand] private void PickEmoji(MoodEmojiOption o) => MoodEmoji = MoodEmoji == o.Emoji ? null : o.Emoji;
    [RelayCommand] private void PickExpiry(MoodExpiryOption o) => SetExpiry(o);

    [RelayCommand]
    private void ClearMood()
    {
        MoodEmoji = null;
        MoodText = null;
    }

    [RelayCommand]
    private void Reset()
    {
        Settings.Reset();
        ResetFields();
    }

    private bool CanSave() => IsDirty && !IsBusy && Settings.IsValid;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        IsBusy = true;
        var settingsOnly = !NameDirty && !ProfileDirty;
        try
        {
            if (NameDirty)
                Bot = await _app.Data.Bots.UpdateBotAsync(Bot.DxbotsIc, new UpdateBotRequest(N(DisplayName), N(Bio), null));
            if (ProfileDirty)
            {
                var req = new UpdateBotProfileRequest();
                if (N(Signature) != _origSignature) req.Signature = N(Signature);
                if (N(CustomTitle) != _origTitle) req.CustomTitle = N(CustomTitle);
                if (N(MoodEmoji) != _origEmoji || N(MoodText) != _origMoodText || SelectedExpiry is not null)
                {
                    if (!CanClearMood) req.ClearMood = true;
                    else req.Mood = new BotMood
                    {
                        Emoji = N(MoodEmoji), Text = N(MoodText),
                        ExpiresAt = SelectedExpiry is null ? _origExpiresAt : SelectedExpiry.ExpiresAt(DateTimeOffset.Now)?.ToString("o"),
                    };
                }
                Bot = await _app.Data.Bots.UpdateBotProfileAsync(Bot.DxbotsIc, req);
            }
            if (Settings.IsDirty)
                Settings.Apply(await _app.Data.Bots.UpdateBotSettingsAsync(Bot.DxbotsIc, Settings.BuildRequest()));
            ResetFields();
            _changed();
            _app.Toast(settingsOnly ? "已保存行为与权限" : "已保存");
        }
        catch (ApiException e) when (e.StatusCode == 400) { _app.Toast(e.Message); }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsBusy = false; }
    }

    // ---- 外观：头像 / 横幅（选中即保存） ----
    [RelayCommand] private void ChangeAvatar() => OpenImagePicker(BotImageKind.Avatar);
    [RelayCommand] private void ChangeBanner() => OpenImagePicker(BotImageKind.Banner);

    private void OpenImagePicker(BotImageKind kind) =>
        _app.Sheets.Show(new BotImagePickerSheetViewModel(_app, kind, kind == BotImageKind.Avatar ? Bot.AvatarUrl : Bot.BannerUrl,
            url => ApplyImageAsync(kind, url)));

    private async Task ApplyImageAsync(BotImageKind kind, string url)
    {
        try
        {
            var req = kind == BotImageKind.Avatar ? new UpdateBotProfileRequest { AvatarUrl = url } : new UpdateBotProfileRequest { BannerUrl = url };
            var updated = await _app.Data.Bots.UpdateBotProfileAsync(Bot.DxbotsIc, req);
            // 只换图片，不覆盖用户正在编辑的文字
            Bot.AvatarUrl = updated.AvatarUrl;
            Bot.BannerUrl = updated.BannerUrl;
            OnPropertyChanged(nameof(Bot));
            OnPropertyChanged(nameof(AvatarUrl)); OnPropertyChanged(nameof(HasAvatar));
            OnPropertyChanged(nameof(BannerUrl)); OnPropertyChanged(nameof(HasBanner));
            _changed();
            _app.Toast(kind == BotImageKind.Avatar ? "头像已更新" : "主页横幅已更新");
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    [RelayCommand] private Task CopyIc() => _app.CopyAsync(Bot.DxbotsIc, "已复制 dxbots_ic");

    // ---- token ----
    public ObservableCollection<BotTokenRowViewModel> Tokens { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewToken))]
    public partial string? NewToken { get; private set; }

    public bool HasNewToken => !string.IsNullOrEmpty(NewToken);
    public bool HasNoTokens => Tokens.Count == 0;

    private async Task LoadTokensAsync()
    {
        try
        {
            var list = await _app.Data.Bots.GetTokensAsync(Bot.DxbotsIc);
            Tokens.Clear();
            foreach (var t in list) Tokens.Add(new BotTokenRowViewModel(t));
        }
        catch (Exception e) { _app.ReportError(e); }
        OnPropertyChanged(nameof(HasNoTokens));
    }

    /// <summary>重新签发：新 token 明文只显示一次（旧 token 仍有效，需要时单独吊销）。</summary>
    [RelayCommand]
    private async Task IssueToken()
    {
        try
        {
            var t = await _app.Data.Bots.IssueTokenAsync(Bot.DxbotsIc, $"token {Tokens.Count + 1}");
            NewToken = t.Token;
            await LoadTokensAsync();
        }
        catch (ApiException e) when (e.StatusCode == 403) { _app.Toast(e.Message); }
        catch (Exception e) { _app.ReportError(e); }
    }

    [RelayCommand] private Task CopyToken() => NewToken is { } t ? _app.CopyAsync(t, "已复制 token") : Task.CompletedTask;
    [RelayCommand] private void DismissToken() => NewToken = null;

    [RelayCommand]
    private void RevokeToken(BotTokenRowViewModel row)
    {
        var s = _app.Sheets;
        s.Show(new ActionMenuSheetViewModel(
        [
            new(s, "revoke", "Ph.XCircle", $"吊销「{row.Name}」", () => _ = RevokeAsync(row))
            {
                Subtitle = "立即生效，用这个 token 的程序会马上无法调用",
            },
        ]));
    }

    private async Task RevokeAsync(BotTokenRowViewModel row)
    {
        try
        {
            await _app.Data.Bots.RevokeTokenAsync(Bot.DxbotsIc, row.Token.Id);
            await LoadTokensAsync();
            _app.Toast("token 已吊销");
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    // ---- 状态 ----
    [RelayCommand]
    private async Task ToggleStatus()
    {
        try
        {
            var updated = await _app.Data.Bots.SetBotStatusAsync(Bot.DxbotsIc, Bot.IsSuspended ? "active" : "suspended");
            Bot.Status = updated.Status;
            OnPropertyChanged(nameof(Bot));
            OnPropertyChanged(nameof(IsSuspended)); OnPropertyChanged(nameof(IsRunning)); OnPropertyChanged(nameof(StatusText));
            _changed();
            _app.Toast(Bot.IsSuspended ? "bot 已暂停" : "bot 已恢复运行");
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    /// <summary>和这个 bot 私聊。</summary>
    [RelayCommand]
    private void Chat() => _app.Nav.Push(new BotChatViewModel(_app, BotPeer.From(Bot), _changed));

    [RelayCommand]
    private void Delete()
    {
        var s = _app.Sheets;
        s.Show(new ActionMenuSheetViewModel(
        [
            new(s, "delete", "Ph.Trash", $"注销 {Handle}", () => _ = DeleteAsync())
            {
                Subtitle = "吊销全部 token；用户名不会释放，已发的内容保留",
            },
        ]));
    }

    private async Task DeleteAsync()
    {
        try
        {
            await _app.Data.Bots.DeleteBotAsync(Bot.DxbotsIc);
            _deleted(Bot.DxbotsIc);
            _app.Toast("bot 已注销");
        }
        catch (Exception e) { _app.ReportError(e); }
    }
}
