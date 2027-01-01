using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Moderation;

/// <summary>板块成员一行：头像首字 + 昵称 + 等级 + 设 / 取消管理员。</summary>
public sealed partial class BaFollowerRow(BaManagersViewModel owner, BaFollower follower) : ObservableObject
{
    public string UserId => follower.UserId;
    public string Nickname => follower.Nickname;
    public string AvatarUrl => follower.AvatarUrl;
    public string Initial => Nickname.Length > 0 ? Nickname[..1] : "?";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManager), nameof(LevelText), nameof(ActionText))]
    public partial int UserLevel { get; set; } = follower.UserLevel;

    public bool IsManager => UserLevel == 2;
    public string LevelText => IsManager ? "管理员" : "成员";
    public string ActionText => IsManager ? "取消管理员" : "设为管理员";

    [ObservableProperty] public partial bool IsBusy { get; set; }

    [RelayCommand] private Task Toggle() => owner.ToggleManagerAsync(this);
}

/// <summary>管理员管理（云湖 ba/follower-list + ba/manage-setting）：成员列表、搜昵称、设 / 取消管理员。
/// follower-list 要求分区管理者，manage-setting 要求分区创建者；服务端拒绝时显示服务端原话。</summary>
public partial class BaManagersViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private readonly AppServices _app;
    private long _baId;
    private int _page;

    public BaManagersViewModel(AppServices app, string community)
    {
        _app = app;
        Community = community;
        _ = LoadAsync();
    }

    public BaManagersViewModel() : this(new AppServices(), "AgeOfCivilization") { }

    public string Community { get; }
    public string Title => "v/" + Community;
    public LoadState Load { get; } = new();
    public ObservableCollection<BaFollowerRow> Followers { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    public partial int Total { get; private set; }

    public string CountText => $"共 {Total} 位成员";
    public bool IsEmpty => Load.HasLoaded && Followers.Count == 0;

    [ObservableProperty] public partial bool HasMore { get; private set; }
    [ObservableProperty] public partial bool IsLoadingMore { get; private set; }
    [ObservableProperty] public partial string? SearchText { get; set; }

    private string? CurrentSearch() => string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();

    private async Task EnsureBaIdAsync()
    {
        if (_baId > 0) return;
        var info = await _app.Data.Communities.GetCommunityAsync(Community);
        if (!long.TryParse(info.Id, out var id) || id <= 0)
            throw new Services.Data.ApiException("分区不存在", 404, null, "not_found");
        _baId = id;
    }

    private async Task LoadPageAsync(int page, string? memberName)
    {
        await EnsureBaIdAsync();
        var (list, total) = await _app.Data.Communities.GetBaFollowersAsync(_baId, PageSize, page, memberName);
        if (page == 1) Followers.Clear();
        foreach (var f in list) Followers.Add(new BaFollowerRow(this, f));
        Total = total;
        HasMore = Followers.Count < total;
        _page = page;
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private Task LoadAsync() => Load.RunAsync(async () => await LoadPageAsync(1, CurrentSearch()));

    [RelayCommand]
    private Task Search() => Load.RunAsync(async () => await LoadPageAsync(1, CurrentSearch()));

    [RelayCommand]
    private async Task LoadMore()
    {
        if (!HasMore || IsLoadingMore || Load.IsLoading) return;
        IsLoadingMore = true;
        try { await LoadPageAsync(_page + 1, CurrentSearch()); }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsLoadingMore = false; }
    }

    internal async Task ToggleManagerAsync(BaFollowerRow row)
    {
        if (row.IsBusy) return;
        row.IsBusy = true;
        var target = row.IsManager ? 0 : 2;
        try
        {
            await _app.Data.Communities.SetBaManagerAsync(_baId, row.UserId, target);
            row.UserLevel = target;
            _app.Toast(target == 2 ? $"已将 {row.Nickname} 设为管理员" : $"已取消 {row.Nickname} 的管理员");
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { row.IsBusy = false; }
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();
}
