using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.CreateCommunity;

/// <summary>第 1 步：先分享你的想法（社区理念 + 社区类型）。</summary>
public partial class ThoughtsStepViewModel : WizardStepViewModel
{
    private readonly SheetService _sheets;

    public ThoughtsStepViewModel(SheetService sheets) => _sheets = sheets;
    public ThoughtsStepViewModel() : this(new SheetService()) { }

    public override string Title => "先分享你的想法";
    public override string Subtitle => "欢迎与我们分享你对该社区的设想，我们将帮助你打造理想的社区。";

    public const int MaxDescription = 1000;

    [ObservableProperty]
    public partial string? Description { get; set; }

    [ObservableProperty]
    public partial CommunityType Type { get; set; } = CommunityType.Public;

    [ObservableProperty]
    public partial bool IsMature { get; set; }

    /// <summary>例：“公共”和“适合所有用户”</summary>
    public string TypeSummary =>
        $"“{CommunityTypeText.Name(Type)}”和“{(IsMature ? "成人 (18+)" : "适合所有用户")}”";

    partial void OnDescriptionChanged(string? value) => CanContinue = !string.IsNullOrWhiteSpace(value);
    partial void OnTypeChanged(CommunityType value) => OnPropertyChanged(nameof(TypeSummary));
    partial void OnIsMatureChanged(bool value) => OnPropertyChanged(nameof(TypeSummary));

    [RelayCommand]
    private void EditType() => _sheets.Show(new CommunityTypeSheetViewModel(this, _sheets));
}
