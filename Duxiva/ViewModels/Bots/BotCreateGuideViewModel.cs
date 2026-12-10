using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.Services.Data;

namespace Duxiva.ViewModels.Bots;

/// <summary>
/// 创建 bot 向导（左栏 ➕ / 私聊列表「添加机器人」）：
/// ① 名称和用户名 → ② 头像 → ③ 简介和签名 → ④ 确认 → 创建，⑤ 只显示一次的 dxbots_ic 和 token（复制按钮）。
/// 校验规则沿用原「注册新 bot」页：用户名 3–20 位字母、数字、_ 或 -，与真人共用命名空间（409），每人最多 5 个（403）。
/// </summary>
public partial class BotCreateGuideViewModel : ViewModelBase, IBackHandler
{
    public const int MaxDisplayName = 30;
    public const int MaxBio = 200;
    public const int MaxSignature = BotProfileRules.MaxSignature;
    private const int LastInputStep = 3;
    private static readonly Regex UsernameRe = new("^[A-Za-z0-9_-]{3,20}$");

    private readonly AppServices _app;
    private readonly Action<BotInfo> _created;
    private BotInfo? _bot;

    public BotCreateGuideViewModel(AppServices app, Action<BotInfo> created)
    {
        _app = app;
        _created = created;
        AvatarOptions = BotImagePickerSheetViewModel.AvatarPresets.Select(u => new BotAvatarChoice(u)).ToList();
    }

    public BotCreateGuideViewModel() : this(new AppServices(), _ => { }) { }

    public IReadOnlyList<BotAvatarChoice> AvatarOptions { get; }
    public string NotAllowedText => "bot 不能" + string.Join("、", BotRules.NotAllowed) + "。";

    // ---- 步骤 ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStepName), nameof(IsStepAvatar), nameof(IsStepAbout), nameof(IsStepConfirm), nameof(IsStepDone),
        nameof(Progress), nameof(Seg2), nameof(Seg3), nameof(Seg4), nameof(StepLabel), nameof(StepTitle), nameof(StepSubtitle), nameof(ContinueText), nameof(ShowSkip), nameof(ShowClose))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    public partial int Step { get; private set; }

    public bool IsStepName => Step == 0;
    public bool IsStepAvatar => Step == 1;
    public bool IsStepAbout => Step == 2;
    public bool IsStepConfirm => Step == 3;
    public bool IsStepDone => Step == 4;
    public double Progress => (Step + 1) / 5.0;
    /// <summary>顶部 4 段进度条：第 n 段是否点亮（第 1 段始终亮）。</summary>
    public bool Seg2 => Step >= 1;
    public bool Seg3 => Step >= 2;
    public bool Seg4 => Step >= 3;
    public string StepLabel => IsStepDone ? "完成" : $"第 {Step + 1} 步，共 4 步";
    public string ContinueText => Step switch { LastInputStep => "创建 bot", 4 => "完成", _ => "下一步" };
    public bool ShowSkip => Step is 1 or 2;
    /// <summary>左上角：第一步和完成页是 ✕，其余是 ←。</summary>
    public bool ShowClose => Step is 0 or 4;

    public string StepTitle => Step switch
    {
        0 => "给 bot 起个名字",
        1 => "选一个头像",
        2 => "介绍一下这个 bot",
        3 => "确认信息",
        _ => "bot 已创建",
    };

    public string StepSubtitle => Step switch
    {
        0 => "用户名注册后不能修改；显示名以后可以随时改。",
        1 => "以后可以在 bot 面板里随时更换，也可以上传自己的图片。",
        2 => "简介显示在 bot 主页顶部，签名显示在个人主页。都可以留空。",
        3 => "创建后会分配唯一的 dxbots_ic，并签发第一个 token。",
        _ => "token 只显示这一次，请马上复制并保存到你的程序配置里。",
    };

    // ---- ① 名称 ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsernameHint), nameof(UsernameInvalid), nameof(PreviewName), nameof(PreviewHandle), nameof(PreviewInitial))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    public partial string? Username { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayNameRemaining), nameof(PreviewName))]
    public partial string? DisplayName { get; set; }

    [ObservableProperty] public partial string? Error { get; private set; }

    public bool UsernameInvalid => !string.IsNullOrEmpty(Username) && !UsernameRe.IsMatch(Username);
    public string UsernameHint => UsernameInvalid ? "3–20 位字母、数字、_ 或 -" :
        "主页地址 duxiva.com/m/" + (string.IsNullOrEmpty(Username) ? "…" : Username);
    public int DisplayNameRemaining => MaxDisplayName - (DisplayName?.Length ?? 0);

    // ---- ② 头像 ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatar))]
    public partial string? AvatarUrl { get; private set; }

    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);
    public bool CanPickFromDevice => _app.MediaPicker is not null;

    [RelayCommand]
    private void PickAvatar(BotAvatarChoice c)
    {
        var same = AvatarUrl == c.Url;
        AvatarUrl = same ? null : c.Url;
        foreach (var o in AvatarOptions) o.IsSelected = !same && o == c;
    }

    [RelayCommand]
    private async Task PickAvatarFromDevice()
    {
        if (_app.MediaPicker is not { } picker) { _app.Toast("当前设备不支持选择文件"); return; }
        try
        {
            var picked = await picker.PickAsync(MediaKind.Image);
            if (picked is null) return;
            await using (picked.Content)
                AvatarUrl = (await _app.Data.Compose.UploadMediaAsync(picked.Content, picked.FileName, picked.ContentType)).Url;
            foreach (var o in AvatarOptions) o.IsSelected = false;
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    // ---- ③ 简介 / 签名 ----
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(BioRemaining), nameof(PreviewBio))] public partial string? Bio { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SignatureRemaining))] public partial string? Signature { get; set; }
    public int BioRemaining => MaxBio - (Bio?.Length ?? 0);
    public string SignatureRemaining => $"{Signature?.Length ?? 0} / {MaxSignature}";

    // ---- ④ 确认预览 ----
    public string PreviewName => string.IsNullOrWhiteSpace(DisplayName) ? (Username ?? "") : DisplayName.Trim();
    public string PreviewHandle => "m/" + Username;
    public string PreviewInitial => string.IsNullOrEmpty(Username) ? "?" : Username[..1].ToUpperInvariant();
    public string PreviewBio => string.IsNullOrWhiteSpace(Bio) ? "（没有简介）" : Bio.Trim();

    // ---- ⑤ 结果 ----
    [ObservableProperty] public partial string? CreatedIc { get; private set; }
    [ObservableProperty] public partial string? CreatedToken { get; private set; }
    public string IcHeader => BotRules.IcHeader;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    public partial bool IsBusy { get; private set; }

    private bool CanContinue() => !IsBusy && (Step != 0 || (!string.IsNullOrEmpty(Username) && UsernameRe.IsMatch(Username)));

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private async Task Continue()
    {
        switch (Step)
        {
            case < LastInputStep:
                Error = null;
                Step++;
                break;
            case LastInputStep:
                await CreateAsync();
                break;
            default:
                Finish();
                break;
        }
    }

    [RelayCommand] private void Skip() { if (ShowSkip) Step++; }

    private async Task CreateAsync()
    {
        IsBusy = true;
        try
        {
            _bot = await _app.Data.Bots.CreateBotAsync(new CreateBotRequest(Username!.Trim(),
                string.IsNullOrWhiteSpace(DisplayName) ? null : DisplayName.Trim()));
        }
        catch (ApiException e) when (e.StatusCode is 400 or 403 or 409)
        {
            Error = e.Message;
            Step = 0;
            IsBusy = false;
            return;
        }
        catch (Exception e) { _app.ReportError(e); IsBusy = false; return; }

        // bot 已注册；下面几步失败只提示，不回退（可以在面板里补）
        try
        {
            if (!string.IsNullOrWhiteSpace(Bio) || HasAvatar)
                _bot = await _app.Data.Bots.UpdateBotAsync(_bot.DxbotsIc,
                    new UpdateBotRequest(null, string.IsNullOrWhiteSpace(Bio) ? null : Bio.Trim(), HasAvatar ? AvatarUrl : null));
            if (!string.IsNullOrWhiteSpace(Signature))
                _bot = await _app.Data.Bots.UpdateBotProfileAsync(_bot.DxbotsIc, new UpdateBotProfileRequest { Signature = Signature.Trim() });
        }
        catch (Exception e) { _app.ReportError(e); }
        CreatedIc = _bot.DxbotsIc;
        try { CreatedToken = (await _app.Data.Bots.IssueTokenAsync(_bot.DxbotsIc, "default")).Token; }
        catch (Exception e) { _app.ReportError(e); }
        IsBusy = false;
        Step = 4;
    }

    [RelayCommand] private Task CopyIc() => CreatedIc is { } ic ? _app.CopyAsync(ic, "已复制 dxbots_ic") : Task.CompletedTask;
    [RelayCommand] private Task CopyToken() => CreatedToken is { } t ? _app.CopyAsync(t, "已复制 token") : Task.CompletedTask;

    private void Finish()
    {
        _app.Nav.GoBack();
        if (_bot is not null) _created(_bot);
    }

    public bool HandleBack()
    {
        if (IsStepDone) { Finish(); return true; }
        if (Step > 0 && !IsBusy) { Step--; return true; }
        return false;
    }

    [RelayCommand]
    private void Back()
    {
        if (!HandleBack()) _app.Nav.GoBack();
    }
}

/// <summary>向导里的预设头像。</summary>
public sealed partial class BotAvatarChoice(string url) : ObservableObject
{
    public string Url { get; } = url;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}
