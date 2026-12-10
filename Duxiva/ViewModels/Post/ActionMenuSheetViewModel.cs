using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Post;

/// <summary>菜单项：图标资源名 + 文字 + 动作（点按后先关闭菜单再执行）。</summary>
public sealed partial class MenuItemViewModel : ObservableObject
{
    private readonly SheetService _sheets;
    private readonly Action _run;

    public MenuItemViewModel(SheetService sheets, string id, string icon, string text, Action run)
    {
        _sheets = sheets;
        Id = id;
        Icon = icon;
        Text = text;
        _run = run;
    }

    /// <summary>稳定标识（copy-link / share / save …），方便测试或由后端控制显示哪些项。</summary>
    public string Id { get; }
    public string Icon { get; }
    public string Text { get; }
    /// <summary>第二行说明（如「厌倦了广告？」下方的 Premium 介绍）。</summary>
    public string? Subtitle { get; init; }
    public bool HasSubtitle => !string.IsNullOrEmpty(Subtitle);

    [RelayCommand]
    private void Run()
    {
        _sheets.Close();
        _run(); // 动作里可以再打开新的弹窗（如分享面板），会直接替换
    }
}

/// <summary>
/// 通用操作菜单弹窗：帖子「⋮」菜单、评论「⋮」菜单。
/// 评论菜单在弹窗上方显示被操作评论的预览卡片（<see cref="Comment"/>）。
/// </summary>
public partial class ActionMenuSheetViewModel : ViewModelBase
{
    public ActionMenuSheetViewModel(IReadOnlyList<MenuItemViewModel> items, CommentViewModel? comment = null)
    {
        Items = items;
        Comment = comment;
    }

    public ActionMenuSheetViewModel() : this(Array.Empty<MenuItemViewModel>()) { }

    public IReadOnlyList<MenuItemViewModel> Items { get; }
    public CommentViewModel? Comment { get; }
    public bool HasComment => Comment is not null;
}
