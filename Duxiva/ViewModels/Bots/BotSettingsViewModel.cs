using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;

namespace Duxiva.ViewModels.Bots;

/// <summary>单选项（活动范围 / 谁能私聊 / 谁能拉入社区）：标题 + 一行说明。</summary>
public sealed partial class BotChoice(string value, string title, string hint) : ObservableObject
{
    public string Value { get; } = value;
    public string Title { get; } = title;
    public string Hint { get; } = hint;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>
/// bot 管理面板里的「行为与权限」分组（GET / PATCH me/bots/{ic}/settings）。
/// 改动并入面板底部的「保存 / 重置」条：面板的 IsDirty = 文字改动 || 这里的 IsDirty，保存时一起提交。
/// </summary>
public partial class BotSettingsViewModel : ObservableObject
{
    private readonly AppServices _app;
    private readonly string _ic;
    private readonly Action _dirtyChanged;
    private BotSettings _orig = new();
    private bool _resetting;

    public BotSettingsViewModel(AppServices app, string dxbotsIc, Action dirtyChanged)
    {
        _app = app;
        _ic = dxbotsIc;
        _dirtyChanged = dirtyChanged;
        ScopeOptions =
        [
            new(BotSettingValues.ScopeAnywhere, "任何社区", "在所有允许 bot 的社区里都能发帖、评论和被 @"),
            new(BotSettingValues.ScopeHomeOnly, "只在主板块", "只在下面选的主板块里活动，其他社区的请求一律拒绝"),
        ];
        ChatOptions =
        [
            new(BotSettingValues.ChatOwnerOnly, "仅自己", "只有你能私聊它，别人看不到「私聊」按钮"),
            new(BotSettingValues.ChatMembers, "主板块成员", "加入了主板块的用户都可以私聊它"),
            new(BotSettingValues.ChatEveryone, "所有人", "任何登录用户都能从 bot 主页发起私聊"),
        ];
        InviteOptions =
        [
            new(BotSettingValues.InviteOwnerOnly, "仅自己", "只有你能把它加入社区"),
            new(BotSettingValues.InviteModsWithApproval, "版主申请需我批准", "其他社区的版主可以申请，你同意后才加入"),
            new(BotSettingValues.InviteAnyoneMod, "任何版主可直接拉入", "版主无需你同意即可把它加入自己的社区"),
        ];
        _ = LoadAsync();
    }

    public LoadState Load { get; } = new();

    public IReadOnlyList<BotChoice> ScopeOptions { get; }
    public IReadOnlyList<BotChoice> ChatOptions { get; }
    public IReadOnlyList<BotChoice> InviteOptions { get; }

    [ObservableProperty] public partial bool IsLoaded { get; private set; }

    [ObservableProperty] public partial string Scope { get; private set; } = BotSettingValues.ScopeAnywhere;
    [ObservableProperty] public partial string ChatPolicy { get; private set; } = BotSettingValues.ChatOwnerOnly;
    [ObservableProperty] public partial string InvitePolicy { get; private set; } = BotSettingValues.InviteOwnerOnly;
    [ObservableProperty] public partial string? HomeCommunityId { get; private set; }
    [ObservableProperty] public partial string? HomeCommunityName { get; private set; }
    [ObservableProperty] public partial bool Listed { get; set; }
    [ObservableProperty] public partial bool AllowMentions { get; set; }

    /// <summary>Slider 绑定的值（double）；对外用 <see cref="DmRatePerHour"/>。</summary>
    [ObservableProperty] public partial double DmRate { get; set; } = 60;

    [ObservableProperty] public partial bool QuietEnabled { get; set; }
    [ObservableProperty] public partial string QuietStart { get; private set; } = "23:00";
    [ObservableProperty] public partial string QuietEnd { get; private set; } = "07:00";
    [ObservableProperty] public partial string QuietTz { get; private set; } = BotSettingValues.DefaultTz;

    public int DmRatePerHour => (int)Math.Round(Math.Clamp(DmRate, BotSettingValues.MinDmRate, BotSettingValues.MaxDmRate));
    public double MinDmRate => BotSettingValues.MinDmRate;
    public double MaxDmRate => BotSettingValues.MaxDmRate;
    public string DmRateText => $"每小时最多回复 {DmRatePerHour} 条私聊";
    public string DmRateHint => DmRatePerHour <= 10 ? "很低：适合只在必要时回复的 bot"
        : DmRatePerHour >= 300 ? "很高：确认你的程序扛得住这么多请求" : "超出后私聊会收到「稍后再试」提示";

    /// <summary>需要主板块：只在主板块活动，或私聊开放给主板块成员。</summary>
    public bool NeedsHome => Scope == BotSettingValues.ScopeHomeOnly || ChatPolicy == BotSettingValues.ChatMembers;
    public bool HomeMissing => NeedsHome && string.IsNullOrEmpty(HomeCommunityId);
    public bool HasHome => !string.IsNullOrEmpty(HomeCommunityName);
    public string HomeText => HasHome ? "v/" + HomeCommunityName : "选择主板块";
    public string HomeHint => HomeMissing ? "「只在主板块」和「主板块成员」都需要先选一个主板块"
        : "只能选你加入的社区；bot 在这里活动，私聊开放给成员时也以它为准";

    public string QuietSummary => QuietEnabled ? $"{QuietStart} – {QuietEnd}（{TzLabel}）" : "关闭";
    public string TzLabel => QuietTz == BotSettingValues.DefaultTz ? "北京时间" : QuietTz;
    public bool QuietOvernight => string.CompareOrdinal(QuietEnd, QuietStart) <= 0;
    public string QuietHint => QuietOvernight ? "跨夜：结束时间是第二天。期间不回复私聊、不响应 @，消息排队到结束后再交给 bot"
        : "期间不回复私聊、不响应 @，消息排队到结束后再交给 bot";

    [ObservableProperty] public partial bool IsDirty { get; private set; }
    public bool IsValid => !HomeMissing;

    private async Task LoadAsync()
    {
        await Load.RunAsync(async () => Apply(await _app.Data.Bots.GetBotSettingsAsync(_ic)));
    }

    [RelayCommand] private Task Retry() => LoadAsync();

    /// <summary>用服务器返回的设置重置所有字段（加载、保存成功、点「重置」）。</summary>
    public void Apply(BotSettings s)
    {
        _orig = s.Clone();
        Reset();
        IsLoaded = true;
    }

    public void Reset()
    {
        _resetting = true;
        var s = _orig;
        Scope = s.Scope; ChatPolicy = s.ChatPolicy; InvitePolicy = s.InvitePolicy;
        HomeCommunityId = s.HomeCommunityId; HomeCommunityName = s.HomeCommunityName ?? s.HomeCommunityId;
        Listed = s.Listed; AllowMentions = s.AllowMentions; DmRate = s.DmRatePerHour;
        QuietEnabled = s.QuietHours.Enabled; QuietStart = s.QuietHours.Start; QuietEnd = s.QuietHours.End;
        QuietTz = string.IsNullOrWhiteSpace(s.QuietHours.Tz) ? BotSettingValues.DefaultTz : s.QuietHours.Tz;
        _resetting = false;
        Sync();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_resetting || e.PropertyName is nameof(IsDirty) or nameof(IsLoaded)) return;
        if (e.PropertyName is nameof(Scope) or nameof(ChatPolicy) or nameof(InvitePolicy) or nameof(HomeCommunityId) or nameof(HomeCommunityName)
            or nameof(Listed) or nameof(AllowMentions) or nameof(DmRate) or nameof(QuietEnabled) or nameof(QuietStart) or nameof(QuietEnd))
            Sync();
    }

    private void Sync()
    {
        foreach (var o in ScopeOptions) o.IsSelected = o.Value == Scope;
        foreach (var o in ChatOptions) o.IsSelected = o.Value == ChatPolicy;
        foreach (var o in InviteOptions) o.IsSelected = o.Value == InvitePolicy;
        OnPropertyChanged(nameof(DmRatePerHour)); OnPropertyChanged(nameof(DmRateText)); OnPropertyChanged(nameof(DmRateHint));
        OnPropertyChanged(nameof(NeedsHome)); OnPropertyChanged(nameof(HomeMissing)); OnPropertyChanged(nameof(HasHome));
        OnPropertyChanged(nameof(HomeText)); OnPropertyChanged(nameof(HomeHint)); OnPropertyChanged(nameof(IsValid));
        OnPropertyChanged(nameof(QuietSummary)); OnPropertyChanged(nameof(QuietOvernight)); OnPropertyChanged(nameof(QuietHint));
        OnPropertyChanged(nameof(TzLabel));
        var dirty = IsLoaded && !BuildRequest().IsEmpty;
        if (dirty != IsDirty) { IsDirty = dirty; }
        _dirtyChanged();
    }

    /// <summary>只含改动过的字段的 PATCH 请求体。</summary>
    public UpdateBotSettingsRequest BuildRequest()
    {
        var o = _orig;
        var r = new UpdateBotSettingsRequest();
        if (Scope != o.Scope) r.Scope = Scope;
        if (HomeCommunityId != o.HomeCommunityId && HomeCommunityId is not null) r.HomeCommunityId = HomeCommunityId;
        if (ChatPolicy != o.ChatPolicy) r.ChatPolicy = ChatPolicy;
        if (InvitePolicy != o.InvitePolicy) r.InvitePolicy = InvitePolicy;
        if (Listed != o.Listed) r.Listed = Listed;
        if (AllowMentions != o.AllowMentions) r.AllowMentions = AllowMentions;
        if (DmRatePerHour != o.DmRatePerHour) r.DmRatePerHour = DmRatePerHour;
        if (QuietEnabled != o.QuietHours.Enabled || QuietStart != o.QuietHours.Start || QuietEnd != o.QuietHours.End)
            r.QuietHours = new BotQuietHours { Enabled = QuietEnabled, Start = QuietStart, End = QuietEnd, Tz = QuietTz };
        return r;
    }

    [RelayCommand] private void PickScope(BotChoice c) => Scope = c.Value;
    [RelayCommand] private void PickChat(BotChoice c) => ChatPolicy = c.Value;
    [RelayCommand] private void PickInvite(BotChoice c) => InvitePolicy = c.Value;
    [RelayCommand] private void ToggleListed() => Listed = !Listed;
    [RelayCommand] private void ToggleMentions() => AllowMentions = !AllowMentions;
    [RelayCommand] private void ToggleQuiet() => QuietEnabled = !QuietEnabled;

    // 私聊频率：−/+ 按钮按当前量级步进（< 10 步进 1，< 100 步进 10，否则 50）
    private static int Step(int v, bool up) => up ? (v < 10 ? 1 : v < 100 ? 10 : 50) : (v <= 10 ? 1 : v <= 100 ? 10 : 50);
    [RelayCommand] private void IncRate() => DmRate = Math.Min(BotSettingValues.MaxDmRate, DmRatePerHour + Step(DmRatePerHour, true));
    [RelayCommand] private void DecRate() => DmRate = Math.Max(BotSettingValues.MinDmRate, DmRatePerHour - Step(DmRatePerHour, false));

    // 免打扰时间：± 30 分钟
    private static string Shift(string hhmm, int minutes)
    {
        var t = BotSettingValues.IsValidTime(hhmm) ? int.Parse(hhmm[..2], CultureInfo.InvariantCulture) * 60 + int.Parse(hhmm[3..], CultureInfo.InvariantCulture) : 0;
        t = ((t + minutes) % 1440 + 1440) % 1440;
        return $"{t / 60:00}:{t % 60:00}";
    }

    [RelayCommand] private void StartEarlier() => QuietStart = Shift(QuietStart, -30);
    [RelayCommand] private void StartLater() => QuietStart = Shift(QuietStart, 30);
    [RelayCommand] private void EndEarlier() => QuietEnd = Shift(QuietEnd, -30);
    [RelayCommand] private void EndLater() => QuietEnd = Shift(QuietEnd, 30);

    /// <summary>选择主板块（只能选已加入的社区）。</summary>
    [RelayCommand]
    private void PickHome() =>
        _app.Sheets.Show(new BotHomeCommunitySheetViewModel(_app, HomeCommunityId, c =>
        {
            HomeCommunityName = c.Name;
            HomeCommunityId = string.IsNullOrEmpty(c.Id) ? c.Name : c.Id;
        }));
}

/// <summary>主板块候选：我加入的社区。</summary>
public sealed partial class BotHomeCommunityItem
{
    private readonly BotHomeCommunitySheetViewModel _owner;

    public BotHomeCommunityItem(BotHomeCommunitySheetViewModel owner, CommunityInfo c, bool selected)
    {
        _owner = owner;
        Community = c;
        IsSelected = selected;
        IconBrush = Avalonia.Media.SolidColorBrush.Parse(c.IconColor);
    }

    public CommunityInfo Community { get; }
    public string Name => "v/" + Community.Name;
    public string? IconUrl => Community.Icon;
    public bool HasIcon => !string.IsNullOrEmpty(Community.Icon);
    public string Initial => Community.Name.Length == 0 ? "?" : Community.Name[..1].ToUpperInvariant();
    public Avalonia.Media.IBrush IconBrush { get; }
    public string? StatsLine => Community.StatsLine;
    public bool IsSelected { get; }
    [RelayCommand] private void Pick() => _owner.Pick(Community);
}

/// <summary>「选择主板块」底部弹窗（ICommunityService.GetMyCommunitiesAsync）。</summary>
public partial class BotHomeCommunitySheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly Action<CommunityInfo> _onPick;

    public BotHomeCommunitySheetViewModel(AppServices app, string? currentId, Action<CommunityInfo> onPick)
    {
        _app = app;
        _onPick = onPick;
        _ = Load.RunAsync(async () =>
        {
            foreach (var c in await app.Data.Communities.GetMyCommunitiesAsync())
                Items.Add(new BotHomeCommunityItem(this, c, currentId is not null && (c.Id == currentId || c.Name == currentId)));
            OnPropertyChanged(nameof(IsEmpty));
        });
    }

    public BotHomeCommunitySheetViewModel() : this(new AppServices(), null, _ => { }) { }

    public LoadState Load { get; } = new();
    public ObservableCollection<BotHomeCommunityItem> Items { get; } = new();
    public bool IsEmpty => Load.HasLoaded && Items.Count == 0;

    internal void Pick(CommunityInfo c)
    {
        _app.Sheets.Close();
        _onPick(c);
    }
}
