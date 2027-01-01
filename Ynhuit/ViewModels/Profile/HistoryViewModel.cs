using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Profile;

public sealed partial class HistoryRow(HistoryEntry entry) : ObservableObject
{
    public HistoryEntry Entry { get; } = entry;
    public string Title => string.IsNullOrWhiteSpace(Entry.Title) ? "（无标题）" : Entry.Title;
    public string Subtitle => $"{Entry.Board} · {Entry.Author} · {Entry.ViewedAt:MM-dd HH:mm}";
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>历史记录：本地浏览帖子，紧凑行，批量选择删除，点开进帖子。</summary>
public partial class HistoryViewModel : ViewModelBase
{
    private readonly AppServices _app;
    public HistoryViewModel(AppServices app)
    {
        _app = app;
        Reload();
    }
    public HistoryViewModel() : this(new AppServices()) { }

    public ObservableCollection<HistoryRow> Rows { get; } = new();
    public bool IsEmpty => Rows.Count == 0;
    public string Heading => $"历史记录（{Rows.Count}）";

    private void Reload()
    {
        Rows.Clear();
        foreach (var e in HistoryStore.LoadAll()) Rows.Add(new HistoryRow(e));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Heading));
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();

    [RelayCommand]
    private async Task OpenAsync(HistoryRow row)
    {
        try
        {
            var post = await _app.Data.Feed.GetPostAsync(row.Entry.PostId);
            _app.Nav.Push(new Post.PostDetailViewModel(_app, post));
        }
        catch (System.Exception e) { _app.ReportError(e); }
    }

    [RelayCommand]
    private void DeleteSelected()
    {
        var ids = Rows.Where(r => r.IsSelected).Select(r => r.Entry.PostId).ToList();
        if (ids.Count == 0) { _app.Toast("先勾选要删除的记录"); return; }
        HistoryStore.DeleteMany(ids);
        Reload();
        _app.Toast($"已删除 {ids.Count} 条");
    }

    [RelayCommand]
    private void SelectAll()
    {
        var all = Rows.All(r => r.IsSelected);
        foreach (var r in Rows) r.IsSelected = !all;
    }
}
