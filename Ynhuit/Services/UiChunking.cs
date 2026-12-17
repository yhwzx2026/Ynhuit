using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace Ynhuit.Services;

/// <summary>大列表分片入队：一次拉几百条时，逐条 Add 会连占主线程、滚动掉帧；
/// 每 8 条让一次（Dispatcher.Yield），输入与渲染能插进来。分页本身约 20 条时只是一次无操作等待，
/// 视图实例化另有虚拟化兜底（只建视口附近约 3 张卡）。</summary>
public static class UiChunking
{
    public static async Task AddRangeAsync<T>(ObservableCollection<T> target, IEnumerable<T> items, int chunk = 8)
    {
        var n = 0;
        foreach (var item in items)
        {
            target.Add(item);
            if (++n % chunk == 0) await Dispatcher.Yield();
        }
    }
}
