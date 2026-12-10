using CommunityToolkit.Mvvm.ComponentModel;
using Duxiva.ViewModels;

namespace Duxiva.Services;

/// <summary>
/// 底部弹窗服务：Show 打开一个弹窗 ViewModel，Close 关闭。
/// MainView 里的 BottomSheetHost 双向绑定 Current，负责动画和拖拽关闭。
/// </summary>
public partial class SheetService : ObservableObject
{
    [ObservableProperty]
    public partial ViewModelBase? Current { get; set; }

    public bool IsOpen => Current is not null;

    partial void OnCurrentChanged(ViewModelBase? value) => OnPropertyChanged(nameof(IsOpen));

    public void Show(ViewModelBase sheet) => Current = sheet;

    public void Close() => Current = null;
}
