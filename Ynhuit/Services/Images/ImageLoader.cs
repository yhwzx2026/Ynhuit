using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Ynhuit.Services.Images;

/// <summary>默认图片加载器：本地资源同步读取；网络图片 HttpClient 下载 → 磁盘缓存 → 内存 LRU。</summary>
public sealed class ImageLoader : IImageLoader
{
    public const string AssetRoot = "avares://Ynhuit/Assets/Images/";

    /// <summary>全局实例（RemoteImage 附加属性使用）。启动时可替换。</summary>
    public static IImageLoader Current { get; set; } = new ImageLoader();

    private readonly HttpClient _http;
    private readonly string? _diskDir;
    private readonly int _capacity;
    private readonly LinkedList<string> _lru = new();
    private readonly Dictionary<string, (Bitmap Bitmap, LinkedListNode<string> Node)> _memory = new();
    private readonly Dictionary<string, Task<Bitmap?>> _inflight = new();
    private readonly Dictionary<string, GifAnimation> _animated = new();
    private readonly Dictionary<string, Task<GifAnimation?>> _animatedInflight = new();
    private readonly LinkedList<string> _animatedLru = new();
    private readonly object _gate = new();

    // 内存 LRU 上限 40 张：之前 120 张全尺寸位图常驻，首屏多图帖直接把低内存手机吃爆 OOM 被系统杀掉。
    // 解码宽度由 RemoteImage.DecodeWidth 控制（卡片 1080 / 详情 1440），这里只管张数。
    public ImageLoader(HttpClient? http = null, string? diskCacheDir = null, int memoryCapacity = 40)
    {
        // gzip：图床响应本身多是 JPEG（压不动），但错误页 / JSON 这类文本响应能省；与 YunhuApiClient 同款配置。
        _http = http ?? new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        })
        { Timeout = TimeSpan.FromSeconds(20) };
        _capacity = memoryCapacity;
        try
        {
            _diskDir = diskCacheDir ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "images");
            Directory.CreateDirectory(_diskDir);
        }
        catch { _diskDir = null; }
    }

    public static bool IsRemote(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string s) => s.Contains("://") ? s : AssetRoot + s;
    private static string Key(string uri, int? w) => w is null ? uri : $"{uri}#w{w}";

    public Bitmap? TryGetCached(string source, int? decodeWidth = null)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        var uri = Normalize(source);
        var key = Key(uri, decodeWidth);
        lock (_gate)
        {
            if (_memory.TryGetValue(key, out var hit))
            {
                _lru.Remove(hit.Node); _lru.AddFirst(hit.Node);
                return hit.Bitmap;
            }
        }
        if (IsRemote(uri)) return null;
        // 本地资源很小且同步可读：直接解码，保证首帧就有图（也让无头截图稳定）
        try
        {
            using var s = AssetLoader.Open(new Uri(uri));
            var bmp = Decode(s, decodeWidth);
            Put(key, bmp);
            return bmp;
        }
        catch { return null; }
    }

    public Task<Bitmap?> LoadAsync(string source, int? decodeWidth = null, CancellationToken ct = default)
    {
        var cached = TryGetCached(source, decodeWidth);
        if (cached is not null || string.IsNullOrWhiteSpace(source) || !IsRemote(Normalize(source)))
            return Task.FromResult(cached);

        var uri = Normalize(source);
        var key = Key(uri, decodeWidth);
        lock (_gate)
        {
            // 同一地址并发请求合并成一次下载
            if (_inflight.TryGetValue(key, out var running)) return running;
            var task = DownloadAsync(uri, key, decodeWidth);
            _inflight[key] = task;
            return task;
        }
    }

    public Task<GifAnimation?> LoadAnimatedAsync(string source, int? decodeWidth = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(source)) return Task.FromResult<GifAnimation?>(null);
        var uri = Normalize(source);
        var key = Key(uri, decodeWidth) + "#gif";
        lock (_gate)
        {
            if (_animated.TryGetValue(key, out var hit))
            {
                // LRU 触摸：正在播的动画别被淘汰后反复重解码（闪烁/卡顿来源之一）
                _animatedLru.Remove(key); _animatedLru.AddFirst(key);
                return Task.FromResult<GifAnimation?>(hit);
            }
            // 同图并发合并一次解码：列表里同头像多实例不再各解一份
            if (_animatedInflight.TryGetValue(key, out var running)) return running;
            var task = LoadAnimatedCoreAsync(uri, key, decodeWidth);
            _animatedInflight[key] = task;
            return task;
        }
    }

    private async Task<GifAnimation?> LoadAnimatedCoreAsync(string uri, string key, int? decodeWidth)
    {
        try
        {
            byte[]? bytes;
            if (!IsRemote(uri))
            {
                try { using var st = AssetLoader.Open(new Uri(uri)); using var ms = new MemoryStream(); st.CopyTo(ms); bytes = ms.ToArray(); }
                catch { return null; }
            }
            else bytes = await GetBytesAsync(uri).ConfigureAwait(false);
            if (bytes is null || !GifAnimation.LooksLikeGif(bytes)) return null;
            var anim = await Task.Run(() => GifAnimation.Decode(bytes, decodeWidth)).ConfigureAwait(false);
            if (anim is null) return null;
            lock (_gate)
            {
                if (!_animated.ContainsKey(key))
                {
                    _animated[key] = anim;
                    _animatedLru.AddFirst(key);
                    while (_animated.Count > 8 && _animatedLru.Last is { } last)
                    {
                        _animated.Remove(last.Value);
                        _animatedLru.RemoveLast();
                    }
                }
                else anim = _animated[key];
            }
            return anim;
        }
        finally { lock (_gate) _animatedInflight.Remove(key); }
    }

    /// <summary>取图片原始字节：磁盘缓存优先，图床带 Referer 下载并写缓存（与 DownloadAsync 同规则）。</summary>
    private async Task<byte[]?> GetBytesAsync(string uri)
    {
        var file = _diskDir is null ? null : Path.Combine(_diskDir, Hash(uri));
        try
        {
            if (file is not null && File.Exists(file))
            {
                var cached = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
                if (LooksLikeImage(cached)) return cached;
                try { File.Delete(file); } catch { }
            }
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Host.EndsWith(".jwznb.com", StringComparison.OrdinalIgnoreCase))
                req.Headers.Referrer = new Uri("https://www.yhchat.com/");
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (!LooksLikeImage(bytes)) return null;
            if (file is not null) { try { await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false); } catch { } }
            return bytes;
        }
        catch { return null; }
    }

    private async Task<Bitmap?> DownloadAsync(string uri, string key, int? decodeWidth)
    {
        var file = _diskDir is null ? null : Path.Combine(_diskDir, Hash(uri));
        try
        {
            byte[]? bytes = null;
            if (file is not null && File.Exists(file))
            {
                bytes = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
                if (!LooksLikeImage(bytes))
                {
                    // 毒缓存：第五刀之前（无 Referer、无 EnsureSuccessStatusCode）403 的 HTML
                    // 错误页被当成图片写进了磁盘缓存，之后每次都读缓存、解码失败、头像永久空白，
                    // 而且永远不重新下载——这就是“大部分头像不显示、少数能显示”（没进过毒缓存的
                    // 新头像走新下载 + Referer 就能显示）。删掉毒文件，重新下载。
                    bytes = null;
                    try { File.Delete(file); } catch { }
                }
            }
            if (bytes is null)
            {
                // 云湖图床（*.jwznb.com）有 Referer 防盗链：不带 Referer 直接 403（实测），
                // 带 https://www.yhchat.com/ 才返回 200；不带它所有头像/图片都下载失败变空白。
                // chat-go.jwzhd.com 做 Referer 不行（同样 403），只能用 www.yhchat.com。
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Host.EndsWith(".jwznb.com", StringComparison.OrdinalIgnoreCase))
                    req.Headers.Referrer = new Uri("https://www.yhchat.com/");
                using var resp = await _http.SendAsync(req).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (!LooksLikeImage(bytes)) return null; // 错误页/非图片字节不进缓存
            }
            using var ms = new MemoryStream(bytes);
            var bmp = Decode(ms, decodeWidth);
            // 解码成功后再写磁盘：解不出来的字节（损坏文件）不进缓存，避免下次继续失败。
            if (file is not null) { try { await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false); } catch { } }
            Put(key, bmp);
            return bmp;
        }
        catch
        {
            // 解码失败的磁盘文件（损坏/被截断）删掉，下次重新下载。
            if (file is not null) { try { File.Delete(file); } catch { } }
            return null;
        }
        finally { lock (_gate) _inflight.Remove(key); }
    }

    /// <summary>魔数校验：只认图片格式（JPEG/PNG/WebP/GIF/BMP/AVIF），拒绝 HTML 错误页等非图片字节。</summary>
    private static bool LooksLikeImage(byte[] b)
    {
        if (b.Length < 12) return false;
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return true; // JPEG
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return true; // PNG
        if (b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F' &&
            b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') return true; // WebP
        if (b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8') return true; // GIF
        if (b[0] == (byte)'B' && b[1] == (byte)'M') return true; // BMP
        if (b[4] == (byte)'f' && b[5] == (byte)'t' && b[6] == (byte)'y' && b[7] == (byte)'p' &&
            b[8] == (byte)'a' && b[9] == (byte)'v' && b[10] == (byte)'i' && (b[11] == (byte)'f' || b[11] == (byte)'s')) return true; // AVIF
        return false;
    }

    private static Bitmap Decode(Stream s, int? w) =>
        w is > 0 ? Bitmap.DecodeToWidth(s, w.Value, BitmapInterpolationMode.MediumQuality) : new Bitmap(s);

    private void Put(string key, Bitmap bmp)
    {
        lock (_gate)
        {
            if (_memory.ContainsKey(key)) return;
            var node = _lru.AddFirst(key);
            _memory[key] = (bmp, node);
            while (_memory.Count > _capacity && _lru.Last is { } last)
            {
                _memory.Remove(last.Value);
                _lru.RemoveLast();
            }
        }
    }

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)));
}
