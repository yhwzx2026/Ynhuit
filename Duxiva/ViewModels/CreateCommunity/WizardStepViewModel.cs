using CommunityToolkit.Mvvm.ComponentModel;

namespace Duxiva.ViewModels.CreateCommunity;

/// <summary>向导中的一步。CanContinue 决定底部「继续」按钮是否可用。</summary>
public abstract partial class WizardStepViewModel : ViewModelBase
{
    public abstract string Title { get; }
    public abstract string Subtitle { get; }

    [ObservableProperty]
    public partial bool CanContinue { get; protected set; }
}
