using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Moderation;

/// <summary>版务文案：举报原因、版主动作的中文名。</summary>
public static class ModText
{
    public static string Reason(ModReasonCount r) => r.Reason switch
    {
        "community_rule" => "违反社区规则" + (string.IsNullOrEmpty(r.Rule) ? "" : $"：{r.Rule}"),
        "automod" => "AutoMod" + (string.IsNullOrEmpty(r.Rule) ? "" : $"：{r.Rule}"),
        "spam" => "垃圾信息",
        "harassment" => "骚扰",
        "hate" => "仇恨言论",
        "violence" => "暴力",
        "sexual" or "nsfw" => "色情内容",
        "misinformation" => "虚假信息",
        "self_harm" => "自残",
        "personal_info" => "泄露个人信息",
        "copyright" => "侵权",
        "other" => "其他",
        _ => r.Reason,
    };

    public static string Action(string a) => a switch
    {
        ModActions.Remove => "移除",
        ModActions.Approve => "批准",
        ModActions.DismissReports => "忽略举报",
        ModActions.Lock => "锁定",
        ModActions.Unlock => "解锁",
        ModActions.Sticky => "置顶",
        ModActions.Unsticky => "取消置顶",
        ModActions.MarkNsfw => "标记 NSFW",
        ModActions.UnmarkNsfw => "取消 NSFW",
        ModActions.MarkSpoiler => "标记剧透",
        ModActions.UnmarkSpoiler => "取消剧透",
        ModActions.Ban => "封禁",
        ModActions.Unban => "解封",
        ModActions.EditRules => "修改规则",
        ModActions.Filter => "AutoMod 拦截",
        ModActions.Report => "举报",
        ModActions.Reply => "回复",
        ModActions.EditAutoMod => "修改 AutoMod",
        _ => a,
    };

    public static string Time(string? iso) => Bots.BotTime.Relative(iso);
}

/// <summary>版务中心的一行：图标 + 标题 + 说明 + 数量。</summary>
public sealed partial class ModHubRow(string icon, string title, string subtitle, Action open) : ObservableObject
{
    public string Icon { get; } = icon;
    public string Title { get; } = title;
    public string Subtitle { get; } = subtitle;

    [ObservableProperty]
    public partial string? Count { get; set; }

    [RelayCommand] private void Open() => open();
}

/// <summary>版务中心：举报队列 / 社区规则 / 封禁用户 / 版务日志 四个入口，带数量。</summary>
public partial class ModHubViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public ModHubViewModel(AppServices app, string community)
    {
        _app = app;
        Community = community;
        Queue = new("Ph.Flag", "举报队列", "处理被举报和被 AutoMod 拦下的内容", () => _app.Nav.Push(new ModQueueViewModel(_app, Community)));
        Rules = new("Ph.Scroll", "社区规则", "成员发帖和举报时看到的规则", () => _app.Nav.Push(new ModRulesViewModel(_app, Community)));
        Bans = new("Ph.Prohibit", "封禁用户", "管理被禁止参与社区的用户", () => _app.Nav.Push(new ModBansViewModel(_app, Community)));
        Log = new("Ph.ListBullets", "版务日志", "版主团队的所有操作记录", () => _app.Nav.Push(new ModLogViewModel(_app, Community)));
        // 云湖真实功能（ba/manage、ba/manage-setting、ba/follower-list）：放在前面，这两行在云湖模式下是真能用的。
        BaSettings = new("Ph.GearSix", "板块设置", "可见范围与发帖权限", () => _app.Nav.Push(new BaSettingsViewModel(_app, Community)));
        BaManagers = new("Ph.UsersThree", "管理员管理", "从成员里设 / 取消板块管理员", () => _app.Nav.Push(new BaManagersViewModel(_app, Community)));
        // 板块载体帖：介绍/规则存载体帖正文，编辑入口只在这里（载体帖本身在 Ynhuit 全隐藏）
        EditIntro = new("Ph.Info", "编辑介绍", "板块详情「描述」区的内容", () => _app.Nav.Push(new CarrierEditViewModel(_app, Community, BoardCarrierType.Intro)));
        EditRules = new("Ph.Scroll", "编辑规则", "板块详情「社区规则」区的内容", () => _app.Nav.Push(new CarrierEditViewModel(_app, Community, BoardCarrierType.Rules)));
        Rows = new() { BaSettings, BaManagers, EditIntro, EditRules, Queue, Rules, Bans, Log };
        _ = LoadAsync();
    }

    public ModHubViewModel() : this(new AppServices(), "AgeOfCivilization") { }

    public string Community { get; }
    public string Title => "v/" + Community;
    public LoadState Load { get; } = new();
    public ModHubRow Queue { get; }
    public ModHubRow Rules { get; }
    public ModHubRow Bans { get; }
    public ModHubRow Log { get; }
    public ModHubRow BaSettings { get; }
    public ModHubRow BaManagers { get; }
    public ModHubRow EditIntro { get; }
    public ModHubRow EditRules { get; }
    public List<ModHubRow> Rows { get; }

    private static string Num<T>(PagedResult<T> p) => p.HasMore ? $"{p.Items.Count}+" : p.Items.Count.ToString();

    [RelayCommand]
    private Task LoadAsync() => Load.RunAsync(async () =>
    {
        // 云湖没有举报队列 / 规则 / 封禁 / 日志接口（YunhuPending）：逐个尽力取，取不到的留空，
        // 不能因为这四行取不到就把整个版务中心打成错误页——板块设置 / 管理员管理这两行是云湖真实功能。
        var m = _app.Data.Moderation;
        async Task<T?> Try<T>(Func<Task<T>> f) { try { return await f(); } catch { return default; } }
        var q = Try(() => m.GetModQueueAsync(Community));
        var r = Try(() => m.GetRulesAsync(Community));
        var b = Try(() => m.GetBansAsync(Community));
        var l = Try(() => m.GetModLogAsync(Community));
        await Task.WhenAll(q, r, b, l);
        if (q.Result is { } qr) Queue.Count = Num(qr);
        if (r.Result is { } rr) Rules.Count = $"{rr.Count}/{RuleAppliesTo.MaxRules}";
        if (b.Result is { } br) Bans.Count = Num(br);
        if (l.Result is { } lr) Log.Count = Num(lr);
    });

    [RelayCommand] private void Back() => _app.Nav.GoBack();
}
