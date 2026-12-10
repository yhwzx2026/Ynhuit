using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Settings;

/// <summary>
/// 通用设置子页面（渐进披露）：<see cref="Rows"/> 是常用项（建议 ≤ 6–8 个可见项），
/// <see cref="MoreRows"/> 是不常用 / 高级项，收在可折叠的「更多选项」里。
/// 所有分类页都是这个类的实例，由 <see cref="SettingsPages"/> 组装；首页 <see cref="SettingsViewModel"/> 也继承它。
/// </summary>
public partial class SettingsPageViewModel : ViewModelBase
{
    protected readonly AppServices App;

    public SettingsPageViewModel(AppServices app, string title)
    {
        App = app;
        Title = title;
        WeakRefresh(UserSettings.Current, this);
        WeakRefresh(app.Theme, this);
    }

    public string Title { get; }
    public List<SettingRow> Rows { get; } = new();
    public List<SettingRow> MoreRows { get; } = new();
    /// <summary>页脚小字（如版本号）。</summary>
    public string? Footer { get; set; }

    public bool HasMore => MoreRows.Count > 0;
    /// <summary>「更多选项」可见条件（如通知总开关关闭时连同子项一起隐藏）。</summary>
    public Func<bool>? MoreVisibleWhen { get; set; }
    public bool IsMoreVisible => HasMore && (MoreVisibleWhen?.Invoke() ?? true);

    [ObservableProperty] public partial bool IsMoreExpanded { get; set; }

    [RelayCommand] private void ToggleMore() => IsMoreExpanded = !IsMoreExpanded;
    [RelayCommand] private void Back() => App.Nav.GoBack();

    public void Refresh()
    {
        foreach (var r in Rows) r.Refresh();
        foreach (var r in MoreRows) r.Refresh();
        OnPropertyChanged(nameof(IsMoreVisible));
    }

    /// <summary>额外订阅一个数据源（如 GlassSettings）；弱引用，页面被回收后自动退订。</summary>
    public void Watch(INotifyPropertyChanged source) => WeakRefresh(source, this);

    private static void WeakRefresh(INotifyPropertyChanged source, SettingsPageViewModel page)
    {
        var wr = new WeakReference<SettingsPageViewModel>(page);
        PropertyChangedEventHandler? h = null;
        h = (_, _) =>
        {
            if (wr.TryGetTarget(out var p)) p.Refresh();
            else source.PropertyChanged -= h;
        };
        source.PropertyChanged += h;
    }

    // ── 组装辅助 ──（字符串版 items 是规范值：存储用，显示文字经 Loc.V 翻译）
    protected internal void ShowOptions(string title, IEnumerable<string> items, string selected, Action<string> pick)
        => App.Sheets.Show(new OptionSheetViewModel(App.Sheets, title, items.Select(t => new OptionItem(Loc.V(t), value: t)), selected, pick));

    protected internal void ShowOptions(string title, IEnumerable<OptionItem> items, string selected, Action<string> pick)
        => App.Sheets.Show(new OptionSheetViewModel(App.Sheets, title, items, selected, pick));

    protected internal void ComingSoon(string what) => App.Toast(Loc.T("common.comingSoon", what));

    internal AppServices Services => App;
}
