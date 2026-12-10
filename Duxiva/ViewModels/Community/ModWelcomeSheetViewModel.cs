using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Community;

public partial class ModTask : ObservableObject
{
    public ModTask(Avalonia.Media.Geometry icon, string title, string? subtitle, string action)
    {
        Icon = icon; Title = title; Subtitle = subtitle; Action = action;
    }
    public Avalonia.Media.Geometry Icon { get; }
    public string Title { get; }
    public string? Subtitle { get; }
    public bool HasSubtitle => !string.IsNullOrEmpty(Subtitle);
    public string Action { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    public partial bool IsDone { get; set; }

    public string ActionText => IsDone ? "✓" : Action;

    [RelayCommand] private void Run() => IsDone = true;
}

/// <summary>「欢迎加入版主团队！」底部弹窗：红色社区名徽章、引用卡片、下一步任务。</summary>
public partial class ModWelcomeSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public ModWelcomeSheetViewModel(AppServices app, string community)
    {
        _app = app;
        Community = "v/" + community;
        Tasks = new()
        {
            new(Icon("Ph.ArrowSquareOut"), "Say hi to the mod team", null, "开始"),
            new(Icon("Ph.Scroll"), "Review the rules", "规则是指引社区基调和价值观的准则", "审查"),
            new(Icon("Ph.Lightbulb"), "Review the Ultimate Guide", "了解 Ynhuit 上关于加入版主团队的更多信息", "了解"),
        };
    }

    public ModWelcomeSheetViewModel() : this(new AppServices(), "BBWorldDev") { }

    private static Avalonia.Media.Geometry Icon(string key) =>
        Avalonia.Application.Current is { } app && app.TryGetResource(key, null, out var g) && g is Avalonia.Media.Geometry geo
            ? geo : Avalonia.Media.Geometry.Parse("M0,0");

    public string Community { get; }
    public string Quote => $"Welcome to the {Community} mod team. Read this guide to get started, and reach out to your fellow mods with any questions.";
    public string Signature => $"- {Community} 版主团队";
    public List<ModTask> Tasks { get; }

    [RelayCommand] private void Close() => _app.Sheets.Close();
}
