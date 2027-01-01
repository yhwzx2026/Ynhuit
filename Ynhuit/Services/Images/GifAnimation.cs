using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Ynhuit.Services.Images;

/// <summary>
/// 动态 GIF 流式逐帧解码（2026-12-24 改：此前整段预解码全部帧成 WriteableBitmap
/// 常驻——100 帧 720 宽 GIF 就是上百 MB，信息流几张 GIF 内存暴涨→GC 长停顿，
/// 且逐帧换 Image.Source 在 UI 线程定时器驱动。现学 Telegram AnimatedFileDrawable
/// 机制独立实现：只保留压缩字节+帧元数据，后台线程一次只解一帧，写进两张复用
/// 位图轮换，内存恒定与帧数无关。）
/// 现成库核查：AvaloniaUI/Avalonia.GIF 已弃用、AvaloniaGif-Fork 依赖 Avalonia 11，
/// 故用已引入的 SkiaSharp（MIT，致谢已有 Avalonia）SKCodec 自做合成
/// （disposal/requiredFrame 链）。播放由 RemoteImage 共享播放器驱动，
/// 离屏暂停、脱离视觉树停止。
/// </summary>
public sealed class GifAnimation
{
    private readonly byte[] _bytes;
    private readonly int[] _requiredFrames;

    public int FrameCount { get; }
    public IReadOnlyList<int> DelaysMs { get; }
    public int Width { get; }
    public int Height { get; }
    public bool IsAnimated => FrameCount > 1;

    private GifAnimation(byte[] bytes, int frameCount, int[] delays, int[] required, int w, int h)
    {
        _bytes = bytes;
        FrameCount = frameCount;
        DelaysMs = delays;
        _requiredFrames = required;
        Width = w;
        Height = h;
    }

    public static bool LooksLikeGif(byte[] b) =>
        b.Length > 6 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8';

    /// <summary>只解析帧元数据（帧数/延迟/requiredFrame/目标尺寸），不解任何一帧像素；
    /// 单帧/非 GIF 返回 null（调用方走静态图）。</summary>
    public static GifAnimation? Decode(byte[] bytes, int? decodeWidth)
    {
        if (!LooksLikeGif(bytes)) return null;
        try
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec is null || codec.FrameCount <= 1) return null;
            var frameCount = codec.FrameCount;
            var srcW = codec.Info.Width;
            var srcH = codec.Info.Height;
            if (srcW <= 0 || srcH <= 0) return null;
            // 动画帧逐帧上屏，解码宽封顶 720；无 DecodeWidth 的头像类默认 360。
            // 单帧像素封顶约 1M（双缓冲约 8MB 上限）：超高/超大 GIF 等比缩小，
            // 不再按总帧数砍帧数（流式解码内存与帧数无关）。
            var targetW = decodeWidth is > 0 ? Math.Min(Math.Min(decodeWidth.Value, 720), srcW) : Math.Min(srcW, 360);
            var targetH = Math.Max(1, (int)Math.Round((double)srcH * targetW / srcW));
            while ((long)targetW * targetH > 1_000_000 && targetW > 64)
            {
                targetW = Math.Max(64, targetW * 3 / 4);
                targetH = Math.Max(1, (int)Math.Round((double)srcH * targetW / srcW));
            }
            var delays = new int[frameCount];
            var required = new int[frameCount];
            for (var i = 0; i < frameCount; i++)
            {
                var fi = codec.FrameInfo[i];
                // 延迟下限 50ms（20fps）：高帧率 GIF 在列表里逐帧换纹理只会卡；0/缺失按 100。
                delays[i] = fi.Duration > 0 ? Math.Clamp(fi.Duration, 50, 5000) : 100;
                required[i] = fi.RequiredFrame;
            }
            return new GifAnimation(bytes, frameCount, delays, required, targetW, targetH);
        }
        catch { return null; }
    }

    public GifDecoder CreateDecoder() => new(this);

    /// <summary>一张复用目标位图（播放器双缓冲各一张，尺寸与动画一致）。</summary>
    public WriteableBitmap CreateBuffer() =>
        new(new PixelSize(Width, Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    /// <summary>
    /// 逐帧解码会话（后台线程专用，非线程安全，同一会话只许一个解码在飞）：
    /// 持久合成画布一张；顺序播放走快路径（required==上一帧直接叠加），
    /// 跳帧/回绕/disposal 恢复时沿 requiredFrame 链从关键帧重合成——
    /// 不再为每帧留快照。解好的帧拷贝进调用方的复用位图。
    /// </summary>
    public sealed class GifDecoder : IDisposable
    {
        private readonly GifAnimation _anim;
        private readonly SKData _data;
        private readonly SKCodec? _codec;
        private readonly SKBitmap _canvas;
        private readonly SKImageInfo _info;
        private int _lastIndex = -1;

        internal GifDecoder(GifAnimation anim)
        {
            _anim = anim;
            _data = SKData.CreateCopy(anim._bytes);
            _codec = SKCodec.Create(_data);
            _info = new SKImageInfo(anim.Width, anim.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            _canvas = new SKBitmap(_info);
        }

        /// <summary>解第 index 帧进 target（须与动画同尺寸）。失败返回 false，调用方保持上一帧。</summary>
        public bool DecodeFrame(int index, WriteableBitmap target)
        {
            if (_codec is null || index < 0 || index >= _anim.FrameCount) return false;
            try
            {
                var required = _anim._requiredFrames[index];
                if (index == _lastIndex + 1 && (required == _lastIndex || required < 0))
                {
                    if (required < 0) ClearCanvas();
                    _codec.GetPixels(_info, _canvas.GetPixels(), new SKCodecOptions(index, required));
                }
                else
                {
                    // 沿 requiredFrame 链回溯到关键帧，再顺序合成到目标帧
                    var chain = new List<int>();
                    for (var cur = index; cur >= 0; cur = _anim._requiredFrames[cur])
                    {
                        chain.Add(cur);
                        if (chain.Count > _anim.FrameCount) return false; // 链成环的坏文件
                    }
                    chain.Reverse();
                    ClearCanvas();
                    foreach (var i in chain)
                        _codec.GetPixels(_info, _canvas.GetPixels(),
                            new SKCodecOptions(i, _anim._requiredFrames[i]));
                }
                _lastIndex = index;
                CopyTo(target);
                return true;
            }
            catch { _lastIndex = -1; return false; }
        }

        private void ClearCanvas()
        {
            using var c = new SKCanvas(_canvas);
            c.Clear(SKColors.Transparent);
        }

        private void CopyTo(WriteableBitmap target)
        {
            using var fb = target.Lock();
            var src = _canvas.GetPixels();
            var rowBytes = _anim.Width * 4;
            var buf = new byte[rowBytes];
            for (var y = 0; y < _anim.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(src + y * _canvas.RowBytes, buf, 0, rowBytes);
                System.Runtime.InteropServices.Marshal.Copy(buf, 0, fb.Address + y * fb.RowBytes, rowBytes);
            }
        }

        public void Dispose()
        {
            _canvas.Dispose();
            _codec?.Dispose();
            _data.Dispose();
        }
    }
}
