using System;
using System.ComponentModel;

namespace Duxiva.Services.Video;

/// <summary>
/// 视频播放器抽象。UI 只依赖这个接口：
/// 目前用 <see cref="MockVideoPlayer"/>（定时器推进进度、切换静帧）；
/// 接入真实视频时，在 Android 端用 ExoPlayer（Media3）+ NativeControlHost，
/// 或跨平台用 LibVLCSharp.Avalonia 实现同一接口即可，ViewModel / 页面无需改动。
/// </summary>
public interface IVideoPlayer : INotifyPropertyChanged, IDisposable
{
    TimeSpan Duration { get; }
    TimeSpan Position { get; }
    bool IsPlaying { get; }
    bool IsMuted { get; set; }

    /// <summary>0..1 的进度，便于绑定进度条。</summary>
    double Progress { get; }

    void Play();
    void Pause();
    void Seek(double progress);
}
