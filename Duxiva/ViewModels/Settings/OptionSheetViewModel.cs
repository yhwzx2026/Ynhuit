using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Settings;

/// <summary>单选项。</summary>
public partial class OptionItem : ObservableObject
{
    /// <param name="value">存储 / 回调用的值（默认同 <paramref name="text"/>）；多语言时 text 是显示文字、value 是规范值。</param>
    public OptionItem(string text, string? description = null, string? value = null) { Text = text; Description = description; Value = value ?? text; }
    public string Text { get; }
    public string Value { get; }
    public string? Description { get; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>
/// 通用单选底部弹窗：设置页「默认视图 / 缩略图 / 主题 / 打开链接 / 评论排序」共用。
/// 点按某项立即生效并关闭（与原版一致）。
/// </summary>
public partial class OptionSheetViewModel : ViewModelBase
{
    private readonly SheetService _sheets;
    private readonly Action<string> _onPick;

    public OptionSheetViewModel(SheetService sheets, string title, IEnumerable<OptionItem> options,
                                string selected, Action<string> onPick)
    {
        _sheets = sheets;
        _onPick = onPick;
        Title = title;
        Options = options.ToList();
        foreach (var o in Options) o.IsSelected = o.Value == selected;
    }

    public OptionSheetViewModel() : this(new SheetService(), Loc.T("settings.appearance.defaultView"),
        SettingsPages.DefaultViews.Select(v => new OptionItem(Loc.V(v), value: v)), SettingsPages.DefaultViews[0], _ => { }) { }

    public string Title { get; }
    public IReadOnlyList<OptionItem> Options { get; }

    [RelayCommand]
    private void Pick(OptionItem item)
    {
        foreach (var o in Options) o.IsSelected = o == item;
        _onPick(item.Value);
        _sheets.Close();
    }
}
