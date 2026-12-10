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

/// <summary>队列里的一项：内容预览 + 举报原因；「⋯」打开操作菜单，移除时在卡片里填原因。</summary>
public sealed partial class ModQueueRowViewModel : ObservableObject
{
    private readonly ModQueueViewModel _owner;

    public ModQueueRowViewModel(ModQueueViewModel owner, ModQueueItem item)
    {
        _owner = owner;
        Item = item;
    }

    public ModQueueItem Item { get; }
    public bool IsPost => Item.TargetType == "post";
    public string KindText => IsPost ? "帖子" : "评论";
    public string Title => Item.Target?.Title ?? "[内容已不存在]";
    public string Body => Item.Target?.Body ?? "";
    public bool HasBody => !string.IsNullOrWhiteSpace(Body);
    public string Meta
    {
        get
        {
            var t = Item.Target;
            var who = t?.Author is { } a ? "u/" + a : "[已注销]";
            return $"{KindText} · {who} · {ModText.Time(Item.LastReportedAt)}";
        }
    }
    public string CountText => $"{Item.ReportCount} 次举报";
    public List<string> Reasons => Item.Reasons.Select(r => $"{ModText.Reason(r)} ×{r.Count}").ToList();
    public List<string> Notes => Item.Notes.Select(n => "“" + n + "”").ToList();
    public bool HasNotes => Item.Notes.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Badges), nameof(HasBadges))]
    public partial ModActionResult? State { get; set; }

    private bool Locked => State?.Locked ?? Item.Target?.Locked ?? false;
    private bool Removed => State?.Removed ?? Item.Target?.Removed ?? false;
    private bool Filtered => State?.Filtered ?? Item.Target?.Filtered ?? false;

    /// <summary>状态标签：已移除 / 待批准 / 已锁定 / 已处理（结果）。</summary>
    public string Badges
    {
        get
        {
            var b = new List<string>();
            if (Removed) b.Add("已移除");
            if (Filtered) b.Add("待批准");
            if (Locked) b.Add("已锁定");
            if (Item.Status == ModQueueStatus.Resolved && Item.Resolution is { } r)
                b.Add("已" + ModText.Action(r) + (Item.ResolvedBy is { } by ? $"（u/{by}）" : ""));
            return string.Join(" · ", b);
        }
    }
    public bool HasBadges => Badges.Length > 0;

    [ObservableProperty]
    public partial bool IsRemoving { get; set; }

    [ObservableProperty]
    public partial string? RemoveReason { get; set; }

    [ObservableProperty]
    public partial bool NotifyAuthor { get; set; } = true;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [RelayCommand]
    private void OpenMenu()
    {
        var s = _owner.App.Sheets;
        var items = new List<MenuItemViewModel>
        {
            new(s, "approve", "Ph.Check", "批准", () => _ = _owner.ActAsync(this, ModActions.Approve)),
            new(s, "remove", "Ph.Trash", "移除", () => IsRemoving = true),
            new(s, "dismiss", "Ph.EyeSlash", "忽略举报", () => _ = _owner.ActAsync(this, ModActions.DismissReports)),
        };
        if (IsPost)
            items.Add(Locked
                ? new(s, "unlock", "Ph.Lock", "解锁", () => _ = _owner.ActAsync(this, ModActions.Unlock))
                : new(s, "lock", "Ph.Lock", "锁定", () => _ = _owner.ActAsync(this, ModActions.Lock)));
        s.Show(new ActionMenuSheetViewModel(items));
    }

    [RelayCommand] private void CancelRemove() { IsRemoving = false; RemoveReason = null; }

    [RelayCommand]
    private async Task ConfirmRemove()
    {
        if (await _owner.ActAsync(this, ModActions.Remove, RemoveReason?.Trim(), NotifyAuthor)) IsRemoving = false;
    }
}

/// <summary>举报队列：待处理 / 已处理切换，分页。</summary>
public partial class ModQueueViewModel : ViewModelBase
{
    public ModQueueViewModel(AppServices app, string community)
    {
        App = app;
        Community = community;
        _ = LoadAsync();
    }

    public ModQueueViewModel() : this(new AppServices(), "AgeOfCivilization") { }

    internal AppServices App { get; }
    public string Community { get; }
    public LoadState Load { get; } = new();
    public ObservableCollection<ModQueueRowViewModel> Items { get; } = new();
    private string? _cursor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpenTab), nameof(EmptyText))]
    public partial bool ShowResolved { get; set; }

    public bool IsOpenTab => !ShowResolved;
    public string EmptyText => ShowResolved ? "还没有处理过的内容" : "队列已清空，干得漂亮！";

    [ObservableProperty]
    public partial bool HasMore { get; private set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    partial void OnShowResolvedChanged(bool value) => _ = LoadAsync();

    [RelayCommand] private void ShowOpen() => ShowResolved = false;
    [RelayCommand] private void ShowDone() => ShowResolved = true;

    [RelayCommand]
    private Task LoadAsync() => Load.RunAsync(async () =>
    {
        Items.Clear(); IsEmpty = false;
        var page = await App.Data.Moderation.GetModQueueAsync(Community, ShowResolved ? ModQueueStatus.Resolved : ModQueueStatus.Open);
        foreach (var i in page.Items) Items.Add(new ModQueueRowViewModel(this, i));
        _cursor = page.NextCursor; HasMore = page.HasMore; IsEmpty = Items.Count == 0;
    });

    [RelayCommand]
    private Task LoadMoreAsync() => Load.RunAsync(async () =>
    {
        var page = await App.Data.Moderation.GetModQueueAsync(Community, ShowResolved ? ModQueueStatus.Resolved : ModQueueStatus.Open, cursor: _cursor);
        foreach (var i in page.Items) Items.Add(new ModQueueRowViewModel(this, i));
        _cursor = page.NextCursor; HasMore = page.HasMore;
    });

    /// <summary>执行版主动作；批准 / 移除 / 忽略举报后从待处理列表移走。</summary>
    internal async Task<bool> ActAsync(ModQueueRowViewModel row, string action, string? reason = null, bool notify = false)
    {
        if (row.IsBusy) return false;
        row.IsBusy = true;
        try
        {
            var req = new ModActionRequest(action, string.IsNullOrEmpty(reason) ? null : reason, notify);
            var m = App.Data.Moderation;
            var res = row.IsPost ? await m.ModeratePostAsync(row.Item.TargetId, req) : await m.ModerateCommentAsync(row.Item.TargetId, req);
            row.State = res;
            if (!ShowResolved && action is ModActions.Approve or ModActions.Remove or ModActions.DismissReports)
            {
                Items.Remove(row);
                IsEmpty = Items.Count == 0;
            }
            App.Toast("已" + ModText.Action(action));
            return true;
        }
        catch (Exception e) { App.ReportError(e); return false; }
        finally { row.IsBusy = false; }
    }

    [RelayCommand] private void Back() => App.Nav.GoBack();
}
