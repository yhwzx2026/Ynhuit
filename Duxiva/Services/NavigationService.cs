using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using Duxiva.ViewModels;

namespace Duxiva.Services;

/// <summary>简单的页面栈：Push 进入新页面，GoBack 返回（Android 返回键也走这里）。</summary>
public partial class NavigationService : ObservableObject
{
    private readonly Stack<ViewModelBase> _back = new();

    [ObservableProperty]
    public partial ViewModelBase? Current { get; private set; }

    public bool CanGoBack => _back.Count > 0;

    public void Push(ViewModelBase page)
    {
        if (Current is not null) _back.Push(Current);
        Current = page;
        OnPropertyChanged(nameof(CanGoBack));
    }

    /// <summary>清空栈并显示根页面（切换底部 Tab 时用）。</summary>
    public void SetRoot(ViewModelBase page)
    {
        _back.Clear();
        Current = page;
        OnPropertyChanged(nameof(CanGoBack));
    }

    /// <summary>替换当前页面（如向导完成后直接进入新社区，返回时不再回到向导）。</summary>
    public void Replace(ViewModelBase page)
    {
        Current = page;
    }

    /// <summary>回到栈底（底部 Tab 在子页面里被点击时）。</summary>
    public void PopToRoot()
    {
        if (_back.Count == 0) return;
        while (_back.Count > 1) _back.Pop();
        Current = _back.Pop();
        OnPropertyChanged(nameof(CanGoBack));
    }

    public bool GoBack()
    {
        if (_back.Count == 0) return false;
        Current = _back.Pop();
        OnPropertyChanged(nameof(CanGoBack));
        return true;
    }
}
