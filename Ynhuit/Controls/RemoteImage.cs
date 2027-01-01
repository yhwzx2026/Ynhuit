using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Ynhuit.Services.Images;

namespace Ynhuit.Controls;

/// <summary>
/// 给 Image 绑定「图片地址」而不是 Bitmap：<c>&lt;Image c:RemoteImage.Url="{Binding AvatarUrl}" /&gt;</c>。
/// 地址可以是 http(s) 网络图片、avares:// 资源或 Assets/Images 下的文件名；由 <see cref="ImageLoader.Current"/> 加载。
/// 地址变化时取消上一次加载，避免列表复用时图片错位。
/// </summary>
public static class RemoteImage
{
    public static readonly AttachedProperty<string?> UrlProperty =
        AvaloniaProperty.RegisterAttached<Image, string?>("Url", typeof(RemoteImage));

    /// <summary>可选：按显示宽度（像素）解码，节省内存。</summary>
    public static readonly AttachedProperty<int> DecodeWidthProperty =
        AvaloniaProperty.RegisterAttached<Image, int>("DecodeWidth", typeof(RemoteImage));

    /// <summary>最近一次加载是否失败（地址非空但拿不到图片）。开始新加载或成功时为 false，
    /// 失败时为 true——供调用方在图片加载不出来时切兜底图（视频卡片缩略图就是这么用的）。</summary>
    public static readonly AttachedProperty<bool> LoadFailedProperty =
        AvaloniaProperty.RegisterAttached<Image, bool>("LoadFailed", typeof(RemoteImage));

    public static bool GetLoadFailed(Image i) => i.GetValue(LoadFailedProperty);
    public static void SetLoadFailed(Image i, bool v) => i.SetValue(LoadFailedProperty, v);

    private static readonly AttachedProperty<CancellationTokenSource?> CtsProperty =
        AvaloniaProperty.RegisterAttached<Image, CancellationTokenSource?>("Cts", typeof(RemoteImage));

    // 共享播放器：同一 GifAnimation 全应用只跑一个定时器+一个后台解码会话，
    // 列表里同板块头像重复出现多少次都只推进一次帧、同步换图。
    // 2026-12-24 流式化：帧在后台线程逐帧解进两张复用位图轮换（内存恒定），
    // UI 线程只换 Source 引用；解码没跟上就跳帧不补播、不排队。
    // 按 Stopwatch 时间轴算当前帧，帧间隔不累积误差。
    private sealed class GifPlayer
    {
        public required GifAnimation Anim;
        public readonly HashSet<Image> Subs = new();
        public DispatcherTimer? Timer;
        public readonly Stopwatch Clock = new();
        public long BaseElapsedMs;
        public int Index = -1;              // 当前已上屏帧
        public long TotalMs;
        public long[] Cumulative = System.Array.Empty<long>();
        public bool Paused;
        public GifAnimation.GifDecoder? Decoder;
        public Avalonia.Media.Imaging.WriteableBitmap? BufferA;
        public Avalonia.Media.Imaging.WriteableBitmap? BufferB;
        public bool FrontIsA;
        public bool Decoding;               // 后台解帧在飞（UI 线程读写）
        public bool Stopped;
    }
    private static readonly Dictionary<GifAnimation, GifPlayer> Players = new();
    private static readonly AttachedProperty<GifPlayer?> PlayerProperty =
        AvaloniaProperty.RegisterAttached<Image, GifPlayer?>("GifPlayer", typeof(RemoteImage));

    private static readonly AttachedProperty<string?> LoadedUrlProperty =
        AvaloniaProperty.RegisterAttached<Image, string?>("LoadedUrl", typeof(RemoteImage));

    private static readonly AttachedProperty<bool> HookedProperty =
        AvaloniaProperty.RegisterAttached<Image, bool>("Hooked", typeof(RemoteImage));

    static RemoteImage() => UrlProperty.Changed.AddClassHandler<Image>((img, _) => Load(img));

    public static string? GetUrl(Image i) => i.GetValue(UrlProperty);
    public static void SetUrl(Image i, string? v) => i.SetValue(UrlProperty, v);
    public static int GetDecodeWidth(Image i) => i.GetValue(DecodeWidthProperty);
    public static void SetDecodeWidth(Image i, int v) => i.SetValue(DecodeWidthProperty, v);

    private static void StopPlayer(Image img)
    {
        var player = img.GetValue(PlayerProperty);
        if (player is null) return;
        img.SetValue(PlayerProperty, null);
        player.Subs.Remove(img);
        if (player.Subs.Count == 0)
        {
            player.Stopped = true;
            player.Timer?.Stop();
            Players.Remove(player.Anim);
            // 解码会话等在飞的后台解帧结束后再释放（Decoding 时由其收尾释放）
            if (!player.Decoding) player.Decoder?.Dispose();
            player.Decoder = null;
        }
    }

    private static void StartPlayer(Image img, GifAnimation anim)
    {
        if (img.GetValue(PlayerProperty)?.Anim == anim) return;
        StopPlayer(img);
        if (!Players.TryGetValue(anim, out var player))
        {
            player = new GifPlayer { Anim = anim };
            player.Cumulative = new long[anim.FrameCount];
            long acc = 0;
            for (var i = 0; i < anim.FrameCount; i++) { acc += anim.DelaysMs[i]; player.Cumulative[i] = acc; }
            player.TotalMs = System.Math.Max(1, acc);
            player.BufferA = anim.CreateBuffer();
            player.BufferB = anim.CreateBuffer();
            Players[anim] = player;
            player.Clock.Start();
            var timer = new DispatcherTimer();
            player.Timer = timer;
            timer.Tick += (_, _) => TickPlayer(player);
            SchedulePlayer(player, 0);
            timer.Start();
        }
        player.Subs.Add(img);
        img.SetValue(PlayerProperty, player);
        EnsureHooks(img);
        // 首帧/当前帧由后台解好再上屏，解好前保持静态图，不在 UI 线程解码
        if (player.Index >= 0)
            img.Source = player.FrontIsA ? player.BufferA : player.BufferB;
        else
            RequestFrame(player, FrameAt(player, ElapsedMs(player)));
        if (player.Paused) { player.Paused = false; player.Clock.Restart(); SchedulePlayer(player, 0); }
    }

    private static void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not Image img) return;
        StopPlayer(img);
        // 脱离视觉树（虚拟化回收/滑出）即撤回未完成的下载/解码，不为看不见的图花 CPU；
        // 重新挂载时 OnAttached 按当前 Url 重走 Load（缓存命中即时上屏）。
        img.GetValue(CtsProperty)?.Cancel();
    }

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Image img && !string.IsNullOrWhiteSpace(GetUrl(img))) Load(img);
    }

    private static void EnsureHooks(Image img)
    {
        if (img.GetValue(HookedProperty)) return;
        img.SetValue(HookedProperty, true);
        img.DetachedFromVisualTree += OnDetached;
        img.AttachedToVisualTree += OnAttached;
    }

    private static long ElapsedMs(GifPlayer p) => p.BaseElapsedMs + (p.Paused ? 0 : p.Clock.ElapsedMilliseconds);

    private static int FrameAt(GifPlayer p, long elapsed)
    {
        var t = elapsed % p.TotalMs;
        for (var i = 0; i < p.Cumulative.Length; i++)
            if (t < p.Cumulative[i]) return i;
        return p.Cumulative.Length - 1;
    }

    private static void SchedulePlayer(GifPlayer p, long elapsed)
    {
        if (p.Timer is null) return;
        var t = elapsed % p.TotalMs;
        var idx = FrameAt(p, elapsed);
        var remain = p.Cumulative[idx] - t;
        p.Timer.Interval = System.TimeSpan.FromMilliseconds(System.Math.Clamp(remain, 10, 5000));
    }

    private static void TickPlayer(GifPlayer p)
    {
        if (!Players.ContainsKey(p.Anim)) { p.Timer?.Stop(); return; }
        var anyVisible = false;
        foreach (var sub in p.Subs) if (sub.IsEffectivelyVisible) { anyVisible = true; break; }
        if (!anyVisible)
        {
            // 全部离屏：暂停时间轴，低频轮询等回来，不耗 CPU 不跳帧
            if (!p.Paused) { p.BaseElapsedMs = ElapsedMs(p); p.Paused = true; }
            if (p.Timer is not null) p.Timer.Interval = System.TimeSpan.FromMilliseconds(250);
            return;
        }
        if (p.Paused) { p.Paused = false; p.Clock.Restart(); }
        // 离屏期间错过换帧的订阅者回来时先同步到当前前缓冲（后缓冲会被后台覆写）
        if (p.Index >= 0)
        {
            var front = p.FrontIsA ? p.BufferA : p.BufferB;
            foreach (var sub in p.Subs)
                if (sub.IsEffectivelyVisible && sub.GetValue(PlayerProperty) == p
                    && !ReferenceEquals(sub.Source, front))
                    sub.Source = front;
        }
        var elapsed = ElapsedMs(p);
        var idx = FrameAt(p, elapsed);
        if (idx != p.Index) RequestFrame(p, idx);
        SchedulePlayer(p, elapsed);
    }

    /// <summary>后台解一帧进后缓冲，解好回 UI 线程换 Source（引用轮换触发重绘）。
    /// 在飞时直接跳过（落后跳帧不补播）；播放器已停则释放解码会话。</summary>
    private static void RequestFrame(GifPlayer p, int idx)
    {
        if (p.Decoding || p.Stopped) return;
        p.Decoding = true;
        p.Decoder ??= p.Anim.CreateDecoder();
        var decoder = p.Decoder;
        var back = p.FrontIsA ? p.BufferB : p.BufferA;
        System.Threading.Tasks.Task.Run(() => decoder.DecodeFrame(idx, back!)).ContinueWith(t =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                p.Decoding = false;
                if (p.Stopped) { decoder.Dispose(); return; }
                if (t.Status != System.Threading.Tasks.TaskStatus.RanToCompletion || !t.Result) return;
                p.FrontIsA = !p.FrontIsA;
                p.Index = idx;
                foreach (var sub in p.Subs)
                    if (sub.IsEffectivelyVisible && sub.GetValue(PlayerProperty) == p)
                        sub.Source = back;
            }, DispatcherPriority.Background);
        }, System.Threading.Tasks.TaskScheduler.Default);
    }

    private static async void Load(Image img)
    {
        EnsureHooks(img);
        img.GetValue(CtsProperty)?.Cancel();
        StopPlayer(img);
        var url = GetUrl(img);
        if (string.IsNullOrWhiteSpace(url)) { img.Source = null; SetLoadFailed(img, false); return; }

        var w = GetDecodeWidth(img);
        // 头像等小图没设 DecodeWidth 时按显示尺寸分桶解码（x2 清晰度），
        // 不再拿 720 宽帧纹理播 40dp 头像；分桶避免同图多尺寸反复解码。
        if (w <= 0)
        {
            var disp = System.Math.Max(
                double.IsFinite(img.Width) ? img.Width : 0,
                double.IsFinite(img.Height) ? img.Height : 0);
            if (disp is > 0 and <= 200) w = disp <= 48 ? 96 : disp <= 96 ? 192 : 360;
        }
        // 设置 › 低数据模式：按较小宽度解码（服务端没有缩略图尺寸，只省内存 / 解码，不省流量）
        if (Services.UserSettings.Current.LowDataMode) w = w > 0 ? System.Math.Min(w, Services.ContentPrefs.LowDataDecodeWidth) : Services.ContentPrefs.LowDataDecodeWidth;
        int? width = w > 0 ? w : null;
        var loader = ImageLoader.Current;
        // 回滚重挂同一 URL 且图还在：不重走缓存查询/赋值，只补 GIF 播放器
        if (img.Source is not null && img.GetValue(LoadedUrlProperty) == url)
        { _ = TryAnimate(img, url, width, loader); return; }
        var hit = loader.TryGetCached(url, width);
        if (hit is not null) { Ynhuit.Services.Perf.StallProbe.ImageSet(hit); img.Source = hit; img.SetValue(LoadedUrlProperty, url); SetLoadFailed(img, false); _ = TryAnimate(img, url, width, loader); return; }

        img.Source = null;
        SetLoadFailed(img, false);
        var cts = new CancellationTokenSource();
        img.SetValue(CtsProperty, cts);
        var bmp = await loader.LoadAsync(url, width, cts.Token);
        if (cts.IsCancellationRequested) return;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (GetUrl(img) == url) { Ynhuit.Services.Perf.StallProbe.ImageSet(bmp); img.Source = bmp; if (bmp is not null) img.SetValue(LoadedUrlProperty, url); SetLoadFailed(img, bmp is null); }
        });
        if (bmp is not null && GetUrl(img) == url) _ = TryAnimate(img, url, width, loader);
    }

    /// <summary>静态图先上屏，GIF 多帧解好后切动画（头像/帖子图/板块头像/评论图共用此路）。</summary>
    private static async System.Threading.Tasks.Task TryAnimate(Image img, string url, int? width, IImageLoader loader)
    {
        try
        {
            var anim = await loader.LoadAnimatedAsync(url, width);
            if (anim is null) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (GetUrl(img) == url) StartPlayer(img, anim);
            });
        }
        catch { /* 动画失败保持静态首帧 */ }
    }
}
