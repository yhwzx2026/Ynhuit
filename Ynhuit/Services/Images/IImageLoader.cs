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
    Task<GifAnimation?> LoadAnimatedAsync(string source, int? decodeWidth = null, CancellationToken ct = default) =>
        Task.FromResult<GifAnimation?>(null);
}
