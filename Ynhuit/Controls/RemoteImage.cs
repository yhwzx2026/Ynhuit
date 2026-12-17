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

    // 共享播放器（卡顿修复）：同一 GifAnimation 全应用只跑一个定时器，
    // 列表里同板块头像重复出现多少次都只推进一次帧、同步换图；
    // 旧实现每实例一个 DispatcherTimer 且 Interval 逐帧重置，漂移累积+多表抢 UI 线程。
    // 按 Stopwatch 时间轴算当前帧，落后直接跳帧不补播，帧间隔不累积误差。
    private sealed class GifPlayer
    {
        public required GifAnimation Anim;
        public readonly HashSet<Image> Subs = new();
        public DispatcherTimer? Timer;
        public readonly Stopwatch Clock = new();
        public long BaseElapsedMs;
        public int Index = -1;
        public long TotalMs;
        public long[] Cumulative = System.Array.Empty<long>();
        public bool Paused;
    }
    private static readonly Dictionary<GifAnimation, GifPlayer> Players = new();
    private static readonly AttachedProperty<GifPlayer?> PlayerProperty =
        AvaloniaProperty.RegisterAttached<Image, GifPlayer?>("GifPlayer", typeof(RemoteImage));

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
            player.Timer?.Stop();
            Players.Remove(player.Anim);
        }
    }

    private static void StartPlayer(Image img, GifAnimation anim)
    {
        if (img.GetValue(PlayerProperty)?.Anim == anim) return;
        StopPlayer(img);
        if (!Players.TryGetValue(anim, out var player))
        {
            player = new GifPlayer { Anim = anim };
            player.Cumulative = new long[anim.Frames.Count];
            long acc = 0;
            for (var i = 0; i < anim.Frames.Count; i++) { acc += anim.DelaysMs[i]; player.Cumulative[i] = acc; }
            player.TotalMs = System.Math.Max(1, acc);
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
        img.DetachedFromVisualTree -= OnDetached;
        img.DetachedFromVisualTree += OnDetached;
        var idx = FrameAt(player, ElapsedMs(player));
        player.Index = idx;
        img.Source = anim.Frames[idx];
        if (player.Paused) { player.Paused = false; player.Clock.Restart(); SchedulePlayer(player, 0); }
    }

    private static void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Image img) StopPlayer(img);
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
        var elapsed = ElapsedMs(p);
        var idx = FrameAt(p, elapsed);
        if (idx != p.Index)
        {
            p.Index = idx;
            foreach (var sub in p.Subs)
                if (sub.IsEffectivelyVisible && sub.GetValue(PlayerProperty) == p)
                    sub.Source = p.Anim.Frames[idx];
        }
        SchedulePlayer(p, elapsed);
    }

    private static async void Load(Image img)
    {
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
        var hit = loader.TryGetCached(url, width);
        if (hit is not null) { img.Source = hit; SetLoadFailed(img, false); _ = TryAnimate(img, url, width, loader); return; }

        img.Source = null;
        SetLoadFailed(img, false);
        var cts = new CancellationTokenSource();
        img.SetValue(CtsProperty, cts);
        var bmp = await loader.LoadAsync(url, width, cts.Token);
        if (cts.IsCancellationRequested) return;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (GetUrl(img) == url) { img.Source = bmp; SetLoadFailed(img, bmp is null); }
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
