using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.ViewModels.Post;

namespace Duxiva.ViewModels.Profile;

/// <summary>个人主页帖子列表的查询条件（IAccountService.GetUserPostsAsync 的参数）。</summary>
public sealed record FeedQuery(string Sort = "new", string? Time = null, string Filter = "all");

public sealed partial class FeedSortOption(string key, string icon, string text, bool hasTime) : ObservableObject
{
    public string Key { get; } = key;
    public string Icon { get; } = icon;
    public string Text { get; } = text;
    /// <summary>最受欢迎 / 有争议：右侧箭头，点开再选时间范围。</summary>
    public bool HasTime { get; } = hasTime;
    [ObservableProperty] public partial string? TimeText { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public sealed partial class FilterChip(string key, string text) : ObservableObject
{
    public string Key { get; } = key;
    public string Text { get; } = text;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>「信息流选项」弹窗：排序（热门 / 新 / 最受欢迎 › / 有争议 ›）+ 筛选（全部 / 帖子 / 评论）。</summary>
public partial class FeedOptionsSheetViewModel : ViewModelBase
{
    public static IReadOnlyList<(string Key, string Text)> Times { get; } =
    [
        ("hour", "现在"), ("day", "今天"), ("week", "本周"), ("month", "本月"), ("year", "今年"), ("all", "所有时间"),
    ];

    public static string TimeLabel(string? key) => Times.FirstOrDefault(t => t.Key == key).Text ?? "现在";

    private readonly AppServices _app;
    private readonly Action<FeedQuery> _apply;
    private FeedQuery _q;

    public FeedOptionsSheetViewModel(AppServices app, FeedQuery current, Action<FeedQuery> apply)
    {
        _app = app;
        _q = current;
        _apply = apply;
        Sorts =
        [
            new("hot", "Ph.Fire", "热门", false),
            new("new", "Ph.ClockClockwise", "新", false),
            new("top", "Ph.ArrowFatLineUp", "最受欢迎", true),
            new("controversial", "Ph.ArrowsDownUp", "有争议", true),
        ];
        foreach (var s in Sorts)
        {
            s.IsSelected = s.Key == current.Sort;
            if (s.HasTime) s.TimeText = TimeLabel(s.IsSelected ? current.Time : "hour");
        }
        Filters = [new("all", "全部"), new("posts", "帖子"), new("comments", "评论")];
        foreach (var f in Filters) f.IsSelected = f.Key == current.Filter;
    }

    public FeedOptionsSheetViewModel() : this(new AppServices(), new FeedQuery(), _ => { }) { }

    public IReadOnlyList<FeedSortOption> Sorts { get; }
    public IReadOnlyList<FilterChip> Filters { get; }

    [RelayCommand]
    private void PickSort(FeedSortOption o)
    {
        if (o.HasTime)
        {
            // 第二层：时间范围，选完回到个人主页
            _app.Sheets.Show(new CommentSortSheetViewModel(_app.Sheets, "", "排序时间范围",
                Times.Select(t => (t.Key, "Ph.Clock", t.Text)).ToList(),
                key => Apply(_q with { Sort = o.Key, Time = key })));
            return;
        }
        _app.Sheets.Close();
        Apply(_q with { Sort = o.Key, Time = null });
    }

    [RelayCommand]
    private void PickFilter(FilterChip f)
    {
        foreach (var x in Filters) x.IsSelected = x == f;
        _q = _q with { Filter = f.Key };
        _apply(_q);
    }

    private void Apply(FeedQuery q) { _q = q; _apply(q); }

    [RelayCommand] private void Close() => _app.Sheets.Close();
}

/// <summary>「发帖数量」弹窗。后端：IAccountService.GetContributionStatsAsync。</summary>
public partial class ContributionsSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public ContributionsSheetViewModel(AppServices app, string username)
    {
        _app = app;
        _ = Load.RunAsync(async () =>
        {
            var s = await app.Data.Accounts.GetContributionStatsAsync(username);
            Posts = s.Posts;
            Comments = s.Comments;
        });
    }

    public ContributionsSheetViewModel() : this(new AppServices(), "me") { }

    public LoadState Load { get; } = new();
    [ObservableProperty] public partial int Posts { get; private set; }
    [ObservableProperty] public partial int Comments { get; private set; }

    [RelayCommand] private void Close() => _app.Sheets.Close();
}

public sealed class AchievementViewModel(AchievementDto a)
{
    public string Name { get; } = a.Name;
    public string IconUrl { get; } = a.Icon;
    public string? Subtitle { get; } = a.Subtitle;
    public string? Description { get; } = a.Description;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public bool Unlocked { get; } = a.Unlocked;
    public bool Locked => !Unlocked;
    public bool HasProgress => a.Progress is not null && !a.Unlocked;
    public double Progress { get; } = a.Progress ?? 0;
    public string PercentText => $"{(int)Math.Floor(Progress * 100)}%";
    /// <summary>已解锁：「2026/9/26 解锁」；未解锁：进度文字（Subtitle）。</summary>
    public string StatusText => Unlocked ? $"{a.UnlockedAt ?? a.Subtitle} 解锁" : Subtitle ?? "未解锁";
    public Avalonia.Media.Geometry? Glyph { get; } =
        Avalonia.Application.Current is { } app && app.TryGetResource(string.IsNullOrEmpty(a.Glyph) ? "Ph.Trophy" : a.Glyph, null, out var g)
            ? g as Avalonia.Media.Geometry : null;
}

public sealed partial class AchievementCategoryViewModel(AchievementsViewModel owner, AchievementCategory c)
{
    public AchievementCategory Dto { get; } = c;
    public string Title { get; } = c.Title;
    public string CountText { get; } = $"{c.Unlocked}/{c.Total} 已解锁";
    public IReadOnlyList<AchievementViewModel> Items { get; } = c.Items.Select(i => new AchievementViewModel(i)).ToList();

    [RelayCommand] private void ViewAll() => owner.OpenCategory(this);
}

/// <summary>
/// 成就页（个人主页「N 项成就 ›」）：按分类横向滚动；「全部查看」进入单个分类的网格。
/// 后端：IAccountService.GetAchievementsAsync。
/// </summary>
public partial class AchievementsViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly string _username;

    public AchievementsViewModel(AppServices app, string username)
    {
        _app = app;
        _username = username;
        Title = "成就";
        _ = Load.RunAsync(async () =>
        {
            List<AchievementCategory> list;
            try { list = await app.Data.Accounts.GetAchievementsAsync(username); }
            catch (Services.Data.ApiException e) when (e.Code == "unsupported")
            {
                // 服务端暂无成就接口（GET /users/{u}/achievements）：保留调用路径，Toast + 空状态
                app.Toast(e.Message);
                list = [];
            }
            Categories = list.Select(c => new AchievementCategoryViewModel(this, c)).ToList();
            IsEmpty = Categories.Count == 0;
            if (username == "me" || username == app.CurrentAccount.Name) NotifyNewUnlocks(list);
        });
    }

    /// <summary>新解锁提示：与本地已见列表比对；首次加载只记录。「成就解锁通知」关闭时只记录不提示。</summary>
    private void NotifyNewUnlocks(List<AchievementCategory> list)
    {
        var s = UserSettings.Current;
        var unlocked = list.SelectMany(c => c.Items).Where(i => i.Unlocked).ToList();
        var seen = s.SeenAchievements;
        var fresh = unlocked.Where(i => !seen.Contains(i.Id)).ToList();
        if (fresh.Count == 0) return;
        var firstRun = seen.Count == 0;
        s.SeenAchievements = seen.Concat(fresh.Select(i => i.Id)).Distinct().ToList();
        if (firstRun || !s.NotifyAchievementUnlock) return;
        _app.Toast(fresh.Count == 1 ? $"🏆 解锁新成就：{fresh[0].Name}" : $"🏆 解锁 {fresh.Count} 项新成就");
    }

    [ObservableProperty] public partial bool IsEmpty { get; private set; }

    private AchievementsViewModel(AppServices app, string username, AchievementCategoryViewModel only)
    {
        _app = app;
        _username = username;
        Title = only.Title;
        Single = only;
        Categories = [];
    }

    public AchievementsViewModel() : this(new AppServices(), "me") { }

    public LoadState Load { get; } = new();
    public string Title { get; }

    [ObservableProperty] public partial List<AchievementCategoryViewModel> Categories { get; private set; } = [];

    /// <summary>「全部查看」：只显示这一类（网格）。</summary>
    public AchievementCategoryViewModel? Single { get; }
    public bool IsSingle => Single is not null;
    public bool IsOverview => Single is null;

    public void OpenCategory(AchievementCategoryViewModel c) => _app.Nav.Push(new AchievementsViewModel(_app, _username, c));

    [RelayCommand] private void Back() => _app.Nav.GoBack();

    [RelayCommand]
    private void OpenMenu()
    {
        var s = _app.Sheets;
        _app.Sheets.Show(new ActionMenuSheetViewModel(
        [
            new(s, "share", "Ph.ShareFat", "分享成就", () => _app.Sheets.Show(new ShareSheetViewModel(_app, "u_" + _username,
                $"m/{_username} 的成就", $"https://www.duxiva.com/m/{_username}/achievements"))),
            new(s, "settings", "Ph.GearSix", "成就设置", () => _app.Nav.Push(new Settings.SettingsViewModel(_app))),
        ]));
    }
}
