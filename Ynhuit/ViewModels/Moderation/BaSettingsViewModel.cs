using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.ViewModels.Moderation;

/// <summary>板块设置（云湖 ba/manage）：可见范围 + 发帖权限。要求分区所有者。
/// 云湖没有提供读取当前设置的接口，这里显示默认值，保存后按选择生效。</summary>
public partial class BaSettingsViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public BaSettingsViewModel(AppServices app, string community)
    {
        _app = app;
        Community = community;
        VisibleOptions = new List<SortOption>
        {
            new("0", "", "所有人可见"),
            new("1", "", "仅我可见"),
        };
        PublishOptions = new List<SortOption>
        {
            new("0", "", "所有人可发帖和评论"),
            new("1", "", "仅我可发帖，任何人可评论"),
            new("2", "", "仅我可发帖和评论"),
        };
        PickVisible(VisibleOptions[0]);
        PickPublish(PublishOptions[0]);
        _ = LoadAsync();
    }

    public BaSettingsViewModel() : this(new AppServices(), "AgeOfCivilization") { }

    public string Community { get; }
    public string Title => "v/" + Community;
    public LoadState Load { get; } = new();
    public List<SortOption> VisibleOptions { get; }
    public List<SortOption> PublishOptions { get; }

    public int VisibleRange { get; private set; }
    public int PublishAuthority { get; private set; }
    public long BaId { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    [RelayCommand]
    private async Task LoadAsync()
    {
        await Load.RunAsync(async () =>
        {
            var info = await _app.Data.Communities.GetCommunityAsync(Community);
            if (!long.TryParse(info.Id, out var id) || id <= 0)
                throw new Services.Data.ApiException("分区不存在", 404, null, "not_found");
            BaId = id;
        });
        SaveCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void PickVisible(SortOption o)
    {
        foreach (var x in VisibleOptions) x.IsSelected = x == o;
        VisibleRange = int.Parse(o.Key);
    }

    [RelayCommand]
    private void PickPublish(SortOption o)
    {
        foreach (var x in PublishOptions) x.IsSelected = x == o;
        PublishAuthority = int.Parse(o.Key);
    }

    private bool CanSave => !IsSaving && Load.HasLoaded && BaId > 0;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        IsSaving = true;
        try
        {
            await _app.Data.Communities.SaveBaSettingsAsync(BaId, VisibleRange, PublishAuthority);
            _app.Toast("板块设置已保存");
            _app.Nav.GoBack();
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsSaving = false; }
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();
}
