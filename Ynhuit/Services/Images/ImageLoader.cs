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

    /// <summary>头像/小图池字节上限（DecodeWidth≤360 或无宽度）。</summary>
    public const long SmallPoolByteCap = 4L * 1024 * 1024;
    /// <summary>卡片图池字节上限（DecodeWidth&gt;360）。</summary>
    public const long CardPoolByteCap = 24L * 1024 * 1024;
    /// <summary>小图池张数硬顶（字节上限之外防小图数量爆掉字典/LRU 本身）。</summary>
    public const int SmallPoolCountCap = 80;

    private readonly HttpClient _http;
    private readonly string? _diskDir;
    private readonly int _cardCountCap;
    // 内存按字节分池记账（PixelSize 宽×高×4）：头像池与卡片池互不淘汰——
    // 之前单池按张数淘汰，刷几屏卡片图就把头像全挤掉、回滚头像重解码闪烁；
    // 反过来一堆头像也不该挤掉正在看的卡片图。无可见性信息，淘汰走 LRU 尾，
    // 命中 TryGetCached 即触摸到队头，近似“最近可见”优先保留。
    private readonly Pool _smallPool = new(SmallPoolByteCap, SmallPoolCountCap);
    private readonly Pool _cardPool;

    /// <summary>单池 LRU：字节上限 + 张数硬顶双约束，全部操作须在外层 _gate 锁内调用。</summary>
    private sealed class Pool
    {
        private readonly long _byteCap;
        private readonly int _countCap;
        private readonly LinkedList<string> _lru = new();
        private readonly Dictionary<string, (Bitmap Bitmap, LinkedListNode<string> Node, long Bytes)> _items = new();
        public long Bytes { get; private set; }

        public Pool(long byteCap, int countCap) { _byteCap = byteCap; _countCap = countCap; }

        public Bitmap? TryGet(string key)
        {
            if (!_items.TryGetValue(key, out var hit)) return null;
            _lru.Remove(hit.Node); _lru.AddFirst(hit.Node);
            return hit.Bitmap;
        }

        public void Put(string key, Bitmap bmp, long bytes)
        {
            if (_items.ContainsKey(key)) return;
            // 单张就超池上限的不进缓存（调用方照常拿到图显示）：留着它会把整池
            // 挤空且长期占着超额内存，滚走后应能被 GC；下次挂载从磁盘重解。
            if (bytes > _byteCap) return;
            var node = _lru.AddFirst(key);
            _items[key] = (bmp, node, bytes);
            Bytes += bytes;
            while ((Bytes > _byteCap || _items.Count > _countCap) && _lru.Last is { } last && last.Value != key)
            {
                Bytes -= _items[last.Value].Bytes;
                _items.Remove(last.Value);
                _lru.RemoveLast();
            }
        }
    }
    private sealed class Inflight
    {
        public Task<Bitmap?> Task = null!;
        public readonly CancellationTokenSource Cts = new();
        public int Subs;
    }
    private readonly Dictionary<string, Inflight> _inflight = new();
    // 解码并发上限：闪过的卡不再无上限并发解码抢 CPU；排队中的请求可被取消撤回。
    // 可调门（默认 4）：自适应逻辑按池占用/帧率经 SetDecodeConcurrency 在 2–4 间调整。
    private readonly AdjustableGate _decodeGate = new(4);

    /// <summary>当前解码并发上限（2–4）。</summary>
    public int DecodeConcurrency => _decodeGate.Limit;

    /// <summary>调整解码并发（钳制 2–4）：调高立即放行排队者；调低不打断正在解码的，
    /// 只是新请求等在跑数降到新上限以下再放行。</summary>
    public void SetDecodeConcurrency(int concurrency) => _decodeGate.SetLimit(Math.Clamp(concurrency, 2, 4));

    /// <summary>小图池当前占用字节（供自适应判断内存压力）。</summary>
    public long SmallPoolBytes { get { lock (_gate) return _smallPool.Bytes; } }
    /// <summary>卡片图池当前占用字节（供自适应判断内存压力）。</summary>
    public long CardPoolBytes { get { lock (_gate) return _cardPool.Bytes; } }
    /// <summary>两池占用字节合计。</summary>
    public long TotalPoolBytes { get { lock (_gate) return _smallPool.Bytes + _cardPool.Bytes; } }

    /// <summary>可调并发门：计数 + FIFO 等待队列（SemaphoreSlim 无法动态改上限）。
    /// 排队中取消直接出队、不占名额；放行时先记账再唤醒，取消与放行竞态下
    /// 由 WaitAsync 返回前复查 token 并归还名额，不会漏放或重复放。</summary>
    private sealed class AdjustableGate
    {
        private sealed class Waiter
        {
            public readonly TaskCompletionSource<bool> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public LinkedListNode<Waiter>? Node;
            public bool Granted;
        }

        private readonly object _lock = new();
        private readonly LinkedList<Waiter> _queue = new();
        private int _limit;
        private int _running;

        public AdjustableGate(int limit) => _limit = limit;

        public int Limit { get { lock (_lock) return _limit; } }

        public void SetLimit(int limit)
        {
            lock (_lock) { _limit = limit; AdmitLocked(); }
        }

        public async Task WaitAsync(CancellationToken ct)
        {
            Waiter waiter;
            lock (_lock)
            {
                ct.ThrowIfCancellationRequested();
                if (_running < _limit && _queue.Count == 0) { _running++; return; }
                waiter = new Waiter();
                waiter.Node = _queue.AddLast(waiter);
            }
            using var reg = ct.Register(() =>
            {
                lock (_lock)
                {
                    if (waiter.Granted) return; // 已放行：由下方复查 token 归还名额
                    if (waiter.Node is { } node) { _queue.Remove(node); waiter.Node = null; }
                    waiter.Tcs.TrySetCanceled(ct);
                }
            });
            await waiter.Tcs.Task.ConfigureAwait(false);
            if (ct.IsCancellationRequested) { Release(); ct.ThrowIfCancellationRequested(); }
        }

        public void Release()
        {
            lock (_lock)
            {
                if (_running > 0) _running--;
                AdmitLocked();
            }
        }

        private void AdmitLocked()
        {
            while (_running < _limit && _queue.First is { } first)
            {
                _queue.RemoveFirst();
                first.Value.Node = null;
                first.Value.Granted = true;
                _running++;
                first.Value.Tcs.TrySetResult(true);
            }
        }
    }
    // 非 GIF 负缓存（key→到期 tick）：静态图不再每次挂载都整文件重读探 GIF。
    private readonly Dictionary<string, long> _notGif = new();
    // 真实宽高比缓存（URL 哈希→宽/高）：暖盘读图头记录、落盘持久化，卡片首帧定版框高。
    private readonly Dictionary<string, double> _aspects = new();
    private bool _aspectsLoaded;
    private readonly Dictionary<string, GifAnimation> _animated = new();
    private readonly Dictionary<string, Task<GifAnimation?>> _animatedInflight = new();
    private readonly LinkedList<string> _animatedLru = new();
    private readonly object _gate = new();

    // 内存双池：小图 4MB/80 张、卡片图 24MB/40 张（memoryCapacity 即卡片池张数硬顶）。
    // 之前单池 120 张全尺寸位图常驻，首屏多图帖直接把低内存手机吃爆 OOM 被系统杀掉；
    // 按字节记账后上限与实际像素内存对齐，张数硬顶只防数量本身失控。
    // 解码宽度由 RemoteImage.DecodeWidth 控制（卡片 720 / 详情 1440），并决定入哪个池。
    public ImageLoader(HttpClient? http = null, string? diskCacheDir = null, int memoryCapacity = 40)
    {
        _cardCountCap = Math.Max(1, memoryCapacity);
        _cardPool = new Pool(CardPoolByteCap, _cardCountCap);
        // gzip：图床响应本身多是 JPEG（压不动），但错误页 / JSON 这类文本响应能省；与 YunhuApiClient 同款配置。
        _http = http ?? new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        })
        { Timeout = TimeSpan.FromSeconds(20) };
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
            if (PoolFor(decodeWidth).TryGet(key) is { } hit) return hit;
        }
        if (IsRemote(uri)) return null;
        // 本地资源很小且同步可读：直接解码，保证首帧就有图（也让无头截图稳定）
        try
        {
            using var s = AssetLoader.Open(new Uri(uri));
            var bmp = Decode(s, decodeWidth);
            Put(key, bmp, decodeWidth);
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
        Inflight entry;
        lock (_gate)
        {
            // 同一地址并发请求合并成一次下载；订阅者计数，全部取消才撤回下载/解码
            if (!_inflight.TryGetValue(key, out entry!))
            {
                entry = new Inflight();
                _inflight[key] = entry;
                entry.Task = DownloadAsync(uri, key, decodeWidth, entry);
            }
            entry.Subs++;
        }
        return AwaitEntry(entry, ct);
    }

    private async Task<Bitmap?> AwaitEntry(Inflight entry, CancellationToken ct)
    {
        try { return await entry.Task.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            lock (_gate) { if (--entry.Subs <= 0) entry.Cts.Cancel(); }
            return null;
        }
    }

    /// <summary>预载暖盘：已有磁盘缓存直接返回；没有就下载字节写盘（GetBytesAsync 内完成），
    /// 不解码、不占内存 LRU——卡片滚到时按自己的 DecodeWidth 从磁盘解一次即可。</summary>
    public async Task WarmDiskAsync(string source, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(source) || !IsRemote(Normalize(source))) return;
        var uri = Normalize(source);
        var file = _diskDir is null ? null : Path.Combine(_diskDir, Hash(uri));
        if (file is not null && File.Exists(file)) { ProbeAspectFile(uri, file); return; }
        try { await GetBytesAsync(uri).ConfigureAwait(false); } catch { /* 暖盘失败无所谓 */ }
    }

    public Task<GifAnimation?> LoadAnimatedAsync(string source, int? decodeWidth = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(source)) return Task.FromResult<GifAnimation?>(null);
        var uri = Normalize(source);
        var key = Key(uri, decodeWidth) + "#gif";
        lock (_gate)
        {
            if (_notGif.TryGetValue(key, out var until) && DateTime.UtcNow.Ticks < until)
                return Task.FromResult<GifAnimation?>(null);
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
            // 磁盘已有文件时只读文件头探 GIF：非 GIF 直接负缓存，不整文件重读
            if (IsRemote(uri) && _diskDir is not null)
            {
                var f = Path.Combine(_diskDir, Hash(uri));
                if (File.Exists(f))
                {
                    try
                    {
                        using var fs = File.OpenRead(f);
                        var head = new byte[6];
                        var n = fs.Read(head, 0, 6);
                        if (n < 6 || !GifAnimation.LooksLikeGif(head)) { MarkNotGif(key); return null; }
                    }
                    catch { /* 探头失败走正常路径 */ }
                }
            }
            byte[]? bytes;
            if (!IsRemote(uri))
            {
                try { using var st = AssetLoader.Open(new Uri(uri)); using var ms = new MemoryStream(); st.CopyTo(ms); bytes = ms.ToArray(); }
                catch { return null; }
            }
            else bytes = await GetBytesAsync(uri).ConfigureAwait(false);
            if (bytes is null) return null; // 下载失败不负缓存，下次可重试
            if (!GifAnimation.LooksLikeGif(bytes)) { MarkNotGif(key); return null; }
            var anim = await Task.Run(() => GifAnimation.Decode(bytes, decodeWidth)).ConfigureAwait(false);
            if (anim is null) { MarkNotGif(key); return null; } // 单帧/超限同样负缓存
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
                if (LooksLikeImage(cached)) { RecordAspect(uri, cached); return cached; }
                try { File.Delete(file); } catch { }
            }
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Host.EndsWith(".jwznb.com", StringComparison.OrdinalIgnoreCase))
                req.Headers.Referrer = new Uri("https://www.yhchat.com/");
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (!LooksLikeImage(bytes)) return null;
            RecordAspect(uri, bytes);
            if (file is not null) { try { await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false); } catch { } }
            return bytes;
        }
        catch { return null; }
    }

    private async Task<Bitmap?> DownloadAsync(string uri, string key, int? decodeWidth, Inflight entry)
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
                using var resp = await _http.SendAsync(req, entry.Cts.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                bytes = await resp.Content.ReadAsByteArrayAsync(entry.Cts.Token).ConfigureAwait(false);
                if (!LooksLikeImage(bytes)) return null; // 错误页/非图片字节不进缓存
            }
            RecordAspect(uri, bytes);
            // 解码移出调用线程 + 并发上限 + 可撤回：排队时订阅者全取消则不解，
            // 解码中取消则丢弃结果不进 LRU（闪过的卡不为看不见的像素花 CPU/内存）。
            await _decodeGate.WaitAsync(entry.Cts.Token).ConfigureAwait(false);
            Bitmap bmp;
            try
            {
                var data = bytes;
                bmp = await Task.Run(() => { using var ms = new MemoryStream(data); return Decode(ms, decodeWidth); })
                    .ConfigureAwait(false);
            }
            finally { _decodeGate.Release(); }
            if (entry.Cts.IsCancellationRequested) return null;
            // 解码成功后再写磁盘：解不出来的字节（损坏文件）不进缓存，避免下次继续失败。
            if (file is not null) { try { await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false); } catch { } }
            Put(key, bmp, decodeWidth);
            return bmp;
        }
        catch (OperationCanceledException) { return null; } // 订阅者全取消撤回：不动磁盘缓存
        catch
        {
            // 解码失败的磁盘文件（损坏/被截断）删掉，下次重新下载。
            if (file is not null) { try { File.Delete(file); } catch { } }
            return null;
        }
        finally
        {
            lock (_gate)
            {
                if (_inflight.TryGetValue(key, out var cur) && ReferenceEquals(cur, entry))
                    _inflight.Remove(key);
            }
        }
    }

    private void MarkNotGif(string key)
    {
        lock (_gate)
        {
            if (_notGif.Count > 2000) _notGif.Clear();
            _notGif[key] = DateTime.UtcNow.AddMinutes(30).Ticks;
        }
    }

    public double TryGetAspect(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return 0;
        lock (_gate)
        {
            EnsureAspectsLoadedLocked();
            return _aspects.TryGetValue(Hash(Normalize(source)), out var a) ? a : 0;
        }
    }

    private void EnsureAspectsLoadedLocked()
    {
        if (_aspectsLoaded) return;
        _aspectsLoaded = true;
        if (_diskDir is null) return;
        try
        {
            var file = Path.Combine(_diskDir, "aspects.tsv");
            if (!File.Exists(file)) return;
            foreach (var line in File.ReadLines(file))
            {
                var tab = line.IndexOf('\t');
                if (tab > 0 && double.TryParse(line[(tab + 1)..],
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var a) && a > 0)
                    _aspects[line[..tab]] = a;
            }
        }
        catch { /* 比例缓存坏了就当没有，图片到达后照常锁定 */ }
    }

    private void RecordAspect(string uri, byte[] bytes)
    {
        var aspect = ParseAspect(bytes);
        if (aspect <= 0) return;
        var hash = Hash(uri);
        lock (_gate)
        {
            EnsureAspectsLoadedLocked();
            if (_aspects.TryGetValue(hash, out var old) && Math.Abs(old - aspect) < 0.001) return;
            if (_aspects.Count > 5000) _aspects.Clear();
            _aspects[hash] = aspect;
            if (_diskDir is not null)
            {
                try
                {
                    File.AppendAllText(Path.Combine(_diskDir, "aspects.tsv"),
                        hash + "\t" + aspect.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "\n");
                }
                catch { }
            }
        }
    }

    private void ProbeAspectFile(string uri, string file)
    {
        lock (_gate) { EnsureAspectsLoadedLocked(); if (_aspects.ContainsKey(Hash(uri))) return; }
        try
        {
            using var fs = File.OpenRead(file);
            var head = new byte[Math.Min(262144, fs.Length)];
            var n = fs.Read(head, 0, head.Length);
            if (n == head.Length) RecordAspect(uri, head);
            else RecordAspect(uri, head[..n]);
        }
        catch { }
    }

    /// <summary>只读图片头解析宽高比（JPEG 含 EXIF 方向、PNG/GIF/BMP/WebP），不解码像素。</summary>
    private static double ParseAspect(byte[] b)
    {
        try
        {
            if (b.Length >= 24 && b[0] == 0x89 && b[1] == (byte)'P') // PNG IHDR
                return Ratio(Be32(b, 16), Be32(b, 20));
            if (b.Length >= 10 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F')
                return Ratio(b[6] | b[7] << 8, b[8] | b[9] << 8);
            if (b.Length >= 26 && b[0] == (byte)'B' && b[1] == (byte)'M')
                return Ratio(Math.Abs(Le32(b, 18)), Math.Abs(Le32(b, 22)));
            if (b.Length >= 30 && b[0] == (byte)'R' && b[8] == (byte)'W' && b[12] == (byte)'V' && b[13] == (byte)'P' && b[14] == (byte)'8')
            {
                if (b[15] == (byte)'X') return Ratio(1 + Le24(b, 24), 1 + Le24(b, 27));
                if (b[15] == (byte)'L' && b.Length >= 25)
                {
                    var bits = Le32(b, 21);
                    return Ratio(1 + (bits & 0x3FFF), 1 + ((bits >> 14) & 0x3FFF));
                }
                if (b.Length >= 30) return Ratio(Le16(b, 26) & 0x3FFF, Le16(b, 28) & 0x3FFF);
            }
            if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8) // JPEG
            {
                var i = 2; var transpose = false;
                while (i + 4 <= b.Length)
                {
                    if (b[i] != 0xFF) { i++; continue; }
                    var marker = b[i + 1];
                    if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) { i += 2; continue; }
                    if (marker == 0xDA) break; // SOS，头结束
                    var len = Be16(b, i + 2);
                    if (len < 2 || i + 2 + len > b.Length + 2) break;
                    if (marker == 0xE1 && i + 10 <= b.Length && b[i + 4] == (byte)'E' && b[i + 5] == (byte)'x')
                        transpose = ExifTranspose(b, i + 4, Math.Min(len - 2, b.Length - i - 4));
                    if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && i + 9 <= b.Length)
                    {
                        var h = Be16(b, i + 5); var w = Be16(b, i + 7);
                        return transpose ? Ratio(h, w) : Ratio(w, h);
                    }
                    i += 2 + len;
                }
            }
        }
        catch { }
        return 0;

        static double Ratio(double w, double h) => w > 0 && h > 0 ? w / h : 0;
        static int Be16(byte[] x, int o) => x[o] << 8 | x[o + 1];
        static int Be32(byte[] x, int o) => x[o] << 24 | x[o + 1] << 16 | x[o + 2] << 8 | x[o + 3];
        static int Le16(byte[] x, int o) => x[o] | x[o + 1] << 8;
        static int Le24(byte[] x, int o) => x[o] | x[o + 1] << 8 | x[o + 2] << 16;
        static int Le32(byte[] x, int o) => x[o] | x[o + 1] << 8 | x[o + 2] << 16 | x[o + 3] << 24;
    }

    /// <summary>EXIF Orientation 5–8 表示宽高互换。</summary>
    private static bool ExifTranspose(byte[] b, int start, int length)
    {
        // start 指向 "Exif\0\0"，其后 TIFF 头
        var t = start + 6;
        if (t + 8 > start + length || t + 8 > b.Length) return false;
        var le = b[t] == (byte)'I';
        int U16(int o) => le ? b[o] | b[o + 1] << 8 : b[o] << 8 | b[o + 1];
        int U32(int o) => le ? b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24
                             : b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3];
        var ifd = t + U32(t + 4);
        if (ifd + 2 > b.Length) return false;
        var count = U16(ifd);
        for (var k = 0; k < count; k++)
        {
            var e = ifd + 2 + k * 12;
            if (e + 12 > b.Length) break;
            if (U16(e) == 0x0112) return U16(e + 8) is >= 5 and <= 8;
        }
        return false;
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

    /// <summary>分池规则：DecodeWidth≤360 或无宽度（头像等小图）入小图池，其余入卡片图池。
    /// key 本身带 #w 宽度后缀，同一 key 的池归属恒定，查/存按同一规则即可。</summary>
    private Pool PoolFor(int? decodeWidth) => decodeWidth is null or <= 360 ? _smallPool : _cardPool;

    private void Put(string key, Bitmap bmp, int? decodeWidth)
    {
        // 按解码后像素记账（RGBA 4 字节/像素）；用 long 防超大图 int 溢出。
        var bytes = (long)bmp.PixelSize.Width * bmp.PixelSize.Height * 4;
        lock (_gate) PoolFor(decodeWidth).Put(key, bmp, bytes);
    }

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)));
}
