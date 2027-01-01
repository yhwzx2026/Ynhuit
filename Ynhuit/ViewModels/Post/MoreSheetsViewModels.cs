using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Post;

/// <summary>可以切换「显示原内容 / 显示翻译」的对象（帖子详情、信息流卡片、视频帖、评论）。</summary>
public interface IOriginalToggle
{
    string ThingId { get; }
    bool IsShowingOriginal { get; }
    /// <summary>切换：首次显示原文时调用 IFeedService.GetOriginalAsync，之后用缓存。</summary>
    Task ToggleOriginalAsync();
}

/// <summary>原文 / 译文的缓存与切换逻辑，各 ViewModel 共用。</summary>
public sealed class OriginalTextState(AppServices app, string thingId, string? title, string? body, Action<string?, string?> apply)
{
    private OriginalContent? _original;
    private string? _title = title;
    private string? _body = body;
    public bool IsShowingOriginal { get; private set; }

    /// <summary>详情拉到全文后更新原文缓存，否则切回原文会回到截断版。</summary>
    public void Update(string? title, string? body)
    {
        _title = title;
        _body = body;
    }

    public async Task ToggleAsync()
    {
        if (IsShowingOriginal)
        {
            IsShowingOriginal = false;
            apply(_title, _body);
            app.Toast(Loc.T("translate.shown"));
            return;
        }
        try
        {
            _original ??= await app.Data.Feed.GetOriginalAsync(thingId);
            IsShowingOriginal = true;
            apply(_original.Title ?? _title, _original.Body ?? _body);
            app.Toast(Loc.T("translate.originalShown"));
        }
        catch (Exception e) { app.ReportError(e); }
    }
}

// ============================================================================
// 举报：选择原因 → 提交
// ============================================================================

public sealed partial class ReasonChip(ReportReason r) : ObservableObject
{
    public ReportReason Dto { get; } = r;
    public string Title => Dto.Title;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>「举报」弹窗：原因（IInteractionService.GetReportReasonsAsync）单选 → ReportAsync(thingId, reasonId)。</summary>
public partial class ReportSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly string _thingId;
    private readonly string? _community;

    public ReportSheetViewModel(AppServices app, string thingId, string? community = null)
    {
        _app = app;
        _thingId = thingId;
        _community = community;
        _ = Load.RunAsync(async () =>
        {
            var list = await app.Data.Interactions.GetReportReasonsAsync(thingId);
            Reasons = list.Select(r => new ReasonChip(community is not null && r.Id == "community-rule"
                ? new ReportReason { Id = r.Id, Title = r.Title, Detail = Loc.T("report.ruleDetail", community) } : r)).ToList();
        });
    }

    public ReportSheetViewModel() : this(new AppServices(), "t3_demo") { }

    public LoadState Load { get; } = new();

    [ObservableProperty] public partial List<ReasonChip> Reasons { get; private set; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail), nameof(HasDetail))]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial ReasonChip? Selected { get; private set; }

    public string? Detail => Selected?.Dto.Detail;
    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial bool IsBusy { get; private set; }

    [RelayCommand]
    private void Pick(ReasonChip c)
    {
        foreach (var x in Reasons) x.IsSelected = x == c;
        Selected = c;
    }

    private bool CanSubmit => Selected is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task Submit()
    {
        IsBusy = true;
        try
        {
            await _app.Data.Interactions.ReportAsync(_thingId, Selected!.Dto.Id);
            _app.Sheets.Close();
            _app.Toast(Loc.T("report.thanks"));
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsBusy = false; }
    }

    [RelayCommand] private void Close() => _app.Sheets.Close();
}

// ============================================================================
// GIF：评论输入框里的内嵌面板
// ============================================================================

public partial class GifPickerViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly Action<GifDto> _pick;
    private CancellationTokenSource? _cts;

    public GifPickerViewModel(AppServices app, Action<GifDto> pick)
    {
        _app = app;
        _pick = pick;
        _ = SearchAsync(null, CancellationToken.None);
    }

    public GifPickerViewModel() : this(new AppServices(), _ => { }) { }

    [ObservableProperty] public partial string? Query { get; set; }
    [ObservableProperty] public partial List<GifDto> Gifs { get; private set; } = new();
    [ObservableProperty] public partial bool IsEmpty { get; private set; }

    /// <summary>防抖（无头截图时设为 0）。</summary>
    public static int Debounce { get; set; } = 300;

    partial void OnQueryChanged(string? value)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _ = SearchAsync(value, cts.Token);
    }

    private async Task SearchAsync(string? q, CancellationToken ct)
    {
        try
        {
            if (q is not null && Debounce > 0) await Task.Delay(Debounce, ct);
            var list = await _app.Data.Search.SearchGifsAsync(q, ct);
            if (ct.IsCancellationRequested) return;
            Gifs = list;
            IsEmpty = list.Count == 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { _app.ReportError(e); }
    }

    [RelayCommand] private void Pick(GifDto g) => _pick(g);
}

// ============================================================================
// 定制信息流：把社区加入 / 移出；新建
// ============================================================================

public sealed partial class CustomFeedRow(CustomFeedDto dto) : ObservableObject
{
    public CustomFeedDto Dto { get; } = dto;
    public string Name => Dto.Name;
    public Avalonia.Media.IBrush IconBrush { get; } = Avalonia.Media.SolidColorBrush.Parse(dto.IconColor);
    public string Initial => Dto.Name.Length > 0 ? Dto.Name[..1] : "?";
    [ObservableProperty] public partial string CountText { get; set; } = Loc.P("customFeeds.communities", dto.CommunityCount);
    [ObservableProperty] public partial bool IsMember { get; set; } = dto.Contains;
}

/// <summary>社区菜单「添加到定制信息流」。后端：IFeedService.GetCustomFeedsAsync / SetCustomFeedMemberAsync / CreateCustomFeedAsync。</summary>
public partial class CustomFeedSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly string _community;

    public CustomFeedSheetViewModel(AppServices app, string community)
    {
        _app = app;
        _community = community;
        _ = Load.RunAsync(async () =>
        {
            foreach (var f in await app.Data.Feed.GetCustomFeedsAsync(community)) Feeds.Add(new CustomFeedRow(f));
        });
    }

    public CustomFeedSheetViewModel() : this(new AppServices(), "AgeOfCivilization") { }

    public LoadState Load { get; } = new();
    public string Subtitle => Loc.T("customFeed.addTo", _community);
    public ObservableCollection<CustomFeedRow> Feeds { get; } = new();

    [ObservableProperty] public partial bool IsCreating { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string? NewName { get; set; }

    [RelayCommand]
    private async Task Toggle(CustomFeedRow row)
    {
        var target = !row.IsMember;
        row.IsMember = target;
        try
        {
            await _app.Data.Feed.SetCustomFeedMemberAsync(row.Dto.Id, _community, target);
            _app.Toast(target ? Loc.T("customFeed.added", row.Name) : Loc.T("customFeed.removed", row.Name));
        }
        catch (Exception e) { row.IsMember = !target; _app.ReportError(e); }
    }

    [RelayCommand] private void StartCreate() => IsCreating = true;

    private bool CanCreate => !string.IsNullOrWhiteSpace(NewName);

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task Create()
    {
        try
        {
            var f = await _app.Data.Feed.CreateCustomFeedAsync(new CreateCustomFeedRequest { Name = NewName!.Trim(), Community = _community });
            Feeds.Add(new CustomFeedRow(f));
            IsCreating = false;
            NewName = null;
            _app.Toast(Loc.T("customFeed.created", f.Name, _community));
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    [RelayCommand] private void Close() => _app.Sheets.Close();
}

// ============================================================================
// 编辑标识（用户 flair）
// ============================================================================

public sealed partial class FlairRow(UserFlairDto? dto) : ObservableObject
{
    public UserFlairDto? Dto { get; } = dto;
    public string Text => Dto?.Text ?? Loc.T("flair.none");
    public bool IsNone => Dto is null;
    public Avalonia.Media.IBrush Background { get; } = Avalonia.Media.SolidColorBrush.Parse(dto?.Background ?? "#00000000");
    public Avalonia.Media.IBrush Foreground { get; } = Avalonia.Media.SolidColorBrush.Parse(dto?.TextColor ?? "#8BA2AD");
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>社区菜单「编辑标识」。后端：ICommunityService.GetUserFlairsAsync / SetUserFlairAsync。</summary>
public partial class UserFlairSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly string _community;

    public UserFlairSheetViewModel(AppServices app, string community)
    {
        _app = app;
        _community = community;
        _ = Load.RunAsync(async () =>
        {
            var o = await app.Data.Communities.GetUserFlairsAsync(community);
            var rows = new List<FlairRow> { new(null) };
            rows.AddRange(o.Flairs.Select(f => new FlairRow(f)));
            Flairs = rows;
            Pick(rows.FirstOrDefault(r => r.Dto?.Id == o.CurrentId) ?? rows[0]);
            ShowFlair = o.ShowFlair;
        });
    }

    public UserFlairSheetViewModel() : this(new AppServices(), "AgeOfCivilization") { }

    public LoadState Load { get; } = new();
    public string UserName => _app.CurrentAccount.Name;
    public string Subtitle => Loc.T("flair.subtitle", _community);

    [ObservableProperty] public partial List<FlairRow> Flairs { get; private set; } = new();
    [ObservableProperty] public partial FlairRow? Selected { get; private set; }
    [ObservableProperty] public partial bool ShowFlair { get; set; } = true;

    [RelayCommand]
    private void Pick(FlairRow r)
    {
        foreach (var x in Flairs) x.IsSelected = x == r;
        Selected = r;
    }

    [RelayCommand]
    private async Task Apply()
    {
        try
        {
            await _app.Data.Communities.SetUserFlairAsync(_community, Selected?.Dto?.Id, ShowFlair);
            _app.Sheets.Close();
            _app.Toast(Selected?.Dto is null ? Loc.T("flair.cleared") : Loc.T("flair.updated", Selected.Text));
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    [RelayCommand] private void Close() => _app.Sheets.Close();
}
