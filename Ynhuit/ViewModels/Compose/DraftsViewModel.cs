using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Compose;

public sealed partial class DraftRow(ComposeDraft draft) : ObservableObject
{
    public ComposeDraft Draft { get; } = draft;
    public string Title => string.IsNullOrWhiteSpace(Draft.Title) ? "（无标题）" : Draft.Title!;
    public string Subtitle =>
        $"{(string.IsNullOrEmpty(Draft.Community) ? "未选板块" : "v/" + Draft.Community)} · {Draft.UpdatedAt:MM-dd HH:mm}" +
        (Draft.Media.Count > 0 ? $" · {Draft.Media.Count} 张图" : "");
}

/// <summary>草稿列表：真计数、点开恢复（标题/正文/板块/模式/图片）、删除。</summary>
public partial class DraftsViewModel : ViewModelBase
{
    private readonly AppServices _app;
    public DraftsViewModel(AppServices app)
    {
        _app = app;
        Reload();
    }
    public DraftsViewModel() : this(new AppServices()) { }

    public ObservableCollection<DraftRow> Rows { get; } = new();
    public bool IsEmpty => Rows.Count == 0;
    public string Heading => $"草稿（{Rows.Count}）";

    private void Reload()
    {
        Rows.Clear();
        foreach (var d in ComposeDraftStore.LoadAll()) Rows.Add(new DraftRow(d));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Heading));
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();

    [RelayCommand]
    private void Open(DraftRow row) => _app.Nav.Push(new CreatePostViewModel(_app, draftId: row.Draft.Id));

    [RelayCommand]
    private void Delete(DraftRow row)
    {
        ComposeDraftStore.Delete(row.Draft.Id);
        Reload();
        _app.Toast("草稿已删除");
    }
}
