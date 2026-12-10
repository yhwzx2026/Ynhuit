using System.Collections.Generic;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Duxiva.ViewModels.CreateCommunity;

/// <summary>第 3 步：为社区命名（带预览卡片和可用名称建议）。</summary>
public partial class NameStepViewModel : WizardStepViewModel
{
    public const int MaxName = 21;
    private static readonly Regex Valid = new("^[A-Za-z0-9_]{3,21}$");

    public override string Title => "为社区命名";
    public override string Subtitle => "最好的名称应具有描述性且清晰明了";

    [ObservableProperty]
    public partial string? Name { get; set; }

    public IReadOnlyList<string> Suggestions { get; } = new[] { "BBXDev", "BlackberryApps", "DevBlackberry" };

    public string DisplayName => "v/" + (string.IsNullOrEmpty(Name) ? "社区名称" : Name);
    public string StatsText => "1 位访客和 1 个贡献";

    partial void OnNameChanged(string? value)
    {
        CanContinue = value is not null && Valid.IsMatch(value);
        OnPropertyChanged(nameof(DisplayName));
    }

    [RelayCommand]
    private void UseSuggestion(string name) => Name = name;
}
