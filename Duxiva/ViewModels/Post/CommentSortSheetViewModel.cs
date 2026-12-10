using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Post;

/// <summary>评论排序项：Key 是传给 GetCommentsAsync 的 sort 参数。</summary>
public sealed partial class SortOption(string key, string icon, string text) : ObservableObject
{
    public string Key { get; } = key;
    public string Icon { get; } = icon;
    public string Text { get; } = text;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTimes))] public partial bool IsSelected { get; set; }

    /// <summary>行内时间范围子选项（如社区排序「最佳」的 今天 / 本周 / …）；null = 普通单选项。</summary>
    public IReadOnlyList<SortOption>? Times { get; init; }
    public bool HasTimes => Times is { Count: > 0 };
    public bool ShowTimes => IsSelected && HasTimes;
}

/// <summary>「评论排序依据」弹窗：最佳 / 新 / 最受欢迎 / 问答 / 有争议 / 旧。</summary>
public partial class CommentSortSheetViewModel : ViewModelBase
{
    public static IReadOnlyList<(string Key, string Icon, string Text)> All =>
    [
        ("best", "Ph.RocketLaunch", Loc.T("comment.sort.best")),
        ("new", "Ph.ClockClockwise", Loc.T("comment.sort.new")),
        ("top", "Ph.ArrowFatLineUp", Loc.T("comment.sort.top")),
        ("qa", "Ph.ChatCircleDots", Loc.T("comment.sort.qa")),
        ("controversial", "Ph.ArrowsDownUp", Loc.T("comment.sort.controversial")),
        ("old", "Ph.Clock", Loc.T("comment.sort.old")),
    ];

    private readonly SheetService _sheets;
    private readonly Action<string> _onPick;
    private readonly Action<string, string?>? _onPickTimed;

    public CommentSortSheetViewModel(SheetService sheets, string selected, Action<string> onPick)
        : this(sheets, selected, Loc.T("comment.sort.title"), All, onPick) { }

    /// <summary>通用单选弹窗（个人主页「排序时间范围」等也用它）。</summary>
    public CommentSortSheetViewModel(SheetService sheets, string selected, string title,
                                     IReadOnlyList<(string Key, string Icon, string Text)> options, Action<string> onPick)
    {
        _sheets = sheets;
        _onPick = onPick;
        Title = title;
        Options = options.Select(o => new SortOption(o.Key, o.Icon, o.Text) { IsSelected = o.Key == selected }).ToList();
    }

    /// <summary>带行内时间子选项的单选弹窗（社区帖子排序）：timedKeys 里的项点开后在行内展开 times，选中时间才关闭。
    /// onPick(sort, time)：普通项 time = null。</summary>
    public CommentSortSheetViewModel(SheetService sheets, string title, IReadOnlyList<(string Key, string Icon, string Text)> options,
                                     string selected, string? selectedTime, ISet<string> timedKeys,
                                     IReadOnlyList<(string Key, string Text)> times, Action<string, string?> onPick)
    {
        _sheets = sheets;
        _onPick = _ => { };
        _onPickTimed = onPick;
        Title = title;
        Options = options.Select(o => new SortOption(o.Key, o.Icon, o.Text)
        {
            IsSelected = o.Key == selected,
            Times = timedKeys.Contains(o.Key)
                ? times.Select(t => new SortOption(t.Key, "", t.Text) { IsSelected = o.Key == selected && t.Key == selectedTime }).ToList()
                : null,
        }).ToList();
    }

    public string Title { get; }

    public CommentSortSheetViewModel() : this(new SheetService(), "best", _ => { }) { }

    public IReadOnlyList<SortOption> Options { get; }

    [RelayCommand]
    private void Pick(SortOption o)
    {
        foreach (var x in Options) x.IsSelected = x == o;
        if (o.HasTimes) return;   // 行内展开时间范围，等选时间
        _sheets.Close();
        if (_onPickTimed is not null) _onPickTimed(o.Key, null);
        else _onPick(o.Key);
    }

    [RelayCommand]
    private void PickTime(SortOption t)
    {
        var owner = Options.FirstOrDefault(o => o.Times?.Contains(t) == true);
        if (owner is null) return;
        foreach (var x in owner.Times!) x.IsSelected = x == t;
        _sheets.Close();
        _onPickTimed?.Invoke(owner.Key, t.Key);
    }

    [RelayCommand] private void Close() => _sheets.Close();
}
