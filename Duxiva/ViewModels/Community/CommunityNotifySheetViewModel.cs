using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;
using Duxiva.ViewModels.Post;

namespace Duxiva.ViewModels.Community;

/// <summary>
/// 社区铃铛弹窗：静音开关 + 通知级别（全部新帖子 / 爆款帖 / 关）。
/// 后端：ICommunityService.SetMutedAsync、SetNotificationLevelAsync。状态写回 CommunityInfo，页面上的铃铛图标随之变化。
/// </summary>
public partial class CommunityNotifySheetViewModel : ViewModelBase
{
    public static IReadOnlyList<(string Key, string Icon, string Text)> Levels { get; } =
    [
        ("all", "Ph.BellRinging", "全部新帖子"),
        ("popular", "Ph.Bell", "爆款帖"),
        ("off", "Ph.BellSlash", "关"),
    ];

    public static string IconFor(string level) => Levels.FirstOrDefault(l => l.Key == level).Icon ?? "Ph.BellSlash";

    private readonly AppServices _app;
    private readonly CommunityInfo _info;
    private readonly Action? _changed;
    private bool _ready;

    public CommunityNotifySheetViewModel(AppServices app, CommunityInfo info, Action? changed = null)
    {
        _app = app;
        _info = info;
        _changed = changed;
        IsMuted = info.IsMuted;
        Options = Levels.Select(l => new SortOption(l.Key, l.Icon, l.Text) { IsSelected = l.Key == info.NotificationLevel }).ToList();
        _ready = true;
    }

    public CommunityNotifySheetViewModel() : this(new AppServices(), MockCatalog.AgeOfCivilization) { }

    public IReadOnlyList<SortOption> Options { get; }

    [ObservableProperty] public partial bool IsMuted { get; set; }

    partial void OnIsMutedChanged(bool value)
    {
        if (!_ready) return;
        _ = SetMutedAsync(value);
    }

    private async Task SetMutedAsync(bool value)
    {
        _info.IsMuted = value;
        try
        {
            await _app.Data.Communities.SetMutedAsync(_info.Name, value);
            _app.Toast(value ? $"已将 v/{_info.Name} 静音" : $"已取消静音 v/{_info.Name}");
            _changed?.Invoke();
        }
        catch (Exception e) { _info.IsMuted = !value; _app.ReportError(e); }
    }

    [RelayCommand]
    private async Task Pick(SortOption o)
    {
        var old = _info.NotificationLevel;
        foreach (var x in Options) x.IsSelected = x == o;
        _info.NotificationLevel = o.Key;
        _app.Sheets.Close();
        _changed?.Invoke();
        try { await _app.Data.Communities.SetNotificationLevelAsync(_info.Name, o.Key); }
        catch (Exception e) { _info.NotificationLevel = old; _changed?.Invoke(); _app.ReportError(e); }
    }
}

/// <summary>「获取 v/xxx 的最佳内容」：加入社区后提示开启爆款帖提醒。</summary>
public partial class BestContentSheetViewModel(AppServices app, CommunityInfo info, Action? changed = null) : ViewModelBase
{
    public BestContentSheetViewModel() : this(new AppServices(), MockCatalog.AgeOfCivilization) { }

    public string Title => $"获取“v/{info.Name}”的最佳内容";

    [RelayCommand]
    private async Task Enable()
    {
        app.Sheets.Close();
        var old = info.NotificationLevel;
        info.NotificationLevel = "popular";
        changed?.Invoke();
        try
        {
            await app.Data.Communities.SetNotificationLevelAsync(info.Name, "popular");
            app.Toast("已开启社区提醒");
        }
        catch (Exception e) { info.NotificationLevel = old; changed?.Invoke(); app.ReportError(e); }
    }

    [RelayCommand] private void Close() => app.Sheets.Close();
}
