using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Ynhuit.Services.Images;

/// <summary>
/// 动态 GIF 多帧解码（用户 2026-12-15：头像/发图/板块头像动图不能只显首帧）。
/// 现成库核查：AvaloniaUI/Avalonia.GIF 已弃用（官方指向 Avalonia.Labs）、
/// NuGet AvaloniaGif-Fork 依赖 Avalonia 11，与本项目 Avalonia 12.2 不合，
/// 故用已引入的 SkiaSharp（Avalonia.Skia 传递依赖，MIT，致谢已有 Avalonia）
/// SKCodec 自做：逐帧合成（含 disposal/requiredFrame）、按显示宽缩放、
/// 帧数/总像素上限防爆内存。动画播放由 RemoteImage 控制器驱动，
/// 离屏（IsEffectivelyVisible=false）暂停、脱离视觉树停止。
/// </summary>
public sealed class GifAnimation
{
    public required IReadOnlyList<Bitmap> Frames { get; init; }
    public required IReadOnlyList<int> DelaysMs { get; init; }
    public bool IsAnimated => Frames.Count > 1;

    public static bool LooksLikeGif(byte[] b) =>
        b.Length > 6 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8';

    /// <summary>解码 GIF 全部帧；单帧/非 GIF/超限返回 null（调用方走静态图）。</summary>
    public static GifAnimation? Decode(byte[] bytes, int? decodeWidth)
    {
        if (!LooksLikeGif(bytes)) return null;
        try
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec is null || codec.FrameCount <= 1) return null;
            var frameCount = Math.Min(codec.FrameCount, 120);
            var srcW = codec.Info.Width;
            var srcH = codec.Info.Height;
            if (srcW <= 0 || srcH <= 0) return null;
            // 动画帧逐帧上屏，解码宽封顶 720（详情 1440 的帧纹理逐帧上传是卡顿主因之一）；
            // 无 DecodeWidth 的头像类默认 360，不再按 720 解小头像。
            var targetW = decodeWidth is > 0 ? Math.Min(Math.Min(decodeWidth.Value, 720), srcW) : Math.Min(srcW, 360);
            var targetH = Math.Max(1, (int)Math.Round((double)srcH * targetW / srcW));
            // 总像素上限：帧数 x 单帧像素 <= 64M（约 256MB 上限再砍半，低内存机优先）
            while ((long)frameCount * targetW * targetH > 32_000_000 && targetW > 64)
            {
                targetW /= 2;
                targetH = Math.Max(1, (int)Math.Round((double)srcH * targetW / srcW));
            }
            if ((long)frameCount * targetW * targetH > 32_000_000) frameCount = (int)(32_000_000L / Math.Max(1, targetW * targetH));
            if (frameCount <= 1) return null;

            var info = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul);
            var frames = new List<Bitmap>(frameCount);
            var delays = new List<int>(frameCount);
            using var canvasBmp = new SKBitmap(info);
            // 局部帧合成（闪烁根因修复）：SKCodec.GetPixels 的 RequiredFrame 约定是
            // dst 里必须先有 requiredFrame 的合成结果，局部/透明帧只往上叠加。
            // 旧实现每帧用全新空白 frameBmp 解码再清画布贴上，局部帧外区域全变透明，
            // 播起来背景一闪一闪。正确做法：持久画布直接作 dst，requiredFrame 不是
            // 上一帧时从该帧快照恢复，disposal 已编码进 RequiredFrame，不再手动清屏。
            var snapshots = new List<SKBitmap?>(frameCount);
            try
            {
                for (var i = 0; i < frameCount; i++)
                {
                    var fi = codec.FrameInfo[i];
                    if (fi.RequiredFrame < 0)
                    {
                        using var clear = new SKCanvas(canvasBmp);
                        clear.Clear(SKColors.Transparent);
                    }
                    else if (fi.RequiredFrame != i - 1 && fi.RequiredFrame < snapshots.Count
                             && snapshots[fi.RequiredFrame] is { } snap)
                    {
                        snap.CopyTo(canvasBmp);
                    }
                    var opts = new SKCodecOptions(i, fi.RequiredFrame);
                    codec.GetPixels(info, canvasBmp.GetPixels(), opts);
                    frames.Add(ToAvaloniaBitmap(canvasBmp));
                    snapshots.Add(canvasBmp.Copy());
                    // 延迟下限 50ms（20fps）：20-30ms 的高帧率 GIF 在列表里逐帧换纹理
                    // 只会卡，钳到 50 平滑且省电；0/缺失按 100。
                    delays.Add(fi.Duration > 0 ? Math.Clamp(fi.Duration, 50, 5000) : 100);
                }
            }
            finally
            {
                foreach (var snap in snapshots) snap?.Dispose();
            }
            return frames.Count > 1 ? new GifAnimation { Frames = frames, DelaysMs = delays } : null;
        }
        catch { return null; }
    }

    private static Bitmap ToAvaloniaBitmap(SKBitmap sk)
    {
        var wb = new WriteableBitmap(new PixelSize(sk.Width, sk.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = wb.Lock();
        var src = sk.GetPixels();
        var rowBytes = sk.Width * 4;
        var buf = new byte[rowBytes];
        for (var y = 0; y < sk.Height; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(src + y * sk.RowBytes, buf, 0, rowBytes);
            System.Runtime.InteropServices.Marshal.Copy(buf, 0, fb.Address + y * fb.RowBytes, rowBytes);
        }
        return wb;
    }
}
