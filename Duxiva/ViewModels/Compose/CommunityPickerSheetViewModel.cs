using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;

namespace Duxiva.ViewModels.Compose;

public sealed partial class CommunityPickItem(CommunityPickerSheetViewModel owner, CommunityInfo c)
{
    public string Name => "v/" + c.Name;
    public string? IconUrl => c.Icon;
    public Avalonia.Media.IBrush IconBrush { get; } = Avalonia.Media.SolidColorBrush.Parse(c.IconColor);
    [RelayCommand] private void Pick() => owner.Pick(c.Name);
}

/// <summary>发帖页「选择社区」：列出已加入的社区（ICommunityService.GetMyCommunitiesAsync）。</summary>
public partial class CommunityPickerSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly Action<string> _onPick;

    public CommunityPickerSheetViewModel(AppServices app, Action<string> onPick)
    {
        _app = app;
        _onPick = onPick;
        _ = Load.RunAsync(async () =>
        {
            foreach (var c in await app.Data.Communities.GetMyCommunitiesAsync()) Items.Add(new CommunityPickItem(this, c));
        });
    }

    public CommunityPickerSheetViewModel() : this(new AppServices(), _ => { }) { }

    public LoadState Load { get; } = new();

    /// <summary>转帖目标多一行「我的个人主页」。服务端没有个人主页社区（u_/m/），点了只提示「该功能暂未开放」。</summary>
    public bool ShowProfileOption { get; init; }
    public string ProfileOptionSubtitle => Duxiva.Services.Data.Http.HttpCompat.PendingMessage;

    [RelayCommand]
    private void PickProfile() => _app.Toast(Duxiva.Services.Data.Http.HttpCompat.PendingMessage);
    public ObservableCollection<CommunityPickItem> Items { get; } = new();

    internal void Pick(string name)
    {
        _app.Sheets.Close();
        _onPick(name);
    }
}
