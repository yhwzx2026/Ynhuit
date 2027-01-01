using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace Ynhuit.Services;

/// <summary>大列表分片入队：逐条 Add 会连占主线程、滚动掉帧；每 4 条在 Background
/// 优先级让一次，输入（Input）与渲染（Render）永远排在前面，追加不堵 UI。
/// 2026-12-21 预载卡死修复：原 Dispatcher.Yield() 默认 Normal 优先级，
/// 80 条连追加时续体反复排到输入/渲染前面，低配机表现为整页卡死。</summary>
public static class UiChunking
{
    public static async Task AddRangeAsync<T>(ObservableCollection<T> target, IEnumerable<T> items, int chunk = 4)
    {
        var n = 0;
        foreach (var item in items)
        {
            using (Ynhuit.Services.Perf.StallProbe.Enter("list.add")) target.Add(item);
            if (++n % chunk == 0) await Dispatcher.Yield(DispatcherPriority.Background);
        }
    }
}
