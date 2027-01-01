using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace Ynhuit.Services.Images;

/// <summary>
/// 图片加载。界面只拿到「图片地址」字符串，统一由这里解析：
/// <list type="bullet">
/// <item><c>http(s)://…</c>：网络图片（后端/CDN），带内存 + 磁盘缓存；</item>
/// <item><c>avares://…</c>：应用内资源；</item>
/// <item>不含 <c>://</c> 的文件名：视为 <c>Assets/Images/</c> 下的本地资源（Mock 数据用）。</item>
/// </list>
/// 替换实现（例如加鉴权头、走图片代理、换缓存策略）只需实现本接口并赋给 <see cref="ImageLoader.Current"/>。
/// </summary>
public interface IImageLoader
{
    /// <summary>已在内存里（或本地资源可同步读取）时直接返回，避免列表滚动闪烁；否则返回 null。</summary>
    Bitmap? TryGetCached(string source, int? decodeWidth = null);

    /// <summary>异步加载；失败返回 null（界面显示占位色）。</summary>
    Task<Bitmap?> LoadAsync(string source, int? decodeWidth = null, CancellationToken ct = default);

    /// <summary>动态 GIF 多帧；非 GIF/单帧返回 null 走静态图。</summary>
    /// <summary>只把原图字节暖进磁盘缓存，不解码、不进内存 LRU（预载用，避免和可见卡片抢 CPU/淘汰可见图）。</summary>
    Task WarmDiskAsync(string source, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>已知真实宽高比（暖盘读图头记录）；未知返回 0。卡片据此定版框高，图片到达不改高。</summary>
    double TryGetAspect(string source) => 0;

    Task<GifAnimation?> LoadAnimatedAsync(string source, int? decodeWidth = null, CancellationToken ct = default) =>
        Task.FromResult<GifAnimation?>(null);

    /// <summary>头像/小图池（DecodeWidth≤360 或无宽度）当前占用字节，供自适应判断内存压力。</summary>
    long SmallPoolBytes => 0;

    /// <summary>卡片图池（DecodeWidth&gt;360）当前占用字节，供自适应判断内存压力。</summary>
    long CardPoolBytes => 0;

    /// <summary>两池占用字节合计。</summary>
    long TotalPoolBytes => SmallPoolBytes + CardPoolBytes;

    /// <summary>当前解码并发上限。</summary>
    int DecodeConcurrency => 4;

    /// <summary>调整解码并发（实现钳制 2–4）；调低不打断正在解码的请求。</summary>
    void SetDecodeConcurrency(int concurrency) { }
}
