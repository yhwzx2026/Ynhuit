using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Duxiva.ViewModels;

/// <summary>
/// 页面加载状态：IsLoading / Error，配合 RunAsync 统一处理异常。
/// 视图可绑定 IsLoading（转圈）和 HasError / Error（错误 + 重试按钮）。
/// </summary>
public partial class LoadState : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInitialLoading))]
    public partial bool IsLoading { get; private set; }

    /// <summary>首次加载成功过（之后的刷新 / 加载更多不再显示整页加载动画）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInitialLoading))]
    public partial bool HasLoaded { get; private set; }

    /// <summary>整页「奔跑的小机器人」加载动画（c:MascotLoader）。</summary>
    public bool IsInitialLoading => IsLoading && !HasLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(Error);

    public async Task<bool> RunAsync(Func<Task> work)
    {
        if (IsLoading) return false;
        IsLoading = true;
        Error = null;
        try { await work(); HasLoaded = true; return true; }
        catch (OperationCanceledException) { return false; }
        catch (Services.Data.ApiException e) { Error = e.Message; return false; }
        catch (Exception) { Error = "加载失败，请稍后重试"; return false; }
        finally { IsLoading = false; }
    }
}
