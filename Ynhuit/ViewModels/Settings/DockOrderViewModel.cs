using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Settings;

/// <summary>Dock 里的一个图标。</summary>
public sealed partial class DockItem : ObservableObject
{
    public DockItem(string key, string title, string icon) { Key = key; Title = title; Icon = icon; }
    public string Key { get; }
    public string Title { get; }
    public string Icon { get; }
    [ObservableProperty] public partial bool CanMoveUp { get; set; }
    [ObservableProperty] public partial bool CanMoveDown { get; set; }
}

/// <summary>
/// 「Dock 图标顺序」：拖动 / 上移 / 下移调整顺序，立即写入 UserSettings.DockOrder（字符串列表）；
/// CapsuleDock 订阅 UserSettings.PropertyChanged，实时重排胶囊里的主页 / 通知 / 我的。
/// 旧存量里的 create / discover 键会被忽略（创建是左侧圆钮、Discover 已移到抽屉，不在胶囊里）。
/// </summary>
public partial class DockOrderViewModel : ViewModelBase
{
    private static readonly DockItem[] All =
    {
        new("home", "dock.home", "Ph.House"),
        new("inbox", "dock.inbox", "Ph.Bell"),
        new("profile", "dock.me", "Ph.User"),
    };

    private readonly AppServices _app;

    public DockOrderViewModel(AppServices app)
    {
        _app = app;
        var order = UserSettings.Current.DockOrder;
        // 已存顺序在前，缺失的（以后新增的图标）补在后面，未知键忽略
        var items = order.Select(k => All.FirstOrDefault(a => a.Key == k)).Where(a => a is not null).Select(a => a!)
            .Concat(All.Where(a => !order.Contains(a.Key)))
            .Select(a => new DockItem(a.Key, Loc.T(a.Title), a.Icon));   // All 里的 Title 是 i18n 键
        Items = new ObservableCollection<DockItem>(items);
        UpdateFlags();
    }

    public ObservableCollection<DockItem> Items { get; }

    [RelayCommand] private void Back() => _app.Nav.GoBack();

    [RelayCommand] private void MoveUp(DockItem item) => Move(item, -1);
    [RelayCommand] private void MoveDown(DockItem item) => Move(item, +1);

    [RelayCommand]
    private void Reset()
    {
        var def = UserSettings.DefaultDockOrder;
        var sorted = Items.OrderBy(i => def.ToList().IndexOf(i.Key)).ToList();
        Items.Clear();
        foreach (var i in sorted) Items.Add(i);
        Commit();
    }

    /// <summary>拖拽结束时由视图调用：把 item 移到 newIndex。</summary>
    public void MoveTo(DockItem item, int newIndex)
    {
        var i = Items.IndexOf(item);
        newIndex = System.Math.Clamp(newIndex, 0, Items.Count - 1);
        if (i < 0 || i == newIndex) return;
        Items.Move(i, newIndex);
        Commit();
    }

    private void Move(DockItem item, int delta) => MoveTo(item, Items.IndexOf(item) + delta);

    private void Commit()
    {
        UpdateFlags();
        UserSettings.Current.DockOrder = Items.Select(i => i.Key).ToList();
    }

    private void UpdateFlags()
    {
        for (var i = 0; i < Items.Count; i++)
        {
            Items[i].CanMoveUp = i > 0;
            Items[i].CanMoveDown = i < Items.Count - 1;
        }
    }
}
