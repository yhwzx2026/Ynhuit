using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;

namespace Duxiva.ViewModels.Shell;

/// <summary>侧边栏「定制信息流」：IFeedService.GetCustomFeedsAsync 的列表（Mock 有数据；服务端暂无 me/custom-feeds，Http 下 Toast「该功能暂未开放」）。</summary>
public partial class CustomFeedsViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public CustomFeedsViewModel(AppServices app)
    {
        _app = app;
        _ = RefreshAsync();
    }

    public ObservableCollection<CustomFeedDto> Feeds { get; } = new();
    public LoadState Load { get; } = new();
    public bool IsEmpty => Load.HasLoaded && Feeds.Count == 0;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var ok = await Load.RunAsync(async () =>
        {
            var list = await _app.Data.Feed.GetCustomFeedsAsync();
            Feeds.Clear();
            foreach (var f in list) Feeds.Add(f);
        });
        if (!ok && Load.Error is { } err) _app.Toast(err);
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();
}
