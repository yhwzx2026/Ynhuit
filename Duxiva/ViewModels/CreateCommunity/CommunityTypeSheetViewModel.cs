using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.CreateCommunity;

/// <summary>「社区类型」底部弹窗：编辑的是副本，点「保存」才写回第 1 步。</summary>
public partial class CommunityTypeSheetViewModel : ViewModelBase
{
    private readonly ThoughtsStepViewModel _owner;
    private readonly SheetService _sheets;

    public CommunityTypeSheetViewModel(ThoughtsStepViewModel owner, SheetService sheets)
    {
        _owner = owner;
        _sheets = sheets;
        IsPublic = owner.Type == CommunityType.Public;
        IsRestricted = owner.Type == CommunityType.Restricted;
        IsPrivate = owner.Type == CommunityType.Private;
        IsMature = owner.IsMature;
    }

    public CommunityTypeSheetViewModel() : this(new ThoughtsStepViewModel(), new SheetService()) { }

    [ObservableProperty] public partial bool IsPublic { get; set; }
    [ObservableProperty] public partial bool IsRestricted { get; set; }
    [ObservableProperty] public partial bool IsPrivate { get; set; }
    [ObservableProperty] public partial bool IsMature { get; set; }

    [RelayCommand]
    private void ToggleMature() => IsMature = !IsMature;

    [RelayCommand]
    private void Save()
    {
        _owner.Type = IsPrivate ? CommunityType.Private
                    : IsRestricted ? CommunityType.Restricted
                    : CommunityType.Public;
        _owner.IsMature = IsMature;
        _sheets.Close();
    }
}
