using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ynhuit.ViewModels;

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

    /// <summary>已有内容可显示（首页磁盘缓存先行）：之后刷新不再算首次加载，只露顶部骨架行。</summary>
    public void MarkLoaded() => HasLoaded = true;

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
        // 超时（HttpClient.Timeout 抛 TaskCanceledException，是 OperationCanceledException 的子类）以前被静默吞掉：
        // Error 不设、HasLoaded 不置，页面既无加载动画也无报错也无空态——就是收件箱两个 Tab“全是空白”的样子。
        // 这里的加载都没有用户可取消的入口，超时就是一次失败，老实显示错误 + 重试。
        catch (OperationCanceledException) { Error = "请求超时，请检查网络后重试"; return false; }
        catch (Services.Data.ApiException e) { Error = e.Message; return false; }
        // 网络层失败（DNS/断连/代理）以前和程序错误一起被吞成笼统“加载失败”，
        // 用户和排障都分不清是网的问题还是代码的问题。分开报，程序错误记日志留证据。
        catch (System.Net.Http.HttpRequestException e)
        {
            App.LogError("load-network", e);
            Error = "网络连接失败，请检查网络后重试";
            return false;
        }
        catch (Exception e)
        {
            App.LogError("load-failed", e);
            Error = "加载失败，请稍后重试";
            return false;
        }
        finally { IsLoading = false; }
    }
}
