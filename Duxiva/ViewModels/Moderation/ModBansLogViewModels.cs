using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.ViewModels.Post;

namespace Duxiva.ViewModels.Moderation;

public sealed partial class ModBanRowViewModel(ModBansViewModel owner, CommunityBan ban) : ObservableObject
{
    public CommunityBan Ban { get; } = ban;
    public string Username => "u/" + Ban.Username;
    public string Initial => Ban.Username.Length == 0 ? "?" : Ban.Username[..1].ToUpperInvariant();
    public string ExpiryText
    {
        get
        {
            if (Ban.IsPermanent) return "永久封禁";
            if (Bots.BotTime.Parse(Ban.ExpiresAt) is { } t)
            {
                var days = Math.Max(0, (int)Math.Ceiling((t - DateTimeOffset.Now).TotalDays));
                return $"剩余 {days} 天 · {t.Month}月{t.Day}日解封";
            }
            return "到期 " + Ban.ExpiresAt;
        }
    }
    public string Meta => (Ban.BannedBy is { } by ? $"u/{by} · " : "") + ModText.Time(Ban.CreatedAt);
    public string Reason => string.IsNullOrWhiteSpace(Ban.Reason) ? "（未填写原因）" : Ban.Reason;
    public bool HasNote => !string.IsNullOrWhiteSpace(Ban.ModNote);
    public string Note => "版主备注：" + Ban.ModNote;

    [RelayCommand] private void Unban() => owner.ConfirmUnban(this);
}

/// <summary>封禁用户：列表 + 内联封禁表单（用户名、天数或永久、原因、版主备注）；解封走确认弹窗。</summary>
public partial class ModBansViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public ModBansViewModel(AppServices app, string community)
    {
        _app = app;
        Community = community;
        _ = LoadAsync();
    }

    public ModBansViewModel() : this(new AppServices(), "AgeOfCivilization") { }

    public string Community { get; }
    public LoadState Load { get; } = new();
    public ObservableCollection<ModBanRowViewModel> Bans { get; } = new();
    private string? _cursor;

    [ObservableProperty] public partial bool HasMore { get; private set; }
    [ObservableProperty] public partial bool IsEmpty { get; private set; }

    // ---- 封禁表单 ----
    [ObservableProperty] public partial bool IsFormOpen { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitBanCommand))]
    public partial string? Username { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitBanCommand))]
    public partial string? Days { get; set; } = "7";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTimed))]
    [NotifyCanExecuteChangedFor(nameof(SubmitBanCommand))]
    public partial bool IsPermanent { get; set; }

    public bool IsTimed => !IsPermanent;

    [ObservableProperty] public partial string? Reason { get; set; }
    [ObservableProperty] public partial string? ModNote { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitBanCommand))]
    public partial bool IsSubmitting { get; private set; }

    [RelayCommand] private void ToggleForm() => IsFormOpen = !IsFormOpen;
    [RelayCommand] private void SetTimed() => IsPermanent = false;
    [RelayCommand] private void SetPermanent() => IsPermanent = true;

    private int? ParsedDays => int.TryParse(Days?.Trim(), out var d) && d is >= 1 and <= BanRequest.MaxDays ? d : null;

    private bool CanSubmit => !IsSubmitting && !string.IsNullOrWhiteSpace(Username) && (IsPermanent || ParsedDays is not null);

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task SubmitBan()
    {
        IsSubmitting = true;
        try
        {
            var name = Username!.Trim().TrimStart('@');
            if (name.StartsWith("u/", StringComparison.OrdinalIgnoreCase)) name = name[2..];
            var req = new BanRequest(IsPermanent ? null : ParsedDays, Blank(Reason), Blank(ModNote));
            var ban = await _app.Data.Moderation.BanUserAsync(Community, name, req);
            var old = Bans.FirstOrDefault(b => string.Equals(b.Ban.Username, ban.Username, StringComparison.OrdinalIgnoreCase));
            if (old is not null) Bans.Remove(old);
            Bans.Insert(0, new ModBanRowViewModel(this, ban));
            IsEmpty = false;
            Username = null; Reason = null; ModNote = null; Days = "7"; IsPermanent = false; IsFormOpen = false;
            _app.Toast($"已封禁 u/{ban.Username}");
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsSubmitting = false; }
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    internal void ConfirmUnban(ModBanRowViewModel row) =>
        _app.Sheets.Show(new ConfirmSheetViewModel(_app, $"解封 {row.Username}？", "解封后对方可以立即在社区发帖和评论。", "解封", () => _ = UnbanAsync(row)));

    private async Task UnbanAsync(ModBanRowViewModel row)
    {
        try
        {
            await _app.Data.Moderation.UnbanUserAsync(Community, row.Ban.Username);
            Bans.Remove(row);
            IsEmpty = Bans.Count == 0;
            _app.Toast($"已解封 {row.Username}");
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    [RelayCommand]
    private Task LoadAsync() => Load.RunAsync(async () =>
    {
        Bans.Clear(); IsEmpty = false;
        var page = await _app.Data.Moderation.GetBansAsync(Community);
        foreach (var b in page.Items) Bans.Add(new ModBanRowViewModel(this, b));
        _cursor = page.NextCursor; HasMore = page.HasMore; IsEmpty = Bans.Count == 0;
    });

    [RelayCommand]
    private Task LoadMoreAsync() => Load.RunAsync(async () =>
    {
        var page = await _app.Data.Moderation.GetBansAsync(Community, _cursor);
        foreach (var b in page.Items) Bans.Add(new ModBanRowViewModel(this, b));
        _cursor = page.NextCursor; HasMore = page.HasMore;
    });

    [RelayCommand] private void Back() => _app.Nav.GoBack();
}

/// <summary>日志筛选芯片。</summary>
public sealed partial class ModLogFilter(ModLogViewModel owner, string? action, string text) : ObservableObject
{
    public string? Action { get; } = action;
    public string Text { get; } = text;
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [RelayCommand] private void Select() => owner.SelectFilter(this);
}

public sealed class ModLogRowViewModel(ModLogEntry e)
{
    public ModLogEntry Entry { get; } = e;
    public string Icon => Entry.Action switch
    {
        ModActions.Remove => "Ph.Trash",
        ModActions.Approve => "Ph.Check",
        ModActions.DismissReports => "Ph.EyeSlash",
        ModActions.Lock or ModActions.Unlock => "Ph.Lock",
        ModActions.Ban or ModActions.Unban => "Ph.Prohibit",
        ModActions.EditRules => "Ph.Scroll",
        ModActions.Filter or ModActions.EditAutoMod => "Ph.ShieldStar",
        ModActions.Report => "Ph.Flag",
        _ => "Ph.ShieldCheck",
    };
    public string ActorText => Entry.ByAdmin ? "管理员" : Entry.ByAutoMod ? "AutoModerator" : Entry.Actor is { } a ? "u/" + a : "[已注销]";
    public string Summary
    {
        get
        {
            var target = Entry.TargetType switch
            {
                "post" => "帖子",
                "comment" => "评论",
                "user" => Entry.TargetUser is { } u ? "u/" + u : "用户",
                "rules" => "社区规则",
                "automod" => "AutoMod",
                _ => Entry.TargetType,
            };
            if (Entry.TargetType is "post" or "comment" && Entry.TargetUser is { } tu) target += $"（u/{tu}）";
            var verb = Entry.Action switch
            {
                ModActions.Filter => "拦截",
                ModActions.EditRules or ModActions.EditAutoMod => "修改",
                ModActions.Reply => "回复",
                _ => ModText.Action(Entry.Action),
            };
            return $"{ActorText} {verb}了{target}";
        }
    }
    public string Detail
    {
        get
        {
            var d = new List<string>();
            if (Entry.Details.TryGetValue("reason", out var r) && !string.IsNullOrWhiteSpace(r)) d.Add("原因：" + r);
            if (Entry.Details.TryGetValue("duration_days", out var dd) && !string.IsNullOrWhiteSpace(dd)) d.Add($"{dd} 天");
            else if (Entry.Action == ModActions.Ban) d.Add("永久");
            if (Entry.Details.TryGetValue("rule_name", out var rn) && !string.IsNullOrWhiteSpace(rn)) d.Add("规则：" + rn);
            return string.Join(" · ", d);
        }
    }
    public bool HasDetail => Detail.Length > 0;
    public string Time => ModText.Time(Entry.CreatedAt);
}

/// <summary>版务日志：按动作筛选，分页。</summary>
public partial class ModLogViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private string? _action;
    private string? _cursor;

    public ModLogViewModel(AppServices app, string community)
    {
        _app = app;
        Community = community;
        Filters = new()
        {
            new(this, null, "全部"),
            new(this, ModActions.Remove, "移除"),
            new(this, ModActions.Approve, "批准"),
            new(this, ModActions.DismissReports, "忽略举报"),
            new(this, ModActions.Lock, "锁定"),
            new(this, ModActions.Ban, "封禁"),
            new(this, ModActions.Unban, "解封"),
            new(this, ModActions.EditRules, "规则"),
            new(this, ModActions.Filter, "AutoMod"),
        };
        Filters[0].IsSelected = true;
        _ = LoadAsync();
    }

    public ModLogViewModel() : this(new AppServices(), "AgeOfCivilization") { }

    public string Community { get; }
    public LoadState Load { get; } = new();
    public List<ModLogFilter> Filters { get; }
    public ObservableCollection<ModLogRowViewModel> Entries { get; } = new();

    [ObservableProperty] public partial bool HasMore { get; private set; }
    [ObservableProperty] public partial bool IsEmpty { get; private set; }

    internal void SelectFilter(ModLogFilter f)
    {
        foreach (var x in Filters) x.IsSelected = x == f;
        _action = f.Action;
        _ = LoadAsync();
    }

    [RelayCommand]
    private Task LoadAsync() => Load.RunAsync(async () =>
    {
        Entries.Clear(); IsEmpty = false;
        var page = await _app.Data.Moderation.GetModLogAsync(Community, _action);
        foreach (var e in page.Items) Entries.Add(new ModLogRowViewModel(e));
        _cursor = page.NextCursor; HasMore = page.HasMore; IsEmpty = Entries.Count == 0;
    });

    [RelayCommand]
    private Task LoadMoreAsync() => Load.RunAsync(async () =>
    {
        var page = await _app.Data.Moderation.GetModLogAsync(Community, _action, _cursor);
        foreach (var e in page.Items) Entries.Add(new ModLogRowViewModel(e));
        _cursor = page.NextCursor; HasMore = page.HasMore;
    });

    [RelayCommand] private void Back() => _app.Nav.GoBack();
}
